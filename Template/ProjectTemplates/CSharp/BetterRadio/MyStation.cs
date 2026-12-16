using BetterRadio.Api;

namespace $safeprojectname$
{
    /// <summary>
    /// Example track-list station. Replace FetchTracks with your own track
    /// source (HTTP/JSON, etc.); BetterRadio handles playback, prefetching,
    /// queueing and skip automatically.
    /// </summary>
    public sealed class MyStation : TrackListStation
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

        public override TrackBatch FetchTracks(int maxTracks)
        {
            var batch = new TrackBatch();
            for (int i = 0; i < maxTracks; i++)
            {
                _trackNumber++;
                // TODO: replace with a real HTTP(S) track URL.
                batch.Add(
                    "https://example.com/track" + _trackNumber + ".mp3",
                    "Example Track " + _trackNumber,
                    "Example Artist",
                    "mp3",
                    0);
            }
            // For a bounded playlist instead set:
            // batch.IsPlaylist = true;
            // batch.PlaylistComplete = true; // on the last batch
            return batch;
        }
    }
}
