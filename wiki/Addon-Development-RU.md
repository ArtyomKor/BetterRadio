# Создание аддонов

**Русский** | [English](Addon-Development)

Аддон — обычный MSCLoader-мод, который ссылается на `BetterRadio.dll` и регистрирует свою станцию или модуль через `BetterRadio.Api`.

## 1. Создание проекта

### Через VSIX-шаблон (рекомендуется)

Установи [VSIX-шаблон](VSIX-Template-RU), выбери **Create a new project → BetterRadio Addon**, укажи папки игр и путь к `BetterRadio.dll` в мастере.

## 2. Минимальная станция

```csharp
using BetterRadio.Api;

public sealed class MyStation : RadioStation
{
    private readonly StationDescriptor _d = new StationDescriptor(
        "mystation", "My Station (90–92 MHz)", "MYSTN")
    {
        MinFrequencyMHz = 90.0f,
        MaxFrequencyMHz = 92.0f,
        OnHomeStereo = true,
        OnPortableRadio = true,
        ChannelOrder = 50
    };

    public override StationDescriptor Descriptor { get { return _d; } }

    public override bool Start(StationContext context)
    {
        if (!context.Audio.StartUrlQueue()) return false;
        context.Audio.EnqueueTrack(new StationTrack(
            "id1", "https://example.com/track.mp3", "mp3", "Title", "Artist", 0));
        return true;
    }

    public override void Stop()
    {
        if (Context != null) Context.Audio.Stop();
    }
}
```

Регистрация в моде:

```csharp
private void Mod_OnLoad()
{
    BetterRadioApi.RegisterStation(new MyStation());
}
```

## 3. Модуль с настройками

`IRadioStationModule` позволяет зарегистрировать несколько станций и добавить секцию в настройки BetterRadio:

```csharp
public sealed class MyModule : IRadioStationModule
{
    public string Id { get { return "mymodule"; } }
    public string Name { get { return "My Module"; } }

    public void Initialize(IBetterRadioHost host)
    {
        host.RegisterStation(new MyStation());
        host.AddSettingsSection(panel =>
        {
            panel.AddHeader("My Module");
            StationSettingsLabel label = panel.AddText("Ready");
            panel.AddButton("Test", () => label.SetValue("Clicked"));
        });
    }
}
```

```csharp
BetterRadioApi.RegisterModule(new MyModule());
```

## 4. Аудио

- **URL-очередь**: `StartUrlQueue()` + `EnqueueTrack(StationTrack)` — BetterRadio сам скачивает и декодирует MP3/AAC/M4A/OGG/FLAC. Подходит для большинства станций.
- **PCM-приёмник**: `StartPcmSink()` + `WritePcm(float[])` — если вы генерируете звук сами (44.1 кГц, стерео, float).
- `GetPendingTrackCount()` возвращает число треков в очереди.

## 5. Сеть, JSON и WebSocket

- `BetterRadio.Api.Http` — HTTP-запросы (`Get/Post/PostForm/Request`, `WaitCallback` для OAuth-callback, `Prefetch` для прогрева треков).
- `BetterRadio.Api.CookieJar` — хранилище cookie, автоматически используемое `Http`; сохраняется/загружается через `Save(path)` / `Load(path)`.
- `BetterRadio.Api.Json` — парсер/сериализатор JSON.
- `BetterRadio.Api.WebSocketConnection` — WebSocket-клиент: `Connect`, `Send`, `Poll`, `Close` (также подставляет сохранённые cookie в handshake).

## 6. Публикация

- Распространяй только DLL своего аддона.
- `BetterRadio.dll` пользователь устанавливает отдельно.
