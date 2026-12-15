using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    public partial class BetterRadio
    {
        /// <summary>Builds the MSCLoader settings panel (auth, now playing, skip button/keybind).</summary>
        private void Mod_Settings()
        {
            Settings.AddHeader("АВТОРИЗАЦИЯ В СЕРВИСАХ");

            authorization.LoadTokensFromDisk();

            bool hasYandex = authorization.HasValidToken("yandex");
            bool hasSpotify = false;
            try { hasSpotify = RustBridge.IsSpotifyWebLoggedIn() || authorization.HasValidToken("spotify"); }
            catch { hasSpotify = authorization.HasValidToken("spotify"); }

            string status = "Статус: Не авторизован";
            if (hasYandex && hasSpotify) status = "Статус: Яндекс + Spotify";
            else if (hasYandex) status = "Статус: Авторизован Яндекс Музыка";
            else if (hasSpotify) status = "Статус: Авторизован Spotify";

            statusText = Settings.AddText(status);

            Settings.AddButton("Войти в Яндекс Музыку", () =>
            {
                authorization.StartDeviceAuthFlow(statusText);
            });

            Settings.AddButton("Окно входа Spotify (показать/скрыть)", () =>
            {
                try { RustBridge.ToggleSpotifyWindow(); }
                catch (System.Exception ex) { ModConsole.Error("[BetterRadio] Spotify окно: " + ex.Message); }
            });

            Settings.AddHeader("РАДИО");
            nowPlayingText = Settings.AddText("Сейчас играет: —");
            NowPlayingUi.Label = nowPlayingText;

            Settings.AddButton("Пропустить трек", () =>
            {
                RadioController.SkipCurrentTrack();
            });

            skipKeybind = Keybind.Add("BetterRadioSkipTrack", "Пропустить трек", KeyCode.F6);
            RadioController.SkipKeybind = skipKeybind;
        }
    }
}
