//! Build script: injects Yandex Music client credentials into the crate.
//!
//! Values come from `YANDEX_CLIENT_ID` / `YANDEX_CLIENT_SECRET` environment
//! variables (CI uses repository secrets) or, for local builds, from the
//! gitignored `.cargo/config.toml` file (see `.cargo/config.toml.example`).

use std::env;
use std::fs;
use std::path::Path;

const LOCAL_CONFIG: &str = ".cargo/config.toml";

fn main() {
    println!("cargo:rerun-if-changed=build.rs");
    println!("cargo:rerun-if-env-changed=YANDEX_CLIENT_ID");
    println!("cargo:rerun-if-env-changed=YANDEX_CLIENT_SECRET");

    let config_path = Path::new(LOCAL_CONFIG);
    if config_path.exists() {
        println!("cargo:rerun-if-changed={LOCAL_CONFIG}");
    }

    let local = fs::read_to_string(config_path).unwrap_or_default();
    let client_id = env::var("YANDEX_CLIENT_ID")
        .ok()
        .filter(|v| !v.is_empty())
        .or_else(|| read_config_value(&local, "YANDEX_CLIENT_ID"))
        .unwrap_or_default();
    let client_secret = env::var("YANDEX_CLIENT_SECRET")
        .ok()
        .filter(|v| !v.is_empty())
        .or_else(|| read_config_value(&local, "YANDEX_CLIENT_SECRET"))
        .unwrap_or_default();

    println!("cargo:rustc-env=YANDEX_CLIENT_ID={client_id}");
    println!("cargo:rustc-env=YANDEX_CLIENT_SECRET={client_secret}");
}

fn read_config_value(contents: &str, key: &str) -> Option<String> {
    let mut in_env_section = false;
    for raw in contents.lines() {
        let line = raw.trim();
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        if line.starts_with('[') {
            in_env_section = line == "[env]";
            continue;
        }
        if !in_env_section {
            continue;
        }
        let Some((name, value)) = line.split_once('=') else {
            continue;
        };
        if name.trim() != key {
            continue;
        }
        let value = value.trim().trim_matches(|c| c == '"' || c == '\'');
        if !value.is_empty() {
            return Some(value.to_string());
        }
    }
    None
}
