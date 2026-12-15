using System.Collections.Generic;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Играет наш поток через штатный радиотракт игры: AudioSource "Static"
    /// внутри RADIO/RadioChannels, который игра уже перемещает в SoundSpeaker
    /// активной машины и обрабатывает своими фильтрами/громкостью.
    ///
    /// Пока наш поток активен: Static получает наш потоковый AudioClip,
    /// остальные штатные источники (Channel1, Folk, StaticAntenna) отключаются.
    /// При остановке исходный клип Static возвращается.
    /// </summary>
    public class NativeRadioOutput
    {
        private AudioSource _channel1;
        private AudioSource _folk;
        private AudioSource _static;
        private AudioSource _staticAntenna;
        private AudioClip _streamClip;

        private AudioClip _origStaticClip;
        private bool _origStaticLoop;
        private float _origStaticTime;
        private bool _origStaticWasPlaying;

        private class SavedSource
        {
            public AudioSource Source;
            public bool WasPlaying;
        }
        private readonly List<SavedSource> _others = new List<SavedSource>();

        private bool _streaming;

        public bool IsStreaming { get { return _streaming; } }

        /// <summary>Родительский объект RadioChannels (общий радиотракт игры).</summary>
        public Transform ChannelsTransform
        {
            get { return _static != null ? _static.transform.parent : null; }
        }

        public void SetOutputVolume(float volume)
        {
            if (_static == null) return;
            _static.volume = Mathf.Clamp01(volume);
        }

        public void Refresh()
        {
            if (_static != null) return;

            GameObject radioChannels = GameObject.Find("RadioChannels");
            if (radioChannels == null) return;

            foreach (Transform child in radioChannels.transform)
            {
                AudioSource src = child.GetComponent<AudioSource>();
                if (src == null) continue;
                switch (child.name)
                {
                    case "Channel1": _channel1 = src; break;
                    case "Folk": _folk = src; break;
                    case "Static": _static = src; break;
                    case "StaticAntenna": _staticAntenna = src; break;
                }
            }
        }

        public void BeginStream()
        {
            if (_streaming) return;
            Refresh();
            if (_static == null) return;

            _origStaticClip = _static.clip;
            _origStaticLoop = _static.loop;
            _origStaticTime = _static.time;
            _origStaticWasPlaying = _static.isPlaying;

            _others.Clear();
            SaveAndDisable(_channel1);
            SaveAndDisable(_folk);
            SaveAndDisable(_staticAntenna);

            // Static должен быть активен, чтобы играть наш поток
            if (!_static.gameObject.activeSelf) _static.gameObject.SetActive(true);
            _static.enabled = true;
            _static.mute = false;
            _static.loop = true;
            _streamClip = RadioStream.GetOrCreateClip();
            _static.clip = _streamClip;

            RadioStream.BeginPlayback();
            _static.Stop();
            _static.Play();
            _streaming = true;
        }

        private void SaveAndDisable(AudioSource src)
        {
            if (src == null) return;
            _others.Add(new SavedSource { Source = src, WasPlaying = src.isPlaying });
            src.mute = true;
            src.volume = 0f;
            src.enabled = false;
        }

        /// <summary>Вызывается каждый LateUpdate, пока поток активен.</summary>
        public void Enforce()
        {
            if (!_streaming) return;
            if (_static == null) return;

            if (!_static.gameObject.activeSelf) _static.gameObject.SetActive(true);
            if (!_static.enabled) _static.enabled = true;
            if (_static.mute) _static.mute = false;
            if (!_static.loop) _static.loop = true;

            // Игра может вернуть Static штатный клип при вращении ручек —
            // возвращаем наш поток, иначе музыка пропадает/превращается в помехи.
            if (_static.clip != _streamClip)
            {
                _static.clip = _streamClip;
                try
                {
                    _static.Stop();
                    if (RadioStream.IsPlaying)
                        _static.Play();
                }
                catch { }
            }

            // Не даём игре включить/озвучить другие штатные каналы
            foreach (var o in _others)
            {
                if (o.Source != null && o.Source.enabled) o.Source.enabled = false;
            }

            if (!_static.isPlaying && RadioStream.IsPlaying)
            {
                try { _static.Play(); } catch { }
            }
        }

        public void EndStream()
        {
            if (!_streaming) return;
            _streaming = false;

            RadioStream.EndPlayback();

            if (_static != null)
            {
                _static.Stop();
                _static.clip = _origStaticClip;
                _static.loop = _origStaticLoop;
                _static.time = _origStaticTime;
                _static.enabled = true;
                _static.mute = false;
                if (_origStaticClip != null && _origStaticWasPlaying && _static.gameObject.activeInHierarchy)
                {
                    try { _static.Play(); } catch { }
                }
            }

            foreach (var o in _others)
            {
                var src = o.Source;
                if (src == null) continue;
                src.enabled = true;
                src.mute = false;
                if (o.WasPlaying && src.clip != null && !src.isPlaying && src.gameObject.activeInHierarchy)
                {
                    try { src.Play(); } catch { }
                }
            }
            _others.Clear();
        }
    }
}
