# BetterRadio

**English** | [Русский](README.ru.md)

In-game radio mod for **My Summer Car / My Winter Car** (MSCLoader 1.4.2, Unity 5.0, .NET 3.5) that adds two online stations to car radios, home stereo/boomboxes and the portable radio:

| Band | Station | Implementation |
|------|---------|----------------|
| **76.0–78.0 MHz** | Yandex Music — “My Wave” | Yandex Music Android API (OAuth Device Flow), MP3 streamed and decoded in Rust with Symphonia |
| **86.0–88.0 MHz** | Spotify | Official Spotify web player in a hidden WebView2 window; audio captured with WASAPI Process Loopback |

Outside these bands the vanilla radio (including atmospheric static) is untouched. On our bands the mod feeds PCM through the game's **native radio path**: the stream is assigned to the game's `RADIO/RadioChannels/Static` AudioSource, so 3D position (`SoundSpeaker`), volume knob, radio filters and distance falloff all remain native. Static is muted only while a station is actually active; without a Yandex token or a Spotify web login the interference remains.

## Features

- **Yandex Music** without Plus limits: Device Flow login, continuous “My Wave” batches (all ~5 tracks from each rotor response), 100-track recent history deduplication, 2-second crossfade.
- **Spotify (Plan Z)** via the official web player: Spotify handles account, recommendations, ads and Widevine DRM inside WebView2. The mod injects a small JS controller (play/pause/next, media metadata) and captures only the WebView2 process tree audio via Windows WASAPI Process Loopback. While playing, the WebView2 mixer volume is temporarily lowered to -80 dB (the float stream is still captured and amplified back in Rust) and restored on stop, so the music is audible only through the car radio.
- **Native radio integration**: one shared 10-second stereo f32 ring buffer; streaming `AudioClip` (`stream = true`, 4096-frame buffer); output through the game's `Static` AudioSource and its filters.
- **Home stereo / boombox & portable radio**: separate `YANDEX` and `SPOTIFY` stations in their channel cycle (the boombox shows them on the LCD; the portable radio keeps its two vanilla channels and inserts `YANDEX`/`SPOTIFY` between them), preserving all vanilla stations and volume knobs.
- **Single-file install**: `radio_core.dll` is LZ4-compressed, XOR-obfuscated and embedded in `BetterRadio.dll`, extracted to `%TEMP%\BetterRadio\radio_core_<hash>.extra` and loaded with `LoadLibraryW`. Users copy only `BetterRadio.dll` to `Mods`.
- **Low-overhead WebView2 usage**: starts lazily only for Spotify/login; drops to `MemoryUsageLevel::Low` while paused.
- **Settings**: Yandex login, Spotify login-window toggle (hidden by default, auto-hides after login), “Now playing” line, one **Skip track** button + rebindable **F6** keybind.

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
- `native\.cargo\config.toml` — set `YANDEX_CLIENT_ID` and `YANDEX_CLIENT_SECRET` (Yandex Music Android client credentials used for Device Flow login and token refresh). They are embedded into `radio_core.dll` at compile time by `native/build.rs`.

Everything can also be supplied through environment variables (`MWC_MANAGED_DIR`, `MWC_MODS_DIR`, `YANDEX_CLIENT_ID`, `YANDEX_CLIENT_SECRET`) or MSBuild CLI properties (`/p:GameManagedDir=...`, `/p:MWCMODSFOLDER=...`). Without Yandex credentials the project still builds and Spotify works, but Yandex login/refresh returns a `not configured` error.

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

`Dockerfile` defines a Linux cross-compilation image with Rust + `cargo-xwin` (MSVC target), .NET SDK MSBuild, PowerShell 7 and pre-warmed Cargo/NuGet caches. It produces the same Windows `BetterRadio.dll` without Visual Studio and is used by the `Build container image` workflow (published as `ghcr.io/<owner>/betterradio-build:latest`).

```powershell
# Put game references into ./game-refs (UnityEngine.dll, MSCLoader.dll, PlayMaker.dll)
docker\build.ps1 -Rebuild
# Result: out\BetterRadio.dll
```

Inside CI the image is built and tested by `.github/workflows/docker.yml`; the local wrapper runs the same `/usr/local/bin/build-betterradio` entrypoint. Yandex credentials are taken from `native\.cargo\config.toml` (mounted with the repo) or `YANDEX_CLIENT_ID` / `YANDEX_CLIENT_SECRET` environment variables.

## Tests

```powershell
# Rust: 23 tests (crossfade, ring buffer, Yandex XML/JSON, OAuth JSON, status, FFI, HTTP, IPC, capture + volume guard)
cargo test --manifest-path native/Cargo.toml --lib

# C#: 25 tests (SimpleJson, RadioBands calibration/bands, LZ4 CorePacker)
dotnet test tests\BetterRadio.Tests\BetterRadio.Tests.csproj -c Release
```

CI (`.github/workflows/`):

- **tests.yml**
  - `rust-tests` (windows-latest): `cargo fmt --check`, `cargo clippy -- -D warnings`, `cargo test`;
  - `csharp-unit-tests` (ubuntu-latest): `dotnet test`;
  - `mod-compile-check` (windows-latest): builds `native/`, builds Unity/MSCLoader/PlayMaker stubs from `tests/ReferenceStubs`, compiles the mod against them.
- **build.yml** (ubuntu-latest, runs on `v*` tags and manual `workflow_dispatch`): pulls the prebuilt Docker build image `ghcr.io/<owner>/betterradio-build:<content-hash>` (if that exact image is missing it builds it locally from `Dockerfile`, never silently using a stale image), checks out the private game references, runs `/usr/local/bin/build-betterradio` inside the container to build `radio_core.dll` and `BetterRadio.dll`, uploads the artifact, and attaches it to GitHub Release. `GAME_REFS_TOKEN` is required; a tag build also requires the Yandex credentials.
- **docker.yml** (ubuntu-latest): builds and pushes the prebuilt build image to GHCR and runs a smoke build inside it.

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
   - secret **`YANDEX_CLIENT_ID`** and **`YANDEX_CLIENT_SECRET`** — Yandex Music Android client credentials (embedded into the native core at build time).
4. Open **Settings → Actions → General → Workflow permissions** and allow **Read and write permissions** (needed to create the GitHub Release).
5. Push a version tag:

   ```powershell
   git tag v1.3.0
   git push origin v1.3.0
   ```

   `build.yml` runs the build inside the prebuilt Docker container (pull the content-tagged image from GHCR, or local `docker build` fallback): it compiles `radio_core.dll` with `cargo-xwin`, embeds it into `BetterRadio.dll` compiled against the real game DLLs, uploads the artifact, and attaches `BetterRadio.dll` to the GitHub Release for the tag. A tag build fails if `GAME_REFS_TOKEN` or the Yandex credentials are missing.

## Usage

1. Copy `BetterRadio.dll` to `My Winter Car\Mods` (no separate `radio_core.extra` needed).
2. Open mod settings → **“Войти в Яндекс Музыку”** and confirm the device code in the browser.
3. For Spotify press **“Окно входа Spotify (показать/скрыть)”**, log in once in the official web player window; it auto-hides and persists cookies in `%TEMP%\BetterRadio\SpotifyWebView2`.
4. Tune the car radio to **76–78 MHz** (Yandex) or **86–88 MHz** (Spotify). On the home stereo/boombox and portable radio, cycle channels with the channel button/knob to reach `YANDEX` and `SPOTIFY`.
5. Skip with the settings button or **F6** (rebindable under MSCLoader keybinds).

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

## License

MIT — see [LICENSE](LICENSE).
