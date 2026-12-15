# API reference (`BetterRadio.Api`)

**English** | [Русский](API-Reference-RU)

## BetterRadioApi

| Method | Purpose |
|--------|---------|
| `RegisterModule(IRadioStationModule)` | Initialize a module and register its stations/settings |
| `RegisterStation(RadioStation)` | Register a station directly |
| `UnregisterStation(string id)` | Remove a station by id |
| `GetStations()` | List of `StationDescriptor` |
| `ActiveStationId` | Id of the currently playing station |
| `ApiVersion` | API version |

## RadioStation

Base class for a station.

- `Descriptor` — station description (`StationDescriptor`).
- `GetAvailability()` — `Available`, `Pending`, or `Unavailable`.
- `Start(StationContext context)` — start; return `true` on success.
- `Stop()` — stop.
- `Skip()` — skip the current track (defaults to `Context.Audio.Skip()`).
- `Tick()` — called every frame on the main thread for all registered stations (including inactive ones). Use it to update UI/status; check `Context` for active playback.
- `WarmUp()` — called once after the game world loads, before any radio is turned on. Use it for background resolution of the first tracks and `Http.Prefetch(...)`; do not block the main thread.
- `protected Context` — playback context while the station is active.

## StationDescriptor

`Id`, `Name`, `ShortName` (LCD label), `MinFrequencyMHz`, `MaxFrequencyMHz`, `FrequencyToleranceMHz` (default 0.05), `OnHomeStereo`, `OnPortableRadio`, `ChannelOrder`.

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
- `PrefetchTrack(StationTrack[, maxBytes])` — pre-download the beginning of an upcoming track (use for the next 2 songs)
- `StartPcmSink()` / `WritePcm(float[] samples, int frames)` / `WritePcm(float[] samples)`
- `Skip()`, `Stop()`, `SetPaused(bool)`, `SetGain(float)`
- `GetNativePlaybackInfo()` — playback state JSON (`state`, `track_id`, `title`, `artist`, `error`)

## Json

`Json.Parse`, `ParseObject`, `ParseArray`, `Serialize`, getters `GetString/GetLong/GetInt/GetDouble/GetBool/GetObject/GetArray/HasKey`.

## Http

- `Http.Response`: `Ok`, `StatusCode`, `Body`, `Error`, `Headers`, `SetCookies`, `IsSuccess`, `GetHeader(name)`.
- `Http.Get/Post/PostForm/Request/Request(...)` — requests automatically store `Set-Cookie` and send matching cookies from `Http.Cookies`.
- `Http.Cookies` (`CookieJar`) — shared jar; `Http.SaveCookies(path)` / `Http.LoadCookies(path)` persist it between sessions. Pass a separate `CookieJar` to `Http.Request(..., int timeoutMs, CookieJar cookies)` to isolate a service.
- `Http.WaitCallback(port, timeoutMs)` → `HttpCallbackResult` (`Ok`, `Error`, `Method`, `Path`, `Query`, `Target`) — one-shot loopback listener for OAuth.
- `Http.Prefetch(url[, maxBytes])` — background HTTP Range preload of the beginning of a track (1 MiB by default); URL-queue playback consumes the cached prefix and downloads only the remaining bytes.

## CookieJar

- `Set(url, setCookieHeader)` / `SetFromResponse(url, headers)` — parse `Set-Cookie` (expiry, `Max-Age`, `Domain`, `Path`, `Secure`, `HttpOnly`).
- `GetCookieHeader(url)` / `GetCookies(url)` / `GetAll()` — matching cookies for a URL (supports `http/https/ws/wss`).
- `SetCookie(...)`, `Remove(name, domain, path)`, `RemoveExpired()`, `Clear()`, `Count`.
- `Save(path)` / `Load(path)` — JSON persistence.

## WebSocket

`WebSocketConnection.Connect(url, headers[, cookies])`, `Send(text)`, `Poll(timeoutMs)`, `Close()`, `Dispose()`. Incoming cookies are captured from the handshake and stored in the jar; outgoing `Cookie` is added automatically unless supplied in `headers`.

`WebSocketEvent`: `Event` (`open`, `text`, `binary`, `closed`, `error`, `timeout`), `Data`, `Error`, `CloseCode`, `CloseReason`; convenience properties `IsOpen/IsText/IsError/IsClosed/IsTimeout`.
