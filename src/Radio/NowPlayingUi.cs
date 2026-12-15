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
                // Настройки могли быть закрыты/пересозданы
            }
        }

        public static void Reset()
        {
            CurrentTitle = "";
            CurrentArtist = "";
            CurrentStatus = "idle";
            SetLabel("Сейчас играет: —");
        }
    }
}
