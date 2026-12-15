# BetterRadio native core (`radio_core`)

Rust `cdylib` embedded into `BetterRadio.dll`. This crate lives in the
monorepo under `native/`; see the root [README](../README.md) for architecture,
build instructions and CI details.

## Modules

- `audio.rs` — shared 10 s ring buffer, playback state, HTTP reader thread + Symphonia decoder, output gain/limiter.
- `crossfade.rs` — 2-second equal-power crossfade writer (`AudioWriter`, plus direct mode).
- `station.rs` — generic station engine (URL queue, PCM sink, streaming status).
- `net.rs` — generic HTTP client and one-shot loopback OAuth callback FFI.
- `prefetch.rs` — background HTTP Range prefetch cache for upcoming URL-queue tracks.
- `ws.rs` — generic WebSocket client FFI.
- `spotify_web.rs` — hidden WebView2 with the official Spotify web player / Web Playback SDK, JS controller, FFI.
- `spotify_capture.rs` — WASAPI process-loopback capture of the WebView2 process tree; temporarily lowers the WebView2 session volume to -80 dB (still captured in float) and restores it on stop so only the in-game radio is audible.
- `http.rs`, `status.rs`, `types.rs`, `ffi.rs` — shared helpers.

Yandex and Spotify station logic (OAuth, Ynison, Web API) lives in the C#
modules under `src/Stations/` and uses the public BetterRadio API.

## Build & test

Station credentials are injected into `BetterRadio.dll` at C# build time by
`src/Tools/generate_credentials.ps1` from `YANDEX_CLIENT_ID`,
`YANDEX_CLIENT_SECRET` and `SPOTIFY_CLIENT_ID` environment variables or a
gitignored `native/.cargo/config.toml` (copy `.cargo/config.toml.example`). In
CI they come from repository secrets.

```powershell
cargo build --release --target x86_64-pc-windows-msvc --lib
cargo test --lib
```
