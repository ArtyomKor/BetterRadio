using System.Collections.Generic;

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
        /// <summary>Optional start offset in milliseconds (resume/tune-in point).</summary>
        long StartOffsetMs { get; }
    }

    /// <summary>
    /// Optional per-track HTTP headers supplied by stations when the audio URL
    /// requires a provider-specific User-Agent or other request headers.
    /// </summary>
    public interface ITrackHeaders
    {
        Dictionary<string, string> Headers { get; }
    }

    /// <summary>A track for URL-queue stations: direct HTTP(S) audio URL.</summary>
    public sealed class StationTrack : ITrack, ITrackHeaders
    {
        public string Id;
        public string Title;
        public string Artist;
        public string Url;
        /// <summary>Optional format hint: mp3, aac, m4a, ogg, flac.</summary>
        public string Extension;
        public long DurationMs;
        /// <summary>Optional start offset in milliseconds (resume/tune-in point).</summary>
        public long StartOffsetMs;
        /// <summary>Optional HTTP headers for streaming/prefetching this track.</summary>
        public Dictionary<string, string> Headers;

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
        long ITrack.StartOffsetMs { get { return StartOffsetMs; } }
        Dictionary<string, string> ITrackHeaders.Headers { get { return Headers; } }
    }

    /// <summary>Helpers for reading/serializing per-track HTTP headers.</summary>
    internal static class TrackHeaders
    {
        public static Dictionary<string, string> Get(ITrack track)
        {
            ITrackHeaders provider = track as ITrackHeaders;
            return provider != null ? provider.Headers : null;
        }

        public static string ToJson(Dictionary<string, string> headers)
        {
            if (headers == null || headers.Count == 0) return "";
            return Json.Serialize(headers);
        }

        public static string ToJson(ITrack track)
        {
            return ToJson(Get(track));
        }
    }
}
