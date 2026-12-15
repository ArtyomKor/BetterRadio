using System.Collections.Generic;
using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>
    /// Backwards-compatible internal facade over the public
    /// <see cref="BetterRadio.Api.Json"/> parser.
    /// </summary>
    internal static class SimpleJson
    {
        public static Dictionary<string, object> ParseObject(string json)
        {
            return Json.ParseObject(json);
        }

        public static string GetString(Dictionary<string, object> d, string key)
        {
            return Json.GetString(d, key);
        }

        public static long GetLong(Dictionary<string, object> d, string key)
        {
            return Json.GetLong(d, key);
        }

        public static int GetInt(Dictionary<string, object> d, string key)
        {
            return Json.GetInt(d, key);
        }

        public static bool GetBool(Dictionary<string, object> d, string key)
        {
            return Json.GetBool(d, key);
        }

        public static Dictionary<string, object> GetObject(Dictionary<string, object> d, string key)
        {
            return Json.GetObject(d, key);
        }

        public static List<object> GetArray(Dictionary<string, object> d, string key)
        {
            return Json.GetArray(d, key);
        }
    }
}
