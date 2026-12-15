using System.Collections.Generic;
using HutongGames.PlayMaker;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Домашний стерео/бумбокс ("Stereos") использует общий узел RADIO/RadioChannels,
    /// но не имеет ручки частоты: каналы переключаются кнопкой (FSM ChangeChannel).
    /// Мод добавляет в цикл каналов отдельные станции YANDEX и SPOTIFY и не трогает
    /// штатные станции: при замыкании цикла FSM замораживается на стандартном
    /// канале, LCD показывает нашу станцию, а при выходе из неё стандартный канал
    /// возвращается на место.
    /// </summary>
    public class BoomboxRadio
    {
        private const string DisplayYandex = "YANDEX";
        private const string DisplaySpotify = "SPOTIFY";

        public PlayMakerFSM ChangeChannelFsm;
        public PlayMakerFSM ChangeTrackFsm;
        public PlayMakerFSM SettingsFsm;
        public TextMesh Display;
        public Transform Root;
        public RadioInstance Instance;

        private readonly HashSet<string> _seenStations = new HashSet<string>();
        private string _lastStation = "";
        private string _savedStation = "";
        private bool _customActive;
        private int _customIndex; // 0 = нет, 1 = Yandex, 2 = Spotify
        private bool _frozen;
        private readonly List<PlayMakerFSM> _pausedFsms = new List<PlayMakerFSM>();
        private PlayMakerFSM _radioChannelsFsm;

        public string SelectedService
        {
            get
            {
                if (!_customActive) return "";
                if (_customIndex == 1) return RadioBands.ServiceYandex;
                if (_customIndex == 2) return RadioBands.ServiceSpotify;
                return "";
            }
        }

        /// <summary>Текущая громкость ручки домашней системы (0..1), -1 если не найдена.</summary>
        public float SettingsVolume
        {
            get
            {
                if (SettingsFsm == null) return -1f;
                var v = SettingsFsm.FsmVariables.GetFsmFloat("Volume");
                return v != null ? v.Value : -1f;
            }
        }

        public static BoomboxRadio TryCreate(PlayMakerFSM changeChannel)
        {
            if (changeChannel == null || changeChannel.FsmName != "ChangeChannel") return null;

            Transform stereoRoot = null;
            Transform t = changeChannel.transform;
            while (t != null)
            {
                if (t.name == "Stereos")
                {
                    stereoRoot = t;
                    break;
                }
                t = t.parent;
            }
            if (stereoRoot == null) return null;

            PlayMakerFSM changeTrack = null;
            PlayMakerFSM settings = null;
            PlayMakerFSM[] fsms = stereoRoot.GetComponentsInChildren<PlayMakerFSM>(true);
            if (fsms != null)
            {
                for (int i = 0; i < fsms.Length; i++)
                {
                    PlayMakerFSM fsm = fsms[i];
                    if (fsm == null) continue;
                    if (fsm.gameObject == changeChannel.gameObject && fsm.FsmName == "ChangeTrack")
                        changeTrack = fsm;
                    else if (fsm.FsmName == "Settings")
                        settings = fsm;
                }
            }

            TextMesh display = FindDisplay(stereoRoot);
            if (display == null) return null;

            return new BoomboxRadio
            {
                ChangeChannelFsm = changeChannel,
                ChangeTrackFsm = changeTrack,
                SettingsFsm = settings,
                Display = display,
                Root = stereoRoot,
                Instance = new RadioInstance
                {
                    Root = stereoRoot,
                    IsBoombox = true
                }
            };
        }

        private static TextMesh FindDisplay(Transform root)
        {
            TextMesh[] texts = root.GetComponentsInChildren<TextMesh>(true);
            if (texts == null) return null;
            TextMesh fallback = null;
            for (int i = 0; i < texts.Length; i++)
            {
                TextMesh text = texts[i];
                if (text == null) continue;
                Transform t = text.transform;
                if (t.parent != null && t.parent.name == "Screen" && t.gameObject.name == "LCD")
                    return text;
                if (fallback == null && t.gameObject.name == "LCD") fallback = text;
            }
            return fallback;
        }

        private bool IsRadioModeOn()
        {
            if (ChangeTrackFsm != null && ChangeTrackFsm.enabled) return false;
            return _frozen || ChangeChannelFsm.enabled;
        }

        public void Tick(Transform radioChannels)
        {
            if (ChangeChannelFsm == null || Display == null || Root == null) return;
            // Возобновляем радио-тракт только после остановки потока, чтобы
            // NativeRadioOutput.EndStream не затёр выставленные FSM mute/volume.
            if (!_customActive && (_radioChannelsFsm != null || _pausedFsms.Count > 0))
                ResumeStereoFsms();
            if (!Root.gameObject.activeInHierarchy)
            {
                if (_customActive) CancelCustom(false);
                return;
            }

            if (_customActive)
            {
                if (!IsRadioModeOn())
                {
                    CancelCustom(false);
                    return;
                }
                if (radioChannels != null && !IsUnder(radioChannels, Root))
                {
                    CancelCustom(true);
                    return;
                }
                if (ChangeChannelFsm.enabled) ChangeChannelFsm.enabled = false;
                EnsureStereoFsmsPaused(radioChannels);
                if (ClickedChannelButton())
                {
                    if (_customIndex == 1)
                    {
                        _customIndex = 2;
                        SetDisplay(DisplaySpotify);
                    }
                    else
                    {
                        LeaveCustomToStandard();
                        return;
                    }
                }
                SetDisplay(_customIndex == 1 ? DisplayYandex : DisplaySpotify);
                return;
            }

            if (!IsRadioModeOn())
            {
                _seenStations.Clear();
                _lastStation = "";
                return;
            }

            string text = Display.text ?? "";
            if (text.Length == 0 || text == DisplayYandex || text == DisplaySpotify) return;
            if (text == _lastStation) return;
            _lastStation = text;

            if (_seenStations.Contains(text))
            {
                // Цикл штатных каналов замкнулся — вставляем перед этим каналом
                // две отдельные станции YANDEX и SPOTIFY.
                _savedStation = text;
                _customActive = true;
                _customIndex = 1;
                _frozen = true;
                ChangeChannelFsm.enabled = false;
                PauseStereoFsms(radioChannels);
                SetDisplay(DisplayYandex);
                return;
            }
            _seenStations.Add(text);
        }

        private void LeaveCustomToStandard()
        {
            _customActive = false;
            _customIndex = 0;
            _frozen = false;
            string restore = _savedStation;
            SetDisplay(restore);
            _seenStations.Clear();
            if (!string.IsNullOrEmpty(restore)) _seenStations.Add(restore);
            _lastStation = restore ?? "";
            if (ChangeChannelFsm != null) ChangeChannelFsm.enabled = true;
        }

        public void CancelCustomToStandard()
        {
            if (_customActive) LeaveCustomToStandard();
        }

        private void CancelCustom(bool reEnableChannelFsm)
        {
            if (_customActive && !string.IsNullOrEmpty(_savedStation))
                SetDisplay(_savedStation);
            _customActive = false;
            _customIndex = 0;
            _frozen = false;
            _seenStations.Clear();
            _lastStation = "";
            if (reEnableChannelFsm && ChangeChannelFsm != null)
                ChangeChannelFsm.enabled = true;
        }

        private void PauseStereoFsms(Transform radioChannels)
        {
            _pausedFsms.Clear();
            _radioChannelsFsm = null;
            PlayMakerFSM rc = radioChannels != null ? radioChannels.GetComponent<PlayMakerFSM>() : null;
            if (rc != null)
            {
                rc.enabled = false;
                _radioChannelsFsm = rc;
            }
            // Глушим второстепенные FSM стереосистемы (CD-проигрыватель, тембр,
            // крышка и т.п.), которые вместе с WebView2 создают лишнюю нагрузку.
            // Оставляем живыми ручку громкости, её FSM Settings, RadioCDSwitch и
            // ChangeTrack. RadioChannels уже обработан отдельно выше.
            PlayMakerFSM[] fsms = Root.GetComponentsInChildren<PlayMakerFSM>(true);
            if (fsms != null)
            {
                for (int i = 0; i < fsms.Length; i++)
                {
                    PlayMakerFSM fsm = fsms[i];
                    if (fsm == null || fsm == rc) continue;
                    if (!fsm.enabled) continue;
                    if (fsm == ChangeChannelFsm || fsm == ChangeTrackFsm || fsm == SettingsFsm) continue;
                    string goName = fsm.gameObject != null ? fsm.gameObject.name : "";
                    if (goName == "RadioCDSwitch") continue;
                    if (goName == "Volume") continue;
                    fsm.enabled = false;
                    _pausedFsms.Add(fsm);
                }
            }
        }

        private void EnsureStereoFsmsPaused(Transform radioChannels)
        {
            if (_radioChannelsFsm == null && radioChannels != null)
            {
                PlayMakerFSM rc = radioChannels.GetComponent<PlayMakerFSM>();
                if (rc != null)
                {
                    _radioChannelsFsm = rc;
                    rc.enabled = false;
                }
            }
            if (_radioChannelsFsm != null && _radioChannelsFsm.enabled)
                _radioChannelsFsm.enabled = false;
            for (int i = 0; i < _pausedFsms.Count; i++)
            {
                if (_pausedFsms[i] != null && _pausedFsms[i].enabled)
                    _pausedFsms[i].enabled = false;
            }
        }

        private void ResumeStereoFsms()
        {
            for (int i = 0; i < _pausedFsms.Count; i++)
            {
                if (_pausedFsms[i] != null) _pausedFsms[i].enabled = true;
            }
            _pausedFsms.Clear();
            if (_radioChannelsFsm != null)
            {
                PlayMakerFSM rc = _radioChannelsFsm;
                _radioChannelsFsm = null;
                rc.enabled = true;
                try { rc.SendEvent("FETCH"); } catch { }
            }
        }

        private void SetDisplay(string value)
        {
            if (Display != null) Display.text = value;
        }

        private bool ClickedChannelButton()
        {
            if (!Input.GetMouseButtonDown(0)) return false;
            Camera camera = Camera.main;
            if (camera == null) return false;
            Ray ray = camera.ScreenPointToRay(Input.mousePosition);
            RaycastHit hit;
            if (!Physics.Raycast(ray, out hit, 100f)) return false;
            Collider collider = hit.collider;
            if (collider == null) return false;
            Transform t = collider.transform;
            while (t != null)
            {
                if (t == ChangeChannelFsm.transform) return true;
                t = t.parent;
            }
            return false;
        }

        public static bool IsUnder(Transform child, Transform ancestor)
        {
            if (child == null || ancestor == null) return false;
            Transform t = child;
            for (int guard = 0; t != null && guard < 128; guard++)
            {
                if (t == ancestor) return true;
                t = t.parent;
            }
            return false;
        }
    }
}
