using System;
using System.Collections.Generic;
using System.Threading;
using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>
    /// YouTube playlist/mix station. The user pastes a playlist/mix link in the
    /// in-game window; the station loads its track list and the TrackListStation
    /// engine resolves audio URLs lazily and plays/queues them.
    /// </summary>
    internal sealed class YouTubeStation : TrackListStation
    {
        private readonly StationDescriptor _descriptor;
        private readonly object _sync = new object();
        private readonly List<YouTubePlaylistItem> _playlist = new List<YouTubePlaylistItem>();
        private string _playlistUrl = "";
        private string _playlistError = "";
        private bool _playlistLoading;
        private int _loadGeneration;
        private int _selectedIndex = -1;
        private string _windowUrlText = "";
        internal YouTubeTvReceiver TvReceiver;

        public YouTubeStation()
        {
            _descriptor = new StationDescriptor("youtube", "YouTube (74-75 MHz)", "YOUTUBE")
            {
                MinFrequencyMHz = 74.0f,
                MaxFrequencyMHz = 75.0f,
                OnHomeStereo = true,
                OnPortableRadio = true,
                ChannelOrder = 20
            };
        }

        public override StationDescriptor Descriptor { get { return _descriptor; } }

        public override StationAvailability GetAvailability()
        {
            return StationAvailability.Available;
        }

        public override bool HasCustomWindowContent { get { return true; } }

        protected override bool OnStart(StationContext context)
        {
            if (HasResumeState) return true;
            TrackListSession session = Session;
            if (session == null) return true;
            List<ITrack> queue;
            int start;
            bool loop;
            lock (_sync)
            {
                if (_playlist.Count == 0) return true;
                queue = BuildQueueLocked();
                start = _selectedIndex >= 0 && _selectedIndex < _playlist.Count ? _selectedIndex : 0;
                loop = true;
            }
            try { session.ReplaceQueue(queue, start, 0, loop, true); } catch { }
            return true;
        }

        protected override bool CanResolveTracks
        {
            get { return true; }
        }

        protected override ITrack ResolveTrack(ITrack track)
        {
            return ResolveTrackCached(track, 30, delegate(ITrack item)
            {
                YouTubeResolvedTrack resolved = YouTubeApi.ResolveAudio(item.Id);
                if (resolved == null || resolved.Stream == null || string.IsNullOrEmpty(resolved.Stream.Url))
                    return null;
                string title = !string.IsNullOrEmpty(resolved.Title) ? resolved.Title : (item.Title ?? "");
                string artist = !string.IsNullOrEmpty(resolved.Artist) ? resolved.Artist : (item.Artist ?? "");
                long duration = resolved.DurationMs > 0 ? resolved.DurationMs : item.DurationMs;
                var resolvedTrack = new StationTrack(
                    item.Id,
                    resolved.Stream.Url,
                    resolved.Stream.Extension,
                    title,
                    artist,
                    duration);
                if (!string.IsNullOrEmpty(resolved.Stream.UserAgent))
                {
                    resolvedTrack.Headers = new Dictionary<string, string>
                    {
                        { "User-Agent", resolved.Stream.UserAgent }
                    };
                }
                return resolvedTrack;
            });
        }

        public override TrackBatch FetchTracks(int maxTracks)
        {
            maxTracks = NormalizeMaxTracks(maxTracks);
            List<YouTubePlaylistItem> items;
            int selected;
            lock (_sync)
            {
                if (_playlist.Count == 0)
                    return ErrorBatch("Open the YouTube window (F8), paste a playlist link and press Load.");
                items = new List<YouTubePlaylistItem>(_playlist);
                selected = _selectedIndex >= 0 && _selectedIndex < items.Count ? _selectedIndex : 0;
            }
            var batch = new TrackBatch();
            for (int i = 0; i < items.Count && batch.Tracks.Count < maxTracks; i++)
            {
                int idx = (selected + i) % items.Count;
                YouTubePlaylistItem source = items[idx];
                if (source == null || string.IsNullOrEmpty(source.VideoId)) continue;
                batch.Add(source);
            }
            if (batch.Tracks.Count == 0)
                return ErrorBatch("No playable YouTube tracks in the playlist.");
            return batch;
        }

        internal override void OnApplicationQuit()
        {
            try { if (TvReceiver != null) TvReceiver.Stop(); } catch { }
        }

        public override void Tick()
        {
            base.Tick();
            TrackListSession session = Session;
            if (session == null) return;
            int idx = session.CurrentIndex;
            if (idx >= 0)
            {
                lock (_sync)
                {
                    if (idx < _playlist.Count && _selectedIndex != idx)
                        _selectedIndex = idx;
                }
            }
        }

        public override void BuildWindowUi(StationWindowPanel panel)
        {
            bool ru = Localization.IsRussian;
            panel.AddHeader(ru ? "Плейлист YouTube" : "YouTube playlist");
            _windowUrlText = panel.AddTextField(
                string.IsNullOrEmpty(_windowUrlText) ? PlaylistInput : _windowUrlText,
                500,
                delegate(string value) { _windowUrlText = value; });
            panel.AddButton(
                _playlistLoading
                    ? (ru ? "Загрузка..." : "Loading...")
                    : (ru ? "Загрузить" : "Load"),
                delegate { LoadPlaylist(_windowUrlText); });
            if (TvReceiver != null)
            {
                string tvText = ru ? "ТВ-подключение: " : "Cast to TV: ";
                string tvStatus = TvReceiver.Status;
                string tvCode = TvReceiver.PairingCode;
                tvText += string.IsNullOrEmpty(tvStatus) ? "-" : tvStatus;
                if (!string.IsNullOrEmpty(tvCode))
                    tvText += (ru ? "  ·  код ТВ: " : "  ·  TV code: ") + tvCode;
                panel.AddText(tvText);
            }
            if (_playlistLoading)
            {
                panel.AddText(ru ? "Загрузка плейлиста..." : "Loading playlist...");
            }
            else if (!string.IsNullOrEmpty(_playlistError))
            {
                panel.AddText(_playlistError);
            }

            int count;
            lock (_sync) { count = _playlist.Count; }
            panel.AddText((ru ? "Треков: " : "Tracks: ") + count);
            if (count == 0)
            {
                panel.AddText(ru
                    ? "Вставьте ссылку на плейлист или микс YouTube и нажмите «Загрузить»."
                    : "Paste a YouTube playlist or mix link and press Load.");
            }
        }

        internal void LoadPlaylist(string url)
        {
            url = (url ?? "").Trim();
            int generation;
            lock (_sync)
            {
                _playlistUrl = url;
                _playlistError = "";
                _playlistLoading = true;
                generation = ++_loadGeneration;
            }
            if (string.IsNullOrEmpty(url))
            {
                lock (_sync)
                {
                    if (generation == _loadGeneration)
                    {
                        _playlistLoading = false;
                        _playlistError = "Paste a YouTube playlist or mix link.";
                    }
                }
                return;
            }
            var worker = new Thread(() => LoadPlaylistWorker(url, generation));
            worker.IsBackground = true;
            worker.Name = "YouTubePlaylistLoad";
            worker.Start();
        }

        private void LoadPlaylistWorker(string url, int generation)
        {
            try
            {
                List<YouTubePlaylistItem> loaded = YouTubeApi.FetchPlaylist(url);
                lock (_sync)
                {
                    if (generation != _loadGeneration) return;
                    _playlist.Clear();
                    _playlist.AddRange(loaded);
                    _selectedIndex = _playlist.Count > 0 ? 0 : -1;
                    _playlistLoading = false;
                    _playlistError = "";
                }
                ClearResumeState();
                WarmPlaylistItems(2);
                TrackListSession session = Session;
                if (session != null)
                {
                    List<ITrack> queue;
                    bool loop;
                    lock (_sync)
                    {
                        if (_playlist.Count == 0) return;
                        queue = BuildQueueLocked();
                        loop = true;
                        _selectedIndex = 0;
                    }
                    try { session.ReplaceQueue(queue, 0, 0, loop); } catch { }
                }
            }
            catch (Exception ex)
            {
                lock (_sync)
                {
                    if (generation != _loadGeneration) return;
                    _playlistLoading = false;
                    _playlistError = ex.Message;
                }
            }
        }

        internal string PlaylistInput
        {
            get { lock (_sync) return _playlistUrl; }
        }

        internal bool LoopPlaylist
        {
            get { return true; }
        }

        private List<ITrack> BuildQueueLocked()
        {
            var queue = new List<ITrack>(_playlist.Count);
            for (int i = 0; i < _playlist.Count; i++)
            {
                YouTubePlaylistItem item = _playlist[i];
                if (item != null && !string.IsNullOrEmpty(item.VideoId))
                {
                    ITrack resolved = GetCachedResolvedTrack(item.VideoId, 30);
                    if (resolved != null && !string.IsNullOrEmpty(resolved.Url))
                    {
                        queue.Add(resolved);
                        continue;
                    }
                }
                queue.Add(item);
            }
            return queue;
        }

        private void WarmPlaylistItems(int count)
        {
            if (count <= 0) return;
            var snapshot = new List<ITrack>();
            lock (_sync)
            {
                for (int i = 0; i < _playlist.Count; i++) snapshot.Add(_playlist[i]);
            }
            WarmTracksForFastStart(snapshot, count);
        }

        internal TrackListState GetPlaybackState()
        {
            TrackListSession session = Session;
            return session != null ? session.GetState() : null;
        }

        internal void SkipNext()
        {
            try { Skip(); } catch { }
        }

        internal void TvSetPlaylist(List<string> videoIds, int startIndex, long positionMs, bool play)
        {
            if (videoIds == null || videoIds.Count == 0) return;
            var oldById = new Dictionary<string, YouTubePlaylistItem>();
            lock (_sync)
            {
                for (int i = 0; i < _playlist.Count; i++)
                {
                    YouTubePlaylistItem old = _playlist[i];
                    if (old != null && !string.IsNullOrEmpty(old.VideoId))
                        oldById[old.VideoId] = old;
                }
                _playlist.Clear();
                var used = new HashSet<string>();
                for (int i = 0; i < videoIds.Count; i++)
                {
                    string id = (videoIds[i] ?? "").Trim();
                    if (id.Length == 0 || !used.Add(id)) continue;
                    YouTubePlaylistItem item;
                    if (!oldById.TryGetValue(id, out item))
                    {
                        item = new YouTubePlaylistItem { VideoId = id, Title = id };
                    }
                    _playlist.Add(item);
                }
                if (_playlist.Count == 0) return;
                if (startIndex < 0 || startIndex >= _playlist.Count) startIndex = 0;
                _selectedIndex = startIndex;
                _playlistLoading = false;
                _playlistError = "";
            }
            ClearResumeState();
            TrackListSession session = Session;
            if (session == null) return;
            List<ITrack> queue;
            bool loop;
            lock (_sync)
            {
                queue = BuildQueueLocked();
                loop = true;
            }
            try
            {
                session.ReplaceQueue(queue, startIndex, Math.Max(0, positionMs), loop);
                session.Paused = !play;
            }
            catch { }
        }

        internal void TvUpdatePlaylist(List<string> videoIds)
        {
            if (videoIds == null) return;
            TrackListSession session = Session;
            TrackListState state = session != null ? session.GetState() : null;
            string currentId = state != null && state.CurrentTrack != null ? (state.CurrentTrack.Id ?? "") : "";
            int currentIndex;
            bool loop;
            lock (_sync)
            {
                var oldById = new Dictionary<string, YouTubePlaylistItem>();
                for (int i = 0; i < _playlist.Count; i++)
                {
                    YouTubePlaylistItem old = _playlist[i];
                    if (old != null && !string.IsNullOrEmpty(old.VideoId))
                        oldById[old.VideoId] = old;
                }
                var rebuilt = new List<YouTubePlaylistItem>();
                var used = new HashSet<string>();
                for (int i = 0; i < videoIds.Count; i++)
                {
                    string id = (videoIds[i] ?? "").Trim();
                    if (id.Length == 0 || !used.Add(id)) continue;
                    YouTubePlaylistItem item;
                    if (!oldById.TryGetValue(id, out item))
                        item = new YouTubePlaylistItem { VideoId = id, Title = id };
                    rebuilt.Add(item);
                }
                if (rebuilt.Count == 0) return;
                _playlist.Clear();
                _playlist.AddRange(rebuilt);
                currentIndex = 0;
                if (!string.IsNullOrEmpty(currentId))
                {
                    for (int i = 0; i < _playlist.Count; i++)
                    {
                        if ((_playlist[i].VideoId ?? "") == currentId) { currentIndex = i; break; }
                    }
                }
                else if (_selectedIndex >= 0 && _selectedIndex < _playlist.Count)
                {
                    currentIndex = _selectedIndex;
                }
                _selectedIndex = currentIndex;
                loop = true;
            }
            ClearResumeState();
            if (session == null) return;
            List<ITrack> queue;
            lock (_sync) { queue = BuildQueueLocked(); }
            long offset = state != null ? Math.Max(0, state.PositionMs) : 0;
            bool paused = state != null && state.Paused;
            try
            {
                session.ReplaceQueue(queue, currentIndex, offset, loop);
                session.Paused = paused;
            }
            catch { }
        }

        internal void TvSetPaused(bool paused)
        {
            TrackListSession session = Session;
            if (session == null) return;
            try { session.Paused = paused; } catch { }
        }

        internal void TvSeek(long positionMs)
        {
            TrackListSession session = Session;
            if (session == null) return;
            try
            {
                int index = session.CurrentIndex;
                if (index < 0) return;
                session.PlayIndex(index, Math.Max(0, positionMs));
            }
            catch { }
        }

        internal void TvNext()
        {
            SkipNext();
        }

        internal void TvPrevious()
        {
            TrackListSession session = Session;
            if (session == null) return;
            try
            {
                int index = session.CurrentIndex;
                if (index > 0) session.PlayIndex(index - 1, 0);
                else session.PlayIndex(0, 0);
            }
            catch { }
        }

        internal void TvSetVolume(float gain)
        {
            TrackListSession session = Session;
            if (session == null) return;
            if (gain < 0f) gain = 0f;
            if (gain > 2f) gain = 2f;
            try { session.Gain = gain; } catch { }
        }
    }

    internal sealed class YouTubeStationModule : IRadioStationModule
    {
        private YouTubeStation _station;

        public string Id { get { return "youtube"; } }
        public string Name { get { return "YouTube"; } }

        public void Initialize(IBetterRadioHost host)
        {
            _station = new YouTubeStation();
            var tv = new YouTubeTvReceiver(_station);
            _station.TvReceiver = tv;
            try { tv.Start(); } catch { }
            host.RegisterStation(_station);
            host.AddSettingsSection(BuildSettings);
        }

        private void BuildSettings(StationSettingsPanel panel)
        {
            panel.AddHeader("YouTube (74-75 MHz)");
            string labelText = Localization.IsRussian
                ? "Вставьте ссылку на плейлист в общем окне BetterRadio."
                : "Paste a playlist link in the common BetterRadio window.";
            panel.AddText(labelText);
            panel.AddButton(
                Localization.IsRussian ? "Открыть окно BetterRadio (F8)" : "Open BetterRadio window (F8)",
                () => BetterRadioWindow.ShowStation("youtube"));
        }
    }
}
