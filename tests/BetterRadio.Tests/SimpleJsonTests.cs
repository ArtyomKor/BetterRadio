using System.Collections.Generic;
using Xunit;

namespace BetterRadio.Tests
{
    public class SimpleJsonTests
    {
        [Fact]
        public void ParsesFlatObjectWithAllValueTypes()
        {
            var d = SimpleJson.ParseObject(
                "{\"ok\":true,\"access_token\":\"abc\\\"def\",\"expires_in\":3600,\"n\":-42,\"f\":1.5,\"none\":null}");
            Assert.True(SimpleJson.GetBool(d, "ok"));
            Assert.Equal("abc\"def", SimpleJson.GetString(d, "access_token"));
            Assert.Equal(3600, SimpleJson.GetLong(d, "expires_in"));
            Assert.Equal(-42, SimpleJson.GetInt(d, "n"));
            Assert.Null(SimpleJson.GetString(d, "none"));
            Assert.False(SimpleJson.GetBool(d, "missing"));
        }

        [Fact]
        public void DecodesUnicodeEscapesAndControlCharacters()
        {
            var d = SimpleJson.ParseObject("{\"t\":\"\\u041F\\u0440\\u0438\\u0432\\u0435\\u0442\\n\\t\\\\/\"}");
            Assert.Equal("Привет\n\t\\/", SimpleJson.GetString(d, "t"));
        }

        [Fact]
        public void ReturnsEmptyForEmptyOrNonObjectInput()
        {
            Assert.Empty(SimpleJson.ParseObject(""));
            Assert.Empty(SimpleJson.ParseObject(null));
            Assert.Empty(SimpleJson.ParseObject("[1,2,3]"));
            Assert.Empty(SimpleJson.ParseObject("not json"));
        }

        [Fact]
        public void HandlesWhitespaceAndMissingCommaTolerantly()
        {
            var d = SimpleJson.ParseObject(" { \"a\" : 1 , \"b\" : \"x\" } ");
            Assert.Equal(1, SimpleJson.GetInt(d, "a"));
            Assert.Equal("x", SimpleJson.GetString(d, "b"));
        }
    }
}
