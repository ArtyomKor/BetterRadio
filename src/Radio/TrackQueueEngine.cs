using System;
using System.Collections.Generic;
using System.Threading;
using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>
    /// Shared playback engine for track-list stations. Keeps the native URL
    /// queue fed, prefetches upcoming tracks, and for bounded playlists caches
    /// all tracks in RAM, shuffles and loops them without redownloading.
    /// </summary>
    internal sealed class TrackQueueEngine
    {
        private const int PrefetchAhead = 2;
        private const int MaxPendingTracks = 2;
        private const int MaxPlaylistTracks = 64;
        private const int PlaylistCacheMaxBytes = 16 * 1024 * 1024;

        private readonly TrackListStation _station;
        private readonly StationContext _context;
        private readonly object _sync = new object();
        private volatile bool _running;
        private Thread _worker;
        private string _lastError = "";

        public TrackQueueEngine(TrackListStation station, StationContext context)
        {
            _station = station;
            _context = context;
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _worker = new Thread(Run);
            _worker.IsBackground = true;
            _worker.Name = "BetterRadioTrackQueue";
            _worker.Start();
        }

        public void Stop()
        {
            _running = false;
            try { RustBridge.ClearCachedTracks(); } catch { }
        }

        public bool Skip()
        {
            if (!_running) return false;
            try { return _context.Audio.Skip(); } catch { return false; }
        }

        public void Tick()
        {
        }

        private void Run()
        {
            try
            {
                TrackBatch first = FetchWithRetry();
                if (first == null) return;
                if (first.IsPlaylist)
                    RunPlaylist(first);
                else
                    RunInfinite(first);
            }
            catch (Exception ex)
            {
                if (_running) ReportError(ex.Message);
            }
        }

        private TrackBatch FetchWithRetry()
        {
            while (_running)
            {
                TrackBatch batch = FetchBatch(TrackListStation.BatchSize);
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

        private TrackBatch FetchBatch(int maxTracks)
        {
            TrackBatch batch;
            try
            {
                batch = _station.FetchTracks(maxTracks) ?? new TrackBatch();
            }
            catch (Exception ex)
            {
                batch = new TrackBatch();
                batch.Error = ex.Message;
            }
            if (!string.IsNullOrEmpty(batch.Error))
                ReportError(batch.Error);
            else
                _lastError = "";
            return batch;
        }

        private void ReportError(string message)
        {
            if (string.IsNullOrEmpty(message) || message == _lastError) return;
            _lastError = message;
            try { _context.LogError(message); } catch { }
            try { _context.ReportError(message); } catch { }
        }

        private void RunInfinite(TrackBatch first)
        {
            var lookahead = new List<ITrack>();
            var prefetched = new HashSet<string>();
            AddTracks(lookahead, first.Tracks);
            while (_running)
            {
                if (lookahead.Count < PrefetchAhead)
                {
                    TrackBatch batch = FetchBatch(TrackListStation.BatchSize);
                    if (!string.IsNullOrEmpty(batch.Error))
                    {
                        Thread.Sleep(800);
                        continue;
                    }
                    if (batch.Tracks.Count > 0)
                    {
                        AddTracks(lookahead, batch.Tracks);
                    }
                    else if (lookahead.Count == 0)
                    {
                        Thread.Sleep(300);
                        continue;
                    }
                }

                for (int i = 0; i < PrefetchAhead && i < lookahead.Count; i++)
                {
                    string url = lookahead[i] != null ? lookahead[i].Url : null;
                    if (string.IsNullOrEmpty(url)) continue;
                    if (prefetched.Add(url))
                        Http.Prefetch(url);
                }

                if (lookahead.Count == 0)
                {
                    Thread.Sleep(150);
                    continue;
                }
                if (_context.Audio.GetPendingTrackCount() >= MaxPendingTracks)
                {
                    Thread.Sleep(120);
                    continue;
                }

                ITrack next = lookahead[0];
                lookahead.RemoveAt(0);
                StationTrack track = ToStationTrack(next);
                if (track == null)
                {
                    continue;
                }
                if (!_context.Audio.EnqueueTrack(track))
                {
                    if (!_running) break;
                    lookahead.Insert(0, next);
                    Thread.Sleep(300);
                    continue;
                }
                Thread.Sleep(50);
            }
        }

        private void RunPlaylist(TrackBatch first)
        {
            var tracks = new List<ITrack>();
            AddTracks(tracks, first.Tracks);
            bool shuffle = first.Shuffle;
            bool complete = first.PlaylistComplete;
            int batches = 1;
            while (_running && !complete && tracks.Count < MaxPlaylistTracks && batches < 100)
            {
                TrackBatch batch = FetchBatch(TrackListStation.BatchSize);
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
            if (!_running) return;
            if (tracks.Count == 0)
            {
                ReportError("Playlist station returned no tracks");
                Thread.Sleep(1000);
                return;
            }

            // Cache every playlist track in RAM so looped playback is instant.
            for (int i = 0; i < tracks.Count && _running; i++)
            {
                string url = tracks[i] != null ? tracks[i].Url : null;
                if (string.IsNullOrEmpty(url)) continue;
                try { RustBridge.CacheTrackUrl(url, PlaylistCacheMaxBytes); } catch { }
            }

            var random = new System.Random();
            var order = new List<ITrack>(tracks);
            if (shuffle) Shuffle(order, random);
            int cursor = 0;
            while (_running && order.Count > 0)
            {
                if (_context.Audio.GetPendingTrackCount() >= MaxPendingTracks)
                {
                    Thread.Sleep(120);
                    continue;
                }
                if (cursor >= order.Count)
                {
                    cursor = 0;
                    if (shuffle) Shuffle(order, random);
                }
                ITrack next = order[cursor++];
                StationTrack track = ToStationTrack(next);
                if (track == null) continue;
                if (!_context.Audio.EnqueueTrack(track))
                {
                    if (!_running) break;
                    Thread.Sleep(300);
                    continue;
                }
                Thread.Sleep(50);
            }
        }

        private static void AddTracks(List<ITrack> list, List<ITrack> tracks)
        {
            if (tracks == null) return;
            for (int i = 0; i < tracks.Count; i++)
            {
                ITrack track = tracks[i];
                if (track == null || string.IsNullOrEmpty(track.Url)) continue;
                list.Add(track);
            }
        }

        private static StationTrack ToStationTrack(ITrack track)
        {
            if (track == null || string.IsNullOrEmpty(track.Url)) return null;
            var stationTrack = track as StationTrack;
            if (stationTrack != null) return stationTrack;
            return new StationTrack(
                track.Id ?? "",
                track.Url,
                track.Extension ?? "",
                track.Title ?? "",
                track.Artist ?? "",
                track.DurationMs);
        }

        private static void Shuffle<T>(List<T> list, System.Random random)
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
