//! Shared HTTP client/header helpers for audio streaming and native HTTP FFI.

use std::collections::BTreeMap;
use std::time::Duration;

use reqwest::blocking::Client;
use reqwest::header::{HeaderMap, HeaderName, HeaderValue, USER_AGENT};

const DEFAULT_USER_AGENT: &str = "BetterRadio/1.0 (radio_core)";

pub fn build_client(
    connect_timeout_secs: u64,
    timeout: Option<Duration>,
    user_agent: Option<&str>,
) -> Result<Client, String> {
    let mut builder = Client::builder().connect_timeout(Duration::from_secs(connect_timeout_secs));
    if let Some(timeout) = timeout {
        builder = builder.timeout(timeout);
    }
    if let Some(user_agent) = user_agent {
        builder = builder.user_agent(user_agent);
    }
    builder
        .build()
        .map_err(|e| format!("HTTP client build failed: {e}"))
}

pub fn build_audio_client() -> Result<Client, String> {
    // No overall timeout: streaming stops when the reader thread ends or the
    // decoder aborts; a hard timeout can cut long tracks (3-5 minutes).
    build_client(15, None, None)
}

#[cfg(test)]
pub fn default_request_headers() -> HeaderMap {
    let mut headers = HeaderMap::new();
    headers.insert(USER_AGENT, HeaderValue::from_static(DEFAULT_USER_AGENT));
    headers
}

/// Parses an optional JSON object of HTTP headers and validates all names/values.
pub fn parse_header_map(headers_json: &str) -> Result<HeaderMap, String> {
    let mut headers = HeaderMap::new();
    if headers_json.trim().is_empty() {
        return Ok(headers);
    }
    let map: BTreeMap<String, String> =
        serde_json::from_str(headers_json).map_err(|e| format!("Invalid headers JSON: {e}"))?;
    for (name, value) in map {
        let header_name = HeaderName::from_bytes(name.as_bytes())
            .map_err(|e| format!("Invalid header name {name}: {e}"))?;
        let header_value = HeaderValue::from_str(&value)
            .map_err(|e| format!("Invalid header value for {name}: {e}"))?;
        headers.insert(header_name, header_value);
    }
    Ok(headers)
}

/// Parses station request headers and adds the generic User-Agent when the
/// station did not provide one.
pub fn parse_request_headers(headers_json: &str) -> Result<HeaderMap, String> {
    let mut headers = parse_header_map(headers_json)?;
    if !headers.contains_key(USER_AGENT) {
        headers.insert(USER_AGENT, HeaderValue::from_static(DEFAULT_USER_AGENT));
    }
    Ok(headers)
}

/// Extracts the total size from a `Content-Range: bytes start-end/total` value.
pub fn content_range_total(value: &str) -> Option<u64> {
    let (_, total) = value.rsplit_once('/')?;
    let total = total.trim();
    if total == "*" {
        return None;
    }
    total.parse::<u64>().ok()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn builds_audio_client() {
        assert!(build_audio_client().is_ok());
    }

    #[test]
    fn parses_request_headers_and_adds_default_user_agent() {
        let empty = parse_request_headers("").unwrap();
        assert_eq!(empty.get(USER_AGENT).unwrap(), DEFAULT_USER_AGENT);
        let parsed = parse_request_headers(r#"{"User-Agent":"Custom/1.0","X-Test":"1"}"#).unwrap();
        assert_eq!(parsed.get(USER_AGENT).unwrap(), "Custom/1.0");
        assert_eq!(parsed.get("x-test").unwrap(), "1");
        assert!(parse_request_headers("{bad").is_err());
        assert!(parse_request_headers(r#"{"Bad Header":"x"}"#).is_err());
    }

    #[test]
    fn parses_content_range_total() {
        assert_eq!(content_range_total("bytes 0-99/1234"), Some(1234));
        assert_eq!(content_range_total("bytes */1234"), Some(1234));
        assert_eq!(content_range_total("bytes 0-99/*"), None);
        assert_eq!(content_range_total("bad"), None);
    }
}
