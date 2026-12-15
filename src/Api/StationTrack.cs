namespace BetterRadio.Api
{
    /// <summary>A track for URL-queue stations: direct HTTP(S) audio URL.</summary>
    public sealed class StationTrack
    {
        public string Id;
        public string Title;
        public string Artist;
        public string Url;
        /// <summary>Optional format hint: mp3, aac, m4a, ogg, flac.</summary>
        public string Extension;
        public long DurationMs;

        public StationTrack() { }

        public StationTrack(string url, string title, string artist)
        {
            Url = url;
            Title = title ?? "";
            Artist = artist ?? "";
        }

        public StationTrack(string id, string url, string extension, string title, string artist, long durationMs)
        {
            Id = id;
            Url = url;
            Extension = extension;
            Title = title ?? "";
            Artist = artist ?? "";
            DurationMs = durationMs;
        }
    }
}
