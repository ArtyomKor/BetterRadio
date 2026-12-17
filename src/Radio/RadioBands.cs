namespace BetterRadio
{
    /// <summary>
    /// Tuning calibration helpers. Runtime station lookup and band matching are
    /// performed through <see cref="StationRegistry"/> using station descriptors.
    /// </summary>
    public static class RadioBands
    {
        // currentFreq = 55.882 + tune * 352.941 (verified against the game)
        public const float BaseFrequency = 55.882f;
        public const float FrequencySpan = 352.941f;

        public const string ServiceYouTube = "youtube";
        public const string ServiceYandex = "yandex";
        public const string ServiceSpotify = "spotify";

        public static float TuneToFrequency(float tune)
        {
            return BaseFrequency + tune * FrequencySpan;
        }
    }
}
