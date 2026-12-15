using System;

namespace BetterRadio.Api
{
    /// <summary>
    /// Description of a station: identity, display names, car-radio frequency
    /// band and whether it appears in home stereo / portable radio cycle.
    /// </summary>
    public sealed class StationDescriptor
    {
        public string Id { get; private set; }
        public string Name { get; set; }
        /// <summary>Short label shown on the boombox LCD (for example YANDEX).</summary>
        public string ShortName { get; set; }
        public float MinFrequencyMHz { get; set; }
        public float MaxFrequencyMHz { get; set; }
        public float FrequencyToleranceMHz { get; set; }
        public bool OnHomeStereo { get; set; }
        public bool OnPortableRadio { get; set; }
        /// <summary>Order inside the home stereo / portable channel cycle.</summary>
        public int ChannelOrder { get; set; }

        public bool OnCarRadio
        {
            get { return MinFrequencyMHz > 0f && MaxFrequencyMHz >= MinFrequencyMHz; }
        }

        public StationDescriptor(string id, string name, string shortName)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentException(Localization.Get("station_id_required"));
            Id = id;
            Name = name ?? id;
            ShortName = string.IsNullOrEmpty(shortName) ? id : shortName;
            FrequencyToleranceMHz = 0.05f;
            OnHomeStereo = true;
            OnPortableRadio = true;
            ChannelOrder = 100;
        }

        public bool MatchesFrequency(float frequencyMHz)
        {
            if (!OnCarRadio) return false;
            float tolerance = Math.Max(0f, FrequencyToleranceMHz);
            return frequencyMHz >= MinFrequencyMHz - tolerance
                && frequencyMHz <= MaxFrequencyMHz + tolerance;
        }
    }
}
