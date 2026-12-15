# SoundCloud example

**English** | [Русский](SoundCloud-Example-RU)

A complete addon example: `SoundCloudExample` (a separate repository/folder).

- **SoundCloud** station at 90–92 MHz, `SNDCLD`.
- OAuth 2.1 Authorization Code + PKCE via the browser and a local callback (`BetterRadio.Api.Http.WaitCallback`).
- Token storage and automatic refresh (`SoundCloudExample_tokens.json`).
- Recommendations: starts from the personal `/stream` feed (or a playlist), then expands with related tracks via `/tracks/{id}/related`.
- Uses `BetterRadio.Api.Json` and `BetterRadio.Api.Http`, with no custom JSON parser and no `System.Net`.

## Setup

1. Set your values in `SoundCloudConfig` (`SoundCloudAuth.cs`): `DefaultClientId`, `DefaultClientSecret`, `DefaultRedirectUri = http://127.0.0.1:8765/callback`.
2. Build the project and install `SoundCloudExample.dll` into `Mods` (next to `BetterRadio.dll`).
3. In BetterRadio settings, click **Sign in to SoundCloud**.

## Build

```powershell
msbuild SoundCloudExample.csproj /p:Configuration=Release
```

For details, see the example's `README.md`.
