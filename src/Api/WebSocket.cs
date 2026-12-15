using System;
using System.Collections.Generic;

namespace BetterRadio.Api
{
    /// <summary>One event received from a <see cref="WebSocketConnection"/>.</summary>
    public sealed class WebSocketEvent
    {
        public string Event = "";
        public string Data = "";
        public string Error = "";
        public int CloseCode;
        public string CloseReason = "";

        public bool IsOpen { get { return Event == "open"; } }
        public bool IsText { get { return Event == "text" || Event == "binary"; } }
        public bool IsError { get { return Event == "error"; } }
        public bool IsClosed { get { return Event == "closed"; } }
        public bool IsTimeout { get { return Event == "timeout"; } }
    }

    /// <summary>
    /// WebSocket client backed by the native core (tokio-tungstenite +
    /// native-tls). Connect, send text frames from any thread, and poll events
    /// from a background thread.
    /// </summary>
    public sealed class WebSocketConnection : IDisposable
    {
        public int Handle { get; private set; }
        private readonly string _url;
        private readonly CookieJar _cookies;

        private WebSocketConnection(int handle, string url, CookieJar cookies)
        {
            Handle = handle;
            _url = url;
            _cookies = cookies;
        }

        public static WebSocketConnection Connect(string url, Dictionary<string, string> headers)
        {
            return Connect(url, headers, Http.Cookies);
        }

        public static WebSocketConnection Connect(string url)
        {
            return Connect(url, null, Http.Cookies);
        }

        public static WebSocketConnection Connect(string url, CookieJar cookies)
        {
            return Connect(url, null, cookies);
        }

        public static WebSocketConnection Connect(
            string url,
            Dictionary<string, string> headers,
            CookieJar cookies)
        {
            if (string.IsNullOrEmpty(url)) return null;
            CookieJar jar = cookies ?? Http.Cookies;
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
            string headersJson = effectiveHeaders.Count > 0 ? Json.Serialize(effectiveHeaders) : "";
            int handle;
            try
            {
                handle = RustBridge.WsOpen(url, headersJson);
            }
            catch
            {
                return null;
            }
            return handle > 0 ? new WebSocketConnection(handle, url, jar) : null;
        }

        public bool Send(string text)
        {
            if (Handle <= 0) return false;
            try
            {
                return RustBridge.WsSend(Handle, text ?? "");
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Waits up to timeoutMs for the next event; returns a timeout event when none arrived.</summary>
        public WebSocketEvent Poll(int timeoutMs)
        {
            var result = new WebSocketEvent();
            if (Handle <= 0)
            {
                result.Event = "closed";
                return result;
            }
            string json;
            try
            {
                json = RustBridge.WsPoll(Handle, timeoutMs);
            }
            catch (Exception ex)
            {
                result.Event = "error";
                result.Error = ex.GetType().Name + ": " + ex.Message;
                return result;
            }
            if (string.IsNullOrEmpty(json))
            {
                result.Event = "timeout";
                return result;
            }
            Dictionary<string, object> data = Json.ParseObject(json);
            result.Event = Json.GetString(data, "event") ?? "";
            result.Data = Json.GetString(data, "data") ?? "";
            result.Error = Json.GetString(data, "error") ?? "";
            result.CloseCode = Json.GetInt(data, "code");
            result.CloseReason = Json.GetString(data, "reason") ?? "";
            if (result.Event == "open" && _cookies != null && !string.IsNullOrEmpty(_url))
            {
                List<object> setCookies = Json.GetArray(data, "set_cookies");
                if (setCookies != null && setCookies.Count > 0)
                {
                    var values = new List<string>(setCookies.Count);
                    for (int i = 0; i < setCookies.Count; i++)
                    {
                        if (setCookies[i] != null)
                            values.Add(setCookies[i].ToString());
                    }
                    if (values.Count > 0)
                        _cookies.SetFromResponse(_url, values);
                }
            }
            return result;
        }

        public void Close()
        {
            int handle = Handle;
            Handle = 0;
            if (handle > 0)
            {
                try { RustBridge.WsClose(handle); } catch { }
            }
        }

        public void Dispose()
        {
            Close();
        }
    }
}
