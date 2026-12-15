namespace BetterRadio
{
    /// <summary>
    /// Tuning calibration and legacy built-in band helpers. Runtime station
    /// lookup is performed through <see cref="StationRegistry"/> so third-party
    /// modules can occupy any frequency band.
    /// </summary>
    public static class RadioBands
    {
        // currentFreq = 55.882 + tune * 352.941 (verified against the game)
        public const float BaseFrequency = 55.882f;
        public const float FrequencySpan = 352.941f;

        public const float YandexBandMin = 76.0f;
        public const float YandexBandMax = 78.0f;
        public const float SpotifyBandMin = 86.0f;
        public const float SpotifyBandMax = 88.0f;
        public const float BandEdgeTolerance = 0.05f;

        public const string ServiceYandex = "yandex";
        public const string ServiceSpotify = "spotify";

        public static float TuneToFrequency(float tune)
        {
            return BaseFrequency + tune * FrequencySpan;
        }

        /// <summary>Legacy built-in band lookup; runtime uses StationRegistry.FindCarStation.</summary>
        public static string GetServiceForFrequency(float freq)
        {
            if (freq >= YandexBandMin - BandEdgeTolerance && freq <= YandexBandMax + BandEdgeTolerance)
                return ServiceYandex;
            if (freq >= SpotifyBandMin - BandEdgeTolerance && freq <= SpotifyBandMax + BandEdgeTolerance)
                return ServiceSpotify;
            return "";
        }

        public static string GetStationDisplayName(string service)
        {
            if (service == ServiceYandex) return Localization.Get("yandex_name");
            if (service == ServiceSpotify) return Localization.Get("spotify_name");
            return "—";
        }
    }
}
