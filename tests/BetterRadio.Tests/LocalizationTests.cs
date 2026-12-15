using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace BetterRadio.Tests
{
    public class LocalizationTests
    {
        private static Dictionary<string, string> ReadTable(string fieldName)
        {
            FieldInfo field = typeof(Localization).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(field);
            return (Dictionary<string, string>)field.GetValue(null);
        }

        [Fact]
        public void EnglishAndRussianTablesHaveSameKeys()
        {
            Dictionary<string, string> en = ReadTable("En");
            Dictionary<string, string> ru = ReadTable("Ru");
            foreach (string key in en.Keys)
            {
                Assert.True(ru.ContainsKey(key), "Missing Russian translation for key: " + key);
                Assert.False(string.IsNullOrEmpty(en[key]), "Empty English text for key: " + key);
                Assert.False(string.IsNullOrEmpty(ru[key]), "Empty Russian text for key: " + key);
            }
            foreach (string key in ru.Keys)
                Assert.True(en.ContainsKey(key), "Missing English text for key: " + key);
        }

        [Fact]
        public void PlaceholdersMatchBetweenLanguages()
        {
            Dictionary<string, string> en = ReadTable("En");
            Dictionary<string, string> ru = ReadTable("Ru");
            foreach (var pair in en)
            {
                string ruText;
                if (!ru.TryGetValue(pair.Key, out ruText)) continue;
                int enCount = CountPlaceholders(pair.Value);
                int ruCount = CountPlaceholders(ruText);
                Assert.True(enCount == ruCount,
                    "Placeholder mismatch for '" + pair.Key + "': EN=" + enCount + " RU=" + ruCount);
            }
        }

        [Fact]
        public void CommonKeysAreAvailable()
        {
            string[] keys =
            {
                "mod_description", "mod_description_msc", "mod_description_mwc",
                "settings_header_services", "settings_header_radio",
                "now_playing_empty", "stream_error", "settings_skip_track",
                "yandex_name", "spotify_name", "spotify_premium_signin_button"
            };
            foreach (string key in keys)
            {
                string value = Localization.Get(key);
                Assert.False(string.IsNullOrEmpty(value));
                Assert.NotEqual(key, value);
            }
        }

        private static int CountPlaceholders(string text)
        {
            int count = 0;
            for (int i = 0; i + 2 < text.Length; i++)
            {
                if (text[i] == '{' && char.IsDigit(text[i + 1]) && text[i + 2] == '}')
                    count++;
            }
            return count;
        }
    }
}
