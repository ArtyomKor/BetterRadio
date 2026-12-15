using BetterRadio.Api;

namespace $rootnamespace$
{
    /// <summary>
    /// Example station module: register stations and add a settings section
    /// to BetterRadio's settings page.
    /// </summary>
    public sealed class $safeitemname$ : IRadioStationModule
    {
        public string Id { get { return "myaddon"; } }
        public string Name { get { return "My Addon"; } }

        public void Initialize(IBetterRadioHost host)
        {
            // Register your station(s) here:
            // host.RegisterStation(new MyStation());
            host.AddSettingsSection(BuildSettings);
        }

        private void BuildSettings(StationSettingsPanel panel)
        {
            panel.AddHeader("My Addon");
            StationSettingsLabel label = panel.AddText("Example station module settings");
            panel.AddButton("Example button", () =>
            {
                label.SetValue("Button clicked");
            });
        }
    }
}
