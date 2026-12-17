using System;
using System.Runtime.InteropServices;

namespace BetterRadio
{
    /// <summary>
    /// Low-level bindings to the native <c>radio_core</c> library.
    /// All string arguments/returns are UTF-8 encoded and passed as raw pointers
    /// (Mono's default ANSI marshaling is not reliable for non-ASCII text).
    /// Rust <c>bool</c> is 1 byte, so all boolean values are marshaled as I1.
    /// </summary>
    internal sealed class NativeApi
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void StopPlaybackFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int ReadAudioBufferFn(IntPtr outData, int frames);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool SkipCurrentTrackFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr GetPlaybackInfoFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool SpotifyWebToggleWindowFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool SpotifyWebLoggedInFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool SpotifyWebCheckDoneFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool SpotifyWebMetaReceivedFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool SpotifyWebVisibleFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool SpotifyWebStartFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr SpotifySdkDeviceIdFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool SpotifyWebSetUserDataDirFn(IntPtr dir);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool SpotifyWebSkipNextFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void SpotifyWebNotifyPauseFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void FreeRustStringFn(IntPtr value);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool StationStartFn(IntPtr backend, IntPtr token);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void StationStopFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool StationSkipFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void StationSetPausedFn([MarshalAs(UnmanagedType.I1)] bool paused);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void StationSetGainFn(float gain);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool StationUrlEnqueueFn(
            IntPtr id, IntPtr url, IntPtr extension, IntPtr title, IntPtr artist, IntPtr headersJson);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool StationUrlEnqueueAtFn(
            IntPtr id, IntPtr url, IntPtr extension, IntPtr title, IntPtr artist, IntPtr headersJson, long startMs);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int StationPcmWriteFn(IntPtr data, int samples);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int StationUrlPendingFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr HttpRequestFn(
            IntPtr method,
            IntPtr url,
            IntPtr headersJson,
            IntPtr body,
            IntPtr contentType,
            int timeoutMs);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate long HttpStreamOpenFn(
            IntPtr method, IntPtr url, IntPtr headersJson, IntPtr body, IntPtr contentType, int timeoutMs);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr HttpStreamReadFn(long handle, int timeoutMs);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void HttpStreamCloseFn(long handle);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool PrefetchUrlFn(IntPtr url, int maxBytes, IntPtr headersJson);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool CacheUrlFn(IntPtr url, int maxBytes, IntPtr headersJson);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void ClearCachedTracksFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int WsOpenFn(IntPtr url, IntPtr headersJson);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal delegate bool WsSendFn(int handle, IntPtr text);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void WsCloseFn(int handle);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr WsPollFn(int handle, int timeoutMs);

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

        internal readonly StopPlaybackFn StopPlayback;
        internal readonly ReadAudioBufferFn ReadAudioBuffer;
        internal readonly SkipCurrentTrackFn SkipCurrentTrack;
        internal readonly GetPlaybackInfoFn GetPlaybackInfo;
        internal readonly SpotifyWebToggleWindowFn SpotifyWebToggleWindow;
        internal readonly SpotifyWebLoggedInFn SpotifyWebLoggedIn;
        internal readonly SpotifyWebCheckDoneFn SpotifyWebCheckDone;
        internal readonly SpotifyWebMetaReceivedFn SpotifyWebMetaReceived;
        internal readonly SpotifyWebVisibleFn SpotifyWebVisible;
        internal readonly SpotifyWebStartFn SpotifyWebStart;
        internal readonly SpotifySdkDeviceIdFn SpotifySdkDeviceId;
        internal readonly SpotifyWebSetUserDataDirFn SpotifyWebSetUserDataDir;
        internal readonly SpotifyWebSkipNextFn SpotifyWebSkipNext;
        internal readonly SpotifyWebNotifyPauseFn SpotifyWebNotifyPause;
        internal readonly FreeRustStringFn FreeRustString;
        internal readonly StationStartFn StationStart;
        internal readonly StationStopFn StationStop;
        internal readonly StationSkipFn StationSkip;
        internal readonly StationSetPausedFn StationSetPaused;
        internal readonly StationSetGainFn StationSetGain;
        internal readonly StationUrlEnqueueFn StationUrlEnqueue;
        internal readonly StationUrlEnqueueAtFn StationUrlEnqueueAt;
        internal readonly StationPcmWriteFn StationPcmWrite;
        internal readonly StationUrlPendingFn StationUrlPending;
        internal readonly HttpRequestFn HttpRequest;
        internal readonly HttpStreamOpenFn HttpStreamOpen;
        internal readonly HttpStreamReadFn HttpStreamRead;
        internal readonly HttpStreamCloseFn HttpStreamClose;
        internal readonly PrefetchUrlFn PrefetchUrl;
        internal readonly CacheUrlFn CacheUrl;
        internal readonly ClearCachedTracksFn ClearCachedTracks;
        internal readonly WsOpenFn WsOpen;
        internal readonly WsSendFn WsSend;
        internal readonly WsCloseFn WsClose;
        internal readonly WsPollFn WsPoll;

        internal NativeApi()
        {
            IntPtr module = NativeCoreLoader.LoadCore();

            StopPlayback = Bind<StopPlaybackFn>(module, "stop_playback");
            ReadAudioBuffer = Bind<ReadAudioBufferFn>(module, "read_audio_buffer");
            SkipCurrentTrack = Bind<SkipCurrentTrackFn>(module, "skip_current_track");
            GetPlaybackInfo = Bind<GetPlaybackInfoFn>(module, "get_playback_info");
            SpotifyWebToggleWindow = Bind<SpotifyWebToggleWindowFn>(module, "spotify_web_toggle_window");
            SpotifyWebLoggedIn = Bind<SpotifyWebLoggedInFn>(module, "spotify_web_logged_in");
            SpotifyWebCheckDone = Bind<SpotifyWebCheckDoneFn>(module, "spotify_web_check_done");
            SpotifyWebMetaReceived = Bind<SpotifyWebMetaReceivedFn>(module, "spotify_web_meta_received");
            SpotifyWebVisible = Bind<SpotifyWebVisibleFn>(module, "spotify_web_visible");
            SpotifyWebStart = Bind<SpotifyWebStartFn>(module, "spotify_web_start");
            SpotifySdkDeviceId = Bind<SpotifySdkDeviceIdFn>(module, "spotify_web_sdk_device_id");
            SpotifyWebSetUserDataDir = Bind<SpotifyWebSetUserDataDirFn>(module, "spotify_web_set_user_data_dir");
            SpotifyWebSkipNext = Bind<SpotifyWebSkipNextFn>(module, "spotify_web_skip_next");
            SpotifyWebNotifyPause = Bind<SpotifyWebNotifyPauseFn>(module, "spotify_web_notify_pause");
            FreeRustString = Bind<FreeRustStringFn>(module, "free_rust_string");
            StationStart = Bind<StationStartFn>(module, "station_start");
            StationStop = Bind<StationStopFn>(module, "station_stop");
            StationSkip = Bind<StationSkipFn>(module, "station_skip");
            StationSetPaused = Bind<StationSetPausedFn>(module, "station_set_paused");
            StationSetGain = Bind<StationSetGainFn>(module, "station_set_gain");
            StationUrlEnqueue = Bind<StationUrlEnqueueFn>(module, "station_url_enqueue");
            StationUrlEnqueueAt = Bind<StationUrlEnqueueAtFn>(module, "station_url_enqueue_at");
            StationPcmWrite = Bind<StationPcmWriteFn>(module, "station_pcm_write");
            StationUrlPending = Bind<StationUrlPendingFn>(module, "station_url_pending");
            HttpRequest = Bind<HttpRequestFn>(module, "http_request");
            HttpStreamOpen = Bind<HttpStreamOpenFn>(module, "http_stream_open");
            HttpStreamRead = Bind<HttpStreamReadFn>(module, "http_stream_read");
            HttpStreamClose = Bind<HttpStreamCloseFn>(module, "http_stream_close");
            PrefetchUrl = Bind<PrefetchUrlFn>(module, "prefetch_url");
            CacheUrl = Bind<CacheUrlFn>(module, "cache_url");
            ClearCachedTracks = Bind<ClearCachedTracksFn>(module, "clear_cached_tracks");
            WsOpen = Bind<WsOpenFn>(module, "ws_open");
            WsSend = Bind<WsSendFn>(module, "ws_send");
            WsClose = Bind<WsCloseFn>(module, "ws_close");
            WsPoll = Bind<WsPollFn>(module, "ws_poll");
        }

        private static T Bind<T>(IntPtr module, string name) where T : class
        {
            IntPtr address = GetProcAddress(module, name);
            if (address == IntPtr.Zero)
                throw new EntryPointNotFoundException(Localization.Format("native_function_missing", name));
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }
    }
}
