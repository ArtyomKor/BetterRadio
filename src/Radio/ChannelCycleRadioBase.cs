using System.Collections.Generic;
using BetterRadio.Api;
using HutongGames.PlayMaker;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Shared implementation for radios without a frequency tuner whose
    /// stations are cycled by a ChangeChannel FSM (home stereo/boombox and
    /// in-car CD player). Derived classes only locate their scene objects and
    /// list which extra FSMs must stay untouched.
    /// </summary>
    public abstract class ChannelCycleRadioBase : IChannelCycleRadio
    {
        public PlayMakerFSM ChangeChannelFsm;
        public PlayMakerFSM ChangeTrackFsm;
        public TextMesh Display;
        public Transform Root;
        public RadioInstance Instance;

        protected readonly HashSet<string> _seenStations = new HashSet<string>();
        protected string _lastStation = "";
        protected string _savedStation = "";
        protected string _displayText = "";
        protected bool _customActive;
        protected int _customIndex;
        protected bool _frozen;
        protected readonly List<PlayMakerFSM> _pausedFsms = new List<PlayMakerFSM>();
        protected PlayMakerFSM _radioChannelsFsm;
        protected IList<RadioStation> _cycleStations = new RadioStation[0];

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

        protected abstract bool IsRadioRootValid(Transform radioChannels);
        protected abstract bool ShouldSkipFsm(PlayMakerFSM fsm, PlayMakerFSM radioChannelsFsm);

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
                if (!IsRadioRootValid(radioChannels))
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
                    if (fsm == ChangeChannelFsm || fsm == ChangeTrackFsm) continue;
                    if (ShouldSkipFsm(fsm, rc)) continue;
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
