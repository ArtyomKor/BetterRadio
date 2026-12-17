using System;
using System.Collections.Generic;
using BetterRadio.Api;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Shared in-game IMGUI window for all stations (F8). Core renders now
    /// playing, pause/skip/previous controls, queue and play history for
    /// TrackListStation; stations can add their own UI via BuildWindowUi.
    /// </summary>
    internal static class BetterRadioWindow
    {
        private static readonly StationWindowPanel Panel = new StationWindowPanel();
        private static readonly Dictionary<string, Vector2> ScrollPositions =
            new Dictionary<string, Vector2>();
        private const float QueueRowHeight = 28f;
        private static bool _open;
        private static string _selectedStationId = "";
        private static Vector2 _queueScroll;
        private static Vector2 _stationScroll;
        private static float _windowInnerHeight = 656f;
        private static string _unifiedStationId = "";
        private static string _unifiedCurrentKey = "";
        private static bool _unifiedScrollPending = true;
        private static int _unifiedScrollFrames;

        private static Font _font;
        private static bool _stylesReady;
        private static GUIStyle _windowStyle;
        private static GUIStyle _titleStyle;
        private static GUIStyle _headerStyle;
        private static GUIStyle _labelStyle;
        private static GUIStyle _smallStyle;
        private static GUIStyle _fieldStyle;
        private static GUIStyle _buttonStyle;
        private static GUIStyle _smallButtonStyle;
        private static GUIStyle _sidebarButtonStyle;
        private static GUIStyle _rowStyle;
        private static GUIStyle _currentRowStyle;
        private static GUIStyle _closeStyle;
        private static GUIStyle _prevStyle;
        private static GUIStyle _playStyle;
        private static GUIStyle _pauseStyle;
        private static GUIStyle _nextStyle;

        private enum IconKind { Previous, Play, Pause, Next, Close }
        private static readonly Color IconButtonBg = new Color(0.17f, 0.19f, 0.24f, 1f);
        private static readonly Color IconButtonHover = new Color(0.24f, 0.27f, 0.34f, 1f);
        private static readonly Color IconButtonActive = new Color(0.32f, 0.36f, 0.45f, 1f);
        private static readonly Color IconForeground = new Color(0.92f, 0.94f, 0.98f, 1f);

        internal static bool IsOpen { get { return _open; } }

        internal static void Toggle()
        {
            _open = !_open;
            if (_open)
            {
                _unifiedScrollPending = true;
                _unifiedScrollFrames = 0;
                _unifiedStationId = "";
            }
        }

        internal static void Close()
        {
            _open = false;
        }

        internal static void ShowStation(string stationId)
        {
            if (!string.IsNullOrEmpty(stationId)) _selectedStationId = stationId;
            _open = true;
            _unifiedScrollPending = true;
            _unifiedScrollFrames = 0;
            _unifiedStationId = "";
        }

        private static Texture2D MakeTexture(Color color)
        {
            var texture = new Texture2D(1, 1);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }

        private static GUIStyle MakeIconStyle(IconKind kind, int width, int height)
        {
            var style = new GUIStyle(GUI.skin.button);
            style.fixedHeight = height;
            style.alignment = TextAnchor.MiddleCenter;
            style.padding = new RectOffset(0, 0, 0, 0);
            style.margin = new RectOffset(0, 0, 2, 2);
            style.normal.background = MakeIconTexture(kind, IconButtonBg, width, height);
            style.hover.background = MakeIconTexture(kind, IconButtonHover, width, height);
            style.active.background = MakeIconTexture(kind, IconButtonActive, width, height);
            style.normal.textColor = Color.white;
            style.hover.textColor = Color.white;
            style.active.textColor = Color.white;
            return style;
        }

        private static Texture2D MakeIconTexture(IconKind kind, Color background, int width, int height)
        {
            var texture = new Texture2D(width, height);
            float minDim = Mathf.Min(width, height);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float nx = (x + 0.5f - width * 0.5f) / minDim;
                    float ny = (y + 0.5f - height * 0.5f) / minDim;
                    texture.SetPixel(x, y, IsIconPixel(kind, nx, ny) ? IconForeground : background);
                }
            }
            texture.Apply();
            return texture;
        }

        private static bool IsIconPixel(IconKind kind, float nx, float ny)
        {
            float ax = Mathf.Abs(nx);
            float ay = Mathf.Abs(ny);
            switch (kind)
            {
                case IconKind.Close:
                    return ax < 0.23f && ay < 0.23f && Mathf.Abs(ax - ay) < 0.055f;
                case IconKind.Previous:
                    if (nx >= -0.32f && nx <= -0.23f && ay <= 0.24f) return true;
                    return nx >= -0.18f && nx <= 0.30f && ay <= (nx + 0.18f) * 0.5f;
                case IconKind.Next:
                    if (nx >= 0.23f && nx <= 0.32f && ay <= 0.24f) return true;
                    return nx >= -0.30f && nx <= 0.18f && ay <= (0.18f - nx) * 0.5f;
                case IconKind.Play:
                    return nx >= -0.18f && nx <= 0.26f && ay <= (0.26f - nx) * 0.5455f;
                case IconKind.Pause:
                    return ay <= 0.24f &&
                        ((nx >= -0.24f && nx <= -0.08f) || (nx >= 0.08f && nx <= 0.24f));
            }
            return false;
        }

        private static void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;
            try { _font = Font.CreateDynamicFontFromOSFont("Segoe UI", 14); }
            catch { _font = null; }
            if (_font == null)
            {
                try { _font = GUI.skin.label.font; } catch { }
            }

            Texture2D bg = MakeTexture(new Color(0.075f, 0.085f, 0.105f, 0.97f));
            Texture2D field = MakeTexture(new Color(0.13f, 0.145f, 0.18f, 1f));
            Texture2D button = MakeTexture(new Color(0.17f, 0.19f, 0.24f, 1f));
            Texture2D buttonHover = MakeTexture(new Color(0.24f, 0.27f, 0.34f, 1f));
            Texture2D buttonActive = MakeTexture(new Color(0.32f, 0.36f, 0.45f, 1f));
            Texture2D sidebar = MakeTexture(new Color(0.095f, 0.11f, 0.135f, 1f));
            Texture2D row = MakeTexture(new Color(0.11f, 0.125f, 0.155f, 1f));
            Texture2D currentRow = MakeTexture(new Color(0.20f, 0.33f, 0.48f, 1f));

            _windowStyle = new GUIStyle(GUI.skin.box);
            _windowStyle.normal.background = bg;
            _windowStyle.border = new RectOffset(0, 0, 0, 0);
            _windowStyle.padding = new RectOffset(0, 0, 0, 0);

            _titleStyle = new GUIStyle(GUI.skin.label);
            _titleStyle.font = _font;
            _titleStyle.fontSize = 22;
            _titleStyle.fontStyle = FontStyle.Bold;
            _titleStyle.alignment = TextAnchor.MiddleLeft;
            _titleStyle.normal.textColor = Color.white;

            _headerStyle = new GUIStyle(GUI.skin.label);
            _headerStyle.font = _font;
            _headerStyle.fontSize = 15;
            _headerStyle.fontStyle = FontStyle.Bold;
            _headerStyle.normal.textColor = Color.white;

            _labelStyle = new GUIStyle(GUI.skin.label);
            _labelStyle.font = _font;
            _labelStyle.fontSize = 13;
            _labelStyle.wordWrap = true;
            _labelStyle.normal.textColor = new Color(0.88f, 0.91f, 0.95f, 1f);

            _smallStyle = new GUIStyle(GUI.skin.label);
            _smallStyle.font = _font;
            _smallStyle.fontSize = 11;
            _smallStyle.normal.textColor = new Color(0.65f, 0.69f, 0.76f, 1f);

            _fieldStyle = new GUIStyle(GUI.skin.textField);
            _fieldStyle.font = _font;
            _fieldStyle.fontSize = 14;
            _fieldStyle.fixedHeight = 28;
            _fieldStyle.normal.background = field;
            _fieldStyle.focused.background = buttonHover;
            _fieldStyle.normal.textColor = Color.white;
            _fieldStyle.focused.textColor = Color.white;
            _fieldStyle.padding = new RectOffset(8, 8, 4, 4);

            _buttonStyle = new GUIStyle(GUI.skin.button);
            _buttonStyle.font = _font;
            _buttonStyle.fontSize = 13;
            _buttonStyle.fixedHeight = 28;
            _buttonStyle.normal.background = button;
            _buttonStyle.hover.background = buttonHover;
            _buttonStyle.active.background = buttonActive;
            _buttonStyle.normal.textColor = Color.white;
            _buttonStyle.hover.textColor = Color.white;
            _buttonStyle.active.textColor = Color.white;
            _buttonStyle.alignment = TextAnchor.MiddleCenter;
            _buttonStyle.margin = new RectOffset(0, 0, 2, 2);

            _smallButtonStyle = new GUIStyle(_buttonStyle);
            _smallButtonStyle.fontSize = 12;
            _smallButtonStyle.padding = new RectOffset(2, 2, 2, 2);

            _sidebarButtonStyle = new GUIStyle(GUI.skin.button);
            _sidebarButtonStyle.font = _font;
            _sidebarButtonStyle.fontSize = 13;
            _sidebarButtonStyle.fixedHeight = 30;
            _sidebarButtonStyle.alignment = TextAnchor.MiddleLeft;
            _sidebarButtonStyle.clipping = TextClipping.Clip;
            _sidebarButtonStyle.normal.background = sidebar;
            _sidebarButtonStyle.hover.background = buttonHover;
            _sidebarButtonStyle.active.background = buttonActive;
            _sidebarButtonStyle.normal.textColor = new Color(0.88f, 0.91f, 0.95f, 1f);
            _sidebarButtonStyle.hover.textColor = Color.white;
            _sidebarButtonStyle.active.textColor = Color.white;
            _sidebarButtonStyle.padding = new RectOffset(8, 8, 2, 2);
            _sidebarButtonStyle.margin = new RectOffset(0, 0, 1, 1);

            _rowStyle = new GUIStyle(GUI.skin.button);
            _rowStyle.font = _font;
            _rowStyle.fontSize = 13;
            _rowStyle.fixedHeight = 26;
            _rowStyle.alignment = TextAnchor.MiddleLeft;
            _rowStyle.clipping = TextClipping.Clip;
            _rowStyle.normal.background = row;
            _rowStyle.hover.background = buttonHover;
            _rowStyle.active.background = buttonActive;
            _rowStyle.normal.textColor = new Color(0.88f, 0.91f, 0.95f, 1f);
            _rowStyle.hover.textColor = Color.white;
            _rowStyle.active.textColor = Color.white;
            _rowStyle.padding = new RectOffset(8, 8, 2, 2);
            _rowStyle.margin = new RectOffset(0, 0, 0, 0);

            _currentRowStyle = new GUIStyle(_rowStyle);
            _currentRowStyle.normal.background = currentRow;
            _currentRowStyle.hover.background = row;
            _currentRowStyle.fontStyle = FontStyle.Bold;
            _currentRowStyle.normal.textColor = Color.white;

            _closeStyle = MakeIconStyle(IconKind.Close, 30, 26);
            _prevStyle = MakeIconStyle(IconKind.Previous, 42, 28);
            _playStyle = MakeIconStyle(IconKind.Play, 42, 28);
            _pauseStyle = MakeIconStyle(IconKind.Pause, 42, 28);
            _nextStyle = MakeIconStyle(IconKind.Next, 42, 28);
        }

        internal static void Draw()
        {
            if (!_open) return;
            EnsureStyles();
            try
            {
                float scale = Mathf.Max(1f, Screen.height / 1080f);
                Matrix4x4 oldMatrix = GUI.matrix;
                GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
                try
                {
                    float vw = Screen.width / scale;
                    float vh = Screen.height / scale;
                    float w = Mathf.Min(940f, vw - 40f);
                    float h = Mathf.Min(680f, vh - 40f);
                    _windowInnerHeight = h - 24f;
                    float x = (vw - w) * 0.5f;
                    float y = (vh - h) * 0.5f;
                    GUI.Box(new Rect(x, y, w, h), "", _windowStyle);
                    GUILayout.BeginArea(new Rect(x + 14f, y + 12f, w - 28f, h - 24f));
                    DrawContent();
                    GUILayout.EndArea();
                }
                finally
                {
                    GUI.matrix = oldMatrix;
                }
            }
            catch
            {
            }
        }

        private static void DrawContent()
        {
            bool ru = Localization.IsRussian;
            GUILayout.BeginHorizontal();
            GUILayout.Label(ru ? "BetterRadio" : "BetterRadio", _titleStyle, GUILayout.Height(32));
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("", _closeStyle, GUILayout.Width(30), GUILayout.Height(26)))
            {
                Close();
                return;
            }
            GUILayout.EndHorizontal();

            DrawNowPlayingBlock(ru);
            GUILayout.Space(6f);

            List<RadioStation> allStations = StationRegistry.GetAll();
            var stations = new List<RadioStation>(allStations.Count);
            for (int i = 0; i < allStations.Count; i++)
            {
                if (IsShownInWindow(allStations[i])) stations.Add(allStations[i]);
            }
            RadioStation selected = FindSelectedStation(stations);
            if (selected == null && stations.Count > 0)
            {
                selected = stations[0];
                _selectedStationId = GetStationId(selected);
            }

            GUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));
            GUILayout.BeginVertical(GUILayout.Width(190));
            _stationScroll = GUILayout.BeginScrollView(
                _stationScroll, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            for (int i = 0; i < stations.Count; i++)
            {
                RadioStation station = stations[i];
                string id = GetStationId(station);
                string name = GetStationName(station);
                bool isSelected = id == _selectedStationId;
                GUIStyle style = isSelected ? _currentRowStyle : _sidebarButtonStyle;
                if (GUILayout.Button(name, style, GUILayout.Height(30)))
                {
                    _selectedStationId = id;
                    selected = station;
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.Space(10f);
            GUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (selected == null)
            {
                GUILayout.Label(ru ? "Нет зарегистрированных станций." : "No stations registered.", _labelStyle);
            }
            else
            {
                DrawStationContent(selected, ru);
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            GUILayout.Space(2f);
            GUILayout.Label(
                ru ? "F8 — открыть/закрыть окно BetterRadio." : "F8 toggles the BetterRadio window.",
                _smallStyle);
        }

        private static void DrawNowPlayingBlock(bool ru)
        {
            RadioStation active = RadioController.GetActiveStationInternal();
            string state = "idle";
            string title = "";
            string artist = "";
            string error = "";
            bool paused = false;
            long positionMs = 0;
            long durationMs = 0;
            PlaybackStatus info = PlaybackStatus.ReadActive();
            if (info != null)
            {
                state = info.State ?? "idle";
                title = info.Title ?? "";
                artist = info.Artist ?? "";
                error = info.Error ?? "";
                paused = info.Paused;
            }

            TrackListStation activeList = active as TrackListStation;
            TrackListSession session = activeList != null ? activeList.Session : null;
            TrackListState sessionState = null;
            if (session != null)
            {
                try { sessionState = session.GetState(); } catch { }
            }
            if (sessionState != null)
            {
                paused = sessionState.Paused;
                positionMs = sessionState.PositionMs;
                durationMs = sessionState.DurationMs;
                if (sessionState.CurrentTrack != null)
                {
                    string t = sessionState.CurrentTrack.Title ?? "";
                    if (!string.IsNullOrEmpty(t))
                    {
                        title = t;
                        artist = sessionState.CurrentTrack.Artist ?? "";
                    }
                }
            }

            GUILayout.BeginVertical(GUI.skin.box);
            string now = ru ? "Сейчас играет: " : "Now playing: ";
            if (active != null)
            {
                now += GetStationName(active);
                if (!string.IsNullOrEmpty(title))
                    now += " — " + title;
                if (!string.IsNullOrEmpty(artist))
                    now += " (" + artist + ")";
            }
            else
            {
                now += ru ? "нет активной станции" : "no active station";
            }
            GUILayout.Label(now, _labelStyle);
            if (!string.IsNullOrEmpty(error))
                GUILayout.Label((ru ? "Ошибка: " : "Error: ") + error, _smallStyle);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("", _prevStyle, GUILayout.Width(42), GUILayout.Height(28)))
            {
                if (session != null)
                {
                    try
                    {
                        if (session.CurrentIndex > 0)
                        {
                            session.PlayIndex(session.CurrentIndex - 1, 0);
                        }
                        else
                        {
                            IList<ITrack> history = session.History;
                            if (history != null && history.Count >= 2)
                                session.PlayTrack(history[history.Count - 2], 0);
                        }
                    }
                    catch { }
                }
            }
            if (GUILayout.Button("", paused ? _playStyle : _pauseStyle,
                GUILayout.Width(42), GUILayout.Height(28)))
            {
                if (session != null)
                {
                    try { session.Paused = !session.Paused; } catch { }
                }
                else
                {
                    try { RustBridge.SetStationPaused(!paused); } catch { }
                }
            }
            if (GUILayout.Button("", _nextStyle, GUILayout.Width(42), GUILayout.Height(28)))
                RadioController.SkipCurrentTrack();
            GUILayout.FlexibleSpace();
            if (sessionState != null)
            {
                GUILayout.Label(
                    FormatTime(positionMs) + " / " + FormatTime(durationMs) + " · " + state,
                    _smallStyle);
            }
            else if (active != null)
            {
                GUILayout.Label(state, _smallStyle);
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }

        private sealed class QueueEntry
        {
            public ITrack Track;
            public int QueueIndex;
            public bool IsCurrent;
        }

        private static void DrawStationContent(RadioStation station, bool ru)
        {
            GUILayout.Label(GetStationName(station), _headerStyle);
            GUILayout.Label(GetStationDescription(station), _smallStyle);
            GUILayout.Space(4f);

            TrackListStation listStation = station as TrackListStation;
            TrackListSession session = listStation != null ? listStation.Session : null;
            if (session != null)
            {
                DrawQueueAndHistory(station, session, ru);
            }
            else
            {
                RadioStation active = RadioController.GetActiveStationInternal();
                string message = ReferenceEquals(active, station)
                    ? (ru ? "У этой станции нет очереди треков." : "This station has no track queue.")
                    : (ru ? "Станция не активна. Настройте радио на неё, чтобы управлять воспроизведением."
                          : "Station is not active. Tune the radio to it to control playback.");
                GUILayout.Label(message, _smallStyle);
            }

            GUILayout.Space(4f);
            DrawPanelSeparator();
            station.BuildWindowUi(Panel);
        }

        private static float ComputeQueueHeight(RadioStation station)
        {
            float available = _windowInnerHeight - 225f;
            if (available < 240f) available = 240f;
            if (station != null && station.HasCustomWindowContent)
                return Mathf.Max(180f, available * 0.5f);
            return available;
        }

        private static void DrawQueueAndHistory(RadioStation station, TrackListSession session, bool ru)
        {
            TrackListState state = null;
            IList<ITrack> history = null;
            try
            {
                state = session.GetState();
                history = session.History;
            }
            catch { }
            if (state == null) return;

            float queueHeight = ComputeQueueHeight(station);
            DrawUnifiedQueue(GetStationId(station), session, state, history, ru, queueHeight);
        }

        private static void DrawUnifiedQueue(
            string stationId,
            TrackListSession session,
            TrackListState state,
            IList<ITrack> history,
            bool ru,
            float queueHeight)
        {
            List<QueueEntry> entries = BuildUnifiedEntries(state, history);
            int currentVisual = -1;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].IsCurrent) { currentVisual = i; break; }
            }

            if (_unifiedStationId != stationId)
            {
                _unifiedStationId = stationId;
                _unifiedScrollPending = true;
                _unifiedScrollFrames = 0;
            }
            string currentId = state.CurrentTrack != null ? (state.CurrentTrack.Id ?? "") : "";
            string currentKey = currentVisual.ToString() + ":" + currentId;
            if (currentKey != _unifiedCurrentKey)
            {
                _unifiedCurrentKey = currentKey;
                _unifiedScrollPending = true;
            }
            if (_unifiedScrollPending)
            {
                _unifiedScrollPending = false;
                _unifiedScrollFrames = 6;
            }
            if (_unifiedScrollFrames > 0 && currentVisual >= 0)
            {
                float target = currentVisual * QueueRowHeight - (queueHeight - QueueRowHeight) * 0.35f;
                if (target < 0f) target = 0f;
                _queueScroll.x = 0f;
                _queueScroll.y = target;
                _unifiedScrollFrames--;
            }

            _queueScroll = GUILayout.BeginScrollView(
                _queueScroll, GUILayout.ExpandWidth(true), GUILayout.Height(queueHeight));
            if (entries.Count == 0)
            {
                GUILayout.Label(ru ? "Очередь пуста." : "Queue is empty.", _smallStyle);
            }
            else
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    QueueEntry entry = entries[i];
                    bool isCurrent = entry.IsCurrent;
                    string label = (isCurrent ? "▶ " : "") +
                        (i + 1).ToString() + ". " + TrackLabel(entry.Track);
                    if (GUILayout.Button(label, isCurrent ? _currentRowStyle : _rowStyle,
                        GUILayout.ExpandWidth(true), GUILayout.Height(QueueRowHeight)))
                    {
                        try
                        {
                            if (entry.QueueIndex >= 0)
                                session.PlayIndex(entry.QueueIndex, 0);
                            else
                                session.PlayTrack(entry.Track, 0);
                        }
                        catch { }
                        break;
                    }
                }
            }
            GUILayout.EndScrollView();
        }

        private static List<QueueEntry> BuildUnifiedEntries(TrackListState state, IList<ITrack> history)
        {
            var entries = new List<QueueEntry>();
            IList<ITrack> queue = state != null ? state.Queue : null;

            // Keep one chronological list (history + current + upcoming). The
            // engine queue normally retains played tracks already; only add
            // history entries that are no longer present there.
            if (history != null)
            {
                for (int i = 0; i < history.Count; i++)
                {
                    ITrack track = history[i];
                    if (track == null) continue;
                    bool present = false;
                    if (queue != null)
                    {
                        for (int j = 0; j < queue.Count; j++)
                        {
                            if (SameTrack(queue[j], track)) { present = true; break; }
                        }
                    }
                    if (present) continue;
                    for (int j = 0; j < entries.Count; j++)
                    {
                        if (SameTrack(entries[j].Track, track)) { present = true; break; }
                    }
                    if (present) continue;
                    entries.Add(new QueueEntry { Track = track, QueueIndex = -1 });
                }
            }

            if (queue != null)
            {
                for (int i = 0; i < queue.Count; i++)
                {
                    ITrack track = queue[i];
                    if (track == null) continue;
                    bool isCurrent = i == state.CurrentIndex;
                    entries.Add(new QueueEntry
                    {
                        Track = track,
                        QueueIndex = i,
                        IsCurrent = isCurrent
                    });
                }
            }

            bool anyCurrent = false;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].IsCurrent) { anyCurrent = true; break; }
            }
            if (!anyCurrent && state.CurrentTrack != null)
            {
                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    if (SameTrack(entries[i].Track, state.CurrentTrack))
                    {
                        entries[i].IsCurrent = true;
                        break;
                    }
                }
            }
            return entries;
        }

        private static bool SameTrack(ITrack a, ITrack b)
        {
            if (a == null || b == null) return false;
            if (ReferenceEquals(a, b)) return true;
            string id = a.Id ?? "";
            return id.Length > 0 && id == (b.Id ?? "");
        }

        private static string TrackLabel(ITrack track)
        {
            string title = track.Title ?? track.Id ?? "?";
            if (!string.IsNullOrEmpty(track.Artist)) title += " — " + track.Artist;
            return title;
        }

        private static bool IsShownInWindow(RadioStation station)
        {
            if (station == null) return false;
            try { return station.ShowInWindow; }
            catch { return true; }
        }

        private static RadioStation FindSelectedStation(List<RadioStation> stations)
        {
            if (stations == null) return null;
            if (string.IsNullOrEmpty(_selectedStationId))
            {
                RadioStation active = RadioController.GetActiveStationInternal();
                if (active != null)
                {
                    _selectedStationId = GetStationId(active);
                }
            }
            for (int i = 0; i < stations.Count; i++)
            {
                if (GetStationId(stations[i]) == _selectedStationId)
                    return stations[i];
            }
            return null;
        }

        private static string GetStationId(RadioStation station)
        {
            if (station == null) return "";
            try
            {
                StationDescriptor descriptor = station.Descriptor;
                return descriptor != null ? (descriptor.Id ?? "") : "";
            }
            catch { return ""; }
        }

        private static string GetStationName(RadioStation station)
        {
            if (station == null) return "";
            try
            {
                StationDescriptor descriptor = station.Descriptor;
                return descriptor != null ? (descriptor.ShortName ?? descriptor.Name ?? descriptor.Id) : station.GetType().Name;
            }
            catch { return station.GetType().Name; }
        }

        private static string GetStationDescription(RadioStation station)
        {
            if (station == null) return "";
            try
            {
                StationDescriptor descriptor = station.Descriptor;
                return descriptor != null ? (descriptor.Name ?? "") : "";
            }
            catch { return ""; }
        }

        // ---- StationWindowPanel drawing helpers ----

        internal static void DrawPanelHeader(string title)
        {
            GUILayout.Space(4f);
            GUILayout.Label(title ?? "", _headerStyle);
        }

        internal static void DrawPanelText(string text)
        {
            GUILayout.Label(text ?? "", _labelStyle);
        }

        internal static void DrawPanelSeparator()
        {
            GUILayout.Space(4f);
        }

        internal static void DrawPanelSpace(float pixels)
        {
            GUILayout.Space(pixels);
        }

        internal static bool DrawPanelButton(string text, Action onClick, bool small, float width)
        {
            bool clicked;
            if (small)
            {
                clicked = GUILayout.Button(text ?? "", _smallButtonStyle,
                    GUILayout.Width(width), GUILayout.Height(26));
            }
            else
            {
                clicked = GUILayout.Button(text ?? "", _buttonStyle, GUILayout.Height(28));
            }
            if (clicked && onClick != null)
            {
                try { onClick(); } catch { }
            }
            return clicked;
        }

        internal static string DrawPanelTextField(string value, int maxLength, Action<string> onChanged)
        {
            string newValue = GUILayout.TextField(
                value ?? "", _fieldStyle, GUILayout.ExpandWidth(true), GUILayout.Height(28));
            if (maxLength > 0 && newValue != null && newValue.Length > maxLength)
                newValue = newValue.Substring(0, maxLength);
            if (onChanged != null && newValue != value)
            {
                try { onChanged(newValue); } catch { }
            }
            return newValue;
        }

        internal static bool DrawPanelToggle(string text, bool value, Action<bool> onChanged)
        {
            bool newValue = GUILayout.Toggle(value, " " + (text ?? ""), _labelStyle);
            if (newValue != value && onChanged != null)
            {
                try { onChanged(newValue); } catch { }
            }
            return newValue;
        }

        internal static void DrawPanelBeginHorizontal()
        {
            GUILayout.BeginHorizontal();
        }

        internal static void DrawPanelEndHorizontal()
        {
            GUILayout.EndHorizontal();
        }

        internal static void DrawPanelFlexibleSpace()
        {
            GUILayout.FlexibleSpace();
        }

        internal static void DrawPanelBeginScrollView(string key)
        {
            if (string.IsNullOrEmpty(key)) key = "default";
            Vector2 pos;
            if (!ScrollPositions.TryGetValue(key, out pos)) pos = Vector2.zero;
            pos = GUILayout.BeginScrollView(pos, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            ScrollPositions[key] = pos;
        }

        internal static void DrawPanelEndScrollView()
        {
            GUILayout.EndScrollView();
        }

        private static string FormatTime(long ms)
        {
            if (ms < 0) ms = 0;
            long totalSeconds = ms / 1000;
            long minutes = totalSeconds / 60;
            long seconds = totalSeconds % 60;
            return minutes.ToString("00") + ":" + seconds.ToString("00");
        }
    }
}
