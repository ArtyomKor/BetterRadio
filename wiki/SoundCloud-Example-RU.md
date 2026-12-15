# Пример SoundCloud

**Русский** | [English](SoundCloud-Example)

Готовый пример аддона: `SoundCloudExample` (отдельный репозиторий/папка).

- Станция **SoundCloud** 90–92 МГц, `SNDCLD`.
- OAuth 2.1 Authorization Code + PKCE через браузер и локальный callback (`BetterRadio.Api.Http.WaitCallback`).
- Хранение и автообновление токенов (`SoundCloudExample_tokens.json`).
- Рекомендации: старт из личной ленты `/stream` (или плейлиста), затем добор похожих треков через `/tracks/{id}/related`.
- Использует `BetterRadio.Api.Json` и `BetterRadio.Api.Http`, без своего JSON-парсера и без `System.Net`.

## Настройка

1. Укажи свои значения в `SoundCloudConfig` (`SoundCloudAuth.cs`): `DefaultClientId`, `DefaultClientSecret`, `DefaultRedirectUri = http://127.0.0.1:8765/callback`.
2. Собери проект и установи `SoundCloudExample.dll` в `Mods` (рядом с `BetterRadio.dll`).
3. В настройках BetterRadio нажми **Войти в SoundCloud** / **Sign in to SoundCloud**.

## Сборка

```powershell
msbuild SoundCloudExample.csproj /p:Configuration=Release
```

Подробности — в `README.md` примера.
