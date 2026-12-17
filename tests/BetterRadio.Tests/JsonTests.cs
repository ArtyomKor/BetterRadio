using System.Collections.Generic;
using BetterRadio.Api;
using Xunit;

namespace BetterRadio.Tests
{
    public class JsonTests
    {
        [Fact]
        public void ParsesObjectsArraysAndScalars()
        {
            string json = "{\"kind\":\"playlist\",\"id\":42,\"ok\":true,\"ratio\":1.5," +
                          "\"items\":[{\"id\":1,\"title\":\"One\"},null,\"two\"],\"missing\":null}";
            Dictionary<string, object> root = Json.ParseObject(json);
            Assert.Equal("playlist", Json.GetString(root, "kind"));
            Assert.Equal(42, Json.GetLong(root, "id"));
            Assert.True(Json.GetBool(root, "ok"));
            Assert.Equal(1.5, Json.GetDouble(root, "ratio"));
            Assert.Null(Json.GetObject(root, "missing"));

            List<object> items = Json.GetArray(root, "items");
            Assert.Equal(3, items.Count);
            var first = (Dictionary<string, object>)items[0];
            Assert.Equal(1, Json.GetLong(first, "id"));
            Assert.Equal("One", Json.GetString(first, "title"));
            Assert.Null(items[1]);
            Assert.Equal("two", items[2]);
        }

        [Fact]
        public void ParsesUnicodeEscapes()
        {
            Dictionary<string, object> root = Json.ParseObject("{\"s\":\"\\u041f\\u0440\\u0438\\u0432\\u0435\\u0442 \\\"x\\\"\"}");
            Assert.Equal("Привет \"x\"", Json.GetString(root, "s"));
        }

        [Fact]
        public void SerializesAndRoundTrips()
        {
            var source = new Dictionary<string, object>
            {
                { "name", "Test \"quoted\"\nline" },
                { "count", 3L },
                { "ratio", 2.25 },
                { "ok", true },
                { "none", null },
                { "list", new List<object> { 1L, "two", false } },
                { "obj", new Dictionary<string, object> { { "x", 1L } } }
            };
            string json = Json.Serialize(source);
            Dictionary<string, object> parsed = Json.ParseObject(json);
            Assert.Equal("Test \"quoted\"\nline", Json.GetString(parsed, "name"));
            Assert.Equal(3, Json.GetLong(parsed, "count"));
            Assert.Equal(2.25, Json.GetDouble(parsed, "ratio"));
            Assert.True(Json.GetBool(parsed, "ok"));
            Assert.Null(Json.ParseObject(json)["none"]);
            Assert.Equal(3, Json.GetArray(parsed, "list").Count);
            Assert.Equal(1, Json.GetLong(Json.GetObject(parsed, "obj"), "x"));
        }

        [Fact]
        public void InvalidInputReturnsEmptyContainers()
        {
            Assert.Empty(Json.ParseObject("not json"));
            Assert.Empty(Json.ParseObject(""));
            Assert.Empty(Json.ParseObject(null));
            Assert.Empty(Json.ParseObject("[1,2,3]"));
            Assert.Empty(Json.ParseArray("[broken"));
            Assert.Null(Json.Parse(""));
        }
    }
}
