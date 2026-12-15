using System;
using MSCLoader;

namespace BetterRadio.Api
{
    /// <summary>Settings panel wrapper exposed to station modules.</summary>
    public sealed class StationSettingsPanel
    {
        internal StationSettingsPanel() { }

        public void AddHeader(string title)
        {
            Settings.AddHeader(title ?? "");
        }

        public StationSettingsLabel AddText(string text)
        {
            return new StationSettingsLabel(Settings.AddText(text ?? ""));
        }

        public void AddButton(string text, Action onClick)
        {
            if (onClick == null) return;
            Settings.AddButton(text ?? "", onClick);
        }

        /// <summary>
        /// Adds a button and returns a handle that can be shown/hidden later
        /// (for example, to show either "Sign in" or "Sign out").
        /// </summary>
        public StationSettingsButton AddButtonWithVisibility(string text, Action onClick)
        {
            if (onClick == null) return new StationSettingsButton(null);
            return new StationSettingsButton(Settings.AddButton(text ?? "", onClick));
        }
    }

    public sealed class StationSettingsButton
    {
        internal readonly SettingsButton Button;

        internal StationSettingsButton(SettingsButton button)
        {
            Button = button;
        }

        public void SetVisible(bool visible)
        {
            try
            {
                if (Button != null) Button.SetVisibility(visible);
            }
            catch { }
        }
    }

    public sealed class StationSettingsLabel
    {
        internal readonly SettingsText Text;

        internal StationSettingsLabel(SettingsText text)
        {
            Text = text;
        }

        public void SetValue(string value)
        {
            try
            {
                if (Text != null) Text.SetValue(value ?? "");
            }
            catch { }
        }
    }
}
