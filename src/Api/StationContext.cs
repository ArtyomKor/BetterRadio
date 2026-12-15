using MSCLoader;

namespace BetterRadio.Api
{
    /// <summary>Playback context passed to the active station.</summary>
    public sealed class StationContext
    {
        private readonly StationAudio _audio = new StationAudio();

        public string StationId { get; private set; }
        public StationAudio Audio { get { return _audio; } }

        internal StationContext(string stationId)
        {
            StationId = stationId;
        }

        public void SetNowPlaying(string title, string artist)
        {
            _audio.SetStatus("playing", title ?? "", artist ?? "", "");
        }

        public void SetNowPlaying(StationTrack track)
        {
            if (track == null)
            {
                _audio.SetStatus("idle", "", "", "");
                return;
            }
            _audio.SetStatus("playing", track.Title ?? "", track.Artist ?? "", "");
        }

        public void SetStatus(string state, string title, string artist)
        {
            _audio.SetStatus(state ?? "idle", title ?? "", artist ?? "", "");
        }

        public void ReportError(string error)
        {
            _audio.SetStatus("error", "", "", error ?? "");
        }

        public void Log(string message)
        {
            ModConsole.Print("[BetterRadio][" + StationId + "] " + (message ?? ""));
        }

        public void LogError(string message)
        {
            ModConsole.Error("[BetterRadio][" + StationId + "] " + (message ?? ""));
        }
    }
}
