using BetterRadio.Api;

namespace $rootnamespace$
{
    /// <summary>
    /// Example track-list station. Implement FetchTracks to return batches of
    /// tracks; the core preloads the first batch at world load, replenishes it
    /// as songs play, and handles playback, prefetch and queueing.
    /// </summary>
    public sealed class $safeitemname$ : TrackListStation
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

        public override StationDescriptor Descriptor
        {
            get { return _descriptor; }
        }

        public override TrackBatch FetchTracks(int maxTracks)
        {
            var batch = new TrackBatch();
            for (int i = 0; i < maxTracks; i++)
            {
                // TODO: replace with real tracks from your API.
                batch.Add(
                    "https://example.com/track" + i + ".mp3",
                    "Example Track",
                    "Example Artist",
                    "mp3",
                    0);
            }
            // For a bounded looping playlist:
            // batch.IsPlaylist = true;
            // batch.PlaylistComplete = true;
            return batch;
        }
    }
}
