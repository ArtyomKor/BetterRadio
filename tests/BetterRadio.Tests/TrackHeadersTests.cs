using System.Collections.Generic;
using BetterRadio.Api;
using Xunit;

namespace BetterRadio.Tests
{
    public class TrackHeadersTests
    {
        [Fact]
        public void SerializesPerTrackHeadersAndReadsThemThroughInterface()
        {
            var track = new StationTrack("1", "http://example/a.mp3", "mp3", "A", "B", 1000);
            track.Headers = new Dictionary<string, string> { { "User-Agent", "Custom/1.0" } };
            Assert.Equal(track.Headers, TrackHeaders.Get(track));
            string json = TrackHeaders.ToJson(track);
            Assert.Contains("User-Agent", json);
            Assert.Contains("Custom/1.0", json);
            Assert.Equal("", TrackHeaders.ToJson((ITrack)new StationTrack("http://example/b.mp3", "B", "C")));
        }
    }
}
