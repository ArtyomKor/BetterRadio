# Installation and setup

**English** | [Русский](Installation-RU)

## Requirements

- My Summer Car or My Winter Car with **MSCLoader 1.4.2**.
- .NET Framework 3.5 (Unity Full profile) to build from source.
- Microsoft Edge **WebView2 Runtime** — for Spotify.

## Installation

1. Download `BetterRadio.dll` from GitHub Releases (or build it yourself).
2. Copy `BetterRadio.dll` to the game's `Mods` folder. Separate `radio_core.dll` files are not needed — the core is embedded into the DLL.
3. Start the game and open the mod settings in MSCLoader.

## Signing in to Yandex Music

In BetterRadio settings, click **Sign in to Yandex Music** and confirm the code on the page that opens.

## Signing in to Spotify

Two options:

- **Web player (legacy)**: click **Spotify login window (show/hide)** and sign in to the official web player in the hidden WebView2 window.
- **Spotify Premium via browser**: click **Spotify Premium: sign in with browser**. `SPOTIFY_CLIENT_ID` must be set at build time (environment variable or `native/.cargo/config.toml`), and the Spotify app redirect URI must be `http://127.0.0.1:8766/callback`.

## Frequencies and channels

| Where | Station |
|-------|---------|
| Car radio | Yandex Music: 76–78 MHz, Spotify: 86–88 MHz |
| Home stereo | `YANDEX`, `SPOTIFY` in the channel cycle |
| Portable radio | `YANDEX`, `SPOTIFY` between the vanilla channels |

Other frequencies and vanilla stations are not affected.
