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

use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::{Arc, Mutex};

use ringbuf::HeapRb;
use ringbuf::traits::Split;
use tao::dpi::LogicalSize;
use tao::event::{Event, WindowEvent};
use tao::event_loop::{ControlFlow, EventLoopBuilder, EventLoopProxy};
use tao::platform::windows::{
    EventLoopBuilderExtWindows, WindowBuilderExtWindows, WindowExtWindows,
};
use tao::window::WindowBuilder;
use windows::Win32::Foundation::HWND;
use windows::Win32::System::Threading::GetCurrentProcessId;
use windows::Win32::UI::WindowsAndMessaging::{
    FindWindowW, GWL_EXSTYLE, GetForegroundWindow, GetWindowLongPtrW, GetWindowThreadProcessId,
    IsIconic, IsWindowVisible, SW_HIDE, SW_RESTORE, SW_SHOWNOACTIVATE, SetForegroundWindow,
    SetWindowLongPtrW, ShowWindow, ShowWindowAsync, WS_EX_APPWINDOW, WS_EX_NOACTIVATE,
    WS_EX_TOOLWINDOW,
};
use windows::core::{PCWSTR, w};
use wry::{
    MemoryUsageLevel, NewWindowResponse, PageLoadEvent, WebContext, WebViewBuilder,
    WebViewBuilderExtWindows, WebViewExtWindows,
};

use crate::audio::{RING_CAPACITY, StreamSource, install_audio_state, stop_playback_internal};
use crate::ffi::to_c_string;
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
static WEB_CHECK_DONE: AtomicBool = AtomicBool::new(false);
static WEB_VISIBLE: AtomicBool = AtomicBool::new(false);
static WEB_WANT_VISIBLE: AtomicBool = AtomicBool::new(false);
static WEB_WANT_PLAY: AtomicBool = AtomicBool::new(false);
static WEB_AUTO_HIDDEN: AtomicBool = AtomicBool::new(false);
static WEB_ERROR: Mutex<Option<String>> = Mutex::new(None);
static WEB_SDK_MODE: AtomicBool = AtomicBool::new(false);
static WEB_SDK_TOKEN: Mutex<String> = Mutex::new(String::new());
static WEB_SDK_DEVICE_ID: Mutex<String> = Mutex::new(String::new());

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

fn build_sdk_html(token: &str) -> String {
    let token_json = serde_json::to_string(token).unwrap_or_else(|_| "\"\"".to_string());
    format!(
        r#"<!DOCTYPE html>
<html><head><meta charset="utf-8"><title>BetterRadio Spotify</title>
<script src="https://sdk.scdn.co/spotify-player.js"></script>
</head><body><script>
function post(o){{ try {{ window.ipc.postMessage(JSON.stringify(o)); }} catch(e) {{}} }}
window.onSpotifyWebPlaybackSDKReady = function() {{
  var token = {token_json};
  var player = new Spotify.Player({{
    name: 'BetterRadio',
    getOAuthToken: function(cb) {{ cb(token); }},
    volume: 1.0
  }});
  window.__brSdkPlayer = player;
  player.addListener('ready', function(data) {{
    post({{kind:'sdk_ready', device_id: data.device_id}});
  }});
  player.addListener('not_ready', function(data) {{
    post({{kind:'sdk_error', message: 'not_ready ' + data.device_id}});
  }});
  player.addListener('player_state_changed', function(state) {{
    if (!state || !state.track_window || !state.track_window.current_track) return;
    var t = state.track_window.current_track;
    var artist = (t.artists || []).map(function(a) {{ return a.name; }}).join(', ');
    post({{kind:'meta', title: t.name || '', artist: artist, state: state.paused ? 'paused' : 'playing', logged: true}});
  }});
  ['initialization_error','authentication_error','account_error','playback_error'].forEach(function(ev) {{
    player.addListener(ev, function(err) {{
      post({{kind:'sdk_error', message: ev + ': ' + ((err && err.message) || '')}});
    }});
  }});
  player.connect();
}};
window.__brPlay = function() {{ try {{ if (window.__brSdkPlayer) window.__brSdkPlayer.resume(); }} catch(e) {{}} }};
window.__brPause = function() {{ try {{ if (window.__brSdkPlayer) window.__brSdkPlayer.pause(); }} catch(e) {{}} }};
window.__brNext = function() {{ try {{ if (window.__brSdkPlayer) window.__brSdkPlayer.nextTrack(); }} catch(e) {{}} }};
</script></body></html>"#
    )
}

fn handle_ipc(msg: String) {
    let json: serde_json::Value = match serde_json::from_str(&msg) {
        Ok(v) => v,
        Err(_) => return,
    };
    let kind = json.get("kind").and_then(|v| v.as_str()).unwrap_or("");
    if kind == "sdk_ready" {
        let device_id = json
            .get("device_id")
            .and_then(|v| v.as_str())
            .unwrap_or("")
            .to_string();
        if !device_id.is_empty() {
            let mut guard = match WEB_SDK_DEVICE_ID.lock() {
                Ok(g) => g,
                Err(e) => e.into_inner(),
            };
            *guard = device_id;
        }
        WEB_CHECK_DONE.store(true, Ordering::SeqCst);
        return;
    }
    if kind == "sdk_error" {
        let message = json
            .get("message")
            .and_then(|v| v.as_str())
            .unwrap_or("Spotify Web Playback SDK error")
            .to_string();
        {
            let mut err = match WEB_ERROR.lock() {
                Ok(g) => g,
                Err(e) => e.into_inner(),
            };
            *err = Some(message.clone());
        }
        set_playback_info("error", Some(message), None);
        return;
    }
    if kind != "meta" {
        return;
    }
    WEB_CHECK_DONE.store(true, Ordering::SeqCst);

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
                WEB_CHECK_DONE.store(true, Ordering::SeqCst);
            }
        });
    if res.is_err() {
        WEB_STARTED.store(false, Ordering::SeqCst);
        WEB_CHECK_DONE.store(true, Ordering::SeqCst);
    }
}

fn copy_dir_recursive(from: &Path, to: &Path) -> std::io::Result<()> {
    std::fs::create_dir_all(to)?;
    for entry in std::fs::read_dir(from)? {
        let entry = entry?;
        let file_type = entry.file_type()?;
        let destination = to.join(entry.file_name());
        if file_type.is_dir() {
            copy_dir_recursive(&entry.path(), &destination)?;
        } else if file_type.is_file() {
            std::fs::copy(entry.path(), destination)?;
        }
    }
    Ok(())
}

fn migrate_legacy_user_data(legacy: &Path, target: &Path) {
    if target.exists() || !legacy.is_dir() || legacy == target {
        return;
    }
    if let Some(parent) = target.parent() {
        let _ = std::fs::create_dir_all(parent);
    }
    if std::fs::rename(legacy, target).is_ok() {
        return;
    }
    if copy_dir_recursive(legacy, target).is_ok() {
        let _ = std::fs::remove_dir_all(legacy);
    }
}

fn choose_user_data_dir(
    game_dir: Option<&Path>,
    local_app_data: Option<&Path>,
    temp: &Path,
) -> Result<PathBuf, String> {
    if let Some(game_dir) = game_dir {
        let target = game_dir.join("BetterRadio").join("SpotifyWebView2");
        let legacy = temp.join("BetterRadio").join("SpotifyWebView2");
        migrate_legacy_user_data(&legacy, &target);
        if std::fs::create_dir_all(&target).is_ok() {
            return Ok(target);
        }
    }
    if let Some(local) = local_app_data {
        let target = local.join("BetterRadio").join("SpotifyWebView2");
        if std::fs::create_dir_all(&target).is_ok() {
            return Ok(target);
        }
    }
    let target = temp.join("BetterRadio").join("SpotifyWebView2");
    std::fs::create_dir_all(&target).map_err(|e| format!("user data dir: {e}"))?;
    Ok(target)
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

    // Remember the game window so the hidden WebView2 can never steal focus
    // and we can hand focus back when the login window is hidden.
    let mut game_hwnd = unsafe { GetForegroundWindow() };
    let game_pid = unsafe { GetCurrentProcessId() };
    {
        let mut fg_pid = 0u32;
        if !game_hwnd.0.is_null() {
            unsafe {
                GetWindowThreadProcessId(game_hwnd, Some(&mut fg_pid));
            }
        }
        if (game_hwnd.0.is_null() || fg_pid != game_pid)
            && let Ok(unity) = unsafe { FindWindowW(w!("UnityWndClass"), PCWSTR::null()) }
            && !unity.0.is_null()
        {
            game_hwnd = unity;
        }
    }
    let mut window_builder = WindowBuilder::new()
        .with_title("BetterRadio Spotify")
        .with_inner_size(LogicalSize::new(1100.0, 760.0))
        .with_visible(false)
        .with_focused(false)
        // WS_EX_NOACTIVATE: creating/initialising WebView2 must not activate
        // this window or minimize the game.
        .with_focusable(false)
        .with_skip_taskbar(true);
    if !game_hwnd.0.is_null() {
        window_builder = window_builder.with_owner_window(game_hwnd.0 as isize);
    }
    let window = window_builder
        .build(&event_loop)
        .map_err(|e| format!("window: {e}"))?;

    // Hard-harden the hidden window: never activate, never show in taskbar,
    // stay hidden while WebView2 initializes.
    let hidden_hwnd_raw = window.hwnd();
    let hidden_hwnd = HWND(hidden_hwnd_raw as *mut std::ffi::c_void);
    unsafe {
        let ex = GetWindowLongPtrW(hidden_hwnd, GWL_EXSTYLE);
        let new_ex = (ex | WS_EX_NOACTIVATE.0 as isize | WS_EX_TOOLWINDOW.0 as isize)
            & !(WS_EX_APPWINDOW.0 as isize);
        SetWindowLongPtrW(hidden_hwnd, GWL_EXSTYLE, new_ex);
        let _ = ShowWindow(hidden_hwnd, SW_HIDE);
    }

    let url = std::env::var("BETTERRADIO_SPOTIFY_URL")
        .unwrap_or_else(|_| "https://open.spotify.com/collection/tracks".to_string());
    let sdk_mode = WEB_SDK_MODE.load(Ordering::SeqCst);
    let sdk_token = if sdk_mode {
        match WEB_SDK_TOKEN.lock() {
            Ok(g) => g.clone(),
            Err(e) => e.into_inner().clone(),
        }
    } else {
        String::new()
    };

    let exe_dir = std::env::current_exe()
        .ok()
        .and_then(|path| path.parent().map(Path::to_path_buf));
    let local_app_data = std::env::var_os("LOCALAPPDATA").map(PathBuf::from);
    let user_data = choose_user_data_dir(
        exe_dir.as_deref(),
        local_app_data.as_deref(),
        &std::env::temp_dir(),
    )?;

    let mut web_context = WebContext::new(Some(user_data));
    let builder = WebViewBuilder::new_with_web_context(&mut web_context)
        .with_autoplay(true)
        .with_additional_browser_args(
            "--autoplay-policy=no-user-gesture-required \
             --disable-features=CalculateNativeWinOcclusion \
             --disable-background-timer-throttling \
             --disable-renderer-backgrounding \
             --disable-backgrounding-occluded-windows",
        )
        .with_ipc_handler(|req| {
            handle_ipc(req.body().to_string());
        })
        .with_on_page_load_handler(move |event, _url| {
            if matches!(event, PageLoadEvent::Finished) {
                let _ = proxy_load.send_event(WebEvent::Sync);
            }
        })
        .with_new_window_req_handler(|_url, _features| NewWindowResponse::Allow);

    let startup_url = url.clone();
    let builder = if sdk_mode {
        builder.with_html(build_sdk_html(&sdk_token))
    } else {
        builder.with_url(url).with_initialization_script(JS_INIT)
    };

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

    // One-time focus restore after WebView2 initialization: do not run a
    // continuous foreground guard, otherwise Alt+Tab is fought by the mod.
    if !game_hwnd.0.is_null() {
        unsafe {
            if IsIconic(game_hwnd).as_bool() {
                let _ = ShowWindowAsync(game_hwnd, SW_RESTORE);
            }
            let _ = SetForegroundWindow(game_hwnd);
        }
    }

    // Only keep the hidden helper window hidden if WebView2 shows it.
    if hidden_hwnd_raw != 0 {
        let _ = std::thread::Builder::new()
            .name("BetterRadioHiddenWindowGuard".to_string())
            .spawn(move || {
                loop {
                    std::thread::sleep(std::time::Duration::from_millis(250));
                    if WEB_VISIBLE.load(Ordering::SeqCst) {
                        continue;
                    }
                    let hidden = HWND(hidden_hwnd_raw as *mut std::ffi::c_void);
                    unsafe {
                        if IsWindowVisible(hidden).as_bool() {
                            let _ = ShowWindow(hidden, SW_HIDE);
                        }
                    }
                }
            });
    }

    if WEB_WANT_VISIBLE.load(Ordering::SeqCst) {
        let _ = proxy_main.send_event(WebEvent::Show(true));
    }

    let mut initial_url_sent = sdk_mode;
    event_loop.run(move |event, _, control_flow| {
        *control_flow = ControlFlow::Wait;
        match event {
            Event::UserEvent(ev) => match ev {
                WebEvent::Show(visible) => {
                    if visible {
                        window.set_focusable(true);
                        window.set_visible(true);
                        window.set_focus();
                        // Reload the initial page once the window is actually
                        // visible: a navigation started while the helper
                        // window was hidden can end up on a blank page.
                        if !initial_url_sent {
                            initial_url_sent = true;
                            let _ = webview.load_url(&startup_url);
                        }
                        let _ = webview.focus();
                        // Keep the game restored (windowed) behind the login
                        // window instead of leaving it minimized.
                        if !game_hwnd.0.is_null() {
                            unsafe {
                                if IsIconic(game_hwnd).as_bool() {
                                    let _ = ShowWindowAsync(game_hwnd, SW_SHOWNOACTIVATE);
                                }
                            }
                        }
                    } else {
                        window.set_visible(false);
                        window.set_focusable(false);
                        if !game_hwnd.0.is_null() {
                            unsafe {
                                if IsIconic(game_hwnd).as_bool() {
                                    let _ = ShowWindowAsync(game_hwnd, SW_RESTORE);
                                }
                                let _ = SetForegroundWindow(game_hwnd);
                            }
                        }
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
                window.set_focusable(false);
                if !game_hwnd.0.is_null() {
                    unsafe {
                        if IsIconic(game_hwnd).as_bool() {
                            let _ = ShowWindowAsync(game_hwnd, SW_RESTORE);
                        }
                        let _ = SetForegroundWindow(game_hwnd);
                    }
                }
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
pub(crate) fn start_spotify_internal(token: &str) -> bool {
    stop_playback_internal();
    let sdk_mode = !token.is_empty();
    WEB_SDK_MODE.store(sdk_mode, Ordering::SeqCst);
    {
        let mut token_guard = match WEB_SDK_TOKEN.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        *token_guard = token.to_string();
    }
    {
        let mut device_guard = match WEB_SDK_DEVICE_ID.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        device_guard.clear();
    }
    if sdk_mode {
        let mut err = match WEB_ERROR.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        *err = None;
    }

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
}

#[unsafe(no_mangle)]
pub extern "C" fn start_spotify_station(token: *const c_char) -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let token_text = crate::ffi::c_str_to_string(token).unwrap_or_default();
        start_spotify_internal(&token_text)
    }));
    result.unwrap_or(false)
}

/// Returns the Spotify Web Playback SDK device id once the SDK player is ready.
#[unsafe(no_mangle)]
pub extern "C" fn spotify_web_sdk_device_id() -> *mut c_char {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let guard = match WEB_SDK_DEVICE_ID.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        guard.clone()
    }));
    to_c_string(result.unwrap_or_default())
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

/// Returns true once the hidden web player has reported its auth state (or failed to start).
#[unsafe(no_mangle)]
pub extern "C" fn spotify_web_check_done() -> bool {
    WEB_CHECK_DONE.load(Ordering::SeqCst)
}

/// Returns true while the Spotify login window is currently shown.
#[unsafe(no_mangle)]
pub extern "C" fn spotify_web_visible() -> bool {
    catch_unwind(AssertUnwindSafe(|| WEB_VISIBLE.load(Ordering::SeqCst))).unwrap_or(false)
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

    static TEST_LOCK: Mutex<()> = Mutex::new(());

    #[test]
    fn ignores_malformed_ipc_messages() {
        let _guard = TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        handle_ipc("not json".to_string());
        handle_ipc("{\"kind\":\"other\"}".to_string());
        handle_ipc("{\"kind\":\"meta\",\"logged\":false}".to_string());
    }

    #[test]
    fn detects_logged_in_flag_from_ipc() {
        let _guard = TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        WEB_LOGGED_IN.store(false, Ordering::SeqCst);
        WEB_AUTO_HIDDEN.store(true, Ordering::SeqCst);
        handle_ipc("{\"kind\":\"meta\",\"logged\":true}".to_string());
        assert!(WEB_LOGGED_IN.load(Ordering::SeqCst));
        WEB_LOGGED_IN.store(false, Ordering::SeqCst);
    }

    #[test]
    fn migrates_legacy_webview_data_into_game_folder() {
        let unique = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let root = std::env::temp_dir().join(format!(
            "br_webview_dir_test_{}_{}",
            std::process::id(),
            unique
        ));
        let game = root.join("game");
        std::fs::create_dir_all(&game).unwrap();
        let temp = root.join("temp");
        let legacy = temp.join("BetterRadio").join("SpotifyWebView2");
        std::fs::create_dir_all(&legacy).unwrap();
        std::fs::write(legacy.join("Cookies"), b"abc").unwrap();

        let chosen = choose_user_data_dir(Some(&game), None, &temp).unwrap();
        assert_eq!(chosen, game.join("BetterRadio").join("SpotifyWebView2"));
        assert_eq!(std::fs::read(chosen.join("Cookies")).unwrap(), b"abc");
        assert!(!legacy.exists());
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn falls_back_to_local_appdata_when_game_dir_is_not_writable() {
        let unique = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let root = std::env::temp_dir().join(format!(
            "br_webview_fallback_test_{}_{}",
            std::process::id(),
            unique
        ));
        std::fs::create_dir_all(&root).unwrap();
        let not_a_dir = root.join("game-file");
        std::fs::write(&not_a_dir, b"x").unwrap();
        let local = root.join("local");
        let temp = root.join("temp");

        let chosen = choose_user_data_dir(Some(&not_a_dir), Some(&local), &temp).unwrap();
        assert_eq!(chosen, local.join("BetterRadio").join("SpotifyWebView2"));
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn builds_sdk_html_and_handles_sdk_ipc() {
        let _guard = TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        let html = build_sdk_html("tok\"en");
        assert!(html.contains("Spotify.Player"));
        assert!(html.contains("tok\\\"en"));
        {
            let mut device = WEB_SDK_DEVICE_ID.lock().unwrap();
            device.clear();
        }
        {
            let mut err = WEB_ERROR.lock().unwrap();
            *err = None;
        }
        handle_ipc("{\"kind\":\"sdk_ready\",\"device_id\":\"dev123\"}".to_string());
        assert_eq!(WEB_SDK_DEVICE_ID.lock().unwrap().as_str(), "dev123");
        handle_ipc("{\"kind\":\"sdk_error\",\"message\":\"boom\"}".to_string());
        assert_eq!(WEB_ERROR.lock().unwrap().as_deref(), Some("boom"));
        {
            let mut err = WEB_ERROR.lock().unwrap();
            *err = None;
        }
        {
            let mut device = WEB_SDK_DEVICE_ID.lock().unwrap();
            device.clear();
        }
    }
}
