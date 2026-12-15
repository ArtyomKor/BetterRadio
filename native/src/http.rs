//! HTTP client builders and shared headers for Yandex Music requests.

use std::time::Duration;

pub const YANDEX_MUSIC_CLIENT: &str = "YandexMusicAndroid/24023621";

pub fn truncate_for_error(s: &str, max_len: usize) -> String {
    let mut out: String = s.chars().take(max_len).collect();
    if s.chars().count() > max_len {
        out.push_str("...");
    }
    out
}

pub fn build_api_client() -> Result<reqwest::blocking::Client, String> {
    reqwest::blocking::Client::builder()
        .timeout(Duration::from_secs(15))
        .connect_timeout(Duration::from_secs(10))
        .user_agent("BetterRadio/1.0 (radio_core)")
        .build()
        .map_err(|e| format!("HTTP client build failed: {}", e))
}

pub fn build_audio_client() -> Result<reqwest::blocking::Client, String> {
    // ВАЖНО: не ставим общий timeout запроса — аудио читается из HTTP-потока
    // на лету в течение всего трека (3–5 минут) и дольше, а общий timeout
    // обрывает ещё открытый ответ через 120 секунд ("request or response body error").
    reqwest::blocking::Client::builder()
        .connect_timeout(Duration::from_secs(15))
        .user_agent("BetterRadio/1.0 (radio_core)")
        .build()
        .map_err(|e| format!("HTTP client build failed: {}", e))
}

pub fn with_yandex_headers(
    rb: reqwest::blocking::RequestBuilder,
    token: &str,
) -> reqwest::blocking::RequestBuilder {
    rb.header("Authorization", format!("OAuth {}", token))
        .header("X-Yandex-Music-Client", YANDEX_MUSIC_CLIENT)
        .header("User-Agent", "Yandex-Music-Client/24023621")
}

pub fn extension_hint_from_url(url: &str) -> &'static str {
    if url.contains("get-aac") || url.contains(".aac") {
        "aac"
    } else if url.contains(".m4a") || url.contains("isomp4") {
        "m4a"
    } else if url.contains(".ogg") || url.contains(".oga") {
        "ogg"
    } else if url.contains(".flac") {
        "flac"
    } else if url.contains(".wav") {
        "wav"
    } else {
        "mp3"
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn detects_extension_hints() {
        assert_eq!(
            extension_hint_from_url("https://x/get-aac/sig/ts/path"),
            "aac"
        );
        assert_eq!(extension_hint_from_url("https://x/file.m4a"), "m4a");
        assert_eq!(extension_hint_from_url("https://x/file.ogg"), "ogg");
        assert_eq!(extension_hint_from_url("https://x/file.flac"), "flac");
        assert_eq!(extension_hint_from_url("https://x/file.wav"), "wav");
        assert_eq!(
            extension_hint_from_url("https://x/get-mp3/sig/ts/path"),
            "mp3"
        );
        assert_eq!(extension_hint_from_url("https://x/audio/123"), "mp3");
    }

    #[test]
    fn truncates_long_error_bodies() {
        assert_eq!(truncate_for_error("hello", 10), "hello");
        assert_eq!(truncate_for_error("abcdef", 3), "abc...");
        assert_eq!(truncate_for_error("", 3), "");
    }
}
