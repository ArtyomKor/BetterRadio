using System.Collections.Generic;
using BetterRadio.Api;
using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// MSCLoader entry point for BetterRadio. Settings UI lives in
    /// <c>UI/ModSettingsUi.cs</c>, runtime radio logic in <c>Radio/RadioController.cs</c>.
    /// </summary>
    public partial class BetterRadio : Mod
    {
        public override string ID => "BetterRadio";
        public override string Name => "BetterRadio";
        public override string Author => "ArtyomK";
        public override string Version => "2.1.0";
        public override string Description
        {
            get
            {
                try
                {
                    Game game = ModLoader.CurrentGame;
                    if (game == Game.MySummerCar) return Localization.Get("mod_description_msc");
                    if (game == Game.MyWinterCar) return Localization.Get("mod_description_mwc");
                }
                catch { }
                return Localization.Get("mod_description");
            }
        }
        public override Game SupportedGames => Game.MySummerCar_And_MyWinterCar;

        private SettingsText nowPlayingText;
        private SettingsKeybind skipKeybind;

        public override void ModSetup()
        {
            SetupFunction(Setup.OnMenuLoad, Mod_OnMenuLoad);
            SetupFunction(Setup.OnLoad, Mod_OnLoad);
            SetupFunction(Setup.Update, Mod_Update);
            SetupFunction(Setup.ModSettings, Mod_Settings);
        }

        private void Mod_Update()
        {
            try { SpotifyStation.TickWebLoginWindowStatic(); } catch { }
        }

        private void Mod_OnLoad()
        {
            BetterRadioQuitHook.Ensure();
            BuiltInStations.EnsureRegistered();
            WarmAllStations();

            GameObject radioController = new GameObject("BetterRadioController");
            radioController.AddComponent<RadioController>();

            GameObject uiHost = new GameObject("BetterRadioUi");
            UnityEngine.Object.DontDestroyOnLoad(uiHost);
            uiHost.AddComponent<BetterRadioUiHost>();
        }

        private void Mod_OnMenuLoad()
        {
            try
            {
                // Pre-initialize the hidden Spotify WebView2 while the game scene
                // is not loaded yet, so it cannot interrupt in-game input/camera.
                BetterRadioQuitHook.Ensure();
                BuiltInStations.EnsureRegistered();
                WarmAllStations();
                Authorization auth = new Authorization();
                auth.LoadTokensFromDisk();
                bool hasPremiumToken = auth.GetToken("spotify") != null && SpotifyPremiumAuth.IsConfigured;
                if (!hasPremiumToken && SpotifyStation.HasSavedWebLogin())
                    RustBridge.EnsureSpotifyWeb();
            }
            catch { }
        }

        private static void WarmAllStations()
        {
            List<RadioStation> stations = StationRegistry.GetAll();
            for (int i = 0; i < stations.Count; i++)
            {
                try
                {
                    if (stations[i] != null) stations[i].WarmUp();
                }
                catch
                {
                }
            }
        }
    }
}
