using System;
using System.Collections.Generic;
using BetterRadio.Api;

namespace BetterRadio
{
    internal sealed class YandexTrack
    {
        public string Id = "";
        public string Title = "";
        public string Artist = "";
        public long DurationMs;
        // Runtime-only: where playback of this queued track starts (radio-style
        // tune-in or resume after switching radios).
        public long StartOffsetMs;
    }

    internal sealed class YandexStream
    {
        public string Url = "";
        public string Extension = "mp3";
    }

    /// <summary>C# implementation of the Yandex Music rotor/track URL API.</summary>
    internal static class YandexMusicApi
    {
        private const string RotorUrl = "https://api.music.yandex.net/rotor/station/user:onyourwave/tracks";
        private const string ClientName = "YandexMusicAndroid/24023621";

        private static Dictionary<string, string> Headers(string token)
        {
            return new Dictionary<string, string>
            {
                { "Authorization", "OAuth " + token },
                { "X-Yandex-Music-Client", ClientName },
                { "User-Agent", "Yandex-Music-Client/24023621" }
            };
        }

        public static string GetJson(string token, string url)
        {
            HttpResponse response = Http.Get(url, Headers(token), 15000);
            if (!response.Ok) throw new Exception(response.Error ?? "HTTP request failed");
            if (!response.IsSuccess)
            {
                string body = response.Body ?? "";
                if (body.Length > 200) body = body.Substring(0, 200);
                throw new Exception("HTTP " + response.StatusCode + ": " + body);
            }
            return response.Body;
        }

        public static List<YandexTrack> FetchRotorBatch(string token)
        {
            string body = GetJson(token, RotorUrl);
            Dictionary<string, object> root = Json.ParseObject(body);
            object error;
            if (root.TryGetValue("error", out error) && error != null)
                throw new Exception("API Error: " + error);
            Dictionary<string, object> result = Json.GetObject(root, "result");
            List<object> sequence = result != null ? Json.GetArray(result, "sequence") : null;
            if (sequence == null) throw new Exception("No sequence in rotor response");

            var tracks = new List<YandexTrack>();
            for (int i = 0; i < sequence.Count; i++)
            {
                var item = sequence[i] as Dictionary<string, object>;
                if (item == null) continue;
                Dictionary<string, object> track = Json.GetObject(item, "track");
                if (track == null) continue;
                var parsed = ParseTrack(track);
                if (parsed != null) tracks.Add(parsed);
            }
            if (tracks.Count == 0) throw new Exception("No tracks in rotor sequence");
            return tracks;
        }

        private static YandexTrack ParseTrack(Dictionary<string, object> track)
        {
            object idObject;
            if (!track.TryGetValue("id", out idObject) || idObject == null) return null;
            string id = idObject.ToString();
            if (string.IsNullOrEmpty(id)) return null;
            var parsed = new YandexTrack
            {
                Id = id,
                Title = Json.GetString(track, "title") ?? "Unknown",
                DurationMs = Json.GetLong(track, "durationMs")
            };
            if (parsed.DurationMs == 0) parsed.DurationMs = Json.GetLong(track, "duration_ms");
            List<object> artists = Json.GetArray(track, "artists");
            if (artists != null)
            {
                var names = new List<string>();
                for (int i = 0; i < artists.Count; i++)
                {
                    var artist = artists[i] as Dictionary<string, object>;
                    if (artist == null) continue;
                    string name = Json.GetString(artist, "name");
                    if (!string.IsNullOrEmpty(name)) names.Add(name);
                }
                parsed.Artist = string.Join(", ", names.ToArray());
            }
            return parsed;
        }

        public static void FillTrackDetails(string token, YandexTrack track)
        {
            if (track == null) return;
            if (!string.IsNullOrEmpty(track.Title) && track.Title != "Unknown" &&
                !string.IsNullOrEmpty(track.Artist) && track.DurationMs > 0) return;
            try
            {
                string body = GetJson(token, "https://api.music.yandex.net/tracks/" + Uri.EscapeDataString(track.Id));
                Dictionary<string, object> root = Json.ParseObject(body);
                List<object> result = Json.GetArray(root, "result");
                if (result == null || result.Count == 0) return;
                var item = result[0] as Dictionary<string, object>;
                if (item == null) return;
                string title = Json.GetString(item, "title");
                if (!string.IsNullOrEmpty(title)) track.Title = title;
                long duration = Json.GetLong(item, "durationMs");
                if (duration == 0) duration = Json.GetLong(item, "duration_ms");
                if (duration > 0) track.DurationMs = duration;
                List<object> artists = Json.GetArray(item, "artists");
                if (artists != null)
                {
                    var names = new List<string>();
                    for (int i = 0; i < artists.Count; i++)
                    {
                        var artist = artists[i] as Dictionary<string, object>;
                        if (artist == null) continue;
                        string name = Json.GetString(artist, "name");
                        if (!string.IsNullOrEmpty(name)) names.Add(name);
                    }
                    if (names.Count > 0) track.Artist = string.Join(", ", names.ToArray());
                }
            }
            catch { }
        }

        public static YandexStream ResolveStream(string token, string trackId)
        {
            string body = GetJson(token,
                "https://api.music.yandex.net/tracks/" + Uri.EscapeDataString(trackId) + "/download-info");
            Dictionary<string, object> json = Json.ParseObject(body);
            List<object> downloads = Json.GetArray(json, "result");
            if (downloads == null) throw new Exception("No download results");

            Dictionary<string, object> chosen = null;
            string chosenCodec = "";
            for (int pass = 0; pass < 2 && chosen == null; pass++)
            {
                for (int i = 0; i < downloads.Count; i++)
                {
                    var item = downloads[i] as Dictionary<string, object>;
                    if (item == null) continue;
                    string codec = Json.GetString(item, "codec") ?? "";
                    if (pass == 0 && codec != "mp3") continue;
                    bool hasLink = !string.IsNullOrEmpty(Json.GetString(item, "directLink")) ||
                                   !string.IsNullOrEmpty(Json.GetString(item, "downloadInfoUrl"));
                    if (!hasLink) continue;
                    chosen = item;
                    chosenCodec = codec;
                    break;
                }
            }
            if (chosen == null) throw new Exception("No downloadable codec in response");

            string direct = Json.GetString(chosen, "directLink");
            if (!string.IsNullOrEmpty(direct))
                return new YandexStream { Url = direct, Extension = ExtensionFromUrl(direct) };

            string infoUrl = Json.GetString(chosen, "downloadInfoUrl");
            if (string.IsNullOrEmpty(infoUrl)) throw new Exception("downloadInfoUrl missing");
            string xml = GetJson(token, infoUrl);
            string host = ExtractXmlTag(xml, "host");
            string path = ExtractXmlTag(xml, "path");
            string ts = ExtractXmlTag(xml, "ts");
            string sig = ExtractXmlTag(xml, "s");
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(path) ||
                string.IsNullOrEmpty(ts) || string.IsNullOrEmpty(sig))
                throw new Exception("Failed to parse download info XML");

            string endpoint = chosenCodec.IndexOf("aac", StringComparison.OrdinalIgnoreCase) >= 0 ? "get-aac" : "get-mp3";
            string pathPart = path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path;
            return new YandexStream
            {
                Url = "https://" + host + "/" + endpoint + "/" + sig + "/" + ts + pathPart,
                Extension = endpoint == "get-aac" ? "aac" : "mp3"
            };
        }

        private static string ExtractXmlTag(string xml, string tag)
        {
            if (string.IsNullOrEmpty(xml)) return null;
            string open = "<" + tag + ">";
            string close = "</" + tag + ">";
            int start = xml.IndexOf(open, StringComparison.Ordinal);
            if (start < 0) return null;
            start += open.Length;
            int end = xml.IndexOf(close, start, StringComparison.Ordinal);
            if (end < 0) return null;
            return xml.Substring(start, end - start).Trim();
        }

        public static string ExtensionFromUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return "mp3";
            string lower = url.ToLowerInvariant();
            if (lower.Contains("get-aac") || lower.Contains(".aac")) return "aac";
            if (lower.Contains(".m4a") || lower.Contains("isomp4")) return "m4a";
            if (lower.Contains(".ogg") || lower.Contains(".oga")) return "ogg";
            if (lower.Contains(".flac")) return "flac";
            if (lower.Contains(".wav")) return "wav";
            return "mp3";
        }
    }
}
