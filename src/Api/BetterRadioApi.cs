using System.Collections.Generic;

namespace BetterRadio.Api
{
    /// <summary>Public entry point for third-party station modules.</summary>
    public static class BetterRadioApi
    {
        public static string ApiVersion { get { return "1.0"; } }

        public static string ActiveStationId
        {
            get { return global::BetterRadio.RadioController.ActiveStationId; }
        }

        public static bool RegisterModule(IRadioStationModule module)
        {
            return global::BetterRadio.StationRegistry.RegisterModule(module);
        }

        public static void RegisterStation(RadioStation station)
        {
            global::BetterRadio.StationRegistry.RegisterStationInternal(station);
        }

        public static bool UnregisterStation(string id)
        {
            return global::BetterRadio.StationRegistry.UnregisterStation(id);
        }

        public static List<StationDescriptor> GetStations()
        {
            return global::BetterRadio.StationRegistry.GetDescriptors();
        }
    }
}
