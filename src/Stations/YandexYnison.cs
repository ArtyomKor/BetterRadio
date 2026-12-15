using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>Playback state shared by the Yandex station and Ynison client.</summary>
    internal sealed class YandexSharedState
    {
        private readonly object _sync = new object();
        public List<YandexTrack> Queue = new List<YandexTrack>();
        public int CurrentIndex = -1;
        public string CurrentId = "";
        public long DurationMs;
        public bool Paused;
        public long ProgressBaseMs;
        public DateTime ProgressAnchor = DateTime.MinValue;
        public float Volume = 1f;
        public bool RestartRequested;
        public bool HasCurrent { get { return !string.IsNullOrEmpty(CurrentId); } }

        public long ProgressMsLocked()
        {
            long extra = 0;
            if (!Paused && ProgressAnchor != DateTime.MinValue)
                extra = (long)(DateTime.UtcNow - ProgressAnchor).TotalMilliseconds;
            if (extra < 0) extra = 0;
            return ProgressBaseMs + extra;
        }

        public void SetPaused(bool paused)
        {
            lock (_sync)
            {
                long now = ProgressMsLocked();
                ProgressBaseMs = now;
                Paused = paused;
                ProgressAnchor = paused ? DateTime.MinValue : DateTime.UtcNow;
            }
        }

        public void BeginTrack(int index, YandexTrack track)
        {
            lock (_sync)
            {
                CurrentIndex = index;
                CurrentId = track != null ? track.Id : "";
                DurationMs = track != null ? track.DurationMs : 0;
                ProgressBaseMs = 0;
                ProgressAnchor = DateTime.UtcNow;
                Paused = false;
            }
        }

        public void ClearCurrent()
        {
            lock (_sync)
            {
                CurrentId = "";
                DurationMs = 0;
                ProgressBaseMs = 0;
                ProgressAnchor = DateTime.MinValue;
            }
        }

        public void FreezeProgress()
        {
            lock (_sync)
            {
                ProgressBaseMs = ProgressMsLocked();
                ProgressAnchor = DateTime.MinValue;
            }
        }

        public void SetTrackFromNative(string trackId)
        {
            lock (_sync)
            {
                if (CurrentId == trackId) return;
                for (int i = 0; i < Queue.Count; i++)
                {
                    if (Queue[i].Id == trackId)
                    {
                        CurrentIndex = i;
                        CurrentId = trackId;
                        DurationMs = Queue[i].DurationMs;
                        ProgressBaseMs = Math.Max(0, Queue[i].StartOffsetMs);
                        ProgressAnchor = DateTime.UtcNow;
                        return;
                    }
                }
            }
        }

        public bool AdoptQueue(List<YandexTrack> tracks, int index, out bool restart)
        {
            restart = false;
            lock (_sync)
            {
                bool same = Queue.Count == tracks.Count;
                if (same)
                {
                    for (int i = 0; i < tracks.Count; i++)
                    {
                        if (Queue[i].Id != tracks[i].Id) { same = false; break; }
                    }
                }
                string newId = index >= 0 && index < tracks.Count ? tracks[index].Id : "";
                if (!same || CurrentIndex != index)
                {
                    Queue = tracks;
                    CurrentIndex = index;
                    CurrentId = "";
                    DurationMs = 0;
                    ProgressBaseMs = 0;
                    ProgressAnchor = DateTime.MinValue;
                    RestartRequested = true;
                    restart = true;
                    return true;
                }
                if (!string.IsNullOrEmpty(newId) && !string.IsNullOrEmpty(CurrentId) && CurrentId != newId)
                {
                    CurrentId = "";
                    DurationMs = 0;
                    ProgressBaseMs = 0;
                    ProgressAnchor = DateTime.MinValue;
                    RestartRequested = true;
                    restart = true;
                    return true;
                }
                return false;
            }
        }

        public void SyncFromNative(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            Dictionary<string, object> data = Json.ParseObject(json);
            string state = Json.GetString(data, "state") ?? "";
            string id = Json.GetString(data, "track_id");
            if (state == "playing" && !string.IsNullOrEmpty(id))
                SetTrackFromNative(id);
            else if (state == "idle" || state == "error")
            {
                lock (_sync)
                {
                    if (CurrentId != "") { CurrentId = ""; DurationMs = 0; }
                }
            }
            else if (state == "buffering")
            {
                lock (_sync)
                {
                    if (CurrentId != "") { CurrentId = ""; DurationMs = 0; }
                }
            }
        }
    }

    /// <summary>C# port of BetterRadio's Ynison remote-control client over the public WebSocket API.</summary>
    internal sealed class YandexYnisonClient
    {
        private const string RedirectUrl = "wss://ynison.music.yandex.ru/redirector.YnisonRedirectService/GetRedirectToYnison";
        private const string StatePath = "/ynison_state.YnisonStateService/PutYnisonState";
        private const string Origin = "https://music.yandex.ru";
        private const string AppName = "BetterRadio";
        private const string AppVersion = "2.0.1";
        private const long HeartbeatMs = 3000;

        private readonly object _sync = new object();
        private readonly string _token;
        private readonly string _deviceId;
        private readonly YandexSharedState _shared;
        private volatile bool _stopped;
        private Thread _thread;
        private string _status = "";
        private long _versionCounter = 1;

        public YandexYnisonClient(string token, YandexSharedState shared)
        {
            _token = token;
            _shared = shared;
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
            public int KeepAliveSeconds = 30;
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
                // Wait briefly for the Yandex rotor to fill the queue: the server
                // rejects full_state with an empty playable list / index -1.
                DateTime queueDeadline = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < queueDeadline && !_stopped)
                {
                    bool ready;
                    lock (_shared) ready = _shared.Queue.Count > 0;
                    if (ready) break;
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

                    if (_shared.RestartRequested && _shared.CurrentIndex >= 0)
                    {
                        // Station Tick performs the actual URL-queue restart.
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
            Dictionary<string, object> keep = Json.GetObject(v, "keep_alive_params");
            if (keep != null)
            {
                long secs = Json.GetLong(keep, "keep_alive_time_seconds");
                if (secs > 0) info.KeepAliveSeconds = (int)Math.Max(5, Math.Min(60, secs));
            }
            return info;
        }

        private string VersionString()
        {
            long nanos = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks * 100L;
            long seq = Interlocked.Increment(ref _versionCounter);
            return (nanos + seq).ToString();
        }

        private Dictionary<string, object> VersionBlock()
        {
            return new Dictionary<string, object>
            {
                { "device_id", _deviceId },
                { "version", VersionString() },
                { "timestamp_ms", "0" }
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
            payload["player_action_timestamp_ms"] = NowMs().ToString();
            payload["activity_interception_type"] = interception;
            return payload;
        }

        private Dictionary<string, object> BuildPlayerState()
        {
            List<YandexTrack> queue;
            int index;
            string currentId;
            long duration;
            long progress;
            bool paused;
            float volume;
            lock (_shared)
            {
                queue = new List<YandexTrack>(_shared.Queue);
                index = _shared.CurrentIndex;
                currentId = _shared.CurrentId;
                duration = _shared.DurationMs;
                progress = _shared.ProgressMsLocked();
                paused = _shared.Paused;
                volume = _shared.Volume;
            }
            var playable = new List<object>();
            for (int i = 0; i < queue.Count; i++)
            {
                playable.Add(new Dictionary<string, object>
                {
                    { "playable_id", queue[i].Id },
                    { "playable_type", "TRACK" },
                    { "from", "" },
                    { "title", queue[i].Title ?? "" },
                    { "cover_url_optional", "" }
                });
            }
            bool hasTrack = !string.IsNullOrEmpty(currentId);
            int safeIndex = index;
            if (queue.Count > 0 && (safeIndex < 0 || safeIndex >= queue.Count)) safeIndex = 0;
            long safeDuration = hasTrack && duration > 0 ? duration : 0;
            long safeProgress = hasTrack && safeDuration > 0 ? Math.Max(0, Math.Min(progress, safeDuration)) : 0;
            return new Dictionary<string, object>
            {
                { "status", new Dictionary<string, object>
                    {
                        { "progress_ms", safeProgress.ToString() },
                        { "duration_ms", safeDuration.ToString() },
                        { "paused", paused || !hasTrack },
                        { "playback_speed", 1.0 },
                        { "version", VersionBlock() }
                    }
                },
                { "player_queue", new Dictionary<string, object>
                    {
                        { "current_playable_index", (long)safeIndex },
                        { "entity_id", "" },
                        { "entity_type", "VARIOUS" },
                        { "playable_list", playable },
                        { "options", new Dictionary<string, object> { { "repeat_mode", "NONE" } } },
                        { "entity_context", "BASED_ON_ENTITY_BY_DEFAULT" },
                        { "version", VersionBlock() },
                        { "from_optional", "" }
                    }
                }
            };
        }

        private Dictionary<string, object> BuildDevice()
        {
            float volume;
            lock (_shared) { volume = _shared.Volume; }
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
                        { "volume_granularity", 100L }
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
            long progress, duration;
            bool paused;
            string currentId;
            lock (_shared)
            {
                currentId = _shared.CurrentId;
                duration = _shared.DurationMs;
                progress = _shared.ProgressMsLocked();
                paused = _shared.Paused;
            }
            bool hasTrack = !string.IsNullOrEmpty(currentId);
            bool isPaused = paused || !hasTrack;
            long safeDuration = hasTrack && duration > 0 ? duration : 0;
            long safeProgress = hasTrack && safeDuration > 0 ? Math.Max(0, Math.Min(progress, safeDuration)) : 0;
            var payload = new Dictionary<string, object>
            {
                { "update_playing_status", new Dictionary<string, object>
                    {
                        { "playing_status", new Dictionary<string, object>
                            {
                                { "progress_ms", safeProgress.ToString() },
                                { "duration_ms", safeDuration.ToString() },
                                { "paused", isPaused },
                                { "playback_speed", 1.0 }
                            }
                        }
                    }
                }
            };
            return Json.Serialize(WithMeta(payload, isPaused ? "DO_NOT_INTERCEPT_BY_DEFAULT" : "INTERCEPT_IF_NO_ONE_ACTIVE"));
        }

        private string QueueSig()
        {
            lock (_shared)
            {
                var sb = new StringBuilder();
                sb.Append(_shared.CurrentIndex).Append(':').Append(_shared.CurrentId).Append(':').Append(_shared.Queue.Count);
                for (int i = 0; i < _shared.Queue.Count; i++) sb.Append('|').Append(_shared.Queue[i].Id);
                return sb.ToString();
            }
        }

        private string TitleSig()
        {
            lock (_shared)
            {
                return _shared.CurrentId + ":" + _shared.DurationMs + ":" + _shared.ProgressBaseMs + ":" + _shared.Paused;
            }
        }

        private bool IsPaused()
        {
            lock (_shared) return _shared.Paused;
        }

        private void ApplyIncoming(string text, ref bool wasActive, ref string summary)
        {
            Dictionary<string, object> value = Json.ParseObject(text);
            if (value.ContainsKey("error") && value["error"] != null)
                throw new Exception("server error: " + Json.Serialize(value["error"]));

            string activeId = Json.GetString(value, "active_device_id_optional") ?? "";
            bool isActive = activeId == _deviceId;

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
                        bool changed = false;
                        lock (_shared)
                        {
                            if (Math.Abs(_shared.Volume - v) > 0.001f)
                            {
                                _shared.Volume = v;
                                changed = true;
                            }
                        }
                        if (changed)
                        {
                            try { RustBridge.SetStationGain(v); } catch { }
                        }
                    }
                }
            }

            Dictionary<string, object> playerState = Json.GetObject(value, "player_state");
            if (playerState == null) return;

            if (!isActive && !string.IsNullOrEmpty(activeId) && wasActive)
            {
                bool shouldPause;
                lock (_shared) shouldPause = !_shared.Paused;
                if (shouldPause)
                {
                    _shared.SetPaused(true);
                    try { RustBridge.SetStationPaused(true); } catch { }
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
                    bool currentPaused;
                    lock (_shared) currentPaused = _shared.Paused;
                    if (currentPaused != paused)
                    {
                        _shared.SetPaused(paused);
                        try { RustBridge.SetStationPaused(paused); } catch { }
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
                    string currentIdNow;
                    lock (_shared) currentIdNow = _shared.CurrentId;
                    string playableId = "";
                    if (list != null && index >= 0 && index < list.Count)
                    {
                        var item = list[index] as Dictionary<string, object>;
                        if (item != null) playableId = Json.GetString(item, "playable_id") ?? "";
                    }
                    // Ignore echoes of our own queue updates (author == our device id).
                    bool needAdopt = author != _deviceId &&
                        ((!string.IsNullOrEmpty(playableId) && !string.IsNullOrEmpty(currentIdNow) && playableId != currentIdNow) ||
                         (string.IsNullOrEmpty(author) && !string.IsNullOrEmpty(playableId) && playableId != currentIdNow));
                    if (needAdopt && list != null)
                    {
                        var tracks = new List<YandexTrack>();
                        for (int i = 0; i < list.Count; i++)
                        {
                            var item = list[i] as Dictionary<string, object>;
                            if (item == null) continue;
                            object idObj;
                            if (!item.TryGetValue("playable_id", out idObj) || idObj == null) continue;
                            string id = idObj.ToString();
                            if (string.IsNullOrEmpty(id)) continue;
                            tracks.Add(new YandexTrack
                            {
                                Id = id,
                                Title = Json.GetString(item, "title") ?? "Unknown",
                                Artist = "",
                                DurationMs = 0
                            });
                        }
                        bool restart;
                        if (_shared.AdoptQueue(tracks, index, out restart) && restart)
                        {
                            try { RustBridge.SkipStation(); } catch { }
                        }
                    }
                }
            }

            wasActive = isActive;
            if (isActive)
            {
                int idx;
                lock (_shared) idx = _shared.CurrentIndex;
                summary = "connected active=yes index=" + idx;
            }
            else if (string.IsNullOrEmpty(activeId))
                summary = "connected active=none";
            else
                summary = "connected active=" + activeId;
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
