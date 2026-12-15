# Установка и настройка

**Русский** | [English](Installation)

## Требования

- My Summer Car или My Winter Car с **MSCLoader 1.4.2**.
- .NET Framework 3.5 (Unity Full profile) для сборки из исходников.
- Microsoft Edge **WebView2 Runtime** — для Spotify.

## Установка

1. Скачай `BetterRadio.dll` из GitHub Releases (или собери сам).
2. Скопируй `BetterRadio.dll` в папку `Mods` игры. Отдельные файлы `radio_core.dll` не нужны — ядро встроено в DLL.
3. Запусти игру, открой настройки мода в MSCLoader.

## Вход в Яндекс Музыку

В настройках BetterRadio нажми **Войти в Яндекс Музыку** / **Sign in to Yandex Music**, подтверди код на открывшейся странице.

## Вход в Spotify

Два варианта:

- **Веб-плеер (как раньше)**: кнопка **Окно входа Spotify** — войди в официальный веб-плеер в скрытом окне WebView2.
- **Spotify Premium через браузер**: кнопка **Spotify Premium: войти через браузер**. Для этого при сборке должен быть задан `SPOTIFY_CLIENT_ID` (переменная окружения или `native/.cargo/config.toml`), а redirect URI приложения Spotify — `http://127.0.0.1:8766/callback`.

## Частоты и каналы

| Где | Станция |
|-----|---------|
| Автомагнитола | Яндекс Музыка: 76–78 МГц, Spotify: 86–88 МГц |
| Домашняя стереосистема | `YANDEX`, `SPOTIFY` в цикле каналов |
| Портативное радио | `YANDEX`, `SPOTIFY` между штатными каналами |

Остальные частоты и штатные станции не затрагиваются.
