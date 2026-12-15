using Xunit;

namespace BetterRadio.Tests
{
    public class RadioBandsTests
    {
        [Theory]
        [InlineData(0.057f, 76.0f)]
        [InlineData(0.074f, 82.0f)]
        [InlineData(0.092f, 88.35f)]
        public void TuneToFrequencyMatchesCalibration(float tune, float expectedMHz)
        {
            Assert.InRange(RadioBands.TuneToFrequency(tune), expectedMHz - 0.02f, expectedMHz + 0.02f);
        }

        [Theory]
        [InlineData(76.0f, "yandex")]
        [InlineData(77.0f, "yandex")]
        [InlineData(78.0f, "yandex")]
        [InlineData(75.96f, "yandex")]
        [InlineData(78.04f, "yandex")]
        [InlineData(86.0f, "spotify")]
        [InlineData(87.0f, "spotify")]
        [InlineData(88.0f, "spotify")]
        [InlineData(75.9f, "")]
        [InlineData(78.1f, "")]
        [InlineData(85.9f, "")]
        [InlineData(88.1f, "")]
        [InlineData(90.0f, "")]
        public void GetServiceForFrequencyUsesTolerantBands(float freq, string expected)
        {
            Assert.Equal(expected, RadioBands.GetServiceForFrequency(freq));
        }

        [Fact]
        public void StationDisplayNamesAreNotEmpty()
        {
            Assert.Contains("76", RadioBands.GetStationDisplayName(RadioBands.ServiceYandex));
            Assert.Contains("86", RadioBands.GetStationDisplayName(RadioBands.ServiceSpotify));
            Assert.Equal("—", RadioBands.GetStationDisplayName("unknown"));
        }
    }
}
