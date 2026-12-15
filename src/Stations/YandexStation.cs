using System;
using System.Collections.Generic;
using System.Threading;
using BetterRadio.Api;
using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Yandex Music "My Wave" station implemented entirely in C# on the public
    /// BetterRadio API (native HTTP/WebSocket, JSON and URL audio queue).
    /// </summary>
    internal sealed class YandexStation : RadioStation
    {
        private readonly Authorization _auth;
        private readonly StationDescriptor _descriptor;
        private readonly object _stateLock = new object();

        private YandexSharedState _shared;
        private YandexYnisonClient _ynison;
        private StationContext _context;
        private string _token = "";
        private int _generation;
        private bool _running;
        private string _pendingError;
        private bool _hasPendingError;
        private string _lastYnisonStatus = "";
        private float _nextYnisonCheck;
        private float _nextPlaybackSync;
        private YandexSharedState _persistentShared;
        private float _lastStopTime = -100f;
        private const float QuickResumeWindowSeconds = 1.5f;

        private sealed class CachedYandexStream
        {
            public YandexStream Stream;
            public DateTime AtUtc;
        }

        private readonly object _cacheLock = new object();
        private List<YandexTrack> _cachedRotor;
        private DateTime _cachedRotorAtUtc = DateTime.MinValue;
        private readonly Dictionary<string, CachedYandexStream> _streamCache =
            new Dictionary<string, CachedYandexStream>();
        private bool _warmupStarted;
        private int _warmupGeneration;

        internal event Action<string> StatusChanged;
        private string _lastStatus;

        public YandexStation(Authorization auth)
        {
            _auth = auth;
            _descriptor = new StationDescriptor("yandex", Localization.Get("yandex_name"), "YANDEX")
            {
                MinFrequencyMHz = 76.0f,
                MaxFrequencyMHz = 78.0f,
                ChannelOrder = 10
            };
        }

        public override StationDescriptor Descriptor { get { return _descriptor; } }

        public bool HasCredentials
        {
            get
            {
                TokenData t = _auth.GetToken("yandex");
                if (t == null) return false;
                if (_auth.HasValidToken("yandex")) return true;
                return !string.IsNullOrEmpty(t.RefreshToken);
            }
        }

        public override StationAvailability GetAvailability()
        {
            return HasCredentials ? StationAvailability.Available : StationAvailability.Unavailable;
        }

        public override bool Start(StationContext context)
        {
            string service = _descriptor.Id;
            if (!_auth.HasValidToken(service))
                _auth.LoadTokensFromDisk();
            if (!_auth.HasValidToken(service))
            {
                string err;
                if (!_auth.RefreshTokenIfNeeded(service, out err))
                {
                    string message = Localization.Format("yandex_no_valid_token", service, err);
                    context.ReportError(message);
                    context.LogError(message);
                    return false;
                }
            }
            TokenData tokenData = _auth.GetToken(service);
            if (tokenData == null || string.IsNullOrEmpty(tokenData.AccessToken))
            {
                string message = Localization.Format("yandex_no_token", service);
                context.ReportError(message);
                context.LogError(message);
                return false;
            }
            string token = tokenData.AccessToken;
            if (!context.Audio.StartUrlQueue())
            {
                string message = Localization.Get("yandex_start_failed");
                context.ReportError(message);
                context.LogError(message);
                return false;
            }

            int generation;
            YandexSharedState shared;
            int startIndex;
            long firstOffsetMs;
            lock (_stateLock)
            {
                bool quickResume = _persistentShared != null && _lastStopTime > 0f &&
                    (Time.realtimeSinceStartup - _lastStopTime) <= QuickResumeWindowSeconds;
                shared = _persistentShared ?? new YandexSharedState();
                _persistentShared = shared;
                lock (shared)
                {
                    shared.RestartRequested = false;
                    shared.Paused = false;
                    if (quickResume)
                    {
                        if (shared.CurrentIndex >= 0 && shared.CurrentIndex < shared.Queue.Count &&
                            !string.IsNullOrEmpty(shared.CurrentId))
                        {
                            startIndex = shared.CurrentIndex;
                            firstOffsetMs = Math.Max(0, shared.ProgressBaseMs);
                            if (shared.DurationMs > 0 && firstOffsetMs > shared.DurationMs - 1000)
                                firstOffsetMs = Math.Max(0, shared.DurationMs - 1000);
                        }
                        else
                        {
                            startIndex = shared.CurrentIndex >= 0 && shared.CurrentIndex < shared.Queue.Count
                                ? shared.CurrentIndex : 0;
                            firstOffsetMs = -1;
                        }
                    }
                    else
                    {
                        // Radio was switched off (or another station played long
                        // enough): act as if the station kept broadcasting and
                        // moved on to the next track.
                        startIndex = shared.CurrentIndex >= 0 ? shared.CurrentIndex + 1 : 0;
                        if (shared.CurrentIndex < 0 && shared.Queue.Count > 0) startIndex = 0;
                        firstOffsetMs = -1; // tune in at a random position
                    }
                    shared.CurrentId = "";
                    shared.DurationMs = 0;
                    shared.ProgressBaseMs = firstOffsetMs >= 0 ? firstOffsetMs : 0;
                    shared.ProgressAnchor = DateTime.MinValue;
                    if (shared.Queue.Count > 0)
                    {
                        int clamp = startIndex < 0 ? 0 : startIndex;
                        if (clamp >= shared.Queue.Count) clamp = shared.Queue.Count - 1;
                        shared.CurrentIndex = clamp;
                    }
                    else
                    {
                        shared.CurrentIndex = -1;
                    }
                }
                _context = context;
                _token = token;
                _shared = shared;
                _running = true;
                _generation++;
                _warmupGeneration++;
                generation = _generation;
                _pendingError = null;
                _hasPendingError = false;
                _lastYnisonStatus = "";
            }
            context.SetStatus("buffering", "", "");

            StartWorker(context, token, shared, generation, startIndex, firstOffsetMs);
            var ynison = new YandexYnisonClient(token, shared);
            lock (_stateLock) { _ynison = ynison; }
            ynison.Start();
            return true;
        }

        public override void WarmUp()
        {
            string service = _descriptor.Id;
            if (!_auth.HasValidToken(service))
                _auth.LoadTokensFromDisk();
            TokenData tokenData = _auth.GetToken(service);
            if (tokenData == null) return;
            if (string.IsNullOrEmpty(tokenData.AccessToken) && string.IsNullOrEmpty(tokenData.RefreshToken))
                return;

            int warmupGeneration;
            lock (_stateLock)
            {
                if (_warmupStarted || _running) return;
                _warmupStarted = true;
                warmupGeneration = ++_warmupGeneration;
            }
            var worker = new Thread(() => WarmUpWorker(warmupGeneration));
            worker.IsBackground = true;
            worker.Name = "YandexWarmUp";
            worker.Start();
        }

        private bool IsWarmUpCancelled(int warmupGeneration)
        {
            lock (_stateLock)
            {
                return warmupGeneration != _warmupGeneration;
            }
        }

        private void WarmUpWorker(int warmupGeneration)
        {
            try
            {
                string service = _descriptor.Id;
                if (!_auth.HasValidToken(service))
                {
                    string refreshError;
                    if (!_auth.RefreshTokenIfNeeded(service, out refreshError)) return;
                }
                TokenData tokenData = _auth.GetToken(service);
                if (tokenData == null || string.IsNullOrEmpty(tokenData.AccessToken)) return;
                string token = tokenData.AccessToken;

                List<YandexTrack> batch = FetchRotorBatchCached(token, true);
                int count = Math.Min(3, batch.Count);
                for (int i = 0; i < count; i++)
                {
                    if (IsWarmUpCancelled(warmupGeneration)) return;
                    YandexTrack track = batch[i];
                    YandexMusicApi.FillTrackDetails(token, track);
                    if (IsWarmUpCancelled(warmupGeneration)) return;
                    try
                    {
                        YandexStream stream = ResolveStreamCached(token, track.Id);
                        if (!IsWarmUpCancelled(warmupGeneration))
                            Http.Prefetch(stream.Url);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static List<YandexTrack> CloneTracks(List<YandexTrack> tracks)
        {
            var copy = new List<YandexTrack>(tracks.Count);
            for (int i = 0; i < tracks.Count; i++)
            {
                YandexTrack source = tracks[i];
                copy.Add(new YandexTrack
                {
                    Id = source.Id,
                    Title = source.Title,
                    Artist = source.Artist,
                    DurationMs = source.DurationMs
                });
            }
            return copy;
        }

        private List<YandexTrack> FetchRotorBatchCached(string token, bool allowCache)
        {
            if (allowCache)
            {
                lock (_cacheLock)
                {
                    if (_cachedRotor != null &&
                        (DateTime.UtcNow - _cachedRotorAtUtc).TotalMinutes < 5.0)
                        return CloneTracks(_cachedRotor);
                }
            }
            List<YandexTrack> batch = YandexMusicApi.FetchRotorBatch(token);
            lock (_cacheLock)
            {
                _cachedRotor = CloneTracks(batch);
                _cachedRotorAtUtc = DateTime.UtcNow;
            }
            return batch;
        }

        private YandexStream ResolveStreamCached(string token, string trackId)
        {
            lock (_cacheLock)
            {
                CachedYandexStream cached;
                if (_streamCache.TryGetValue(trackId, out cached) && cached.Stream != null &&
                    (DateTime.UtcNow - cached.AtUtc).TotalMinutes < 15.0)
                    return cached.Stream;
            }
            YandexStream stream = YandexMusicApi.ResolveStream(token, trackId);
            lock (_cacheLock)
            {
                _streamCache[trackId] = new CachedYandexStream
                {
                    Stream = stream,
                    AtUtc = DateTime.UtcNow
                };
            }
            return stream;
        }

        private void PrefetchUpcoming(string token, YandexSharedState shared, int startIndex, int generation)
        {
            for (int offset = 0; offset < 2; offset++)
            {
                if (IsCancelled(generation)) return;
                YandexTrack track;
                lock (shared)
                {
                    int index = startIndex + offset;
                    track = index >= 0 && index < shared.Queue.Count ? shared.Queue[index] : null;
                }
                if (track == null) continue;
                try
                {
                    YandexMusicApi.FillTrackDetails(token, track);
                    YandexStream stream = ResolveStreamCached(token, track.Id);
                    if (!IsCancelled(generation))
                        Http.Prefetch(stream.Url);
                }
                catch { }
            }
        }

        private void StartWorker(StationContext context, string token, YandexSharedState shared, int generation, int startIndex, long firstOffsetMs)
        {
            var worker = new Thread(() => Worker(context, token, shared, generation, startIndex, firstOffsetMs));
            worker.IsBackground = true;
            worker.Name = "YandexStation";
            worker.Start();
        }

        private static long ChooseRandomStartOffset(long durationMs, System.Random random)
        {
            // Keep the tune-in point inside the prefetched prefix so the decoder
            // skips it from memory instead of waiting on a long network seek.
            if (durationMs > 12000)
            {
                long max = Math.Min(durationMs * 3 / 10, 12000);
                long min = Math.Min(1500, max / 3);
                if (max <= min) return 0;
                return min + (long)(random.NextDouble() * (max - min));
            }
            if (durationMs > 0)
                return (long)(random.NextDouble() * Math.Min(durationMs * 0.4, 8000));
            return 1500 + (long)(random.NextDouble() * 6500);
        }

        private bool IsCancelled(int generation)
        {
            lock (_stateLock) { return !_running || generation != _generation; }
        }

        private void QueueError(int generation, string message)
        {
            lock (_stateLock)
            {
                if (!_running || generation != _generation) return;
                _pendingError = message;
                _hasPendingError = true;
            }
        }

        private void Worker(StationContext context, string token, YandexSharedState shared, int generation, int startIndex, long firstOffsetMs)
        {
            var recent = new Queue<string>();
            var recentSet = new HashSet<string>();
            int nextIndex = startIndex;
            int emptyBatches = 0;
            bool allowCachedRotor = true;
            bool firstTrack = true;
            var random = new System.Random();
            try
            {
                while (!IsCancelled(generation))
                {
                    List<YandexTrack> snapshot;
                    int count;
                    lock (shared)
                    {
                        snapshot = new List<YandexTrack>(shared.Queue);
                        count = shared.Queue.Count;
                    }
                    if (nextIndex < 0) nextIndex = count > 0 ? 0 : 0;
                    if (nextIndex >= count)
                    {
                        context.SetStatus("buffering", "", "");
                        List<YandexTrack> batch = FetchRotorBatchCached(token, allowCachedRotor);
                        allowCachedRotor = false;
                        int added = 0;
                        lock (shared)
                        {
                            for (int i = 0; i < batch.Count; i++)
                            {
                                YandexTrack candidate = batch[i];
                                if (recentSet.Contains(candidate.Id)) continue;
                                bool dup = false;
                                for (int j = 0; j < shared.Queue.Count; j++)
                                {
                                    if (shared.Queue[j].Id == candidate.Id) { dup = true; break; }
                                }
                                if (dup) continue;
                                shared.Queue.Add(candidate);
                                added++;
                            }
                            count = shared.Queue.Count;
                        }
                        if (added == 0)
                        {
                            emptyBatches++;
                            if (emptyBatches >= 4)
                            {
                                recent.Clear();
                                recentSet.Clear();
                                emptyBatches = 0;
                            }
                            Thread.Sleep(400);
                            continue;
                        }
                        emptyBatches = 0;
                        continue;
                    }

                    if (context.Audio.GetPendingTrackCount() >= 2)
                    {
                        Thread.Sleep(150);
                        continue;
                    }

                    YandexTrack track;
                    lock (shared)
                    {
                        track = nextIndex >= 0 && nextIndex < shared.Queue.Count ? shared.Queue[nextIndex] : null;
                    }
                    if (track == null)
                    {
                        Thread.Sleep(200);
                        continue;
                    }
                    YandexMusicApi.FillTrackDetails(token, track);
                    YandexStream stream;
                    try
                    {
                        stream = ResolveStreamCached(token, track.Id);
                    }
                    catch (Exception ex)
                    {
                        if (IsCancelled(generation)) return;
                        QueueError(generation, ex.Message);
                        nextIndex++;
                        Thread.Sleep(300);
                        continue;
                    }
                    if (IsCancelled(generation)) return;

                    long startOffsetMs = 0;
                    if (firstTrack)
                    {
                        startOffsetMs = firstOffsetMs >= 0
                            ? firstOffsetMs
                            : ChooseRandomStartOffset(track.DurationMs, random);
                        if (startOffsetMs < 0) startOffsetMs = 0;
                        if (track.DurationMs > 0)
                        {
                            long maxOffset = Math.Max(0, track.DurationMs - 1000);
                            if (startOffsetMs > maxOffset) startOffsetMs = maxOffset;
                        }
                    }
                    lock (shared) { track.StartOffsetMs = startOffsetMs; }
                    var stationTrack = new StationTrack(
                        track.Id, stream.Url, stream.Extension, track.Title, track.Artist, track.DurationMs);
                    if (!context.Audio.EnqueueTrack(stationTrack, startOffsetMs))
                    {
                        if (IsCancelled(generation)) return;
                        Thread.Sleep(300);
                        continue;
                    }
                    firstTrack = false;
                    recent.Enqueue(track.Id);
                    recentSet.Add(track.Id);
                    while (recent.Count > 100)
                    {
                        string old = recent.Dequeue();
                        recentSet.Remove(old);
                    }
                    nextIndex++;
                    PrefetchUpcoming(token, shared, nextIndex, generation);
                    Thread.Sleep(50);
                }
            }
            catch (Exception ex)
            {
                if (!IsCancelled(generation))
                    QueueError(generation, ex.Message);
            }
        }

        public override void Stop()
        {
            YandexYnisonClient ynison;
            StationContext context = Context;
            YandexSharedState shared;
            lock (_stateLock)
            {
                shared = _shared;
                _running = false;
                _generation++;
                _pendingError = null;
                _hasPendingError = false;
                _shared = null;
                _context = null;
                _token = "";
                if (shared != null) _persistentShared = shared;
                ynison = _ynison;
                _ynison = null;
                _lastStopTime = Time.realtimeSinceStartup;
            }
            if (context != null && shared != null)
            {
                try { shared.SyncFromNative(context.Audio.GetNativePlaybackInfo()); } catch { }
                shared.FreezeProgress();
            }
            if (ynison != null) ynison.Stop();
            if (context != null) context.Audio.Stop();
        }

        public override void Tick()
        {
            string error = null;
            lock (_stateLock)
            {
                if (_hasPendingError)
                {
                    error = _pendingError;
                    _hasPendingError = false;
                    _pendingError = null;
                }
            }
            StationContext context = Context;
            if (context != null && error != null)
            {
                context.ReportError(error);
                context.LogError(error);
            }

            YandexSharedState shared;
            YandexYnisonClient ynison;
            lock (_stateLock)
            {
                shared = _shared;
                ynison = _ynison;
            }
            if (context != null && shared != null)
            {
                if (Time.time >= _nextPlaybackSync)
                {
                    _nextPlaybackSync = Time.time + 0.25f;
                    shared.SyncFromNative(context.Audio.GetNativePlaybackInfo());
                    if (shared.RestartRequested)
                    {
                        RestartFromShared(context, shared);
                    }
                }
                if (ynison != null && Time.time >= _nextYnisonCheck)
                {
                    _nextYnisonCheck = Time.time + 2f;
                    string status = ynison.Status;
                    if (!string.IsNullOrEmpty(status) && status != _lastYnisonStatus)
                    {
                        _lastYnisonStatus = status;
                        if (status.StartsWith("error", StringComparison.Ordinal) || status == "connection ended")
                            ModConsole.Error("[BetterRadio] Ynison: " + status);
                    }
                }
            }

            // Update module settings label (Tick runs on the main thread for all stations).
            string statusText = HasCredentials
                ? Localization.Get("yandex_status_in")
                : Localization.Get("yandex_status_out");
            if (ynison != null && !string.IsNullOrEmpty(ynison.Status) && Context != null)
                statusText += " | Ynison: " + ynison.Status;
            if (statusText != _lastStatus)
            {
                _lastStatus = statusText;
                Action<string> handler = StatusChanged;
                if (handler != null)
                {
                    try { handler(statusText); } catch { }
                }
            }
        }

        private void RestartFromShared(StationContext context, YandexSharedState shared)
        {
            int index;
            string token;
            int generation;
            lock (_stateLock)
            {
                shared.RestartRequested = false;
                index = shared.CurrentIndex;
                if (index < 0) index = 0;
                token = _token;
                _generation++;
                generation = _generation;
            }
            if (string.IsNullOrEmpty(token)) return;
            if (!context.Audio.StartUrlQueue())
            {
                QueueError(generation, "Failed to restart Yandex URL queue");
                return;
            }
            context.SetStatus("buffering", "", "");
            StartWorker(context, token, shared, generation, index, 0);
        }
    }

    internal sealed class YandexStationModule : IRadioStationModule
    {
        private Authorization _auth;
        private YandexStation _station;

        public string Id { get { return "yandex"; } }
        public string Name { get { return "Yandex Music"; } }

        public void Initialize(IBetterRadioHost host)
        {
            _auth = new Authorization();
            _auth.LoadTokensFromDisk();
            _station = new YandexStation(_auth);
            host.RegisterStation(_station);
            host.AddSettingsSection(BuildSettings);
        }

        private void BuildSettings(StationSettingsPanel panel)
        {
            panel.AddHeader(Localization.Get("yandex_name"));
            string status = Localization.Get(_station.HasCredentials ? "yandex_status_in" : "yandex_status_out");
            StationSettingsLabel label = panel.AddText(status);
            _station.StatusChanged += text => label.SetValue(text);
            panel.AddButton(Localization.Get("yandex_login_button"), () =>
            {
                _auth.StartDeviceAuthFlow(label.Text);
            });
        }
    }
}
