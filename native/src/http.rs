//! HTTP client builder for audio streaming.

use std::time::Duration;

pub fn build_audio_client() -> Result<reqwest::blocking::Client, String> {
    // No overall timeout: streaming stops when the reader thread ends or the
    // decoder aborts; a hard timeout can cut long tracks (3-5 minutes).
    reqwest::blocking::Client::builder()
        .connect_timeout(Duration::from_secs(15))
        .user_agent("BetterRadio/1.0 (radio_core)")
        .build()
        .map_err(|e| format!("HTTP client build failed: {}", e))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn builds_audio_client() {
        assert!(build_audio_client().is_ok());
    }
}
