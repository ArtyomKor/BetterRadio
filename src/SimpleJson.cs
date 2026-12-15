using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BetterRadio
{
    /// <summary>
    /// Minimal JSON object parser (strings, numbers, bool, null) for .NET 3.5,
    /// where JsonUtility and modern JSON libraries are unavailable.
    /// </summary>
    internal static class SimpleJson
    {
        public static Dictionary<string, object> ParseObject(string json)
        {
            var result = new Dictionary<string, object>();
            if (string.IsNullOrEmpty(json)) return result;

            int i = 0, n = json.Length;
            SkipWs(json, ref i);
            if (i >= n || json[i] != '{') return result;
            i++;

            while (i < n)
            {
                SkipWs(json, ref i);
                if (i < n && json[i] == '}') break;
                if (i < n && json[i] == ',') { i++; continue; }

                string key = ReadString(json, ref i);
                SkipWs(json, ref i);
                if (i < n && json[i] == ':') i++;
                SkipWs(json, ref i);
                object value = ReadValue(json, ref i);

                if (key != null) result[key] = value;
            }
            return result;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private static string ReadString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return null;
            i++;
            var sb = new StringBuilder();
            while (i < s.Length && s[i] != '"')
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char c = s[i + 1];
                    switch (c)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (i + 5 < s.Length)
                            {
                                string hex = s.Substring(i + 2, 4);
                                int code;
                                if (int.TryParse(hex, NumberStyles.HexNumber,
                                                 CultureInfo.InvariantCulture, out code))
                                    sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(c); break;
                    }
                    i += 2;
                }
                else { sb.Append(s[i]); i++; }
            }
            if (i < s.Length) i++;
            return sb.ToString();
        }

        private static object ReadValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '"') return ReadString(s, ref i);
            if (c == 't' && i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (c == 'f' && i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
            if (c == 'n' && i + 4 <= s.Length && s.Substring(i, 4) == "null") { i += 4; return null; }

            int start = i;
            if (c == '-') i++;
            while (i < s.Length &&
                   (char.IsDigit(s[i]) || s[i] == '.' || s[i] == 'e' ||
                    s[i] == 'E' || s[i] == '+' || s[i] == '-')) i++;
            string num = s.Substring(start, i - start);
            long lv;
            if (long.TryParse(num, out lv)) return lv;
            double dv;
            if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                return dv;
            return null;
        }

        // ---- typed getters ----
        public static string GetString(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) ? v as string : null;
        }
        public static long GetLong(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt64(v); } catch { return 0; }
        }
        public static int GetInt(Dictionary<string, object> d, string key)
        {
            return (int)GetLong(d, key);
        }
        public static bool GetBool(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v)) return false;
            return v is bool && (bool)v;
        }
    }
}