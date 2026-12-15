using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace BetterRadio.Api
{
    /// <summary>Snapshot of a stored HTTP cookie.</summary>
    public sealed class HttpCookie
    {
        public string Name { get; internal set; }
        public string Value { get; internal set; }
        public string Domain { get; internal set; }
        public string Path { get; internal set; }
        public DateTime? ExpiresUtc { get; internal set; }
        public bool Secure { get; internal set; }
        public bool HttpOnly { get; internal set; }
        public bool HostOnly { get; internal set; }
        internal long Sequence { get; set; }

        public bool IsExpired
        {
            get { return ExpiresUtc.HasValue && ExpiresUtc.Value <= DateTime.UtcNow; }
        }
    }

    /// <summary>
    /// Thread-safe cookie jar for station modules. Parses Set-Cookie headers,
    /// sends matching Cookie headers (domain/path/secure/expiry rules), and can
    /// persist cookies to a JSON file between game sessions.
    /// </summary>
    public sealed class CookieJar
    {
        private const int MaxCookies = 1024;
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly object _lock = new object();
        private readonly List<HttpCookie> _cookies = new List<HttpCookie>();
        private long _sequence;

        /// <summary>Number of non-expired cookies in the jar.</summary>
        public int Count
        {
            get
            {
                lock (_lock)
                {
                    PurgeExpiredLocked(DateTime.UtcNow);
                    return _cookies.Count;
                }
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _cookies.Clear();
                _sequence = 0;
            }
        }

        /// <summary>
        /// Parses one or more Set-Cookie header values received from requestUrl
        /// and stores/deletes cookies accordingly.
        /// </summary>
        public void SetFromResponse(string requestUrl, IEnumerable<string> setCookieHeaders)
        {
            if (setCookieHeaders == null) return;
            string host;
            string requestPath;
            bool requestSecure;
            if (!TryParseUrl(requestUrl, out host, out requestPath, out requestSecure))
                return;

            var headers = new List<string>();
            foreach (string header in setCookieHeaders)
            {
                if (!string.IsNullOrEmpty(header))
                    headers.Add(header);
            }
            if (headers.Count == 0) return;

            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                PurgeExpiredLocked(now);
                for (int i = 0; i < headers.Count; i++)
                {
                    SetCookieHeaderLocked(host, requestPath, requestSecure, headers[i], now);
                }
            }
        }

        /// <summary>Stores a single Set-Cookie header received from requestUrl.</summary>
        public void Set(string requestUrl, string setCookieHeader)
        {
            if (string.IsNullOrEmpty(setCookieHeader)) return;
            SetFromResponse(requestUrl, new string[] { setCookieHeader });
        }

        /// <summary>
        /// Adds or replaces a cookie manually. Pass null for expiresUtc for a
        /// session cookie. Domain values without a leading dot match subdomains.
        /// </summary>
        public void SetCookie(
            string name,
            string value,
            string domain,
            string path,
            DateTime? expiresUtc,
            bool secure,
            bool httpOnly)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (string.IsNullOrEmpty(domain)) return;
            string normalizedDomain = domain.Trim().TrimStart('.').ToLowerInvariant();
            if (normalizedDomain.Length == 0) return;
            if (string.IsNullOrEmpty(path) || path[0] != '/') path = "/";
            DateTime? normalizedExpiry = null;
            if (expiresUtc.HasValue)
                normalizedExpiry = ToUtc(expiresUtc.Value);

            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                PurgeExpiredLocked(now);
                RemoveKeyLocked(name, normalizedDomain, path);
                if (normalizedExpiry.HasValue && normalizedExpiry.Value <= now)
                    return;
                var cookie = new HttpCookie
                {
                    Name = name,
                    Value = value ?? "",
                    Domain = normalizedDomain,
                    Path = path,
                    ExpiresUtc = normalizedExpiry,
                    Secure = secure,
                    HttpOnly = httpOnly,
                    HostOnly = false
                };
                StoreLocked(cookie);
            }
        }

        /// <summary>
        /// Returns the Cookie request header value ("a=1; b=2") for url, or an
        /// empty string when no cookies match. Also supports ws:// and wss:// URLs.
        /// </summary>
        public string GetCookieHeader(string url)
        {
            List<HttpCookie> matched = FindMatching(url);
            if (matched.Count == 0) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < matched.Count; i++)
            {
                if (i > 0) sb.Append("; ");
                sb.Append(matched[i].Name);
                sb.Append('=');
                sb.Append(matched[i].Value ?? "");
            }
            return sb.ToString();
        }

        /// <summary>Returns snapshots of all cookies that would be sent to url.</summary>
        public List<HttpCookie> GetCookies(string url)
        {
            List<HttpCookie> matched = FindMatching(url);
            var result = new List<HttpCookie>(matched.Count);
            for (int i = 0; i < matched.Count; i++)
                result.Add(CloneCookie(matched[i]));
            return result;
        }

        /// <summary>Returns snapshots of all non-expired cookies.</summary>
        public List<HttpCookie> GetAll()
        {
            lock (_lock)
            {
                PurgeExpiredLocked(DateTime.UtcNow);
                var result = new List<HttpCookie>(_cookies.Count);
                for (int i = 0; i < _cookies.Count; i++)
                    result.Add(CloneCookie(_cookies[i]));
                return result;
            }
        }

        public bool Remove(string name, string domain, string path)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string normalizedDomain = (domain ?? "").Trim().TrimStart('.').ToLowerInvariant();
            if (string.IsNullOrEmpty(path)) path = "/";
            lock (_lock)
            {
                bool removed = false;
                for (int i = _cookies.Count - 1; i >= 0; i--)
                {
                    HttpCookie c = _cookies[i];
                    if (c.Name == name &&
                        (normalizedDomain.Length == 0 || c.Domain == normalizedDomain) &&
                        c.Path == path)
                    {
                        _cookies.RemoveAt(i);
                        removed = true;
                    }
                }
                return removed;
            }
        }

        /// <summary>Removes expired cookies and returns how many were removed.</summary>
        public int RemoveExpired()
        {
            lock (_lock)
            {
                return PurgeExpiredLocked(DateTime.UtcNow);
            }
        }

        /// <summary>Saves all non-expired cookies to a JSON file (UTF-8).</summary>
        public void Save(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var items = new List<object>();
            lock (_lock)
            {
                PurgeExpiredLocked(DateTime.UtcNow);
                for (int i = 0; i < _cookies.Count; i++)
                {
                    HttpCookie c = _cookies[i];
                    var item = new Dictionary<string, object>();
                    item["name"] = c.Name;
                    item["value"] = c.Value ?? "";
                    item["domain"] = c.Domain;
                    item["path"] = c.Path;
                    item["secure"] = c.Secure;
                    item["http_only"] = c.HttpOnly;
                    item["host_only"] = c.HostOnly;
                    item["expires"] = c.ExpiresUtc.HasValue ? ToUnixSeconds(c.ExpiresUtc.Value) : 0L;
                    items.Add(item);
                }
            }
            string json = Json.Serialize(items);
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }

        /// <summary>
        /// Replaces the jar's contents with cookies from a file written by Save.
        /// Returns false if the file is missing or not a cookie array.
        /// </summary>
        public bool Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            string text;
            try
            {
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch
            {
                return false;
            }
            object parsed = Json.Parse(text);
            var array = parsed as List<object>;
            if (array == null) return false;

            var loaded = new List<HttpCookie>();
            var seen = new HashSet<string>();
            for (int i = 0; i < array.Count; i++)
            {
                var item = array[i] as Dictionary<string, object>;
                if (item == null) continue;
                string name = Json.GetString(item, "name");
                string domain = Json.GetString(item, "domain");
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(domain)) continue;
                string value = Json.GetString(item, "value") ?? "";
                string cookiePath = Json.GetString(item, "path");
                if (string.IsNullOrEmpty(cookiePath) || cookiePath[0] != '/') cookiePath = "/";
                long expires = Json.GetLong(item, "expires");
                DateTime? expiresUtc = expires > 0
                    ? (DateTime?)UnixEpoch.AddSeconds(expires)
                    : null;
                var cookie = new HttpCookie
                {
                    Name = name,
                    Value = value,
                    Domain = domain.Trim().TrimStart('.').ToLowerInvariant(),
                    Path = cookiePath,
                    ExpiresUtc = expiresUtc,
                    Secure = Json.GetBool(item, "secure"),
                    HttpOnly = Json.GetBool(item, "http_only"),
                    HostOnly = Json.GetBool(item, "host_only")
                };
                string key = cookie.Name + "\n" + cookie.Domain + "\n" + cookie.Path;
                if (!seen.Add(key)) continue;
                loaded.Add(cookie);
            }

            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                _cookies.Clear();
                _sequence = 0;
                for (int i = 0; i < loaded.Count; i++)
                {
                    HttpCookie cookie = loaded[i];
                    if (cookie.ExpiresUtc.HasValue && cookie.ExpiresUtc.Value <= now) continue;
                    cookie.Sequence = ++_sequence;
                    _cookies.Add(cookie);
                }
            }
            return true;
        }

        private List<HttpCookie> FindMatching(string url)
        {
            string host;
            string requestPath;
            bool requestSecure;
            var matched = new List<HttpCookie>();
            if (!TryParseUrl(url, out host, out requestPath, out requestSecure))
                return matched;

            lock (_lock)
            {
                DateTime now = DateTime.UtcNow;
                PurgeExpiredLocked(now);
                for (int i = 0; i < _cookies.Count; i++)
                {
                    HttpCookie c = _cookies[i];
                    if (c.Secure && !requestSecure) continue;
                    if (!DomainMatches(host, c.Domain, !c.HostOnly)) continue;
                    if (!PathMatches(requestPath, c.Path)) continue;
                    matched.Add(c);
                }
            }
            matched.Sort(delegate(HttpCookie a, HttpCookie b)
            {
                int byPath = b.Path.Length.CompareTo(a.Path.Length);
                if (byPath != 0) return byPath;
                return a.Sequence.CompareTo(b.Sequence);
            });
            return matched;
        }

        private void SetCookieHeaderLocked(
            string requestHost,
            string requestPath,
            bool requestSecure,
            string header,
            DateTime now)
        {
            string text = header.Trim();
            if (text.Length == 0) return;
            string[] parts = text.Split(';');
            string pair = parts[0].Trim();
            int eq = pair.IndexOf('=');
            if (eq <= 0) return;
            string name = pair.Substring(0, eq).Trim();
            string value = pair.Substring(eq + 1).Trim();
            if (name.Length == 0) return;
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                value = value.Substring(1, value.Length - 2);

            string domainAttr = null;
            string pathAttr = null;
            bool secure = false;
            bool httpOnly = false;
            DateTime? expiresUtc = null;
            bool hasExpires = false;
            bool hasMaxAge = false;
            long maxAgeSeconds = 0;

            for (int i = 1; i < parts.Length; i++)
            {
                string attr = parts[i].Trim();
                if (attr.Length == 0) continue;
                int attrEq = attr.IndexOf('=');
                string attrName = (attrEq >= 0 ? attr.Substring(0, attrEq) : attr).Trim().ToLowerInvariant();
                string attrValue = attrEq >= 0 ? attr.Substring(attrEq + 1).Trim() : "";
                if (attrName == "domain")
                {
                    domainAttr = attrValue.TrimStart('.').ToLowerInvariant();
                }
                else if (attrName == "path")
                {
                    if (attrValue.Length > 0 && attrValue[0] == '/')
                        pathAttr = attrValue;
                }
                else if (attrName == "secure")
                {
                    secure = true;
                }
                else if (attrName == "httponly")
                {
                    httpOnly = true;
                }
                else if (attrName == "max-age")
                {
                    long seconds;
                    if (long.TryParse(attrValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
                    {
                        hasMaxAge = true;
                        maxAgeSeconds = seconds;
                    }
                }
                else if (attrName == "expires")
                {
                    DateTime parsed;
                    if (TryParseCookieDate(attrValue, out parsed))
                    {
                        hasExpires = true;
                        expiresUtc = parsed;
                    }
                }
            }

            string domain;
            bool hostOnly;
            if (!string.IsNullOrEmpty(domainAttr))
            {
                domain = domainAttr;
                if (!DomainMatches(requestHost, domain, true)) return;
                hostOnly = false;
            }
            else
            {
                domain = requestHost;
                hostOnly = true;
            }

            if (secure && !requestSecure) return;

            string path = pathAttr ?? DefaultPath(requestPath);

            if (hasMaxAge)
            {
                DateTime maxAgeExpiry;
                try
                {
                    maxAgeExpiry = now.AddSeconds(maxAgeSeconds);
                }
                catch
                {
                    maxAgeExpiry = maxAgeSeconds > 0 ? DateTime.MaxValue : DateTime.MinValue;
                }
                expiresUtc = DateTime.SpecifyKind(maxAgeExpiry, DateTimeKind.Utc);
                hasExpires = true;
            }

            RemoveKeyLocked(name, domain, path);
            if (hasExpires && expiresUtc.HasValue && expiresUtc.Value <= now)
                return;

            var cookie = new HttpCookie
            {
                Name = name,
                Value = value,
                Domain = domain,
                Path = path,
                ExpiresUtc = hasExpires ? expiresUtc : null,
                Secure = secure,
                HttpOnly = httpOnly,
                HostOnly = hostOnly
            };
            StoreLocked(cookie);
        }

        private void StoreLocked(HttpCookie cookie)
        {
            if (_cookies.Count >= MaxCookies)
            {
                int oldestIndex = 0;
                for (int i = 1; i < _cookies.Count; i++)
                {
                    if (_cookies[i].Sequence < _cookies[oldestIndex].Sequence)
                        oldestIndex = i;
                }
                _cookies.RemoveAt(oldestIndex);
            }
            cookie.Sequence = ++_sequence;
            _cookies.Add(cookie);
        }

        private void RemoveKeyLocked(string name, string domain, string path)
        {
            for (int i = _cookies.Count - 1; i >= 0; i--)
            {
                HttpCookie c = _cookies[i];
                if (c.Name == name && c.Domain == domain && c.Path == path)
                    _cookies.RemoveAt(i);
            }
        }

        private int PurgeExpiredLocked(DateTime now)
        {
            int removed = 0;
            for (int i = _cookies.Count - 1; i >= 0; i--)
            {
                HttpCookie c = _cookies[i];
                if (c.ExpiresUtc.HasValue && c.ExpiresUtc.Value <= now)
                {
                    _cookies.RemoveAt(i);
                    removed++;
                }
            }
            return removed;
        }

        private static HttpCookie CloneCookie(HttpCookie source)
        {
            return new HttpCookie
            {
                Name = source.Name,
                Value = source.Value,
                Domain = source.Domain,
                Path = source.Path,
                ExpiresUtc = source.ExpiresUtc,
                Secure = source.Secure,
                HttpOnly = source.HttpOnly,
                HostOnly = source.HostOnly,
                Sequence = source.Sequence
            };
        }

        private static bool TryParseUrl(string url, out string host, out string path, out bool secure)
        {
            host = "";
            path = "/";
            secure = false;
            if (string.IsNullOrEmpty(url)) return false;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            string scheme = (uri.Scheme ?? "").ToLowerInvariant();
            if (scheme == "ws") scheme = "http";
            else if (scheme == "wss") scheme = "https";
            if (scheme != "http" && scheme != "https") return false;
            secure = scheme == "https";
            host = (uri.Host ?? "").ToLowerInvariant();
            if (host.Length == 0) return false;
            path = uri.AbsolutePath;
            if (string.IsNullOrEmpty(path)) path = "/";
            return true;
        }

        private static bool DomainMatches(string host, string domain, bool includeSubdomains)
        {
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(domain)) return false;
            if (host == domain) return true;
            if (!includeSubdomains) return false;
            return host.Length > domain.Length &&
                   host.EndsWith("." + domain, StringComparison.Ordinal);
        }

        private static bool PathMatches(string requestPath, string cookiePath)
        {
            if (string.IsNullOrEmpty(cookiePath)) cookiePath = "/";
            if (requestPath == cookiePath) return true;
            if (!requestPath.StartsWith(cookiePath, StringComparison.Ordinal)) return false;
            if (cookiePath.EndsWith("/", StringComparison.Ordinal)) return true;
            return requestPath.Length > cookiePath.Length && requestPath[cookiePath.Length] == '/';
        }

        private static string DefaultPath(string requestPath)
        {
            if (string.IsNullOrEmpty(requestPath) || requestPath[0] != '/') return "/";
            int lastSlash = requestPath.LastIndexOf('/');
            if (lastSlash <= 0) return "/";
            return requestPath.Substring(0, lastSlash);
        }

        private static bool TryParseCookieDate(string text, out DateTime utc)
        {
            utc = DateTime.MinValue;
            if (string.IsNullOrEmpty(text)) return false;
            DateTime parsed;
            if (DateTime.TryParse(
                    text,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out parsed) ||
                DateTime.TryParseExact(
                    text,
                    "ddd, dd MMM yyyy HH:mm:ss 'GMT'",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out parsed))
            {
                utc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
                return true;
            }
            return false;
        }

        private static DateTime ToUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc) return value;
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        private static long ToUnixSeconds(DateTime utc)
        {
            DateTime normalized = ToUtc(utc);
            return (long)(normalized - UnixEpoch).TotalSeconds;
        }
    }
}
