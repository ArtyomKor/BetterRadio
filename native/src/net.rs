//! Generic HTTP FFI for BetterRadio station modules.
//!
//! Exposes two functions to C#:
//! - `http_request` — synchronous HTTP request using reqwest/native-tls (OS TLS
//!   stack, supports TLS 1.3 where available), returning JSON
//!   `{ok,status,body,error,headers}`;
//! - `http_wait_callback` — one-shot loopback HTTP callback listener for OAuth
//!   desktop flows, returning `{ok,method,path,query,target,error}`.

use std::collections::BTreeMap;
use std::io::{Read, Write};
use std::net::TcpListener;
use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::Mutex;
use std::time::{Duration, Instant};

use reqwest::blocking::Client;
use reqwest::header::{CONTENT_TYPE, HeaderName, HeaderValue, SET_COOKIE};
use serde::Serialize;

use crate::ffi::{c_str_to_string, to_c_string};

static HTTP_CLIENT: Mutex<Option<Client>> = Mutex::new(None);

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

#[derive(Serialize)]
struct CallbackResult {
    ok: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    error: Option<String>,
    method: String,
    path: String,
    query: String,
    target: String,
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

fn callback_error(message: impl Into<String>) -> String {
    let result = CallbackResult {
        ok: false,
        error: Some(message.into()),
        method: String::new(),
        path: String::new(),
        query: String::new(),
        target: String::new(),
    };
    serde_json::to_string(&result)
        .unwrap_or_else(|_| "{\"ok\":false,\"error\":\"serialize failed\"}".to_string())
}

fn client() -> Result<Client, String> {
    let mut guard = match HTTP_CLIENT.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    if let Some(existing) = guard.as_ref() {
        return Ok(existing.clone());
    }
    let built = Client::builder()
        .connect_timeout(Duration::from_secs(15))
        .timeout(Duration::from_secs(30))
        .user_agent("BetterRadio/1.0 (radio_core)")
        .build()
        .map_err(|e| format!("HTTP client build failed: {}", e))?;
    *guard = Some(built.clone());
    Ok(built)
}

fn parse_headers(headers_json: &str) -> Result<BTreeMap<String, String>, String> {
    if headers_json.trim().is_empty() {
        return Ok(BTreeMap::new());
    }
    serde_json::from_str::<BTreeMap<String, String>>(headers_json)
        .map_err(|e| format!("Invalid headers JSON: {}", e))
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
        let headers = match parse_headers(&headers_text) {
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
        for (name, value) in headers {
            let header_name = match HeaderName::from_bytes(name.as_bytes()) {
                Ok(n) => n,
                Err(_) => return http_error(format!("Invalid header name: {}", name)),
            };
            let header_value = match HeaderValue::from_str(&value) {
                Ok(v) => v,
                Err(_) => return http_error(format!("Invalid header value for {}", name)),
            };
            request = request.header(header_name, header_value);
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

#[unsafe(no_mangle)]
pub extern "C" fn http_wait_callback(port: i32, timeout_ms: i32) -> *mut c_char {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if !(1..=65535).contains(&port) {
            return callback_error("Invalid callback port");
        }
        let timeout = if timeout_ms <= 0 {
            300_000
        } else {
            timeout_ms.clamp(1_000, 600_000) as u64
        };
        let listener = match TcpListener::bind(("127.0.0.1", port as u16)) {
            Ok(l) => l,
            Err(e) => return callback_error(format!("Failed to bind 127.0.0.1:{}: {}", port, e)),
        };
        if let Err(e) = listener.set_nonblocking(true) {
            return callback_error(format!("Failed to set listener nonblocking: {}", e));
        }
        let deadline = Instant::now() + Duration::from_millis(timeout);
        loop {
            if Instant::now() >= deadline {
                return callback_error("Callback timeout");
            }
            match listener.accept() {
                Ok((mut stream, _peer)) => {
                    let _ = stream.set_read_timeout(Some(Duration::from_secs(3)));
                    let _ = stream.set_write_timeout(Some(Duration::from_secs(3)));
                    let mut buffer = [0u8; 8192];
                    let read = stream.read(&mut buffer).unwrap_or(0);
                    let request = String::from_utf8_lossy(&buffer[..read]).to_string();
                    let first_line = request.lines().next().unwrap_or("").trim();
                    let mut parts = first_line.split_whitespace();
                    let method = parts.next().unwrap_or("").to_string();
                    let target = parts.next().unwrap_or("").to_string();
                    let mut path = target.clone();
                    let mut query = String::new();
                    if let Some(q) = target.find('?') {
                        path = target[..q].to_string();
                        query = target[q + 1..].to_string();
                    }
                    let body = "OK. You can close this window.";
                    let response = format!(
                        "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
                        body.len(),
                        body
                    );
                    let _ = stream.write_all(response.as_bytes());
                    let _ = stream.flush();
                    let result = CallbackResult {
                        ok: true,
                        error: None,
                        method,
                        path,
                        query,
                        target,
                    };
                    return serde_json::to_string(&result)
                        .unwrap_or_else(|_| callback_error("Callback serialization failed"));
                }
                Err(e) if e.kind() == std::io::ErrorKind::WouldBlock => {
                    std::thread::sleep(Duration::from_millis(50));
                }
                Err(e) => return callback_error(format!("Callback accept failed: {}", e)),
            }
        }
    }));
    to_c_string(result.unwrap_or_else(|_| callback_error("Callback panic")))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::{CStr, CString};
    use std::io::Write;
    use std::net::TcpStream;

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

    #[test]
    fn waits_for_callback_request() {
        let probe = TcpListener::bind(("127.0.0.1", 0)).unwrap();
        let port = probe.local_addr().unwrap().port();
        drop(probe);

        let client = std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(120));
            let mut stream = TcpStream::connect(("127.0.0.1", port)).unwrap();
            let _ = stream
                .write_all(b"GET /callback?code=abc&state=xyz HTTP/1.1\r\nHost: localhost\r\n\r\n");
        });

        let ptr = http_wait_callback(port as i32, 5000);
        let text = unsafe { CStr::from_ptr(ptr).to_str().unwrap().to_string() };
        crate::ffi::free_rust_string(ptr);
        client.join().unwrap();

        let value: serde_json::Value = serde_json::from_str(&text).unwrap();
        assert_eq!(value["ok"], true);
        assert_eq!(value["method"], "GET");
        assert_eq!(value["path"], "/callback");
        assert_eq!(value["query"], "code=abc&state=xyz");
    }
}
