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

        /// <summary>Stops the active station and releases native buffers.</summary>
        public static void StopPlayback()
        {
            Api.StopPlayback();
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
            Api.StationStop();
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

        /// <summary>Extra output gain multiplier for the current radio (0..2).</summary>
        public static void SetOutputBoost(float boost)
        {
            Api.SetOutputBoost(boost);
        }

        public static bool EnqueueStationTrack(string id, string url, string extension, string title, string artist)
        {
            NativeApi api = Api;
            using (var i = new Utf8String(id ?? ""))
            using (var u = new Utf8String(url ?? ""))
            using (var e = new Utf8String(extension ?? ""))
            using (var t = new Utf8String(title ?? ""))
            using (var a = new Utf8String(artist ?? ""))
            {
                return api.StationUrlEnqueue(i.Pointer, u.Pointer, e.Pointer, t.Pointer, a.Pointer);
            }
        }

        public static bool EnqueueStationTrackAt(string id, string url, string extension, string title, string artist, long startOffsetMs)
        {
            NativeApi api = Api;
            using (var i = new Utf8String(id ?? ""))
            using (var u = new Utf8String(url ?? ""))
            using (var e = new Utf8String(extension ?? ""))
            using (var t = new Utf8String(title ?? ""))
            using (var a = new Utf8String(artist ?? ""))
            {
                return api.StationUrlEnqueueAt(i.Pointer, u.Pointer, e.Pointer, t.Pointer, a.Pointer, startOffsetMs < 0 ? 0 : startOffsetMs);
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

        public static void SetStationStatus(string state, string title, string artist, string error)
        {
            NativeApi api = Api;
            using (var s = new Utf8String(state ?? ""))
            using (var t = new Utf8String(title ?? ""))
            using (var a = new Utf8String(artist ?? ""))
            using (var e = new Utf8String(error ?? ""))
            {
                api.StationSetStatus(s.Pointer, t.Pointer, a.Pointer, e.Pointer);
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

        internal static string WaitHttpCallback(int port, int timeoutMs)
        {
            NativeApi api = Api;
            return TakeString(api, api.HttpWaitCallback(port, timeoutMs));
        }

        /// <summary>Starts background HTTP Range prefetch of a track URL prefix.</summary>
        public static bool PrefetchUrl(string url, int maxBytes)
        {
            NativeApi api = Api;
            using (var u = new Utf8String(url ?? ""))
            {
                return api.PrefetchUrl(u.Pointer, maxBytes);
            }
        }

        /// <summary>Downloads and keeps a full playlist track in RAM for reuse.</summary>
        public static bool CacheTrackUrl(string url, int maxBytes)
        {
            NativeApi api = Api;
            using (var u = new Utf8String(url ?? ""))
            {
                return api.CacheUrl(u.Pointer, maxBytes);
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
