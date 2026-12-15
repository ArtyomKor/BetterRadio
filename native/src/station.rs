//! Generic modular station engine.
//!
//! External and built-in C# station modules talk to this module through the
//! `station_*` FFI. Available backends:
//! - `yandex` - built-in Yandex Music worker (rotor + Ynison), see `yandex.rs`
//! - `spotify` - built-in Spotify WebView2 + WASAPI loopback capture
//! - `url` - generic URL queue: C# enqueues tracks (`station_url_enqueue`)
//! - `pcm` - generic PCM sink: C# writes interleaved stereo f32 samples
//!
//! All backends share the same ring buffer, pause/gain controls and playback
//! status, so C# modules can plug new stations in without writing Rust.
//! URL tracks may specify an optional start offset (milliseconds): the decoder
//! skips that much audio so stations can resume or tune in mid-track.

use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::sync::mpsc::{self, Receiver, RecvTimeoutError, Sender};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use ringbuf::HeapProd;
use ringbuf::traits::Producer;

use crate::audio::{
    DecodeOutcome, RING_CAPACITY, StreamSource, decode_url_to_writer, install_audio_state,
    set_playback_paused, set_remote_gain, stop_playback_internal,
};
use crate::crossfade::AudioWriter;
use crate::ffi::c_str_to_string;
use crate::http::build_audio_client;
use crate::status::set_playback_info;
use crate::types::TrackInfo;

struct UrlTrack {
    id: String,
    url: String,
    extension: String,
    title: String,
    artist: String,
    start_ms: u64,
}

struct PcmSink {
    producer: HeapProd<f32>,
    stop: Arc<AtomicBool>,
}

static URL_TX: Mutex<Option<Sender<UrlTrack>>> = Mutex::new(None);
static URL_PENDING: AtomicUsize = AtomicUsize::new(0);
static PCM_SINK: Mutex<Option<PcmSink>> = Mutex::new(None);

pub(crate) fn clear_backend_state() {
    if let Ok(mut guard) = URL_TX.lock() {
        *guard = None;
    }
    URL_PENDING.store(0, Ordering::SeqCst);
    if let Ok(mut guard) = PCM_SINK.lock() {
        *guard = None;
    }
}

fn url_worker(
    rx: Receiver<UrlTrack>,
    producer: HeapProd<f32>,
    stop: Arc<AtomicBool>,
    skip: Arc<AtomicBool>,
) {
    let audio_client = match build_audio_client() {
        Ok(client) => client,
        Err(error) => {
            set_playback_info("error", Some(error), None);
            return;
        }
    };
    let mut writer = AudioWriter::new(producer, stop.clone(), skip.clone());
    while !stop.load(Ordering::SeqCst) {
        let track = match rx.recv_timeout(Duration::from_millis(200)) {
            Ok(track) => track,
            Err(RecvTimeoutError::Timeout) => continue,
            Err(RecvTimeoutError::Disconnected) => break,
        };
        let _ = URL_PENDING.try_update(Ordering::SeqCst, Ordering::SeqCst, |n| {
            Some(n.saturating_sub(1))
        });
        if stop.load(Ordering::SeqCst) {
            break;
        }
        // A skip pressed while the queue was idle only resets the crossfade tail.
        if skip.swap(false, Ordering::SeqCst) {
            writer.reset_after_skip();
        }
        set_playback_info("buffering", None, None);
        let info = TrackInfo {
            id: track.id,
            title: track.title,
            artist: track.artist,
            url: String::new(),
            extension: "",
        };
        set_playback_info("playing", None, Some(&info));
        if track.start_ms > 0 {
            writer.reset_after_skip();
        }
        writer.begin_track();
        match decode_url_to_writer(
            &audio_client,
            &track.url,
            &track.extension,
            track.start_ms,
            &mut writer,
        ) {
            Ok(DecodeOutcome::Finished) => {
                set_playback_info("idle", None, None);
            }
            Ok(DecodeOutcome::Skipped) => {
                writer.reset_after_skip();
                skip.store(false, Ordering::SeqCst);
            }
            Ok(DecodeOutcome::Stopped) => break,
            Err(error) => {
                if stop.load(Ordering::SeqCst) {
                    break;
                }
                set_playback_info("error", Some(error), None);
                std::thread::sleep(Duration::from_millis(300));
            }
        }
    }
}

pub(crate) fn start_url_queue_internal() -> bool {
    stop_playback_internal();
    let rb = ringbuf::HeapRb::<f32>::new(RING_CAPACITY);
    let (producer, consumer) = ringbuf::traits::Split::split(rb);
    let playing = Arc::new(AtomicBool::new(true));
    let stop = Arc::new(AtomicBool::new(false));
    let skip = Arc::new(AtomicBool::new(false));
    let (tx, rx) = mpsc::channel();
    if let Ok(mut guard) = URL_TX.lock() {
        *guard = Some(tx);
    } else {
        return false;
    }
    let stop_worker = stop.clone();
    let skip_worker = skip.clone();
    let _ = std::thread::Builder::new()
        .name("BetterRadioUrlStation".to_string())
        .spawn(move || url_worker(rx, producer, stop_worker, skip_worker));
    install_audio_state(consumer, playing, stop, skip, StreamSource::UrlQueue);
    set_playback_info("idle", None, None);
    true
}

pub(crate) fn start_pcm_sink_internal() -> bool {
    stop_playback_internal();
    let rb = ringbuf::HeapRb::<f32>::new(RING_CAPACITY);
    let (producer, consumer) = ringbuf::traits::Split::split(rb);
    let playing = Arc::new(AtomicBool::new(true));
    let stop = Arc::new(AtomicBool::new(false));
    let skip = Arc::new(AtomicBool::new(false));
    {
        let mut guard = match PCM_SINK.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        *guard = Some(PcmSink {
            producer,
            stop: stop.clone(),
        });
    }
    install_audio_state(consumer, playing, stop, skip, StreamSource::PcmSink);
    set_playback_info("idle", None, None);
    true
}

#[unsafe(no_mangle)]
pub extern "C" fn station_start(backend: *const c_char, token: *const c_char) -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let backend = c_str_to_string(backend).unwrap_or_default();
        let token = c_str_to_string(token).unwrap_or_default();
        match backend.as_str() {
            "spotify" => crate::spotify_web::start_spotify_internal(&token),
            "url" => start_url_queue_internal(),
            "pcm" => start_pcm_sink_internal(),
            _ => false,
        }
    }));
    result.unwrap_or(false)
}

#[unsafe(no_mangle)]
pub extern "C" fn station_stop() {
    let _ = catch_unwind(AssertUnwindSafe(stop_playback_internal));
}

#[unsafe(no_mangle)]
pub extern "C" fn station_skip() -> bool {
    catch_unwind(AssertUnwindSafe(|| crate::audio::skip_current_track())).unwrap_or(false)
}

#[unsafe(no_mangle)]
pub extern "C" fn station_set_paused(paused: bool) {
    let _ = catch_unwind(AssertUnwindSafe(|| set_playback_paused(paused)));
}

#[unsafe(no_mangle)]
pub extern "C" fn station_set_gain(gain: f32) {
    let _ = catch_unwind(AssertUnwindSafe(|| set_remote_gain(gain)));
}

fn enqueue_url_track(
    id: *const c_char,
    url: *const c_char,
    extension: *const c_char,
    title: *const c_char,
    artist: *const c_char,
    start_ms: i64,
) -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let url = c_str_to_string(url).unwrap_or_default();
        if url.is_empty() {
            return false;
        }
        let track = UrlTrack {
            id: c_str_to_string(id).unwrap_or_default(),
            url,
            extension: c_str_to_string(extension).unwrap_or_default(),
            title: c_str_to_string(title).unwrap_or_default(),
            artist: c_str_to_string(artist).unwrap_or_default(),
            start_ms: start_ms.max(0) as u64,
        };
        let guard = match URL_TX.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        match guard.as_ref() {
            Some(tx) if tx.send(track).is_ok() => {
                URL_PENDING.fetch_add(1, Ordering::SeqCst);
                true
            }
            _ => false,
        }
    }));
    result.unwrap_or(false)
}

#[unsafe(no_mangle)]
pub extern "C" fn station_url_enqueue(
    id: *const c_char,
    url: *const c_char,
    extension: *const c_char,
    title: *const c_char,
    artist: *const c_char,
) -> bool {
    enqueue_url_track(id, url, extension, title, artist, 0)
}

#[unsafe(no_mangle)]
pub extern "C" fn station_url_enqueue_at(
    id: *const c_char,
    url: *const c_char,
    extension: *const c_char,
    title: *const c_char,
    artist: *const c_char,
    start_ms: i64,
) -> bool {
    enqueue_url_track(id, url, extension, title, artist, start_ms)
}

#[unsafe(no_mangle)]
pub extern "C" fn station_url_pending() -> i32 {
    catch_unwind(AssertUnwindSafe(|| {
        URL_PENDING.load(Ordering::SeqCst) as i32
    }))
    .unwrap_or(0)
}

#[unsafe(no_mangle)]
pub extern "C" fn station_pcm_write(data: *const f32, sample_count: i32) -> i32 {
    if data.is_null() || sample_count <= 0 {
        return 0;
    }
    let result = catch_unwind(AssertUnwindSafe(|| {
        let samples = unsafe { std::slice::from_raw_parts(data, sample_count as usize) };
        let mut written = 0i32;
        let mut guard = match PCM_SINK.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        let Some(sink) = guard.as_mut() else {
            return 0;
        };
        for &sample in samples {
            loop {
                if sink.stop.load(Ordering::SeqCst) {
                    return written;
                }
                match sink.producer.try_push(sample) {
                    Ok(()) => {
                        written += 1;
                        break;
                    }
                    Err(_) => std::thread::sleep(Duration::from_millis(1)),
                }
            }
        }
        written
    }));
    result.unwrap_or(0)
}

#[unsafe(no_mangle)]
pub extern "C" fn station_set_status(
    state: *const c_char,
    title: *const c_char,
    artist: *const c_char,
    error: *const c_char,
) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let state = c_str_to_string(state).unwrap_or_default();
        let title = c_str_to_string(title).unwrap_or_default();
        let artist = c_str_to_string(artist).unwrap_or_default();
        let error = c_str_to_string(error).unwrap_or_default();
        let err = if error.is_empty() { None } else { Some(error) };
        let track = if title.is_empty() {
            None
        } else {
            Some(TrackInfo {
                id: String::new(),
                title,
                artist,
                url: String::new(),
                extension: "",
            })
        };
        let state = if state.is_empty() {
            "idle"
        } else {
            state.as_str()
        };
        set_playback_info(state, err, track.as_ref());
    }));
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_null_pcm_writes() {
        assert_eq!(station_pcm_write(std::ptr::null(), 10), 0);
        let data = [0.0f32; 2];
        assert_eq!(station_pcm_write(data.as_ptr(), 0), 0);
    }

    #[test]
    fn rejects_pcm_when_no_sink_and_resets_pending_counter() {
        let samples = [0.25f32, -0.25f32];
        assert_eq!(station_pcm_write(samples.as_ptr(), 2), 0);
        URL_PENDING.store(5, Ordering::SeqCst);
        clear_backend_state();
        assert_eq!(station_url_pending(), 0);
    }

    #[test]
    fn rejects_unknown_backend_and_empty_url() {
        let backend = std::ffi::CString::new("unknown").unwrap();
        let empty = std::ffi::CString::new("").unwrap();
        assert!(!station_start(backend.as_ptr(), empty.as_ptr()));
        assert!(!station_url_enqueue(
            empty.as_ptr(),
            empty.as_ptr(),
            empty.as_ptr(),
            empty.as_ptr(),
            empty.as_ptr(),
        ));
        assert!(!station_url_enqueue_at(
            empty.as_ptr(),
            empty.as_ptr(),
            empty.as_ptr(),
            empty.as_ptr(),
            empty.as_ptr(),
            -100,
        ));
    }
}
