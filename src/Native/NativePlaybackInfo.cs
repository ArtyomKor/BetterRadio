using System.Collections.Generic;
using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>Parsed native playback status returned by <see cref="RustBridge.GetPlaybackInfo"/>.</summary>
    internal sealed class NativePlaybackInfo
    {
        public string State = "idle";
        public string Error = "";
        public string Title = "";
        public string Artist = "";
        public string TrackId = "";
        public bool Paused;
        public bool HasPaused;
        public float Gain = 1f;
        public bool HasGain;

        public static NativePlaybackInfo Read()
        {
            string json;
            try { json = RustBridge.GetPlaybackInfo(); }
            catch { return null; }
            if (string.IsNullOrEmpty(json)) return null;
            Dictionary<string, object> data;
            try { data = Json.ParseObject(json); }
            catch { return null; }
            if (data == null) return null;

            var info = new NativePlaybackInfo
            {
                State = Json.GetString(data, "state") ?? "idle",
                Error = Json.GetString(data, "error") ?? "",
                Title = Json.GetString(data, "title") ?? "",
                Artist = Json.GetString(data, "artist") ?? "",
                TrackId = Json.GetString(data, "track_id") ?? "",
                HasPaused = Json.HasKey(data, "paused"),
                HasGain = Json.HasKey(data, "gain")
            };
            if (info.HasPaused) info.Paused = Json.GetBool(data, "paused");
            if (info.HasGain) info.Gain = (float)Json.GetDouble(data, "gain");
            return info;
        }
    }
}
