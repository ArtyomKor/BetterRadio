namespace BetterRadio.Api
{
    /// <summary>
    /// A single playable track returned by a track-list station. Implement this
    /// interface for custom track classes, or use <see cref="StationTrack"/>.
    /// </summary>
    public interface ITrack
    {
        string Id { get; }
        string Title { get; }
        string Artist { get; }
        string Url { get; }
        string Extension { get; }
        long DurationMs { get; }
    }

    /// <summary>A track for URL-queue stations: direct HTTP(S) audio URL.</summary>
    public sealed class StationTrack : ITrack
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

        string ITrack.Id { get { return Id; } }
        string ITrack.Title { get { return Title; } }
        string ITrack.Artist { get { return Artist; } }
        string ITrack.Url { get { return Url; } }
        string ITrack.Extension { get { return Extension; } }
        long ITrack.DurationMs { get { return DurationMs; } }
    }
}
