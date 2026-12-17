using System;
using System.Collections.Generic;
using BetterRadio.Api;
using HutongGames.PlayMaker;
using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Runtime orchestrator: periodically scans car radios, home stereos and
    /// portable radios, resolves the selected registered station module,
    /// starts/stops it and mirrors playback status into the settings label.
    /// </summary>
    public class RadioController : MonoBehaviour
    {
        public static SettingsKeybind SkipKeybind;

        private const float ScanIntervalSeconds = 5f;
        private const float InfoPollIntervalSeconds = 1f;
        private const float StartRetryDelaySeconds = 5f;
        // Small delay before stopping the stream: while turning knobs the
        // frequency or volume can briefly leave the valid range; without it
        // the station restarts from the beginning (dropouts and clicks).
        private const float StopGraceSeconds = 1.2f;

        private static RadioController _instance;

        private readonly List<RadioInstance> _radios = new List<RadioInstance>();
        private readonly List<BoomboxRadio> _boomboxes = new List<BoomboxRadio>();
        private readonly List<PortableRadio> _portables = new List<PortableRadio>();
        private readonly List<CdPlayerRadio> _cdPlayers = new List<CdPlayerRadio>();
        private readonly NativeRadioOutput _nativeOutput = new NativeRadioOutput();

        private float _nextScanTime = 0f;
        private RadioInstance _activeRadio;
        private RadioStation _activeStation;
        private string _activeStationId = "";
        private float _nextStartAttemptTime = 0f;
        private float _stationLostAt = -1f;

        private float _nextInfoPollTime = 0f;
        private string _lastInfoState = "";
        private string _lastTitle = "";
        private string _lastErrorText = "";
        private string _lastUpdateError = "";
        private string _lastAvailabilityError = "";
        private int _fullscreenRefreshStage;
        private float _fullscreenRefreshTime;
        private bool _fullscreenRefreshOriginal;
        private float _lastFullscreenRefresh = -10f;
        private bool _stationsWarmedUp;
        private float _nextWarmupCheck;
        private bool _webviewFullscreenRefreshed;
        private bool _quitting;
        private readonly Dictionary<string, string> _tickErrors = new Dictionary<string, string>();

        public static string ActiveStationId
        {
            get
            {
                RadioController instance = _instance;
                return instance != null ? instance._activeStationId : "";
            }
        }

        internal static RadioStation GetActiveStationInternal()
        {
            RadioController instance = _instance;
            return instance != null ? instance._activeStation : null;
        }

        public static void SkipCurrentTrack()
        {
            try
            {
                RadioController instance = _instance;
                RadioStation station = instance != null ? instance._activeStation : null;
                bool skipped = false;
                if (station != null)
                {
                    try
                    {
                        skipped = station.Skip();
                    }
                    catch (Exception ex)
                    {
                        ModConsole.Error("[BetterRadio] " + Localization.Format("skip_error", ex.Message));
                        return;
                    }
                }
                else
                {
                    skipped = RustBridge.SkipCurrentTrack();
                }
                if (!skipped)
                    ModConsole.Print("[BetterRadio] " + Localization.Get("nothing_playing"));
            }
            catch (Exception ex)
            {
                ModConsole.Error("[BetterRadio] " + Localization.Format("skip_error", ex.Message));
            }
        }

        void Awake()
        {
            _instance = this;
        }

        void Start()
        {
            try
            {
                bool webPreloaded = SpotifyStation.HasSavedWebLogin() || RustBridge.IsSpotifyWebCheckDone();
                if (webPreloaded)
                {
                    _webviewFullscreenRefreshed = true;
                    RequestFullscreenRefresh(0.8f);
                }
            }
            catch { }
        }

        public void RequestFullscreenRefresh(float delaySeconds)
        {
            if (_fullscreenRefreshStage != 0) return;
            if (Time.time < _lastFullscreenRefresh + 3f) return;
            _fullscreenRefreshStage = 1;
            _fullscreenRefreshTime = Time.time + Mathf.Max(0f, delaySeconds);
        }

        private void UpdateFullscreenRefresh()
        {
            if (_fullscreenRefreshStage == 0) return;
            if (Time.time < _fullscreenRefreshTime) return;
            if (_fullscreenRefreshStage == 1)
            {
                _fullscreenRefreshOriginal = Screen.fullScreen;
                try { Screen.fullScreen = !_fullscreenRefreshOriginal; } catch { }
                _fullscreenRefreshStage = 2;
                _fullscreenRefreshTime = Time.time + 0.25f;
                return;
            }
            try { Screen.fullScreen = _fullscreenRefreshOriginal; } catch { }
            _fullscreenRefreshStage = 0;
            _lastFullscreenRefresh = Time.time;
        }

        void Update()
        {
            try
            {
                if (SkipKeybind != null && SkipKeybind.GetKeybindDown())
                    SkipCurrentTrack();
                UpdateFullscreenRefresh();

                if (Time.time > _nextScanTime)
                {
                    _nextScanTime = Time.time + ScanIntervalSeconds;
                    bool activeRemoved;
                    RadioScanner.Scan(_radios, _activeRadio, out activeRemoved);
                    ScanBoomboxes();
                    ScanPortables();
                    ScanCdPlayers();
                    if (activeRemoved) StopActiveStream();
                    _nativeOutput.Refresh();
                }

                TryWarmUpStations();
                UpdateActiveStream();
                TickStations();
                PollPlaybackInfo();
                _lastUpdateError = "";
            }
            catch (Exception ex)
            {
                string msg = ex.GetType().Name + ": " + ex.Message;
                if (msg != _lastUpdateError)
                {
                    _lastUpdateError = msg;
                    ModConsole.Error("[BetterRadio] " + Localization.Format("update_error", msg));
                }
            }
        }

        void LateUpdate()
        {
            try
            {
                UpdateBoomboxes();
                UpdatePortables();
                UpdateCdPlayers();
                _nativeOutput.Enforce();
            }
            catch { }
        }

        /// <summary>
        /// Once the gameplay world is loaded (gameplay radio objects appear),
        /// let station modules prefetch the beginnings of their first tracks.
        /// </summary>
        private void TryWarmUpStations()
        {
            if (_stationsWarmedUp || Time.time < _nextWarmupCheck) return;
            _nextWarmupCheck = Time.time + 1f;
            if (_radios.Count == 0 && _boomboxes.Count == 0 && _portables.Count == 0 &&
                _cdPlayers.Count == 0) return;
            _stationsWarmedUp = true;

            List<RadioStation> stations = StationRegistry.GetAll();
            for (int i = 0; i < stations.Count; i++)
            {
                RadioStation station = stations[i];
                if (station == null) continue;
                try
                {
                    station.WarmUp();
                }
                catch (Exception ex)
                {
                    string id = "";
                    StationDescriptor descriptor = GetDescriptor(station);
                    if (descriptor != null) id = descriptor.Id;
                    ModConsole.Error("[BetterRadio] " + Localization.Format(
                        "station_warmup_error", id, ex.GetType().Name + ": " + ex.Message));
                }
            }
        }

        private void TickStations()
        {
            List<RadioStation> stations = StationRegistry.GetAll();
            for (int i = 0; i < stations.Count; i++)
            {
                RadioStation station = stations[i];
                if (station == null) continue;
                StationDescriptor descriptor = GetDescriptor(station);
                string id = descriptor != null && !string.IsNullOrEmpty(descriptor.Id)
                    ? descriptor.Id
                    : station.GetType().Name;
                try
                {
                    station.Tick();
                    if (_tickErrors.ContainsKey(id)) _tickErrors.Remove(id);
                }
                catch (Exception ex)
                {
                    string msg = station.GetType().Name + ": " + ex.Message;
                    string previous;
                    if (!_tickErrors.TryGetValue(id, out previous) || previous != msg)
                    {
                        _tickErrors[id] = msg;
                        ModConsole.Error("[BetterRadio] " + Localization.Format("station_tick_error", id, msg));
                    }
                }
            }
        }

        private static void ScanChannelCycleRadios<T>(
            List<T> list,
            string fsmName,
            string objectName,
            Converter<T, PlayMakerFSM> getFsm,
            Converter<T, bool> isAlive,
            Converter<PlayMakerFSM, T> create) where T : class
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                T item = list[i];
                if (item == null || getFsm(item) == null || (isAlive != null && !isAlive(item)))
                    list.RemoveAt(i);
            }

            var allFsms = PlayMakerFSM.FsmList;
            if (allFsms == null) return;

            foreach (var fsm in allFsms)
            {
                if (fsm == null || fsm.gameObject == null) continue;
                if (fsm.gameObject.hideFlags != HideFlags.None) continue;
                if (fsm.FsmName != fsmName) continue;
                if (!string.IsNullOrEmpty(objectName) && fsm.gameObject.name != objectName) continue;

                bool tracked = false;
                for (int i = 0; i < list.Count; i++)
                {
                    T item = list[i];
                    if (item != null && ReferenceEquals(getFsm(item), fsm)) { tracked = true; break; }
                }
                if (tracked) continue;

                T created = create(fsm);
                if (created != null) list.Add(created);
            }
        }

        private void ScanBoomboxes()
        {
            ScanChannelCycleRadios(_boomboxes, "ChangeChannel", null,
                delegate(BoomboxRadio r) { return r.ChangeChannelFsm; },
                null,
                delegate(PlayMakerFSM fsm) { return BoomboxRadio.TryCreate(fsm); });
        }

        private void UpdateBoomboxes()
        {
            Transform channels = _nativeOutput.ChannelsTransform;
            IList<RadioStation> cycle = _boomboxes.Count > 0
                ? StationRegistry.GetChannelStations(true)
                : new RadioStation[0];
            for (int i = _boomboxes.Count - 1; i >= 0; i--)
            {
                BoomboxRadio boombox = _boomboxes[i];
                if (boombox == null || boombox.ChangeChannelFsm == null || boombox.Root == null)
                {
                    _boomboxes.RemoveAt(i);
                    continue;
                }
                boombox.Tick(channels, cycle);
                if (ReferenceEquals(boombox.Instance, _activeRadio) &&
                    !string.IsNullOrEmpty(boombox.SelectedStationId))
                {
                    float volume = boombox.SettingsVolume;
                    if (volume >= 0f) _nativeOutput.SetOutputVolume(volume);
                    float bass = boombox.SettingsBass;
                    if (bass >= 0f) _nativeOutput.SetBassCutoff(bass);
                }
            }
        }

        private void ScanPortables()
        {
            ScanChannelCycleRadios(_portables, "Knob", "Power",
                delegate(PortableRadio r) { return r.PowerFsm; },
                delegate(PortableRadio r) { return r.Root != null; },
                delegate(PlayMakerFSM fsm) { return PortableRadio.TryCreate(fsm); });
        }

        private void UpdatePortables()
        {
            Transform channels = _nativeOutput.ChannelsTransform;
            IList<RadioStation> cycle = _portables.Count > 0
                ? StationRegistry.GetChannelStations(false)
                : new RadioStation[0];
            for (int i = _portables.Count - 1; i >= 0; i--)
            {
                PortableRadio portable = _portables[i];
                if (portable == null || portable.PowerFsm == null || portable.Root == null)
                {
                    _portables.RemoveAt(i);
                    continue;
                }
                portable.Tick(channels, cycle);
                if (ReferenceEquals(portable.Instance, _activeRadio) &&
                    !string.IsNullOrEmpty(portable.SelectedStationId))
                {
                    float volume = portable.SettingsVolume;
                    if (volume >= 0f) _nativeOutput.SetOutputVolume(volume);
                }
            }
        }

        private void ScanCdPlayers()
        {
            ScanChannelCycleRadios(_cdPlayers, "ChangeChannel", null,
                delegate(CdPlayerRadio r) { return r.ChangeChannelFsm; },
                delegate(CdPlayerRadio r) { return r.Root != null; },
                delegate(PlayMakerFSM fsm) { return CdPlayerRadio.TryCreate(fsm); });
        }

        private void UpdateCdPlayers()
        {
            Transform channels = _nativeOutput.ChannelsTransform;
            IList<RadioStation> cycle = _cdPlayers.Count > 0
                ? StationRegistry.GetChannelStations(true)
                : new RadioStation[0];
            for (int i = _cdPlayers.Count - 1; i >= 0; i--)
            {
                CdPlayerRadio cd = _cdPlayers[i];
                if (cd == null || cd.ChangeChannelFsm == null || cd.Root == null)
                {
                    _cdPlayers.RemoveAt(i);
                    continue;
                }
                cd.Tick(channels, cycle);
                if (ReferenceEquals(cd.Instance, _activeRadio) &&
                    !string.IsNullOrEmpty(cd.SelectedStationId))
                {
                    float volume = cd.SettingsVolume;
                    if (volume >= 0f) _nativeOutput.SetOutputVolume(volume);
                }
            }
        }

        void OnApplicationQuit()
        {
            _quitting = true;
            try { StationRegistry.NotifyApplicationQuit(); } catch { }
        }

        void OnDestroy()
        {
            if (_instance == this) _instance = null;
            // During application quit Unity is already tearing down audio and
            // the process is about to exit; touching native/audio here can hang
            // shutdown. Normal scene changes still stop the stream.
            if (_quitting) return;
            try { StopActiveStream(); } catch { }
            try { RustBridge.StopPlayback(); } catch { }
        }

        private static StationDescriptor GetDescriptor(RadioStation station)
        {
            if (station == null) return null;
            try { return station.Descriptor; }
            catch { return null; }
        }

        private StationAvailability GetStationAvailability(RadioStation station)
        {
            StationDescriptor descriptor = GetDescriptor(station);
            string id = descriptor != null ? descriptor.Id : "";
            try
            {
                StationAvailability availability = station.GetAvailability();
                _lastAvailabilityError = "";
                if (availability == StationAvailability.Available || availability == StationAvailability.Pending)
                    return availability;
                return StationAvailability.Unavailable;
            }
            catch (Exception ex)
            {
                string msg = station.GetType().Name + ": " + ex.Message;
                if (msg != _lastAvailabilityError)
                {
                    _lastAvailabilityError = msg;
                    ModConsole.Error("[BetterRadio] " + Localization.Format("station_availability_error", id, msg));
                }
                return StationAvailability.Unavailable;
            }
        }

        /// <summary>
        /// Resolves the station selected in a home stereo / portable radio cycle.
        /// Unavailable stations are skipped; if nothing remains the radio returns
        /// to the vanilla station cycle. Pending stations stay selected.
        /// </summary>
        private RadioStation ResolveSelectedStation(IChannelCycleRadio radio, out StationAvailability availability)
        {
            availability = StationAvailability.Unavailable;
            for (int guard = 0; guard < 256; guard++)
            {
                string id = radio.SelectedStationId;
                if (string.IsNullOrEmpty(id)) return null;
                RadioStation station = StationRegistry.FindById(id);
                StationDescriptor descriptor = GetDescriptor(station);
                if (station == null || descriptor == null)
                {
                    radio.CancelCustomToStandard();
                    return null;
                }
                StationAvailability state = GetStationAvailability(station);
                if (state == StationAvailability.Unavailable)
                {
                    if (!radio.SkipCustomStation())
                    {
                        radio.CancelCustomToStandard();
                        return null;
                    }
                    continue;
                }
                availability = state;
                return station;
            }
            radio.CancelCustomToStandard();
            return null;
        }

        private static float CameraDistanceSqr(RadioInstance radio)
        {
            Camera cam = Camera.main;
            if (cam == null || radio.Root == null) return 0f;
            return (radio.Root.position - cam.transform.position).sqrMagnitude;
        }

        private void UpdateActiveStream()
        {
            if (_activeRadio != null && _activeRadio.Root == null)
                StopActiveStream();
            if (_activeStation != null && !ReferenceEquals(StationRegistry.FindById(_activeStationId), _activeStation))
                StopActiveStream();

            RadioInstance best = null;
            RadioStation bestStation = null;
            string bestStationId = "";
            float bestDist = float.MaxValue;

            Transform channels = _nativeOutput.ChannelsTransform;
            foreach (var radio in _radios)
            {
                if (radio == null || radio.TunerFsm == null || radio.Root == null) continue;
                if (!radio.Root.gameObject.activeInHierarchy) continue;
                if (!radio.IsPoweredOn()) continue;
                // The game uses one shared RADIO/RadioChannels node and moves it
                // to the active radio's speaker; a powered-off/other radio must
                // not hijack it and play our station on vanilla channels.
                if (channels != null && !BoomboxRadio.IsUnder(channels, radio.Root)) continue;

                float tune = radio.ReadTune();
                if (tune < 0f) continue;

                if (Mathf.Abs(tune - radio.LastTune) > 0.001f)
                    radio.LastTune = tune;

                float volume = radio.ReadVolume();
                if (volume <= 0.01f) continue;

                float freq = RadioBands.TuneToFrequency(tune);
                RadioStation station = StationRegistry.FindCarStation(freq);
                StationDescriptor descriptor = GetDescriptor(station);
                if (station == null || descriptor == null) continue;

                // No login/availability: leave the vanilla static/interference alone.
                if (GetStationAvailability(station) != StationAvailability.Available) continue;

                float dist = CameraDistanceSqr(radio);
                if (best == null || dist < bestDist)
                {
                    best = radio;
                    bestStation = station;
                    bestStationId = descriptor.Id;
                    bestDist = dist;
                }
            }

            // Home stereo / boombox: all stations registered for home stereo cycle.
            BoomboxRadio activeBoombox = null;
            for (int i = 0; i < _boomboxes.Count; i++)
            {
                BoomboxRadio boombox = _boomboxes[i];
                if (boombox == null || string.IsNullOrEmpty(boombox.SelectedStationId)) continue;
                if (channels != null && !BoomboxRadio.IsUnder(channels, boombox.Root)) continue;
                activeBoombox = boombox;
                break;
            }
            if (activeBoombox != null)
            {
                StationAvailability availability;
                RadioStation station = ResolveSelectedStation(activeBoombox, out availability);
                StationDescriptor descriptor = GetDescriptor(station);
                if (station != null && descriptor != null && availability == StationAvailability.Available)
                {
                    best = activeBoombox.Instance;
                    bestStation = station;
                    bestStationId = descriptor.Id;
                    bestDist = 0f;
                }
            }

            // Portable radio: all stations registered for portable cycle.
            PortableRadio activePortable = null;
            for (int i = 0; i < _portables.Count; i++)
            {
                PortableRadio portable = _portables[i];
                if (portable == null || string.IsNullOrEmpty(portable.SelectedStationId)) continue;
                if (!portable.IsPoweredOn) continue;
                if (channels != null && !BoomboxRadio.IsUnder(channels, portable.Root)) continue;
                activePortable = portable;
                break;
            }
            if (activePortable != null)
            {
                StationAvailability availability;
                RadioStation station = ResolveSelectedStation(activePortable, out availability);
                StationDescriptor descriptor = GetDescriptor(station);
                if (station != null && descriptor != null && availability == StationAvailability.Available)
                {
                    best = activePortable.Instance;
                    bestStation = station;
                    bestStationId = descriptor.Id;
                    bestDist = 0f;
                }
            }

            // In-car CD player: stations are cycled like on the home stereo,
            // sharing RADIO/RadioChannels with the active car.
            CdPlayerRadio activeCdPlayer = null;
            for (int i = 0; i < _cdPlayers.Count; i++)
            {
                CdPlayerRadio cd = _cdPlayers[i];
                if (cd == null || string.IsNullOrEmpty(cd.SelectedStationId)) continue;
                if (channels != null && (cd.Instance == null || cd.Instance.Root == null ||
                    !BoomboxRadio.IsUnder(channels, cd.Instance.Root))) continue;
                activeCdPlayer = cd;
                break;
            }
            if (activeCdPlayer != null)
            {
                StationAvailability availability;
                RadioStation station = ResolveSelectedStation(activeCdPlayer, out availability);
                StationDescriptor descriptor = GetDescriptor(station);
                if (station != null && descriptor != null && availability == StationAvailability.Available)
                {
                    best = activeCdPlayer.Instance;
                    bestStation = station;
                    bestStationId = descriptor.Id;
                    bestDist = 0f;
                }
            }

            if (best == null)
            {
                if (_activeRadio != null)
                {
                    bool stillOn = !(_activeRadio.IsBoombox || _activeRadio.IsPortable || _activeRadio.IsCdPlayer) &&
                        _activeRadio.IsPoweredOn();
                    if (stillOn && channels != null && !BoomboxRadio.IsUnder(channels, _activeRadio.Root))
                        stillOn = false;
                    if (!stillOn)
                    {
                        StopActiveStream();
                        return;
                    }
                    if (_stationLostAt < 0f) _stationLostAt = Time.time;
                    if (Time.time - _stationLostAt >= StopGraceSeconds)
                        StopActiveStream();
                    else if (!_nativeOutput.IsStreaming)
                        _nativeOutput.BeginStream();
                }
                else
                {
                    _nativeOutput.EndStream();
                }
                return;
            }
            _stationLostAt = -1f;

            if (_activeRadio == best
                && _activeStationId == bestStationId
                && ReferenceEquals(_activeStation, bestStation))
            {
                // While the station stays selected keep routing audio through the
                // native path; errors/buffering must not recreate the clip.
                if (!_nativeOutput.IsStreaming) _nativeOutput.BeginStream();
                ApplyCarOutputVolume(best);
                return;
            }

            if (Time.time < _nextStartAttemptTime) return;

            StopActiveStream();

            if (StartStream(best, bestStation))
            {
                _activeRadio = best;
                _activeStation = bestStation;
                _activeStationId = bestStationId;
                _nativeOutput.BeginStream();
                ApplyCarOutputVolume(best);
            }
            else
            {
                _nextStartAttemptTime = Time.time + StartRetryDelaySeconds;
            }
        }

        private void ApplyCarOutputVolume(RadioInstance radio)
        {
            if (radio == null || radio.IsBoombox || radio.IsPortable || radio.IsCdPlayer) return;
            try { _nativeOutput.SetOutputVolume(radio.ReadVolume()); } catch { }
        }

        private bool StartStream(RadioInstance radio, RadioStation station)
        {
            StationDescriptor descriptor = GetDescriptor(station);
            if (station == null || descriptor == null || string.IsNullOrEmpty(descriptor.Id))
                return false;
            string id = descriptor.Id;

            StationContext context = new StationContext(id);
            bool started = false;
            string failure = null;
            try
            {
                station.BindContext(context);
                started = station.Start(context);
            }
            catch (Exception ex)
            {
                failure = ex.GetType().Name + ": " + ex.Message;
                started = false;
            }

            if (!started)
            {
                if (failure != null)
                    ModConsole.Error("[BetterRadio] " + Localization.Format("station_start_failed", id) + " " + failure);
                else
                    ModConsole.Error("[BetterRadio] " + Localization.Format("station_start_failed", id));
                try { station.Stop(); } catch { }
                try { station.UnbindContext(); } catch { }
                try { RustBridge.StopPlayback(); } catch { }
                return false;
            }

            radio.CurrentService = id;
            if (id == RadioBands.ServiceSpotify && !_webviewFullscreenRefreshed)
            {
                // Refresh the fullscreen state only once after WebView2 has been
                // opened; toggling it on every Spotify start makes the game jerk.
                _webviewFullscreenRefreshed = true;
                RequestFullscreenRefresh(0.8f);
            }
            NowPlayingUi.CurrentTitle = "";
            NowPlayingUi.CurrentArtist = "";
            NowPlayingUi.CurrentStatus = "buffering";
            _lastInfoState = "";
            _lastTitle = "";
            _lastErrorText = "";
            _nextInfoPollTime = 0f;
            NowPlayingUi.SetLabel(Localization.Get("now_playing_loading"));

            return true;
        }

        private void StopActiveStream()
        {
            _nativeOutput.EndStream();

            if (_activeRadio != null)
                _activeRadio.CurrentService = "";

            RadioStation station = _activeStation;
            if (station != null)
            {
                try
                {
                    station.Stop();
                }
                catch (Exception ex)
                {
                    ModConsole.Error("[BetterRadio] " + Localization.Format("station_stop_error", _activeStationId, ex.Message));
                }
                try { station.UnbindContext(); } catch { }
            }

            try { RustBridge.StopPlayback(); } catch { }

            _activeRadio = null;
            _activeStation = null;
            _activeStationId = "";
            _stationLostAt = -1f;
            _lastInfoState = "";
            _lastTitle = "";
            _lastErrorText = "";
            NowPlayingUi.Reset();
        }

        private void PollPlaybackInfo()
        {
            if (_activeRadio == null) return;
            if (Time.time < _nextInfoPollTime) return;
            _nextInfoPollTime = Time.time + InfoPollIntervalSeconds;

            PlaybackStatus info = PlaybackStatus.ReadActive();
            if (info == null) return;
            string state = info.State ?? "";
            string err = info.Error;
            string title = info.Title ?? "";
            string artist = info.Artist ?? "";

            NowPlayingUi.CurrentStatus = state;
            NowPlayingUi.CurrentTitle = title;
            NowPlayingUi.CurrentArtist = artist;

            if (state == "error")
            {
                string errText = string.IsNullOrEmpty(err) ? Localization.Get("unknown_error") : err;
                if (!string.IsNullOrEmpty(err) && _lastErrorText != errText)
                {
                    ModConsole.Error("[BetterRadio] " + Localization.Format("stream_error", errText));
                    _lastErrorText = errText;
                }
                NowPlayingUi.SetLabel(Localization.Format("stream_error", errText));
                _lastInfoState = "error:" + errText;
            }
            else
            {
                if (state != _lastInfoState || title != _lastTitle)
                {
                    if (state == "playing" && !string.IsNullOrEmpty(title))
                    {
                        NowPlayingUi.SetLabel(Localization.Format("now_playing_record", artist, title));
                    }
                    else if (state == "buffering")
                    {
                        NowPlayingUi.SetLabel(Localization.Get("now_playing_loading"));
                    }
                    else if (state == "connecting")
                    {
                        NowPlayingUi.SetLabel(Localization.Get("now_playing_connecting"));
                    }
                }
                _lastInfoState = state;
            }

            _lastTitle = title;
        }
    }
}
