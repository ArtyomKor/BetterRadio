using System;
using System.Collections.Generic;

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
            var sb = new System.Text.StringBuilder();
            bool first = true;
            if (fields != null)
            {
                foreach (var pair in fields)
                {
                    if (!first) sb.Append('&');
                    first = false;
                    sb.Append(Uri.EscapeDataString(pair.Key ?? ""));
                    sb.Append('=');
                    sb.Append(Uri.EscapeDataString(pair.Value ?? ""));
                }
            }
            return Request(
                "POST",
                url,
                sb.ToString(),
                "application/x-www-form-urlencoded",
                headers,
                timeoutMs);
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
            if (string.IsNullOrEmpty(url)) return false;
            try
            {
                return RustBridge.PrefetchUrl(url, maxBytes);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Starts a one-shot loopback HTTP callback listener (127.0.0.1:port)
        /// in the native core and waits for the first request. Useful for OAuth
        /// redirect_uri callbacks without using System.Net in C#.
        /// </summary>
        public static HttpCallbackResult WaitCallback(int port, int timeoutMs)
        {
            var result = new HttpCallbackResult();
            string json;
            try
            {
                json = RustBridge.WaitHttpCallback(port, timeoutMs);
            }
            catch (Exception ex)
            {
                result.Error = ex.GetType().Name + ": " + ex.Message;
                return result;
            }
            if (string.IsNullOrEmpty(json))
            {
                result.Error = "Empty response from native callback listener";
                return result;
            }
            Dictionary<string, object> data = Json.ParseObject(json);
            result.Ok = Json.GetBool(data, "ok");
            result.Error = Json.GetString(data, "error") ?? "";
            result.Method = Json.GetString(data, "method") ?? "";
            result.Path = Json.GetString(data, "path") ?? "";
            result.Query = Json.GetString(data, "query") ?? "";
            result.Target = Json.GetString(data, "target") ?? "";
            return result;
        }
    }
}
