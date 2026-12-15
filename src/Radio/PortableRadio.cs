using System.Collections.Generic;
using BetterRadio.Api;
using HutongGames.PlayMaker;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Portable radio (radio(itemx) item and world radio(Clone) copies): its two
    /// vanilla channels (RADIO 1 / FOLKRADIO) are switched through the Power FSM
    /// "Channel" variable (0/1). The mod inserts all registered portable-radio
    /// stations between FOLKRADIO and RADIO 1, handling channel clicks itself
    /// while the vanilla channel FSM is paused.
    /// </summary>
    public class PortableRadio : IChannelCycleRadio
    {
        public PlayMakerFSM PowerFsm;
        public PlayMakerFSM SettingsFsm;
        public Transform Root;
        public RadioInstance Instance;

        private PlayMakerFSM _channelFsm;
        private Transform _channelButton;
        private int _lastChannel = -1;
        private bool _customActive;
        private int _customIndex;
        private PlayMakerFSM _pausedChannelsFsm;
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
                if (SettingsFsm == null) return -1f;
                var v = SettingsFsm.FsmVariables.GetFsmFloat("Volume");
                return v != null ? Mathf.Clamp01(v.Value) : -1f;
            }
        }

        public int Channel
        {
            get
            {
                if (PowerFsm == null) return -1;
                var v = PowerFsm.FsmVariables.GetFsmInt("Channel");
                return v != null ? v.Value : -1;
            }
        }

        public bool IsPoweredOn
        {
            get
            {
                if (PowerFsm == null) return false;
                var on = PowerFsm.FsmVariables.GetFsmBool("On");
                if (on != null) return on.Value;
                string state = PowerFsm.ActiveStateName;
                return state != "Off" && state != "OFF" && state != "Mouse off 2";
            }
        }

        public static PortableRadio TryCreate(PlayMakerFSM powerFsm)
        {
            if (powerFsm == null || powerFsm.gameObject == null) return null;
            if (powerFsm.FsmName != "Knob") return null;
            if (powerFsm.gameObject.name != "Power") return null;

            var channelVar = powerFsm.FsmVariables.GetFsmInt("Channel");
            if (channelVar == null) return null;

            Transform parent = powerFsm.transform.parent;
            if (parent == null) return null;
            Transform root = parent;
            for (int guard = 0; guard < 4 && parent != null; guard++)
            {
                if (parent.Find("SoundSpeaker") != null)
                {
                    root = parent;
                    break;
                }
                parent = parent.parent;
            }
            if (root.Find("SoundSpeaker") == null) return null;

            Transform channelButton = root.Find("Channel");
            if (channelButton == null) channelButton = root.Find("Play");

            PlayMakerFSM settings = null;
            PlayMakerFSM volumeKnob = null;
            PlayMakerFSM channelFsm = null;
            PlayMakerFSM[] fsms = root.GetComponentsInChildren<PlayMakerFSM>(true);
            if (fsms != null)
            {
                for (int i = 0; i < fsms.Length; i++)
                {
                    PlayMakerFSM fsm = fsms[i];
                    if (fsm == null) continue;
                    if (settings == null && fsm.FsmName == "Settings"
                        && fsm.FsmVariables.GetFsmFloat("Volume") != null)
                    {
                        settings = fsm;
                    }
                    if (volumeKnob == null && fsm.gameObject != null && fsm.gameObject.name == "Volume"
                        && fsm.FsmVariables.GetFsmFloat("Volume") != null)
                    {
                        volumeKnob = fsm;
                    }
                    if (channelFsm == null && channelButton != null
                        && fsm.gameObject == channelButton.gameObject && fsm.FsmName == "Knob")
                    {
                        channelFsm = fsm;
                    }
                }
            }
            if (settings == null) settings = volumeKnob;

            return new PortableRadio
            {
                PowerFsm = powerFsm,
                SettingsFsm = settings,
                Root = root,
                _channelButton = channelButton,
                _channelFsm = channelFsm,
                Instance = new RadioInstance
                {
                    Root = root,
                    IsPortable = true
                }
            };
        }

        public void Tick(Transform radioChannels, IList<RadioStation> cycleStations)
        {
            _cycleStations = cycleStations ?? new RadioStation[0];
            if (PowerFsm == null || Root == null) return;
            if (!_customActive)
            {
                if (_pausedChannelsFsm != null) ResumeChannels();
                if (_channelFsm != null && !_channelFsm.enabled) _channelFsm.enabled = true;
            }
            if (!Root.gameObject.activeInHierarchy)
            {
                if (_customActive) CancelCustom();
                return;
            }

            bool on = IsPoweredOn;
            int channel = Channel;
            if (channel < 0)
            {
                if (_customActive) CancelCustom();
                return;
            }

            bool ownsChannels = radioChannels != null && BoomboxRadio.IsUnder(radioChannels, Root);
            if (!on || !ownsChannels)
            {
                if (_customActive) CancelCustom();
                _lastChannel = channel;
                return;
            }

            if (_customActive)
            {
                if (_cycleStations.Count == 0 || _customIndex < 0 || _customIndex >= _cycleStations.Count)
                {
                    _customActive = false;
                    _customIndex = 0;
                    return;
                }
                EnsureChannelsPaused(radioChannels);
                if (_channelFsm != null && _channelFsm.enabled) _channelFsm.enabled = false;
                if (ClickedChannelButton())
                {
                    if (_customIndex + 1 < _cycleStations.Count)
                    {
                        _customIndex++;
                    }
                    else
                    {
                        _customActive = false;
                        _customIndex = 0;
                    }
                }
                return;
            }

            if (_lastChannel < 0)
            {
                _lastChannel = channel;
                return;
            }
            if (channel == _lastChannel) return;

            int previous = _lastChannel;
            _lastChannel = channel;

            if (previous == 1 && channel == 0 && _cycleStations.Count > 0)
            {
                _customActive = true;
                _customIndex = 0;
                PauseChannels(radioChannels);
                if (_channelFsm != null && _channelFsm.enabled) _channelFsm.enabled = false;
            }
        }

        public bool SkipCustomStation()
        {
            if (!_customActive) return false;
            if (_cycleStations != null && _customIndex + 1 < _cycleStations.Count)
            {
                _customIndex++;
                return true;
            }
            return false;
        }

        public void CancelCustomToStandard()
        {
            if (_customActive) CancelCustom();
        }

        private void CancelCustom()
        {
            _customActive = false;
            _customIndex = 0;
        }

        private void PauseChannels(Transform radioChannels)
        {
            if (radioChannels == null) return;
            PlayMakerFSM rc = radioChannels.GetComponent<PlayMakerFSM>();
            if (rc == null) return;
            rc.enabled = false;
            _pausedChannelsFsm = rc;
        }

        private void EnsureChannelsPaused(Transform radioChannels)
        {
            if (_pausedChannelsFsm == null)
            {
                PauseChannels(radioChannels);
            }
            else if (_pausedChannelsFsm.enabled)
            {
                _pausedChannelsFsm.enabled = false;
            }
        }

        private void ResumeChannels()
        {
            PlayMakerFSM rc = _pausedChannelsFsm;
            _pausedChannelsFsm = null;
            if (rc == null) return;
            rc.enabled = true;
            try { rc.SendEvent("FETCH"); } catch { }
        }

        private bool ClickedChannelButton()
        {
            if (_channelButton == null) return false;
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
                if (t == _channelButton) return true;
                t = t.parent;
            }
            return false;
        }
    }
}
