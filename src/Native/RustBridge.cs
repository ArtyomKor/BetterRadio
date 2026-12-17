using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterRadio
{
    /// <summary>
    /// Managed facade over the native radio core (audio ring buffer/decode,
    /// Spotify WebView2 capture platform, generic HTTP and playback status).
    /// Thread-safe lazy initialization; audio hot path avoids locks after init.
    /// </summary>
    public static class RustBridge
    {
        private static volatile NativeApi _api;
        private static readonly object InitLock = new object();

        private static NativeApi Api
        {
            get
            {
                NativeApi api = _api;
                if (api != null) return api;
                lock (InitLock)
                {
                    if (_api == null) _api = new NativeApi();
                    return _api;
                }
            }
        }

        /// <summary>
        /// Stops the active station and releases native buffers. Does not
        /// initialize the native core: if it was never loaded, nothing is
        /// playing and shutdown must not load the DLL / touch core files.
        /// </summary>
        public static void StopPlayback()
        {
            NativeApi api = _api;
            if (api != null) api.StopPlayback();
        }

        /// <summary>Reads interleaved stereo f32 PCM from the native ring buffer.</summary>
        public static unsafe int ReadAudioBuffer(float[] buffer, int frames)
        {
            if (buffer == null || buffer.Length == 0 || frames <= 0) return 0;
            NativeApi api = Api;
            fixed (float* ptr = buffer)
            {
                return api.ReadAudioBuffer((IntPtr)ptr, frames);
            }
        }

        /// <summary>Skips to the next track of the currently active station.</summary>
        public static bool SkipCurrentTrack()
        {
            return Api.SkipCurrentTrack();
        }

        /// <summary>Returns a flat JSON object describing the native playback state.</summary>
        public static string GetPlaybackInfo()
        {
            NativeApi api = Api;
            return TakeString(api, api.GetPlaybackInfo());
        }

        /// <summary>Shows or hides the Spotify WebView2 login window.</summary>
        public static bool ToggleSpotifyWindow()
        {
            return Api.SpotifyWebToggleWindow();
        }

        /// <summary>True when the Spotify web player has an authenticated session.</summary>
        public static bool IsSpotifyWebLoggedIn()
        {
            return Api.SpotifyWebLoggedIn();
        }

        /// <summary>True once the Spotify web player has reported its auth state (or failed to start).</summary>
        public static bool IsSpotifyWebCheckDone()
        {
            return Api.SpotifyWebCheckDone();
        }

        /// <summary>True once the loaded Spotify web page itself has reported auth metadata.</summary>
        public static bool IsSpotifyWebMetaReceived()
        {
            return Api.SpotifyWebMetaReceived();
        }

        /// <summary>True while the Spotify login window is currently visible.</summary>
        public static bool IsSpotifyWebVisible()
        {
            return Api.SpotifyWebVisible();
        }

        /// <summary>Starts the hidden WebView2 environment if it is not running yet.</summary>
        public static bool EnsureSpotifyWeb()
        {
            return Api.SpotifyWebStart();
        }

        /// <summary>Returns the Spotify Web Playback SDK device id (empty until ready).</summary>
        public static string GetSpotifySdkDeviceId()
        {
            NativeApi api = Api;
            return TakeString(api, api.SpotifySdkDeviceId());
        }

        /// <summary>Sets the WebView2/Chromium user-data directory before startup.</summary>
        public static bool SetSpotifyWebUserDataDir(string dir)
        {
            NativeApi api = Api;
            using (var d = new Utf8String(dir ?? ""))
            {
                return api.SpotifyWebSetUserDataDir(d.Pointer);
            }
        }

        /// <summary>Skips to the next track in the Spotify web player.</summary>
        public static bool SkipSpotifyTrack()
        {
            return Api.SpotifyWebSkipNext();
        }

        /// <summary>Pauses the Spotify web player and lowers WebView2 memory usage.</summary>
        public static void NotifySpotifyPause()
        {
            Api.SpotifyWebNotifyPause();
        }

        /// <summary>Starts a generic station backend: spotify, url or pcm.</summary>
        public static bool StartStation(string backend, string token)
        {
            NativeApi api = Api;
            using (var b = new Utf8String(backend))
            using (var t = new Utf8String(token ?? ""))
            {
                return api.StationStart(b.Pointer, t.Pointer);
            }
        }

        public static void StopStation()
        {
            NativeApi api = _api;
            if (api != null) api.StationStop();
        }

        public static bool SkipStation()
        {
            return Api.StationSkip();
        }

        public static void SetStationPaused(bool paused)
        {
            Api.StationSetPaused(paused);
        }

        public static void SetStationGain(float gain)
        {
            Api.StationSetGain(gain);
        }

        public static bool EnqueueStationTrack(string id, string url, string extension, string title, string artist)
        {
            return EnqueueStationTrack(id, url, extension, title, artist, "");
        }

        public static bool EnqueueStationTrack(string id, string url, string extension, string title, string artist, string headersJson)
        {
            NativeApi api = Api;
            using (var i = new Utf8String(id ?? ""))
            using (var u = new Utf8String(url ?? ""))
            using (var e = new Utf8String(extension ?? ""))
            using (var t = new Utf8String(title ?? ""))
            using (var a = new Utf8String(artist ?? ""))
            using (var h = new Utf8String(headersJson ?? ""))
            {
                return api.StationUrlEnqueue(i.Pointer, u.Pointer, e.Pointer, t.Pointer, a.Pointer, h.Pointer);
            }
        }

        public static bool EnqueueStationTrackAt(string id, string url, string extension, string title, string artist, long startOffsetMs)
        {
            return EnqueueStationTrackAt(id, url, extension, title, artist, "", startOffsetMs);
        }

        public static bool EnqueueStationTrackAt(
            string id, string url, string extension, string title, string artist, string headersJson, long startOffsetMs)
        {
            NativeApi api = Api;
            using (var i = new Utf8String(id ?? ""))
            using (var u = new Utf8String(url ?? ""))
            using (var e = new Utf8String(extension ?? ""))
            using (var t = new Utf8String(title ?? ""))
            using (var a = new Utf8String(artist ?? ""))
            using (var h = new Utf8String(headersJson ?? ""))
            {
                return api.StationUrlEnqueueAt(i.Pointer, u.Pointer, e.Pointer, t.Pointer, a.Pointer, h.Pointer,
                    startOffsetMs < 0 ? 0 : startOffsetMs);
            }
        }

        public static int GetUrlQueuePendingCount()
        {
            return Api.StationUrlPending();
        }

        public static unsafe int WriteStationPcm(float[] samples, int sampleCount)
        {
            if (samples == null || sampleCount <= 0) return 0;
            if (sampleCount > samples.Length) sampleCount = samples.Length;
            NativeApi api = Api;
            fixed (float* ptr = samples)
            {
                return api.StationPcmWrite((IntPtr)ptr, sampleCount);
            }
        }

        internal static string HttpRequest(
            string method,
            string url,
            string headersJson,
            string body,
            string contentType,
            int timeoutMs)
        {
            NativeApi api = Api;
            using (var m = new Utf8String(method ?? ""))
            using (var u = new Utf8String(url ?? ""))
            using (var h = new Utf8String(headersJson ?? ""))
            using (var b = new Utf8String(body ?? ""))
            using (var c = new Utf8String(contentType ?? ""))
            {
                return TakeString(api, api.HttpRequest(m.Pointer, u.Pointer, h.Pointer, b.Pointer, c.Pointer, timeoutMs));
            }
        }

        /// <summary>Opens a streaming HTTP request in the native core; returns a handle or 0.</summary>
        public static long OpenHttpStream(
            string method, string url, string headersJson, string body, string contentType, int timeoutMs)
        {
            NativeApi api = Api;
            using (var m = new Utf8String(method ?? "GET"))
            using (var u = new Utf8String(url ?? ""))
            using (var h = new Utf8String(headersJson ?? ""))
            using (var b = new Utf8String(body ?? ""))
            using (var c = new Utf8String(contentType ?? ""))
            {
                return api.HttpStreamOpen(m.Pointer, u.Pointer, h.Pointer, b.Pointer, c.Pointer, timeoutMs);
            }
        }

        /// <summary>Reads the next streamed chunk as JSON: {ok, chunk, done, error}.</summary>
        public static string ReadHttpStream(long handle, int timeoutMs)
        {
            NativeApi api = Api;
            return TakeString(api, api.HttpStreamRead(handle, timeoutMs));
        }

        public static void CloseHttpStream(long handle)
        {
            if (handle <= 0) return;
            Api.HttpStreamClose(handle);
        }

        /// <summary>Starts background HTTP Range prefetch of a track URL prefix.</summary>
        public static bool PrefetchUrl(string url, int maxBytes)
        {
            return PrefetchUrl(url, maxBytes, "");
        }

        public static bool PrefetchUrl(string url, int maxBytes, string headersJson)
        {
            NativeApi api = Api;
            using (var u = new Utf8String(url ?? ""))
            using (var h = new Utf8String(headersJson ?? ""))
            {
                return api.PrefetchUrl(u.Pointer, maxBytes, h.Pointer);
            }
        }

        /// <summary>Downloads and keeps a full playlist track in RAM for reuse.</summary>
        public static bool CacheTrackUrl(string url, int maxBytes)
        {
            return CacheTrackUrl(url, maxBytes, "");
        }

        public static bool CacheTrackUrl(string url, int maxBytes, string headersJson)
        {
            NativeApi api = Api;
            using (var u = new Utf8String(url ?? ""))
            using (var h = new Utf8String(headersJson ?? ""))
            {
                return api.CacheUrl(u.Pointer, maxBytes, h.Pointer);
            }
        }

        /// <summary>Clears persistent (playlist) track cache entries.</summary>
        public static void ClearCachedTracks()
        {
            Api.ClearCachedTracks();
        }

        internal static int WsOpen(string url, string headersJson)
        {
            NativeApi api = Api;
            using (var u = new Utf8String(url ?? ""))
            using (var h = new Utf8String(headersJson ?? ""))
            {
                return api.WsOpen(u.Pointer, h.Pointer);
            }
        }

        internal static bool WsSend(int handle, string text)
        {
            NativeApi api = Api;
            using (var t = new Utf8String(text ?? ""))
            {
                return api.WsSend(handle, t.Pointer);
            }
        }

        internal static void WsClose(int handle)
        {
            Api.WsClose(handle);
        }

        internal static string WsPoll(int handle, int timeoutMs)
        {
            NativeApi api = Api;
            return TakeString(api, api.WsPoll(handle, timeoutMs));
        }

        private static string TakeString(NativeApi api, IntPtr pointer)
        {
            if (pointer == IntPtr.Zero) return null;
            try
            {
                return ReadUtf8(pointer);
            }
            finally
            {
                api.FreeRustString(pointer);
            }
        }

        private static string ReadUtf8(IntPtr pointer)
        {
            int length = 0;
            while (Marshal.ReadByte(pointer, length) != 0) length++;
            if (length == 0) return string.Empty;
            byte[] bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>RAII wrapper for a UTF-8 string allocated in unmanaged memory.</summary>
        private sealed class Utf8String : IDisposable
        {
            internal readonly IntPtr Pointer;

            internal Utf8String(string value)
            {
                if (value == null) value = string.Empty;
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                Pointer = Marshal.AllocHGlobal(bytes.Length + 1);
                Marshal.Copy(bytes, 0, Pointer, bytes.Length);
                Marshal.WriteByte(Pointer, bytes.Length, 0);
            }

            public void Dispose()
            {
                Marshal.FreeHGlobal(Pointer);
            }
        }
    }
}
