# Addon development

**English** | [Русский](Addon-Development-RU)

An addon is a regular MSCLoader mod that references `BetterRadio.dll` and registers its station or module through `BetterRadio.Api`.

## 1. Creating a project

### Using the VSIX template (recommended)

Install the [VSIX template](VSIX-Template), choose **Create a new project → BetterRadio Addon**, and specify the game folders and the path to `BetterRadio.dll` in the wizard.

## 2. Minimal station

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

Registration in the mod:

```csharp
private void Mod_OnLoad()
{
    BetterRadioApi.RegisterStation(new MyStation());
}
```

## 3. Module with settings

`IRadioStationModule` lets you register multiple stations and add a section to BetterRadio settings:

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

## 4. Audio

- **URL queue**: `StartUrlQueue()` + `EnqueueTrack(StationTrack)` — BetterRadio downloads and decodes MP3/AAC/M4A/OGG/FLAC itself. Suitable for most stations.
- **PCM sink**: `StartPcmSink()` + `WritePcm(float[])` — if you generate the audio yourself (44.1 kHz, stereo, float).
- `GetPendingTrackCount()` returns the number of tracks waiting in the queue.
- `PrefetchTrack(StationTrack)` / `Http.Prefetch(url)` pre-download the beginning of upcoming tracks. Override `WarmUp()` to preload the first tracks once the world has loaded.

## 5. Network, JSON, and WebSocket

- `BetterRadio.Api.Http` — HTTP requests (`Get/Post/PostForm/Request`, `WaitCallback` for OAuth callbacks, `Prefetch` for track preloading).
- `BetterRadio.Api.CookieJar` — cookie storage used automatically by `Http`; can be saved/loaded with `Save(path)` / `Load(path)`.
- `BetterRadio.Api.Json` — JSON parser/serializer.
- `BetterRadio.Api.WebSocketConnection` — WebSocket client: `Connect`, `Send`, `Poll`, `Close` (also uses stored cookies for the handshake).

## 6. Publishing

- Distribute only your addon's DLL.
- Users install `BetterRadio.dll` separately.
