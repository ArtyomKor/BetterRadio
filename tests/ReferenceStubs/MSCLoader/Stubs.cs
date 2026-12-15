// Minimal compile-time reference stubs for MSCLoader 1.4.2 APIs used by BetterRadio.
using System;
using UnityEngine;

namespace MSCLoader
{
    public enum Game
    {
        MySummerCar,
        MyWinterCar,
        MySummerCar_And_MyWinterCar
    }

    public enum Setup
    {
        OnLoad,
        OnMenuLoad,
        Update,
        ModSettings
    }

    public abstract class Mod
    {
        public abstract string ID { get; }
        public abstract string Name { get; }
        public abstract string Author { get; }
        public abstract string Version { get; }
        public abstract string Description { get; }
        public abstract Game SupportedGames { get; }
        public abstract void ModSetup();
        public void SetupFunction(Setup setup, Action action) { }
    }

    public class SettingsText
    {
        public void SetValue(string value) { }
    }

    public class SettingsKeybind
    {
        public bool GetKeybindDown() { return false; }
    }

    public class SettingsHeader { }
    public class SettingsButton
    {
        public void SetVisibility(bool visible) { }
    }

    public static class Settings
    {
        public static SettingsHeader AddHeader(string title, bool collapsedByDefault = false, bool visibleByDefault = true) { return new SettingsHeader(); }
        public static SettingsText AddText(string text, bool visibleByDefault = true) { return new SettingsText(); }
        public static SettingsButton AddButton(string name, Action onClick, bool visibleByDefault = true) { return new SettingsButton(); }
    }

    public static class Keybind
    {
        public static SettingsKeybind Add(string id, string name, KeyCode key) { return new SettingsKeybind(); }
    }

    public static class ModConsole
    {
        public static void Print(string message, bool log = true) { }
        public static void Error(string message, bool log = true) { }
    }

    public static class ModLoader
    {
        public static Game CurrentGame { get { return Game.MyWinterCar; } }
    }
}
