using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>Per-station playback state saved when the radio is turned off.</summary>
    internal sealed class TrackListResumeState
    {
        public List<ITrack> Queue = new List<ITrack>();
        public List<ITrack> History = new List<ITrack>();
        public int CurrentIndex;
        public long PositionMs;
        public bool AutoFetch;
        public bool LoopQueue;
        public float Gain = 1f;
        public DateTime StoppedAtUtc;

        public TrackListResumeState Clone()
        {
            return new TrackListResumeState
            {
                Queue = Queue != null ? new List<ITrack>(Queue) : new List<ITrack>(),
                History = History != null ? new List<ITrack>(History) : new List<ITrack>(),
                CurrentIndex = CurrentIndex,
                PositionMs = PositionMs,
                AutoFetch = AutoFetch,
                LoopQueue = LoopQueue,
                Gain = Gain,
                StoppedAtUtc = StoppedAtUtc
            };
        }
    }

    /// <summary>
    /// Shared playback engine for track-list stations. Keeps the native URL
    /// queue fed, prefetches upcoming tracks, supports bounded playlists cached
    /// in RAM, and exposes queue/playback control for remote-sync protocols
    /// (Ynison-like services) through <see cref="TrackListSession"/>.
    /// </summary>
    internal sealed class TrackQueueEngine
    {
        private const int PrefetchAhead = 2;
        private const int MaxPendingTracks = 2;
        private const int MaxPlaylistTracks = 64;
        private const int PlaylistCacheMaxBytes = 16 * 1024 * 1024;
        private const int NativePollIntervalMs = 100;
        private const double QuickResumeWindowSeconds = 1.5;

        private readonly TrackListStation _station;
        private readonly StationContext _context;
        private readonly object _sync = new object();

        private volatile bool _running;
        private int _generation;

        private readonly List<ITrack> _queue = new List<ITrack>();
        private readonly List<ITrack> _history = new List<ITrack>();
        private readonly Dictionary<int, long> _enqueueOffsets = new Dictionary<int, long>();
        private readonly HashSet<string> _prefetched = new HashSet<string>();
        private int _nextEnqueueIndex;
        private int _firstTrackIndex = -1;
        private long _firstTrackOffsetMs;
        private bool _randomizeFirstTrack;
        private bool _autoFetch;
        private bool _loopQueue;
        private bool _needsInitialFetch;
        private readonly Random _random = new Random();

        // Commands queued by TrackListSession, applied on the main thread in Tick.
        private bool _hasReplace;
        private List<ITrack> _replaceTracks;
        private int _replaceStartIndex;
        private long _replaceStartOffsetMs;
        private bool _replaceLoop;
        private bool _replaceRandomizeFirstTrack;
        private string _pendingReplaceSignature = "";
        private bool _hasPlayIndex;
        private int _playIndexRequest;
        private long _playIndexOffsetMs;

        // Playback state mirrored from native playback info.
        private string _state = "idle";
        private string _error = "";
        private string _trackId = "";
        private ITrack _currentTrack;
        private int _currentIndex = -1;
        private int _searchHintIndex;
        private bool _paused;
        private float _gain = 1f;
        private bool _gainExplicitlySet;
        private long _positionBaseMs;
        private DateTime _positionAnchorUtc = DateTime.MinValue;
        private int _nextNativePollMs;
        private string _lastError = "";

        public TrackQueueEngine(TrackListStation station, StationContext context)
        {
            _station = station;
            _context = context;
        }

        public void Start()
        {
            TrackListResumeState resume = _station.GetResumeState();
            int generation;
            bool discardPrepared = false;
            lock (_sync)
            {
                if (_running) return;
                _running = true;
                _queue.Clear();
                _history.Clear();
                if (resume != null && resume.History != null && resume.History.Count > 0)
                    _history.AddRange(resume.History);
                _enqueueOffsets.Clear();
                _prefetched.Clear();
                _autoFetch = false;
                _loopQueue = false;
                _needsInitialFetch = false;
                _randomizeFirstTrack = false;
                _firstTrackIndex = -1;
                _firstTrackOffsetMs = 0;
                _nextEnqueueIndex = 0;
                _searchHintIndex = 0;
                _currentIndex = -1;
                _currentTrack = null;
                _trackId = "";
                _positionBaseMs = 0;
                _positionAnchorUtc = DateTime.MinValue;
                _state = "buffering";
                _error = "";
                if (resume != null && !_gainExplicitlySet)
                    _gain = resume.Gain;
                if (_hasReplace)
                {
                    ApplyReplaceLocked();
                    _hasReplace = false;
                    _hasPlayIndex = false;
                    discardPrepared = true;
                }
                else
                {
                    discardPrepared = RestoreOrStartLocked(resume);
                }
                generation = _generation;
            }
            if (resume != null) _station.ClearResumeState();
            if (discardPrepared) _station.DiscardPreparedBatch();
            ApplyNativeControls();
            StartWorker(generation);
        }

        private bool RestoreOrStartLocked(TrackListResumeState resume)
        {
            _generation++;
            if (resume == null || resume.Queue == null || resume.Queue.Count == 0 ||
                resume.CurrentIndex < 0 || resume.CurrentIndex >= resume.Queue.Count)
            {
                _needsInitialFetch = true;
                _autoFetch = true;
                _loopQueue = false;
                _randomizeFirstTrack = true;
                _firstTrackIndex = -1;
                _firstTrackOffsetMs = 0;
                _nextEnqueueIndex = 0;
                _searchHintIndex = 0;
                _currentIndex = -1;
                _currentTrack = null;
                _positionBaseMs = 0;
                _positionAnchorUtc = DateTime.MinValue;
                return false;
            }

            _queue.Clear();
            _queue.AddRange(resume.Queue);
            _enqueueOffsets.Clear();
            _prefetched.Clear();
            _autoFetch = resume.AutoFetch;
            _loopQueue = resume.LoopQueue;
            _needsInitialFetch = false;

            double elapsed = (DateTime.UtcNow - resume.StoppedAtUtc).TotalSeconds;
            bool quickResume = elapsed >= 0 && elapsed <= QuickResumeWindowSeconds;
            int index;
            long offset;
            if (quickResume)
            {
                index = resume.CurrentIndex;
                offset = Math.Max(0, resume.PositionMs);
                ITrack current = _queue[index];
                long duration = current != null ? current.DurationMs : 0;
                if (duration > 0)
                {
                    long max = Math.Max(0, duration - 1000);
                    if (offset > max) offset = max;
                }
                _randomizeFirstTrack = false;
                _firstTrackIndex = index;
                _firstTrackOffsetMs = offset;
            }
            else
            {
                // The radio was off for a while: act as if it kept playing and
                // move on to the next track, starting it at a random position.
                int count = _queue.Count;
                int next = resume.CurrentIndex + 1;
                if (next >= count)
                {
                    if (_loopQueue || !_autoFetch)
                        next = 0;
                    else
                        next = count; // worker will fetch a fresh batch
                }
                _randomizeFirstTrack = true;
                _firstTrackIndex = -1;
                _firstTrackOffsetMs = 0;
                index = next < count ? next : -1;
                offset = 0;
            }

            _nextEnqueueIndex = index >= 0 ? index : _queue.Count;
            _searchHintIndex = index >= 0 ? index : _queue.Count;
            _currentIndex = index;
            _currentTrack = index >= 0 ? _queue[index] : null;
            _positionBaseMs = quickResume ? offset : 0;
            _positionAnchorUtc = DateTime.MinValue;
            _trackId = "";
            return true;
        }

        public void Stop()
        {
            TrackListResumeState snapshot = null;
            lock (_sync)
            {
                if (_queue.Count > 0 && _currentIndex >= 0 && _currentIndex < _queue.Count &&
                    _currentTrack != null)
                {
                    snapshot = new TrackListResumeState
                    {
                        Queue = new List<ITrack>(_queue),
                        History = new List<ITrack>(_history),
                        CurrentIndex = _currentIndex,
                        PositionMs = ClampPositionLocked(ComputePositionLocked(DateTime.UtcNow)),
                        AutoFetch = _autoFetch,
                        LoopQueue = _loopQueue,
                        Gain = _gain,
                        StoppedAtUtc = DateTime.UtcNow
                    };
                }
                _running = false;
                _generation++;
                _hasReplace = false;
                _hasPlayIndex = false;
                _replaceRandomizeFirstTrack = false;
                _pendingReplaceSignature = "";
                _state = "idle";
                _trackId = "";
            }
            if (snapshot != null)
                _station.SetResumeState(snapshot);
            try { RustBridge.ClearCachedTracks(); } catch { }
        }

        public bool Skip()
        {
            if (!_running) return false;
            try { return _context.Audio.Skip(); } catch { return false; }
        }

        public void Tick()
        {
            bool restart = false;
            int generation = 0;
            lock (_sync)
            {
                if (!_running) return;
                if (_hasReplace)
                {
                    restart = ApplyReplaceLocked();
                    _hasReplace = false;
                    _hasPlayIndex = false;
                    generation = _generation;
                }
                else if (_hasPlayIndex)
                {
                    restart = ApplyPlayIndexLocked();
                    _hasPlayIndex = false;
                    generation = _generation;
                }
            }

            if (restart)
            {
                try { _context.Audio.StartUrlQueue(); } catch { }
                lock (_sync)
                {
                    if (_running && generation == _generation)
                    {
                        _state = "buffering";
                        _error = "";
                        _trackId = "";
                    }
                }
                ApplyNativeControls();
                StartWorker(generation);
            }

            PollNativeInfo();
        }

        private void ApplyNativeControls()
        {
            bool paused;
            float gain;
            lock (_sync)
            {
                paused = _paused;
                gain = _gain;
            }
            try { _context.Audio.SetPaused(paused); } catch { }
            if (Math.Abs(gain - 1f) > 0.001f)
            {
                try { _context.Audio.SetGain(gain); } catch { }
            }
        }

        private void StartWorker(int generation)
        {
            var worker = new Thread(() => Worker(generation));
            worker.IsBackground = true;
            worker.Name = "BetterRadioTrackQueue";
            worker.Start();
        }

        private bool IsActiveLocked(int generation)
        {
            return _running && generation == _generation;
        }

        private bool IsActive(int generation)
        {
            lock (_sync) return IsActiveLocked(generation);
        }

        private void Worker(int generation)
        {
            try
            {
                bool needsInitial;
                lock (_sync)
                {
                    if (!IsActiveLocked(generation)) return;
                    needsInitial = _needsInitialFetch;
                }
                if (needsInitial && !PrepareInitial(generation)) return;
                RunQueueLoop(generation);
            }
            catch (Exception ex)
            {
                if (IsActive(generation)) ReportError(ex.Message);
            }
        }

        private bool PrepareInitial(int generation)
        {
            TrackBatch first = FetchWithRetry(generation);
            if (first == null) return false;
            if (first.IsPlaylist)
                return CollectPlaylist(generation, first);

            var tracks = new List<ITrack>();
            AddTracks(tracks, first.Tracks);
            if (tracks.Count == 0) return false;

            lock (_sync)
            {
                if (!IsActiveLocked(generation)) return false;
                _queue.Clear();
                _queue.AddRange(tracks);
                _enqueueOffsets.Clear();
                _prefetched.Clear();
                _autoFetch = true;
                _loopQueue = false;
                _needsInitialFetch = false;
                _nextEnqueueIndex = 0;
                _firstTrackIndex = -1;
                _firstTrackOffsetMs = 0;
                _searchHintIndex = 0;
            }
            return true;
        }

        private bool CollectPlaylist(int generation, TrackBatch first)
        {
            var tracks = new List<ITrack>();
            AddTracks(tracks, first.Tracks);
            bool shuffle = first.Shuffle;
            bool complete = first.PlaylistComplete;
            int batches = 1;
            while (IsActive(generation) && !complete &&
                   tracks.Count < MaxPlaylistTracks && batches < 100)
            {
                TrackBatch batch = FetchBatch();
                if (!IsActive(generation)) return false;
                if (!string.IsNullOrEmpty(batch.Error))
                {
                    Thread.Sleep(1000);
                    continue;
                }
                batches++;
                if (batch.Tracks.Count == 0)
                {
                    complete = true;
                    break;
                }
                AddTracks(tracks, batch.Tracks);
                complete = batch.PlaylistComplete;
            }
            if (!IsActive(generation)) return false;
            if (tracks.Count == 0)
            {
                ReportError("Playlist station returned no tracks");
                Thread.Sleep(1000);
                return false;
            }

            // Cache every playlist track in RAM so looped playback is instant.
            for (int i = 0; i < tracks.Count; i++)
            {
                if (!IsActive(generation)) return false;
                string url = tracks[i] != null ? tracks[i].Url : null;
                if (string.IsNullOrEmpty(url)) continue;
                try
                {
                    RustBridge.CacheTrackUrl(url, PlaylistCacheMaxBytes, TrackHeaders.ToJson(tracks[i]));
                }
                catch { }
            }

            var random = new Random();
            var order = new List<ITrack>(tracks);
            if (shuffle) Shuffle(order, random);

            lock (_sync)
            {
                if (!IsActiveLocked(generation)) return false;
                _queue.Clear();
                _queue.AddRange(order);
                _enqueueOffsets.Clear();
                _prefetched.Clear();
                _autoFetch = false;
                _loopQueue = true;
                _needsInitialFetch = false;
                _nextEnqueueIndex = 0;
                _firstTrackIndex = -1;
                _firstTrackOffsetMs = 0;
                _searchHintIndex = 0;
            }
            return true;
        }

        private void RunQueueLoop(int generation)
        {
            while (IsActive(generation))
            {
                bool needFetch = false;
                bool queueDone = false;
                lock (_sync)
                {
                    if (!IsActiveLocked(generation)) return;
                    if (_nextEnqueueIndex >= _queue.Count)
                    {
                        if (_loopQueue && _queue.Count > 0)
                        {
                            _nextEnqueueIndex = 0;
                        }
                        else if (_autoFetch)
                        {
                            needFetch = true;
                        }
                        else
                        {
                            queueDone = true;
                        }
                    }
                    else if (_autoFetch && !_loopQueue &&
                             (_queue.Count - _nextEnqueueIndex) < PrefetchAhead)
                    {
                        needFetch = true;
                    }
                }
                if (queueDone) return;

                if (needFetch)
                {
                    TrackBatch batch = FetchBatch();
                    if (!IsActive(generation)) return;
                    if (!string.IsNullOrEmpty(batch.Error))
                    {
                        Thread.Sleep(800);
                        continue;
                    }
                    if (batch.Tracks.Count == 0)
                    {
                        Thread.Sleep(300);
                        continue;
                    }
                    lock (_sync)
                    {
                        if (!IsActiveLocked(generation)) return;
                        AddTracks(_queue, batch.Tracks);
                    }
                    continue;
                }

                var prefetchTracks = new List<ITrack>(PrefetchAhead);
                lock (_sync)
                {
                    if (!IsActiveLocked(generation)) return;
                    for (int i = 0; i < PrefetchAhead; i++)
                    {
                        int idx = _nextEnqueueIndex + i;
                        if (idx >= _queue.Count)
                        {
                            if (_loopQueue && _queue.Count > 0)
                                idx %= _queue.Count;
                            else
                                break;
                        }
                        ITrack upcoming = _queue[idx];
                        string url = upcoming != null ? upcoming.Url : null;
                        if (!string.IsNullOrEmpty(url) && _prefetched.Add(url))
                            prefetchTracks.Add(upcoming);
                    }
                }
                for (int i = 0; i < prefetchTracks.Count; i++)
                {
                    ITrack upcoming = prefetchTracks[i];
                    try
                    {
                        Http.Prefetch(upcoming.Url, Http.DefaultPrefetchBytes, TrackHeaders.Get(upcoming));
                    }
                    catch { }
                }

                if (_context.Audio.GetPendingTrackCount() >= MaxPendingTracks)
                {
                    Thread.Sleep(120);
                    continue;
                }

                ITrack candidate = null;
                int candidateIndex = -1;
                lock (_sync)
                {
                    if (!IsActiveLocked(generation)) return;
                    if (_nextEnqueueIndex >= _queue.Count)
                    {
                        if (_loopQueue && _queue.Count > 0)
                            _nextEnqueueIndex = 0;
                        else
                            continue;
                    }
                    candidateIndex = _nextEnqueueIndex;
                    candidate = _queue[candidateIndex];
                }
                if (candidate == null)
                {
                    lock (_sync)
                    {
                        if (IsActiveLocked(generation) && _nextEnqueueIndex == candidateIndex)
                            _nextEnqueueIndex = candidateIndex + 1;
                    }
                    continue;
                }

                ITrack resolved = candidate;
                if (string.IsNullOrEmpty(candidate.Url))
                {
                    if (!_station.SupportsTrackResolution)
                    {
                        lock (_sync)
                        {
                            if (IsActiveLocked(generation) && _nextEnqueueIndex == candidateIndex)
                                _nextEnqueueIndex = candidateIndex + 1;
                        }
                        continue;
                    }
                    try { resolved = _station.ResolveTrackInternal(candidate); }
                    catch (Exception ex)
                    {
                        resolved = null;
                        ReportError(ex.Message);
                    }
                    if (!IsActive(generation)) return;
                    if (resolved == null || string.IsNullOrEmpty(resolved.Url))
                    {
                        lock (_sync)
                        {
                            if (IsActiveLocked(generation) && _nextEnqueueIndex == candidateIndex)
                                _nextEnqueueIndex = candidateIndex + 1;
                        }
                        Thread.Sleep(300);
                        continue;
                    }
                    lock (_sync)
                    {
                        if (IsActiveLocked(generation) && candidateIndex < _queue.Count &&
                            ReferenceEquals(_queue[candidateIndex], candidate))
                            _queue[candidateIndex] = resolved;
                    }
                }

                bool enqueued = false;
                lock (_sync)
                {
                    if (!IsActiveLocked(generation)) return;
                    if (_nextEnqueueIndex != candidateIndex) continue;
                    StationTrack track = PrepareStationTrack(resolved, candidateIndex);
                    if (track == null)
                    {
                        _nextEnqueueIndex = candidateIndex + 1;
                        continue;
                    }
                    bool useRandomOffset = false;
                    long offset;
                    if (candidateIndex == _firstTrackIndex)
                    {
                        offset = _firstTrackOffsetMs;
                    }
                    else if (_randomizeFirstTrack)
                    {
                        offset = ChooseRandomStartOffset(track.DurationMs);
                        useRandomOffset = true;
                    }
                    else
                    {
                        offset = track.StartOffsetMs;
                    }
                    if (offset < 0) offset = 0;
                    if (_context.Audio.EnqueueTrack(track, offset))
                    {
                        _enqueueOffsets[candidateIndex] = offset;
                        if (_firstTrackIndex == candidateIndex) _firstTrackIndex = -1;
                        if (useRandomOffset) _randomizeFirstTrack = false;
                        _nextEnqueueIndex = candidateIndex + 1;
                        enqueued = true;
                    }
                }
                if (!enqueued)
                {
                    if (!IsActive(generation)) return;
                    Thread.Sleep(300);
                    continue;
                }
                Thread.Sleep(40);
            }
        }

        private TrackBatch FetchWithRetry(int generation)
        {
            while (IsActive(generation))
            {
                TrackBatch batch = FetchBatch();
                if (!IsActive(generation)) return null;
                if (!string.IsNullOrEmpty(batch.Error))
                {
                    Thread.Sleep(1000);
                    continue;
                }
                if (batch.Tracks.Count == 0)
                {
                    Thread.Sleep(400);
                    continue;
                }
                return batch;
            }
            return null;
        }

        private TrackBatch FetchBatch()
        {
            TrackBatch batch;
            try
            {
                batch = _station.FetchBatchForEngine(TrackListStation.BatchSize) ?? new TrackBatch();
            }
            catch (Exception ex)
            {
                batch = new TrackBatch();
                batch.Error = ex.Message;
            }
            if (!string.IsNullOrEmpty(batch.Error))
            {
                ReportError(batch.Error);
            }
            else
            {
                _lastError = "";
                try { _context.Audio.ClearManagedStatus(); } catch { }
            }
            return batch;
        }

        private void ReportError(string message)
        {
            if (string.IsNullOrEmpty(message) || message == _lastError) return;
            _lastError = message;
            lock (_sync) { _error = message; }
            try { _context.LogError(message); } catch { }
            try { _context.ReportError(message); } catch { }
        }

        private bool ApplyReplaceLocked()
        {
            if (_replaceTracks == null || _replaceTracks.Count == 0) return false;
            int count = _replaceTracks.Count;
            int index = _replaceStartIndex;
            if (index < 0 || index >= count) return false;
            long offset = Math.Max(0, _replaceStartOffsetMs);
            _pendingReplaceSignature = "";

            _queue.Clear();
            _queue.AddRange(_replaceTracks);
            _enqueueOffsets.Clear();
            _prefetched.Clear();
            _autoFetch = false;
            _loopQueue = _replaceLoop;
            _needsInitialFetch = false;
            _generation++;
            _nextEnqueueIndex = index;
            _firstTrackIndex = _replaceRandomizeFirstTrack ? -1 : index;
            _firstTrackOffsetMs = offset;
            _searchHintIndex = index;
            _currentIndex = index;
            _currentTrack = _queue[index];
            _randomizeFirstTrack = _replaceRandomizeFirstTrack;
            _replaceRandomizeFirstTrack = false;
            _trackId = "";
            _state = "buffering";
            _error = "";
            _positionBaseMs = offset;
            _positionAnchorUtc = _paused ? DateTime.MinValue : DateTime.UtcNow;
            return true;
        }

        private bool ApplyPlayIndexLocked()
        {
            if (_playIndexRequest < 0 || _playIndexRequest >= _queue.Count) return false;
            int index = _playIndexRequest;
            long offset = Math.Max(0, _playIndexOffsetMs);
            _generation++;
            _enqueueOffsets.Clear();
            _prefetched.Clear();
            _nextEnqueueIndex = index;
            _firstTrackIndex = index;
            _firstTrackOffsetMs = offset;
            _searchHintIndex = index;
            _currentIndex = index;
            _currentTrack = _queue[index];
            _randomizeFirstTrack = false;
            _trackId = "";
            _state = "buffering";
            _error = "";
            _positionBaseMs = offset;
            _positionAnchorUtc = _paused ? DateTime.MinValue : DateTime.UtcNow;
            return true;
        }

        private long ChooseRandomStartOffset(long durationMs)
        {
            // Keep the tune-in point inside the prefetched prefix so the decoder
            // skips it from memory instead of waiting on a long network seek.
            if (durationMs > 12000)
            {
                long max = Math.Min(durationMs * 3 / 10, 12000);
                long min = Math.Min(1500, max / 3);
                if (max <= min) return 0;
                return min + (long)(_random.NextDouble() * (max - min));
            }
            if (durationMs > 0)
                return (long)(_random.NextDouble() * Math.Min(durationMs * 0.4, 8000));
            return 1500 + (long)(_random.NextDouble() * 6500);
        }

        public bool RequestReplaceQueue(
            IList<ITrack> tracks, int startIndex, long startOffsetMs, bool loop, bool randomizeFirstTrack = false)
        {
            if (tracks == null) return false;
            var copy = new List<ITrack>(tracks.Count);
            bool needsResolution = false;
            bool supportsResolve = _station.SupportsTrackResolution;
            for (int i = 0; i < tracks.Count; i++)
            {
                ITrack track = tracks[i];
                if (track == null) continue;
                if (!string.IsNullOrEmpty(track.Url))
                {
                    copy.Add(track);
                }
                else if (supportsResolve)
                {
                    copy.Add(track);
                    needsResolution = true;
                }
            }
            if (copy.Count == 0 || startIndex < 0 || startIndex >= copy.Count) return false;
            long normalizedOffset = Math.Max(0, startOffsetMs);
            string signature = needsResolution
                ? BuildReplaceSignature(copy, startIndex, normalizedOffset, loop)
                : "";

            lock (_sync)
            {
                if (needsResolution && _queue.Count > 0 && _queue.Count == copy.Count &&
                    SameQueueIdsLocked(copy))
                {
                    _pendingReplaceSignature = "";
                    if (startIndex != _currentIndex)
                    {
                        _hasPlayIndex = true;
                        _playIndexRequest = startIndex;
                        _playIndexOffsetMs = normalizedOffset;
                        _hasReplace = false;
                    }
                    return true;
                }
                if (needsResolution && _hasReplace && _pendingReplaceSignature == signature)
                    return true;
                _hasReplace = true;
                _replaceTracks = copy;
                _replaceStartIndex = startIndex;
                _replaceStartOffsetMs = normalizedOffset;
                _replaceLoop = loop;
                _replaceRandomizeFirstTrack = randomizeFirstTrack;
                _pendingReplaceSignature = signature;
                _hasPlayIndex = false;
            }
            return true;
        }

        private bool SameQueueIdsLocked(List<ITrack> tracks)
        {
            if (tracks == null || _queue.Count != tracks.Count) return false;
            for (int i = 0; i < tracks.Count; i++)
            {
                ITrack current = _queue[i];
                ITrack incoming = tracks[i];
                string currentId = current != null ? (current.Id ?? "") : "";
                string incomingId = incoming != null ? (incoming.Id ?? "") : "";
                if (currentId != incomingId) return false;
            }
            return true;
        }

        private static string BuildReplaceSignature(List<ITrack> tracks, int index, long offset, bool loop)
        {
            var sb = new StringBuilder();
            sb.Append(index).Append(':').Append(offset).Append(':').Append(loop ? '1' : '0').Append(':');
            for (int i = 0; i < tracks.Count; i++)
            {
                ITrack track = tracks[i];
                if (i > 0) sb.Append('|');
                string id = track != null ? (track.Id ?? "") : "";
                if (id.Length == 0 && track != null) id = track.Url ?? "";
                sb.Append(id);
            }
            return sb.ToString();
        }

        public bool RequestPlayIndex(int index, long startOffsetMs)
        {
            lock (_sync)
            {
                if (_hasReplace) return false;
                if (index < 0 || index >= _queue.Count) return false;
                _hasPlayIndex = true;
                _playIndexRequest = index;
                _playIndexOffsetMs = Math.Max(0, startOffsetMs);
            }
            return true;
        }

        private static bool SameTrack(ITrack a, ITrack b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            string idA = a.Id ?? "";
            string idB = b.Id ?? "";
            if (idA.Length > 0 && idA == idB) return true;
            return string.Equals(a.Url ?? "", b.Url ?? "", StringComparison.Ordinal) &&
                string.Equals(a.Title ?? "", b.Title ?? "", StringComparison.Ordinal);
        }

        public bool RequestPlayTrack(ITrack track, long startOffsetMs)
        {
            if (track == null) return false;
            long offset = Math.Max(0, startOffsetMs);
            lock (_sync)
            {
                int found = -1;
                for (int i = 0; i < _queue.Count; i++)
                {
                    if (ReferenceEquals(_queue[i], track))
                    {
                        found = i;
                        break;
                    }
                }
                if (found < 0 && !string.IsNullOrEmpty(track.Id))
                {
                    for (int i = 0; i < _queue.Count; i++)
                    {
                        ITrack queued = _queue[i];
                        if (queued != null && (queued.Id ?? "") == track.Id)
                        {
                            found = i;
                            break;
                        }
                    }
                }
                if (found >= 0)
                {
                    _hasPlayIndex = true;
                    _playIndexRequest = found;
                    _playIndexOffsetMs = offset;
                    _hasReplace = false;
                    return true;
                }
                _hasReplace = true;
                _replaceTracks = new List<ITrack> { track };
                _replaceStartIndex = 0;
                _replaceStartOffsetMs = offset;
                _replaceLoop = false;
                _pendingReplaceSignature = "";
                _hasPlayIndex = false;
                return true;
            }
        }

        public IList<ITrack> GetQueueSnapshot()
        {
            lock (_sync) return new List<ITrack>(_queue);
        }

        public IList<ITrack> GetHistorySnapshot()
        {
            lock (_sync) return new List<ITrack>(_history);
        }

        public int GetCurrentIndex()
        {
            lock (_sync) return _currentIndex;
        }

        public ITrack GetCurrentTrack()
        {
            lock (_sync) return _currentTrack;
        }

        public string GetPlaybackState()
        {
            lock (_sync) return _state;
        }

        public string GetPlaybackError()
        {
            lock (_sync) return _error;
        }

        public long GetPositionMs()
        {
            lock (_sync) return ClampPositionLocked(ComputePositionLocked(DateTime.UtcNow));
        }

        public long GetDurationMs()
        {
            lock (_sync)
            {
                return _currentTrack != null ? Math.Max(0, _currentTrack.DurationMs) : 0;
            }
        }

        public bool GetPaused()
        {
            lock (_sync) return _paused;
        }

        public void SetPaused(bool paused)
        {
            lock (_sync)
            {
                if (_paused != paused)
                {
                    DateTime now = DateTime.UtcNow;
                    if (paused)
                    {
                        _positionBaseMs = ComputePositionLocked(now);
                        _positionAnchorUtc = DateTime.MinValue;
                    }
                    else
                    {
                        _positionAnchorUtc = now;
                    }
                    _paused = paused;
                }
            }
            try { _context.Audio.SetPaused(paused); } catch { }
        }

        public float GetGain()
        {
            lock (_sync) return _gain;
        }

        public void SetGain(float gain)
        {
            if (float.IsNaN(gain) || float.IsInfinity(gain)) gain = 1f;
            if (gain < 0f) gain = 0f;
            if (gain > 2f) gain = 2f;
            lock (_sync)
            {
                _gain = gain;
                _gainExplicitlySet = true;
            }
            try { _context.Audio.SetGain(gain); } catch { }
        }

        public TrackListState GetStateSnapshot()
        {
            var state = new TrackListState();
            lock (_sync)
            {
                state.Queue = new List<ITrack>(_queue);
                state.CurrentIndex = _currentIndex;
                state.CurrentTrack = _currentTrack;
                state.State = _state;
                state.Error = _error;
                state.PositionMs = ClampPositionLocked(ComputePositionLocked(DateTime.UtcNow));
                state.DurationMs = _currentTrack != null ? Math.Max(0, _currentTrack.DurationMs) : 0;
                state.Paused = _paused;
                state.Gain = _gain;
            }
            return state;
        }

        private long ComputePositionLocked(DateTime now)
        {
            long position = _positionBaseMs;
            if (!_paused && _positionAnchorUtc != DateTime.MinValue)
            {
                long extra = (long)(now - _positionAnchorUtc).TotalMilliseconds;
                if (extra > 0) position += extra;
            }
            return position < 0 ? 0 : position;
        }

        private long ClampPositionLocked(long position)
        {
            if (_currentTrack != null && _currentTrack.DurationMs > 0 && position > _currentTrack.DurationMs)
                return _currentTrack.DurationMs;
            return position;
        }

        private void PollNativeInfo()
        {
            int now = Environment.TickCount;
            lock (_sync)
            {
                if (!_running) return;
                if (unchecked(now - _nextNativePollMs) < 0) return;
                _nextNativePollMs = now + NativePollIntervalMs;
            }

            NativePlaybackInfo nativeInfo = NativePlaybackInfo.Read();
            if (nativeInfo == null) return;
            string state = nativeInfo.State;
            string error = nativeInfo.Error;
            string trackId = nativeInfo.TrackId;
            bool hasPaused = nativeInfo.HasPaused;
            bool paused = nativeInfo.Paused;
            bool hasGain = nativeInfo.HasGain;
            float gain = nativeInfo.Gain;

            ITrack changedTrack = null;
            int changedIndex = -1;
            lock (_sync)
            {
                if (!_running) return;
                if (hasPaused && paused != _paused)
                {
                    DateTime nowUtc = DateTime.UtcNow;
                    if (paused)
                    {
                        _positionBaseMs = ComputePositionLocked(nowUtc);
                        _positionAnchorUtc = DateTime.MinValue;
                    }
                    else
                    {
                        _positionAnchorUtc = nowUtc;
                    }
                    _paused = paused;
                }
                if (hasGain) _gain = gain;
                _state = state;
                _error = error;

                if (state == "playing" && !string.IsNullOrEmpty(trackId))
                {
                    if (_trackId != trackId || _currentTrack == null)
                    {
                        int idx = FindTrackIndexLocked(trackId);
                        if (idx >= 0)
                        {
                            _currentIndex = idx;
                            _currentTrack = _queue[idx];
                            _trackId = trackId;
                            _searchHintIndex = idx + 1;
                            if (_history.Count == 0 || !SameTrack(_history[_history.Count - 1], _currentTrack))
                            {
                                _history.Add(_currentTrack);
                                if (_history.Count > 200) _history.RemoveAt(0);
                            }
                            long offset;
                            if (!_enqueueOffsets.TryGetValue(idx, out offset))
                                offset = _currentTrack != null ? _currentTrack.StartOffsetMs : 0;
                            if (offset < 0) offset = 0;
                            _positionBaseMs = offset;
                            _positionAnchorUtc = _paused ? DateTime.MinValue : DateTime.UtcNow;
                            changedTrack = _currentTrack;
                            changedIndex = idx;
                        }
                    }
                }
                else if (state == "idle" || state == "error")
                {
                    _trackId = "";
                }
            }
            if (changedTrack != null)
                _station.NotifyTrackChanged(changedTrack, changedIndex);
        }

        private int FindTrackIndexLocked(string nativeId)
        {
            if (_queue.Count == 0 || string.IsNullOrEmpty(nativeId)) return -1;
            if (nativeId.StartsWith("#tl#", StringComparison.Ordinal))
            {
                int parsed;
                if (int.TryParse(nativeId.Substring(4), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out parsed) &&
                    parsed >= 0 && parsed < _queue.Count)
                {
                    return parsed;
                }
            }
            int start = _searchHintIndex;
            if (start < 0 || start >= _queue.Count) start = 0;
            for (int offset = 0; offset < _queue.Count; offset++)
            {
                int idx = (start + offset) % _queue.Count;
                ITrack track = _queue[idx];
                if (track != null && (track.Id ?? "") == nativeId)
                    return idx;
            }
            return -1;
        }

        private static StationTrack PrepareStationTrack(ITrack track, int queueIndex)
        {
            StationTrack stationTrack = ToStationTrack(track);
            if (stationTrack == null) return null;
            if (string.IsNullOrEmpty(stationTrack.Id))
            {
                var clone = new StationTrack(
                    "#tl#" + queueIndex.ToString(CultureInfo.InvariantCulture),
                    stationTrack.Url,
                    stationTrack.Extension,
                    stationTrack.Title,
                    stationTrack.Artist,
                    stationTrack.DurationMs);
                clone.StartOffsetMs = stationTrack.StartOffsetMs;
                clone.Headers = stationTrack.Headers;
                return clone;
            }
            return stationTrack;
        }

        private void AddTracks(List<ITrack> list, List<ITrack> tracks)
        {
            if (tracks == null) return;
            bool supportsResolve = _station.SupportsTrackResolution;
            for (int i = 0; i < tracks.Count; i++)
            {
                ITrack track = tracks[i];
                if (track == null) continue;
                if (string.IsNullOrEmpty(track.Url) && !supportsResolve) continue;
                list.Add(track);
            }
        }

        private static StationTrack ToStationTrack(ITrack track)
        {
            if (track == null || string.IsNullOrEmpty(track.Url)) return null;
            var stationTrack = track as StationTrack;
            if (stationTrack != null) return stationTrack;
            var copy = new StationTrack(
                track.Id ?? "",
                track.Url,
                track.Extension ?? "",
                track.Title ?? "",
                track.Artist ?? "",
                track.DurationMs);
            copy.StartOffsetMs = track.StartOffsetMs;
            Dictionary<string, string> headers = TrackHeaders.Get(track);
            if (headers != null && headers.Count > 0)
                copy.Headers = new Dictionary<string, string>(headers);
            return copy;
        }

        private static void Shuffle<T>(List<T> list, Random random)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                T tmp = list[i];
                list[i] = list[j];
                list[j] = tmp;
            }
        }
    }
}
