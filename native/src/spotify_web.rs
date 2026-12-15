//! Spotify playback via the official web player embedded in a hidden WebView2.
//!
//! The browser process keeps all Spotify logic (account, recommendations,
//! ads, Widevine DRM) inside the official web client. This module only:
//! - owns a hidden Tao window + WebView2 instance,
//! - injects a tiny JS controller (play/pause/next, metadata reporting),
//! - exposes a login window toggle (hidden by default, auto-hides after login),
//! - starts the WASAPI process-loopback capture thread for the WebView2 process.
//!
//! Audio is captured by [`crate::spotify_capture`] into the shared ring buffer.

use std::ffi::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::{Arc, Mutex};

use ringbuf::HeapRb;
use ringbuf::traits::Split;
use tao::dpi::LogicalSize;
use tao::event::{Event, WindowEvent};
use tao::event_loop::{ControlFlow, EventLoopBuilder, EventLoopProxy};
use tao::platform::windows::EventLoopBuilderExtWindows;
use tao::window::WindowBuilder;
use wry::{
    MemoryUsageLevel, NewWindowResponse, PageLoadEvent, WebViewBuilder, WebViewBuilderExtWindows,
    WebViewExtWindows,
};

use crate::audio::{RING_CAPACITY, StreamSource, install_audio_state, stop_playback_internal};
use crate::status::set_playback_info;
use crate::types::TrackInfo;

enum WebEvent {
    Show(bool),
    SetPlaying(bool),
    Next,
    Sync,
}

static WEB_PROXY: Mutex<Option<EventLoopProxy<WebEvent>>> = Mutex::new(None);
static WEB_STARTED: AtomicBool = AtomicBool::new(false);
static WEB_PID: AtomicU32 = AtomicU32::new(0);
static WEB_LOGGED_IN: AtomicBool = AtomicBool::new(false);
static WEB_VISIBLE: AtomicBool = AtomicBool::new(false);
static WEB_WANT_VISIBLE: AtomicBool = AtomicBool::new(false);
static WEB_WANT_PLAY: AtomicBool = AtomicBool::new(false);
static WEB_AUTO_HIDDEN: AtomicBool = AtomicBool::new(false);
static WEB_ERROR: Mutex<Option<String>> = Mutex::new(None);

const JS_INIT: &str = r#"
(function(){
  if (window.__brInit) return;
  window.__brInit = true;
  function post(o){ try { window.ipc.postMessage(JSON.stringify(o)); } catch(e) {} }
  function getBtn(){ try { return document.querySelector('[data-testid="control-button-playpause"]'); } catch(e) { return null; } }
  function isPaused(btn){ var l=((btn.getAttribute('aria-label')||btn.title||'')+'').toLowerCase(); return l.indexOf('play')>=0 || l.indexOf('воспроиз')>=0 || l.indexOf('слушать')>=0; }
  function ensurePlay(){
    try {
      var btn=getBtn();
      if (btn) { if (isPaused(btn)) btn.click(); return; }
      var pb=document.querySelector('[data-testid="play-button"]');
      if (pb) pb.click();
    } catch(e) {}
  }
  function doPause(){ try { var btn=getBtn(); if (btn && !isPaused(btn)) btn.click(); } catch(e) {} }
  function doNext(){ try { var btn=document.querySelector('[data-testid="control-button-skip-forward"]'); if (btn) btn.click(); } catch(e) {} }
  window.__brPlay=function(){ try { sessionStorage.setItem('br_play','1'); ensurePlay(); } catch(e) {} };
  window.__brPause=function(){ try { sessionStorage.setItem('br_play','0'); doPause(); } catch(e) {} };
  window.__brNext=function(){ try { doNext(); } catch(e) {} };
  setInterval(function(){
    try {
      if (sessionStorage.getItem('br_play')==='1') ensurePlay();
      else if (sessionStorage.getItem('br_play')==='0') doPause();
      var m=navigator.mediaSession && navigator.mediaSession.metadata;
      var logged=false;
      try {
        logged = !location.pathname.startsWith('/login') && !!document.querySelector('[data-testid="user-widget-link"],[data-testid="user-widget-avatar"],[data-testid="user-widget-dropdown"]');
      } catch(e) {}
      post({kind:'meta', title:(m&&m.title)||'', artist:(m&&m.artist)||'', state:(navigator.mediaSession&&navigator.mediaSession.playbackState)||'', logged:logged, url:location.href});
    } catch(e) {}
  }, 1000);
})();
"#;

const JS_PLAY: &str = "try { if (window.__brPlay) window.__brPlay(); else sessionStorage.setItem('br_play','1'); } catch(e) {}";
const JS_PAUSE: &str = "try { if (window.__brPause) window.__brPause(); else sessionStorage.setItem('br_play','0'); } catch(e) {}";
const JS_NEXT: &str = "try { if (window.__brNext) window.__brNext(); } catch(e) {}";

fn send_event(ev: WebEvent) -> bool {
    let guard = match WEB_PROXY.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    if let Some(proxy) = guard.as_ref() {
        proxy.send_event(ev).is_ok()
    } else {
        false
    }
}

fn handle_ipc(msg: String) {
    let json: serde_json::Value = match serde_json::from_str(&msg) {
        Ok(v) => v,
        Err(_) => return,
    };
    if json.get("kind").and_then(|v| v.as_str()) != Some("meta") {
        return;
    }

    let logged = json
        .get("logged")
        .and_then(|v| v.as_bool())
        .unwrap_or(false);
    if logged {
        WEB_LOGGED_IN.store(true, Ordering::SeqCst);
        if !WEB_AUTO_HIDDEN.swap(true, Ordering::SeqCst) {
            WEB_WANT_VISIBLE.store(false, Ordering::SeqCst);
            send_event(WebEvent::Show(false));
        }
    }

    if !crate::audio::is_spotify_web_active() {
        return;
    }

    let title = json.get("title").and_then(|v| v.as_str()).unwrap_or("");
    let artist = json.get("artist").and_then(|v| v.as_str()).unwrap_or("");
    if title.is_empty() {
        return;
    }

    let info = TrackInfo {
        id: String::new(),
        title: title.to_string(),
        artist: artist.to_string(),
        url: String::new(),
        extension: "",
    };
    set_playback_info("playing", None, Some(&info));
}

pub fn ensure_webview() {
    if WEB_STARTED.swap(true, Ordering::SeqCst) {
        return;
    }
    let res = std::thread::Builder::new()
        .name("BetterRadioWebView".to_string())
        .spawn(|| {
            if let Err(e) = webview_thread_main() {
                {
                    let mut err = match WEB_ERROR.lock() {
                        Ok(g) => g,
                        Err(e) => e.into_inner(),
                    };
                    *err = Some(e.clone());
                }
                set_playback_info("error", Some(format!("WebView2: {e}")), None);
            }
        });
    if res.is_err() {
        WEB_STARTED.store(false, Ordering::SeqCst);
    }
}

fn webview_thread_main() -> Result<(), String> {
    let mut event_loop_builder = EventLoopBuilder::<WebEvent>::with_user_event();
    event_loop_builder.with_any_thread(true);
    let event_loop = event_loop_builder.build();
    let proxy_main = event_loop.create_proxy();
    let proxy_load = event_loop.create_proxy();

    {
        let mut guard = match WEB_PROXY.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        *guard = Some(proxy_main.clone());
    }

    let window = WindowBuilder::new()
        .with_title("BetterRadio Spotify")
        .with_inner_size(LogicalSize::new(1100.0, 760.0))
        .with_visible(false)
        .with_focused(false)
        .build(&event_loop)
        .map_err(|e| format!("window: {e}"))?;

    let url = std::env::var("BETTERRADIO_SPOTIFY_URL")
        .unwrap_or_else(|_| "https://open.spotify.com/collection/tracks".to_string());

    let user_data = std::env::temp_dir()
        .join("BetterRadio")
        .join("SpotifyWebView2");
    std::fs::create_dir_all(&user_data).map_err(|e| format!("user data dir: {e}"))?;

    let builder = WebViewBuilder::new()
        .with_url(url)
        .with_autoplay(true)
        .with_additional_browser_args(
            "--autoplay-policy=no-user-gesture-required \
             --disable-features=CalculateNativeWinOcclusion \
             --disable-background-timer-throttling \
             --disable-renderer-backgrounding \
             --disable-backgrounding-occluded-windows",
        )
        .with_initialization_script(JS_INIT)
        .with_ipc_handler(|req| {
            handle_ipc(req.body().to_string());
        })
        .with_on_page_load_handler(move |event, _url| {
            if matches!(event, PageLoadEvent::Finished) {
                let _ = proxy_load.send_event(WebEvent::Sync);
            }
        })
        .with_new_window_req_handler(|_url, _features| NewWindowResponse::Allow);

    let webview = builder
        .build(&window)
        .map_err(|e| format!("WebView2 build failed: {e}"))?;

    let mut pid: u32 = 0;
    unsafe {
        webview
            .webview()
            .BrowserProcessId(&mut pid)
            .map_err(|e| format!("BrowserProcessId: {e}"))?;
    }
    if pid == 0 {
        return Err("WebView2 process id is 0".to_string());
    }
    WEB_PID.store(pid, Ordering::SeqCst);

    if WEB_WANT_VISIBLE.load(Ordering::SeqCst) {
        let _ = proxy_main.send_event(WebEvent::Show(true));
    }

    event_loop.run(move |event, _, control_flow| {
        *control_flow = ControlFlow::Wait;
        match event {
            Event::UserEvent(ev) => match ev {
                WebEvent::Show(visible) => {
                    window.set_visible(visible);
                    if visible {
                        window.set_focus();
                    }
                    WEB_VISIBLE.store(visible, Ordering::SeqCst);
                }
                WebEvent::SetPlaying(play) => {
                    let js = if play { JS_PLAY } else { JS_PAUSE };
                    let _ = webview.evaluate_script(js);
                    // В паузе/вне 86–88 снижаем потребление памяти WebView2
                    let _ = webview.set_memory_usage_level(if play {
                        MemoryUsageLevel::Normal
                    } else {
                        MemoryUsageLevel::Low
                    });
                }
                WebEvent::Next => {
                    let _ = webview.evaluate_script(JS_NEXT);
                }
                WebEvent::Sync => {
                    let js = if WEB_WANT_PLAY.load(Ordering::SeqCst) {
                        JS_PLAY
                    } else {
                        JS_PAUSE
                    };
                    let _ = webview.evaluate_script(js);
                }
            },
            Event::WindowEvent {
                event: WindowEvent::CloseRequested,
                ..
            } => {
                window.set_visible(false);
                WEB_VISIBLE.store(false, Ordering::SeqCst);
            }
            _ => {}
        }
    });
}

// ===================================================================
// FFI
// ===================================================================

/// Starts Spotify playback through the hidden official web player (Plan Z).
///
/// The argument is kept for ABI compatibility with older C# builds and is
/// ignored: authentication happens inside the WebView2 web session.
#[unsafe(no_mangle)]
pub extern "C" fn start_spotify_station(_token: *const c_char) -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        stop_playback_internal();

        let rb = HeapRb::<f32>::new(RING_CAPACITY);
        let (producer, consumer) = rb.split();

        let playing = Arc::new(AtomicBool::new(true));
        let stop = Arc::new(AtomicBool::new(false));
        let skip = Arc::new(AtomicBool::new(false));

        set_playback_info("connecting", None, None);

        ensure_webview();
        WEB_WANT_PLAY.store(true, Ordering::SeqCst);
        send_event(WebEvent::SetPlaying(true));

        let stop_clone = stop.clone();
        let skip_clone = skip.clone();
        let _ = std::thread::Builder::new()
            .name("BetterRadioSpotifyCapture".to_string())
            .spawn(move || {
                crate::spotify_capture::start_capture_worker(producer, stop_clone, skip_clone);
            });

        install_audio_state(consumer, playing, stop, skip, StreamSource::SpotifyWeb);
        true
    }));
    result.unwrap_or(false)
}

/// Skips to the next track in the official web player.
pub fn skip_next() -> bool {
    if !WEB_STARTED.load(Ordering::SeqCst) {
        return false;
    }
    send_event(WebEvent::Next)
}

/// Pauses the web player and lowers WebView2 memory usage.
pub fn notify_pause() {
    WEB_WANT_PLAY.store(false, Ordering::SeqCst);
    if WEB_STARTED.load(Ordering::SeqCst) {
        send_event(WebEvent::SetPlaying(false));
    }
}

/// Shows or hides the login window. Returns the new visibility state.
#[unsafe(no_mangle)]
pub extern "C" fn spotify_web_toggle_window() -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        ensure_webview();
        let new_visibility = !WEB_VISIBLE.load(Ordering::SeqCst);
        WEB_WANT_VISIBLE.store(new_visibility, Ordering::SeqCst);
        send_event(WebEvent::Show(new_visibility));
        new_visibility
    }));
    result.unwrap_or(false)
}

/// Starts the hidden WebView2 environment if it is not running yet.
#[unsafe(no_mangle)]
pub extern "C" fn spotify_web_start() -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        ensure_webview();
        true
    }));
    result.unwrap_or(false)
}

/// Returns true when the web player has an authenticated Spotify session.
#[unsafe(no_mangle)]
pub extern "C" fn spotify_web_logged_in() -> bool {
    WEB_LOGGED_IN.load(Ordering::SeqCst)
}

pub(crate) fn web_process_id() -> u32 {
    WEB_PID.load(Ordering::SeqCst)
}

pub(crate) fn web_error() -> Option<String> {
    let guard = match WEB_ERROR.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    guard.clone()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ignores_malformed_ipc_messages() {
        handle_ipc("not json".to_string());
        handle_ipc("{\"kind\":\"other\"}".to_string());
        handle_ipc("{\"kind\":\"meta\",\"logged\":false}".to_string());
    }

    #[test]
    fn detects_logged_in_flag_from_ipc() {
        WEB_LOGGED_IN.store(false, Ordering::SeqCst);
        WEB_AUTO_HIDDEN.store(true, Ordering::SeqCst);
        handle_ipc("{\"kind\":\"meta\",\"logged\":true}".to_string());
        assert!(WEB_LOGGED_IN.load(Ordering::SeqCst));
        WEB_LOGGED_IN.store(false, Ordering::SeqCst);
    }
}
