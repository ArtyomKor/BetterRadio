//! OAuth helpers exported to C#: token refresh and Yandex Device Flow.
//!
//! The Yandex refresh request uses the same Android client credentials
//! (`client_id` + `client_secret`) that issued the Device Flow token.

use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::time::Duration;

use serde::Serialize;

use crate::ffi::{c_str_to_string, to_c_string};

const YANDEX_TOKEN_URL: &str = "https://oauth.yandex.ru/token";
const YANDEX_OAUTH_BASE: &str = "https://oauth.yandex.ru";
// Credentials of the Yandex Music Android client are injected at compile time
// by build.rs (GitHub Actions secrets, environment variables, or the local
// gitignored .cargo/config.toml).
const YANDEX_DEVICE_CLIENT_ID: &str = match option_env!("YANDEX_CLIENT_ID") {
    Some(v) => v,
    None => "",
};
const YANDEX_DEVICE_CLIENT_SECRET: &str = match option_env!("YANDEX_CLIENT_SECRET") {
    Some(v) => v,
    None => "",
};

fn yandex_credentials_configured() -> bool {
    !YANDEX_DEVICE_CLIENT_ID.is_empty() && !YANDEX_DEVICE_CLIENT_SECRET.is_empty()
}
const SPOTIFY_TOKEN_URL: &str = "https://accounts.spotify.com/api/token";
const HTTP_TIMEOUT_SECS: u64 = 30;

#[derive(Serialize)]
struct SuccessResponse<'a> {
    ok: bool,
    access_token: &'a str,
    #[serde(skip_serializing_if = "Option::is_none")]
    refresh_token: Option<&'a str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    expires_in: Option<i64>,
    #[serde(skip_serializing_if = "Option::is_none")]
    token_type: Option<&'a str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    scope: Option<&'a str>,
}

#[derive(Serialize)]
struct ErrorResponse<'a> {
    ok: bool,
    error: &'a str,
    #[serde(skip_serializing_if = "Option::is_none")]
    error_description: Option<&'a str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    http_status: Option<u16>,
}

fn json_error(code: &str, msg: Option<&str>) -> String {
    serde_json::to_string(&ErrorResponse {
        ok: false,
        error: code,
        error_description: msg,
        http_status: None,
    })
    .unwrap_or_else(|_| format!("{{\"ok\":false,\"error\":\"{}\"}}", code))
}

fn json_error_http(code: &str, msg: Option<&str>, status: u16) -> String {
    serde_json::to_string(&ErrorResponse {
        ok: false,
        error: code,
        error_description: msg,
        http_status: Some(status),
    })
    .unwrap_or_else(|_| format!("{{\"ok\":false,\"error\":\"{}\"}}", code))
}

fn do_refresh_exchange(provider: &str, refresh_token: &str, client_id: &str) -> String {
    let token_url = match provider {
        "yandex" => YANDEX_TOKEN_URL,
        "spotify" => SPOTIFY_TOKEN_URL,
        _ => return json_error("unknown_provider", Some("Unsupported provider")),
    };

    // Яндекс-токен получен через Device Flow приложение, поэтому refresh
    // обязан идти с тем же client_id и client_secret.
    let mut params: Vec<(&str, &str)> = vec![
        ("grant_type", "refresh_token"),
        ("refresh_token", refresh_token),
    ];
    if provider == "yandex" {
        if !yandex_credentials_configured() {
            return json_error(
                "yandex_credentials_missing",
                Some("YANDEX_CLIENT_ID / YANDEX_CLIENT_SECRET are not configured at build time"),
            );
        }
        params.push(("client_id", YANDEX_DEVICE_CLIENT_ID));
        params.push(("client_secret", YANDEX_DEVICE_CLIENT_SECRET));
    } else {
        params.push(("client_id", client_id));
    }

    let client = match reqwest::blocking::Client::builder()
        .timeout(Duration::from_secs(HTTP_TIMEOUT_SECS))
        .user_agent("BetterRadio/1.0 (radio_core)")
        .build()
    {
        Ok(c) => c,
        Err(e) => return json_error("client_build_failed", Some(&e.to_string())),
    };

    let response = match client.post(token_url).form(&params).send() {
        Ok(r) => r,
        Err(e) => return json_error("network_failed", Some(&e.to_string())),
    };

    let status = response.status();
    let body = match response.text() {
        Ok(t) => t,
        Err(e) => return json_error("body_read_failed", Some(&e.to_string())),
    };

    if !status.is_success() {
        let parsed = serde_json::from_str::<serde_json::Value>(&body).ok();
        let err_code = parsed
            .as_ref()
            .and_then(|v| v.get("error").and_then(|x| x.as_str()))
            .unwrap_or("http_error");
        let err_desc = parsed
            .as_ref()
            .and_then(|v| v.get("error_description").and_then(|x| x.as_str()))
            .or({
                if body.is_empty() {
                    None
                } else {
                    Some(body.as_str())
                }
            });

        return json_error_http(err_code, err_desc, status.as_u16());
    }

    let v: serde_json::Value = match serde_json::from_str(&body) {
        Ok(v) => v,
        Err(e) => return json_error("parse_failed", Some(&e.to_string())),
    };

    let access_token = match v.get("access_token").and_then(|x| x.as_str()) {
        Some(t) => t,
        None => return json_error("invalid_response", Some("access_token missing")),
    };

    let resp = SuccessResponse {
        ok: true,
        access_token,
        refresh_token: v.get("refresh_token").and_then(|x| x.as_str()),
        expires_in: v.get("expires_in").and_then(|x| x.as_i64()),
        token_type: v.get("token_type").and_then(|x| x.as_str()),
        scope: v.get("scope").and_then(|x| x.as_str()),
    };

    serde_json::to_string(&resp)
        .unwrap_or_else(|e| json_error("serialize_failed", Some(&e.to_string())))
}

#[unsafe(no_mangle)]
pub extern "C" fn refresh_oauth_token(
    provider: *const c_char,
    refresh_token: *const c_char,
    client_id: *const c_char,
) -> *mut c_char {
    let provider_s = c_str_to_string(provider);
    let refresh_token_s = c_str_to_string(refresh_token);
    let client_id_s = c_str_to_string(client_id);

    let result = catch_unwind(AssertUnwindSafe(|| {
        match (provider_s, refresh_token_s, client_id_s) {
            (Some(p), Some(rt), Some(ci)) => do_refresh_exchange(&p, &rt, &ci),
            _ => json_error("invalid_argument", Some("null or non-UTF8 parameter")),
        }
    }));

    let json = match result {
        Ok(s) => s,
        Err(_) => json_error(
            "internal_panic",
            Some("unexpected panic in refresh_oauth_token"),
        ),
    };

    to_c_string(json)
}

#[unsafe(no_mangle)]
pub extern "C" fn request_yandex_device_code() -> *mut c_char {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if !yandex_credentials_configured() {
            return "ERROR: YANDEX_CLIENT_ID / YANDEX_CLIENT_SECRET are not configured".to_string();
        }
        let client = match reqwest::blocking::Client::builder()
            .timeout(Duration::from_secs(15))
            .build()
        {
            Ok(c) => c,
            Err(e) => return format!("ERROR: {}", e),
        };

        let device_id = format!("BetterRadio-{}", std::process::id());

        let params = [
            ("client_id", YANDEX_DEVICE_CLIENT_ID),
            ("device_id", &device_id),
            ("device_name", "BetterRadio Mod"),
        ];

        let response = match client
            .post(format!("{}/device/code", YANDEX_OAUTH_BASE))
            .form(&params)
            .send()
        {
            Ok(r) => r,
            Err(e) => return format!("ERROR: {}", e),
        };

        match response.text() {
            Ok(text) => text,
            Err(e) => format!("ERROR: {}", e),
        }
    }));

    to_c_string(result.unwrap_or_else(|_| "ERROR: Internal panic".to_string()))
}

#[unsafe(no_mangle)]
pub extern "C" fn poll_yandex_device_token(device_code: *const c_char) -> *mut c_char {
    let code_s = match c_str_to_string(device_code) {
        Some(t) => t,
        None => return to_c_string("ERROR: Invalid device_code".to_string()),
    };

    let result = catch_unwind(AssertUnwindSafe(|| {
        if !yandex_credentials_configured() {
            return "ERROR: YANDEX_CLIENT_ID / YANDEX_CLIENT_SECRET are not configured".to_string();
        }
        let client = match reqwest::blocking::Client::builder()
            .timeout(Duration::from_secs(15))
            .build()
        {
            Ok(c) => c,
            Err(e) => return format!("ERROR: {}", e),
        };

        let params = [
            ("grant_type", "device_code"),
            ("code", &code_s),
            ("client_id", YANDEX_DEVICE_CLIENT_ID),
            ("client_secret", YANDEX_DEVICE_CLIENT_SECRET),
        ];

        let response = match client
            .post(format!("{}/token", YANDEX_OAUTH_BASE))
            .form(&params)
            .send()
        {
            Ok(r) => r,
            Err(e) => return format!("ERROR: {}", e),
        };

        match response.text() {
            Ok(text) => text,
            Err(e) => format!("ERROR: {}", e),
        }
    }));

    to_c_string(result.unwrap_or_else(|_| "ERROR: Internal panic".to_string()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn serializes_oauth_errors_as_json() {
        let json = json_error("invalid_grant", Some("expired"));
        let value: serde_json::Value = serde_json::from_str(&json).unwrap();
        assert_eq!(value["ok"], false);
        assert_eq!(value["error"], "invalid_grant");
        assert_eq!(value["error_description"], "expired");
    }

    #[test]
    fn serializes_oauth_http_errors_with_status() {
        let json = json_error_http("network_failed", None, 503);
        let value: serde_json::Value = serde_json::from_str(&json).unwrap();
        assert_eq!(value["ok"], false);
        assert_eq!(value["error"], "network_failed");
        assert_eq!(value["http_status"], 503);
        assert!(value.get("error_description").is_none());
    }
}
