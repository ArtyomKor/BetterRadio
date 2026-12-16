using BetterRadio.Api;

namespace $safeprojectname$
{
    /// <summary>
    /// Example station module: registers the station and adds a settings
    /// section to BetterRadio's settings page.
    /// </summary>
    public sealed class MyStationModule : IRadioStationModule
    {
        public string Id { get { return "mystation"; } }
        public string Name { get { return "My Station"; } }

        public void Initialize(IBetterRadioHost host)
        {
            host.RegisterStation(new MyStation());
            host.AddSettingsSection(BuildSettings);
        }

        private void BuildSettings(StationSettingsPanel panel)
        {
            panel.AddHeader("My Station");
            StationSettingsLabel label = panel.AddText("Example station module settings");
            panel.AddButton("Example button", () =>
            {
                label.SetValue("Button clicked");
            });
        }
    }
}
    }
}
