using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    public partial class BetterRadio
    {
        /// <summary>Builds the MSCLoader settings panel (module sections, radio controls).</summary>
        private void Mod_Settings()
        {
            BuiltInStations.EnsureRegistered();

            Settings.AddHeader(Localization.Get("settings_header_services"));
            StationRegistry.BuildSettings();

            Settings.AddHeader(Localization.Get("settings_header_radio"));
            nowPlayingText = Settings.AddText(Localization.Get("now_playing_empty"));
            NowPlayingUi.Label = nowPlayingText;

            Settings.AddButton(Localization.Get("settings_skip_track"), () =>
            {
                RadioController.SkipCurrentTrack();
            });

            skipKeybind = Keybind.Add("BetterRadioSkipTrack", Localization.Get("settings_skip_track"), KeyCode.F6);
            RadioController.SkipKeybind = skipKeybind;

            BetterRadioUiHost.WindowKeybind = Keybind.Add(
                "BetterRadioWindow",
                Localization.IsRussian ? "Окно BetterRadio" : "BetterRadio window",
                KeyCode.F8);
            Settings.AddButton(
                Localization.IsRussian ? "Открыть окно BetterRadio (F8)" : "Open BetterRadio window (F8)",
                () => BetterRadioWindow.Toggle());
        }
    }
}
