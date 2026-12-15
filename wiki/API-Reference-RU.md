# Справочник API (`BetterRadio.Api`)

**Русский** | [English](API-Reference)

## BetterRadioApi

| Метод | Назначение |
|-------|------------|
| `RegisterModule(IRadioStationModule)` | Инициализировать модуль и зарегистрировать его станции/настройки |
| `RegisterStation(RadioStation)` | Зарегистрировать станцию напрямую |
| `UnregisterStation(string id)` | Удалить станцию по id |
| `GetStations()` | Список `StationDescriptor` |
| `ActiveStationId` | Id текущей играющей станции |
| `ApiVersion` | Версия API |

## RadioStation

Базовый класс станции.

- `Descriptor` — описание станции (`StationDescriptor`).
- `GetAvailability()` — `Available`, `Pending` или `Unavailable`.
- `Start(StationContext context)` — запуск; вернуть `true` при успехе.
- `Stop()` — остановка.
- `Skip()` — пропуск трека (по умолчанию `Context.Audio.Skip()`).
- `Tick()` — вызывается каждый кадр в главном потоке для всех зарегистрированных станций (включая неактивные). Используйте для обновления UI/статусов; проверяйте `Context` на активность.
- `WarmUp()` — вызывается один раз после загрузки игрового мира, до включения радио. Используйте для фонового резолва первых треков и `Http.Prefetch(...)`; не блокируйте главный поток.
- `protected Context` — контекст во время работы станции.

## StationDescriptor

`Id`, `Name`, `ShortName` (надпись на LCD), `MinFrequencyMHz`, `MaxFrequencyMHz`, `FrequencyToleranceMHz` (по умолчанию 0.05), `OnHomeStereo`, `OnPortableRadio`, `ChannelOrder`.

## StationContext

- `StationId`
- `Audio` (`StationAudio`)
- `SetNowPlaying(title, artist)`, `SetStatus(state, title, artist)`, `ReportError(error)`
- `Log(message)`, `LogError(message)`

## StationSettingsPanel

- `AddHeader(title)`, `AddText(text)` → `StationSettingsLabel` (`SetValue`), `AddButton(text, onClick)`.
- `AddButtonWithVisibility(text, onClick)` → `StationSettingsButton` (`SetVisible(bool)`).

## StationAudio

- `StartUrlQueue()` / `EnqueueTrack(StationTrack)` / `GetPendingTrackCount()`
- `PrefetchTrack(StationTrack[, maxBytes])` — заранее скачать начало следующего трека (используйте для 2 следующих песен)
- `StartPcmSink()` / `WritePcm(float[] samples, int frames)` / `WritePcm(float[] samples)`
- `Skip()`, `Stop()`, `SetPaused(bool)`, `SetGain(float)`
- `GetNativePlaybackInfo()` — JSON состояния (`state`, `track_id`, `title`, `artist`, `error`)

## Json

`Json.Parse`, `ParseObject`, `ParseArray`, `Serialize`, геттеры `GetString/GetLong/GetInt/GetDouble/GetBool/GetObject/GetArray/HasKey`.

## Http

- `Http.Response`: `Ok`, `StatusCode`, `Body`, `Error`, `Headers`, `SetCookies`, `IsSuccess`, `GetHeader(name)`.
- `Http.Get/Post/PostForm/Request/Request(...)` — запросы автоматически сохраняют `Set-Cookie` и отправляют подходящие cookie из `Http.Cookies`.
- `Http.Cookies` (`CookieJar`) — общий cookie-jar; `Http.SaveCookies(path)` / `Http.LoadCookies(path)` сохраняют его между запусками. Отдельный `CookieJar` можно передать в `Http.Request(..., int timeoutMs, CookieJar cookies)`.
- `Http.WaitCallback(port, timeoutMs)` → `HttpCallbackResult` (`Ok`, `Error`, `Method`, `Path`, `Query`, `Target`) — одноразовый loopback-listener для OAuth.
- `Http.Prefetch(url[, maxBytes])` — фоновый HTTP Range-прогрев начала трека (по умолчанию 1 МиБ); при воспроизведении через URL-очередь кэшированный префикс используется сразу, докачиваются только остальные байты.

## CookieJar

- `Set(url, setCookieHeader)` / `SetFromResponse(url, headers)` — разбор `Set-Cookie` (срок действия, `Max-Age`, `Domain`, `Path`, `Secure`, `HttpOnly`).
- `GetCookieHeader(url)` / `GetCookies(url)` / `GetAll()` — подходящие cookie для URL (поддерживаются `http/https/ws/wss`).
- `SetCookie(...)`, `Remove(name, domain, path)`, `RemoveExpired()`, `Clear()`, `Count`.
- `Save(path)` / `Load(path)` — сохранение в JSON.

## WebSocket

`WebSocketConnection.Connect(url, headers[, cookies])`, `Send(text)`, `Poll(timeoutMs)`, `Close()`, `Dispose()`. Входящие cookie из handshake сохраняются в jar, исходящий `Cookie` подставляется автоматически, если не передан в `headers`.

`WebSocketEvent`: `Event` (`open`, `text`, `binary`, `closed`, `error`, `timeout`), `Data`, `Error`, `CloseCode`, `CloseReason`; удобные свойства `IsOpen/IsText/IsError/IsClosed/IsTimeout`.
