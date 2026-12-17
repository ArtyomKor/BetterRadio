using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BetterRadio.Api;

namespace BetterRadio
{
    internal sealed class YouTubePlaylistItem : ITrack, ITrackHeaders
    {
        public string VideoId = "";
        public string Title = "";
        public string Artist = "";
        public long DurationMs;
        public string Url = "";
        public string Extension = "m4a";
        public long StartOffsetMs = 0;
        public Dictionary<string, string> Headers;

        string ITrack.Id { get { return VideoId; } }
        string ITrack.Title { get { return Title; } }
        string ITrack.Artist { get { return Artist; } }
        string ITrack.Url { get { return Url; } }
        string ITrack.Extension { get { return Extension; } }
        long ITrack.DurationMs { get { return DurationMs; } }
        long ITrack.StartOffsetMs { get { return StartOffsetMs; } }
        Dictionary<string, string> ITrackHeaders.Headers { get { return Headers; } }
    }

    internal sealed class YouTubeStream
    {
        public string Url = "";
        public string Extension = "m4a";
        public string UserAgent = "";
    }

    internal sealed class YouTubeResolvedTrack
    {
        public YouTubeStream Stream = new YouTubeStream();
        public string Title = "";
        public string Artist = "";
        public long DurationMs;
    }

    internal sealed class YouTubeUrlInfo
    {
        public string PlaylistId = "";
        public string VideoId = "";
        public bool IsMix;
        public bool HasPlaylist { get { return !string.IsNullOrEmpty(PlaylistId); } }
    }

    /// <summary>
    /// Minimal C# YouTube client for BetterRadio: parses playlist/mix links,
    /// fetches playlist metadata through InnerTube, and resolves direct audio
    /// URLs through IOS_PRODUCER (with Android VR fallback). No account/cookies needed.
    /// </summary>
    internal static class YouTubeApi
    {
        internal const string WebUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";
        private const string VrUserAgent =
            "com.google.android.apps.youtube.vr.oculus/1.65.10 (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip";
        private const string IosProducerUserAgent =
            "com.google.ios.youtubeproducer/0.147.945 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)";
        private const string WebClientVersion = "2.20240726.00.00";
        private const string VrClientVersion = "1.65.10";
        private const string IosProducerClientVersion = "0.147.945";

        private static readonly object VisitorLock = new object();
        private static string _visitorData = "";

        public static YouTubeUrlInfo ParseUrl(string input)
        {
            var info = new YouTubeUrlInfo();
            if (string.IsNullOrEmpty(input)) return info;
            string text = input.Trim();
            if (text.Length == 0) return info;

            if (text.IndexOf("://", StringComparison.Ordinal) < 0 &&
                text.IndexOf('/') < 0 && text.IndexOf('?') < 0)
            {
                if (text.StartsWith("PL", StringComparison.Ordinal) ||
                    text.StartsWith("RD", StringComparison.Ordinal) ||
                    text.StartsWith("OLAK5uy_", StringComparison.Ordinal) ||
                    text.StartsWith("UU", StringComparison.Ordinal) ||
                    text.StartsWith("LL", StringComparison.Ordinal) ||
                    text.StartsWith("FL", StringComparison.Ordinal))
                {
                    info.PlaylistId = text;
                    info.IsMix = text.StartsWith("RD", StringComparison.Ordinal);
                    if (info.IsMix && text.Length > 13)
                        info.VideoId = text.Substring(2, 11);
                    return info;
                }
                if (text.Length == 11)
                {
                    info.VideoId = text;
                    return info;
                }
                return info;
            }

            Uri uri;
            if (!Uri.TryCreate(text, UriKind.Absolute, out uri))
            {
                if (!Uri.TryCreate("https://" + text, UriKind.Absolute, out uri))
                    return info;
            }
            string host = (uri.Host ?? "").ToLowerInvariant();
            if (host.IndexOf("youtu.be", StringComparison.Ordinal) >= 0)
            {
                string pathId = FirstPathSegment(uri.AbsolutePath);
                if (!string.IsNullOrEmpty(pathId)) info.VideoId = pathId;
            }
            else if (host.IndexOf("youtube.com", StringComparison.Ordinal) < 0)
            {
                return info;
            }
            else
            {
                string path = uri.AbsolutePath ?? "";
                if (path.StartsWith("/shorts/", StringComparison.Ordinal) ||
                    path.StartsWith("/embed/", StringComparison.Ordinal) ||
                    path.StartsWith("/live/", StringComparison.Ordinal))
                {
                    string[] parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2) info.VideoId = parts[1];
                }
            }

            string query = uri.Query ?? "";
            string list = Http.GetQueryParam(query, "list");
            string video = Http.GetQueryParam(query, "v");
            if (!string.IsNullOrEmpty(video)) info.VideoId = video;
            if (!string.IsNullOrEmpty(list))
            {
                info.PlaylistId = list;
                info.IsMix = list.StartsWith("RD", StringComparison.Ordinal) ||
                    Http.GetQueryParam(query, "start_radio") == "1";
            }
            if (info.IsMix && string.IsNullOrEmpty(info.VideoId) && info.PlaylistId.Length > 13)
                info.VideoId = info.PlaylistId.Substring(2, 11);
            return info;
        }

        private static string FirstPathSegment(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string[] parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts[0] : "";
        }

        public static List<YouTubePlaylistItem> FetchPlaylist(string input)
        {
            YouTubeUrlInfo info = ParseUrl(input);
            if (!info.HasPlaylist && string.IsNullOrEmpty(info.VideoId))
                throw new Exception("Unsupported YouTube link");

            var items = new List<YouTubePlaylistItem>();
            var seen = new HashSet<string>();
            if (info.HasPlaylist && info.IsMix && !string.IsNullOrEmpty(info.VideoId))
            {
                FetchMixItems(info, items, seen);
                if (items.Count == 0)
                    FetchBrowsePlaylist(info.PlaylistId, items, seen);
            }
            else if (info.HasPlaylist)
            {
                FetchBrowsePlaylist(info.PlaylistId, items, seen);
                if (items.Count == 0 && !string.IsNullOrEmpty(info.VideoId))
                    FetchMixItems(info, items, seen);
            }
            else
            {
                YouTubeResolvedTrack resolved = ResolveAudio(info.VideoId);
                var item = new YouTubePlaylistItem
                {
                    VideoId = info.VideoId,
                    Title = string.IsNullOrEmpty(resolved.Title) ? info.VideoId : resolved.Title,
                    Artist = resolved.Artist,
                    DurationMs = resolved.DurationMs,
                    Url = resolved.Stream.Url,
                    Extension = resolved.Stream.Extension
                };
                if (!string.IsNullOrEmpty(resolved.Stream.UserAgent))
                {
                    item.Headers = new Dictionary<string, string>
                    {
                        { "User-Agent", resolved.Stream.UserAgent }
                    };
                }
                items.Add(item);
            }
            if (items.Count == 0)
                throw new Exception("No tracks found in playlist/mix");
            return items;
        }

        private static void FetchMixItems(YouTubeUrlInfo info, List<YouTubePlaylistItem> items, HashSet<string> seen)
        {
            var body = new Dictionary<string, object>
            {
                { "context", WebContext() },
                { "videoId", info.VideoId },
                { "playlistId", info.PlaylistId }
            };
            Dictionary<string, object> root = PostInnerTube("next", body, WebUserAgent);
            object listObj = GetPath(root,
                "contents", "twoColumnWatchNextResults", "playlist", "playlist", "contents");
            var list = listObj as List<object>;
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var wrapper = list[i] as Dictionary<string, object>;
                if (wrapper == null) continue;
                var renderer = GetObject(wrapper, "playlistPanelVideoRenderer");
                if (renderer == null) continue;
                AddItem(items, seen, ParsePlaylistPanelRenderer(renderer));
            }
        }

        private static void FetchBrowsePlaylist(string playlistId, List<YouTubePlaylistItem> items, HashSet<string> seen)
        {
            var body = new Dictionary<string, object>
            {
                { "context", WebContext() },
                { "browseId", "VL" + playlistId }
            };
            Dictionary<string, object> root = PostInnerTube("browse", body, WebUserAgent);
            string continuation = CollectBrowseItems(root, items, seen);
            var usedTokens = new HashSet<string>();
            if (!string.IsNullOrEmpty(continuation)) usedTokens.Add(continuation);
            int pages = 0;
            while (!string.IsNullOrEmpty(continuation) && items.Count < 500 && pages < 10)
            {
                pages++;
                var pageBody = new Dictionary<string, object>
                {
                    { "context", WebContext() },
                    { "continuation", continuation }
                };
                root = PostInnerTube("browse", pageBody, WebUserAgent);
                continuation = CollectBrowseItems(root, items, seen);
                if (!string.IsNullOrEmpty(continuation) && !usedTokens.Add(continuation))
                    break;
            }
        }

        private static string CollectBrowseItems(
            Dictionary<string, object> root,
            List<YouTubePlaylistItem> items,
            HashSet<string> seen)
        {
            var tokens = new List<string>();
            object sectionContents = GetPath(root,
                "contents", "twoColumnBrowseResultsRenderer", "tabs", 0,
                "tabRenderer", "content", "sectionListRenderer", "contents");
            if (sectionContents != null)
                WalkBrowseNode(sectionContents, items, seen, tokens);
            if (items.Count == 0)
                WalkBrowseNode(root, items, seen, tokens);
            return tokens.Count > 0 ? tokens[0] : "";
        }

        private static void WalkBrowseNode(
            object node,
            List<YouTubePlaylistItem> items,
            HashSet<string> seen,
            List<string> tokens)
        {
            var list = node as List<object>;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                    WalkBrowseNode(list[i], items, seen, tokens);
                return;
            }
            var dict = node as Dictionary<string, object>;
            if (dict == null) return;

            var playlistVideo = GetObject(dict, "playlistVideoRenderer");
            if (playlistVideo != null)
            {
                AddItem(items, seen, ParsePlaylistVideoRenderer(playlistVideo));
                return;
            }
            var lockup = GetObject(dict, "lockupViewModel");
            if (lockup != null)
            {
                AddItem(items, seen, ParseLockup(lockup));
                return;
            }
            var video = GetObject(dict, "videoRenderer");
            if (video != null)
            {
                AddItem(items, seen, ParseVideoRenderer(video));
                return;
            }
            var continuationItem = GetObject(dict, "continuationItemRenderer");
            if (continuationItem != null)
            {
                object tokenObj = GetPath(continuationItem,
                    "continuationEndpoint", "continuationCommand", "token");
                string token = tokenObj as string;
                if (!string.IsNullOrEmpty(token)) tokens.Add(token);
                return;
            }
            foreach (var pair in dict)
                WalkBrowseNode(pair.Value, items, seen, tokens);
        }

        private static YouTubePlaylistItem ParsePlaylistPanelRenderer(Dictionary<string, object> renderer)
        {
            var item = new YouTubePlaylistItem();
            item.VideoId = GetString(renderer, "videoId");
            item.Title = GetTextObject(GetObject(renderer, "title"));
            item.Artist = FirstRunsText(GetObject(renderer, "longBylineText"));
            if (string.IsNullOrEmpty(item.Artist))
                item.Artist = FirstRunsText(GetObject(renderer, "shortBylineText"));
            item.DurationMs = ParseDurationText(GetTextObject(GetObject(renderer, "lengthText")));
            return item;
        }

        private static YouTubePlaylistItem ParsePlaylistVideoRenderer(Dictionary<string, object> renderer)
        {
            var item = new YouTubePlaylistItem();
            item.VideoId = GetString(renderer, "videoId");
            item.Title = GetTextObject(GetObject(renderer, "title"));
            item.Artist = FirstRunsText(GetObject(renderer, "shortBylineText"));
            if (string.IsNullOrEmpty(item.Artist))
                item.Artist = FirstRunsText(GetObject(renderer, "longBylineText"));
            item.DurationMs = ParseDurationText(GetTextObject(GetObject(renderer, "lengthText")));
            return item;
        }

        private static YouTubePlaylistItem ParseVideoRenderer(Dictionary<string, object> renderer)
        {
            var item = new YouTubePlaylistItem();
            item.VideoId = GetString(renderer, "videoId");
            item.Title = GetTextObject(GetObject(renderer, "title"));
            item.Artist = FirstRunsText(GetObject(renderer, "ownerText"));
            if (string.IsNullOrEmpty(item.Artist))
                item.Artist = FirstRunsText(GetObject(renderer, "shortBylineText"));
            item.DurationMs = ParseDurationText(GetTextObject(GetObject(renderer, "lengthText")));
            return item;
        }

        private static YouTubePlaylistItem ParseLockup(Dictionary<string, object> lockup)
        {
            var item = new YouTubePlaylistItem();
            item.VideoId = GetString(lockup, "contentId");
            if (string.IsNullOrEmpty(item.VideoId)) return item;

            Dictionary<string, object> metadata = FindFirstObjectWithKey(lockup, "lockupMetadataViewModel");
            if (metadata != null)
            {
                item.Title = GetTextObject(GetObject(metadata, "title"));
                if (string.IsNullOrEmpty(item.Title))
                    item.Title = FindFirstTextValue(metadata, "title");
                Dictionary<string, object> rows = FindFirstObjectWithKey(metadata, "metadataParts");
                if (rows == null)
                {
                    // Metadata rows are nested; search for first non-title text content later.
                }
            }
            item.DurationMs = FindLockupDuration(lockup);
            if (string.IsNullOrEmpty(item.Title))
                item.Title = FindAccessibilityLabel(lockup);
            return item;
        }

        private static Dictionary<string, object> FindFirstObjectWithKey(object node, string key)
        {
            var dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                object value;
                if (dict.TryGetValue(key, out value))
                {
                    var found = value as Dictionary<string, object>;
                    if (found != null) return found;
                }
                foreach (var pair in dict)
                {
                    var found = FindFirstObjectWithKey(pair.Value, key);
                    if (found != null) return found;
                }
                return null;
            }
            var list = node as List<object>;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var found = FindFirstObjectWithKey(list[i], key);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static string FindFirstTextValue(object node, string key)
        {
            var dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                object value;
                if (dict.TryGetValue(key, out value))
                {
                    string text = GetTextObject(value as Dictionary<string, object>);
                    if (!string.IsNullOrEmpty(text)) return text;
                    string simple = value as string;
                    if (!string.IsNullOrEmpty(simple)) return simple;
                }
                foreach (var pair in dict)
                {
                    string found = FindFirstTextValue(pair.Value, key);
                    if (!string.IsNullOrEmpty(found)) return found;
                }
                return "";
            }
            var list = node as List<object>;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    string found = FindFirstTextValue(list[i], key);
                    if (!string.IsNullOrEmpty(found)) return found;
                }
            }
            return "";
        }

        private static long FindLockupDuration(Dictionary<string, object> lockup)
        {
            Dictionary<string, object> badge = FindFirstObjectWithKey(lockup, "thumbnailBadgeViewModel");
            if (badge != null)
            {
                string text = GetString(badge, "text");
                long ms = ParseDurationText(text);
                if (ms > 0) return ms;
            }
            string label = FindAccessibilityLabel(lockup);
            if (!string.IsNullOrEmpty(label))
            {
                int idx = label.LastIndexOf(' ');
                if (idx > 0) return ParseDurationText(label.Substring(idx));
            }
            return 0;
        }

        private static string FindAccessibilityLabel(object node)
        {
            Dictionary<string, object> ctx = FindFirstObjectWithKey(node, "accessibilityContext");
            if (ctx != null)
            {
                string label = GetString(ctx, "label");
                if (!string.IsNullOrEmpty(label)) return label;
            }
            return "";
        }

        private static void AddItem(List<YouTubePlaylistItem> items, HashSet<string> seen, YouTubePlaylistItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.VideoId)) return;
            if (!seen.Add(item.VideoId)) return;
            if (string.IsNullOrEmpty(item.Title)) item.Title = item.VideoId;
            items.Add(item);
        }

        public static YouTubeResolvedTrack ResolveAudio(string videoId)
        {
            if (string.IsNullOrEmpty(videoId)) throw new Exception("Empty video id");

            string visitorData = EnsureVisitorData(false);
            string lastError = "";
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt == 2)
                    visitorData = EnsureVisitorData(true);
                // IOS_PRODUCER direct URLs allow range requests past 1 MiB;
                // ANDROID_VR URLs (rqh=1) can return 403 mid-track after the
                // first megabyte, so use IOS_PRODUCER first and keep VR as a
                // fallback.
                bool iosProducer = (attempt % 2) == 0;
                try
                {
                    return ResolveAudioWithClient(videoId, iosProducer, visitorData);
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
            }
            throw new Exception(string.IsNullOrEmpty(lastError)
                ? "Failed to resolve YouTube audio"
                : lastError);
        }

        private static YouTubeResolvedTrack ResolveAudioWithClient(
            string videoId,
            bool iosProducer,
            string visitorData)
        {
            var body = new Dictionary<string, object>
            {
                { "context", PlayerContext(iosProducer, visitorData) },
                { "contentCheckOk", true },
                { "racyCheckOk", true },
                { "videoId", videoId }
            };
            string userAgent = iosProducer ? IosProducerUserAgent : VrUserAgent;
            int clientId = iosProducer ? 92 : 28;
            string clientVersion = iosProducer ? IosProducerClientVersion : VrClientVersion;

            Dictionary<string, object> root = PostInnerTube(
                "player", body, userAgent, clientId, clientVersion, visitorData);
            Dictionary<string, object> status = GetObject(root, "playabilityStatus");
            string statusText = status != null ? GetString(status, "status") : "";
            if (!string.IsNullOrEmpty(statusText) && statusText != "OK")
            {
                string reason = status != null ? GetString(status, "reason") : "";
                throw new Exception("YouTube player status: " + statusText +
                    (string.IsNullOrEmpty(reason) ? "" : " (" + reason + ")"));
            }

            Dictionary<string, object> details = GetObject(root, "videoDetails");
            var result = new YouTubeResolvedTrack();
            if (details != null)
            {
                result.Title = GetString(details, "title");
                result.Artist = GetString(details, "author");
                long seconds = GetLong(details, "lengthSeconds");
                if (seconds > 0) result.DurationMs = seconds * 1000;
            }

            Dictionary<string, object> streaming = GetObject(root, "streamingData");
            List<object> formats = streaming != null ? GetArray(streaming, "adaptiveFormats") : null;
            if (formats == null)
                throw new Exception("No streaming formats in YouTube response");

            // Symphonia is bundled with MP3/AAC/Vorbis only, so pick the best
            // AAC-in-MP4 stream (itag 140 normally) rather than Opus WebM.
            Dictionary<string, object> best = null;
            long bestBitrate = -1;
            for (int i = 0; i < formats.Count; i++)
            {
                var format = formats[i] as Dictionary<string, object>;
                if (format == null) continue;
                string mime = GetString(format, "mimeType");
                string url = GetString(format, "url");
                if (string.IsNullOrEmpty(url)) continue;
                if (!mime.StartsWith("audio/mp4", StringComparison.OrdinalIgnoreCase)) continue;

                long bitrate = GetLong(format, "bitrate");
                if (bitrate <= 0) bitrate = GetLong(format, "averageBitrate");
                if (bitrate > bestBitrate)
                {
                    best = format;
                    bestBitrate = bitrate;
                }
            }
            if (best == null)
                throw new Exception("No direct AAC audio URL in YouTube response");
            string chosenUrl = GetString(best, "url");
            string chosenMime = GetString(best, "mimeType");
            result.Stream = new YouTubeStream
            {
                Url = chosenUrl,
                Extension = chosenMime.StartsWith("audio/mp4", StringComparison.OrdinalIgnoreCase) ? "m4a" : "webm",
                UserAgent = userAgent
            };
            return result;
        }

        private static Dictionary<string, string> BaseHeaders(string userAgent)
        {
            return new Dictionary<string, string>
            {
                { "User-Agent", userAgent },
                { "Accept-Language", Localization.IsRussian ? "ru-RU,ru;q=0.9" : "en-US,en;q=0.9" }
            };
        }

        private static Dictionary<string, object> PostInnerTube(
            string endpoint,
            Dictionary<string, object> body,
            string userAgent,
            int clientId = 0,
            string clientVersion = "",
            string visitorData = "")
        {
            var headers = BaseHeaders(userAgent);
            headers["Origin"] = "https://www.youtube.com";
            headers["Referer"] = "https://www.youtube.com/";
            if (clientId > 0)
            {
                headers["X-Youtube-Client-Name"] = clientId.ToString(CultureInfo.InvariantCulture);
                headers["X-Youtube-Client-Version"] = clientVersion ?? "";
                headers["X-Goog-Api-Format-Version"] = "1";
            }
            if (!string.IsNullOrEmpty(visitorData))
                headers["X-Goog-Visitor-Id"] = visitorData;

            string url = "https://www.youtube.com/youtubei/v1/" + endpoint + "?prettyPrint=false";
            HttpResponse response = Http.Request(
                "POST", url, Json.Serialize(body), "application/json", headers, 20000);
            if (!response.Ok)
                throw new Exception(response.Error ?? "HTTP request failed");
            if (!response.IsSuccess)
            {
                string err = response.Body ?? "";
                if (err.Length > 200) err = err.Substring(0, 200);
                throw new Exception("HTTP " + response.StatusCode + ": " + err);
            }
            Dictionary<string, object> root = Json.ParseObject(response.Body);
            RememberVisitorData(root);
            return root;
        }

        private static Dictionary<string, object> PlayerContext(bool iosProducer, string visitorData)
        {
            var client = new Dictionary<string, object>();
            if (iosProducer)
            {
                client["clientName"] = "IOS_PRODUCER";
                client["clientVersion"] = IosProducerClientVersion;
                client["deviceMake"] = "Apple";
                client["deviceModel"] = "iPhone16,2";
                client["userAgent"] = IosProducerUserAgent;
                client["osName"] = "iPhone";
                client["osVersion"] = "18.3.2.22D82";
            }
            else
            {
                client["clientName"] = "ANDROID_VR";
                client["clientVersion"] = VrClientVersion;
                client["deviceMake"] = "Oculus";
                client["deviceModel"] = "Quest 3";
                client["androidSdkVersion"] = 32L;
                client["userAgent"] = VrUserAgent;
                client["osName"] = "Android";
                client["osVersion"] = "12L";
            }
            client["hl"] = Localization.IsRussian ? "ru" : "en";
            client["gl"] = Localization.IsRussian ? "RU" : "US";
            if (!string.IsNullOrEmpty(visitorData))
                client["visitorData"] = visitorData;
            return new Dictionary<string, object> { { "client", client } };
        }

        private static void RememberVisitorData(Dictionary<string, object> root)
        {
            try
            {
                string value = GetString(GetObject(root, "responseContext"), "visitorData");
                if (string.IsNullOrEmpty(value))
                    value = GetString(GetObject(root, "ytConfigData"), "visitorData");
                if (string.IsNullOrEmpty(value)) return;
                lock (VisitorLock)
                {
                    if (string.IsNullOrEmpty(_visitorData))
                        _visitorData = value;
                }
            }
            catch
            {
            }
        }

        private static string EnsureVisitorData(bool forceRefresh)
        {
            lock (VisitorLock)
            {
                if (!forceRefresh && !string.IsNullOrEmpty(_visitorData))
                    return _visitorData;
                string fetched = FetchVisitorDataFromHomepage();
                if (!string.IsNullOrEmpty(fetched))
                    _visitorData = fetched;
                return _visitorData ?? "";
            }
        }

        private static string FetchVisitorDataFromHomepage()
        {
            try
            {
                Dictionary<string, string> headers = BaseHeaders(WebUserAgent);
                HttpResponse response = Http.Get("https://www.youtube.com/", headers, 20000);
                if (!response.IsSuccess || string.IsNullOrEmpty(response.Body)) return "";
                const string marker = "\"visitorData\":\"";
                int start = response.Body.IndexOf(marker, StringComparison.Ordinal);
                if (start < 0) return "";
                start += marker.Length;
                int end = start;
                while (end < response.Body.Length)
                {
                    char c = response.Body[end];
                    if (c == '"' && (end == start || response.Body[end - 1] != '\\'))
                        break;
                    end++;
                }
                if (end <= start || end >= response.Body.Length) return "";
                string raw = response.Body.Substring(start, end - start);
                try { return Regex.Unescape(raw); }
                catch { return raw; }
            }
            catch
            {
                return "";
            }
        }

        private static Dictionary<string, object> WebContext()
        {
            return new Dictionary<string, object>
            {
                { "client", new Dictionary<string, object>
                    {
                        { "clientName", "WEB" },
                        { "clientVersion", WebClientVersion },
                        { "hl", Localization.IsRussian ? "ru" : "en" },
                        { "gl", Localization.IsRussian ? "RU" : "US" }
                    }
                }
            };
        }

        private static string GetTextObject(Dictionary<string, object> text)
        {
            if (text == null) return "";
            string value = GetString(text, "content");
            if (!string.IsNullOrEmpty(value)) return value;
            value = GetString(text, "simpleText");
            if (!string.IsNullOrEmpty(value)) return value;
            return FirstRunsText(text);
        }

        private static string FirstRunsText(Dictionary<string, object> text)
        {
            if (text == null) return "";
            List<object> runs = GetArray(text, "runs");
            if (runs == null) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < runs.Count; i++)
            {
                var run = runs[i] as Dictionary<string, object>;
                if (run == null) continue;
                string value = GetString(run, "text");
                if (!string.IsNullOrEmpty(value))
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(value);
                }
            }
            return sb.ToString();
        }

        private static long ParseDurationText(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            text = text.Trim();
            if (text.IndexOf(':') >= 0)
            {
                string[] parts = text.Split(':');
                long total = 0;
                for (int i = 0; i < parts.Length; i++)
                {
                    long part;
                    if (!long.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out part))
                        return 0;
                    total = total * 60 + part;
                }
                return total * 1000;
            }
            long result = 0;
            int pos = 0;
            while (pos < text.Length)
            {
                while (pos < text.Length && !char.IsDigit(text[pos])) pos++;
                if (pos >= text.Length) break;
                long value = 0;
                while (pos < text.Length && char.IsDigit(text[pos]))
                {
                    value = value * 10 + (text[pos] - '0');
                    pos++;
                }
                while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
                string rest = text.Substring(pos).ToLowerInvariant();
                if (rest.StartsWith("hour", StringComparison.Ordinal))
                    result += value * 3600000;
                else if (rest.StartsWith("minute", StringComparison.Ordinal))
                    result += value * 60000;
                else if (rest.StartsWith("second", StringComparison.Ordinal))
                    result += value * 1000;
                else
                    result += value * 1000;
            }
            return result;
        }

        private static object GetPath(object current, params object[] parts)
        {
            for (int i = 0; i < parts.Length; i++)
            {
                if (current == null) return null;
                var dict = current as Dictionary<string, object>;
                if (dict != null)
                {
                    string key = parts[i] as string;
                    if (key == null) return null;
                    object next;
                    if (!dict.TryGetValue(key, out next)) return null;
                    current = next;
                    continue;
                }
                var list = current as List<object>;
                if (list != null && parts[i] is int)
                {
                    int index = (int)parts[i];
                    if (index < 0 || index >= list.Count) return null;
                    current = list[index];
                    continue;
                }
                return null;
            }
            return current;
        }

        private static Dictionary<string, object> GetObject(Dictionary<string, object> dict, string key)
        {
            return dict != null ? Json.GetObject(dict, key) : null;
        }

        private static List<object> GetArray(Dictionary<string, object> dict, string key)
        {
            return dict != null ? Json.GetArray(dict, key) : null;
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            return dict != null ? (Json.GetString(dict, key) ?? "") : "";
        }

        private static long GetLong(Dictionary<string, object> dict, string key)
        {
            return dict != null ? Json.GetLong(dict, key) : 0;
        }
    }
}
