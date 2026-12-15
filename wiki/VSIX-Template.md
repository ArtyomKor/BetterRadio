# VSIX template for Visual Studio

**English** | [Русский](VSIX-Template-RU)

The extension sources live in the `Template/` folder of the BetterRadio repository. The GitHub Actions workflow **Build VSIX template** builds `BetterRadioAddonTemplates.vsix` and uploads it as an artifact.

## Build

Requires Visual Studio 2022/2026 with MSBuild and the .NET Framework 4.8 targeting pack:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Template\build.ps1
```

Output: `Template\dist\BetterRadioAddonTemplates.vsix`.

## Installation

Close Visual Studio and run:

```powershell
& "<VS>\Common7\IDE\VSIXInstaller.exe" "Template\dist\BetterRadioAddonTemplates.vsix"
```

After starting VS: **Create a new project** → search for `BetterRadio Addon`.

## What the wizard does

- Auto-detects My Summer Car / My Winter Car folders via Steam (`SteamPath`/`InstallPath` and `steamapps\libraryfolders.vdf`).
- Sets the path to `BetterRadio.dll` (defaults to `<game>\Mods\BetterRadio.dll`).
- Mod name, author, version, target game selection (`Both (MSC + MWC)`, `My Winter Car`, `My Summer Car`).
- `Setup ModSettings`.
- Extra references: `PlayMaker`, `Assembly-CSharp`, `cInput`, `UnityEngine.UI`, `0Harmony`, `Assembly-CSharp-firstpass`.

## What gets generated

- A ready `.csproj` for .NET 3.5 / Unity 5 with configured references and DLL copying to `Mods`.
- `<Mod>.cs` with `Mod_OnLoad` registering the `MyStationModule` example.
- `MyStation.cs` — `RadioStation` example (URL queue; replace the placeholder URL).
- `MyStationModule.cs` — `IRadioStationModule` example with a settings section.
- Item templates **BetterRadio Station** and **BetterRadio Station Module** under Add → New Item.
