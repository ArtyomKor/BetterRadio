using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Streams PCM from the native ring buffer into Unity via a single reusable
    /// streaming AudioClip and its PCMReaderCallback.
    /// </summary>
    public static class RadioStream
    {
        // stream=true обязателен: иначе Unity вызывает PCMReaderCallback только один раз
        // при создании клипа (и мы получаем тишину), а не continuously.
        // Небольшой буфер (~93 мс): если игра перезапускает/переприменяет клип при
        // вращении ручек, теряется максимум ~0.1 с, а не 2 секунды.
        private const int ClipFrames = 4096;
        private const int ClipChannels = 2;
        private const int ClipFrequency = 44100;

        private static AudioClip _sharedClip;
        private static bool _isPlaying;

        public static bool IsPlaying { get { return _isPlaying; } }

        public static AudioClip GetOrCreateClip()
        {
            if (_sharedClip == null)
            {
                _sharedClip = AudioClip.Create(
                    "BetterRadioStream",
                    ClipFrames,
                    ClipChannels,
                    ClipFrequency,
                    true,
                    OnPCMRead);
            }
            return _sharedClip;
        }

        public static void BeginPlayback()
        {
            _isPlaying = true;
        }

        public static void EndPlayback()
        {
            _isPlaying = false;
        }

        private static void OnPCMRead(float[] data)
        {
            if (data == null) return;
            if (!_isPlaying)
            {
                Zero(data);
                return;
            }

            // Rust при отсутствии активного состояния не пишет в буфер — обнуляем заранее
            Zero(data);

            int frames = data.Length / ClipChannels;
            if (frames > 0)
            {
                RustBridge.ReadAudioBuffer(data, frames);
            }
        }

        private static void Zero(float[] data)
        {
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = 0f;
            }
        }
    }
}
