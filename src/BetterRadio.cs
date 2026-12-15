using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// MSCLoader entry point for BetterRadio. Settings UI lives in
    /// <c>ModSettingsUi.cs</c>, runtime radio logic in <c>Radio/RadioController.cs</c>.
    /// </summary>
    public partial class BetterRadio : Mod
    {
        public override string ID => "BetterRadio";
        public override string Name => "BetterRadio";
        public override string Author => "ArtyomK";
        public override string Version => "1.3";
        public override string Description => "Внутриигровое радио: Яндекс Музыка и Spotify";
        public override Game SupportedGames => Game.MySummerCar_And_MyWinterCar;

        private SettingsText statusText;
        private SettingsText nowPlayingText;
        private SettingsKeybind skipKeybind;
        private Authorization authorization = new Authorization();

        public override void ModSetup()
        {
            SetupFunction(Setup.OnLoad, Mod_OnLoad);
            SetupFunction(Setup.ModSettings, Mod_Settings);
        }

        private void Mod_OnLoad()
        {
            authorization.LoadTokensFromDisk();

            if (authorization.HasValidToken("yandex"))
                ModConsole.Print("[BetterRadio] Яндекс Музыка активна.");
            if (authorization.HasValidToken("spotify"))
                ModConsole.Print("[BetterRadio] Spotify активен.");

            GameObject radioController = new GameObject("BetterRadioController");
            radioController.AddComponent<RadioController>();
        }
    }
}
