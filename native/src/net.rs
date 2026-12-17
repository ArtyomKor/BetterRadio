//! Generic HTTP FFI for BetterRadio station modules.
//!
//! Exposes:
//! - `http_request` — synchronous HTTP request using reqwest/native-tls (OS TLS
//!   stack, supports TLS 1.3 where available), returning JSON
//!   `{ok,status,body,error,headers}`;
//! - `http_stream_open/read/close` — streaming HTTP responses (used by the
//!   YouTube TV receiver).

use std::collections::{BTreeMap, HashMap};
use std::io::Read;
use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicBool, AtomicI64, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::time::Duration;

use reqwest::blocking::Client;
use reqwest::header::{CONTENT_TYPE, HeaderValue, SET_COOKIE};
use serde::Serialize;

use crate::ffi::{c_str_to_string, to_c_string};
use crate::http::{build_client, parse_header_map};

static HTTP_CLIENT: Mutex<Option<Client>> = Mutex::new(None);
static STREAM_HTTP_CLIENT: Mutex<Option<Client>> = Mutex::new(None);

struct StreamState {
    bytes: Vec<u8>,
    done: bool,
    error: Option<String>,
}

struct HttpStreamEntry {
    state: Mutex<StreamState>,
    cond: Condvar,
    cancel: Arc<AtomicBool>,
}

static HTTP_STREAMS_LOCK: Mutex<Option<HashMap<i64, Arc<HttpStreamEntry>>>> = Mutex::new(None);
static NEXT_STREAM_ID: AtomicI64 = AtomicI64::new(1);

#[derive(Serialize)]
struct HttpRequestResult {
    ok: bool,
    status: u16,
    body: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    error: Option<String>,
    #[serde(skip_serializing_if = "BTreeMap::is_empty")]
    headers: BTreeMap<String, String>,
    #[serde(skip_serializing_if = "Vec::is_empty")]
    set_cookies: Vec<String>,
}

fn http_error(message: impl Into<String>) -> String {
    let result = HttpRequestResult {
        ok: false,
        status: 0,
        body: String::new(),
        error: Some(message.into()),
        headers: BTreeMap::new(),
        set_cookies: Vec::new(),
    };
    serde_json::to_string(&result).unwrap_or_else(|_| {
        "{\"ok\":false,\"status\":0,\"body\":\"\",\"error\":\"serialize failed\"}".to_string()
    })
}

fn client() -> Result<Client, String> {
    let mut guard = match HTTP_CLIENT.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    if let Some(existing) = guard.as_ref() {
        return Ok(existing.clone());
    }
    let built = build_client(
        15,
        Some(Duration::from_secs(30)),
        Some("BetterRadio/1.0 (radio_core)"),
    )?;
    *guard = Some(built.clone());
    Ok(built)
}

fn stream_client() -> Result<Client, String> {
    let mut guard = match STREAM_HTTP_CLIENT.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    if let Some(existing) = guard.as_ref() {
        return Ok(existing.clone());
    }
    let built = build_client(15, None, Some("BetterRadio/1.0 (radio_core)"))?;
    *guard = Some(built.clone());
    Ok(built)
}

#[unsafe(no_mangle)]
pub extern "C" fn http_request(
    method: *const c_char,
    url: *const c_char,
    headers_json: *const c_char,
    body: *const c_char,
    content_type: *const c_char,
    timeout_ms: i32,
) -> *mut c_char {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let method_text = c_str_to_string(method).unwrap_or_default();
        let method_text = if method_text.trim().is_empty() {
            "GET".to_string()
        } else {
            method_text.trim().to_uppercase()
        };
        let url_text = c_str_to_string(url).unwrap_or_default();
        if url_text.trim().is_empty() {
            return http_error("URL is empty");
        }
        let headers_text = c_str_to_string(headers_json).unwrap_or_default();
        let body_text = c_str_to_string(body).unwrap_or_default();
        let content_type_text = c_str_to_string(content_type).unwrap_or_default();

        let reqwest_method = match reqwest::Method::from_bytes(method_text.as_bytes()) {
            Ok(m) => m,
            Err(_) => return http_error(format!("Invalid HTTP method: {}", method_text)),
        };
        let headers = match parse_header_map(&headers_text) {
            Ok(h) => h,
            Err(e) => return http_error(e),
        };
        let timeout = if timeout_ms <= 0 {
            15_000
        } else {
            timeout_ms.clamp(1_000, 120_000) as u64
        };

        let client = match client() {
            Ok(c) => c,
            Err(e) => return http_error(e),
        };

        let mut request = client
            .request(reqwest_method, &url_text)
            .timeout(Duration::from_millis(timeout));
        if !content_type_text.trim().is_empty() {
            match HeaderValue::from_str(content_type_text.trim()) {
                Ok(v) => {
                    request = request.header(CONTENT_TYPE, v);
                }
                Err(_) => return http_error("Invalid Content-Type header"),
            }
        }
        for (name, value) in headers.iter() {
            request = request.header(name.clone(), value.clone());
        }
        if !body_text.is_empty() || !content_type_text.trim().is_empty() {
            request = request.body(body_text);
        }

        let response = match request.send() {
            Ok(r) => r,
            Err(e) => return http_error(format!("HTTP request failed: {}", e)),
        };
        let status = response.status().as_u16();
        let set_cookies: Vec<String> = response
            .headers()
            .get_all(SET_COOKIE)
            .iter()
            .filter_map(|value| value.to_str().ok())
            .map(|value| value.to_string())
            .collect();
        let mut header_map = BTreeMap::new();
        for (name, value) in response.headers() {
            if let Ok(text) = value.to_str() {
                let key = name.as_str().to_string();
                header_map
                    .entry(key)
                    .and_modify(|existing: &mut String| {
                        existing.push_str(", ");
                        existing.push_str(text);
                    })
                    .or_insert_with(|| text.to_string());
            }
        }
        match response.text() {
            Ok(body) => {
                let result = HttpRequestResult {
                    ok: true,
                    status,
                    body,
                    error: None,
                    headers: header_map,
                    set_cookies,
                };
                serde_json::to_string(&result)
                    .unwrap_or_else(|_| http_error("Response serialization failed"))
            }
            Err(e) => http_error(format!("Failed to read HTTP response body: {}", e)),
        }
    }));
    to_c_string(result.unwrap_or_else(|_| http_error("HTTP panic")))
}

fn stream_error(message: impl Into<String>) -> String {
    let text = message.into();
    serde_json::json!({
        "ok": false,
        "chunk": "",
        "done": true,
        "error": text
    })
    .to_string()
}

fn take_utf8_prefix(bytes: &mut Vec<u8>) -> String {
    if bytes.is_empty() {
        return String::new();
    }
    match std::str::from_utf8(bytes) {
        Ok(text) => {
            let out = text.to_string();
            bytes.clear();
            out
        }
        Err(err) => {
            let valid = err.valid_up_to();
            if valid > 0 {
                let out = String::from_utf8_lossy(&bytes[..valid]).to_string();
                bytes.drain(..valid);
                return out;
            }
            if err.error_len().is_some() {
                let out = String::from_utf8_lossy(&bytes[..1]).to_string();
                bytes.drain(..1);
                return out;
            }
            String::new()
        }
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn http_stream_open(
    method: *const c_char,
    url: *const c_char,
    headers_json: *const c_char,
    body: *const c_char,
    content_type: *const c_char,
    timeout_ms: i32,
) -> i64 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let method_text = c_str_to_string(method).unwrap_or_default();
        let method_text = if method_text.trim().is_empty() {
            "GET".to_string()
        } else {
            method_text.trim().to_uppercase()
        };
        let url_text = c_str_to_string(url).unwrap_or_default();
        if url_text.trim().is_empty() {
            return 0;
        }
        let headers_text = c_str_to_string(headers_json).unwrap_or_default();
        let body_text = c_str_to_string(body).unwrap_or_default();
        let content_type_text = c_str_to_string(content_type).unwrap_or_default();
        let reqwest_method = match reqwest::Method::from_bytes(method_text.as_bytes()) {
            Ok(m) => m,
            Err(_) => return 0,
        };
        let headers = match parse_header_map(&headers_text) {
            Ok(h) => h,
            Err(_) => return 0,
        };
        let client = match stream_client() {
            Ok(c) => c,
            Err(_) => return 0,
        };
        let mut request = client.request(reqwest_method, &url_text);
        if timeout_ms > 0 {
            request = request.timeout(Duration::from_millis(timeout_ms as u64));
        }
        if !content_type_text.trim().is_empty() {
            match HeaderValue::from_str(content_type_text.trim()) {
                Ok(v) => request = request.header(CONTENT_TYPE, v),
                Err(_) => return 0,
            }
        }
        for (name, value) in headers.iter() {
            request = request.header(name.clone(), value.clone());
        }
        if !body_text.is_empty() || !content_type_text.trim().is_empty() {
            request = request.body(body_text);
        }

        let entry = Arc::new(HttpStreamEntry {
            state: Mutex::new(StreamState {
                bytes: Vec::new(),
                done: false,
                error: None,
            }),
            cond: Condvar::new(),
            cancel: Arc::new(AtomicBool::new(false)),
        });
        let id = NEXT_STREAM_ID.fetch_add(1, Ordering::SeqCst);
        {
            let mut guard = HTTP_STREAMS_LOCK.lock().unwrap_or_else(|e| e.into_inner());
            guard
                .get_or_insert_with(HashMap::new)
                .insert(id, entry.clone());
        }
        let worker_entry = entry.clone();
        let spawn_result = std::thread::Builder::new()
            .name("BetterRadioHttpStream".to_string())
            .spawn(move || {
                let run = || -> Result<(), String> {
                    let mut response = request
                        .send()
                        .map_err(|e| format!("HTTP request failed: {}", e))?;
                    let status = response.status();
                    if !status.is_success() {
                        return Err(format!("HTTP {}", status.as_u16()));
                    }
                    let mut buf = [0u8; 8192];
                    loop {
                        if worker_entry.cancel.load(Ordering::SeqCst) {
                            break;
                        }
                        match response.read(&mut buf) {
                            Ok(0) => break,
                            Ok(n) => {
                                let mut state =
                                    worker_entry.state.lock().unwrap_or_else(|e| e.into_inner());
                                state.bytes.extend_from_slice(&buf[..n]);
                                worker_entry.cond.notify_all();
                            }
                            Err(e) => {
                                return Err(format!("HTTP stream read failed: {}", e));
                            }
                        }
                    }
                    Ok(())
                };
                let error = run().err();
                {
                    let mut state = worker_entry.state.lock().unwrap_or_else(|e| e.into_inner());
                    if error.is_some() {
                        state.error = error;
                    }
                    state.done = true;
                }
                worker_entry.cond.notify_all();
            });
        if spawn_result.is_err() {
            let mut guard = HTTP_STREAMS_LOCK.lock().unwrap_or_else(|e| e.into_inner());
            if let Some(map) = guard.as_mut() {
                map.remove(&id);
            }
            return 0;
        }
        id
    }));
    result.unwrap_or(0)
}

#[unsafe(no_mangle)]
pub extern "C" fn http_stream_read(handle: i64, timeout_ms: i32) -> *mut c_char {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let entry = {
            let guard = HTTP_STREAMS_LOCK.lock().unwrap_or_else(|e| e.into_inner());
            match guard.as_ref().and_then(|map| map.get(&handle)) {
                Some(entry) => entry.clone(),
                None => return stream_error("invalid stream handle"),
            }
        };
        let timeout = if timeout_ms <= 0 {
            500
        } else {
            timeout_ms.clamp(50, 5000) as u64
        };
        let mut state = entry.state.lock().unwrap_or_else(|e| e.into_inner());
        if state.bytes.is_empty() && !state.done {
            let (guard, _) = entry
                .cond
                .wait_timeout(state, Duration::from_millis(timeout))
                .unwrap_or_else(|e| e.into_inner());
            state = guard;
        }
        if let Some(error) = state.error.clone() {
            return stream_error(error);
        }
        let chunk = take_utf8_prefix(&mut state.bytes);
        let done = state.done;
        serde_json::json!({
            "ok": true,
            "chunk": chunk,
            "done": done
        })
        .to_string()
    }));
    to_c_string(result.unwrap_or_else(|_| stream_error("HTTP stream panic")))
}

#[unsafe(no_mangle)]
pub extern "C" fn http_stream_close(handle: i64) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let entry = {
            let mut guard = HTTP_STREAMS_LOCK.lock().unwrap_or_else(|e| e.into_inner());
            guard.as_mut().and_then(|map| map.remove(&handle))
        };
        if let Some(entry) = entry {
            entry.cancel.store(true, Ordering::SeqCst);
        }
    }));
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::{CStr, CString};
    use std::io::Write;
    use std::net::TcpListener;

    fn call_request(
        method: &str,
        url: &str,
        headers: &str,
        body: &str,
        content_type: &str,
    ) -> serde_json::Value {
        let method_c = CString::new(method).unwrap();
        let url_c = CString::new(url).unwrap();
        let headers_c = CString::new(headers).unwrap();
        let body_c = CString::new(body).unwrap();
        let content_type_c = CString::new(content_type).unwrap();
        let ptr = http_request(
            method_c.as_ptr(),
            url_c.as_ptr(),
            headers_c.as_ptr(),
            body_c.as_ptr(),
            content_type_c.as_ptr(),
            5000,
        );
        let text = unsafe { CStr::from_ptr(ptr).to_str().unwrap().to_string() };
        crate::ffi::free_rust_string(ptr);
        serde_json::from_str(&text).unwrap()
    }

    #[test]
    fn rejects_empty_url_and_invalid_headers() {
        let value = call_request("GET", "", "", "", "");
        assert_eq!(value["ok"], false);
        assert!(value["error"].as_str().unwrap().contains("URL"));

        let value = call_request("GET", "http://127.0.0.1:1/", "{bad", "", "");
        assert_eq!(value["ok"], false);
        assert!(value["error"].as_str().unwrap().contains("headers"));
    }

    #[test]
    fn rejects_invalid_method_header_and_content_type() {
        let method = call_request("BAD METHOD", "http://127.0.0.1:1/", "", "", "");
        assert_eq!(method["ok"], false);
        let header = call_request(
            "GET",
            "http://127.0.0.1:1/",
            "{\"Bad Header\":\"x\"}",
            "",
            "",
        );
        assert_eq!(header["ok"], false);
        let content = call_request("POST", "http://127.0.0.1:1/", "", "x", "bad\r\ncontent");
        assert_eq!(content["ok"], false);
    }

    #[test]
    fn performs_local_get_and_post() {
        let listener = TcpListener::bind(("127.0.0.1", 0)).unwrap();
        let addr = listener.local_addr().unwrap();
        let server = std::thread::spawn(move || {
            for _ in 0..2 {
                let (mut stream, _) = listener.accept().unwrap();
                let mut buf = [0u8; 4096];
                let n = stream.read(&mut buf).unwrap();
                let request = String::from_utf8_lossy(&buf[..n]).to_string();
                let body = if request.starts_with("POST") {
                    "posted"
                } else {
                    "hello"
                };
                let response = format!(
                    "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {}\r\nX-Test: yes\r\nSet-Cookie: session=abc; Path=/; HttpOnly\r\nSet-Cookie: theme=dark; Path=/\r\nConnection: close\r\n\r\n{}",
                    body.len(),
                    body
                );
                let _ = stream.write_all(response.as_bytes());
            }
        });

        let base = format!("http://{}", addr);
        let get = call_request("GET", &format!("{}/get", base), "", "", "");
        assert_eq!(get["ok"], true);
        assert_eq!(get["status"], 200);
        assert_eq!(get["body"], "hello");
        assert_eq!(get["headers"]["x-test"], "yes");
        assert_eq!(get["set_cookies"].as_array().unwrap().len(), 2);
        assert_eq!(get["set_cookies"][0], "session=abc; Path=/; HttpOnly");
        assert_eq!(get["set_cookies"][1], "theme=dark; Path=/");

        let post = call_request(
            "POST",
            &format!("{}/post", base),
            r#"{"X-Custom":"abc"}"#,
            "a=1",
            "application/x-www-form-urlencoded",
        );
        assert_eq!(post["ok"], true);
        assert_eq!(post["status"], 200);
        assert_eq!(post["body"], "posted");
        server.join().unwrap();
    }
}
