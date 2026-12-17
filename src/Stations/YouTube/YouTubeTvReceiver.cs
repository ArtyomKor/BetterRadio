using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>
    /// YouTube "Cast to TV" receiver emulation for the in-game YouTube station.
    /// Implements a minimal DIAL/SSDP server (so the YouTube mobile app sees
    /// "BetterRadio") and a YouTube Lounge screen session for pairing/control.
    /// </summary>
    internal sealed class YouTubeTvReceiver
    {
        private const string Prefix = "/ytcr";
        private const string BindUrl = "https://www.youtube.com/api/lounge/bc/bind";
        private const string GenerateScreenIdUrl =
            "https://www.youtube.com/api/lounge/pairing/generate_screen_id";
        private const string GetLoungeTokenUrl =
            "https://www.youtube.com/api/lounge/pairing/get_lounge_token_batch";
        private const string RegisterPairingCodeUrl =
            "https://www.youtube.com/api/lounge/pairing/register_pairing_code";
        private const string GetPairingCodeUrl =
            "https://www.youtube.com/api/lounge/pairing/get_pairing_code?ctx=pair";
        private const string MulticastAddress = "239.255.255.250";
        private const int SsdpPort = 1900;
        private const string ScreenName = "BetterRadio";
        private const string ScreenApp = "ytcr";
        private const string Theme = "cl";
        private const string DeviceInfoJson =
            "{\"brand\":\"Generic\",\"model\":\"SmartTV\",\"year\":0,\"os\":\"Windows\",\"osVersion\":\"10.0\",\"chipset\":\"\",\"clientName\":\"TVHTML5\",\"dialAdditionalDataSupportLevel\":\"unsupported\",\"mdxDialServerType\":\"MDX_DIAL_SERVER_TYPE_UNKNOWN\"}";

        private sealed class LoungeMessage
        {
            public int Aid;
            public string Name = "";
            public object Payload;
        }

        private sealed class OutMessage
        {
            public string Name = "";
            public Dictionary<string, object> Payload = new Dictionary<string, object>();
            public int? Aid;
        }

        private readonly YouTubeStation _station;
        private readonly object _sync = new object();
        private readonly object _sendLock = new object();
        private readonly object _rpcLock = new object();
        private readonly Random _random = new Random();

        private volatile bool _started;
        private volatile bool _stopped;
        private string _uuid = "";
        private string _deviceId = "";
        private string _status = "starting";
        private string _pairingCode = "";
        private long _pairingNextTicks;
        private string _pendingLaunchCode = "";

        private string _screenId = "";
        private string _screenIdSecret = "";
        private string _loungeToken = "";
        private string _sid = "";
        private string _gsessionId = "";
        private int _aid = 3;
        private int _rid = 41000;
        private int _ofs;
        private int _sessionVersion;
        private volatile bool _rpcAlive;
        private long _rpcStreamHandle;
        private bool _hasSenders;
        private string _listId = "";

        private TcpListener _http;
        private int _httpPort;
        private Thread _httpThread;
        private Socket _ssdp;
        private Thread _ssdpThread;
        private Thread _notifyThread;
        private Thread _supervisorThread;

        private int _lastStatus = -99;
        private string _lastVideoId = "";
        private int _lastIndex = -99;
        private int _lastCount = -1;
        private int _lastPositionSecond = -99;
        private int _volumeLevel = 100;
        private bool _muted;
        private string _cpn = "";
        private long _lastStateSendTicks;

        internal YouTubeTvReceiver(YouTubeStation station)
        {
            _station = station;
        }

        internal string Status { get { lock (_sync) return _status; } }
        internal string PairingCode { get { lock (_sync) return _pairingCode; } }
        private string ScreenId { get { lock (_sync) return _screenId; } }

        internal void Start()
        {
            lock (_sync)
            {
                if (_started) return;
                _started = true;
                _stopped = false;
                _uuid = Guid.NewGuid().ToString();
                _deviceId = Guid.NewGuid().ToString();
                _rid = _random.Next(41000, 49999);
            }
            try { StartHttpServer(); }
            catch (Exception ex) { SetStatus("DIAL error: " + ex.Message); }
            try { StartSsdp(); }
            catch { }
            _supervisorThread = new Thread(SupervisorLoop);
            _supervisorThread.IsBackground = true;
            _supervisorThread.Name = "YouTubeTvSession";
            _supervisorThread.Start();
        }

        internal void Stop()
        {
            _stopped = true;
            AbortRpc();
            try { if (_http != null) _http.Stop(); } catch { }
            try { if (_ssdp != null) _ssdp.Close(); } catch { }
            SetStatus("stopped");
        }

        private static Dictionary<string, string> HttpHeaders()
        {
            return new Dictionary<string, string>
            {
                { "User-Agent", YouTubeApi.WebUserAgent },
                { "Accept-Language", "en-US,en;q=0.9" }
            };
        }

        private void SetStatus(string status)
        {
            lock (_sync) { _status = status ?? ""; }
        }

        // ---------------------------------------------------------------- DIAL/SSDP

        private void StartHttpServer()
        {
            _http = new TcpListener(IPAddress.Any, 0);
            _http.Start();
            _httpPort = ((IPEndPoint)_http.LocalEndpoint).Port;
            _httpThread = new Thread(HttpLoop);
            _httpThread.IsBackground = true;
            _httpThread.Name = "YouTubeDialHttp";
            _httpThread.Start();
        }

        private void HttpLoop()
        {
            while (!_stopped)
            {
                TcpClient client = null;
                try { client = _http.AcceptTcpClient(); }
                catch
                {
                    if (_stopped) break;
                    continue;
                }
                try { HandleHttpClient(client); }
                catch { }
                finally
                {
                    try { client.Close(); } catch { }
                }
            }
        }

        private void HandleHttpClient(TcpClient client)
        {
            NetworkStream stream = client.GetStream();
            stream.ReadTimeout = 5000;
            stream.WriteTimeout = 5000;
            var header = new MemoryStream();
            byte[] one = new byte[1];
            int matched = 0;
            while (matched < 4)
            {
                int n = stream.Read(one, 0, 1);
                if (n <= 0) return;
                header.WriteByte(one[0]);
                if ((matched == 0 || matched == 2) && one[0] == '\r') matched++;
                else if ((matched == 1 || matched == 3) && one[0] == '\n') matched++;
                else matched = one[0] == '\r' ? 1 : 0;
                if (header.Length > 32768) return;
            }
            string headerText = Encoding.ASCII.GetString(header.ToArray());
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return;
            string[] requestLine = lines[0].Split(' ');
            if (requestLine.Length < 2) return;
            string method = requestLine[0].ToUpperInvariant();
            string target = requestLine[1];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
            }
            int contentLength = 0;
            string lengthHeader;
            if (headers.TryGetValue("Content-Length", out lengthHeader))
                int.TryParse(lengthHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
            string body = "";
            if (contentLength > 0 && contentLength < 65536)
            {
                byte[] bodyBytes = new byte[contentLength];
                int read = 0;
                while (read < contentLength)
                {
                    int n = stream.Read(bodyBytes, read, contentLength - read);
                    if (n <= 0) break;
                    read += n;
                }
                body = Encoding.UTF8.GetString(bodyBytes, 0, read);
            }

            string path = target;
            int q = path.IndexOf('?');
            if (q >= 0) path = path.Substring(0, q);
            IPAddress localIp = ((IPEndPoint)client.Client.LocalEndPoint).Address;
            RouteHttp(stream, method, path, body, headers, localIp);
        }

        private void RouteHttp(
            Stream stream,
            string method,
            string path,
            string body,
            Dictionary<string, string> headers,
            IPAddress localIp)
        {
            string baseUrl = "http://" + localIp + ":" + _httpPort + Prefix;
            if (method == "OPTIONS")
            {
                WriteHttp(stream, 200, "OK", "text/plain", "", null);
                return;
            }
            if (path == Prefix + "/ssdp/device-desc.xml" && method == "GET")
            {
                string xml =
                    "<?xml version=\"1.0\"?>\r\n" +
                    "<root xmlns=\"urn:schemas-upnp-org:device-1-0\">\r\n" +
                    "  <specVersion><major>1</major><minor>0</minor></specVersion>\r\n" +
                    "  <URLBase>" + baseUrl + "</URLBase>\r\n" +
                    "  <device>\r\n" +
                    "    <deviceType>urn:dial-multiscreen-org:device:dial:1</deviceType>\r\n" +
                    "    <friendlyName>" + ScreenName + "</friendlyName>\r\n" +
                    "    <manufacturer>ArtyomK</manufacturer>\r\n" +
                    "    <modelName>BetterRadio</modelName>\r\n" +
                    "    <UDN>uuid:" + _uuid + "</UDN>\r\n" +
                    "    <serviceList><service>\r\n" +
                    "      <serviceType>urn:dial-multiscreen-org:service:dial:1</serviceType>\r\n" +
                    "      <serviceId>urn:dial-multiscreen-org:serviceId:dial</serviceId>\r\n" +
                    "      <controlURL>/ssdp/notfound</controlURL>\r\n" +
                    "      <eventSubURL>/ssdp/notfound</eventSubURL>\r\n" +
                    "      <SCPDURL>/ssdp/notfound</SCPDURL>\r\n" +
                    "    </service></serviceList>\r\n" +
                    "  </device>\r\n" +
                    "</root>\r\n";
                var extra = new Dictionary<string, string> { { "Application-URL", baseUrl + "/apps" } };
                WriteHttp(stream, 200, "OK", "application/xml", xml, extra);
                return;
            }
            if (path == Prefix + "/apps" && method == "GET")
            {
                WriteHttp(stream, 204, "No Content", "text/plain", "", null);
                return;
            }
            if (path == Prefix + "/apps/YouTube" && method == "GET")
            {
                string screenId = ScreenId;
                string xml =
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n" +
                    "<service xmlns=\"urn:dial-multiscreen-org:schemas:dial\" dialVer=\"1.7\">\r\n" +
                    "  <name>YouTube</name>\r\n" +
                    "  <options allowStop=\"false\"/>\r\n" +
                    "  <state>running</state>\r\n" +
                    "  <link rel=\"run\" href=\"" + baseUrl + "/apps/YouTube/" + _deviceId + "\"/>\r\n" +
                    "  <additionalData><screenId>" + screenId + "</screenId></additionalData>\r\n" +
                    "</service>\r\n";
                WriteHttp(stream, 200, "OK", "application/xml", xml, null);
                return;
            }
            if (path == Prefix + "/apps/YouTube" && method == "POST")
            {
                string pairingCode = Http.GetQueryParam(body, "pairingCode");
                string theme = Http.GetQueryParam(body, "theme");
                if (!string.IsNullOrEmpty(pairingCode) && (theme == "" || theme == Theme))
                    QueueLaunchPairingCode(pairingCode);
                var extra = new Dictionary<string, string>
                {
                    { "Location", baseUrl + "/apps/YouTube/" + _deviceId }
                };
                WriteHttp(stream, 200, "OK", "text/plain", "", extra);
                return;
            }
            if (path.StartsWith(Prefix + "/apps/YouTube/", StringComparison.Ordinal) && method == "DELETE")
            {
                WriteHttp(stream, 405, "Method Not Allowed", "text/plain", "", null);
                return;
            }
            WriteHttp(stream, 404, "Not Found", "text/plain", "", null);
        }

        private static void WriteHttp(
            Stream stream,
            int code,
            string reason,
            string contentType,
            string body,
            Dictionary<string, string> extraHeaders)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body ?? "");
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(reason).Append("\r\n");
            sb.Append("Content-Type: ").Append(contentType ?? "text/plain").Append("\r\n");
            sb.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
            sb.Append("Connection: close\r\n");
            if (extraHeaders != null)
            {
                foreach (var pair in extraHeaders)
                    sb.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
            }
            sb.Append("\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (bodyBytes.Length > 0)
                stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }

        private void StartSsdp()
        {
            try
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try { socket.ExclusiveAddressUse = false; } catch { }
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.Bind(new IPEndPoint(IPAddress.Any, SsdpPort));
                try
                {
                    socket.SetSocketOption(
                        SocketOptionLevel.IP,
                        SocketOptionName.AddMembership,
                        new MulticastOption(IPAddress.Parse(MulticastAddress)));
                }
                catch { }
                socket.ReceiveTimeout = 500;
                _ssdp = socket;
                _ssdpThread = new Thread(SsdpLoop);
                _ssdpThread.IsBackground = true;
                _ssdpThread.Name = "YouTubeDialSsdp";
                _ssdpThread.Start();
                SendAlive();
                _notifyThread = new Thread(NotifyLoop);
                _notifyThread.IsBackground = true;
                _notifyThread.Name = "YouTubeDialNotify";
                _notifyThread.Start();
            }
            catch
            {
                // SSDP port may be occupied; try an ephemeral socket so NOTIFY alive still works.
                try
                {
                    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                    socket.ReceiveTimeout = 500;
                    _ssdp = socket;
                    SendAlive();
                    _notifyThread = new Thread(NotifyLoop);
                    _notifyThread.IsBackground = true;
                    _notifyThread.Name = "YouTubeDialNotify";
                    _notifyThread.Start();
                }
                catch { }
            }
        }

        private void SsdpLoop()
        {
            byte[] buffer = new byte[8192];
            while (!_stopped && _ssdp != null)
            {
                try
                {
                    EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    int n = _ssdp.ReceiveFrom(buffer, ref remote);
                    if (n <= 0) continue;
                    string request = Encoding.ASCII.GetString(buffer, 0, n);
                    if (request.IndexOf("M-SEARCH", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    string st = HeaderValue(request, "ST");
                    if (!string.IsNullOrEmpty(st) &&
                        st.IndexOf("dial-multiscreen-org", StringComparison.OrdinalIgnoreCase) < 0 &&
                        !string.Equals(st, "ssdp:all", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (string.IsNullOrEmpty(st)) st = "urn:dial-multiscreen-org:service:dial:1";
                    IPAddress remoteAddress = ((IPEndPoint)remote).Address;
                    string localIp = GetLocalIpFor(remoteAddress);
                    string location = "http://" + localIp + ":" + _httpPort + Prefix + "/ssdp/device-desc.xml";
                    string response =
                        "HTTP/1.1 200 OK\r\n" +
                        "CACHE-CONTROL: max-age=1800\r\n" +
                        "EXT:\r\n" +
                        "LOCATION: " + location + "\r\n" +
                        "SERVER: Windows/10 UPnP/1.1 BetterRadio/1.0\r\n" +
                        "ST: " + st + "\r\n" +
                        "USN: uuid:" + _uuid + "::" + st + "\r\n" +
                        "BOOTID.UPNP.ORG: 1\r\n" +
                        "CONFIGID.UPNP.ORG: 1\r\n\r\n";
                    byte[] data = Encoding.ASCII.GetBytes(response);
                    try { _ssdp.SendTo(data, remote); } catch { }
                }
                catch (SocketException)
                {
                }
                catch
                {
                    if (_stopped) break;
                }
            }
        }

        private static string HeaderValue(string request, string name)
        {
            string[] lines = request.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                if (string.Equals(lines[i].Substring(0, colon).Trim(), name, StringComparison.OrdinalIgnoreCase))
                    return lines[i].Substring(colon + 1).Trim();
            }
            return "";
        }

        private string GetLocalIpFor(IPAddress remote)
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect(remote, SsdpPort);
                    return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
                }
            }
            catch
            {
                try
                {
                    IPAddress[] addresses = Dns.GetHostAddresses(Dns.GetHostName());
                    for (int i = 0; i < addresses.Length; i++)
                    {
                        if (addresses[i].AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(addresses[i]))
                            return addresses[i].ToString();
                    }
                }
                catch { }
                return "127.0.0.1";
            }
        }

        private void SendAlive()
        {
            if (_ssdp == null) return;
            try
            {
                string localIp = GetLocalIpFor(IPAddress.Parse(MulticastAddress));
                string location = "http://" + localIp + ":" + _httpPort + Prefix + "/ssdp/device-desc.xml";
                string[] types =
                {
                    "urn:dial-multiscreen-org:service:dial:1",
                    "urn:dial-multiscreen-org:device:dial:1",
                    "upnp:rootdevice"
                };
                IPEndPoint multicast = new IPEndPoint(IPAddress.Parse(MulticastAddress), SsdpPort);
                for (int i = 0; i < types.Length; i++)
                {
                    string nt = types[i];
                    if (i == 2) nt = "upnp:rootdevice";
                    string message =
                        "NOTIFY * HTTP/1.1\r\n" +
                        "HOST: 239.255.255.250:1900\r\n" +
                        "CACHE-CONTROL: max-age=1800\r\n" +
                        "LOCATION: " + location + "\r\n" +
                        "SERVER: Windows/10 UPnP/1.1 BetterRadio/1.0\r\n" +
                        "NT: " + nt + "\r\n" +
                        "NTS: ssdp:alive\r\n" +
                        "USN: uuid:" + _uuid + "::" + nt + "\r\n" +
                        "BOOTID.UPNP.ORG: 1\r\n" +
                        "CONFIGID.UPNP.ORG: 1\r\n\r\n";
                    try
                    {
                        byte[] data = Encoding.ASCII.GetBytes(message);
                        _ssdp.SendTo(data, multicast);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private void NotifyLoop()
        {
            while (!_stopped)
            {
                for (int i = 0; i < 60 && !_stopped; i++) Thread.Sleep(500);
                if (!_stopped) SendAlive();
            }
        }

        // ---------------------------------------------------------------- Lounge session

        private int CurrentVersion
        {
            get { lock (_sync) return _sessionVersion; }
        }

        private void SupervisorLoop()
        {
            while (!_stopped)
            {
                int version = 0;
                try
                {
                    version = BeginLoungeSession();
                    _rpcAlive = true;
                    StartRpcThread(version);
                    while (!_stopped && version == CurrentVersion && _rpcAlive)
                    {
                        try { RefreshPairingCodeIfNeeded(); } catch { }
                        ReportStateIfNeeded();
                        RegisterPendingLaunchCodeIfNeeded();
                        for (int i = 0; i < 2 && !_stopped; i++) Thread.Sleep(125);
                    }
                }
                catch (Exception ex)
                {
                    _rpcAlive = false;
                    SetStatus("TV: " + ex.Message);
                    if (!_stopped) Thread.Sleep(2500);
                }
                if (!_stopped && version == CurrentVersion && !_rpcAlive)
                {
                    SetStatus("reconnecting");
                    Thread.Sleep(1500);
                }
            }
        }

        private int BeginLoungeSession()
        {
            AbortRpc();
            int version;
            lock (_sync)
            {
                _sessionVersion++;
                version = _sessionVersion;
                _rpcAlive = false;
                _sid = "";
                _gsessionId = "";
                _aid = 3;
                _ofs = 0;
                _rid = _random.Next(41000, 49999);
                _screenId = "";
                _screenIdSecret = "";
                _loungeToken = "";
                _hasSenders = false;
                _pairingCode = "";
                _pairingNextTicks = 0;
                _listId = "";
                ResetLastSentLocked();
            }
            SetStatus("connecting");
            Dictionary<string, string> headers = HttpHeaders();

            HttpResponse screenResp = Http.Get(
                GenerateScreenIdUrl + "?enable_screen_id_secret_generation=true", headers, 15000);
            if (!screenResp.Ok || !screenResp.IsSuccess)
                throw new Exception("screen id: " + (screenResp.Ok ? ("HTTP " + screenResp.StatusCode) : screenResp.Error));
            string screenText = (screenResp.Body ?? "").Trim();
            string screenId = screenText;
            string screenSecret = "";
            if (screenText.StartsWith("{", StringComparison.Ordinal))
            {
                Dictionary<string, object> screenJson = Json.ParseObject(screenText);
                screenId = Json.GetString(screenJson, "screenId") ?? "";
                screenSecret = Json.GetString(screenJson, "screenIdSecret") ?? "";
            }
            if (screenId.Length == 0) throw new Exception("empty screen id");
            lock (_sync)
            {
                _screenId = screenId;
                _screenIdSecret = screenSecret;
            }

            var tokenFields = new Dictionary<string, string> { { "screen_ids", screenId } };
            HttpResponse tokenResp = Http.PostForm(GetLoungeTokenUrl, tokenFields, headers, 15000);
            if (!tokenResp.Ok || !tokenResp.IsSuccess)
                throw new Exception("lounge token: " + (tokenResp.Ok ? ("HTTP " + tokenResp.StatusCode) : tokenResp.Error));
            Dictionary<string, object> tokenRoot = Json.ParseObject(tokenResp.Body);
            List<object> screens = Json.GetArray(tokenRoot, "screens");
            if (screens == null || screens.Count == 0) throw new Exception("lounge token missing");
            var screen = screens[0] as Dictionary<string, object>;
            string token = screen != null ? (Json.GetString(screen, "loungeToken") ?? "") : "";
            if (token.Length == 0) throw new Exception("empty lounge token");
            lock (_sync) { _loungeToken = token; }

            string query = BuildQuery("initSession");
            string initUrl = BindUrl + "?" + query;
            HttpResponse initResp = Http.Request(
                "POST", initUrl, "count=0", "application/x-www-form-urlencoded", headers, 15000);
            if (!initResp.Ok || !initResp.IsSuccess)
                throw new Exception("init session: " + (initResp.Ok ? ("HTTP " + initResp.StatusCode) : initResp.Error));
            List<LoungeMessage> initMessages = ParseMessages(initResp.Body ?? "");
            for (int i = 0; i < initMessages.Count; i++)
                ProcessSessionMessage(initMessages[i], true);
            string sid, gsid;
            lock (_sync)
            {
                sid = _sid;
                gsid = _gsessionId;
            }
            if (string.IsNullOrEmpty(sid) || string.IsNullOrEmpty(gsid))
                throw new Exception("lounge session not established");

            SetStatus("ready");
            lock (_sync) { _pairingNextTicks = 0; }
            return version;
        }

        private void ProcessSessionMessage(LoungeMessage msg, bool allowCommands)
        {
            if (msg == null) return;
            if (msg.Name == "c")
            {
                var list = msg.Payload as List<object>;
                object first = list != null && list.Count > 0 ? list[0] : msg.Payload;
                string sid = first as string;
                if (!string.IsNullOrEmpty(sid))
                {
                    lock (_sync) { _sid = sid; }
                }
                return;
            }
            if (msg.Name == "S")
            {
                string gsid = msg.Payload as string;
                if (!string.IsNullOrEmpty(gsid))
                {
                    lock (_sync) { _gsessionId = gsid; }
                }
                return;
            }
            if (msg.Aid > 0)
            {
                lock (_sync)
                {
                    if (msg.Aid > _aid) _aid = msg.Aid;
                }
            }
            if (allowCommands) HandleCommand(msg);
        }

        private void StartRpcThread(int version)
        {
            var thread = new Thread(() => RpcLoop(version));
            thread.IsBackground = true;
            thread.Name = "YouTubeTvRpc";
            thread.Start();
        }

        private void AbortRpc()
        {
            long handle;
            lock (_rpcLock)
            {
                handle = _rpcStreamHandle;
                _rpcStreamHandle = 0;
            }
            if (handle > 0)
            {
                try { RustBridge.CloseHttpStream(handle); } catch { }
            }
        }

        private void RpcLoop(int version)
        {
            try
            {
                while (!_stopped && version == CurrentVersion)
                {
                    long handle = 0;
                    try
                    {
                        string url = BindUrl + "?" + BuildQuery("rpc");
                        string headersJson = Json.Serialize(HttpHeaders());
                        handle = RustBridge.OpenHttpStream("GET", url, headersJson, "", "", 0);
                        if (handle <= 0) throw new Exception("native HTTP stream open failed");
                        lock (_rpcLock) { _rpcStreamHandle = handle; }
                        var pending = new StringBuilder();
                        while (!_stopped && version == CurrentVersion)
                        {
                            string json = RustBridge.ReadHttpStream(handle, 500);
                            Dictionary<string, object> response = Json.ParseObject(json);
                            bool ok = Json.GetBool(response, "ok");
                            string error = Json.GetString(response, "error") ?? "";
                            if (!ok)
                            {
                                if (!_stopped && version == CurrentVersion)
                                    throw new Exception(string.IsNullOrEmpty(error) ? "native HTTP stream error" : error);
                                break;
                            }
                            string chunk = Json.GetString(response, "chunk") ?? "";
                            if (chunk.Length > 0)
                            {
                                pending.Append(chunk);
                                ProcessPendingLines(pending);
                            }
                            if (Json.GetBool(response, "done")) break;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!_stopped && version == CurrentVersion)
                            SetStatus("rpc: " + ex.Message);
                    }
                    finally
                    {
                        lock (_rpcLock)
                        {
                            if (_rpcStreamHandle == handle) _rpcStreamHandle = 0;
                        }
                        if (handle > 0)
                        {
                            try { RustBridge.CloseHttpStream(handle); } catch { }
                        }
                    }
                    if (!_stopped && version == CurrentVersion)
                        Thread.Sleep(1200);
                }
            }
            finally
            {
                if (version == CurrentVersion) _rpcAlive = false;
            }
        }

        private void ProcessPendingLines(StringBuilder pending)
        {
            while (pending.Length > 0)
            {
                int newline = -1;
                for (int i = 0; i < pending.Length; i++)
                {
                    if (pending[i] == '\n') { newline = i; break; }
                }
                if (newline < 0) return;
                string line = pending.ToString(0, newline).Trim();
                pending.Remove(0, newline + 1);
                if (line.Length == 0) continue;
                List<LoungeMessage> messages = ParseMessages(line);
                for (int i = 0; i < messages.Count; i++)
                    ProcessSessionMessage(messages[i], true);
            }
        }

        private string BuildQuery(string type)
        {
            var fields = new Dictionary<string, string>();
            lock (_sendLock)
            {
                fields["device"] = "LOUNGE_SCREEN";
                fields["id"] = _deviceId;
                fields["obfuscatedGaiaId"] = "";
                fields["name"] = ScreenName;
                fields["app"] = ScreenApp;
                fields["theme"] = Theme;
                fields["capabilities"] = "dsp,mic,dpa,ntb";
                fields["cst"] = "m";
                fields["mdxVersion"] = "2";
                fields["loungeIdToken"] = _loungeToken;
                fields["VER"] = "8";
                fields["v"] = "2";
                fields["zx"] = NewZx();
                fields["t"] = "1";
                if (!string.IsNullOrEmpty(_screenIdSecret))
                {
                    fields["screenIdSecret"] = _screenIdSecret;
                    fields["enforce_screen_id_secret_validation"] = "true";
                }
                if (type == "initSession")
                {
                    fields["deviceInfo"] = DeviceInfoJson;
                    fields["RID"] = _rid.ToString(CultureInfo.InvariantCulture);
                    fields["CVER"] = "1";
                    _rid++;
                }
                else if (type == "sendMessage")
                {
                    fields["deviceInfo"] = DeviceInfoJson;
                    fields["SID"] = _sid;
                    fields["RID"] = _rid.ToString(CultureInfo.InvariantCulture);
                    fields["AID"] = _aid.ToString(CultureInfo.InvariantCulture);
                    fields["gsessionid"] = _gsessionId;
                    _aid++;
                    _rid++;
                }
                else
                {
                    fields["RID"] = "rpc";
                    fields["SID"] = _sid;
                    fields["CI"] = "0";
                    fields["AID"] = _aid.ToString(CultureInfo.InvariantCulture);
                    fields["gsessionid"] = _gsessionId;
                    fields["TYPE"] = "xmlhttp";
                }
            }
            return Http.EncodeForm(fields);
        }

        private string BuildQueryForSend(int? responseAid)
        {
            var fields = new Dictionary<string, string>();
            lock (_sendLock)
            {
                int paramAid;
                if (responseAid.HasValue && responseAid.Value > 0)
                {
                    paramAid = _aid > 0 ? Math.Max(_aid, responseAid.Value) : responseAid.Value;
                    _aid = paramAid;
                }
                else
                {
                    paramAid = _aid;
                    _aid++;
                }
                fields["device"] = "LOUNGE_SCREEN";
                fields["id"] = _deviceId;
                fields["obfuscatedGaiaId"] = "";
                fields["name"] = ScreenName;
                fields["app"] = ScreenApp;
                fields["theme"] = Theme;
                fields["capabilities"] = "dsp,mic,dpa,ntb";
                fields["cst"] = "m";
                fields["mdxVersion"] = "2";
                fields["loungeIdToken"] = _loungeToken;
                fields["VER"] = "8";
                fields["v"] = "2";
                fields["zx"] = NewZx();
                fields["t"] = "1";
                if (!string.IsNullOrEmpty(_screenIdSecret))
                {
                    fields["screenIdSecret"] = _screenIdSecret;
                    fields["enforce_screen_id_secret_validation"] = "true";
                }
                fields["deviceInfo"] = DeviceInfoJson;
                fields["SID"] = _sid;
                fields["RID"] = _rid.ToString(CultureInfo.InvariantCulture);
                fields["AID"] = paramAid.ToString(CultureInfo.InvariantCulture);
                fields["gsessionid"] = _gsessionId;
                _rid++;
            }
            return Http.EncodeForm(fields);
        }

        private string NewZx()
        {
            return Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        private static List<LoungeMessage> ParseMessages(string data)
        {
            var result = new List<LoungeMessage>();
            if (string.IsNullOrEmpty(data)) return result;
            string clean = data.Replace("\r", "").Replace("\n", "");
            MatchCollection matches = Regex.Matches(
                clean, "\\[(\\d+),\\[\"(.+?)\"(?:,(.*?))?\\]\\]");
            for (int i = 0; i < matches.Count; i++)
            {
                Match m = matches[i];
                var msg = new LoungeMessage();
                int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out msg.Aid);
                msg.Name = m.Groups[2].Value;
                if (m.Groups.Count > 3 && m.Groups[3].Success)
                {
                    string payloadText = m.Groups[3].Value;
                    try
                    {
                        List<object> arr = Json.ParseArray("[" + payloadText + "]");
                        if (arr.Count == 1) msg.Payload = arr[0];
                        else msg.Payload = arr;
                    }
                    catch { msg.Payload = payloadText; }
                }
                result.Add(msg);
            }
            return result;
        }

        private void SendMessages(List<OutMessage> messages)
        {
            if (messages == null || messages.Count == 0) return;
            string sid, gsid;
            lock (_sync)
            {
                sid = _sid;
                gsid = _gsessionId;
            }
            if (string.IsNullOrEmpty(sid) || string.IsNullOrEmpty(gsid)) return;
            int? aid = messages[0].Aid;
            string query = BuildQueryForSend(aid);
            var fields = new Dictionary<string, string>();
            lock (_sendLock)
            {
                fields["count"] = messages.Count.ToString(CultureInfo.InvariantCulture);
                fields["ofs"] = _ofs.ToString(CultureInfo.InvariantCulture);
                _ofs += messages.Count;
            }
            for (int i = 0; i < messages.Count; i++)
            {
                OutMessage msg = messages[i];
                fields["req" + i + "__sc"] = msg.Name;
                if (msg.Payload != null)
                {
                    foreach (var pair in msg.Payload)
                    {
                        if (pair.Value == null) continue;
                        fields["req" + i + "_" + pair.Key] = Convert.ToString(pair.Value, CultureInfo.InvariantCulture);
                    }
                }
            }
            try
            {
                string body = Http.EncodeForm(fields);
                Http.Request("POST", BindUrl + "?" + query, body,
                    "application/x-www-form-urlencoded", HttpHeaders(), 10000);
            }
            catch { }
        }

        private void HandleCommand(LoungeMessage msg)
        {
            string name = msg.Name ?? "";
            Dictionary<string, object> payload = msg.Payload as Dictionary<string, object>;
            if (payload == null) payload = new Dictionary<string, object>();
            int? aid = msg.Aid > 0 ? (int?)msg.Aid : null;

            if (name == "loungeStatus")
            {
                bool nowHas = ParseSenderPresence(payload);
                bool was = _hasSenders;
                _hasSenders = nowHas;
                if (nowHas && !was)
                {
                    SendInitialState(aid);
                }
                return;
            }
            if (name == "getNowPlaying")
            {
                SendCurrentState(aid, true, false, false);
                return;
            }
            if (name == "setPlaylist")
            {
                string ids = PayloadString(payload, "videoIds");
                List<string> videoIds = SplitIds(ids);
                if (videoIds.Count == 0) return;
                string listId = PayloadString(payload, "listId");
                if (!string.IsNullOrEmpty(listId)) lock (_sync) { _listId = listId; }
                string videoId = PayloadString(payload, "videoId");
                int index = ParseInt(PayloadString(payload, "currentIndex"), 0);
                if (!string.IsNullOrEmpty(videoId))
                {
                    int found = videoIds.IndexOf(videoId);
                    if (found >= 0) index = found;
                }
                long positionMs = (long)(ParseDouble(PayloadString(payload, "currentTime"), 0) * 1000.0);
                _station.TvSetPlaylist(videoIds, index, positionMs, true);
                ResetLastSent();
                return;
            }
            if (name == "updatePlaylist")
            {
                List<string> videoIds = SplitIds(PayloadString(payload, "videoIds"));
                if (videoIds.Count == 0) return;
                string listId = PayloadString(payload, "listId");
                if (!string.IsNullOrEmpty(listId)) lock (_sync) { _listId = listId; }
                _station.TvUpdatePlaylist(videoIds);
                ResetLastSent();
                return;
            }
            if (name == "next")
            {
                _station.TvNext();
                return;
            }
            if (name == "previous")
            {
                _station.TvPrevious();
                return;
            }
            if (name == "pause" || name == "stopVideo")
            {
                _station.TvSetPaused(true);
                return;
            }
            if (name == "play")
            {
                _station.TvSetPaused(false);
                return;
            }
            if (name == "seekTo")
            {
                double seconds = ParseDouble(PayloadString(payload, "newTime"), -1);
                if (seconds >= 0) _station.TvSeek((long)(seconds * 1000.0));
                return;
            }
            if (name == "getVolume")
            {
                SendVolume(aid);
                return;
            }
            if (name == "setVolume")
            {
                int level = ParseInt(PayloadString(payload, "volume"), _volumeLevel);
                if (level < 0) level = 0;
                if (level > 100) level = 100;
                string mutedText = PayloadString(payload, "muted");
                bool muted = _muted;
                if (mutedText.Length > 0) muted = mutedText == "true" || mutedText == "True";
                _volumeLevel = level;
                _muted = muted;
                _station.TvSetVolume(muted ? 0f : level / 100f);
                SendVolume(aid);
                return;
            }
            if (name == "setAutoplayMode")
            {
                var response = new OutMessage { Name = "onAutoplayModeChanged", Aid = aid };
                string mode = PayloadString(payload, "autoplayMode");
                response.Payload["autoplayMode"] = string.IsNullOrEmpty(mode) ? "ENABLED" : mode;
                SendMessages(new List<OutMessage> { response });
                return;
            }
        }

        private bool ParseSenderPresence(Dictionary<string, object> payload)
        {
            string devicesText = PayloadString(payload, "devices");
            if (string.IsNullOrEmpty(devicesText)) return _hasSenders;
            try
            {
                List<object> devices = Json.ParseArray(devicesText);
                for (int i = 0; i < devices.Count; i++)
                {
                    var device = devices[i] as Dictionary<string, object>;
                    if (device == null) continue;
                    string type = Json.GetString(device, "type") ?? "";
                    if (string.Equals(type, "REMOTE_CONTROL", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static List<string> SplitIds(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            string[] parts = text.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string id = parts[i].Trim();
                if (id.Length == 0) continue;
                if (!result.Contains(id)) result.Add(id);
            }
            return result;
        }

        private static string PayloadString(Dictionary<string, object> payload, string key)
        {
            if (payload == null) return "";
            object value;
            if (!payload.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        private static int ParseInt(string text, int fallback)
        {
            int value;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return value;
            return fallback;
        }

        private static double ParseDouble(string text, double fallback)
        {
            double value;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return value;
            return fallback;
        }

        private void ResetLastSent()
        {
            lock (_sync) { ResetLastSentLocked(); }
        }

        private void ResetLastSentLocked()
        {
            _lastStatus = -99;
            _lastVideoId = "";
            _lastIndex = -99;
            _lastCount = -1;
            _lastPositionSecond = -99;
            _lastStateSendTicks = 0;
            _cpn = "";
        }

        private int MapStatus(TrackListState state)
        {
            if (state == null) return 4; // STOPPED
            string s = state.State ?? "";
            if (s == "playing")
                return state.Paused ? 2 : 1; // PAUSED / PLAYING
            if (s == "buffering")
                return 3; // LOADING
            return 4; // STOPPED
        }

        private Dictionary<string, object> BuildNowPlayingPayload(TrackListState state)
        {
            var payload = new Dictionary<string, object>();
            int status = MapStatus(state);
            string videoId = state != null && state.CurrentTrack != null
                ? (state.CurrentTrack.Id ?? "") : "";
            if (state != null && !string.IsNullOrEmpty(videoId))
            {
                if (_cpn.Length == 0) _cpn = Guid.NewGuid().ToString("N").Substring(0, 16);
                double position = Math.Max(0, state.PositionMs) / 1000.0;
                double duration = Math.Max(0, state.DurationMs) / 1000.0;
                payload["currentTime"] = position;
                payload["duration"] = duration;
                payload["cpn"] = _cpn;
                payload["loadedTime"] = status == 1 || status == 2 || status == 3 ? duration : 0;
                payload["videoId"] = videoId;
                payload["state"] = status;
                payload["seekableStartTime"] = 0;
                payload["seekableEndTime"] = duration;
                string listId;
                lock (_sync) { listId = _listId; }
                if (!string.IsNullOrEmpty(listId)) payload["listId"] = listId;
                if (state.CurrentIndex >= 0) payload["currentIndex"] = state.CurrentIndex;
            }
            return payload;
        }

        private Dictionary<string, object> BuildStatePayload(TrackListState state)
        {
            int status = MapStatus(state);
            double position = state != null ? Math.Max(0, state.PositionMs) / 1000.0 : 0;
            double duration = state != null ? Math.Max(0, state.DurationMs) / 1000.0 : 0;
            var payload = new Dictionary<string, object>
            {
                { "state", status },
                { "currentTime", position },
                { "duration", duration },
                { "loadedTime", status == 1 || status == 2 || status == 3 ? duration : 0 },
                { "seekableStartTime", 0 },
                { "seekableEndTime", duration },
                { "cpn", _cpn ?? "" }
            };
            return payload;
        }

        private void SendInitialState(int? aid)
        {
            TrackListState state = _station.GetPlaybackState();
            OutMessage nav = BuildNavMessage(aid);
            OutMessage now = BuildNowPlayingMessage(aid, state);
            OutMessage stateMsg = BuildStateMessage(aid, state);
            OutMessage volume = BuildVolumeMessage(aid);
            OutMessage autoplay = new OutMessage { Name = "onAutoplayModeChanged", Aid = aid };
            autoplay.Payload["autoplayMode"] = "ENABLED";
            SendMessages(new List<OutMessage> { nav, now, stateMsg, volume, autoplay });
            lock (_sync)
            {
                _lastVideoId = state != null && state.CurrentTrack != null ? (state.CurrentTrack.Id ?? "") : "";
                _lastStatus = MapStatus(state);
                _lastIndex = state != null ? state.CurrentIndex : -1;
                _lastCount = state != null && state.Queue != null ? state.Queue.Count : 0;
                _lastPositionSecond = state != null ? (int)(state.PositionMs / 1000) : 0;
                _lastStateSendTicks = DateTime.UtcNow.Ticks;
            }
        }

        private void SendCurrentState(int? aid, bool nowPlaying, bool stateChange, bool nav)
        {
            TrackListState state = _station.GetPlaybackState();
            var messages = new List<OutMessage>();
            if (nowPlaying) messages.Add(BuildNowPlayingMessage(aid, state));
            if (stateChange) messages.Add(BuildStateMessage(aid, state));
            if (nav) messages.Add(BuildNavMessage(aid));
            if (messages.Count > 0) SendMessages(messages);
        }

        private OutMessage BuildNavMessage(int? aid)
        {
            TrackListState state = _station.GetPlaybackState();
            int index = state != null ? state.CurrentIndex : -1;
            int count = state != null && state.Queue != null ? state.Queue.Count : 0;
            bool hasPrev = index > 0;
            bool hasNext = index >= 0 && (index < count - 1 || (_station.LoopPlaylist && count > 0));
            var msg = new OutMessage { Name = "onHasPreviousNextChanged", Aid = aid };
            msg.Payload["hasPrevious"] = hasPrev;
            msg.Payload["hasNext"] = hasNext;
            return msg;
        }

        private OutMessage BuildNowPlayingMessage(int? aid, TrackListState state)
        {
            return new OutMessage { Name = "nowPlaying", Aid = aid, Payload = BuildNowPlayingPayload(state) };
        }

        private OutMessage BuildStateMessage(int? aid, TrackListState state)
        {
            return new OutMessage { Name = "onStateChange", Aid = aid, Payload = BuildStatePayload(state) };
        }

        private OutMessage BuildVolumeMessage(int? aid)
        {
            var msg = new OutMessage { Name = "onVolumeChanged", Aid = aid };
            msg.Payload["volume"] = _volumeLevel;
            msg.Payload["muted"] = _muted;
            return msg;
        }

        private void SendVolume(int? aid)
        {
            SendMessages(new List<OutMessage> { BuildVolumeMessage(aid) });
        }

        private void ReportStateIfNeeded()
        {
            if (!_hasSenders)
            {
                lock (_sync) { ResetLastSentLocked(); }
                return;
            }
            TrackListState state = _station.GetPlaybackState();
            int status = MapStatus(state);
            string videoId = state != null && state.CurrentTrack != null ? (state.CurrentTrack.Id ?? "") : "";
            int index = state != null ? state.CurrentIndex : -1;
            int count = state != null && state.Queue != null ? state.Queue.Count : 0;
            int positionSec = state != null ? (int)(Math.Max(0, state.PositionMs) / 1000) : 0;
            long now = DateTime.UtcNow.Ticks;
            bool statusChanged, trackChanged, navChanged, periodic;
            lock (_sync)
            {
                statusChanged = status != _lastStatus;
                trackChanged = (videoId ?? "") != (_lastVideoId ?? "");
                navChanged = index != _lastIndex || count != _lastCount;
                periodic = status == 1 && (now - _lastStateSendTicks) >= TimeSpan.TicksPerSecond &&
                    positionSec != _lastPositionSecond;
            }
            if (!statusChanged && !trackChanged && !periodic && !navChanged) return;
            if (trackChanged) _cpn = Guid.NewGuid().ToString("N").Substring(0, 16);
            var messages = new List<OutMessage>();
            if (trackChanged || statusChanged)
                messages.Add(BuildNowPlayingMessage(null, state));
            if (trackChanged || statusChanged || periodic)
                messages.Add(BuildStateMessage(null, state));
            if (navChanged) messages.Add(BuildNavMessage(null));
            if (messages.Count > 0) SendMessages(messages);
            lock (_sync)
            {
                _lastStatus = status;
                _lastVideoId = videoId ?? "";
                _lastIndex = index;
                _lastCount = count;
                _lastPositionSecond = positionSec;
                _lastStateSendTicks = now;
            }
        }

        private void RefreshPairingCodeIfNeeded()
        {
            long now = DateTime.UtcNow.Ticks;
            string token, screenId, deviceId;
            lock (_sync)
            {
                if (_pairingNextTicks > now) return;
                token = _loungeToken;
                screenId = _screenId;
                deviceId = _deviceId;
            }
            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(screenId)) return;
            string secret;
            lock (_sync) { secret = _screenIdSecret; }
            var fields = new Dictionary<string, string>
            {
                { "access_type", "permanent" },
                { "app", ScreenApp },
                { "lounge_token", token },
                { "screen_id", screenId },
                { "screen_name", ScreenName },
                { "device_id", deviceId }
            };
            if (!string.IsNullOrEmpty(secret))
            {
                fields["screenId"] = screenId;
                fields["screenIdSecret"] = secret;
                fields["enforce_screen_id_secret_validation"] = "true";
            }
            try
            {
                HttpResponse response = Http.PostForm(GetPairingCodeUrl, fields, HttpHeaders(), 10000);
                if (response.Ok && response.IsSuccess)
                {
                    string code = (response.Body ?? "").Trim();
                    if (code.Length > 0)
                    {
                        lock (_sync)
                        {
                            _pairingCode = code;
                            _pairingNextTicks = now + TimeSpan.FromMinutes(5).Ticks;
                        }
                        return;
                    }
                }
            }
            catch { }
            lock (_sync) { _pairingNextTicks = now + TimeSpan.FromSeconds(30).Ticks; }
        }

        private void QueueLaunchPairingCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return;
            lock (_sync) { _pendingLaunchCode = code; }
            RegisterPendingLaunchCodeIfNeeded();
        }

        private void RegisterPendingLaunchCodeIfNeeded()
        {
            string code;
            string token, screenId, deviceId;
            lock (_sync)
            {
                code = _pendingLaunchCode;
                token = _loungeToken;
                screenId = _screenId;
                deviceId = _deviceId;
            }
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(token) ||
                string.IsNullOrEmpty(screenId))
                return;
            lock (_sync) { _pendingLaunchCode = ""; }
            string secret;
            lock (_sync) { secret = _screenIdSecret; }
            var fields = new Dictionary<string, string>
            {
                { "access_type", "permanent" },
                { "app", ScreenApp },
                { "pairing_code", code },
                { "screen_id", screenId },
                { "screen_name", ScreenName },
                { "device_id", deviceId }
            };
            if (!string.IsNullOrEmpty(secret))
            {
                fields["screenId"] = screenId;
                fields["screenIdSecret"] = secret;
                fields["enforce_screen_id_secret_validation"] = "true";
            }
            try
            {
                HttpResponse response = Http.PostForm(RegisterPairingCodeUrl, fields, HttpHeaders(), 10000);
                if (response.Ok && response.IsSuccess)
                    SetStatus("paired");
                else
                    SetStatus("pairing: " + (response.Ok ? ("HTTP " + response.StatusCode) : response.Error));
            }
            catch (Exception ex)
            {
                SetStatus("pairing: " + ex.Message);
            }
        }
    }
}
