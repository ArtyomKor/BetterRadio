//! Playback status shared with C# as a flat JSON object.

use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::Mutex;

use serde::Serialize;

use crate::ffi::to_c_string;
use crate::types::TrackInfo;

#[derive(Serialize)]
struct PlaybackInfoOut<'a> {
    state: &'a str,
    paused: bool,
    gain: f32,
    #[serde(skip_serializing_if = "Option::is_none")]
    error: Option<&'a str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    track_id: Option<&'a str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    title: Option<&'a str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    artist: Option<&'a str>,
}

#[derive(Clone)]
struct PlaybackInfo {
    state: String,
    error: Option<String>,
    track_id: Option<String>,
    title: Option<String>,
    artist: Option<String>,
}

static PLAYBACK_INFO: Mutex<Option<PlaybackInfo>> = Mutex::new(None);

pub fn set_playback_info(state: &str, error: Option<String>, track: Option<&TrackInfo>) {
    let mut guard = match PLAYBACK_INFO.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    *guard = Some(PlaybackInfo {
        state: state.to_string(),
        error,
        track_id: track.map(|t| t.id.clone()),
        title: track.map(|t| t.title.clone()),
        artist: track.map(|t| t.artist.clone()),
    });
}

pub fn clear_playback_info() {
    let mut guard = match PLAYBACK_INFO.lock() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };
    *guard = None;
}

#[unsafe(no_mangle)]
pub extern "C" fn get_playback_info() -> *mut c_char {
    let result = catch_unwind(AssertUnwindSafe(|| {
        let guard = match PLAYBACK_INFO.lock() {
            Ok(g) => g,
            Err(e) => e.into_inner(),
        };
        let json = if let Some(info) = guard.as_ref() {
            serde_json::to_string(&PlaybackInfoOut {
                state: &info.state,
                paused: crate::audio::is_playback_paused(),
                gain: crate::audio::remote_gain(),
                error: info.error.as_deref(),
                track_id: info.track_id.as_deref(),
                title: info.title.as_deref(),
                artist: info.artist.as_deref(),
            })
        } else {
            Ok(format!(
                "{{\"state\":\"idle\",\"paused\":{},\"gain\":{}}}",
                crate::audio::is_playback_paused(),
                crate::audio::remote_gain()
            ))
        };
        json.unwrap_or_else(|_| "{\"state\":\"idle\",\"paused\":false,\"gain\":1.0}".to_string())
    }));
    to_c_string(result.unwrap_or_else(|_| "{\"state\":\"idle\"}".to_string()))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::CStr;

    #[test]
    fn reports_track_info_and_idle_state() {
        let track = TrackInfo {
            id: "42".to_string(),
            title: "Title".to_string(),
            artist: "Artist".to_string(),
        };
        set_playback_info("playing", None, Some(&track));

        let ptr = get_playback_info();
        let text = unsafe { CStr::from_ptr(ptr).to_str().unwrap().to_string() };
        crate::ffi::free_rust_string(ptr);
        let value: serde_json::Value = serde_json::from_str(&text).unwrap();
        assert_eq!(value["state"], "playing");
        assert_eq!(value["track_id"], "42");
        assert_eq!(value["title"], "Title");
        assert_eq!(value["artist"], "Artist");

        set_playback_info("error", Some("boom".to_string()), None);
        let ptr = get_playback_info();
        let text = unsafe { CStr::from_ptr(ptr).to_str().unwrap().to_string() };
        crate::ffi::free_rust_string(ptr);
        let value: serde_json::Value = serde_json::from_str(&text).unwrap();
        assert_eq!(value["state"], "error");
        assert_eq!(value["error"], "boom");
        assert!(value.get("title").is_none());
        assert_eq!(value["paused"], false);
        assert_eq!(value["gain"], 1.0);

        clear_playback_info();
        let ptr = get_playback_info();
        let text = unsafe { CStr::from_ptr(ptr).to_str().unwrap().to_string() };
        crate::ffi::free_rust_string(ptr);
        let value: serde_json::Value = serde_json::from_str(&text).unwrap();
        assert_eq!(value["state"], "idle");
        assert_eq!(value["paused"], false);
        assert_eq!(value["gain"], 1.0);
    }
}
