using System;
using System.Runtime.InteropServices;

namespace BetterRadio
{
    /// <summary>
    /// Low-level bindings to the native <c>radio_core</c> library.
    /// All string arguments/returns are UTF-8 encoded and passed as raw pointers
    /// (Mono's default ANSI marshaling is not reliable for non-ASCII text).
    /// </summary>
    internal sealed class NativeApi
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr RefreshOAuthTokenFn(IntPtr provider, IntPtr refreshToken, IntPtr clientId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr RequestYandexDeviceCodeFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr PollYandexDeviceTokenFn(IntPtr deviceCode);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate bool StartYandexStationFn(IntPtr token);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate bool StartSpotifyStationFn(IntPtr unused);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void StopPlaybackFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int ReadAudioBufferFn(IntPtr outData, int frames);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate bool SkipCurrentTrackFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr GetPlaybackInfoFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate bool SpotifyWebToggleWindowFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate bool SpotifyWebLoggedInFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate bool SpotifyWebStartFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void FreeRustStringFn(IntPtr value);

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

        internal readonly RefreshOAuthTokenFn RefreshOAuthToken;
        internal readonly RequestYandexDeviceCodeFn RequestYandexDeviceCode;
        internal readonly PollYandexDeviceTokenFn PollYandexDeviceToken;
        internal readonly StartYandexStationFn StartYandexStation;
        internal readonly StartSpotifyStationFn StartSpotifyStation;
        internal readonly StopPlaybackFn StopPlayback;
        internal readonly ReadAudioBufferFn ReadAudioBuffer;
        internal readonly SkipCurrentTrackFn SkipCurrentTrack;
        internal readonly GetPlaybackInfoFn GetPlaybackInfo;
        internal readonly SpotifyWebToggleWindowFn SpotifyWebToggleWindow;
        internal readonly SpotifyWebLoggedInFn SpotifyWebLoggedIn;
        internal readonly SpotifyWebStartFn SpotifyWebStart;
        internal readonly FreeRustStringFn FreeRustString;

        internal NativeApi()
        {
            IntPtr module = NativeCoreLoader.LoadCore();

            RefreshOAuthToken = Bind<RefreshOAuthTokenFn>(module, "refresh_oauth_token");
            RequestYandexDeviceCode = Bind<RequestYandexDeviceCodeFn>(module, "request_yandex_device_code");
            PollYandexDeviceToken = Bind<PollYandexDeviceTokenFn>(module, "poll_yandex_device_token");
            StartYandexStation = Bind<StartYandexStationFn>(module, "start_yandex_station");
            StartSpotifyStation = Bind<StartSpotifyStationFn>(module, "start_spotify_station");
            StopPlayback = Bind<StopPlaybackFn>(module, "stop_playback");
            ReadAudioBuffer = Bind<ReadAudioBufferFn>(module, "read_audio_buffer");
            SkipCurrentTrack = Bind<SkipCurrentTrackFn>(module, "skip_current_track");
            GetPlaybackInfo = Bind<GetPlaybackInfoFn>(module, "get_playback_info");
            SpotifyWebToggleWindow = Bind<SpotifyWebToggleWindowFn>(module, "spotify_web_toggle_window");
            SpotifyWebLoggedIn = Bind<SpotifyWebLoggedInFn>(module, "spotify_web_logged_in");
            SpotifyWebStart = Bind<SpotifyWebStartFn>(module, "spotify_web_start");
            FreeRustString = Bind<FreeRustStringFn>(module, "free_rust_string");
        }

        private static T Bind<T>(IntPtr module, string name) where T : class
        {
            IntPtr address = GetProcAddress(module, name);
            if (address == IntPtr.Zero)
                throw new EntryPointNotFoundException("Native function not found: " + name);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }
    }
}
