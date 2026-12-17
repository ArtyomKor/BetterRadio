using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>Registers BetterRadio's built-in station modules once.</summary>
    internal static class BuiltInStations
    {
        private static readonly object Sync = new object();
        private static bool _registered;

        internal static void EnsureRegistered()
        {
            lock (Sync)
            {
                if (_registered) return;
                _registered = true;
                BetterRadioApi.RegisterModule(new YandexStationModule());
                BetterRadioApi.RegisterModule(new YouTubeStationModule());
                BetterRadioApi.RegisterModule(new SpotifyStationModule());
            }
        }
    }
}
