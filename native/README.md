# BetterRadio native core (`radio_core`)

Rust `cdylib` embedded into `BetterRadio.dll`. This crate lives in the
monorepo under `native/`; see the root [README](../README.md) for architecture,
build instructions and CI details.

## Modules

- `audio.rs` — shared 10 s ring buffer, playback state, HTTP reader thread + Symphonia decoder.
- `crossfade.rs` — 2-second equal-power crossfade writer (`AudioWriter`, plus direct mode).
- `yandex.rs` — Yandex Music "My Wave" queue, download-info XML, station worker.
- `spotify_web.rs` — hidden WebView2 with the official Spotify web player, JS controller, FFI.
- `spotify_capture.rs` — WASAPI process-loopback capture of the WebView2 process tree; temporarily lowers the WebView2 session volume to -80 dB (still captured in float) and restores it on stop so only the in-game radio is audible.
- `oauth.rs` — token refresh and Yandex Device Flow FFI.
- `http.rs`, `status.rs`, `types.rs`, `ffi.rs` — shared helpers.

## Build & test

Yandex Music credentials are injected at compile time from `YANDEX_CLIENT_ID`
and `YANDEX_CLIENT_SECRET` (environment variables, or a gitignored
`.cargo/config.toml` — copy `.cargo/config.toml.example`). In CI they come
from repository secrets.

```powershell
cargo build --release --target x86_64-pc-windows-msvc --lib
cargo test --lib
```
