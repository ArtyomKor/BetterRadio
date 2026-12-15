using System.Collections.Generic;
using HutongGames.PlayMaker;
using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Runtime orchestrator: periodically scans car radios, picks the nearest
    /// radio tuned to one of our bands, starts/stops the native station engine,
    /// and mirrors playback status into the settings label.
    /// </summary>
    public class RadioController : MonoBehaviour
    {
        public static SettingsKeybind SkipKeybind;

        private const float ScanIntervalSeconds = 5f;
        private const float InfoPollIntervalSeconds = 1f;
        private const float StartRetryDelaySeconds = 5f;
        private const float SpotifyWebStartRetrySeconds = 5f;
        // Небольшая задержка перед остановкой потока: при вращении ручек частота
        // или громкость могут на миг выйти из диапазона/упасть, и без неё станция
        // перезапускается с начала (обрывы и щелчки).
        private const float StopGraceSeconds = 1.2f;

        private Authorization _auth = new Authorization();
        private readonly List<RadioInstance> _radios = new List<RadioInstance>();
        private readonly List<BoomboxRadio> _boomboxes = new List<BoomboxRadio>();
        private readonly List<PortableRadio> _portables = new List<PortableRadio>();
        private readonly NativeRadioOutput _nativeOutput = new NativeRadioOutput();

        private float _nextScanTime = 0f;
        private RadioInstance _activeRadio;
        private string _activeService = "";
        private float _nextStartAttemptTime = 0f;
        private float _stationLostAt = -1f;

        private float _nextInfoPollTime = 0f;
        private string _lastInfoState = "";
        private string _lastTitle = "";
        private string _lastErrorText = "";
        private string _lastUpdateError = "";

        public static void SkipCurrentTrack()
        {
            try
            {
                if (!RustBridge.SkipCurrentTrack())
                    ModConsole.Print("[BetterRadio] Сейчас ничего не играет.");
            }
            catch (System.Exception ex)
            {
                ModConsole.Error("[BetterRadio] Ошибка пропуска трека: " + ex.Message);
            }
        }

        void Start()
        {
            _auth.LoadTokensFromDisk();
        }

        void Update()
        {
            try
            {
                if (SkipKeybind != null && SkipKeybind.GetKeybindDown())
                    SkipCurrentTrack();

                if (Time.time > _nextScanTime)
                {
                    _nextScanTime = Time.time + ScanIntervalSeconds;
                    bool activeRemoved;
                    RadioScanner.Scan(_radios, _activeRadio, out activeRemoved);
                    ScanBoomboxes();
                    ScanPortables();
                    if (activeRemoved) StopActiveStream();
                    _nativeOutput.Refresh();
                }

                UpdateActiveStream();
                PollPlaybackInfo();
                _lastUpdateError = "";
            }
            catch (System.Exception ex)
            {
                string msg = ex.GetType().Name + ": " + ex.Message;
                if (msg != _lastUpdateError)
                {
                    _lastUpdateError = msg;
                    ModConsole.Error("[BetterRadio] Ошибка в Update: " + msg);
                }
            }
        }

        void LateUpdate()
        {
            try
            {
                UpdateBoomboxes();
                UpdatePortables();
                _nativeOutput.Enforce();
            }
            catch { }
        }

        private void ScanBoomboxes()
        {
            var allFsms = PlayMakerFSM.FsmList;
            if (allFsms == null) return;

            for (int i = _boomboxes.Count - 1; i >= 0; i--)
            {
                if (_boomboxes[i] == null || _boomboxes[i].ChangeChannelFsm == null)
                    _boomboxes.RemoveAt(i);
            }

            foreach (var fsm in allFsms)
            {
                if (fsm == null || fsm.gameObject == null) continue;
                if (fsm.gameObject.hideFlags != HideFlags.None) continue;
                if (fsm.FsmName != "ChangeChannel") continue;

                bool tracked = false;
                for (int i = 0; i < _boomboxes.Count; i++)
                {
                    if (_boomboxes[i].ChangeChannelFsm == fsm) { tracked = true; break; }
                }
                if (tracked) continue;

                BoomboxRadio boombox = BoomboxRadio.TryCreate(fsm);
                if (boombox != null) _boomboxes.Add(boombox);
            }
        }

        private void UpdateBoomboxes()
        {
            Transform channels = _nativeOutput.ChannelsTransform;
            for (int i = _boomboxes.Count - 1; i >= 0; i--)
            {
                BoomboxRadio boombox = _boomboxes[i];
                if (boombox == null || boombox.ChangeChannelFsm == null || boombox.Root == null)
                {
                    _boomboxes.RemoveAt(i);
                    continue;
                }
                boombox.Tick(channels);
                if (!string.IsNullOrEmpty(boombox.SelectedService))
                {
                    float volume = boombox.SettingsVolume;
                    if (volume >= 0f) _nativeOutput.SetOutputVolume(volume);
                }
            }
        }

        private void ScanPortables()
        {
            var allFsms = PlayMakerFSM.FsmList;
            if (allFsms == null) return;

            for (int i = _portables.Count - 1; i >= 0; i--)
            {
                if (_portables[i] == null || _portables[i].PowerFsm == null || _portables[i].Root == null)
                    _portables.RemoveAt(i);
            }

            foreach (var fsm in allFsms)
            {
                if (fsm == null || fsm.gameObject == null) continue;
                if (fsm.gameObject.hideFlags != HideFlags.None) continue;
                if (fsm.FsmName != "Knob") continue;
                if (fsm.gameObject.name != "Power") continue;

                bool tracked = false;
                for (int i = 0; i < _portables.Count; i++)
                {
                    if (_portables[i].PowerFsm == fsm) { tracked = true; break; }
                }
                if (tracked) continue;

                PortableRadio portable = PortableRadio.TryCreate(fsm);
                if (portable != null) _portables.Add(portable);
            }
        }

        private void UpdatePortables()
        {
            Transform channels = _nativeOutput.ChannelsTransform;
            for (int i = _portables.Count - 1; i >= 0; i--)
            {
                PortableRadio portable = _portables[i];
                if (portable == null || portable.PowerFsm == null || portable.Root == null)
                {
                    _portables.RemoveAt(i);
                    continue;
                }
                portable.Tick(channels);
                if (!string.IsNullOrEmpty(portable.SelectedService))
                {
                    float volume = portable.SettingsVolume;
                    if (volume >= 0f) _nativeOutput.SetOutputVolume(volume);
                }
            }
        }

        void OnDestroy()
        {
            try { _nativeOutput.EndStream(); } catch { }
            // Останавливаем native-ядро, чтобы оно вернуло громкость WebView2.
            try { RustBridge.StopPlayback(); } catch { }
        }

        private bool HasStationAuth(string service)
        {
            if (service == RadioBands.ServiceSpotify)
            {
                // Plan Z: Spotify работает через официальный веб-плеер в WebView2;
                // доступ есть, когда пользователь вошёл в него (сохранённые cookies).
                try { return RustBridge.IsSpotifyWebLoggedIn(); }
                catch { return false; }
            }
            if (service != RadioBands.ServiceYandex) return false;
            var t = _auth.GetToken(service);
            if (t == null || string.IsNullOrEmpty(t.AccessToken)) return false;
            if (_auth.HasValidToken(service)) return true;
            return !string.IsNullOrEmpty(t.RefreshToken);
        }

        private float _nextSpotifyWebStartTime = 0f;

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

            RadioInstance best = null;
            string bestService = "";
            float bestDist = float.MaxValue;

            Transform channels = _nativeOutput.ChannelsTransform;
            foreach (var radio in _radios)
            {
                if (radio == null || radio.TunerFsm == null || radio.Root == null) continue;
                if (!radio.Root.gameObject.activeInHierarchy) continue;
                if (!radio.IsPoweredOn()) continue;
                // Игра использует один общий узел RADIO/RadioChannels и переносит его
                // к динамику активного приёмника; выключенная/чужая магнитола не должна
                // перехватывать его и играть Яндекс на штатных станциях.
                if (channels != null && !BoomboxRadio.IsUnder(channels, radio.Root)) continue;

                float tune = radio.ReadTune();
                if (tune < 0f) continue;

                if (Mathf.Abs(tune - radio.LastTune) > 0.001f)
                    radio.LastTune = tune;

                float volume = radio.ReadVolume();
                if (volume <= 0.01f) continue;

                float freq = RadioBands.TuneToFrequency(tune);
                string service = RadioBands.GetServiceForFrequency(freq);
                if (string.IsNullOrEmpty(service)) continue;

                // Нет токена/входа на станцию — не трогаем штатный звук игры (помехи остаются)
                if (!HasStationAuth(service))
                {
                    if (service == RadioBands.ServiceSpotify && Time.time >= _nextSpotifyWebStartTime)
                    {
                        _nextSpotifyWebStartTime = Time.time + SpotifyWebStartRetrySeconds;
                        try { RustBridge.EnsureSpotifyWeb(); } catch { }
                    }
                    continue;
                }

                float dist = CameraDistanceSqr(radio);
                if (best == null || dist < bestDist)
                {
                    best = radio;
                    bestService = service;
                    bestDist = dist;
                }
            }

            // Домашний стерео/бумбокс: отдельные станции YANDEX и SPOTIFY.
            BoomboxRadio activeBoombox = null;
            for (int i = 0; i < _boomboxes.Count; i++)
            {
                BoomboxRadio boombox = _boomboxes[i];
                if (boombox == null || string.IsNullOrEmpty(boombox.SelectedService)) continue;
                if (channels != null && !BoomboxRadio.IsUnder(channels, boombox.Root)) continue;
                activeBoombox = boombox;
                break;
            }
            if (activeBoombox != null)
            {
                string service = activeBoombox.SelectedService;
                if (service == RadioBands.ServiceSpotify && !HasStationAuth(service) && Time.time >= _nextSpotifyWebStartTime)
                {
                    _nextSpotifyWebStartTime = Time.time + SpotifyWebStartRetrySeconds;
                    try { RustBridge.EnsureSpotifyWeb(); } catch { }
                }
                if (HasStationAuth(service))
                {
                    best = activeBoombox.Instance;
                    bestService = service;
                    bestDist = 0f;
                }
                else
                {
                    // Нет авторизации — возвращаем штатный канал, чтобы не держать LCD/звук в подмене.
                    activeBoombox.CancelCustomToStandard();
                }
            }

            // Портативное радио: отдельные станции YANDEX и SPOTIFY.
            PortableRadio activePortable = null;
            for (int i = 0; i < _portables.Count; i++)
            {
                PortableRadio portable = _portables[i];
                if (portable == null || string.IsNullOrEmpty(portable.SelectedService)) continue;
                if (!portable.IsPoweredOn) continue;
                if (channels != null && !BoomboxRadio.IsUnder(channels, portable.Root)) continue;
                activePortable = portable;
                break;
            }
            if (activePortable != null)
            {
                string service = activePortable.SelectedService;
                if (service == RadioBands.ServiceSpotify && !HasStationAuth(service) && Time.time >= _nextSpotifyWebStartTime)
                {
                    _nextSpotifyWebStartTime = Time.time + SpotifyWebStartRetrySeconds;
                    try { RustBridge.EnsureSpotifyWeb(); } catch { }
                }
                if (HasStationAuth(service))
                {
                    best = activePortable.Instance;
                    bestService = service;
                    bestDist = 0f;
                }
                else
                {
                    activePortable.CancelCustomToStandard();
                }
            }

            if (best == null)
            {
                if (_activeRadio != null)
                {
                    bool stillOn = !(_activeRadio.IsBoombox || _activeRadio.IsPortable) && _activeRadio.IsPoweredOn();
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

            if (_activeRadio == best && _activeService == bestService)
            {
                // Пока станция выбрана — держим поток выведенным через штатный тракт.
                // Ошибки/буферизация не должны пересоздавать клип и сбрасывать позицию.
                if (!_nativeOutput.IsStreaming) _nativeOutput.BeginStream();
                return;
            }

            if (Time.time < _nextStartAttemptTime) return;

            StopActiveStream();

            if (StartStream(best, bestService))
            {
                _activeRadio = best;
                _activeService = bestService;
                _nativeOutput.BeginStream();
            }
            else
            {
                _nextStartAttemptTime = Time.time + StartRetryDelaySeconds;
            }
        }

        private bool StartStream(RadioInstance radio, string service)
        {
            if (service != RadioBands.ServiceYandex && service != RadioBands.ServiceSpotify)
                return false;

            bool rustStarted = false;

            if (service == RadioBands.ServiceYandex)
            {
                if (!_auth.HasValidToken(service))
                    _auth.LoadTokensFromDisk();

                if (!_auth.HasValidToken(service))
                {
                    string err;
                    if (!_auth.RefreshTokenIfNeeded(service, out err))
                    {
                        ModConsole.Error($"[BetterRadio] Нет валидного токена {service}: {err}");
                        return false;
                    }
                }

                var token = _auth.GetToken(service);
                if (token == null || string.IsNullOrEmpty(token.AccessToken))
                {
                    ModConsole.Error($"[BetterRadio] Нет токена {service}.");
                    return false;
                }

                try { rustStarted = RustBridge.StartYandexStation(token.AccessToken); }
                catch (System.Exception ex)
                {
                    ModConsole.Error($"[BetterRadio] Ошибка запуска ядра: {ex.GetType().Name}: {ex.Message}");
                    return false;
                }
            }
            else
            {
                // Plan Z: Spotify через официальный веб-плеер (WebView2)
                if (!HasStationAuth(service))
                {
                    ModConsole.Print("[BetterRadio] Spotify: войдите в веб-плеер (кнопка в настройках).");
                    return false;
                }
                try { rustStarted = RustBridge.StartSpotifyStation(); }
                catch (System.Exception ex)
                {
                    ModConsole.Error($"[BetterRadio] Ошибка запуска Spotify: {ex.GetType().Name}: {ex.Message}");
                    return false;
                }
            }

            if (!rustStarted)
            {
                ModConsole.Error($"[BetterRadio] Не удалось запустить поток {service}.");
                return false;
            }

            radio.CurrentService = service;
            NowPlayingUi.CurrentTitle = "";
            NowPlayingUi.CurrentArtist = "";
            NowPlayingUi.CurrentStatus = service == RadioBands.ServiceSpotify ? "connecting" : "buffering";
            _lastInfoState = "";
            _lastTitle = "";
            _lastErrorText = "";
            _nextInfoPollTime = 0f;
            NowPlayingUi.SetLabel("Сейчас играет: загрузка...");

            return true;
        }

        private void StopActiveStream()
        {
            _nativeOutput.EndStream();

            if (_activeRadio != null)
                _activeRadio.CurrentService = "";

            try { RustBridge.StopPlayback(); } catch { }

            _activeRadio = null;
            _activeService = "";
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

            string json = RustBridge.GetPlaybackInfo();
            if (string.IsNullOrEmpty(json)) return;

            var d = SimpleJson.ParseObject(json);
            string state = SimpleJson.GetString(d, "state") ?? "";
            string err = SimpleJson.GetString(d, "error");
            string title = SimpleJson.GetString(d, "title") ?? "";
            string artist = SimpleJson.GetString(d, "artist") ?? "";

            NowPlayingUi.CurrentStatus = state;
            NowPlayingUi.CurrentTitle = title;
            NowPlayingUi.CurrentArtist = artist;

            if (state == "error")
            {
                string errText = err ?? "неизвестно";
                if (!string.IsNullOrEmpty(err) && _lastErrorText != errText)
                {
                    ModConsole.Error($"[BetterRadio] Ошибка потока: {err}");
                    _lastErrorText = errText;
                }
                NowPlayingUi.SetLabel("Ошибка потока: " + errText);
                _lastInfoState = "error:" + errText;
            }
            else
            {
                if (state != _lastInfoState || title != _lastTitle)
                {
                    if (state == "playing" && !string.IsNullOrEmpty(title))
                    {
                        NowPlayingUi.SetLabel($"Сейчас играет: {artist} — {title}");
                    }
                    else if (state == "buffering")
                    {
                        NowPlayingUi.SetLabel("Сейчас играет: загрузка...");
                    }
                    else if (state == "connecting")
                    {
                        NowPlayingUi.SetLabel("Сейчас играет: подключение...");
                    }
                }
                _lastInfoState = state;
            }

            _lastTitle = title;
        }
    }
}
