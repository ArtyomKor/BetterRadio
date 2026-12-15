using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterRadio
{
    /// <summary>
    /// Managed facade over the native radio core (Yandex Music HTTP/decoder,
    /// Spotify WebView2 + WASAPI capture, playback status and OAuth helpers).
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

        /// <summary>Refreshes an OAuth access token using a refresh token.</summary>
        public static string RefreshToken(string provider, string refreshToken, string clientId)
        {
            NativeApi api = Api;
            using (var p = new Utf8String(provider))
            using (var r = new Utf8String(refreshToken))
            using (var c = new Utf8String(clientId))
            {
                return TakeString(api, api.RefreshOAuthToken(p.Pointer, r.Pointer, c.Pointer));
            }
        }

        /// <summary>Requests a Yandex Device Flow code (JSON).</summary>
        public static string RequestYandexDeviceCode()
        {
            NativeApi api = Api;
            return TakeString(api, api.RequestYandexDeviceCode());
        }

        /// <summary>Polls Yandex Device Flow token status (JSON).</summary>
        public static string PollYandexDeviceToken(string deviceCode)
        {
            NativeApi api = Api;
            using (var d = new Utf8String(deviceCode))
            {
                return TakeString(api, api.PollYandexDeviceToken(d.Pointer));
            }
        }

        /// <summary>Starts continuous Yandex "My Wave" playback in a background thread.</summary>
        public static bool StartYandexStation(string accessToken)
        {
            NativeApi api = Api;
            using (var t = new Utf8String(accessToken))
            {
                return api.StartYandexStation(t.Pointer);
            }
        }

        /// <summary>Starts Spotify playback through the hidden official web player (Plan Z).</summary>
        public static bool StartSpotifyStation()
        {
            NativeApi api = Api;
            return api.StartSpotifyStation(IntPtr.Zero);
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

        /// <summary>Starts the hidden WebView2 environment if it is not running yet.</summary>
        public static bool EnsureSpotifyWeb()
        {
            return Api.SpotifyWebStart();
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
