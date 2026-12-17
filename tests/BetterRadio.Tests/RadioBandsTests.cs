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
    }
}
