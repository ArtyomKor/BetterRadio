//! # BetterRadio native core
//!
//! Native library embedded into `BetterRadio.dll` (compressed, encrypted and
//! extracted to a temporary file at runtime). It provides:
//!
//! - [`audio`] – shared 10-second ring buffer, playback state and Symphonia
//!   MP3/AAC/OGG decoding;
//! - [`station`] – generic station backends (URL queue, PCM sink) and status;
//! - [`net`] / [`ws`] – generic HTTP/streaming and WebSocket FFI for C# modules;
//! - [`prefetch`] – background HTTP Range prefetch cache for URL-queue tracks;
//! - [`crossfade`] – 2-second equal-power crossfade writer between tracks;
//! - [`spotify_web`] – hidden WebView2 running the official Spotify web player
//!   / Web Playback SDK, controlled from the mod via injected JavaScript;
//! - [`spotify_capture`] – WASAPI process-loopback capture of the WebView2 tree;
//! - [`status`] – flat JSON playback info polled by the C# layer.
//!
//! All FFI functions use the C ABI, are panic-safe (`catch_unwind`) and return
//! UTF-8 strings owned by Rust that must be released with `free_rust_string`.

mod audio;
mod crossfade;
mod ffi;
mod http;
mod net;
mod prefetch;
mod spotify_capture;
mod spotify_web;
mod station;
mod status;
mod types;
mod ws;
