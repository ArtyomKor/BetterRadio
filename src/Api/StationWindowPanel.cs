using System;
using BetterRadio;

namespace BetterRadio.Api
{
    /// <summary>
    /// Builder passed to <see cref="RadioStation.BuildWindowUi"/> for adding
    /// station-specific controls to the shared in-game BetterRadio window.
    /// Methods are called every OnGUI pass; keep mutable UI state (text fields,
    /// selected items) in the station itself.
    /// </summary>
    public sealed class StationWindowPanel
    {
        internal StationWindowPanel() { }

        public void AddHeader(string title)
        {
            BetterRadioWindow.DrawPanelHeader(title);
        }

        public void AddText(string text)
        {
            BetterRadioWindow.DrawPanelText(text);
        }

        public void AddSeparator()
        {
            BetterRadioWindow.DrawPanelSeparator();
        }

        public bool AddButton(string text, Action onClick)
        {
            return BetterRadioWindow.DrawPanelButton(text, onClick, false, 0f);
        }

        public bool AddSmallButton(string text, float width, Action onClick)
        {
            return BetterRadioWindow.DrawPanelButton(text, onClick, true, width);
        }

        public string AddTextField(string value, int maxLength, Action<string> onChanged)
        {
            return BetterRadioWindow.DrawPanelTextField(value, maxLength, onChanged);
        }

        public bool AddToggle(string text, bool value, Action<bool> onChanged)
        {
            return BetterRadioWindow.DrawPanelToggle(text, value, onChanged);
        }

        public void BeginHorizontal()
        {
            BetterRadioWindow.DrawPanelBeginHorizontal();
        }

        public void EndHorizontal()
        {
            BetterRadioWindow.DrawPanelEndHorizontal();
        }

        public void AddFlexibleSpace()
        {
            BetterRadioWindow.DrawPanelFlexibleSpace();
        }

        public void AddSpace(float pixels)
        {
            BetterRadioWindow.DrawPanelSpace(pixels);
        }

        public void BeginScrollView(string key)
        {
            BetterRadioWindow.DrawPanelBeginScrollView(key);
        }

        public void EndScrollView()
        {
            BetterRadioWindow.DrawPanelEndScrollView();
        }
    }
}
