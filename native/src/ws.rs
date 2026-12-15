//! Generic WebSocket FFI for BetterRadio station modules.
//!
//! `ws_open` returns a handle and runs a background tokio task/thread for the
//! connection; `ws_send` queues a text frame, `ws_poll` blocks for the next
//! event (JSON), and `ws_close` closes and removes the connection.

use std::collections::{BTreeMap, HashMap};
use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicI32, Ordering};
use std::sync::mpsc::{self, Receiver, RecvTimeoutError, Sender};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use futures_util::{SinkExt, StreamExt};
use serde_json::json;
use tokio_tungstenite::connect_async;
use tokio_tungstenite::tungstenite::Message;
use tokio_tungstenite::tungstenite::client::IntoClientRequest;
use tokio_tungstenite::tungstenite::http::{HeaderName, HeaderValue};

use crate::ffi::{c_str_to_string, to_c_string};

enum WsCommand {
    Text(String),
    Close,
}

struct WsInstance {
    commands: tokio::sync::mpsc::UnboundedSender<WsCommand>,
    events: Mutex<Receiver<String>>,
}

static CONNECTIONS: Mutex<Option<HashMap<i32, Arc<WsInstance>>>> = Mutex::new(None);
static NEXT_HANDLE: AtomicI32 = AtomicI32::new(1);

fn with_connections<T>(f: impl FnOnce(&mut HashMap<i32, Arc<WsInstance>>) -> T) -> T {
    let mut guard = match CONNECTIONS.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    let map = guard.get_or_insert_with(HashMap::new);
    f(map)
}

fn event_error(message: impl Into<String>) -> String {
    json!({"event": "error", "error": message.into()}).to_string()
}

fn worker(
    url: String,
    headers: BTreeMap<String, String>,
    event_tx: Sender<String>,
    mut command_rx: tokio::sync::mpsc::UnboundedReceiver<WsCommand>,
) {
    let runtime = match tokio::runtime::Builder::new_current_thread()
        .enable_all()
        .build()
    {
        Ok(rt) => rt,
        Err(e) => {
            let _ = event_tx.send(event_error(format!("tokio runtime: {e}")));
            return;
        }
    };
    runtime.block_on(async move {
        let mut request = match url.as_str().into_client_request() {
            Ok(r) => r,
            Err(e) => {
                let _ = event_tx.send(event_error(format!("invalid WebSocket request: {e}")));
                return;
            }
        };
        for (name, value) in headers {
            let header_name = match HeaderName::from_bytes(name.as_bytes()) {
                Ok(n) => n,
                Err(_) => {
                    let _ = event_tx.send(event_error(format!("invalid header name: {name}")));
                    return;
                }
            };
            let header_value = match HeaderValue::from_str(&value) {
                Ok(v) => v,
                Err(_) => {
                    let _ = event_tx.send(event_error(format!("invalid header value for {name}")));
                    return;
                }
            };
            request.headers_mut().insert(header_name, header_value);
        }

        let (mut stream, response) = match connect_async(request).await {
            Ok(pair) => pair,
            Err(e) => {
                let _ = event_tx.send(event_error(format!("connect failed: {e}")));
                return;
            }
        };
        let set_cookies: Vec<String> = response
            .headers()
            .get_all("set-cookie")
            .iter()
            .filter_map(|value| value.to_str().ok())
            .map(|value| value.to_string())
            .collect();
        let open_event = if set_cookies.is_empty() {
            json!({"event": "open"})
        } else {
            json!({"event": "open", "set_cookies": set_cookies})
        };
        let _ = event_tx.send(open_event.to_string());

        loop {
            tokio::select! {
                command = command_rx.recv() => {
                    match command {
                        Some(WsCommand::Text(text)) => {
                            if let Err(e) = stream.send(Message::Text(text.into())).await {
                                let _ = event_tx.send(event_error(format!("send failed: {e}")));
                                break;
                            }
                        }
                        Some(WsCommand::Close) | None => {
                            let _ = stream.close(None).await;
                            break;
                        }
                    }
                }
                message = stream.next() => {
                    match message {
                        Some(Ok(Message::Text(text))) => {
                            let _ = event_tx.send(json!({"event": "text", "data": text.to_string()}).to_string());
                        }
                        Some(Ok(Message::Binary(bytes))) => {
                            let text = String::from_utf8_lossy(&bytes).to_string();
                            let _ = event_tx.send(json!({"event": "binary", "data": text}).to_string());
                        }
                        Some(Ok(Message::Close(frame))) => {
                            let code = frame.as_ref().map(|f| u16::from(f.code)).unwrap_or(1000);
                            let reason = frame.as_ref().map(|f| f.reason.to_string()).unwrap_or_default();
                            let _ = event_tx.send(json!({"event": "closed", "code": code, "reason": reason}).to_string());
                            break;
                        }
                        Some(Ok(Message::Ping(payload))) => {
                            let _ = stream.send(Message::Pong(payload)).await;
                        }
                        Some(Ok(_)) => {}
                        Some(Err(e)) => {
                            let _ = event_tx.send(event_error(format!("read failed: {e}")));
                            break;
                        }
                        None => {
                            let _ = event_tx.send(json!({"event": "closed"}).to_string());
                            break;
                        }
                    }
                }
            }
        }
    });
}

#[unsafe(no_mangle)]
pub extern "C" fn ws_open(url: *const c_char, headers_json: *const c_char) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let url = c_str_to_string(url).unwrap_or_default();
        if url.trim().is_empty() {
            return 0;
        }
        let headers_text = c_str_to_string(headers_json).unwrap_or_default();
        let headers: BTreeMap<String, String> = if headers_text.trim().is_empty() {
            BTreeMap::new()
        } else {
            match serde_json::from_str(&headers_text) {
                Ok(h) => h,
                Err(_) => return 0,
            }
        };
        let (event_tx, event_rx) = mpsc::channel::<String>();
        let (command_tx, command_rx) = tokio::sync::mpsc::unbounded_channel::<WsCommand>();
        let handle = NEXT_HANDLE.fetch_add(1, Ordering::SeqCst);
        let instance = Arc::new(WsInstance {
            commands: command_tx,
            events: Mutex::new(event_rx),
        });
        with_connections(|map| {
            map.insert(handle, instance);
        });
        let spawned = std::thread::Builder::new()
            .name(format!("BetterRadioWs{handle}"))
            .spawn(move || worker(url, headers, event_tx, command_rx));
        if spawned.is_err() {
            with_connections(|map| {
                map.remove(&handle);
            });
            return 0;
        }
        handle
    }));
    result.unwrap_or(0)
}

#[unsafe(no_mangle)]
pub extern "C" fn ws_send(handle: i32, text: *const c_char) -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let text = c_str_to_string(text).unwrap_or_default();
        let instance = with_connections(|map| map.get(&handle).cloned());
        match instance {
            Some(instance) => instance.commands.send(WsCommand::Text(text)).is_ok(),
            None => false,
        }
    }));
    result.unwrap_or(false)
}

#[unsafe(no_mangle)]
pub extern "C" fn ws_close(handle: i32) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let instance = with_connections(|map| map.remove(&handle));
        if let Some(instance) = instance {
            let _ = instance.commands.send(WsCommand::Close);
        }
    }));
}

#[unsafe(no_mangle)]
pub extern "C" fn ws_poll(handle: i32, timeout_ms: i32) -> *mut c_char {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let instance = with_connections(|map| map.get(&handle).cloned());
        let Some(instance) = instance else {
            return event_error("invalid WebSocket handle");
        };
        let timeout = if timeout_ms < 0 {
            0
        } else {
            timeout_ms.min(120_000) as u64
        };
        let receiver = match instance.events.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        match receiver.recv_timeout(Duration::from_millis(timeout)) {
            Ok(event) => event,
            Err(RecvTimeoutError::Timeout) => String::new(),
            Err(RecvTimeoutError::Disconnected) => json!({"event": "closed"}).to_string(),
        }
    }));
    to_c_string(result.unwrap_or_else(|_| event_error("WebSocket panic")))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CStr;

    #[test]
    fn rejects_empty_url() {
        let empty = std::ffi::CString::new("").unwrap();
        assert_eq!(ws_open(empty.as_ptr(), empty.as_ptr()), 0);
    }

    #[test]
    fn rejects_invalid_headers_json() {
        let url = std::ffi::CString::new("ws://127.0.0.1:1/").unwrap();
        let bad = std::ffi::CString::new("{bad").unwrap();
        assert_eq!(ws_open(url.as_ptr(), bad.as_ptr()), 0);
        assert!(!ws_send(99999, url.as_ptr()));
        ws_close(99999);
    }

    #[test]
    fn poll_invalid_handle_returns_error_event() {
        let ptr = ws_poll(99999, 10);
        let text = unsafe { CStr::from_ptr(ptr).to_str().unwrap().to_string() };
        crate::ffi::free_rust_string(ptr);
        let value: serde_json::Value = serde_json::from_str(&text).unwrap();
        assert_eq!(value["event"], "error");
    }
}
