# Troubleshooting

**English** | [Русский](Troubleshooting-RU)

## Game console

BetterRadio messages start with `[BetterRadio]`. For add-ons, use `context.Log(...)` / `context.LogError(...)`.

## Station does not appear

- Check that `BetterRadio.dll` is in `Mods` and that the addon references a compatible `BetterRadio.dll` version.
- Check `GetAvailability()` — an `Unavailable` station is skipped.
- Yandex Music requires signing in via settings; Spotify requires signing in to the web player or Premium via browser.

## Addon build error: reference not found

- In the VSIX wizard, specify the correct game folders and the path to `BetterRadio.dll`.
- For manual builds, check `<HintPath>` and `<Private>False</Private>`.

## Spotify Premium does not start

- If WebView2 was already started in web player mode, restart the game to use Web Playback SDK mode.

## Yandex: Ynison/device not visible

- Check the console for `[BetterRadio] Ynison: ...`.
