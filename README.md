# BetterRadio

**English** | [Русский](README.ru.md)

<p align="center"><img src="icon.png" width="256" alt="BetterRadio icon"></p>

In-game radio mod for **My Summer Car / My Winter Car** (MSCLoader 1.4.2, Unity 5.0, .NET 3.5) that adds three online stations to car radios, in-car CD players, home stereo/boomboxes and the portable radio:

| Band | Station | Implementation |
|------|---------|----------------|
| **74.0–75.0 MHz** | YouTube | User-pasted playlist/mix links, in-game IMGUI window (F8), C# playlist parsing and direct audio URL resolution through InnerTube; no account required |
| **76.0–77.0 MHz** | Yandex Music — “My Wave” | Yandex Music Android API (OAuth Device Flow), MP3 streamed and decoded in Rust with Symphonia |
| **85.0–86.0 MHz** | Spotify | Official Spotify web player or Spotify Premium OAuth + Web API/Web Playback SDK in a hidden WebView2 window; audio captured with WASAPI Process Loopback |

Outside these bands the vanilla radio (including atmospheric static) is untouched. On our bands the mod feeds PCM through the game's **native radio path**: the stream is assigned to the game's `RADIO/RadioChannels/Static` AudioSource, and its loudness, 3D range and spatial blend are matched to the vanilla `Channel1`/`Folk` sources, so 3D position (`SoundSpeaker`), the car volume knob, radio filters and distance falloff all remain native. While a station is active the other vanilla sources (`Channel1`, `Folk`, `StaticAntenna`) are muted and restored on stop; without a Yandex token or a Spotify web login the vanilla interference remains.

## Features

- **Common in-game window (F8)**: now playing, pause/skip/previous icon controls, and one chronological queue/history list for every `TrackListStation` (current track is highlighted and auto-scrolled; click any track to play it). The window has tabs for stations that opt in (`ShowInWindow`) and station-specific sections via the public `BuildWindowUi(StationWindowPanel)` API.
- **YouTube**: paste a playlist/mix link in the common window (F8) and press Load; until a playlist is loaded the station is hidden from the car/home/portable channel cycles and never spams the console with reminders. While the radio is tuned to YouTube, the playlist is shown in the unified queue/history list, any track can be clicked to play, and the playlist loops continuously with a random tune-in start. Audio is resolved and streamed directly without an account (preferring the iOS InnerTube producer client for reliable Range requests). The mod also advertises itself on the local network via DIAL/SSDP as **BetterRadio** and shows a YouTube **TV pairing code** in the window, so the YouTube mobile app can cast/control the station.
- **Yandex Music** without Plus limits: Device Flow login, continuous “My Wave” batches (all ~5 tracks from each rotor response), 100-track recent history deduplication, 2-second crossfade.
- **Spotify (two modes)**: the legacy mode uses the official web player in WebView2 (cookies login); the Premium mode signs in with OAuth PKCE in the browser, checks the Premium subscription/API market via Spotify Web API, and controls playback with the official Web Playback SDK. Both keep account, recommendations/ads and Widevine DRM inside WebView2 and capture only the WebView2 process tree audio via Windows WASAPI Process Loopback. While playing, the WebView2 mixer volume is temporarily lowered to -80 dB (the float stream is still captured and amplified back in Rust) and restored on stop, so the music is audible only through the car radio.
- **Native radio integration**: one shared 10-second stereo f32 ring buffer; streaming `AudioClip` (`stream = true`, 4096-frame buffer); transparent unity-gain output with a soft limiter only above 0.98; output through the game's `Static` AudioSource with vanilla loudness, 3D range/spatial blend and filters.
- **Home stereo / boombox, in-car CD player & portable radio**: separate `YOUTUBE`, `YANDEX` and `SPOTIFY` stations in their channel cycle (the boombox and CD player show them on the LCD; the portable radio keeps its two vanilla channels and inserts the custom stations between them), preserving all vanilla stations and volume knobs.
- **Single-file install**: `radio_core.dll` is LZ4-compressed, XOR-obfuscated and embedded in `BetterRadio.dll`, extracted next to `BetterRadio.dll` in `Mods` as `radio_core_<hash>.extra` (falling back to `%TEMP%\BetterRadio` if `Mods` is not writable) and loaded with `LoadLibraryW`. Users copy only `BetterRadio.dll` to `Mods`.
- **Low-overhead WebView2 usage**: starts lazily on demand (and pre-initializes in the game menu when a saved Spotify web login exists); drops to `MemoryUsageLevel::Low` while paused.
- **Settings**: Yandex login, Spotify login-window toggle and Spotify Premium browser sign-in, “Now playing” line, a **Skip track** button + rebindable **F6** keybind, and an **Open BetterRadio window** button + rebindable **F8** keybind.

## Requirements

- Windows 10 2004+ / Windows 11 x64 (WASAPI process loopback requirement).
- My Summer Car or My Winter Car with MSCLoader 1.4.2.
- Microsoft Edge **WebView2 Runtime** (preinstalled on Windows 11) for Spotify.
- .NET Framework 3.5 (Unity Full profile) + Visual Studio 2022/2026 / MSBuild for the C# mod.
- Rust stable (edition 2024, `x86_64-pc-windows-msvc` target) for `native/`.
- PowerShell 5+ (part of Windows) for `pack_core.ps1`.
- .NET 8 SDK only for running C# unit tests.

## Build

### 1. Local configuration (first time only)

No machine paths or credentials are stored in the repository. Copy the gitignored templates and fill them in:

```powershell
Copy-Item src\Directory.Build.props.example src\Directory.Build.props
Copy-Item native\.cargo\config.toml.example native\.cargo\config.toml
```

- `src\Directory.Build.props` — set `GameManagedDir` (folder with `UnityEngine.dll`, `MSCLoader.dll`, `PlayMaker.dll`) and `MWCMODSFOLDER` (game's `Mods` folder, or `NONE`).
- `native\.cargo\config.toml` — set `YANDEX_CLIENT_ID` and `YANDEX_CLIENT_SECRET` (Yandex Music Android client credentials used for Device Flow login and token refresh) and, optionally, `SPOTIFY_CLIENT_ID` (Spotify app client id for the Premium browser OAuth mode). They are embedded into `BetterRadio.dll` at C# build time by `src\Tools\generate_credentials.ps1` into the gitignored `src\Generated\BuildCredentials.g.cs`.

Everything can also be supplied through environment variables (`MWC_MANAGED_DIR`, `MWC_MODS_DIR`, `YANDEX_CLIENT_ID`, `YANDEX_CLIENT_SECRET`, `SPOTIFY_CLIENT_ID`) or MSBuild CLI properties (`/p:GameManagedDir=...`, `/p:MWCMODSFOLDER=...`). Without Yandex credentials the project still builds and Spotify works, but Yandex login/refresh returns a `not configured` error; without `SPOTIFY_CLIENT_ID` the Premium browser mode is unavailable and Spotify falls back to the web-player mode.

### 2. Build the native core

```powershell
cargo build --manifest-path native/Cargo.toml --release --target x86_64-pc-windows-msvc --lib
```

This produces `native\target\x86_64-pc-windows-msvc\release\radio_core.dll`. Rebuild it whenever files in `native/` or the Yandex credentials change.

### 3. Build the C# mod

Run from the repository root in VS Developer PowerShell (or use the full path to `MSBuild.exe`):

```powershell
msbuild src\BetterRadio.csproj /p:Configuration=Release
```

`PackRustCore` runs `src\Tools\pack_core.ps1` to LZ4-compress and embed `radio_core.dll` into `src\Resources\radio_core.dat` (incremental), then compiles `src\bin\Release\BetterRadio.dll`. The `CopyToMods` MSBuild target copies `BetterRadio.dll` to `MWCMODSFOLDER` (skip with `/p:MWCMODSFOLDER=NONE`). Users only need this single `BetterRadio.dll` in `Mods`.

After pulling new commits, repeat steps 2 and 3. A clean clone builds the same way after step 1.

Useful MSBuild properties:

- `RustCoreProjectDir` — default `..\native` relative to `src\`.
- `GameManagedDir` — folder containing `UnityEngine.dll`, `MSCLoader.dll`, `PlayMaker.dll` (from `src\Directory.Build.props`, `MWC_MANAGED_DIR`, or CLI).
- `MWCMODSFOLDER` — output Mods folder (from `src\Directory.Build.props`, `MWC_MODS_DIR`, or CLI; set to `NONE` to skip copying).

### Docker build container

`Dockerfile` defines a self-contained Linux cross-compilation image with Rust + `cargo-xwin` (MSVC target), .NET SDK MSBuild, PowerShell 7, pre-warmed Cargo/NuGet caches and the game's managed assemblies (`UnityEngine.dll`, `MSCLoader.dll`, `PlayMaker.dll`) baked into `/opt/game-refs`. It produces the same Windows `BetterRadio.dll` without Visual Studio. The `Build container image` workflow downloads the assemblies from the private `game-refs` repository and publishes the image to `ghcr.io/<owner>/betterradio-build` as `:latest` and `:<content-hash>`.

```powershell
# Put game references into ./game-refs (UnityEngine.dll, MSCLoader.dll, PlayMaker.dll)
docker\build.ps1 -Rebuild
# Result: out\BetterRadio.dll
```

Inside CI the image is built and smoke-tested by `.github/workflows/docker.yml`: it pulls the private game references, bakes the DLLs into `/opt/game-refs`, builds/pushes the image, then creates a fresh container from that image, copies the repository into `/work`, builds `BetterRadio.dll` inside and extracts it. `build.yml` uses the same pattern for releases: it pulls the exact content-tagged image, creates a fresh container, copies the current sources into `/work` with `docker cp`, runs `/usr/local/bin/build-betterradio`, copies `out/BetterRadio.dll` back out and publishes it as an artifact/GitHub Release asset. The local wrapper runs the same entrypoint; Yandex credentials are taken from `native\.cargo\config.toml` (mounted with the repo) or `YANDEX_CLIENT_ID` / `YANDEX_CLIENT_SECRET` environment variables.

## Tests

```powershell
# Rust: 37 tests (audio buffer/crossfade/resampler, status, station FFI, native HTTP/streaming/prefetch, request headers, WebSocket FFI, Spotify SDK IPC, capture + volume guard)
cargo test --manifest-path native/Cargo.toml --lib

# C#: 28 tests (Json, CookieJar, Localization tables, RadioBands calibration, StationDescriptor, LZ4 CorePacker, Spotify WebView data migration, track headers)
dotnet test tests\BetterRadio.Tests\BetterRadio.Tests.csproj -c Release
```

CI (`.github/workflows/`):

- **tests.yml**
  - `rust-tests` (windows-latest): `cargo fmt --check`, `cargo clippy -- -D warnings`, `cargo test`;
  - `csharp-unit-tests` (ubuntu-latest): `dotnet test`;
  - `mod-compile-check` (windows-latest): builds Unity/MSCLoader/PlayMaker stubs from `tests/ReferenceStubs` and compiles the mod against them with `/p:RustCoreEnabled=false` (no Rust build needed for compile check).
- **build.yml** (ubuntu-latest, runs on `v*` tags and manual `workflow_dispatch`): pulls the exact content-tagged build image `ghcr.io/<owner>/betterradio-build:<content-hash>` (fails if it is missing — never silently uses a stale image), creates a container from it, copies the current sources into `/work`, builds `radio_core.dll` and `BetterRadio.dll` inside the container, copies `BetterRadio.dll` back out, uploads the artifact, and attaches it to GitHub Release. A tag build requires the Yandex credentials; `GAME_REFS_TOKEN` is not needed here because the image already contains the game assemblies.
- **docker.yml** (ubuntu-latest): checks out the private game references, bakes them into the build image, builds and pushes `:latest` and `:<content-hash>` to GHCR, then runs a smoke build in a fresh container created from the pushed image. Requires `GAME_REFS_TOKEN`.

### Automated GitHub release build

GitHub-hosted runners do not contain the game's managed assemblies, and GitHub Actions secrets are limited to 48 KB — the required DLLs do not fit even when zipped and base64-encoded. Store them once in a separate **private** repository and let the workflow download them with a read-only token:

1. Create a private repository `<owner>/BetterRadio-game-refs` (or use another name and set the repository variable `GAME_REFS_REPO` to `owner/repo`). Package the game assemblies into `game-refs.zip` and upload it to the repository root on the default branch:

   ```powershell
   $managed = "C:\PATH\TO\My Winter Car\mywintercar_Data\Managed"
   $stage = "$env:TEMP\BetterRadio-game-refs"
   New-Item -ItemType Directory -Force $stage | Out-Null
   Copy-Item "$managed\UnityEngine.dll", "$managed\MSCLoader.dll", "$managed\PlayMaker.dll" $stage
   Compress-Archive -Path "$stage\*.dll" -DestinationPath "game-refs.zip" -Force
   ```

2. Create a **fine-grained personal access token** with access to only `BetterRadio-game-refs` and repository permission **Contents: Read-only**.
3. In the main repository open **Settings → Secrets and variables → Actions** and add:
   - secret **`GAME_REFS_TOKEN`** — the fine-grained token from step 2;
   - secret **`YANDEX_CLIENT_ID`** and **`YANDEX_CLIENT_SECRET`** — Yandex Music Android client credentials (embedded at build time);
   - secret **`SPOTIFY_CLIENT_ID`** — optional Spotify app client id for Premium browser OAuth mode.
4. Open **Settings → Actions → General → Workflow permissions** and allow **Read and write permissions** (needed to create the GitHub Release).
5. Push a version tag:

   ```powershell
   git tag v2.1.1
   git push origin v2.1.1
   ```

   Before the first release (or after changing `Dockerfile`/`docker/**`/`native/Cargo.*`), run/verify the **Build container image** workflow: it bakes the game DLLs into the content-tagged GHCR image. Then `build.yml` pulls that exact image, creates a container, copies the repository sources into `/work`, compiles `radio_core.dll` with `cargo-xwin`, embeds it into `BetterRadio.dll` compiled against the baked game DLLs, copies `BetterRadio.dll` out, uploads the artifact, and attaches it to the GitHub Release for the tag. A tag build fails if the content-tagged image or the Yandex credentials are missing.

## Usage

1. Copy `BetterRadio.dll` to `My Winter Car\Mods` (no separate `radio_core.extra` needed).
2. Open mod settings → **“Sign in to Yandex Music”** and confirm the device code in the browser.
3. For Spotify, either press **“Spotify login window (show/hide)”** and log in once in the official web player window (cookies persist in `<game>\BetterRadio\SpotifyWebView2`, migrated automatically from the old temp folder on first start), or use **“Spotify Premium: sign in with browser”** with a Premium account when `SPOTIFY_CLIENT_ID` was set at build time.
4. Tune the car radio to **74-75 MHz** (YouTube), **76-77 MHz** (Yandex) or **85-86 MHz** (Spotify). On the home stereo/boombox, in-car CD player and portable radio, cycle channels with the channel button/knob to reach `YOUTUBE`, `YANDEX` and `SPOTIFY`. For YouTube press **F8** (or the settings button), paste a playlist/mix link and press Load.
5. Skip with the settings button or **F6** (rebindable under MSCLoader keybinds).

## Self-update (MSCLoader built-in)

BetterRadio uses MSCLoader's built-in self-update mechanism (MSCLoader 1.3+).

One-time setup (mod author, requires Steam):
1. Log in at <http://my-summer-car.ovh/manage/> via Steam and paste the auth command shown there into the MSCLoader console (`~` in the main menu).
2. With the current `BetterRadio.dll` in `Mods`, run `metadata create BetterRadio` once to register the mod metadata on the MSCLoader server.
3. For every new release: bump `Version` in `src/BetterRadio.cs` and `AssemblyVersion`/`AssemblyFileVersion` in `src/Properties/AssemblyInfo.cs`, build `BetterRadio.dll`, run the game, and execute `metadata update BetterRadio`; choose **Upload Updated Mod** to upload the currently running DLL as a self-update zip (`Update Mod version only` only updates the version number if links are configured on the website).

MSCLoader then checks for updates on launch / via its **Updates** tab, downloads the update and applies it on the next game restart. The GitHub Release asset remains the manual download; in-game auto-update is served by the MSCLoader metadata server.

## Audio data path

```
Yandex:  api.music.yandex.net → reader thread → Symphonia f32 PCM → AudioWriter (2 s crossfade)
         → ring buffer (44100×2×10) → read_audio_buffer → AudioClip PCM callback
         → native Static AudioSource → Unity audio output

Spotify: WebView2 (official web player) → WebView2 process tree audio
         → WASAPI Process Loopback → AudioWriter (direct) → same ring buffer → same native path
```

Notes:

- The Yandex decoder assumes 44.1 kHz stereo PCM (standard for Yandex MP3 streams).
- Spotify availability depends on Spotify's regional service/account; the mod does not embed or bypass Widevine DRM.
- WebView2 is the lightest practical engine that supports DRM-protected Spotify; lighter engines (WebKit/Ultralight/Servo) do not support Widevine.

## Station modules (API for other mods)

Stations are pluggable modules that third-party mods can add by referencing `BetterRadio.dll`:

- `BetterRadio.Api.BetterRadioApi` provides `RegisterModule(IRadioStationModule)`, `RegisterStation(RadioStation)`, `UnregisterStation(string id)`, `GetStations()`, `ActiveStationId` and `ApiVersion`.
- `RadioStation` describes the station (`StationDescriptor`: id, name, short LCD name, car frequency band and tolerance, home-stereo / portable-radio flags, channel order), reports `GetAvailability()`, and implements `Start(StationContext)`, `Stop()`, `Skip()` and optional `Tick()` (called on the main thread every frame for all registered stations, even inactive ones, so modules can update settings UI). `WarmUp()` is called once after the world loads; override `BuildWindowUi(StationWindowPanel)` to add station-specific controls, `HasCustomWindowContent` to reserve extra space for them, and `ShowInWindow` to hide the station tab while keeping it playable.
- `TrackListStation` is the easy way to build URL stations: implement `FetchTracks(int maxTracks)` (called on a background thread, may run before `OnStart`) returning a `TrackBatch` of up to 5 `ITrack` items (or use `StationTrack`); the core handles queueing, prefetching, playlist caching and playback. Set `TrackBatch.IsPlaylist` / `PlaylistComplete` for a bounded playlist (up to 64 tracks, cached in RAM up to 16 MiB per track) — the core collects it, shuffles it and loops it until the station stops. Optional hooks: `OnStart(StationContext)` / `OnStop()`, `OnTrackChanged(ITrack, int)`, and `CanResolveTracks` / `ResolveTrack(ITrack)` for remote queues that provide only track IDs/titles. The first track on activation starts at a random offset (quick stop/start within 1.5 s resumes the same position); `ITrack.StartOffsetMs` and `ITrackHeaders` (per-track HTTP headers) are supported.
- `TrackListStation.Session` (`TrackListSession`) exposes queue/playback state and controls: `Queue`, `History`, `CurrentTrack`, `CurrentIndex`, `State`, `Error`, `PositionMs`, `DurationMs`, `Paused`, `Gain`, `GetState()`, `PlayIndex`, `PlayTrack`, `ReplaceQueue(tracks, startIndex, startOffsetMs, loop, randomizeFirstTrack)` and `Skip()` — useful for Ynison-like remote synchronization.
- `StationContext.Audio` provides two audio backends:
  - **URL queue** — `StartUrlQueue()` + `EnqueueTrack(StationTrack)` (or `EnqueueTrack(track, startOffsetMs)`) streams HTTP(S) tracks (MP3/AAC/M4A/OGG/FLAC).
  - **PCM sink** — `StartPcmSink()` + `WritePcm(float[])` accepts interleaved stereo 44.1 kHz float samples produced by your C# code.
- `StationContext` also provides `SetNowPlaying`, `SetStatus`, `ReportError`, `Log` and `LogError`; `IBetterRadioHost.AddSettingsSection` adds UI to the mod settings panel, and `StationWindowPanel` offers `AddHeader/AddText/AddSeparator/AddButton/AddSmallButton/AddTextField/AddToggle/BeginHorizontal/EndHorizontal/AddFlexibleSpace/AddSpace/BeginScrollView/EndScrollView` for the in-game window.
- `BetterRadio.Api.Json` — built-in JSON parser/serializer for .NET 3.5 (objects, arrays, unicode escapes, typed getters, `Serialize`), so add-on mods do not need to bundle their own JSON library.
- `BetterRadio.Api.Http` - HTTP client for add-on modules: `Http.Get/Post/PostForm/Request` return `HttpResponse` (`Ok`, `StatusCode`, `Body`, `Error`, `Headers`, `SetCookies`, `IsSuccess`, `GetHeader`), `Http.WaitCallback(port, timeoutMs)` provides a one-shot loopback OAuth callback listener, and `Http.Prefetch(url[, maxBytes[, headers]])` downloads the beginning of an upcoming track in the background so URL-queue playback starts instantly. Cookies from `Set-Cookie` are stored in `Http.Cookies` (`CookieJar`, with `Save`/`Load` persistence) and sent automatically; `Http.Request(..., CookieJar)` supports a separate jar. `StationAudio.PrefetchTrack(track)` is a convenience wrapper for upcoming tracks.
- `BetterRadio.Api.WebSocketConnection` - WebSocket client (`Connect`, `Send`, `Poll`, `Close`) for real-time APIs and remote control; uses stored cookies for the handshake and captures handshake `Set-Cookie`.

Full third-party add-on example: [SoundCloudExample](https://github.com/ArtyomKor/SoundCloudExample) (OAuth PKCE, token storage, recommendations, URL-queue playback).

Minimal example:

```csharp
using BetterRadio.Api;

public sealed class ExampleStation : TrackListStation
{
    private readonly StationDescriptor _d = new StationDescriptor("example", "Example FM", "EXAMPLE")
    {
        MinFrequencyMHz = 90.0f, MaxFrequencyMHz = 92.0f,
        OnHomeStereo = true, OnPortableRadio = true, ChannelOrder = 50
    };
    public override StationDescriptor Descriptor { get { return _d; } }

    public override TrackBatch FetchTracks(int maxTracks)
    {
        var batch = new TrackBatch();
        for (int i = 0; i < maxTracks; i++)
            batch.Add("https://example.com/track" + i + ".mp3", "Track " + i, "Artist", "mp3", 0);
        return batch;
    }
}

// In your mod setup:
BetterRadioApi.RegisterStation(new ExampleStation());
```

For custom audio pipelines or manual queue control, inherit `RadioStation` directly and implement `Start(StationContext)` / `Stop()` with `StationContext.Audio`; the VSIX wizard can generate a project for either `TrackListStation` (recommended) or `RadioStation`.

Built-in UI/console strings are English by default and Russian when the game/OS language is Russian. Third-party modules can provide their own localized strings.

## License

MIT — see [LICENSE](LICENSE).
