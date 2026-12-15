using System;

namespace BetterRadio.Api
{
    /// <summary>
    /// Audio helpers for a station module. Third-party modules normally use
    /// either the URL queue (let Rust stream and decode HTTP audio tracks) or
    /// the PCM sink (write your own stereo 44.1 kHz float samples).
    /// </summary>
    public sealed class StationAudio
    {
        internal StationAudio() { }

        /// <summary>Starts a URL-queue station. Feed it with EnqueueTrack().</summary>
        public bool StartUrlQueue()
        {
            return RustBridge.StartStation("url", null);
        }

        /// <summary>Adds a track to the URL queue.</summary>
        public bool EnqueueTrack(StationTrack track)
        {
            return EnqueueTrack(track, 0);
        }

        /// <summary>
        /// Adds a track to the URL queue and starts playback at startOffsetMs
        /// milliseconds into the track (decoder skips the preceding audio).
        /// </summary>
        public bool EnqueueTrack(StationTrack track, long startOffsetMs)
        {
            if (track == null || string.IsNullOrEmpty(track.Url)) return false;
            if (startOffsetMs <= 0)
            {
                return RustBridge.EnqueueStationTrack(
                    track.Id ?? "",
                    track.Url,
                    track.Extension ?? "",
                    track.Title ?? "",
                    track.Artist ?? "");
            }
            return RustBridge.EnqueueStationTrackAt(
                track.Id ?? "",
                track.Url,
                track.Extension ?? "",
                track.Title ?? "",
                track.Artist ?? "",
                startOffsetMs);
        }

        /// <summary>
        /// Prefetches the beginning of a track that will be enqueued later.
        /// Use for the next two upcoming songs to make switching instant.
        /// </summary>
        public bool PrefetchTrack(StationTrack track, int maxBytes)
        {
            return track != null && Http.Prefetch(track.Url, maxBytes);
        }

        /// <summary>Prefetches the default prefix (1 MiB) of an upcoming track.</summary>
        public bool PrefetchTrack(StationTrack track)
        {
            return PrefetchTrack(track, Http.DefaultPrefetchBytes);
        }

        /// <summary>Starts a PCM sink. Push samples with WritePcm().</summary>
        public bool StartPcmSink()
        {
            return RustBridge.StartStation("pcm", null);
        }

        /// <summary>Writes interleaved stereo float samples (-1..1) to the sink.</summary>
        public int WritePcm(float[] samples, int frames)
        {
            if (samples == null || frames <= 0) return 0;
            int sampleCount = frames * 2;
            if (samples.Length < sampleCount) return 0;
            int written = RustBridge.WriteStationPcm(samples, sampleCount);
            return written / 2;
        }

        /// <summary>Writes all interleaved stereo samples in the array.</summary>
        public int WritePcm(float[] samples)
        {
            if (samples == null || samples.Length < 2) return 0;
            return WritePcm(samples, samples.Length / 2);
        }

        public bool Skip()
        {
            return RustBridge.SkipStation();
        }

        public void Stop()
        {
            RustBridge.StopStation();
        }

        public void SetPaused(bool paused)
        {
            RustBridge.SetStationPaused(paused);
        }

        public void SetGain(float gain)
        {
            RustBridge.SetStationGain(gain);
        }

        public string GetNativePlaybackInfo()
        {
            return RustBridge.GetPlaybackInfo();
        }

        /// <summary>Number of tracks waiting in the URL queue (not counting the one currently decoding).</summary>
        public int GetPendingTrackCount()
        {
            return RustBridge.GetUrlQueuePendingCount();
        }

        internal bool StartService(string backend, string token)
        {
            return RustBridge.StartStation(backend, token);
        }

        internal void SetStatus(string state, string title, string artist, string error)
        {
            RustBridge.SetStationStatus(state, title, artist, error);
        }
    }
}
