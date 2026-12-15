using System;

namespace BetterRadio.Api
{
    /// <summary>Station service module registered by BetterRadio or third-party mods.</summary>
    public interface IRadioStationModule
    {
        string Id { get; }
        string Name { get; }
        void Initialize(IBetterRadioHost host);
    }

    public interface IBetterRadioHost
    {
        void RegisterStation(RadioStation station);
        void AddSettingsSection(Action<StationSettingsPanel> buildSettings);
        void Log(string message);
        void LogError(string message);
    }
}
