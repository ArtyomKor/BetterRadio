//! Background prefetch cache for URL-queue tracks.
//!
//! Stations can call `prefetch_url(url, max_bytes, headers_json)` ahead of
//! playback. The prefetch downloads the beginning (or the whole file if it is
//! small) with an HTTP Range request using the per-track request headers. When
//! the URL is later decoded, `decode_url_to_writer` consumes the cached prefix
//! and requests only the remaining bytes, which hides connection/TLS/first-byte
//! latency when switching tracks.

use std::collections::{HashMap, VecDeque};
use std::io::Read;
use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use reqwest::blocking::Client;
use reqwest::header::{CONTENT_RANGE, HeaderMap, RANGE};

use crate::ffi::c_str_to_string;
#[cfg(test)]
use crate::http::default_request_headers;
use crate::http::{build_client, content_range_total, parse_request_headers};

const DEFAULT_PREFETCH_BYTES: usize = 1024 * 1024;
const DEFAULT_CACHE_BYTES: usize = 16 * 1024 * 1024;
const MIN_PREFETCH_BYTES: usize = 64 * 1024;
const MAX_PREFETCH_BYTES: usize = 2 * 1024 * 1024;
const MAX_CACHE_BYTES: usize = 32 * 1024 * 1024;
const MAX_ENTRIES: usize = 64;

pub(crate) struct PrefetchedData {
    pub data: Vec<u8>,
    pub complete: bool,
}

struct PrefetchEntry {
    data: Mutex<Vec<u8>>,
    done: AtomicBool,
    complete: AtomicBool,
    error: Mutex<Option<String>>,
    keep: bool,
}

struct PrefetchCache {
    map: HashMap<String, Arc<PrefetchEntry>>,
    order: VecDeque<String>,
}

static PREFETCH: Mutex<Option<PrefetchCache>> = Mutex::new(None);
static PREFETCH_CLIENT: Mutex<Option<Client>> = Mutex::new(None);

fn cache_lock() -> std::sync::MutexGuard<'static, Option<PrefetchCache>> {
    match PREFETCH.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    }
}

fn http_client() -> Result<Client, String> {
    let mut guard = match PREFETCH_CLIENT.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    if let Some(existing) = guard.as_ref() {
        return Ok(existing.clone());
    }
    let built = build_client(15, Some(Duration::from_secs(25)), None)?;
    *guard = Some(built.clone());
    Ok(built)
}

fn fetch_prefix(
    client: &Client,
    url: &str,
    limit: usize,
    headers: &HeaderMap,
) -> Result<(Vec<u8>, bool), String> {
    let response = client
        .get(url)
        .headers(headers.clone())
        .header(RANGE, format!("bytes=0-{}", limit - 1))
        .send()
        .map_err(|e| format!("prefetch request failed: {e}"))?;
    let status = response.status().as_u16();
    if status == 416 {
        return Ok((Vec::new(), true));
    }
    if !(200..300).contains(&status) {
        return Err(format!("prefetch HTTP {status}"));
    }
    let ranged = status == 206;
    let content_length = response.content_length();
    let content_range_total = response
        .headers()
        .get(CONTENT_RANGE)
        .and_then(|v| v.to_str().ok())
        .and_then(content_range_total);

    let mut body = response;
    let mut out = Vec::with_capacity(limit.min(256 * 1024));
    let mut buf = [0u8; 32 * 1024];
    let mut reached_eof = false;
    while out.len() < limit {
        let max = (limit - out.len()).min(buf.len());
        match body.read(&mut buf[..max]) {
            Ok(0) => {
                reached_eof = true;
                break;
            }
            Ok(n) => out.extend_from_slice(&buf[..n]),
            Err(e) => return Err(format!("prefetch read failed: {e}")),
        }
    }

    let complete = if let Some(total) = content_range_total {
        out.len() as u64 >= total
    } else if reached_eof {
        true
    } else if !ranged && let Some(len) = content_length {
        out.len() as u64 >= len
    } else {
        false
    };

    if complete {
        Ok((out, true))
    } else if ranged {
        Ok((out, false))
    } else {
        // Server ignored Range and the file is larger than our buffer. A partial
        // prefix cannot be resumed safely, so let playback fetch it normally.
        Err("server does not support range requests".to_string())
    }
}

fn start_prefetch_ex(url: &str, max_bytes: usize, keep: bool, headers: HeaderMap) -> bool {
    let url = url.trim();
    if url.is_empty() || !(url.starts_with("http://") || url.starts_with("https://")) {
        return false;
    }
    let limit = if keep {
        if max_bytes == 0 {
            DEFAULT_CACHE_BYTES
        } else {
            max_bytes.clamp(MIN_PREFETCH_BYTES, MAX_CACHE_BYTES)
        }
    } else if max_bytes == 0 {
        DEFAULT_PREFETCH_BYTES
    } else {
        max_bytes.clamp(MIN_PREFETCH_BYTES, MAX_PREFETCH_BYTES)
    };

    let mut guard = cache_lock();
    let cache = guard.get_or_insert_with(|| PrefetchCache {
        map: HashMap::new(),
        order: VecDeque::new(),
    });
    if cache.map.contains_key(url) {
        return true;
    }
    while cache.map.len() >= MAX_ENTRIES {
        let Some(oldest) = cache.order.pop_front() else {
            break;
        };
        cache.map.remove(&oldest);
    }
    let entry = Arc::new(PrefetchEntry {
        data: Mutex::new(Vec::new()),
        done: AtomicBool::new(false),
        complete: AtomicBool::new(false),
        error: Mutex::new(None),
        keep,
    });
    cache.map.insert(url.to_string(), entry.clone());
    cache.order.push_back(url.to_string());
    drop(guard);

    let url_owned = url.to_string();
    let worker_entry = entry.clone();
    let spawn_result = std::thread::Builder::new()
        .name("BetterRadioPrefetch".to_string())
        .spawn(move || {
            let result =
                http_client().and_then(|client| fetch_prefix(&client, &url_owned, limit, &headers));
            match result {
                Ok((bytes, complete)) => {
                    if let Ok(mut data) = worker_entry.data.lock() {
                        *data = bytes;
                    }
                    worker_entry.complete.store(complete, Ordering::SeqCst);
                }
                Err(e) => {
                    if let Ok(mut err) = worker_entry.error.lock() {
                        *err = Some(e);
                    }
                }
            }
            worker_entry.done.store(true, Ordering::SeqCst);
        });
    if spawn_result.is_err() {
        if let Ok(mut err) = entry.error.lock() {
            *err = Some("failed to spawn prefetch thread".to_string());
        }
        entry.done.store(true, Ordering::SeqCst);
    }
    true
}

#[cfg(test)]
pub(crate) fn start_prefetch(url: &str, max_bytes: usize) -> bool {
    start_prefetch_ex(url, max_bytes, false, default_request_headers())
}

#[cfg(test)]
pub(crate) fn start_cache(url: &str, max_bytes: usize) -> bool {
    start_prefetch_ex(url, max_bytes, true, default_request_headers())
}

fn remove_entry(url: &str) {
    let mut guard = cache_lock();
    if let Some(cache) = guard.as_mut() {
        cache.order.retain(|key| key != url);
        cache.map.remove(url);
    }
}

/// Waits briefly for the prefetched prefix of `url`. Persistent playlist
/// entries (`keep`) stay in the cache so looped playlists reuse the audio.
pub(crate) fn take_prefetch(url: &str) -> Option<PrefetchedData> {
    let entry = {
        let mut guard = cache_lock();
        let cache = guard.as_mut()?;
        let entry = cache.map.get(url)?.clone();
        if !entry.keep {
            cache.order.retain(|key| key != url);
            cache.map.remove(url);
        }
        entry
    };
    let started = Instant::now();
    while !entry.done.load(Ordering::SeqCst) && started.elapsed() < Duration::from_millis(700) {
        std::thread::sleep(Duration::from_millis(10));
    }
    if !entry.done.load(Ordering::SeqCst) {
        return None;
    }
    if entry
        .error
        .lock()
        .ok()
        .and_then(|guard| guard.clone())
        .is_some()
    {
        if entry.keep {
            remove_entry(url);
        }
        return None;
    }
    let data = entry.data.lock().ok()?.clone();
    if data.is_empty() {
        return None;
    }
    Some(PrefetchedData {
        data,
        complete: entry.complete.load(Ordering::SeqCst),
    })
}

fn clear_cached_tracks_internal() {
    let mut guard = cache_lock();
    let Some(cache) = guard.as_mut() else {
        return;
    };
    let old_order = std::mem::take(&mut cache.order);
    let old_map = std::mem::take(&mut cache.map);
    for url in old_order {
        if let Some(entry) = old_map.get(&url)
            && !entry.keep
        {
            cache.order.push_back(url.clone());
            cache.map.insert(url, entry.clone());
        }
    }
    for (url, entry) in old_map {
        if !entry.keep && !cache.map.contains_key(&url) {
            cache.order.push_back(url.clone());
            cache.map.insert(url, entry);
        }
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn prefetch_url(
    url: *const c_char,
    max_bytes: i32,
    headers_json: *const c_char,
) -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let url = c_str_to_string(url).unwrap_or_default();
        let max_bytes = if max_bytes < 0 { 0 } else { max_bytes as usize };
        let headers_text = c_str_to_string(headers_json).unwrap_or_default();
        let headers = match parse_request_headers(&headers_text) {
            Ok(h) => h,
            Err(_) => return false,
        };
        start_prefetch_ex(&url, max_bytes, false, headers)
    }));
    result.unwrap_or(false)
}

#[unsafe(no_mangle)]
pub extern "C" fn cache_url(
    url: *const c_char,
    max_bytes: i32,
    headers_json: *const c_char,
) -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let url = c_str_to_string(url).unwrap_or_default();
        let max_bytes = if max_bytes < 0 { 0 } else { max_bytes as usize };
        let headers_text = c_str_to_string(headers_json).unwrap_or_default();
        let headers = match parse_request_headers(&headers_text) {
            Ok(h) => h,
            Err(_) => return false,
        };
        start_prefetch_ex(&url, max_bytes, true, headers)
    }));
    result.unwrap_or(false)
}

#[unsafe(no_mangle)]
pub extern "C" fn clear_cached_tracks() {
    let _ = catch_unwind(AssertUnwindSafe(clear_cached_tracks_internal));
}

#[cfg(test)]
pub(crate) fn clear_cache_for_tests() {
    if let Ok(mut guard) = PREFETCH.lock() {
        *guard = None;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;
    use std::net::TcpListener;

    static TEST_LOCK: Mutex<()> = Mutex::new(());

    fn lock_tests() -> std::sync::MutexGuard<'static, ()> {
        TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner())
    }

    enum ServerMode {
        Range,
        IgnoreRange,
    }

    fn spawn_server(payload: Vec<u8>, mode: ServerMode) -> (String, std::thread::JoinHandle<()>) {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();
        let handle = std::thread::spawn(move || {
            let (mut stream, _) = listener.accept().unwrap();
            let mut request = [0u8; 4096];
            let n = stream.read(&mut request).unwrap_or(0);
            let text = String::from_utf8_lossy(&request[..n]).to_string();
            let mut range_start = 0usize;
            let mut range_end = payload.len().saturating_sub(1);
            let mut has_range = false;
            for line in text.lines() {
                let lower = line.to_ascii_lowercase();
                if let Some(rest) = lower.strip_prefix("range: bytes=") {
                    has_range = true;
                    if let Some((a, b)) = rest.trim().split_once('-') {
                        range_start = a.parse().unwrap_or(0);
                        if !b.is_empty() {
                            range_end = b.parse().unwrap_or(range_end);
                        }
                    }
                }
            }
            let total = payload.len();
            let body = if matches!(mode, ServerMode::Range) && has_range {
                let end = range_end.min(total.saturating_sub(1)).max(range_start);
                let slice = &payload[range_start..=end.min(total.saturating_sub(1))];
                let header = format!(
                    "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {}-{}/{}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                    range_start,
                    range_start + slice.len() - 1,
                    total,
                    slice.len()
                );
                let _ = stream.write_all(header.as_bytes());
                let _ = stream.write_all(slice);
                return;
            } else {
                payload.clone()
            };
            let header = format!(
                "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                body.len()
            );
            let _ = stream.write_all(header.as_bytes());
            let _ = stream.write_all(&body);
        });
        (format!("http://{addr}/track.mp3"), handle)
    }

    #[test]
    fn prefetches_partial_prefix_with_range() {
        let _guard = lock_tests();
        clear_cache_for_tests();
        let payload: Vec<u8> = (0..150_000).map(|i| (i % 251) as u8).collect();
        let (url, handle) = spawn_server(payload.clone(), ServerMode::Range);
        assert!(start_prefetch(&url, 65_536));
        assert!(start_prefetch(&url, 65_536));
        let data = take_prefetch(&url).expect("prefix");
        assert!(!data.complete);
        assert_eq!(data.data.len(), 65_536);
        assert_eq!(data.data[..], payload[..65_536]);
        handle.join().unwrap();
    }

    #[test]
    fn prefetches_complete_small_file() {
        let _guard = lock_tests();
        clear_cache_for_tests();
        let payload: Vec<u8> = (0..10_000).map(|i| (i % 256) as u8).collect();
        let (url, handle) = spawn_server(payload.clone(), ServerMode::Range);
        assert!(start_prefetch(&url, 65_536));
        let data = take_prefetch(&url).expect("full file");
        assert!(data.complete);
        assert_eq!(data.data, payload);
        handle.join().unwrap();
    }

    #[test]
    fn rejects_partial_when_server_ignores_range() {
        let _guard = lock_tests();
        clear_cache_for_tests();
        let payload: Vec<u8> = vec![7u8; 100_000];
        let (url, handle) = spawn_server(payload, ServerMode::IgnoreRange);
        assert!(start_prefetch(&url, 65_536));
        assert!(take_prefetch(&url).is_none());
        handle.join().unwrap();
    }

    #[test]
    fn validates_url_and_reports_unreachable_server() {
        let _guard = lock_tests();
        assert!(!start_prefetch("", 0));
        assert!(!start_prefetch("file:///tmp/a.mp3", 0));
        assert!(!start_prefetch("ftp://example.com/a.mp3", 0));
        clear_cache_for_tests();
        assert!(start_prefetch("http://127.0.0.1:1/nothing.mp3", 65_536));
        assert!(take_prefetch("http://127.0.0.1:1/nothing.mp3").is_none());
    }

    #[test]
    fn evicts_oldest_entries_over_limit() {
        let _guard = lock_tests();
        clear_cache_for_tests();
        {
            let mut guard = cache_lock();
            let cache = guard.get_or_insert_with(|| PrefetchCache {
                map: HashMap::new(),
                order: VecDeque::new(),
            });
            for i in 0..MAX_ENTRIES {
                let url = format!("http://127.0.0.1:1/old{i}.mp3");
                let entry = Arc::new(PrefetchEntry {
                    data: Mutex::new(Vec::new()),
                    done: AtomicBool::new(true),
                    complete: AtomicBool::new(true),
                    error: Mutex::new(None),
                    keep: false,
                });
                cache.map.insert(url.clone(), entry);
                cache.order.push_back(url);
            }
        }
        let payload = vec![1u8; 100];
        let (url, handle) = spawn_server(payload, ServerMode::Range);
        assert!(start_prefetch(&url, 65_536));
        {
            let guard = cache_lock();
            let cache = guard.as_ref().unwrap();
            assert!(cache.map.len() <= MAX_ENTRIES);
            assert!(!cache.map.contains_key("http://127.0.0.1:1/old0.mp3"));
            assert!(cache.map.contains_key(&url));
        }
        let _ = take_prefetch(&url);
        handle.join().unwrap();
    }

    #[test]
    fn clears_only_persistent_playlist_entries() {
        let _guard = lock_tests();
        clear_cache_for_tests();
        {
            let mut guard = cache_lock();
            let cache = guard.get_or_insert_with(|| PrefetchCache {
                map: HashMap::new(),
                order: VecDeque::new(),
            });
            for (url, keep) in [
                ("http://127.0.0.1:1/temp.mp3", false),
                ("http://127.0.0.1:1/keep.mp3", true),
            ] {
                let entry = Arc::new(PrefetchEntry {
                    data: Mutex::new(Vec::new()),
                    done: AtomicBool::new(true),
                    complete: AtomicBool::new(true),
                    error: Mutex::new(None),
                    keep,
                });
                cache.map.insert(url.to_string(), entry);
                cache.order.push_back(url.to_string());
            }
        }
        clear_cached_tracks_internal();
        {
            let guard = cache_lock();
            let cache = guard.as_ref().unwrap();
            assert!(cache.map.contains_key("http://127.0.0.1:1/temp.mp3"));
            assert!(!cache.map.contains_key("http://127.0.0.1:1/keep.mp3"));
        }
    }

    #[test]
    fn keeps_cached_track_for_playlist_reuse() {
        let _guard = lock_tests();
        clear_cache_for_tests();
        let payload: Vec<u8> = (0..20_000).map(|i| (i % 251) as u8).collect();
        let (url, handle) = spawn_server(payload.clone(), ServerMode::Range);
        assert!(start_cache(&url, 0));
        let first = take_prefetch(&url).expect("first play");
        assert!(first.complete);
        assert_eq!(first.data, payload);
        let second = take_prefetch(&url).expect("playlist loop");
        assert_eq!(second.data, payload);
        clear_cached_tracks_internal();
        assert!(take_prefetch(&url).is_none());
        handle.join().unwrap();
    }
}
