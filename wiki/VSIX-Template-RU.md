# VSIX-шаблон для Visual Studio

**Русский** | [English](VSIX-Template)

Исходники расширения находятся в папке `Template/` репозитория BetterRadio. GitHub Actions workflow **Build VSIX template** собирает `BetterRadioAddonTemplates.vsix` и загружает его как artifact.

## Сборка

Требуется Visual Studio 2022/2026 с MSBuild и .NET Framework 4.8 targeting pack:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Template\build.ps1
```

Результат: `Template\dist\BetterRadioAddonTemplates.vsix`.

## Установка

Закрой Visual Studio и запусти:

```powershell
& "<VS>\Common7\IDE\VSIXInstaller.exe" "Template\dist\BetterRadioAddonTemplates.vsix"
```

После запуска VS: **Create a new project** → поиск `BetterRadio Addon`.

## Что умеет мастер

- Автопоиск папок My Summer Car / My Winter Car через Steam (`SteamPath`/`InstallPath` и `steamapps\libraryfolders.vdf`).
- Путь к `BetterRadio.dll` (по умолчанию `<игра>\Mods\BetterRadio.dll`).
- Имя мода, автор, версия, выбор целевой игры (`Both (MSC + MWC)`, `My Winter Car`, `My Summer Car`).
- `Setup ModSettings`.
- Дополнительные ссылки: `PlayMaker`, `Assembly-CSharp`, `cInput`, `UnityEngine.UI`, `0Harmony`, `Assembly-CSharp-firstpass`.

## Что создаётся

- Готовый `.csproj` под .NET 3.5 / Unity 5 с настроенными ссылками и копированием DLL в `Mods`.
- `<Mod>.cs` с `Mod_OnLoad`, регистрирующим пример `MyStationModule`.
- `MyStation.cs` — пример `RadioStation` (URL-очередь; замените URL-заглушку).
- `MyStationModule.cs` — пример `IRadioStationModule` с секцией настроек.
- Item-шаблоны **BetterRadio Station** и **BetterRadio Station Module** в Add → New Item.
