# BetterRadio Wiki

**Русский** | [English](Home)

Добро пожаловать в вики **BetterRadio** — модульного внутриигрового радио для My Summer Car / My Winter Car (MSCLoader 1.4.2, Unity 5.0, .NET 3.5).

## Разделы

- [Установка и настройка](Installation-RU)
- [Создание аддонов](Addon-Development-RU)
- [Справочник API](API-Reference-RU)
- [VSIX-шаблон для Visual Studio](VSIX-Template-RU)
- [Пример SoundCloud](SoundCloud-Example-RU)
- [Яндекс Музыка и Spotify](Built-In-Stations-RU)
- [Решение проблем](Troubleshooting-RU)

## Что умеет BetterRadio

- Отдельные станции — модули на публичном C# API (`BetterRadio.dll`), без написания Rust.
- Автомобильные диапазоны, домашняя стереосистема и портативное радио.
- Готовые станции Яндекс Музыка (76–78 МГц) и Spotify (86–88 МГц).
- Готовые помощники для аддонов: JSON, HTTP и WebSocket.
- Английский интерфейс по умолчанию, русский для русскоязычных пользователей.

## Быстрый старт для разработчика аддона

1. Установи [VSIX-шаблон](VSIX-Template-RU) (или создай проект вручную по [Addon-Development](Addon-Development-RU)).
2. Создай проект **BetterRadio Addon**, укажи пути к игре и `BetterRadio.dll` в окне мастера.
3. Реализуй станцию (наследник `RadioStation`) или модуль (`IRadioStationModule`).
4. Зарегистрируй её в `Mod_OnLoad` через `BetterRadioApi.RegisterStation(...)` / `RegisterModule(...)`.
5. Собери DLL командой `msbuild <Project>.csproj /p:Configuration=Release`.
