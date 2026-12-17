using System;
using System.Collections.Generic;
using BetterRadio.Api;
using MSCLoader;

namespace BetterRadio
{
    /// <summary>Internal registry backing the public BetterRadioApi.</summary>
    internal static class StationRegistry
    {
        private static readonly object Sync = new object();
        private static readonly List<RadioStation> Stations = new List<RadioStation>();
        private static readonly List<string> RegisteredModules = new List<string>();
        private static readonly List<Action<StationSettingsPanel>> SettingsBuilders = new List<Action<StationSettingsPanel>>();

        private sealed class Host : IBetterRadioHost
        {
            public void RegisterStation(RadioStation station)
            {
                RegisterStationInternal(station);
            }

            public void AddSettingsSection(Action<StationSettingsPanel> buildSettings)
            {
                if (buildSettings == null) return;
                lock (Sync) SettingsBuilders.Add(buildSettings);
            }

            public void Log(string message)
            {
                ModConsole.Print("[BetterRadio] " + (message ?? ""));
            }

            public void LogError(string message)
            {
                ModConsole.Error("[BetterRadio] " + (message ?? ""));
            }
        }

        internal static bool RegisterModule(IRadioStationModule module)
        {
            if (module == null) return false;
            string id;
            try { id = module.Id ?? ""; }
            catch { id = ""; }
            if (string.IsNullOrEmpty(id)) id = module.GetType().FullName;
            lock (Sync)
            {
                if (RegisteredModules.Contains(id)) return false;
                RegisteredModules.Add(id);
            }
            try
            {
                module.Initialize(new Host());
                return true;
            }
            catch (Exception ex)
            {
                ModConsole.Error("[BetterRadio] " + Localization.Format("module_failed", id, ex.Message));
                return false;
            }
        }

        internal static void RegisterStationInternal(RadioStation station)
        {
            if (station == null) return;
            StationDescriptor descriptor;
            try { descriptor = station.Descriptor; }
            catch { descriptor = null; }
            if (descriptor == null || string.IsNullOrEmpty(descriptor.Id))
            {
                ModConsole.Error("[BetterRadio] " + Localization.Get("station_registration_ignored"));
                return;
            }
            lock (Sync)
            {
                for (int i = 0; i < Stations.Count; i++)
                {
                    StationDescriptor existing = null;
                    try { existing = Stations[i].Descriptor; } catch { }
                    if (existing != null && existing.Id == descriptor.Id)
                    {
                        Stations[i] = station;
                        return;
                    }
                }
                Stations.Add(station);
            }
        }

        internal static bool UnregisterStation(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            lock (Sync)
            {
                for (int i = 0; i < Stations.Count; i++)
                {
                    StationDescriptor d = null;
                    try { d = Stations[i].Descriptor; } catch { }
                    if (d != null && d.Id == id)
                    {
                        Stations.RemoveAt(i);
                        return true;
                    }
                }
                return false;
            }
        }

        internal static RadioStation FindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (Sync)
            {
                for (int i = 0; i < Stations.Count; i++)
                {
                    StationDescriptor d = null;
                    try { d = Stations[i].Descriptor; } catch { }
                    if (d != null && d.Id == id) return Stations[i];
                }
            }
            return null;
        }

        internal static List<RadioStation> GetAll()
        {
            lock (Sync) return new List<RadioStation>(Stations);
        }

        internal static RadioStation FindCarStation(float frequencyMHz)
        {
            List<RadioStation> copy = GetAll();
            copy.Sort(CompareStations);
            for (int i = 0; i < copy.Count; i++)
            {
                StationDescriptor d = null;
                try { d = copy[i].Descriptor; } catch { }
                if (d != null && d.MatchesFrequency(frequencyMHz)) return copy[i];
            }
            return null;
        }

        internal static List<RadioStation> GetChannelStations(bool homeStereo)
        {
            List<RadioStation> result = new List<RadioStation>();
            lock (Sync)
            {
                for (int i = 0; i < Stations.Count; i++)
                {
                    StationDescriptor d = null;
                    try { d = Stations[i].Descriptor; } catch { }
                    if (d == null) continue;
                    if (!(homeStereo ? d.OnHomeStereo : d.OnPortableRadio)) continue;
                    try
                    {
                        if (Stations[i].GetAvailability() != StationAvailability.Available) continue;
                    }
                    catch { continue; }
                    result.Add(Stations[i]);
                }
            }
            result.Sort(CompareStations);
            return result;
        }

        private static int CompareStations(RadioStation a, RadioStation b)
        {
            StationDescriptor da = null, db = null;
            try { da = a.Descriptor; } catch { }
            try { db = b.Descriptor; } catch { }
            int orderA = da != null ? da.ChannelOrder : int.MaxValue;
            int orderB = db != null ? db.ChannelOrder : int.MaxValue;
            if (orderA != orderB) return orderA.CompareTo(orderB);
            string idA = da != null ? da.Id : "";
            string idB = db != null ? db.Id : "";
            return string.CompareOrdinal(idA, idB);
        }

        internal static List<StationDescriptor> GetDescriptors()
        {
            List<StationDescriptor> result = new List<StationDescriptor>();
            List<RadioStation> all = GetAll();
            for (int i = 0; i < all.Count; i++)
            {
                try
                {
                    StationDescriptor d = all[i].Descriptor;
                    if (d != null) result.Add(d);
                }
                catch { }
            }
            return result;
        }

        internal static void NotifyApplicationQuit()
        {
            List<RadioStation> stations = GetAll();
            for (int i = 0; i < stations.Count; i++)
            {
                if (stations[i] == null) continue;
                try { stations[i].OnApplicationQuit(); } catch { }
            }
        }

        internal static void BuildSettings()
        {
            List<Action<StationSettingsPanel>> copy;
            lock (Sync) copy = new List<Action<StationSettingsPanel>>(SettingsBuilders);
            for (int i = 0; i < copy.Count; i++)
            {
                try { copy[i](new StationSettingsPanel()); }
                catch (Exception ex)
                {
                    ModConsole.Error("[BetterRadio] " + Localization.Format("module_settings_error", ex.Message));
                }
            }
        }
    }
}
