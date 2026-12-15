using BetterRadio.Api;
using MSCLoader;
using UnityEngine;

namespace $safeprojectname$
{
    public class $safeprojectname$ : Mod
    {
        public override string ID => "$safeprojectname$"; // Your (unique) mod ID
        public override string Name => "$modName$"; // Your mod name
        public override string Author => "$modAuthor$"; // Name of the Author (your name)
        public override string Version => "$modVersion$"; // Version
        public override string Description => "BetterRadio station add-on"; // Short description of your mod
        public override Game SupportedGames => $supportedGame$;

        public override void ModSetup()
        {
            SetupFunction(Setup.OnLoad, Mod_OnLoad);
$modSettingsRegistration$        }

$modSettingsMethod$        private void Mod_OnLoad()
        {
            // Called once, when mod is loading after game is fully loaded.
            // Registers MyStationModule (and the example MyStation inside it).
            BetterRadioApi.RegisterModule(new MyStationModule());

            // Direct station registration without a module:
            // BetterRadioApi.RegisterStation(new MyStation());
        }
    }
}
