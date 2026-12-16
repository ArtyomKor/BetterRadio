using System;
using System.Collections.Generic;
using BetterRadio;

namespace BetterRadio.Api
{
    /// <summary>
    /// Result of one <see cref="TrackListStation.FetchTracks"/> call.
    /// Return up to the requested number of tracks. Set
    /// <see cref="IsPlaylist"/> to tell the engine that this is a bounded,
    /// looping playlist: the engine will collect all batches until
    /// <see cref="PlaylistComplete"/> is true, cache the whole playlist in RAM
    /// and play it in shuffled order.
    /// </summary>
    public sealed class TrackBatch
    {
        public readonly List<ITrack> Tracks = new List<ITrack>();
        /// <summary>True for a bounded playlist that should be shuffled and looped.</summary>
        public bool IsPlaylist;
        /// <summary>Set on the last playlist batch when the playlist is fully listed.</summary>
        public bool PlaylistComplete;
        /// <summary>Shuffle playlist tracks (default true).</summary>
        public bool Shuffle = true;
        /// <summary>Optional error text to log/display; the engine will retry later.</summary>
        public string Error = "";

        public void Add(ITrack track)
        {
            if (track != null) Tracks.Add(track);
        }

        public StationTrack Add(string url, string title, string artist)
        {
            var track = new StationTrack(url, title, artist);
            Tracks.Add(track);
            return track;
        }

        public StationTrack Add(string url, string title, string artist, string extension, long durationMs)
        {
            var track = new StationTrack("", url, extension, title, artist, durationMs);
            Tracks.Add(track);
            return track;
        }
    }

    /// <summary>
    /// Base class for simple track-list stations. The station only generates
    /// batches of tracks (for example 5 at a time); the BetterRadio core handles
    /// playback, URL-queue feeding, prefetching, playlist caching and looping.
    /// <see cref="FetchTracks"/> runs on a background thread and may block for
    /// network requests. Return a batch with <see cref="TrackBatch.Error"/> set
    /// (or throw) on temporary failures.
    /// </summary>
    public abstract class TrackListStation : RadioStation
    {
        /// <summary>Maximum tracks requested per batch.</summary>
        public const int BatchSize = 5;

        private TrackQueueEngine _engine;

        /// <summary>
        /// Called on the main thread before playback starts. Override to check
        /// credentials or initialize state. Return false to refuse playback.
        /// </summary>
        protected virtual bool OnStart(StationContext context)
        {
            return true;
        }

        /// <summary>Called on the main thread when the station stops.</summary>
        protected virtual void OnStop() { }

        /// <summary>
        /// Generate up to <paramref name="maxTracks"/> tracks. Called on a
        /// background thread whenever the core needs more tracks. For infinite
        /// stations return the next batch; for a bounded playlist set
        /// <see cref="TrackBatch.IsPlaylist"/> and return batches until
        /// <see cref="TrackBatch.PlaylistComplete"/> is true.
        /// </summary>
        public abstract TrackBatch FetchTracks(int maxTracks);

        public sealed override bool Start(StationContext context)
        {
            if (!OnStart(context)) return false;
            if (!context.Audio.StartUrlQueue())
            {
                context.ReportError(Localization.Format("stream_error", "Failed to start URL queue"));
                return false;
            }
            var engine = new TrackQueueEngine(this, context);
            _engine = engine;
            engine.Start();
            return true;
        }

        public sealed override void Stop()
        {
            TrackQueueEngine engine = _engine;
            _engine = null;
            if (engine != null) engine.Stop();
            try { OnStop(); } catch { }
            if (Context != null) Context.Audio.Stop();
        }

        public override bool Skip()
        {
            TrackQueueEngine engine = _engine;
            if (engine != null && engine.Skip()) return true;
            return base.Skip();
        }

        public override void Tick()
        {
            TrackQueueEngine engine = _engine;
            if (engine != null) engine.Tick();
        }
    }
}
