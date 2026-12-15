namespace BetterRadio
{
    /// <summary>
    /// Диапазоны нашего радио и пересчёт положения ручки Tune в МГц.
    /// </summary>
    public static class RadioBands
    {
        // currentFreq = 55.882 + tune * 352.941 (проверено по игре)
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
            if (service == ServiceYandex) return "Яндекс Музыка (76.0–78.0 MHz)";
            if (service == ServiceSpotify) return "Spotify (86.0–88.0 MHz)";
            return "—";
        }
    }
}
