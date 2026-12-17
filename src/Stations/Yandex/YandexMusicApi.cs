using System;
using System.Collections.Generic;
using System.Globalization;
using BetterRadio.Api;

namespace BetterRadio
{
    internal sealed class YandexTrack : ITrack, ITrackHeaders
    {
        public string Id = "";
        public string AlbumId = "";
        public string Title = "";
        public string Artist = "";
        public long DurationMs;
        public string Url = "";
        public string Extension = "mp3";
        public string CoverUrl = "";
        public string BatchId = "";
        public string Source = YandexMusicApi.WaveSource;
        public Dictionary<string, string> Headers = new Dictionary<string, string>
        {
            { "User-Agent", "Yandex-Music-Client/24023621" }
        };

        public string Key
        {
            get { return Id + ":" + (AlbumId ?? ""); }
        }

        string ITrack.Id { get { return Id; } }
        string ITrack.Title { get { return Title; } }
        string ITrack.Artist { get { return Artist; } }
        string ITrack.Url { get { return Url; } }
        string ITrack.Extension { get { return Extension; } }
        long ITrack.DurationMs { get { return DurationMs; } }
        long ITrack.StartOffsetMs { get { return 0; } }
        Dictionary<string, string> ITrackHeaders.Headers { get { return Headers; } }
    }

    internal sealed class YandexRotorBatch
    {
        public string RadioSessionId = "";
        public string BatchId = "";
        public List<YandexTrack> Tracks = new List<YandexTrack>();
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
        private const string SessionNewUrl = "https://api.music.yandex.net/rotor/session/new";
        private const string SessionTracksBase = "https://api.music.yandex.net/rotor/session/";
        private const string ClientName = "YandexMusicAndroid/24023621";
        private const string WebClientName = "YandexMusicWebNext/1.0.0";
        private const string WebUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 YaBrowser/26.11.0.0 Safari/537.36";
        internal const string WaveSource = "web-wave_landing_screen-radio-wheel-default";
        internal const string WaveEntityId = "user:onyourwave";
        internal const string WaveEntityType = "RADIO";

        private static Dictionary<string, string> Headers(string token)
        {
            return new Dictionary<string, string>
            {
                { "Authorization", "OAuth " + token },
                { "X-Yandex-Music-Client", ClientName },
                { "User-Agent", "Yandex-Music-Client/24023621" }
            };
        }

        private static Dictionary<string, string> WebHeaders(string token)
        {
            return new Dictionary<string, string>
            {
                { "Authorization", "OAuth " + token },
                { "X-Yandex-Music-Client", WebClientName },
                { "X-Requested-With", "XMLHttpRequest" },
                { "User-Agent", WebUserAgent },
                { "Origin", "https://music.yandex.ru" },
                { "Referer", "https://music.yandex.ru/" }
            };
        }

        private static string CheckResponse(HttpResponse response)
        {
            if (!response.Ok) throw new Exception(response.Error ?? "HTTP request failed");
            if (!response.IsSuccess)
            {
                string body = response.Body ?? "";
                if (body.Length > 200) body = body.Substring(0, 200);
                throw new Exception("HTTP " + response.StatusCode + ": " + body);
            }
            return response.Body ?? "";
        }

        private static string GetJson(string token, string url)
        {
            return CheckResponse(Http.Get(url, Headers(token), 15000));
        }

        private static string PostJsonWeb(string token, string url, string body)
        {
            HttpResponse response = Http.Request(
                "POST", url, body ?? "", "application/json", WebHeaders(token), 20000);
            return CheckResponse(response);
        }

        private static Dictionary<string, object> UnwrapResult(string body)
        {
            Dictionary<string, object> root = Json.ParseObject(body);
            Dictionary<string, object> result = Json.GetObject(root, "result");
            return result ?? root;
        }

        private static YandexRotorBatch CreateRotorSession(string token)
        {
            var body = new Dictionary<string, object>
            {
                { "seeds", new List<object> { WaveEntityId } },
                { "includeTracksInResponse", true },
                { "includeWaveModel", true },
                { "interactive", true }
            };
            string text = PostJsonWeb(token, SessionNewUrl, Json.Serialize(body));
            return ParseRotorBatch(UnwrapResult(text));
        }

        private static YandexRotorBatch FetchRotorSessionTracks(
            string token,
            string sessionId,
            IList<string> queueKeys)
        {
            if (string.IsNullOrEmpty(sessionId)) throw new Exception("Missing rotor session id");
            var queue = new List<object>();
            if (queueKeys != null)
            {
                for (int i = 0; i < queueKeys.Count; i++)
                {
                    if (!string.IsNullOrEmpty(queueKeys[i])) queue.Add(queueKeys[i]);
                }
            }
            var body = new Dictionary<string, object>
            {
                { "queue", queue },
                { "feedbacks", new List<object>() }
            };
            string url = SessionTracksBase + Uri.EscapeDataString(sessionId) + "/tracks";
            string text = PostJsonWeb(token, url, Json.Serialize(body));
            return ParseRotorBatch(UnwrapResult(text));
        }

        public static YandexRotorBatch FetchRotorTracks(
            string token,
            string sessionId,
            IList<string> queueKeys)
        {
            return string.IsNullOrEmpty(sessionId)
                ? CreateRotorSession(token)
                : FetchRotorSessionTracks(token, sessionId, queueKeys);
        }

        public static List<YandexTrack> FetchRotorBatch(string token)
        {
            string body = GetJson(token, RotorUrl);
            Dictionary<string, object> root = Json.ParseObject(body);
            object error;
            if (root.TryGetValue("error", out error) && error != null)
                throw new Exception("API Error: " + error);
            Dictionary<string, object> result = Json.GetObject(root, "result") ?? root;
            return ParseRotorBatch(result).Tracks;
        }

        private static YandexRotorBatch ParseRotorBatch(Dictionary<string, object> result)
        {
            if (result == null) throw new Exception("Empty rotor response");
            var batch = new YandexRotorBatch
            {
                RadioSessionId = Json.GetString(result, "radioSessionId") ?? "",
                BatchId = Json.GetString(result, "batchId") ?? ""
            };
            List<object> sequence = Json.GetArray(result, "sequence");
            if (sequence == null) throw new Exception("No sequence in rotor response");
            for (int i = 0; i < sequence.Count; i++)
            {
                var item = sequence[i] as Dictionary<string, object>;
                if (item == null) continue;
                Dictionary<string, object> track = Json.GetObject(item, "track");
                if (track == null) continue;
                var parsed = ParseTrack(track, batch.BatchId, WaveSource);
                if (parsed != null) batch.Tracks.Add(parsed);
            }
            if (batch.Tracks.Count == 0) throw new Exception("No tracks in rotor sequence");
            return batch;
        }

        private static YandexTrack ParseTrack(
            Dictionary<string, object> track,
            string batchId,
            string source)
        {
            object idObject;
            if (!track.TryGetValue("id", out idObject) || idObject == null) return null;
            string id = idObject.ToString();
            if (string.IsNullOrEmpty(id)) return null;
            var parsed = new YandexTrack
            {
                Id = id,
                Title = Json.GetString(track, "title") ?? "Unknown",
                DurationMs = Json.GetLong(track, "durationMs"),
                BatchId = batchId ?? "",
                Source = string.IsNullOrEmpty(source) ? WaveSource : source
            };
            if (parsed.DurationMs == 0) parsed.DurationMs = Json.GetLong(track, "duration_ms");
            List<object> albums = Json.GetArray(track, "albums");
            if (albums != null && albums.Count > 0)
            {
                var album = albums[0] as Dictionary<string, object>;
                if (album != null)
                {
                    object albumId;
                    if (album.TryGetValue("id", out albumId) && albumId != null)
                        parsed.AlbumId = albumId.ToString();
                }
            }
            string cover = Json.GetString(track, "coverUri");
            if (string.IsNullOrEmpty(cover))
            {
                Dictionary<string, object> coverObj = Json.GetObject(track, "cover");
                if (coverObj != null) cover = Json.GetString(coverObj, "uri");
            }
            parsed.CoverUrl = cover ?? "";
            parsed.Artist = ParseArtists(track);
            return parsed;
        }

        private static string ParseArtists(Dictionary<string, object> track)
        {
            List<object> artists = Json.GetArray(track, "artists");
            if (artists == null) return "";
            var names = new List<string>();
            for (int i = 0; i < artists.Count; i++)
            {
                var artist = artists[i] as Dictionary<string, object>;
                if (artist == null) continue;
                string name = Json.GetString(artist, "name");
                if (!string.IsNullOrEmpty(name)) names.Add(name);
            }
            return string.Join(", ", names.ToArray());
        }

        private static void FillTrackDetails(string token, YandexTrack track)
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
                string artist = ParseArtists(item);
                if (!string.IsNullOrEmpty(artist)) track.Artist = artist;
            }
            catch { }
        }

        public static YandexTrack ResolveTrackForPlayback(string token, ITrack track)
        {
            if (track == null || string.IsNullOrEmpty(track.Id)) return null;
            var source = track as YandexTrack;
            var detail = new YandexTrack
            {
                Id = track.Id,
                AlbumId = source != null ? source.AlbumId : "",
                Title = track.Title ?? "",
                Artist = track.Artist ?? "",
                DurationMs = track.DurationMs,
                CoverUrl = source != null ? source.CoverUrl : "",
                BatchId = source != null ? source.BatchId : "",
                Source = source != null && !string.IsNullOrEmpty(source.Source)
                    ? source.Source : WaveSource
            };
            FillTrackDetails(token, detail);
            YandexStream stream = ResolveStream(token, detail.Id);
            detail.Url = stream.Url;
            detail.Extension = stream.Extension;
            return detail;
        }

        private static YandexStream ResolveStream(string token, string trackId)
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

        private static string ExtensionFromUrl(string url)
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
