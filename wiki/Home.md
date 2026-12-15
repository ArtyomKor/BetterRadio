# BetterRadio Wiki

**English** | [Русский](Home-RU)

Welcome to the **BetterRadio** wiki — a modular in-game radio for My Summer Car / My Winter Car (MSCLoader 1.4.2, Unity 5.0, .NET 3.5).

## Sections

- [Installation and setup](Installation)
- [Addon development](Addon-Development)
- [API reference](API-Reference)
- [VSIX template for Visual Studio](VSIX-Template)
- [SoundCloud example](SoundCloud-Example)
- [Yandex Music and Spotify](Built-In-Stations)
- [Troubleshooting](Troubleshooting)

## What BetterRadio can do

- Separate stations as modules on the public C# API (`BetterRadio.dll`), without writing Rust.
- Car radio bands, home stereo, and portable radio.
- Built-in Yandex Music (76–78 MHz) and Spotify (86–88 MHz) stations.
- Built-in helpers for add-ons: JSON, HTTP (including cookies), and WebSocket.
- English UI by default, Russian for Russian-speaking users.

## Quick start for addon developers

1. Install the [VSIX template](VSIX-Template) (or create a project manually following [Addon-Development](Addon-Development)).
2. Create a **BetterRadio Addon** project and specify the game paths and `BetterRadio.dll` in the wizard.
3. Implement a station (subclass `RadioStation`) or a module (`IRadioStationModule`).
4. Register it in `Mod_OnLoad` via `BetterRadioApi.RegisterStation(...)` / `RegisterModule(...)`.
5. Build the DLL with `msbuild <Project>.csproj /p:Configuration=Release`.
