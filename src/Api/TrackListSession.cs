using System.Collections.Generic;
using BetterRadio;

namespace BetterRadio.Api
{
    /// <summary>Snapshot of the track-list station queue and playback state.</summary>
    public sealed class TrackListState
    {
        public IList<ITrack> Queue = new List<ITrack>();
        public int CurrentIndex = -1;
        public ITrack CurrentTrack;
        public string State = "idle";
        public string Error = "";
        public long PositionMs;
        public long DurationMs;
        public bool Paused;
        public float Gain = 1f;
    }

    /// <summary>
    /// Control and observability surface for a <see cref="TrackListStation"/>.
    /// Simple stations can ignore it; stations that synchronize playback with a
    /// remote service (Ynison-like queue/current-track/pause/volume sync) can
    /// inspect the queue and playback state, pause/resume, and adopt an external
    /// queue or jump to a track. All methods are thread-safe; queue changes are
    /// applied on the next main-thread tick.
    /// </summary>
    public sealed class TrackListSession
    {
        private readonly TrackQueueEngine _engine;

        internal TrackListSession(TrackQueueEngine engine)
        {
            _engine = engine;
        }

        /// <summary>Copy of the current ordered queue known to the engine.</summary>
        public IList<ITrack> Queue
        {
            get { return _engine.GetQueueSnapshot(); }
        }

        /// <summary>Chronological list of tracks that were played (newest last).</summary>
        public IList<ITrack> History
        {
            get { return _engine.GetHistorySnapshot(); }
        }

        /// <summary>
        /// Immediately plays a track from the queue/history. If the track is not
        /// in the current queue, it is queued as a single now-playing track.
        /// </summary>
        public bool PlayTrack(ITrack track, long startOffsetMs = 0)
        {
            return _engine.RequestPlayTrack(track, startOffsetMs);
        }

        public int CurrentIndex
        {
            get { return _engine.GetCurrentIndex(); }
        }

        public ITrack CurrentTrack
        {
            get { return _engine.GetCurrentTrack(); }
        }

        public string State
        {
            get { return _engine.GetPlaybackState(); }
        }

        public string Error
        {
            get { return _engine.GetPlaybackError(); }
        }

        /// <summary>Estimated playback position (including the track start offset).</summary>
        public long PositionMs
        {
            get { return _engine.GetPositionMs(); }
        }

        public long DurationMs
        {
            get { return _engine.GetDurationMs(); }
        }

        public bool Paused
        {
            get { return _engine.GetPaused(); }
            set { _engine.SetPaused(value); }
        }

        public float Gain
        {
            get { return _engine.GetGain(); }
            set { _engine.SetGain(value); }
        }

        public TrackListState GetState()
        {
            return _engine.GetStateSnapshot();
        }

        /// <summary>
        /// Replaces the playback queue with the given tracks and starts at
        /// <paramref name="startIndex"/> and <paramref name="startOffsetMs"/>.
        /// When <paramref name="loop"/> is false the station stays silent after
        /// the last track until another ReplaceQueue/PlayIndex call (or a
        /// new start). Tracks must have a non-empty Url.
        /// </summary>
        public bool ReplaceQueue(
            IList<ITrack> tracks, int startIndex, long startOffsetMs, bool loop = false, bool randomizeFirstTrack = false)
        {
            return _engine.RequestReplaceQueue(tracks, startIndex, startOffsetMs, loop, randomizeFirstTrack);
        }

        /// <summary>
        /// Restarts playback from a track already in the session queue.
        /// </summary>
        public bool PlayIndex(int index, long startOffsetMs = 0)
        {
            return _engine.RequestPlayIndex(index, startOffsetMs);
        }

        public bool Skip()
        {
            return _engine.Skip();
        }
    }
}
