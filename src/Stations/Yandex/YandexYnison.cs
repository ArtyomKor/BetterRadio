using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>C# port of BetterRadio's Ynison remote-control client over the public WebSocket API.</summary>
    internal sealed class YandexYnisonClient
    {
        private const string RedirectUrl = "wss://ynison.music.yandex.ru/redirector.YnisonRedirectService/GetRedirectToYnison";
        private const string StatePath = "/ynison_state.YnisonStateService/PutYnisonState";
        private const string Origin = "https://music.yandex.ru";
        private const string AppName = "BetterRadio";
        private const string AppVersion = "2.1.1";
        private const long HeartbeatMs = 3000;

        private readonly object _sync = new object();
        private readonly string _token;
        private readonly string _deviceId;
        private readonly TrackListSession _session;
        private readonly Action<List<YandexTrack>, int> _adoptQueue;
        private readonly Func<string> _getRadioSessionId;
        private volatile bool _stopped;
        private Thread _thread;
        private string _status = "";
        private long _versionCounter = 1;

        public YandexYnisonClient(
            string token,
            TrackListSession session,
            Action<List<YandexTrack>, int> adoptQueue,
            Func<string> getRadioSessionId)
        {
            _token = token;
            _session = session;
            _adoptQueue = adoptQueue;
            _getRadioSessionId = getRadioSessionId;
            _deviceId = MakeDeviceId(token);
        }

        public string Status { get { lock (_sync) { return _status; } } }

        public void Start()
        {
            _stopped = false;
            _thread = new Thread(Run);
            _thread.IsBackground = true;
            _thread.Name = "BetterRadioYnison";
            _thread.Start();
        }

        public void Stop()
        {
            _stopped = true;
            SetStatus("stopped");
        }

        private void SetStatus(string text)
        {
            lock (_sync) { _status = text; }
        }

        private void Run()
        {
            while (!_stopped)
            {
                try
                {
                    RunSession();
                    if (!_stopped) SetStatus("connection ended");
                }
                catch (Exception ex)
                {
                    if (!_stopped) SetStatus("error: " + ex.Message);
                }
                for (int i = 0; i < 20 && !_stopped; i++) Thread.Sleep(100);
            }
        }

        private sealed class RedirectInfo
        {
            public string Host;
            public string Ticket;
            public long SessionId;
        }

        private void RunSession()
        {
            string redirectSub = BuildSubprotocol(null, 0);
            WebSocketConnection ws = Connect(RedirectUrl, redirectSub);
            if (ws == null) throw new Exception("redirect connect failed");
            string redirectText = null;
            try
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < deadline && !_stopped)
                {
                    WebSocketEvent ev = ws.Poll(300);
                    if (ev.IsText) { redirectText = ev.Data; break; }
                    if (ev.IsError || ev.IsClosed) throw new Exception("redirect " + (ev.IsError ? ev.Error : "closed"));
                }
            }
            finally { ws.Close(); }
            if (string.IsNullOrEmpty(redirectText)) throw new Exception("redirect timeout");
            RedirectInfo redirect = ParseRedirect(redirectText);

            string host = redirect.Host.StartsWith("wss://", StringComparison.Ordinal) ||
                          redirect.Host.StartsWith("ws://", StringComparison.Ordinal)
                ? redirect.Host : "wss://" + redirect.Host;
            string stateUrl = host + StatePath;
            string sub = BuildSubprotocol(redirect.Ticket, redirect.SessionId);
            WebSocketConnection state = Connect(stateUrl, sub);
            if (state == null) throw new Exception("state connect failed");
            try
            {
                // Wait for open (or error) then send the initial full state.
                DateTime openDeadline = DateTime.UtcNow.AddSeconds(12);
                bool opened = false;
                while (DateTime.UtcNow < openDeadline && !_stopped)
                {
                    WebSocketEvent ev = state.Poll(200);
                    if (ev.IsOpen) { opened = true; break; }
                    if (ev.IsError) throw new Exception(ev.Error);
                    if (ev.IsClosed) throw new Exception("state closed");
                }
                if (!opened) throw new Exception("state connect timeout");
                // Wait briefly for the station queue to be filled: the server
                // rejects full_state with an empty playable list / index -1.
                DateTime queueDeadline = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < queueDeadline && !_stopped)
                {
                    IList<ITrack> queued = _session != null ? _session.Queue : null;
                    if (queued != null && queued.Count > 0) break;
                    WebSocketEvent waitEvent = state.Poll(100);
                    if (waitEvent.IsError) throw new Exception(waitEvent.Error);
                    if (waitEvent.IsClosed) throw new Exception("connection closed");
                }
                state.Send(FullStateMessage());
                SetStatus("connected, waiting for state");

                string lastQueueSig = QueueSig();
                string lastTitleSig = TitleSig();
                bool lastPaused = IsPaused();
                DateTime lastStatusSent = DateTime.UtcNow;
                bool wasActive = false;
                string statusSummary = "connected";

                while (!_stopped)
                {
                    WebSocketEvent ev = state.Poll(100);
                    if (ev.IsText)
                    {
                        ApplyIncoming(ev.Data, ref wasActive, ref statusSummary);
                        SetStatus(statusSummary);
                    }
                    else if (ev.IsError) throw new Exception(ev.Error);
                    else if (ev.IsClosed) throw new Exception("connection closed");

                    string queueSig = QueueSig();
                    string titleSig = TitleSig();
                    bool paused = IsPaused();
                    if (queueSig != lastQueueSig || titleSig != lastTitleSig)
                    {
                        state.Send(PlayerStateMessage());
                        lastQueueSig = queueSig;
                        lastTitleSig = titleSig;
                        lastPaused = paused;
                        lastStatusSent = DateTime.UtcNow;
                    }
                    else if (paused != lastPaused)
                    {
                        state.Send(PlayingStatusMessage());
                        lastPaused = paused;
                        lastStatusSent = DateTime.UtcNow;
                    }
                    else if ((DateTime.UtcNow - lastStatusSent).TotalMilliseconds >= HeartbeatMs)
                    {
                        state.Send(PlayingStatusMessage());
                        lastStatusSent = DateTime.UtcNow;
                    }
                }
            }
            finally { state.Close(); }
        }

        private WebSocketConnection Connect(string url, string subprotocol)
        {
            var headers = new Dictionary<string, string>
            {
                { "Authorization", "OAuth " + _token },
                { "Origin", Origin },
                { "Sec-WebSocket-Protocol", subprotocol }
            };
            return WebSocketConnection.Connect(url, headers);
        }

        private string BuildSubprotocol(string ticket, long sessionId)
        {
            var deviceInfo = new Dictionary<string, object>
            {
                { "app_name", AppName },
                { "app_version", AppVersion },
                { "type", 1L }
            };
            var proto = new Dictionary<string, object>
            {
                { "Ynison-Device-Id", _deviceId },
                { "Ynison-Device-Info", Json.Serialize(deviceInfo) }
            };
            if (!string.IsNullOrEmpty(ticket))
            {
                proto["Ynison-Redirect-Ticket"] = ticket;
                proto["Ynison-Session-Id"] = sessionId.ToString();
            }
            return "Bearer, v2, " + PercentEncode(Json.Serialize(proto));
        }

        private static string PercentEncode(string input)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(input ?? "");
            var sb = new StringBuilder(bytes.Length * 3);
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                if ((b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z') || (b >= '0' && b <= '9') ||
                    b == '-' || b == '.' || b == '_' || b == '~')
                    sb.Append((char)b);
                else
                    sb.Append('%').Append(b.ToString("X2"));
            }
            return sb.ToString();
        }

        private static RedirectInfo ParseRedirect(string text)
        {
            Dictionary<string, object> v = Json.ParseObject(text);
            if (v.ContainsKey("error") && v["error"] != null)
                throw new Exception("redirect error: " + v["error"]);
            var info = new RedirectInfo
            {
                Host = Json.GetString(v, "host") ?? "",
                Ticket = Json.GetString(v, "redirect_ticket") ?? "",
                SessionId = Json.GetLong(v, "session_id")
            };
            if (string.IsNullOrEmpty(info.Host) || string.IsNullOrEmpty(info.Ticket))
                throw new Exception("redirect incomplete");
            return info;
        }

        private long VersionNumber()
        {
            long nanos = (long)((DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds * 1000000.0);
            return nanos + Interlocked.Increment(ref _versionCounter);
        }

        private Dictionary<string, object> VersionBlock()
        {
            return new Dictionary<string, object>
            {
                { "device_id", _deviceId },
                { "version", VersionNumber() },
                { "timestamp_ms", NowMs() }
            };
        }

        private static string NewRid()
        {
            return Guid.NewGuid().ToString();
        }

        private static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        private Dictionary<string, object> WithMeta(Dictionary<string, object> payload, string interception)
        {
            payload["rid"] = NewRid();
            payload["player_action_timestamp_ms"] = NowMs();
            payload["activity_interception_type"] = interception;
            return payload;
        }

        private static Dictionary<string, object> BuildPlayableItem(ITrack track)
        {
            string id = track != null ? (track.Id ?? "") : "";
            var yandex = track as YandexTrack;
            string source = yandex != null && !string.IsNullOrEmpty(yandex.Source)
                ? yandex.Source : YandexMusicApi.WaveSource;
            string batchId = yandex != null ? (yandex.BatchId ?? "") : "";
            return new Dictionary<string, object>
            {
                { "album_id_optional", yandex != null ? (yandex.AlbumId ?? "") : "" },
                { "from", source },
                { "playable_id", id },
                { "playable_type", "TRACK" },
                { "title", track != null ? (track.Title ?? "") : "" },
                { "cover_url_optional", yandex != null ? (yandex.CoverUrl ?? "") : "" },
                {
                    "track_info", new Dictionary<string, object>
                    {
                        { "batch_id_optional", string.IsNullOrEmpty(batchId) ? null : batchId },
                        { "track_source_key", 0L }
                    }
                },
                { "navigation_id_optional", null },
                { "playback_action_id_optional", null }
            };
        }

        private static void ComputePlaybackStatus(
            TrackListState state,
            out string currentId,
            out bool hasTrack,
            out long safeDuration,
            out long safeProgress,
            out bool isPaused)
        {
            currentId = state != null && state.CurrentTrack != null ? (state.CurrentTrack.Id ?? "") : "";
            hasTrack = !string.IsNullOrEmpty(currentId);
            isPaused = state != null && (state.Paused || !hasTrack);
            long duration = state != null ? state.DurationMs : 0;
            long progress = state != null ? state.PositionMs : 0;
            safeDuration = hasTrack && duration > 0 ? duration : 0;
            safeProgress = hasTrack && safeDuration > 0 ? Math.Max(0, Math.Min(progress, safeDuration)) : 0;
        }

        private Dictionary<string, object> BuildPlayerState()
        {
            TrackListState state = _session.GetState();
            IList<ITrack> queue = state.Queue;
            int index = state.CurrentIndex;
            string currentId;
            bool hasTrack;
            long safeDuration;
            long safeProgress;
            bool isPaused;
            ComputePlaybackStatus(state, out currentId, out hasTrack, out safeDuration, out safeProgress, out isPaused);

            var playable = new List<object>();
            if (queue != null)
            {
                for (int i = 0; i < queue.Count; i++)
                    playable.Add(BuildPlayableItem(queue[i]));
            }
            int safeIndex = index;
            if (queue == null || queue.Count == 0)
                safeIndex = -1;
            else if (safeIndex < 0 || safeIndex >= queue.Count)
                safeIndex = 0;

            var recommended = new List<object>();
            if (queue != null && safeIndex >= 0 && safeIndex + 1 < queue.Count)
                recommended.Add(BuildPlayableItem(queue[safeIndex + 1]));

            string radioSessionId = _getRadioSessionId != null ? (_getRadioSessionId() ?? "") : "";
            object waveEntity = null;
            if (!string.IsNullOrEmpty(radioSessionId))
            {
                waveEntity = new Dictionary<string, object>
                {
                    { "session_id", radioSessionId },
                    { "seeds", new List<object> { YandexMusicApi.WaveEntityId } }
                };
            }
            var waveQueue = new Dictionary<string, object>
            {
                { "recommended_playable_list", recommended },
                { "live_playable_index", (long)(safeIndex < 0 ? 0 : safeIndex) },
                {
                    "entity_options", new Dictionary<string, object>
                    {
                        {
                            "track_sources", new List<object>
                            {
                                new Dictionary<string, object>
                                {
                                    { "key", 0L },
                                    { "wave_source", new Dictionary<string, object> { { "source_type", "ONLINE_BY_DEFAULT" } } }
                                }
                            }
                        },
                        { "wave_entity_optional", waveEntity }
                    }
                },
                { "navigation_id_optional", null },
                { "playback_action_id_optional", null }
            };

            return new Dictionary<string, object>
            {
                { "status", new Dictionary<string, object>
                    {
                        { "progress_ms", safeProgress.ToString() },
                        { "duration_ms", safeDuration.ToString() },
                        { "paused", isPaused },
                        { "playback_speed", 1.0 },
                        { "version", VersionBlock() }
                    }
                },
                { "player_queue", new Dictionary<string, object>
                    {
                        { "current_playable_index", (long)safeIndex },
                        { "entity_id", YandexMusicApi.WaveEntityId },
                        { "entity_type", YandexMusicApi.WaveEntityType },
                        { "playable_list", playable },
                        { "shuffle_optional", null },
                        { "options", new Dictionary<string, object> { { "repeat_mode", "NONE" } } },
                        { "entity_context", "BASED_ON_ENTITY_BY_DEFAULT" },
                        { "from_optional", YandexMusicApi.WaveSource },
                        { "initial_entity_optional", null },
                        { "adding_options_optional", null },
                        { "queue", new Dictionary<string, object> { { "wave_queue", waveQueue } } },
                        { "version", VersionBlock() }
                    }
                }
            };
        }

        private Dictionary<string, object> BuildDevice()
        {
            float volume = _session.Gain;
            if (volume < 0f) volume = 0f;
            if (volume > 1f) volume = 1f;
            return new Dictionary<string, object>
            {
                { "info", new Dictionary<string, object>
                    {
                        { "device_id", _deviceId },
                        { "title", "BetterRadio" },
                        { "type", "WEB" },
                        { "app_name", AppName },
                        { "app_version", AppVersion }
                    }
                },
                { "capabilities", new Dictionary<string, object>
                    {
                        { "can_be_player", true },
                        { "can_be_remote_controller", false },
                        { "volume_granularity", 20L }
                    }
                },
                { "volume", (double)volume },
                { "volume_info", new Dictionary<string, object>
                    {
                        { "volume", (double)volume },
                        { "version", VersionBlock() }
                    }
                }
            };
        }

        private string FullStateMessage()
        {
            var payload = new Dictionary<string, object>
            {
                { "update_full_state", new Dictionary<string, object>
                    {
                        { "player_state", BuildPlayerState() },
                        { "device", BuildDevice() },
                        { "is_currently_active", true }
                    }
                }
            };
            return Json.Serialize(WithMeta(payload, "INTERCEPT_EAGER"));
        }

        private string PlayerStateMessage()
        {
            var payload = new Dictionary<string, object>
            {
                { "update_player_state", new Dictionary<string, object>
                    {
                        { "player_state", BuildPlayerState() }
                    }
                }
            };
            return Json.Serialize(WithMeta(payload, "DO_NOT_INTERCEPT_BY_DEFAULT"));
        }

        private string PlayingStatusMessage()
        {
            TrackListState state = _session.GetState();
            string currentId;
            bool hasTrack;
            long safeDuration;
            long safeProgress;
            bool isPaused;
            ComputePlaybackStatus(state, out currentId, out hasTrack, out safeDuration, out safeProgress, out isPaused);
            var payload = new Dictionary<string, object>
            {
                { "update_playing_status", new Dictionary<string, object>
                    {
                        { "playing_status", new Dictionary<string, object>
                            {
                                { "progress_ms", safeProgress.ToString() },
                                { "duration_ms", safeDuration.ToString() },
                                { "paused", isPaused },
                                { "playback_speed", 1.0 },
                                { "version", VersionBlock() }
                            }
                        }
                    }
                }
            };
            return Json.Serialize(WithMeta(payload, isPaused ? "DO_NOT_INTERCEPT_BY_DEFAULT" : "INTERCEPT_IF_NO_ONE_ACTIVE"));
        }

        private string QueueSig()
        {
            TrackListState state = _session.GetState();
            IList<ITrack> queue = state.Queue;
            var sb = new StringBuilder();
            string currentId = state.CurrentTrack != null ? (state.CurrentTrack.Id ?? "") : "";
            sb.Append(state.CurrentIndex).Append(':').Append(currentId).Append(':').Append(queue != null ? queue.Count : 0);
            if (queue != null)
            {
                for (int i = 0; i < queue.Count; i++)
                    sb.Append('|').Append(queue[i] != null ? (queue[i].Id ?? "") : "");
            }
            return sb.ToString();
        }

        private string TitleSig()
        {
            TrackListState state = _session.GetState();
            string currentId = state.CurrentTrack != null ? (state.CurrentTrack.Id ?? "") : "";
            return currentId + ":" + state.DurationMs + ":" + state.Paused;
        }

        private bool IsPaused()
        {
            return _session.Paused;
        }

        private void ApplyIncoming(string text, ref bool wasActive, ref string summary)
        {
            Dictionary<string, object> value = Json.ParseObject(text);
            if (value.ContainsKey("error") && value["error"] != null)
                throw new Exception("server error: " + Json.Serialize(value["error"]));

            string activeId = Json.GetString(value, "active_device_id_optional") ?? "";
            // The server omits active_device_id_optional while this device is
            // the active player; only an explicit other device id means passivity.
            bool isActive = string.IsNullOrEmpty(activeId) || activeId == _deviceId;

            List<object> devices = Json.GetArray(value, "devices");
            if (devices != null)
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    var device = devices[i] as Dictionary<string, object>;
                    if (device == null) continue;
                    Dictionary<string, object> info = Json.GetObject(device, "info");
                    if (info == null || Json.GetString(info, "device_id") != _deviceId) continue;
                    Dictionary<string, object> volumeInfo = Json.GetObject(device, "volume_info");
                    double? volume = null;
                    if (volumeInfo != null && volumeInfo.ContainsKey("volume"))
                    {
                        try { volume = Convert.ToDouble(volumeInfo["volume"]); } catch { }
                    }
                    if (!volume.HasValue && device.ContainsKey("volume"))
                    {
                        try { volume = Convert.ToDouble(device["volume"]); } catch { }
                    }
                    if (volume.HasValue)
                    {
                        float v = (float)Math.Max(0.0, Math.Min(1.0, volume.Value));
                        if (Math.Abs(_session.Gain - v) > 0.001f)
                        {
                            try { _session.Gain = v; } catch { }
                        }
                    }
                }
            }

            Dictionary<string, object> playerState = Json.GetObject(value, "player_state");
            if (playerState == null) return;

            if (!isActive && !string.IsNullOrEmpty(activeId) && wasActive)
            {
                if (!_session.Paused)
                {
                    try { _session.Paused = true; } catch { }
                }
            }

            Dictionary<string, object> status = Json.GetObject(playerState, "status");
            if (status != null)
            {
                bool paused = Json.GetBool(status, "paused");
                Dictionary<string, object> statusVersion = Json.GetObject(status, "version");
                string author = statusVersion != null ? (Json.GetString(statusVersion, "device_id") ?? "") : "";
                if (isActive && !string.IsNullOrEmpty(author) && author != _deviceId)
                {
                    if (_session.Paused != paused)
                    {
                        try { _session.Paused = paused; } catch { }
                    }
                }
            }

            if (isActive)
            {
                Dictionary<string, object> queue = Json.GetObject(playerState, "player_queue");
                if (queue != null)
                {
                    Dictionary<string, object> queueVersion = Json.GetObject(queue, "version");
                    string author = queueVersion != null ? (Json.GetString(queueVersion, "device_id") ?? "") : "";
                    int index = Json.GetInt(queue, "current_playable_index");
                    List<object> list = Json.GetArray(queue, "playable_list");
                    ITrack currentTrack = _session.CurrentTrack;
                    string currentIdNow = currentTrack != null ? (currentTrack.Id ?? "") : "";
                    string playableId = "";
                    if (list != null && index >= 0 && index < list.Count)
                    {
                        var item = list[index] as Dictionary<string, object>;
                        if (item != null) playableId = Json.GetString(item, "playable_id") ?? "";
                    }
                    // Ignore echoes of our own queue updates (author == our device id).
                    bool serverQueueDiffers = false;
                    if (list != null && list.Count > 0 && !string.IsNullOrEmpty(currentIdNow))
                    {
                        IList<ITrack> localQueue = _session.Queue;
                        if (localQueue == null || localQueue.Count != list.Count)
                        {
                            serverQueueDiffers = true;
                        }
                        else
                        {
                            if (index != _session.CurrentIndex) serverQueueDiffers = true;
                            for (int i = 0; i < list.Count && !serverQueueDiffers; i++)
                            {
                                var item = list[i] as Dictionary<string, object>;
                                string id = item != null ? (Json.GetString(item, "playable_id") ?? "") : "";
                                ITrack local = localQueue[i];
                                if (id != (local != null ? (local.Id ?? "") : ""))
                                    serverQueueDiffers = true;
                            }
                        }
                    }
                    bool needAdopt = author != _deviceId && list != null &&
                        ((!string.IsNullOrEmpty(playableId) && !string.IsNullOrEmpty(currentIdNow) && playableId != currentIdNow) ||
                         (!string.IsNullOrEmpty(currentIdNow) && serverQueueDiffers && !string.IsNullOrEmpty(author)) ||
                         (string.IsNullOrEmpty(author) && !string.IsNullOrEmpty(playableId) && playableId != currentIdNow));
                    if (needAdopt && _adoptQueue != null)
                    {
                        var tracks = new List<YandexTrack>();
                        int mappedIndex = 0;
                        int sourceIndex = 0;
                        for (int i = 0; i < list.Count; i++)
                        {
                            var item = list[i] as Dictionary<string, object>;
                            if (item == null) continue;
                            string id = Json.GetString(item, "playable_id") ?? "";
                            if (string.IsNullOrEmpty(id)) continue;
                            string batchId = "";
                            Dictionary<string, object> trackInfo = Json.GetObject(item, "track_info");
                            if (trackInfo != null)
                                batchId = Json.GetString(trackInfo, "batch_id_optional") ?? "";
                            tracks.Add(new YandexTrack
                            {
                                Id = id,
                                AlbumId = Json.GetString(item, "album_id_optional") ?? "",
                                Title = Json.GetString(item, "title") ?? "Unknown",
                                Artist = "",
                                DurationMs = 0,
                                CoverUrl = Json.GetString(item, "cover_url_optional") ?? "",
                                BatchId = batchId,
                                Source = Json.GetString(item, "from") ?? YandexMusicApi.WaveSource
                            });
                            if (i == index) mappedIndex = tracks.Count - 1;
                            sourceIndex = i;
                        }
                        if (index > sourceIndex) mappedIndex = tracks.Count - 1;
                        if (tracks.Count > 0)
                        {
                            if (mappedIndex < 0) mappedIndex = 0;
                            if (mappedIndex >= tracks.Count) mappedIndex = tracks.Count - 1;
                            try { _adoptQueue(tracks, mappedIndex); } catch { }
                        }
                    }
                }
            }

            wasActive = isActive;
            if (isActive)
            {
                int idx = _session.CurrentIndex;
                summary = "connected active=yes index=" + idx;
            }
            else
            {
                summary = "connected active=" + activeId;
            }
        }

        private static string MakeDeviceId(string token)
        {
            ulong hash = 0xcbf29ce484222325UL;
            for (int i = 0; i < token.Length; i++)
            {
                hash ^= token[i];
                hash = unchecked(hash * 0x100000001b3UL);
            }
            return (hash & 0x0000ffffffffffffUL).ToString("x12");
        }
    }
}
