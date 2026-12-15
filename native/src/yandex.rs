//! Yandex Music "My Wave" station.
//!
//! Flow:
//! 1. `GET /rotor/station/user:onyourwave/tracks` returns a batch of ~5 tracks.
//! 2. For each track `GET /tracks/{id}/download-info` gives `downloadInfoUrl`.
//! 3. The XML returned there is parsed into a direct MP3/CDN URL.
//! 4. The URL is decoded on the fly (HTTP reader thread + Symphonia) into PCM.

use std::collections::VecDeque;
use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Duration;

use ringbuf::HeapRb;
use ringbuf::traits::Split;

use crate::audio::{
    DecodeOutcome, RING_CAPACITY, StreamSource, decode_url_to_writer, install_audio_state,
    stop_playback_internal,
};
use crate::crossfade::AudioWriter;
use crate::ffi::c_str_to_string;
use crate::http::{build_api_client, build_audio_client, truncate_for_error, with_yandex_headers};
use crate::status::set_playback_info;
use crate::types::{TrackInfo, TrackMeta};

const YANDEX_ROTOR_URL: &str = "https://api.music.yandex.net/rotor/station/user:onyourwave/tracks";

fn sleep_interruptible(stop: &AtomicBool, total: Duration) {
    let step = Duration::from_millis(100);
    let mut elapsed = Duration::from_secs(0);
    while elapsed < total && !stop.load(Ordering::SeqCst) {
        std::thread::sleep(step);
        elapsed += step;
    }
}

/// Запрашивает у Яндекса сразу всю пачку треков "Моей волны" (sequence из ~5 треков),
/// а не только первый — иначе на каждый запрос мы крутим только первый трек пачки.
fn fetch_yandex_queue(
    client: &reqwest::blocking::Client,
    token: &str,
) -> Result<Vec<TrackMeta>, String> {
    let response = with_yandex_headers(client.get(YANDEX_ROTOR_URL), token)
        .send()
        .map_err(|e| format!("rotor request failed: {}", e))?;

    let status = response.status();
    let body = response
        .text()
        .map_err(|e| format!("rotor body read failed: {}", e))?;

    if !status.is_success() {
        return Err(format!(
            "rotor HTTP {}: {}",
            status.as_u16(),
            truncate_for_error(&body, 200)
        ));
    }

    parse_yandex_sequence(&body)
}
/// Parses the `/rotor/station/.../tracks` response into track metadata.
fn parse_yandex_sequence(body: &str) -> Result<Vec<TrackMeta>, String> {
    let json: serde_json::Value =
        serde_json::from_str(body).map_err(|e| format!("rotor JSON parse failed: {}", e))?;

    if let Some(err) = json.get("error") {
        return Err(format!("API Error: {}", err));
    }

    let sequence = json["result"]["sequence"].as_array().ok_or_else(|| {
        format!(
            "No sequence in rotor response: {}",
            truncate_for_error(body, 200)
        )
    })?;

    let mut result = Vec::new();
    for item in sequence {
        let track_val = &item["track"];
        let track_id_val = &track_val["id"];
        let track_id = if let Some(s) = track_id_val.as_str() {
            s.to_string()
        } else if let Some(i) = track_id_val.as_i64() {
            i.to_string()
        } else {
            continue;
        };

        let title = track_val["title"].as_str().unwrap_or("Unknown").to_string();
        let artist = track_val["artists"]
            .as_array()
            .map(|arr| {
                arr.iter()
                    .filter_map(|a| a["name"].as_str())
                    .collect::<Vec<_>>()
                    .join(", ")
            })
            .unwrap_or_default();

        result.push(TrackMeta {
            id: track_id,
            title,
            artist,
        });
    }

    if result.is_empty() {
        return Err(format!(
            "No tracks in rotor sequence: {}",
            truncate_for_error(body, 200)
        ));
    }

    Ok(result)
}

fn resolve_track_url(
    client: &reqwest::blocking::Client,
    token: &str,
    track_id: &str,
) -> Result<(String, &'static str), String> {
    let download_url = format!(
        "https://api.music.yandex.net/tracks/{}/download-info",
        track_id
    );
    let response = with_yandex_headers(client.get(&download_url), token)
        .send()
        .map_err(|e| format!("download-info request failed: {}", e))?;

    let status = response.status();
    let body = response
        .text()
        .map_err(|e| format!("download-info body read failed: {}", e))?;

    if !status.is_success() {
        return Err(format!(
            "download-info HTTP {}: {}",
            status.as_u16(),
            truncate_for_error(&body, 200)
        ));
    }

    let json: serde_json::Value = serde_json::from_str(&body)
        .map_err(|e| format!("download-info JSON parse failed: {}", e))?;

    let downloads = json["result"]
        .as_array()
        .ok_or_else(|| format!("No download results: {}", truncate_for_error(&body, 200)))?;

    // Сначала ищем mp3, иначе берём любой кодек с downloadInfoUrl/directLink
    let mut chosen: Option<(&serde_json::Value, &str)> = None;
    for d in downloads {
        if d["codec"].as_str() == Some("mp3") {
            chosen = Some((d, "mp3"));
            break;
        }
    }
    if chosen.is_none() {
        for d in downloads {
            let codec = d["codec"].as_str().unwrap_or("");
            if d["downloadInfoUrl"].as_str().is_some() || d["directLink"].as_str().is_some() {
                chosen = Some((d, codec));
                break;
            }
        }
    }

    let (d, codec) = chosen.ok_or_else(|| {
        format!(
            "No downloadable codec in response: {}",
            truncate_for_error(&body, 200)
        )
    })?;

    if let Some(link) = d["directLink"].as_str()
        && !link.is_empty()
    {
        return Ok((link.to_string(), crate::http::extension_hint_from_url(link)));
    }

    build_url_from_download_info(client, token, d, codec)
}

/// Extracts the text content of the first `<tag>...</tag>` element.
fn extract_xml_tag<'a>(xml: &'a str, tag: &str) -> Option<&'a str> {
    let open = format!("<{tag}>");
    let close = format!("</{tag}>");
    let start = xml.find(&open)? + open.len();
    let end = xml[start..].find(&close)? + start;
    Some(xml[start..end].trim())
}

fn build_url_from_download_info(
    client: &reqwest::blocking::Client,
    token: &str,
    d: &serde_json::Value,
    codec: &str,
) -> Result<(String, &'static str), String> {
    let info_url = d["downloadInfoUrl"]
        .as_str()
        .ok_or_else(|| "downloadInfoUrl missing".to_string())?;

    let res = with_yandex_headers(client.get(info_url), token)
        .send()
        .map_err(|e| format!("download info XML request failed: {}", e))?;

    if !res.status().is_success() {
        return Err(format!("download info XML HTTP {}", res.status().as_u16()));
    }

    let xml = res
        .text()
        .map_err(|e| format!("download info XML read failed: {}", e))?;

    build_direct_url_from_xml(&xml, codec)
}

/// Builds the final CDN URL from Yandex download-info XML.
fn build_direct_url_from_xml(xml: &str, codec: &str) -> Result<(String, &'static str), String> {
    let host = extract_xml_tag(xml, "host");
    let path = extract_xml_tag(xml, "path");
    let ts = extract_xml_tag(xml, "ts");
    let sig = extract_xml_tag(xml, "s");

    let (Some(h), Some(p), Some(t), Some(sig)) = (host, path, ts, sig) else {
        return Err(format!(
            "Failed to parse download info XML: {}",
            truncate_for_error(xml, 200)
        ));
    };

    let endpoint = if codec.contains("aac") {
        "get-aac"
    } else {
        "get-mp3"
    };
    let path_part = if p.starts_with('/') {
        p.to_string()
    } else {
        format!("/{}", p)
    };
    let direct_url = format!("https://{}/{}/{}/{}{}", h, endpoint, sig, t, path_part);
    let ext: &'static str = if endpoint == "get-aac" { "aac" } else { "mp3" };
    Ok((direct_url, ext))
}

fn yandex_station_worker_concrete(
    token: String,
    producer: ringbuf::HeapProd<f32>,
    stop: Arc<AtomicBool>,
    skip: Arc<AtomicBool>,
) {
    let api_client = match build_api_client() {
        Ok(c) => c,
        Err(e) => {
            set_playback_info("error", Some(e), None);
            return;
        }
    };
    let audio_client = match build_audio_client() {
        Ok(c) => c,
        Err(e) => {
            set_playback_info("error", Some(e), None);
            return;
        }
    };

    let mut writer = AudioWriter::new(producer, stop.clone(), skip.clone());
    let mut queue: VecDeque<TrackMeta> = VecDeque::new();
    let mut recent: VecDeque<String> = VecDeque::new();
    let mut empty_batches = 0usize;

    while !stop.load(Ordering::SeqCst) {
        if queue.is_empty() {
            set_playback_info("buffering", None, None);

            match fetch_yandex_queue(&api_client, &token) {
                Ok(batch) => {
                    let mut added = 0usize;
                    for meta in &batch {
                        let dup_recent = recent.iter().any(|id| id == &meta.id);
                        let dup_queue = queue.iter().any(|q| q.id == meta.id);
                        if !dup_recent && !dup_queue {
                            queue.push_back(meta.clone());
                            added += 1;
                        }
                    }
                    if added == 0 {
                        empty_batches += 1;
                        // Не сбрасываем историю сразу — пробуем запросить следующую пачку,
                        // чтобы не запускать тот же трек по кругу после серии пропусков.
                        if empty_batches >= 4 {
                            recent.clear();
                            for meta in batch {
                                if !queue.iter().any(|q| q.id == meta.id) {
                                    queue.push_back(meta);
                                }
                            }
                            empty_batches = 0;
                        } else {
                            sleep_interruptible(&stop, Duration::from_millis(400));
                        }
                    } else {
                        empty_batches = 0;
                    }
                }
                Err(e) => {
                    if stop.load(Ordering::SeqCst) {
                        break;
                    }
                    set_playback_info("error", Some(e), None);
                    sleep_interruptible(&stop, Duration::from_secs(5));
                    continue;
                }
            }
        }

        if stop.load(Ordering::SeqCst) {
            break;
        }

        let meta = match queue.pop_front() {
            Some(m) => m,
            None => continue,
        };

        set_playback_info("buffering", None, None);

        let track = match resolve_track_url(&api_client, &token, &meta.id) {
            Ok((url, extension)) => TrackInfo {
                id: meta.id.clone(),
                title: meta.title.clone(),
                artist: meta.artist.clone(),
                url,
                extension,
            },
            Err(e) => {
                if stop.load(Ordering::SeqCst) {
                    break;
                }
                set_playback_info("error", Some(e), None);
                sleep_interruptible(&stop, Duration::from_secs(3));
                continue;
            }
        };

        if skip.swap(false, Ordering::SeqCst) {
            continue;
        }

        recent.push_back(track.id.clone());
        while recent.len() > 100 {
            recent.pop_front();
        }

        set_playback_info("playing", None, Some(&track));

        // Начало нового трека: если в writer остался хвост предыдущего — будет кроссфейд
        writer.begin_track();

        match decode_url_to_writer(&audio_client, &track.url, track.extension, &mut writer) {
            Ok(DecodeOutcome::Finished) => {
                // Хвост остаётся в writer и смешается с началом следующего трека
            }
            Ok(DecodeOutcome::Skipped) => {
                writer.reset_after_skip();
                skip.store(false, Ordering::SeqCst);
            }
            Ok(DecodeOutcome::Stopped) => {
                break;
            }
            Err(e) => {
                if stop.load(Ordering::SeqCst) {
                    break;
                }
                set_playback_info("error", Some(e), None);
                sleep_interruptible(&stop, Duration::from_secs(3));
            }
        }
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn start_yandex_station(token: *const c_char) -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let token_s = match c_str_to_string(token) {
            Some(s) if !s.is_empty() => s,
            _ => return false,
        };

        stop_playback_internal();

        let rb = HeapRb::<f32>::new(RING_CAPACITY);
        let (producer, consumer) = rb.split();

        let playing = Arc::new(AtomicBool::new(true));
        let stop = Arc::new(AtomicBool::new(false));
        let skip = Arc::new(AtomicBool::new(false));

        set_playback_info("buffering", None, None);

        let stop_clone = stop.clone();
        let skip_clone = skip.clone();
        std::thread::spawn(move || {
            yandex_station_worker_concrete(token_s, producer, stop_clone, skip_clone);
        });

        install_audio_state(consumer, playing, stop, skip, StreamSource::Yandex);

        true
    }));

    result.unwrap_or(false)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn extracts_xml_tag_value() {
        assert_eq!(
            extract_xml_tag("<host>cdn.example</host>", "host"),
            Some("cdn.example")
        );
        assert_eq!(
            extract_xml_tag("<host>  cdn.example  </host>", "host"),
            Some("cdn.example")
        );
        assert_eq!(extract_xml_tag("<host></host>", "host"), Some(""));
        assert_eq!(extract_xml_tag("<a>1</a>", "host"), None);
        assert_eq!(extract_xml_tag("<host>unclosed", "host"), None);
    }

    #[test]
    fn builds_mp3_url_from_download_info_xml() {
        let xml = "<download-info><host>cdn.example</host><path>/mpeg/track.mp3</path><ts>1700000000</ts><s>sig123</s></download-info>";
        let (url, ext) = build_direct_url_from_xml(xml, "mp3").unwrap();
        assert_eq!(
            url,
            "https://cdn.example/get-mp3/sig123/1700000000/mpeg/track.mp3"
        );
        assert_eq!(ext, "mp3");
    }

    #[test]
    fn builds_aac_url_from_download_info_xml() {
        let xml = "<host>cdn.example</host><path>mpeg/track.aac</path><ts>1</ts><s>sig</s>";
        let (url, ext) = build_direct_url_from_xml(xml, "aac").unwrap();
        assert_eq!(url, "https://cdn.example/get-aac/sig/1/mpeg/track.aac");
        assert_eq!(ext, "aac");
    }

    #[test]
    fn rejects_incomplete_download_info_xml() {
        let err = build_direct_url_from_xml("<host>cdn.example</host>", "mp3").unwrap_err();
        assert!(err.contains("Failed to parse download info XML"));
    }

    #[test]
    fn parses_rotor_sequence() {
        let body = r#"{"result":{"sequence":[
            {"track":{"id":123,"title":"Song","artists":[{"name":"A"},{"name":"B"}]}},
            {"track":{"id":"abc","title":"Second","artists":[]}}
        ]}}"#;
        let tracks = parse_yandex_sequence(body).unwrap();
        assert_eq!(tracks.len(), 2);
        assert_eq!(tracks[0].id, "123");
        assert_eq!(tracks[0].title, "Song");
        assert_eq!(tracks[0].artist, "A, B");
        assert_eq!(tracks[1].id, "abc");
        assert_eq!(tracks[1].artist, "");
    }

    #[test]
    fn rejects_empty_or_invalid_rotor_sequence() {
        assert!(
            parse_yandex_sequence("not json")
                .unwrap_err()
                .contains("JSON parse failed")
        );
        assert!(
            parse_yandex_sequence("{\"error\":\"bad\"}")
                .unwrap_err()
                .contains("API Error")
        );
        assert!(
            parse_yandex_sequence("{\"result\":{}}")
                .unwrap_err()
                .contains("No sequence")
        );
        assert!(
            parse_yandex_sequence("{\"result\":{\"sequence\":[]}}")
                .unwrap_err()
                .contains("No tracks")
        );
    }
}
