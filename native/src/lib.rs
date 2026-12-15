//! # BetterRadio native core
//!
//! Native library embedded into `BetterRadio.dll` (compressed, encrypted and
//! extracted to a temporary file at runtime). It provides:
//!
//! - [`yandex`] — OAuth Device Flow helpers, Yandex Music "My Wave" station,
//!   HTTP streaming and Symphonia MP3/AAC/OGG decoding;
//! - [`spotify_web`] — hidden WebView2 running the official Spotify web player
//!   (Plan Z), controlled from the mod via injected JavaScript;
//! - [`spotify_capture`] — WASAPI process-loopback capture of the WebView2 tree;
//! - [`audio`] — shared 10-second ring buffer and playback state;
//! - [`crossfade`] — 2-second equal-power crossfade writer between tracks;
//! - [`oauth`] — token refresh and Yandex Device Flow FFI;
//! - [`status`] — flat JSON playback info polled by the C# layer.
//!
//! All FFI functions use the C ABI, are panic-safe (`catch_unwind`) and return
//! UTF-8 strings owned by Rust that must be released with `free_rust_string`.

mod audio;
mod crossfade;
mod ffi;
mod http;
mod oauth;
mod spotify_capture;
mod spotify_web;
mod status;
mod types;
mod yandex;
