using BetterRadio.Api;
using Xunit;

namespace BetterRadio.Tests
{
    public class StationDescriptorTests
    {
        [Fact]
        public void MatchesFrequencyUsesBandAndTolerance()
        {
            var station = new StationDescriptor("test", "Test Radio", "TEST")
            {
                MinFrequencyMHz = 90.0f,
                MaxFrequencyMHz = 92.0f
            };
            Assert.True(station.OnCarRadio);
            Assert.True(station.MatchesFrequency(90.0f));
            Assert.True(station.MatchesFrequency(91.0f));
            Assert.True(station.MatchesFrequency(92.04f));
            Assert.False(station.MatchesFrequency(89.9f));
            Assert.False(station.MatchesFrequency(92.1f));
        }

        [Fact]
        public void StationWithoutBandIsNotOnCarRadio()
        {
            var station = new StationDescriptor("web", "Web Radio", "WEB");
            Assert.False(station.OnCarRadio);
            Assert.False(station.MatchesFrequency(90.0f));
            Assert.True(station.OnHomeStereo);
            Assert.True(station.OnPortableRadio);
            Assert.Equal(100, station.ChannelOrder);
        }

        [Fact]
        public void TrackStoresMetadata()
        {
            var track = new StationTrack("id1", "https://example.com/a.mp3", "mp3", "Title", "Artist", 123000);
            Assert.Equal("id1", track.Id);
            Assert.Equal("Title", track.Title);
            Assert.Equal("Artist", track.Artist);
            Assert.Equal("mp3", track.Extension);
            Assert.Equal(123000, track.DurationMs);
            track.StartOffsetMs = 4200;
            ITrack asInterface = track;
            Assert.Equal(4200, asInterface.StartOffsetMs);
        }
    }
}
