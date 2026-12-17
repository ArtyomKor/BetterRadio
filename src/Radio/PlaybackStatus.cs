using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>
    /// Playback status shown in the UI: native core state/error/track id plus
    /// station-owned now-playing status from <see cref="StationContext"/>.
    /// </summary>
    internal sealed class PlaybackStatus
    {
        public string State = "idle";
        public string Error = "";
        public string Title = "";
        public string Artist = "";
        public bool Paused;
        public float Gain = 1f;

        private const int CacheMs = 60;
        private static PlaybackStatus _cached;
        private static int _cachedAt;

        public static PlaybackStatus ReadActive()
        {
            int now = System.Environment.TickCount;
            PlaybackStatus cached = _cached;
            if (cached != null && unchecked(now - _cachedAt) >= 0 && unchecked(now - _cachedAt) < CacheMs)
                return cached;

            var status = new PlaybackStatus();
            NativePlaybackInfo nativeInfo = NativePlaybackInfo.Read();
            if (nativeInfo != null)
            {
                status.State = nativeInfo.State;
                status.Error = nativeInfo.Error;
                status.Title = nativeInfo.Title;
                status.Artist = nativeInfo.Artist;
                status.Paused = nativeInfo.Paused;
                if (nativeInfo.HasGain) status.Gain = nativeInfo.Gain;
            }
            ApplyManagedStatus(status);
            _cached = status;
            _cachedAt = now;
            return status;
        }

        private static void ApplyManagedStatus(PlaybackStatus status)
        {
            RadioStation active = RadioController.GetActiveStationInternal();
            StationAudio audio = active != null ? active.AudioForStatus : null;
            string state, title, artist, error;
            if (audio == null || !audio.TryGetManagedStatus(out state, out title, out artist, out error))
                return;
            if (state == "error")
            {
                status.State = "error";
                status.Error = error ?? "";
                status.Title = title ?? "";
                status.Artist = artist ?? "";
            }
            else if (string.IsNullOrEmpty(status.State) || status.State == "idle")
            {
                status.State = string.IsNullOrEmpty(state) ? "idle" : state;
                status.Title = title ?? "";
                status.Artist = artist ?? "";
                status.Error = error ?? "";
            }
        }
    }
}
