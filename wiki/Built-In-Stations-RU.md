# Встроенные станции

**Русский** | [English](Built-In-Stations)

Обе встроенные станции реализованы как обычные модули на публичном API BetterRadio (`RadioStation` / `IRadioStationModule`) и C#.

## Яндекс Музыка (76–78 МГц)

- Авторизация: OAuth Device Flow (кнопка в настройках), токены в `BetterRadio_tokens.json`, обновление через C# HTTP.
- Плейлист: «Моя волна» — запросы к rotor API, получение прямых ссылок треков и очередь URL-потока.
- Ynison: подключение через общий WebSocket API BetterRadio; телефон видит устройство **BetterRadio**, поддерживаются пауза/продолжение, выбор трека/очереди, громкость.

## Spotify (86–88 МГц)

Два режима:

1. **Веб-плеер**: скрытый WebView2 с официальным веб-плеером; звук захватывается WASAPI process loopback. Вход — кнопкой «Окно входа Spotify».
2. **Spotify Premium через браузер**: OAuth PKCE в браузере (`http://127.0.0.1:8766/callback`), затем Spotify Web API + официальный Web Playback SDK в скрытом WebView2. Нужна подписка Premium.

Треки для Premium-режима берутся из `top/tracks`, `me/tracks` или `recently-played`; управление — через Web API/SDK. Звук по-прежнему захватывается WASAPI и выводится через штатный радиотракт игры.
