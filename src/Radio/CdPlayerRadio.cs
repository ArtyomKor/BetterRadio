using System.Collections.Generic;
using BetterRadio.Api;
using HutongGames.PlayMaker;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// In-car CD player ("CDPlayer1" / "cd player(Clone)") has no frequency
    /// tuning: radio stations are cycled by the ChangeChannel FSM. It shares
    /// RADIO/RadioChannels with the rest of the radio system. Custom stations
    /// are inserted into the station cycle the same way as on the home stereo.
    /// </summary>
    public class CdPlayerRadio : IChannelCycleRadio
    {
        public PlayMakerFSM ChangeChannelFsm;
        public PlayMakerFSM ChangeTrackFsm;
        public PlayMakerFSM VolumeFsm;
        public TextMesh Display;
        public Transform Root;
        public RadioInstance Instance;

        private readonly HashSet<string> _seenStations = new HashSet<string>();
        private string _lastStation = "";
        private string _savedStation = "";
        private string _displayText = "";
        private bool _customActive;
        private int _customIndex;
        private bool _frozen;
        private readonly List<PlayMakerFSM> _pausedFsms = new List<PlayMakerFSM>();
        private PlayMakerFSM _radioChannelsFsm;
        private IList<RadioStation> _cycleStations = new RadioStation[0];

        public string SelectedStationId
        {
            get
            {
                if (!_customActive || _cycleStations == null
                    || _customIndex < 0 || _customIndex >= _cycleStations.Count)
                    return "";
                try
                {
                    RadioStation station = _cycleStations[_customIndex];
                    return station != null && station.Descriptor != null ? station.Descriptor.Id : "";
                }
                catch { return ""; }
            }
        }

        public float SettingsVolume
        {
            get
            {
                if (VolumeFsm == null) return -1f;
                var v = VolumeFsm.FsmVariables.GetFsmFloat("Volume");
                return v != null ? v.Value : -1f;
            }
        }

        public static CdPlayerRadio TryCreate(PlayMakerFSM changeChannel)
        {
            if (changeChannel == null || changeChannel.FsmName != "ChangeChannel") return null;

            Transform cdRoot = null;
            Transform t = changeChannel.transform;
            while (t != null)
            {
                string name = (t.name ?? "").ToLowerInvariant();
                if (name == "stereos")
                    return null; // handled by BoomboxRadio
                if (name == "cdplayer1" || name.StartsWith("cd player"))
                {
                    cdRoot = t;
                    break;
                }
                t = t.parent;
            }
            if (cdRoot == null) return null;

            PlayMakerFSM changeTrack = null;
            PlayMakerFSM volumeFsm = null;
            PlayMakerFSM[] fsms = cdRoot.GetComponentsInChildren<PlayMakerFSM>(true);
            if (fsms != null)
            {
                for (int i = 0; i < fsms.Length; i++)
                {
                    PlayMakerFSM fsm = fsms[i];
                    if (fsm == null) continue;
                    if (fsm.gameObject == changeChannel.gameObject && fsm.FsmName == "ChangeTrack")
                        changeTrack = fsm;
                    if (volumeFsm == null && fsm.FsmVariables.GetFsmFloat("Volume") != null)
                    {
                        string goName = fsm.gameObject != null ? fsm.gameObject.name : "";
                        if (goName == "CDplrVolume" || fsm.FsmName == "Knob")
                            volumeFsm = fsm;
                    }
                }
            }

            TextMesh display = FindDisplay(cdRoot);
            if (display == null) return null;

            return new CdPlayerRadio
            {
                ChangeChannelFsm = changeChannel,
                ChangeTrackFsm = changeTrack,
                VolumeFsm = volumeFsm,
                Display = display,
                Root = cdRoot,
                Instance = new RadioInstance
                {
                    Root = cdRoot.transform.root,
                    IsCdPlayer = true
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
                string name = text.gameObject != null ? text.gameObject.name : "";
                if (string.Equals(name, "LCD", System.StringComparison.OrdinalIgnoreCase))
                    return text;
                if (fallback == null && name.IndexOf("LCD", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    fallback = text;
            }
            return fallback;
        }

        private bool IsRadioModeOn()
        {
            if (ChangeTrackFsm != null && ChangeTrackFsm.enabled) return false;
            return _frozen || ChangeChannelFsm.enabled;
        }

        public void Tick(Transform radioChannels, IList<RadioStation> cycleStations)
        {
            _cycleStations = cycleStations ?? new RadioStation[0];
            if (ChangeChannelFsm == null || Display == null || Root == null) return;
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
                    CancelCustom(true);
                    return;
                }
                string currentDisplay = Display.text ?? "";
                if (IsStandbyText(currentDisplay))
                {
                    // The radio was switched off by the game ("stand by" on the main LCD).
                    CancelCustom(true);
                    return;
                }
                // Keep our station name on the main LCD if the game changed it
                // (for example while adjusting volume/bass).
                if (!string.IsNullOrEmpty(_displayText) && currentDisplay != _displayText)
                    SetDisplay(_displayText);
                if (radioChannels != null && Instance != null && Instance.Root != null &&
                    !IsUnder(radioChannels, Instance.Root))
                {
                    CancelCustom(true);
                    return;
                }
                if (_cycleStations.Count == 0 || _customIndex < 0 || _customIndex >= _cycleStations.Count)
                {
                    LeaveCustomToStandard();
                    return;
                }
                // Keep ChangeChannelFsm enabled: it also drives the hover tooltip
                // ("RADIO CHANNEL"). Its click side effects are neutralized below.
                EnsureStereoFsmsPaused(radioChannels);
                if (ClickedChannelButton())
                {
                    if (_customIndex + 1 < _cycleStations.Count)
                    {
                        _customIndex++;
                        UpdateDisplay();
                    }
                    else
                    {
                        LeaveCustomToStandard();
                        return;
                    }
                }
                return;
            }

            if (!IsRadioModeOn())
            {
                // Do not clear the seen list on short transient FSM toggles
                // (for example while the game handles a channel-button click).
                if (IsStandbyText(Display.text))
                {
                    _seenStations.Clear();
                    _lastStation = "";
                }
                return;
            }

            string text = Display.text ?? "";
            if (text.Length == 0) return;
            if (text == _lastStation) return;
            _lastStation = text;

            if (_seenStations.Contains(text))
            {
                if (_cycleStations.Count == 0) return;
                _savedStation = text;
                _customActive = true;
                _customIndex = 0;
                _frozen = true;
                PauseStereoFsms(radioChannels);
                UpdateDisplay();
                return;
            }
            _seenStations.Add(text);
        }

        public bool SkipCustomStation()
        {
            if (!_customActive) return false;
            if (_cycleStations != null && _customIndex + 1 < _cycleStations.Count)
            {
                _customIndex++;
                UpdateDisplay();
                return true;
            }
            return false;
        }

        private void LeaveCustomToStandard()
        {
            _customActive = false;
            _customIndex = 0;
            _frozen = false;
            string restore = _savedStation;
            SetDisplay(restore);
            _displayText = "";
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
            _customActive = false;
            _customIndex = 0;
            _frozen = false;
            _displayText = "";
            _seenStations.Clear();
            _lastStation = "";
            if (reEnableChannelFsm && ChangeChannelFsm != null)
                ChangeChannelFsm.enabled = true;
        }

        private void UpdateDisplay()
        {
            if (!_customActive || _cycleStations == null
                || _customIndex < 0 || _customIndex >= _cycleStations.Count)
                return;
            string shortName = "";
            try
            {
                RadioStation station = _cycleStations[_customIndex];
                if (station != null && station.Descriptor != null)
                {
                    shortName = station.Descriptor.ShortName;
                    if (string.IsNullOrEmpty(shortName)) shortName = station.Descriptor.Name;
                }
            }
            catch { }
            _displayText = shortName ?? "";
            SetDisplay(_displayText);
        }

        private static bool IsStandbyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string lower = text.Trim().ToLowerInvariant();
            return lower.Contains("stand by") || lower.Contains("standby") || lower == "off";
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
            PlayMakerFSM[] fsms = Root.GetComponentsInChildren<PlayMakerFSM>(true);
            if (fsms != null)
            {
                for (int i = 0; i < fsms.Length; i++)
                {
                    PlayMakerFSM fsm = fsms[i];
                    if (fsm == null || fsm == rc) continue;
                    if (!fsm.enabled) continue;
                    if (fsm == ChangeChannelFsm || fsm == ChangeTrackFsm || fsm == VolumeFsm) continue;
                    string goName = fsm.gameObject != null ? fsm.gameObject.name : "";
                    if (goName == "CDplrVolume" || goName == "CDSwitch" || goName == "RadioCDSwitch" ||
                        goName == "Volume" || goName == "Settings" || goName == "Vol" || goName == "Bass")
                        continue;
                    if (goName == "TrackChannelSwitch" && fsm != ChangeChannelFsm && fsm != ChangeTrackFsm) continue;
                    if (fsm.FsmName == "GUIinteraction") continue;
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
            if (Display != null) Display.text = value ?? "";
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
