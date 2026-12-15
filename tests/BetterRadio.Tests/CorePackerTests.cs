using System;
using Xunit;

namespace BetterRadio.Tests
{
    public class CorePackerTests
    {
        [Fact]
        public void DecompressesLiteralOnlyLz4Block()
        {
            byte[] payload = { 5, 0, 0, 0, 0x50, (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o' };
            Assert.Equal("hello", System.Text.Encoding.ASCII.GetString(CorePacker.Decompress(payload)));
        }

        [Fact]
        public void DecompressesBlockWithOverlappingMatch()
        {
            // literals "abc" (3), offset=3, matchLen = 6 -> "abcabcabc"
            byte[] payload = { 9, 0, 0, 0, 0x32, (byte)'a', (byte)'b', (byte)'c', 3, 0 };
            Assert.Equal("abcabcabc", System.Text.Encoding.ASCII.GetString(CorePacker.Decompress(payload)));
        }

        [Fact]
        public void RejectsTruncatedOrInvalidPayload()
        {
            Assert.Throws<InvalidOperationException>(() => CorePacker.Decompress(null));
            Assert.Throws<InvalidOperationException>(() => CorePacker.Decompress(new byte[] { 1, 2, 3 }));
            Assert.Throws<InvalidOperationException>(() => CorePacker.Decompress(new byte[] { 0, 0, 0, 0, 0 }));
            Assert.Throws<InvalidOperationException>(() =>
                CorePacker.Decompress(new byte[] { 4, 0, 0, 0, 0x05, 1, 2, 3, 4 }));
        }

        [Fact]
        public void HashIsDeterministicAndHex()
        {
            byte[] data = { 1, 2, 3, 4 };
            string a = CorePacker.ComputeHash(data);
            string b = CorePacker.ComputeHash(data);
            Assert.Equal(a, b);
            Assert.Matches("^[0-9a-f]{8}$", a);
        }
    }
}
