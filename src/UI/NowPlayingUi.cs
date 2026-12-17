using MSCLoader;

namespace BetterRadio
{
    /// <summary>
    /// Shared "Now playing" state and safe updates of the settings text label.
    /// </summary>
    public static class NowPlayingUi
    {
        public static SettingsText Label;
        public static string CurrentTitle = "";
        public static string CurrentArtist = "";
        public static string CurrentStatus = "idle";

        public static void SetLabel(string text)
        {
            try
            {
                if (Label != null) Label.SetValue(text);
            }
            catch
            {
                // Settings panel may be closed/recreated.
            }
        }

        public static void Reset()
        {
            CurrentTitle = "";
            CurrentArtist = "";
            CurrentStatus = "idle";
            SetLabel(Localization.Get("now_playing_empty"));
        }
    }
}
