# Built-in stations

**English** | [Русский](Built-In-Stations-RU)

Both built-in stations are implemented as regular modules on the public BetterRadio API (`RadioStation` / `IRadioStationModule`) in C#.

## Yandex Music (76–78 MHz)

- Authorization: OAuth Device Flow (button in settings), tokens in `BetterRadio_tokens.json`, refresh via C# HTTP.
- Playlist: "My Wave" — requests to the rotor API, resolving direct track URLs, and a URL stream queue. Upcoming tracks are prefetched for faster switching.
- Ynison: connects via the shared BetterRadio WebSocket API; the phone sees the **BetterRadio** device and can pause/resume, choose tracks/queue, and control volume.

## Spotify (86–88 MHz)

Two modes:

1. **Web player**: hidden WebView2 with the official web player; audio is captured via WASAPI process loopback. Sign in with the **Spotify login window (show/hide)** button.
2. **Spotify Premium via browser**: OAuth PKCE in the browser (`http://127.0.0.1:8766/callback`), then Spotify Web API + official Web Playback SDK in hidden WebView2. Requires a Premium subscription.

Tracks for the Premium mode come from `top/tracks`, `me/tracks`, or `recently-played`; playback is controlled via Web API/SDK. Audio is still captured through WASAPI and routed through the game's radio output.
