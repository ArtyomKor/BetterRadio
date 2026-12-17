using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BetterRadio.Api
{
    /// <summary>Result of a native HTTP request.</summary>
    public sealed class HttpResponse
    {
        /// <summary>True when an HTTP response was received (any status code).</summary>
        public bool Ok { get; internal set; }
        public int StatusCode { get; internal set; }
        public string Body { get; internal set; }
        /// <summary>Transport/TLS/timeout error text when <see cref="Ok"/> is false.</summary>
        public string Error { get; internal set; }
        public Dictionary<string, string> Headers { get; internal set; }
        /// <summary>Individual Set-Cookie header values returned by the server.</summary>
        public List<string> SetCookies { get; internal set; }

        public bool IsSuccess
        {
            get { return Ok && StatusCode >= 200 && StatusCode < 300; }
        }

        public HttpResponse()
        {
            Body = "";
            Error = "";
            Headers = new Dictionary<string, string>();
            SetCookies = new List<string>();
        }

        public string GetHeader(string name)
        {
            if (Headers == null || string.IsNullOrEmpty(name)) return null;
            string value;
            if (Headers.TryGetValue(name, out value)) return value;
            string lower = name.ToLowerInvariant();
            if (Headers.TryGetValue(lower, out value)) return value;
            foreach (var pair in Headers)
            {
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            }
            return null;
        }
    }

    public sealed class HttpCallbackResult
    {
        public bool Ok;
        public string Error = "";
        public string Method = "";
        public string Path = "";
        public string Query = "";
        public string Target = "";
    }

    /// <summary>
    /// Native HTTP client for station modules (Rust reqwest + native-tls,
    /// uses the OS TLS stack including TLS 1.3 where supported). No .NET
    /// HttpWebRequest/Mono TLS stack involvement.
    /// </summary>
    public static class Http
    {
        private static readonly CookieJar DefaultCookieJar = new CookieJar();

        /// <summary>
        /// Shared cookie jar used automatically by all Http requests. Cookies
        /// from Set-Cookie responses are stored here and sent on matching hosts.
        /// </summary>
        public static CookieJar Cookies
        {
            get { return DefaultCookieJar; }
        }

        /// <summary>Saves the shared cookie jar to a JSON file.</summary>
        public static void SaveCookies(string path)
        {
            DefaultCookieJar.Save(path);
        }

        /// <summary>Loads cookies into the shared jar from a JSON file.</summary>
        public static bool LoadCookies(string path)
        {
            return DefaultCookieJar.Load(path);
        }

        public static HttpResponse Request(
            string method,
            string url,
            string body,
            string contentType,
            Dictionary<string, string> headers,
            int timeoutMs)
        {
            return Request(method, url, body, contentType, headers, timeoutMs, DefaultCookieJar);
        }

        public static HttpResponse Request(
            string method,
            string url,
            string body,
            string contentType,
            Dictionary<string, string> headers,
            int timeoutMs,
            CookieJar cookieJar)
        {
            var response = new HttpResponse();
            if (string.IsNullOrEmpty(url))
            {
                response.Error = "URL is empty";
                return response;
            }

            CookieJar jar = cookieJar ?? DefaultCookieJar;
            Dictionary<string, string> effectiveHeaders = headers != null
                ? new Dictionary<string, string>(headers)
                : new Dictionary<string, string>();
            bool hasCookieHeader = false;
            foreach (string key in effectiveHeaders.Keys)
            {
                if (string.Equals(key, "Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    hasCookieHeader = true;
                    break;
                }
            }
            if (!hasCookieHeader && jar != null)
            {
                string cookieHeader = jar.GetCookieHeader(url);
                if (!string.IsNullOrEmpty(cookieHeader))
                    effectiveHeaders["Cookie"] = cookieHeader;
            }

            string headersJson = "";
            if (effectiveHeaders.Count > 0)
                headersJson = Json.Serialize(effectiveHeaders);
            string json;
            try
            {
                json = RustBridge.HttpRequest(
                    string.IsNullOrEmpty(method) ? "GET" : method,
                    url,
                    headersJson,
                    body ?? "",
                    contentType ?? "",
                    timeoutMs);
            }
            catch (Exception ex)
            {
                response.Error = ex.GetType().Name + ": " + ex.Message;
                return response;
            }
            if (string.IsNullOrEmpty(json))
            {
                response.Error = "Empty response from native HTTP core";
                return response;
            }
            Dictionary<string, object> data = Json.ParseObject(json);
            response.Ok = Json.GetBool(data, "ok");
            response.StatusCode = Json.GetInt(data, "status");
            response.Body = Json.GetString(data, "body") ?? "";
            response.Error = Json.GetString(data, "error") ?? "";
            Dictionary<string, object> responseHeaders = Json.GetObject(data, "headers");
            if (responseHeaders != null)
            {
                foreach (var pair in responseHeaders)
                {
                    response.Headers[pair.Key] = pair.Value != null ? pair.Value.ToString() : "";
                }
            }
            List<object> setCookies = Json.GetArray(data, "set_cookies");
            if (setCookies != null)
            {
                for (int i = 0; i < setCookies.Count; i++)
                {
                    if (setCookies[i] != null)
                        response.SetCookies.Add(setCookies[i].ToString());
                }
            }
            if (jar != null && response.Ok && response.SetCookies.Count > 0)
                jar.SetFromResponse(url, response.SetCookies);
            return response;
        }

        public static HttpResponse Request(
            string method,
            string url,
            string body,
            string contentType,
            Dictionary<string, string> headers)
        {
            return Request(method, url, body, contentType, headers, 15000);
        }

        public static HttpResponse Get(string url)
        {
            return Request("GET", url, "", "", null, 15000);
        }

        public static HttpResponse Get(string url, Dictionary<string, string> headers)
        {
            return Request("GET", url, "", "", headers, 15000);
        }

        public static HttpResponse Get(string url, Dictionary<string, string> headers, int timeoutMs)
        {
            return Request("GET", url, "", "", headers, timeoutMs);
        }

        public static HttpResponse Get(string url, Dictionary<string, string> headers, int timeoutMs, CookieJar cookies)
        {
            return Request("GET", url, "", "", headers, timeoutMs, cookies);
        }

        public static HttpResponse Post(string url, string body, string contentType)
        {
            return Request("POST", url, body ?? "", contentType ?? "", null, 15000);
        }

        public static HttpResponse Post(
            string url,
            string body,
            string contentType,
            Dictionary<string, string> headers)
        {
            return Request("POST", url, body ?? "", contentType ?? "", headers, 15000);
        }

        public static HttpResponse PostForm(string url, Dictionary<string, string> fields)
        {
            return PostForm(url, fields, null, 15000);
        }

        public static HttpResponse PostForm(
            string url,
            Dictionary<string, string> fields,
            Dictionary<string, string> headers,
            int timeoutMs)
        {
            return Request(
                "POST",
                url,
                EncodeForm(fields),
                "application/x-www-form-urlencoded",
                headers,
                timeoutMs);
        }

        internal static string EncodeForm(Dictionary<string, string> fields)
        {
            if (fields == null || fields.Count == 0) return "";
            var sb = new StringBuilder();
            bool first = true;
            foreach (var pair in fields)
            {
                if (!first) sb.Append('&');
                first = false;
                sb.Append(Uri.EscapeDataString(pair.Key ?? ""));
                sb.Append('=');
                sb.Append(Uri.EscapeDataString(pair.Value ?? ""));
            }
            return sb.ToString();
        }

        internal static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query)) return result;
            string text = query[0] == '?' ? query.Substring(1) : query;
            string[] pairs = text.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < pairs.Length; i++)
            {
                string pair = pairs[i];
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                string key = eq >= 0 ? pair.Substring(0, eq) : pair;
                string value = eq >= 0 ? pair.Substring(eq + 1) : "";
                try
                {
                    key = Uri.UnescapeDataString(key.Replace('+', ' '));
                    value = Uri.UnescapeDataString(value.Replace('+', ' '));
                }
                catch { }
                if (!result.ContainsKey(key)) result[key] = value;
            }
            return result;
        }

        internal static string GetQueryParam(string query, string key)
        {
            if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(key)) return "";
            string value;
            return ParseQuery(query).TryGetValue(key, out value) ? value : "";
        }

        /// <summary>Default number of bytes prefetched from the start of a track (1 MiB).</summary>
        public const int DefaultPrefetchBytes = 1024 * 1024;

        /// <summary>
        /// Starts downloading the beginning of an HTTP(S) audio URL in the
        /// background. When the URL is later played through the URL-queue
        /// backend, playback starts from the cached prefix and requests only the
        /// remaining bytes. Use for the next tracks (for example, two upcoming
        /// songs) to make track switching nearly instant.
        /// </summary>
        public static bool Prefetch(string url)
        {
            return Prefetch(url, DefaultPrefetchBytes);
        }

        /// <summary>
        /// Same as <see cref="Prefetch(string)"/>, with a custom prefix size
        /// (clamped by the native core to 64 KiB..2 MiB).
        /// </summary>
        public static bool Prefetch(string url, int maxBytes)
        {
            return Prefetch(url, maxBytes, null);
        }

        /// <summary>
        /// Same as <see cref="Prefetch(string, int)"/>, with optional per-track
        /// HTTP headers (for example a provider-specific User-Agent).
        /// </summary>
        public static bool Prefetch(string url, int maxBytes, Dictionary<string, string> headers)
        {
            if (string.IsNullOrEmpty(url)) return false;
            try
            {
                return RustBridge.PrefetchUrl(url, maxBytes, TrackHeaders.ToJson(headers));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Starts a one-shot loopback HTTP callback listener (127.0.0.1:port)
        /// using a local TCP socket and waits for the first request. Used for
        /// OAuth redirect_uri callbacks; no external network/TLS is involved.
        /// </summary>
        public static HttpCallbackResult WaitCallback(int port, int timeoutMs)
        {
            var result = new HttpCallbackResult();
            if (port < 1 || port > 65535)
            {
                result.Error = "Invalid callback port";
                return result;
            }
            int timeout = timeoutMs <= 0 ? 300000 : Math.Max(1000, Math.Min(600000, timeoutMs));
            Socket listener = null;
            try
            {
                listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                listener.Bind(new IPEndPoint(IPAddress.Loopback, port));
                listener.Listen(1);
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeout);
                while (!listener.Poll(20 * 1000, SelectMode.SelectRead))
                {
                    if (DateTime.UtcNow >= deadline)
                    {
                        result.Error = "Callback timeout";
                        return result;
                    }
                }
                using (Socket client = listener.Accept())
                {
                    client.ReceiveTimeout = 3000;
                    client.SendTimeout = 3000;
                    byte[] buffer = new byte[8192];
                    int read = 0;
                    try { read = client.Receive(buffer); } catch { }
                    string request = Encoding.UTF8.GetString(buffer, 0, read);
                    int lineEnd = request.IndexOf('\n');
                    string firstLine = (lineEnd >= 0 ? request.Substring(0, lineEnd) : request).Trim();
                    string[] parts = firstLine.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    string method = parts.Length > 0 ? parts[0] : "";
                    string target = parts.Length > 1 ? parts[1] : "";
                    string path = target;
                    string query = "";
                    int q = target.IndexOf('?');
                    if (q >= 0)
                    {
                        path = target.Substring(0, q);
                        query = target.Substring(q + 1);
                    }
                    string body = "OK. You can close this window.";
                    byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                    string head = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " +
                        bodyBytes.Length + "\r\nConnection: close\r\n\r\n";
                    try
                    {
                        byte[] headBytes = Encoding.UTF8.GetBytes(head);
                        client.Send(headBytes);
                        client.Send(bodyBytes);
                    }
                    catch { }
                    result.Ok = true;
                    result.Method = method;
                    result.Path = path;
                    result.Query = query;
                    result.Target = target;
                }
            }
            catch (Exception ex)
            {
                result.Error = port > 0
                    ? "Failed to bind 127.0.0.1:" + port + ": " + ex.Message
                    : ex.Message;
            }
            finally
            {
                if (listener != null)
                {
                    try { listener.Close(); } catch { }
                }
            }
            return result;
        }
    }
}
