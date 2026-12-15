# Решение проблем

**Русский** | [English](Troubleshooting)

## Консоль игры

Сообщения BetterRadio начинаются с `[BetterRadio]`. Для аддонов используйте `context.Log(...)` / `context.LogError(...)`.

## Станция не появляется

- Проверьте, что `BetterRadio.dll` лежит в `Mods`, а аддон ссылается на совместимую версию `BetterRadio.dll`.
- Проверьте `GetAvailability()` — при `Unavailable` станция пропускается.
- Для Яндекс Музыки нужен вход в настройках; для Spotify — вход в веб-плеер или Premium через браузер.

## Ошибка сборки аддона: не найдена ссылка

- В VSIX-мастере укажите корректные папки игры и путь к `BetterRadio.dll`.
- При ручной сборке проверьте `<HintPath>` и `<Private>False</Private>`.

## Spotify Premium не запускается

- Если WebView2 уже был запущен в режиме веб-плеера, перезапустите игру для режима Web Playback SDK.

## Яндекс: Ynison/устройство не видно

- Проверьте консоль: `[BetterRadio] Ynison: ...`.
