using HutongGames.PlayMaker;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Портативное радио (предмет radio(itemx) и его мировые копии radio(Clone)):
    /// две штатные станции (RADIO 1 / FOLKRADIO) переключаются кнопкой/ручкой
    /// Channel через FSM Power (переменная Channel: 0/1). Мод добавляет в конец
    /// цикла отдельные станции YANDEX и SPOTIFY: когда игра переключает
    /// последний штатный канал (1) на первый (0), включается наша станция;
    /// следующие нажатия переключают YANDEX -> SPOTIFY -> штатный RADIO 1.
    /// </summary>
    public class PortableRadio
    {
        public PlayMakerFSM PowerFsm;
        public PlayMakerFSM SettingsFsm;
        public Transform Root;
        public RadioInstance Instance;

        private int _lastChannel = -1;
        private bool _customActive;
        private int _customIndex; // 0 = нет, 1 = Yandex, 2 = Spotify
        private PlayMakerFSM _pausedChannelsFsm;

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

        /// <summary>Громкость ручки радио (0..1), -1 если не найдена.</summary>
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

            PlayMakerFSM settings = null;
            PlayMakerFSM volumeKnob = null;
            PlayMakerFSM[] fsms = root.GetComponentsInChildren<PlayMakerFSM>(true);
            if (fsms != null)
            {
                for (int i = 0; i < fsms.Length; i++)
                {
                    PlayMakerFSM fsm = fsms[i];
                    if (fsm == null) continue;
                    if (fsm.FsmName == "Settings" && fsm.FsmVariables.GetFsmFloat("Volume") != null)
                    {
                        settings = fsm;
                        break;
                    }
                    if (volumeKnob == null && fsm.gameObject != null && fsm.gameObject.name == "Volume"
                        && fsm.FsmVariables.GetFsmFloat("Volume") != null)
                        volumeKnob = fsm;
                }
            }
            if (settings == null) settings = volumeKnob;

            return new PortableRadio
            {
                PowerFsm = powerFsm,
                SettingsFsm = settings,
                Root = root,
                Instance = new RadioInstance
                {
                    Root = root,
                    IsPortable = true
                }
            };
        }

        public void Tick(Transform radioChannels)
        {
            if (PowerFsm == null || Root == null) return;
            // Возобновляем штатный FSM только после того, как поток остановлен
            // и NativeRadioOutput вернул исходные AudioSource.
            if (!_customActive && _pausedChannelsFsm != null) ResumeChannels();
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

            if (_lastChannel < 0)
            {
                _lastChannel = channel;
                return;
            }

            // Игра может заново включить FSM RadioChannels при переключении
            // канала (EnableFSM в FSM Power) — держим его выключенным всё время,
            // пока играет наша станция.
            if (_customActive)
            {
                EnsureChannelsPaused(radioChannels);
                if (channel != _lastChannel)
                {
                    _lastChannel = channel;
                    if (_customIndex == 1)
                    {
                        _customIndex = 2;
                    }
                    else
                    {
                        _customActive = false;
                        _customIndex = 0;
                    }
                }
                return;
            }

            if (channel == _lastChannel) return;

            int previous = _lastChannel;
            _lastChannel = channel;

            // Штатный цикл замкнулся (FOLKRADIO -> RADIO 1): вставляем YANDEX.
            if (previous == 1 && channel == 0)
            {
                _customActive = true;
                _customIndex = 1;
                PauseChannels(radioChannels);
            }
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
            // На портативном радио FSM RadioChannels, как и на домашнем стерео,
            // в активном состоянии вызывает лавину PCM-callback (ускорение).
            // Громкость применяем к Static сами из Settings.Volume.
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
    }
}
