using BetterRadio.Api;

namespace $safeprojectname$
{
    /// <summary>
    /// Example station. Replace the example URLs/tracks with your own source.
    /// </summary>
    public sealed class MyStation : $stationBaseClass$
    {
        private readonly StationDescriptor _descriptor = new StationDescriptor(
            "mystation",
            "My Station (90-92 MHz)",
            "MYSTN")
        {
            MinFrequencyMHz = 90.0f,
            MaxFrequencyMHz = 92.0f,
            OnHomeStereo = true,
            OnPortableRadio = true,
            ChannelOrder = 50
        };

        private int _trackNumber;

        public override StationDescriptor Descriptor
        {
            get { return _descriptor; }
        }

$stationMethods$
    }
}
