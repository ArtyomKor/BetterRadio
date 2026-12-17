# BetterRadio

[English](README.md) | **Русский**

<p align="center"><img src="icon.png" width="256" alt="Иконка BetterRadio"></p>

Внутриигровое радиомод для **My Summer Car / My Winter Car** (MSCLoader 1.4.2, Unity 5.0, .NET 3.5), добавляющий три онлайн-станции в автомобильные радио, CD-плеер в машине, домашний стерео/бумбокс и портативное радио:

| Диапазон | Станция | Реализация |
|----------|---------|------------|
| **74.0–75.0 МГц** | YouTube | Ссылка на плейлист/микс вставляется в игровом IMGUI-окне (F8), C# парсит плейлист и резолвит прямые аудио-URL через InnerTube; вход в аккаунт не нужен |
| **76.0–77.0 МГц** | Яндекс Музыка — «Моя волна» | Android API Яндекс Музыки (OAuth Device Flow), MP3 скачивается и декодируется в Rust через Symphonia |
| **85.0–86.0 МГц** | Spotify | Официальный веб-плеер Spotify или Spotify Premium через OAuth + Web API/Web Playback SDK в скрытом окне WebView2; звук захватывается через WASAPI Process Loopback |

Вне этих диапазонов штатное радио (включая атмосферные помехи) работает как в оригинале. На наших частотах PCM подаётся через **штатный радиотракт игры**: поток назначается AudioSource `RADIO/RadioChannels/Static`, а его громкость, 3D-дальность и пространственное смешивание подбираются под штатные источники `Channel1`/`Folk`, поэтому 3D-позиция (`SoundSpeaker`), ручка громкости автомобильного радио, фильтры радио и затухание по расстоянию остаются родными. Пока станция активна, остальные штатные источники (`Channel1`, `Folk`, `StaticAntenna`) глушатся и восстанавливаются при остановке; без токена Яндекса или входа в веб-плеер Spotify остаются штатные помехи.

## Возможности

- **Общее игровое окно (F8)**: текущий трек, иконки паузы/пропуска/назад и единый хронологический список очереди и истории для каждой `TrackListStation` (текущий трек подсвечен и автоматически прокручивается в видимую область; клик по любому треку запускает его). В окне есть вкладки станций, которые не скрывают себя (`ShowInWindow`), и собственные секции через публичный API `BuildWindowUi(StationWindowPanel)`.
- **YouTube**: вставьте ссылку на плейлист/микс в общем окне (F8) и нажмите «Загрузить»; до загрузки плейлиста станция скрыта из циклов каналов машины/домашней стереосистемы/портативного радио и не пишет напоминания в консоль. Когда радио настроено на YouTube, плейлист отображается в едином списке очереди/истории, любой трек можно запустить кликом, плейлист непрерывно зациклен и стартует со случайной позиции. Звук резолвится и стримится напрямую без аккаунта (с приоритетом iOS InnerTube producer-клиента для надёжных Range-запросов). Мод также анонсирует себя в локальной сети через DIAL/SSDP как **BetterRadio** и показывает в окне **код ТВ** YouTube, поэтому приложение YouTube на телефоне может транслировать/управлять станцией.
- **Яндекс Музыка** без ограничений Плюса: вход через Device Flow, непрерывные пачки «Моей волны» (все ~5 треков из каждого ответа rotor), защита от повторов по истории из 100 треков, кроссфейд 2 секунды.
- **Spotify (два режима)**: старый режим использует официальный веб-плеер в WebView2 (вход через cookies); режим Premium выполняет OAuth PKCE в браузере, проверяет подписку Premium и доступность API в регионе через Spotify Web API и управляет воспроизведением через официальный Web Playback SDK. Оба режима оставляют аккаунт, рекомендации/рекламу и Widevine DRM внутри WebView2 и захватывают только звук дерева процессов WebView2 через Windows WASAPI Process Loopback. На время воспроизведения громкость микшера WebView2 временно опускается до -80 дБ (float-поток при этом продолжает захватываться и усиливается обратно в Rust) и восстанавливается при остановке, поэтому музыка слышна только через автомобильное радио.
- **Интеграция со штатным радио**: общий кольцевой буфер на 10 секунд стерео f32; потоковый `AudioClip` (`stream = true`, буфер 4096 фреймов); прозрачное усиление 1:1 с мягким лимитером только выше 0.98; вывод через штатный `Static` AudioSource со штатной громкостью, 3D-дальностью/пространственным смешиванием и фильтрами.
- **Домашний стерео/бумбокс, CD-плеер в машине и портативное радио**: отдельные станции `YOUTUBE`, `YANDEX` и `SPOTIFY` в цикле каналов (бумбокс и CD-плеер показывают их на LCD; портативное радио сохраняет две штатные станции и вставляет пользовательские станции между ними), все штатные каналы и ручки громкости продолжают работать.
- **Установка одним файлом**: `radio_core.dll` сжимается LZ4, обфусцируется XOR и встраивается в `BetterRadio.dll`, при запуске распаковывается рядом с `BetterRadio.dll` в `Mods` как `radio_core_<hash>.extra` (с откатом в `%TEMP%\BetterRadio`, если папка `Mods` недоступна для записи) и загружается через `LoadLibraryW`. В `Mods` нужно копировать только `BetterRadio.dll`.
- **Экономное использование WebView2**: запускается лениво по необходимости (и предварительно инициализируется в меню игры, если сохранён вход в веб-плеер Spotify); на паузе переводится в `MemoryUsageLevel::Low`.
- **Настройки**: вход в Яндекс, кнопка окна входа Spotify и вход в Spotify Premium через браузер, строка «Сейчас играет», кнопка **«Пропустить трек»** + переназначаемая клавиша **F6**, а также кнопка **«Открыть окно BetterRadio»** + переназначаемая клавиша **F8**.

## Требования

- Windows 10 2004+ / Windows 11 x64 (нужен WASAPI process loopback).
- My Summer Car или My Winter Car с MSCLoader 1.4.2.
- Microsoft Edge **WebView2 Runtime** (предустановлен в Windows 11) для Spotify.
- .NET Framework 3.5 (профиль Unity Full) + Visual Studio 2022/2026 / MSBuild для C#-мода.
- Стабильный Rust (edition 2024, цель `x86_64-pc-windows-msvc`) для `native/`.
- PowerShell 5+ (входит в Windows) для `pack_core.ps1`.
- .NET 8 SDK — только для запуска C#-юнит-тестов.

## Сборка

### 1. Локальная конфигурация (один раз)

В репозитории нет локальных путей и учётных данных. Скопируйте игнорируемые git шаблоны и заполните их:

```powershell
Copy-Item src\Directory.Build.props.example src\Directory.Build.props
Copy-Item native\.cargo\config.toml.example native\.cargo\config.toml
```

- `src\Directory.Build.props` — укажите `GameManagedDir` (папка с `UnityEngine.dll`, `MSCLoader.dll`, `PlayMaker.dll`) и `MWCMODSFOLDER` (папка `Mods` игры или `NONE`).
- `native\.cargo\config.toml` — укажите `YANDEX_CLIENT_ID` и `YANDEX_CLIENT_SECRET` (креды Android-клиента Яндекс Музыки для Device Flow входа и обновления токена) и при желании `SPOTIFY_CLIENT_ID` (client id приложения Spotify для режима Premium через браузер). Они встраиваются в `BetterRadio.dll` на этапе сборки C# скриптом `src\Tools\generate_credentials.ps1` в игнорируемый git файл `src\Generated\BuildCredentials.g.cs`.

То же можно задать переменными окружения (`MWC_MANAGED_DIR`, `MWC_MODS_DIR`, `YANDEX_CLIENT_ID`, `YANDEX_CLIENT_SECRET`, `SPOTIFY_CLIENT_ID`) или свойствами MSBuild (`/p:GameManagedDir=...`, `/p:MWCMODSFOLDER=...`). Без кредов Яндекса проект всё равно собирается и Spotify работает, но вход/обновление токена Яндекса вернёт ошибку `not configured`; без `SPOTIFY_CLIENT_ID` режим Premium через браузер недоступен, и Spotify использует веб-плеер.

### 2. Сборка native-ядра

```powershell
cargo build --manifest-path native/Cargo.toml --release --target x86_64-pc-windows-msvc --lib
```

Результат — `native\target\x86_64-pc-windows-msvc\release\radio_core.dll`. Пересобирайте после изменений в `native/` или смены кредов Яндекса.

### 3. Сборка C#-мода

Из корня репозитория в Developer PowerShell для Visual Studio (или полным путём к `MSBuild.exe`):

```powershell
msbuild src\BetterRadio.csproj /p:Configuration=Release
```

`PackRustCore` запускает `src\Tools\pack_core.ps1`, LZ4-сжимает и встраивает `radio_core.dll` в `src\Resources\radio_core.dat` (инкрементально), затем собирает `src\bin\Release\BetterRadio.dll`. Таргет `CopyToMods` копирует `BetterRadio.dll` в `MWCMODSFOLDER` (отключить: `/p:MWCMODSFOLDER=NONE`). Пользователю в `Mods` нужен только этот один файл `BetterRadio.dll`.

После `git pull` повторите шаги 2 и 3. Чистый клон собирается так же после шага 1.

Полезные свойства MSBuild:

- `RustCoreProjectDir` — по умолчанию `..\native` относительно `src\`.
- `GameManagedDir` — папка с `UnityEngine.dll`, `MSCLoader.dll`, `PlayMaker.dll` (из `src\Directory.Build.props`, `MWC_MANAGED_DIR` или CLI).
- `MWCMODSFOLDER` — папка Mods для копирования (из `src\Directory.Build.props`, `MWC_MODS_DIR` или CLI; укажите `NONE`, чтобы не копировать).

### Docker-контейнер для сборки

`Dockerfile` описывает самодостаточный Linux-образ для кросс-компиляции: Rust + `cargo-xwin` (цель MSVC), .NET SDK MSBuild, PowerShell 7, прогретые кэши Cargo/NuGet и managed-сборки игры (`UnityEngine.dll`, `MSCLoader.dll`, `PlayMaker.dll`), вшитые в `/opt/game-refs`. Он собирает тот же Windows `BetterRadio.dll` без Visual Studio. Workflow `Build container image` скачивает сборки из приватного репозитория `game-refs` и публикует образ в `ghcr.io/<owner>/betterradio-build` с тегами `:latest` и `:<content-hash>`.

```powershell
# Положите DLL игры в ./game-refs (UnityEngine.dll, MSCLoader.dll, PlayMaker.dll)
docker\build.ps1 -Rebuild
# Результат: out\BetterRadio.dll
```

В CI образ собирается и проверяется workflow `.github/workflows/docker.yml`: он забирает приватные DLL игры, вшивает их в `/opt/game-refs`, собирает и публикует образ, затем создаёт свежий контейнер из этого образа, копирует в него репозиторий в `/work`, собирает `BetterRadio.dll` внутри и вытаскивает результат. `build.yml` для релизов делает то же самое: тянет образ с точным тегом по хешу содержимого, создаёт свежий контейнер, копирует текущие исходники в `/work` через `docker cp`, запускает `/usr/local/bin/build-betterradio`, забирает `out/BetterRadio.dll` обратно и публикует его как artifact/ассет GitHub Release. Локальная обёртка запускает тот же entrypoint; креды Яндекса берутся из `native\.cargo\config.toml` (монтируется вместе с репозиторием) или из переменных `YANDEX_CLIENT_ID` / `YANDEX_CLIENT_SECRET`.

## Тесты

```powershell
# Rust: 37 тестов (буфер/кроссфейд/ресемплер, статус, FFI станций, native HTTP/стриминг/прогрев, заголовки запросов, WebSocket FFI, Spotify SDK IPC, захват + контроль громкости)
cargo test --manifest-path native/Cargo.toml --lib

# C#: 28 тестов (Json, CookieJar, таблицы локализации, калибровка RadioBands, StationDescriptor, LZ4 CorePacker, миграция данных WebView2 Spotify, заголовки треков)
dotnet test tests\BetterRadio.Tests\BetterRadio.Tests.csproj -c Release
```

CI (`.github/workflows/`):

- **tests.yml**
  - `rust-tests` (windows-latest): `cargo fmt --check`, `cargo clippy -- -D warnings`, `cargo test`;
  - `csharp-unit-tests` (ubuntu-latest): `dotnet test`;
  - `mod-compile-check` (windows-latest): собирает заглушки Unity/MSCLoader/PlayMaker из `tests/ReferenceStubs` и компилирует мод против них с `/p:RustCoreEnabled=false` (без сборки Rust).
- **build.yml** (ubuntu-latest, запускается на тегах `v*` и вручную через `workflow_dispatch`): забирает образ `ghcr.io/<owner>/betterradio-build:<content-hash>` (если такого образа нет — падает с ошибкой, не используя молча устаревший образ), создаёт из него контейнер, копирует текущие исходники в `/work`, собирает внутри контейнера `radio_core.dll` и `BetterRadio.dll`, забирает `BetterRadio.dll` обратно, загружает artifact и прикрепляет его к GitHub Release. Для сборки тега нужны креды Яндекса; `GAME_REFS_TOKEN` не нужен, потому что DLL игры уже внутри образа.
- **docker.yml** (ubuntu-latest): забирает приватные DLL игры, вшивает их в образ сборки, публикует `:latest` и `:<content-hash>` в GHCR, затем делает smoke-сборку в свежем контейнере из опубликованного образа. Требует `GAME_REFS_TOKEN`.

### Автоматическая сборка релиза на GitHub

На GitHub-hosted раннерах нет managed-сборок игры, а размер секретов GitHub Actions ограничен 48 КБ — нужные DLL не помещаются даже в ZIP + base64. Поэтому они один раз кладутся в отдельный **приватный** репозиторий, откуда workflow скачивает их по read-only токену:

1. Создайте приватный репозиторий `<owner>/BetterRadio-game-refs` (или другое имя и задайте переменную репозитория `GAME_REFS_REPO` = `owner/repo`). Упакуйте DLL игры в `game-refs.zip` и загрузите архив в корень репозитория в ветку по умолчанию:

   ```powershell
   $managed = "C:\PATH\TO\My Winter Car\mywintercar_Data\Managed"
   $stage = "$env:TEMP\BetterRadio-game-refs"
   New-Item -ItemType Directory -Force $stage | Out-Null
   Copy-Item "$managed\UnityEngine.dll", "$managed\MSCLoader.dll", "$managed\PlayMaker.dll" $stage
   Compress-Archive -Path "$stage\*.dll" -DestinationPath "game-refs.zip" -Force
   ```

2. Создайте **fine-grained personal access token** с доступом только к `BetterRadio-game-refs` и правом **Contents: Read-only**.
3. В основном репозитории откройте **Settings → Secrets and variables → Actions** и добавьте:
   - секрет **`GAME_REFS_TOKEN`** — fine-grained токен из шага 2;
   - секреты **`YANDEX_CLIENT_ID`** и **`YANDEX_CLIENT_SECRET`** — креды Android-клиента Яндекс Музыки (встраиваются при сборке);
   - секрет **`SPOTIFY_CLIENT_ID`** — опциональный client id приложения Spotify для режима Premium через браузер.
4. Откройте **Settings → Actions → General → Workflow permissions** и разрешите **Read and write permissions** (нужно для создания GitHub Release).
5. Отправьте тег версии:

   ```powershell
   git tag v2.1.1
   git push origin v2.1.1
   ```

   Перед первым релизом (или после изменения `Dockerfile`/`docker/**`/`native/Cargo.*`) запустите/проверьте workflow **Build container image**: он вшивает DLL игры в образ в GHCR с тегом по хешу содержимого. Затем `build.yml` забирает этот образ, создаёт контейнер, копирует в `/work` исходники репозитория, компилирует `radio_core.dll` через `cargo-xwin`, встраивает его в `BetterRadio.dll`, скомпилированный против вшитых DLL игры, забирает `BetterRadio.dll` обратно, загружает artifact и прикрепляет его к GitHub Release этого тега. Сборка тега упадёт, если нужного образа или кредов Яндекса нет.

## Использование

1. Скопируйте `BetterRadio.dll` в `My Winter Car\Mods` (отдельный `radio_core.extra` больше не нужен).
2. Откройте настройки мода → **«Войти в Яндекс Музыку»**, подтвердите код устройства в браузере.
3. Для Spotify нажмите **«Окно входа Spotify (показать/скрыть)»** и один раз войдите в официальном веб-плеере (cookies сохранятся в `<папка игры>\BetterRadio\SpotifyWebView2`, при первом запуске данные автоматически переносятся из старой папки в `%TEMP%`), либо используйте **«Spotify Premium: войти через браузер»** с Premium-аккаунтом, если `SPOTIFY_CLIENT_ID` был задан при сборке.
4. Настройте радио машины на **74–75 МГц** (YouTube), **76–77 МГц** (Яндекс) или **85–86 МГц** (Spotify). На домашнем стерео/бумбоксе, CD-плеере в машине и портативном радио переключайте каналы кнопкой/ручкой до `YOUTUBE`, `YANDEX` и `SPOTIFY`. Для YouTube нажмите **F8** (или кнопку в настройках), вставьте ссылку на плейлист/микс и нажмите «Загрузить».
5. Пропуск трека — кнопкой в настройках или клавишей **F6** (переназначается в кейбиндах MSCLoader).

## Автообновление (встроенный механизм MSCLoader)

BetterRadio использует встроенный механизм самообновления MSCLoader (MSCLoader 1.3+).

Разовая настройка (для автора мода, нужен Steam):
1. Войдите через Steam на <http://my-summer-car.ovh/manage/> и вставьте команду авторизации с сайта в консоль MSCLoader (`~` в главном меню).
2. С текущим `BetterRadio.dll` в `Mods` один раз выполните `metadata create BetterRadio`, чтобы зарегистрировать метаданные мода на сервере MSCLoader.
3. Для каждого нового релиза: поднимите `Version` в `src/BetterRadio.cs` и `AssemblyVersion`/`AssemblyFileVersion` в `src/Properties/AssemblyInfo.cs`, соберите `BetterRadio.dll`, запустите игру и выполните `metadata update BetterRadio`; выберите **Upload Updated Mod**, чтобы загрузить текущую DLL как zip самообновления (`Update Mod version only` обновляет только номер версии, если на сайте настроены ссылки).

После этого MSCLoader сам проверяет обновления при запуске / во вкладке **Updates**, скачивает и применяет обновление при следующем перезапуске игры. Ассет GitHub Release остаётся для ручной загрузки; автообновление в игре раздаётся через сервер метаданных MSCLoader.

## Путь аудиоданных

```
Яндекс:  api.music.yandex.net → поток чтения → Symphonia f32 PCM → AudioWriter (кроссфейд 2 с)
         → кольцевой буфер (44100×2×10) → read_audio_buffer → AudioClip PCM callback
         → штатный Static AudioSource → аудиовыход Unity

Spotify: WebView2 (официальный веб-плеер) → звук дерева процессов WebView2
         → WASAPI Process Loopback → AudioWriter (direct) → тот же буфер → тот же штатный тракт
```

Примечания:

- Декодер Яндекса рассчитан на стерео PCM 44.1 кГц (стандарт для MP3-потоков Яндекса).
- Доступность Spotify зависит от региона/аккаунта Spotify; мод не встраивает и не обходит Widevine DRM.
- WebView2 — самый лёгкий практичный движок, поддерживающий Spotify с DRM; более лёгкие движки (WebKit/Ultralight/Servo) не поддерживают Widevine.

## Станции-модули (API для других модов)

Станции подключаются как модули: сторонний мод может добавить свою станцию, ссылаясь на `BetterRadio.dll`:

- `BetterRadio.Api.BetterRadioApi` предоставляет `RegisterModule(IRadioStationModule)`, `RegisterStation(RadioStation)`, `UnregisterStation(string id)`, `GetStations()`, `ActiveStationId` и `ApiVersion`.
- `RadioStation` описывает станцию (`StationDescriptor`: id, название, короткая надпись на LCD, диапазон и допуск частоты автомобильного радио, флаги домашней стереосистемы / портативного радио, порядок в цикле каналов), сообщает `GetAvailability()` и реализует `Start(StationContext)`, `Stop()`, `Skip()` и необязательный `Tick()` (вызывается в главном потоке каждый кадр для всех зарегистрированных станций, даже неактивных — удобно для обновления UI настроек). `WarmUp()` вызывается один раз после загрузки мира; переопределите `BuildWindowUi(StationWindowPanel)` для своих элементов, `HasCustomWindowContent` для резервирования места под них и `ShowInWindow`, чтобы скрыть вкладку станции, оставив её доступной на радио.
- `TrackListStation` — простой способ делать URL-станции: реализуйте `FetchTracks(int maxTracks)` (вызывается в фоновом потоке, может выполниться до `OnStart`), возвращая `TrackBatch` до 5 треков `ITrack` (или `StationTrack`); ядро само занимается очередью, прогревом, кэшированием плейлистов и воспроизведением. Для ограниченного плейлиста задайте `TrackBatch.IsPlaylist` / `PlaylistComplete` (до 64 треков, кэш в ОЗУ до 16 МиБ на трек) — ядро соберёт список, перемешает и будет зацикливать его до остановки станции. Необязательные хуки: `OnStart(StationContext)` / `OnStop()`, `OnTrackChanged(ITrack, int)` и `CanResolveTracks` / `ResolveTrack(ITrack)` для удалённых очередей, где есть только ID/названия треков. Первый трек при включении стартует со случайной позиции (быстрое выключение/включение в течение 1.5 с продолжает с той же позиции); поддерживаются `ITrack.StartOffsetMs` и `ITrackHeaders` (HTTP-заголовки на трек).
- `TrackListStation.Session` (`TrackListSession`) открывает состояние и управление очередью/воспроизведением: `Queue`, `History`, `CurrentTrack`, `CurrentIndex`, `State`, `Error`, `PositionMs`, `DurationMs`, `Paused`, `Gain`, `GetState()`, `PlayIndex`, `PlayTrack`, `ReplaceQueue(tracks, startIndex, startOffsetMs, loop, randomizeFirstTrack)` и `Skip()` — удобно для удалённой синхронизации в стиле Ynison.
- `StationContext.Audio` даёт два аудиобэкенда:
  - **очередь URL** — `StartUrlQueue()` + `EnqueueTrack(StationTrack)` (или `EnqueueTrack(track, startOffsetMs)`) воспроизводит HTTP(S)-треки (MP3/AAC/M4A/OGG/FLAC);
  - **PCM-приёмник** — `StartPcmSink()` + `WritePcm(float[])` принимает чередующиеся стерео-сэмплы 44.1 кГц, которые ваш C#-код генерирует сам.
- `StationContext` также предоставляет `SetNowPlaying`, `SetStatus`, `ReportError`, `Log` и `LogError`; `IBetterRadioHost.AddSettingsSection` добавляет настройки модуля в панель мода, а `StationWindowPanel` предлагает `AddHeader/AddText/AddSeparator/AddButton/AddSmallButton/AddTextField/AddToggle/BeginHorizontal/EndHorizontal/AddFlexibleSpace/AddSpace/BeginScrollView/EndScrollView` для игрового окна.
- `BetterRadio.Api.Json` — встроенный JSON-парсер/сериализатор для .NET 3.5 (объекты, массивы, unicode-escape, типизированные геттеры, `Serialize`), чтобы аддонам не нужно было тащить свой JSON.
- `BetterRadio.Api.Http` - HTTP-клиент для аддонов: `Http.Get/Post/PostForm/Request` возвращают `HttpResponse` (`Ok`, `StatusCode`, `Body`, `Error`, `Headers`, `SetCookies`, `IsSuccess`, `GetHeader`), `Http.WaitCallback(port, timeoutMs)` даёт одноразовый loopback-listener для OAuth-callback, а `Http.Prefetch(url[, maxBytes[, headers]])` заранее скачивает начало следующего трека в фоне, чтобы переключение в URL-очереди было мгновенным. Cookie из `Set-Cookie` сохраняются в `Http.Cookies` (`CookieJar`, с сохранением через `Save`/`Load`) и отправляются автоматически; `Http.Request(..., CookieJar)` позволяет использовать отдельный jar. `StationAudio.PrefetchTrack(track)` — удобная обёртка для следующих треков.
- `BetterRadio.Api.WebSocketConnection` - WebSocket-клиент (`Connect`, `Send`, `Poll`, `Close`) для real-time API и удалённого управления; подставляет сохранённые cookie в handshake и сохраняет `Set-Cookie` из handshake.

Полный пример стороннего аддона: [SoundCloudExample](https://github.com/ArtyomKor/SoundCloudExample) (OAuth PKCE, хранение токенов, рекомендации, воспроизведение через URL-очередь).

Минимальный пример:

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

// В настройках вашего мода:
BetterRadioApi.RegisterStation(new ExampleStation());
```

Для собственного аудиотракта или ручного управления очередью наследуйте `RadioStation` напрямую и реализуйте `Start(StationContext)` / `Stop()` через `StationContext.Audio`; мастер VSIX умеет генерировать проект под `TrackListStation` (рекомендуется) или `RadioStation`.

Встроенные строки интерфейса и консоли по умолчанию английские, а для русскоязычных пользователей — русские. Сторонние модули могут задавать локализованные строки сами.

## Лицензия

MIT — см. [LICENSE](LICENSE).
