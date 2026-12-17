using System;
using System.Collections.Generic;
using System.Threading;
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
        private TrackListSession _session;
        private readonly object _resumeLock = new object();
        private TrackListResumeState _resumeState;
        private readonly object _fetchLock = new object();
        private readonly object _preloadLock = new object();
        private TrackBatch _preparedBatch;
        private bool _preloadStarted;
        private bool _preloadRunning;
        private bool _discardPreload;
        private readonly object _feedLock = new object();
        private readonly object _recentLock = new object();
        private readonly object _resolvedCacheLock = new object();
        private readonly Queue<string> _recent = new Queue<string>();
        private readonly HashSet<string> _recentSet = new HashSet<string>();
        private readonly Dictionary<string, CachedResolvedTrack> _resolvedCache =
            new Dictionary<string, CachedResolvedTrack>();
        private string _feedSessionId = "";
        private readonly List<string> _feedTailKeys = new List<string>();

        private sealed class CachedResolvedTrack
        {
            public ITrack Track;
            public DateTime AtUtc;
        }

        /// <summary>
        /// Queue/playback control surface, available from <see cref="OnStart"/>
        /// and while the station is active. Use it for remote-control protocols
        /// (Ynison-like queue/state synchronization, jumping to a track, etc.).
        /// </summary>
        public TrackListSession Session
        {
            get { return _session; }
        }

        /// <summary>True when a previous session saved queue/position to resume.</summary>
        protected bool HasResumeState
        {
            get
            {
                lock (_resumeLock) return _resumeState != null;
            }
        }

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
        /// Return true if the station implements <see cref="ResolveTrack"/> and
        /// can resolve track URLs on demand for remote queues passed to
        /// <see cref="TrackListSession.ReplaceQueue"/> without URLs.
        /// </summary>
        protected virtual bool CanResolveTracks
        {
            get { return false; }
        }

        /// <summary>
        /// Resolves a track URL/extension on a background thread when a remote
        /// queue entry has an empty Url. Return null if the track cannot be
        /// resolved. Only called when <see cref="CanResolveTracks"/> is true.
        /// </summary>
        protected virtual ITrack ResolveTrack(ITrack track)
        {
            return track;
        }

        internal bool SupportsTrackResolution
        {
            get { return CanResolveTracks; }
        }

        internal ITrack ResolveTrackInternal(ITrack track)
        {
            return ResolveTrack(track);
        }

        /// <summary>Returns a cached resolved track/URL for the given id, if still fresh.</summary>
        protected ITrack GetCachedResolvedTrack(string key, int maxAgeMinutes = 30)
        {
            if (string.IsNullOrEmpty(key)) return null;
            lock (_resolvedCacheLock)
            {
                CachedResolvedTrack cached;
                if (_resolvedCache.TryGetValue(key, out cached) && cached.Track != null &&
                    (DateTime.UtcNow - cached.AtUtc).TotalMinutes < Math.Max(1, maxAgeMinutes))
                    return cached.Track;
            }
            return null;
        }

        protected void CacheResolvedTrack(string key, ITrack track)
        {
            if (string.IsNullOrEmpty(key) || track == null) return;
            lock (_resolvedCacheLock)
            {
                _resolvedCache[key] = new CachedResolvedTrack
                {
                    Track = track,
                    AtUtc = DateTime.UtcNow
                };
            }
        }

        /// <summary>
        /// Returns a cached resolved track or calls <paramref name="resolver"/>
        /// once and caches a non-null result.
        /// </summary>
        protected ITrack ResolveTrackCached(
            ITrack track, int maxAgeMinutes, Converter<ITrack, ITrack> resolver)
        {
            if (track == null || string.IsNullOrEmpty(track.Id) || resolver == null) return null;
            ITrack cached = GetCachedResolvedTrack(track.Id, maxAgeMinutes);
            if (cached != null) return cached;
            ITrack resolved = resolver(track);
            if (resolved != null) CacheResolvedTrack(track.Id, resolved);
            return resolved;
        }

        /// <summary>Normalizes a requested batch size.</summary>
        protected static int NormalizeMaxTracks(int maxTracks)
        {
            return maxTracks <= 0 ? BatchSize : maxTracks;
        }

        /// <summary>Opaque paging session id used by service-backed queue feeds.</summary>
        protected string FeedSessionId
        {
            get { lock (_feedLock) return _feedSessionId ?? ""; }
        }

        protected List<string> SnapshotFeedTailKeys()
        {
            lock (_feedLock) return new List<string>(_feedTailKeys);
        }

        protected void SetFeedSession(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
            lock (_feedLock) _feedSessionId = sessionId;
        }

        protected void SetFeedTailKeys(IList<string> keys)
        {
            lock (_feedLock)
            {
                _feedTailKeys.Clear();
                if (keys != null)
                {
                    for (int i = 0; i < keys.Count; i++)
                    {
                        if (!string.IsNullOrEmpty(keys[i])) _feedTailKeys.Add(keys[i]);
                    }
                }
            }
        }

        protected void SetFeedTailFromTracks<T>(IList<T> tracks, Converter<T, string> keySelector, int maxKeys = 2)
            where T : class
        {
            var tail = new List<string>();
            if (tracks != null && keySelector != null && maxKeys > 0)
            {
                int start = Math.Max(0, tracks.Count - maxKeys);
                for (int i = start; i < tracks.Count; i++)
                {
                    if (tracks[i] == null) continue;
                    string key = keySelector(tracks[i]);
                    if (!string.IsNullOrEmpty(key)) tail.Add(key);
                }
            }
            SetFeedTailKeys(tail);
        }

        protected void ClearFeedSession()
        {
            lock (_feedLock)
            {
                _feedSessionId = "";
                _feedTailKeys.Clear();
            }
        }

        /// <summary>Filters out tracks already marked recent by id and deduplicates a batch.</summary>
        protected List<T> FilterRecentTracks<T>(IList<T> tracks, Converter<T, string> idSelector)
            where T : class
        {
            var result = new List<T>();
            if (tracks == null || idSelector == null) return result;
            lock (_recentLock)
            {
                for (int i = 0; i < tracks.Count; i++)
                {
                    T item = tracks[i];
                    if (item == null) continue;
                    string id = idSelector(item);
                    if (string.IsNullOrEmpty(id)) continue;
                    if (_recentSet.Contains(id)) continue;
                    bool duplicate = false;
                    for (int j = 0; j < result.Count; j++)
                    {
                        if (idSelector(result[j]) == id) { duplicate = true; break; }
                    }
                    if (!duplicate) result.Add(item);
                }
            }
            return result;
        }

        /// <summary>Builds a batch from candidates, marking ids recent and updating feed tail keys.</summary>
        protected TrackBatch BuildTrackBatch<T>(
            IList<T> candidates,
            int maxTracks,
            Converter<T, string> idSelector,
            Converter<ITrack, string> tailKeySelector = null) where T : class, ITrack
        {
            var batch = new TrackBatch();
            if (candidates != null)
            {
                int limit = maxTracks <= 0 ? BatchSize : maxTracks;
                for (int i = 0; i < candidates.Count && batch.Tracks.Count < limit; i++)
                {
                    T item = candidates[i];
                    if (item == null) continue;
                    string id = idSelector != null ? idSelector(item) : item.Id;
                    if (string.IsNullOrEmpty(id)) continue;
                    batch.Add(item);
                    RememberRecentTrack(id);
                }
            }
            if (tailKeySelector != null)
                SetFeedTailFromTracks(batch.Tracks, tailKeySelector, 2);
            return batch;
        }

        /// <summary>
        /// Fetches a track pool, filters out recent ids (retrying once and then
        /// clearing recent history if the pool is exhausted), and builds a batch.
        /// </summary>
        protected TrackBatch FetchFilteredBatch<T>(
            Func<List<T>> fetch,
            Converter<T, string> idSelector,
            Converter<ITrack, string> tailKeySelector,
            int maxTracks) where T : class, ITrack
        {
            if (fetch == null || idSelector == null) return ErrorBatch("Invalid batch fetch");
            maxTracks = NormalizeMaxTracks(maxTracks);
            List<T> pool = fetch();
            List<T> candidates = FilterRecentTracks(pool, idSelector);
            if (candidates.Count == 0)
            {
                pool = fetch();
                candidates = FilterRecentTracks(pool, idSelector);
            }
            if (candidates.Count == 0)
            {
                ClearRecentTracks();
                candidates = FilterRecentTracks(pool, idSelector);
            }
            if (candidates.Count == 0 && pool != null)
                candidates = new List<T>(pool);
            return BuildTrackBatch(candidates, maxTracks, idSelector, tailKeySelector);
        }

        protected void RememberRecentTrack(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            lock (_recentLock)
            {
                if (!_recentSet.Add(id)) return;
                _recent.Enqueue(id);
                while (_recent.Count > 100)
                {
                    string old = _recent.Dequeue();
                    _recentSet.Remove(old);
                }
            }
        }

        protected void ClearRecentTracks()
        {
            lock (_recentLock)
            {
                _recent.Clear();
                _recentSet.Clear();
            }
        }

        /// <summary>Adopts an external (remote-control) queue into the active session.</summary>
        protected void AdoptRemoteQueue<T>(IList<T> tracks, int index)
            where T : class, ITrack
        {
            TrackListSession session = Session;
            if (session == null || tracks == null || tracks.Count == 0) return;
            var list = new List<ITrack>(tracks.Count);
            for (int i = 0; i < tracks.Count; i++)
            {
                if (tracks[i] != null) list.Add(tracks[i]);
            }
            if (list.Count == 0) return;
            try { session.ReplaceQueue(list, index, 0, false); } catch { }
        }

        protected static TrackBatch ErrorBatch(string message)
        {
            var batch = new TrackBatch();
            batch.Error = message ?? "";
            return batch;
        }

        /// <summary>
        /// Called on the main thread when the currently playing track changes
        /// (natural transition, skip or PlayIndex/ReplaceQueue).
        /// </summary>
        protected virtual void OnTrackChanged(ITrack track, int index) { }

        /// <summary>
        /// Generate up to <paramref name="maxTracks"/> tracks. Called on a
        /// background thread: once when the game world loads (preload of the
        /// first 5 tracks before the radio is switched on), and then again as
        /// songs are played to replenish the list. For infinite stations return
        /// the next batch; for a bounded playlist set
        /// <see cref="TrackBatch.IsPlaylist"/> and return batches until
        /// <see cref="TrackBatch.PlaylistComplete"/> is true. The method must be
        /// self-contained/thread-safe: it may be called before
        /// <see cref="OnStart"/>.
        /// </summary>
        public abstract TrackBatch FetchTracks(int maxTracks);

        /// <summary>
        /// Automatically preloads the first batch of tracks when the game world
        /// loads and prefetches the first upcoming tracks. Subclasses overriding
        /// WarmUp should call base.WarmUp().
        /// </summary>
        public override void WarmUp()
        {
            if (_engine != null) return;
            try
            {
                if (GetAvailability() == StationAvailability.Unavailable) return;
            }
            catch
            {
                return;
            }
            lock (_preloadLock)
            {
                if (_preloadStarted || _preloadRunning || _preparedBatch != null) return;
                _preloadStarted = true;
                _preloadRunning = true;
            }
            try
            {
                var worker = new Thread(PreloadWorker);
                worker.IsBackground = true;
                worker.Name = "BetterRadioTrackListPreload";
                worker.Start();
            }
            catch
            {
                lock (_preloadLock)
                {
                    _preloadRunning = false;
                    Monitor.PulseAll(_preloadLock);
                }
            }
        }

        private void PreloadWorker()
        {
            TrackBatch batch = null;
            bool valid = false;
            try
            {
                lock (_fetchLock)
                {
                    batch = FetchTracks(BatchSize);
                    valid = batch != null && string.IsNullOrEmpty(batch.Error) &&
                        batch.Tracks != null && batch.Tracks.Count > 0;
                    if (valid) PrepareBatchForFastStart(batch);
                    lock (_preloadLock)
                    {
                        if (valid && !_discardPreload)
                            _preparedBatch = batch;
                        _preloadRunning = false;
                        Monitor.PulseAll(_preloadLock);
                    }
                }
            }
            catch
            {
                lock (_preloadLock)
                {
                    _preloadRunning = false;
                    Monitor.PulseAll(_preloadLock);
                }
            }
        }

        /// <summary>
        /// Resolves the first tracks (if the station resolves URLs on demand)
        /// and starts prefetching their audio prefixes before the radio is
        /// switched on, so playback can begin immediately.
        /// </summary>
        private void PrepareBatchForFastStart(TrackBatch batch)
        {
            if (batch == null || batch.Tracks == null) return;
            WarmTracksForFastStart(batch.Tracks, 2);
        }

        /// <summary>
        /// Resolves and prefetches up to <paramref name="maxTracks"/> tracks,
        /// replacing unresolved entries in the list with resolved tracks.
        /// </summary>
        protected int WarmTracksForFastStart(IList<ITrack> tracks, int maxTracks)
        {
            if (tracks == null || maxTracks <= 0) return 0;
            int warmed = 0;
            for (int i = 0; i < tracks.Count && warmed < maxTracks; i++)
            {
                ITrack track = tracks[i];
                if (track == null) continue;
                ITrack prepared = PrepareTrackForFastStart(track);
                if (prepared == null) continue;
                if (!ReferenceEquals(prepared, track)) tracks[i] = prepared;
                if (!string.IsNullOrEmpty(prepared.Url)) warmed++;
            }
            return warmed;
        }

        /// <summary>
        /// Resolves one track URL when needed and starts prefetching its start.
        /// Returns the resolved track (or the original track if unresolved).
        /// Safe to call from background threads; results are cached by the
        /// station's <see cref="ResolveTrack"/> implementation.
        /// </summary>
        protected ITrack PrepareTrackForFastStart(ITrack track)
        {
            if (track == null) return null;
            ITrack ready = track;
            if (string.IsNullOrEmpty(ready.Url) && SupportsTrackResolution)
            {
                ITrack resolved = null;
                try { resolved = ResolveTrack(ready); } catch { }
                if (resolved != null && !string.IsNullOrEmpty(resolved.Url))
                    ready = resolved;
            }
            if (!string.IsNullOrEmpty(ready.Url))
            {
                try
                {
                    Http.Prefetch(ready.Url, Http.DefaultPrefetchBytes, TrackHeaders.Get(ready));
                }
                catch
                {
                }
            }
            return ready;
        }

        private TrackBatch TakePreparedLocked()
        {
            TrackBatch batch = _preparedBatch;
            _preparedBatch = null;
            return batch;
        }

        private TrackBatch WaitTakePreparedBatch()
        {
            lock (_preloadLock)
            {
                TrackBatch prepared = TakePreparedLocked();
                if (prepared != null) return prepared;
                while (_preloadRunning)
                {
                    Monitor.Wait(_preloadLock);
                    prepared = TakePreparedLocked();
                    if (prepared != null) return prepared;
                }
                return null;
            }
        }

        internal TrackBatch FetchBatchForEngine(int maxTracks)
        {
            TrackBatch prepared = WaitTakePreparedBatch();
            if (prepared != null) return prepared;
            lock (_fetchLock)
            {
                lock (_preloadLock)
                {
                    prepared = TakePreparedLocked();
                    if (prepared != null) return prepared;
                }
                return FetchTracks(maxTracks);
            }
        }

        internal void DiscardPreparedBatch()
        {
            lock (_preloadLock)
            {
                _preparedBatch = null;
                _discardPreload = true;
            }
        }

        public sealed override bool Start(StationContext context)
        {
            var engine = new TrackQueueEngine(this, context);
            _engine = engine;
            _session = new TrackListSession(engine);
            if (!OnStart(context))
            {
                _engine = null;
                _session = null;
                return false;
            }
            if (!context.Audio.StartUrlQueue())
            {
                context.ReportError(Localization.Format("stream_error", "Failed to start URL queue"));
                _engine = null;
                _session = null;
                return false;
            }
            engine.Start();
            return true;
        }

        public sealed override void Stop()
        {
            TrackQueueEngine engine = _engine;
            _engine = null;
            if (engine != null) engine.Stop();
            try { OnStop(); } catch { }
            _session = null;
            if (Context != null) Context.Audio.Stop();
        }

        internal void NotifyTrackChanged(ITrack track, int index)
        {
            OnTrackChanged(track, index);
        }

        internal TrackListResumeState GetResumeState()
        {
            lock (_resumeLock)
            {
                return _resumeState != null ? _resumeState.Clone() : null;
            }
        }

        internal void SetResumeState(TrackListResumeState state)
        {
            lock (_resumeLock)
            {
                _resumeState = state != null ? state.Clone() : null;
            }
        }

        internal void ClearResumeState()
        {
            lock (_resumeLock)
            {
                _resumeState = null;
            }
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
