using BetterRadio.Api;

namespace $rootnamespace$
{
    /// <summary>
    /// Example station. Replace the band, id and the placeholder track URL
    /// with your own values.
    /// </summary>
    public sealed class $safeitemname$ : RadioStation
    {
        private readonly StationDescriptor _descriptor = new StationDescriptor(
            "mystation",
            "My Station (90–92 MHz)",
            "MYSTN")
        {
            MinFrequencyMHz = 90.0f,
            MaxFrequencyMHz = 92.0f,
            OnHomeStereo = true,
            OnPortableRadio = true,
            ChannelOrder = 50
        };

        public override StationDescriptor Descriptor
        {
            get { return _descriptor; }
        }

        public override bool Start(StationContext context)
        {
            if (!context.Audio.StartUrlQueue())
                return false;
            // TODO: replace with a real HTTP(S) track URL.
            context.Audio.EnqueueTrack(new StationTrack(
                "example-track",
                "https://example.com/audio.mp3",
                "mp3",
                "Example Track",
                "Example Artist",
                0));
            return true;
        }

        public override void Stop()
        {
            if (Context != null) Context.Audio.Stop();
        }
    }
}
