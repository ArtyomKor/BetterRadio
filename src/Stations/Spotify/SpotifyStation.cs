using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BetterRadio.Api;
using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    internal sealed class SpotifyStation : RadioStation
    {
        private readonly Authorization _auth;
        private readonly SpotifyPremiumAuth _premiumAuth;
        private readonly StationDescriptor _descriptor;
        private readonly object _stateLock = new object();
        private bool _running;
        private int _generation;
        private string _pendingError;
        private bool _hasPendingError;
        private string _lastStatus;
        private bool _premiumChecking;
        private bool _premiumChecked;
        private bool _premiumUsable;
        private string _premiumTokenChecked = "";
        private string _premiumError = "";
        private DateTime _premiumNextCheckUtc = DateTime.MinValue;
        private bool _webLoginFullscreenSaved;
        private bool _webLoginWasFullscreen;
        private bool _webLoginRequestedVisible;
        private bool _webLoginSeenVisible;
        private int _webLoginPendingAction;
        private float _webLoginPendingTime;
        private float _webLoginRequestedAt;
        private static SpotifyStation _activeInstance;
        internal event Action<string> StatusChanged;

        public SpotifyStation(Authorization auth, SpotifyPremiumAuth premiumAuth)
        {
            _auth = auth;
            _premiumAuth = premiumAuth;
            _activeInstance = this;
            _descriptor = new StationDescriptor("spotify", Localization.Get("spotify_name"), "SPOTIFY")
            {
                MinFrequencyMHz = 85.0f,
                MaxFrequencyMHz = 86.0f,
                ChannelOrder = 20
            };
        }

        public override StationDescriptor Descriptor { get { return _descriptor; } }

        public override bool ShowInWindow { get { return false; } }

        public bool HasCredentials
        {
            get
            {
                if (HasPremiumToken()) return true;
                try { if (RustBridge.IsSpotifyWebLoggedIn()) return true; }
                catch { }
                return _auth.HasValidToken("spotify");
            }
        }

        internal bool HasPremiumToken()
        {
            if (!SpotifyPremiumAuth.IsConfigured) return false;
            TokenData token = _auth.GetToken("spotify");
            return token != null && (!string.IsNullOrEmpty(token.AccessToken) || !string.IsNullOrEmpty(token.RefreshToken));
        }

        private static string WebLoginFlagPath
        {
            get
            {
                return Path.Combine(
                    Path.Combine(Application.persistentDataPath, "BetterRadio"),
                    "SpotifyWebLogin.flag");
            }
        }

        internal static bool HasSavedWebLogin()
        {
            try { return File.Exists(WebLoginFlagPath); } catch { return false; }
        }

        private static void MarkWebLogin(bool loggedIn)
        {
            try
            {
                string path = WebLoginFlagPath;
                if (loggedIn)
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    if (!File.Exists(path)) File.WriteAllText(path, "1");
                }
                else if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch { }
        }

        private void StartPremiumCheckIfNeeded()
        {
            if (!HasPremiumToken()) return;
            string token = _auth.GetAccessToken("spotify") ?? "";
            lock (_stateLock)
            {
                if (_premiumChecking) return;
                if (_premiumChecked && token == _premiumTokenChecked &&
                    DateTime.UtcNow < _premiumNextCheckUtc) return;
                _premiumChecking = true;
                _premiumTokenChecked = token;
            }
            var thread = new Thread(() =>
            {
                bool usable = false;
                string error = "";
                try
                {
                    string tokenError;
                    string access = SpotifyPremiumAuth.GetValidAccessToken(_auth, out tokenError);
                    if (!string.IsNullOrEmpty(access))
                    {
                        bool premium, market;
                        SpotifyWebApi.CheckPremiumAndMarket(access, out premium, out market, out error);
                        usable = premium && market;
                    }
                    else
                    {
                        error = tokenError ?? Localization.Get("spotify_premium_required");
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                lock (_stateLock)
                {
                    _premiumChecked = true;
                    _premiumUsable = usable;
                    _premiumError = usable ? "" : error;
                    _premiumChecking = false;
                    _premiumNextCheckUtc = DateTime.UtcNow.AddSeconds(60);
                }
            });
            thread.IsBackground = true;
            thread.Name = "SpotifyPremiumCheck";
            thread.Start();
        }

        public override StationAvailability GetAvailability()
        {
            if (HasPremiumToken())
            {
                StartPremiumCheckIfNeeded();
                bool usable, checking, checkedFlag;
                lock (_stateLock)
                {
                    usable = _premiumUsable;
                    checking = _premiumChecking;
                    checkedFlag = _premiumChecked;
                }
                if (usable) return StationAvailability.Available;
                // Fall back to the browser/web-player session if one exists.
                try
                {
                    if (RustBridge.IsSpotifyWebLoggedIn() || HasSavedWebLogin()) return StationAvailability.Available;
                }
                catch { }
                if (checking || !checkedFlag) return StationAvailability.Pending;
                return GetWebAvailability();
            }
            return GetWebAvailability();
        }

        private StationAvailability GetWebAvailability()
        {
            bool loggedIn = false;
            try { loggedIn = RustBridge.IsSpotifyWebLoggedIn(); } catch { }
            if (loggedIn)
            {
                MarkWebLogin(true);
                return StationAvailability.Available;
            }
            // Do not launch the hidden WebView2 from availability checks: starting
            // WebView2 at game load can steal input focus from the game. Use the
            // persisted login flag; WebView2 starts only when Spotify is actually
            // selected or when the user opens the login window.
            if (HasSavedWebLogin()) return StationAvailability.Available;
            return StationAvailability.Unavailable;
        }

        private void QueueError(int generation, string message)
        {
            lock (_stateLock)
            {
                if (generation != _generation) return;
                _pendingError = message;
                _hasPendingError = true;
            }
        }

        public override bool Start(StationContext context)
        {
            try
            {
                bool premiumUsable;
                lock (_stateLock) premiumUsable = _premiumUsable;
                if (HasPremiumToken() && premiumUsable)
                {
                    string tokenError;
                    string token = SpotifyPremiumAuth.GetValidAccessToken(_auth, out tokenError);
                    if (string.IsNullOrEmpty(token))
                    {
                        string message = tokenError ?? "Spotify auth error";
                        context.ReportError(message);
                        context.LogError(message);
                        return false;
                    }
                    List<string> uris = SpotifyWebApi.GetTrackUris(token);
                    if (uris.Count == 0)
                    {
                        string message = Localization.Get("spotify_premium_no_tracks");
                        context.ReportError(message);
                        context.LogError(message);
                        return false;
                    }
                    if (!context.Audio.StartService("spotify", token))
                    {
                        string message = Localization.Get("spotify_start_failed");
                        context.ReportError(message);
                        context.LogError(message);
                        return false;
                    }
                    int generation;
                    lock (_stateLock)
                    {
                        _running = true;
                        _generation++;
                        generation = _generation;
                        _pendingError = null;
                        _hasPendingError = false;
                    }
                    context.SetStatus("connecting", "", "");
                    var worker = new Thread(() => PrepareSdkPlayback(context, token, uris, generation));
                    worker.IsBackground = true;
                    worker.Name = "SpotifyPremiumWorker";
                    worker.Start();
                    return true;
                }

                // Legacy hidden web-player mode (cookies login).
                if (!RustBridge.IsSpotifyWebLoggedIn() && !HasSavedWebLogin())
                {
                    string message = Localization.Get("spotify_login_needed");
                    context.ReportError(message);
                    context.Log(message);
                    return false;
                }
                bool started = context.Audio.StartService("spotify", "");
                if (!started)
                {
                    string message = Localization.Get("spotify_start_failed");
                    context.ReportError(message);
                    context.LogError(message);
                }
                return started;
            }
            catch (Exception ex)
            {
                string message = Localization.Format("spotify_start_error", ex.Message);
                context.ReportError(message);
                context.LogError(message);
                return false;
            }
        }

        private void PrepareSdkPlayback(StationContext context, string token, List<string> uris, int generation)
        {
            try
            {
                string deviceId = "";
                DateTime deadline = DateTime.UtcNow.AddSeconds(20);
                while (DateTime.UtcNow < deadline)
                {
                    lock (_stateLock) { if (!_running || generation != _generation) return; }
                    string id = RustBridge.GetSpotifySdkDeviceId();
                    if (!string.IsNullOrEmpty(id)) { deviceId = id; break; }
                    Thread.Sleep(200);
                }
                if (string.IsNullOrEmpty(deviceId))
                {
                    QueueError(generation, Localization.Get("spotify_premium_sdk_timeout"));
                    return;
                }
                string error;
                if (!SpotifyWebApi.Play(token, deviceId, uris, out error))
                {
                    QueueError(generation, "Spotify playback error: " + error);
                }
            }
            catch (Exception ex)
            {
                QueueError(generation, ex.Message);
            }
        }

        public override bool Skip()
        {
            try { return RustBridge.SkipSpotifyTrack(); }
            catch { return false; }
        }

        public override void Stop()
        {
            try { RustBridge.NotifySpotifyPause(); } catch { }
            lock (_stateLock)
            {
                _running = false;
                _generation++;
                _pendingError = null;
                _hasPendingError = false;
            }
            if (Context != null) Context.Audio.Stop();
        }

        private void SuspendWebLoginFullscreen()
        {
            if (!Screen.fullScreen || _webLoginFullscreenSaved) return;
            _webLoginWasFullscreen = true;
            _webLoginFullscreenSaved = true;
            try { Screen.fullScreen = false; } catch { }
        }

        private void RestoreWebLoginFullscreen()
        {
            _webLoginPendingAction = 0;
            _webLoginRequestedVisible = false;
            _webLoginSeenVisible = false;
            if (!_webLoginFullscreenSaved) return;
            _webLoginFullscreenSaved = false;
            bool restore = _webLoginWasFullscreen;
            _webLoginWasFullscreen = false;
            if (restore)
            {
                try { Screen.fullScreen = true; } catch { }
            }
        }

        private void ShowWebLoginNow()
        {
            bool shown;
            try
            {
                shown = RustBridge.ToggleSpotifyWindow();
            }
            catch
            {
                RestoreWebLoginFullscreen();
                return;
            }
            if (shown)
            {
                _webLoginRequestedVisible = true;
                _webLoginSeenVisible = false;
                _webLoginRequestedAt = Time.realtimeSinceStartup;
            }
            else
            {
                RestoreWebLoginFullscreen();
            }
        }

        internal bool ToggleWebLoginWindow()
        {
            if (_webLoginPendingAction == 1)
            {
                RestoreWebLoginFullscreen();
                return false;
            }
            bool visible = false;
            try { visible = RustBridge.IsSpotifyWebVisible(); } catch { }
            if (!visible && !_webLoginRequestedVisible && _webLoginPendingAction != 2)
            {
                bool wasFullscreen = false;
                try { wasFullscreen = Screen.fullScreen; } catch { }
                if (wasFullscreen)
                {
                    // Let Unity switch to windowed mode before showing/focusing
                    // WebView2; otherwise the fullscreen game minimizes.
                    SuspendWebLoginFullscreen();
                    _webLoginPendingAction = 1;
                    _webLoginPendingTime = Time.realtimeSinceStartup + 0.15f;
                    return true;
                }
                ShowWebLoginNow();
                return _webLoginRequestedVisible;
            }

            bool newVisible;
            try
            {
                newVisible = RustBridge.ToggleSpotifyWindow();
            }
            catch
            {
                RestoreWebLoginFullscreen();
                throw;
            }
            if (newVisible)
            {
                _webLoginRequestedVisible = true;
                _webLoginSeenVisible = true;
                _webLoginPendingAction = 0;
                _webLoginRequestedAt = Time.realtimeSinceStartup;
                return true;
            }
            _webLoginRequestedVisible = false;
            _webLoginSeenVisible = false;
            _webLoginPendingAction = 2;
            _webLoginPendingTime = Time.realtimeSinceStartup + 0.1f;
            return false;
        }

        internal static void TickStatic()
        {
            SpotifyStation station = _activeInstance;
            if (station != null) station.Tick();
        }

        private void TickWebLoginWindow()
        {
            try
            {
                if (_webLoginPendingAction == 1 && Time.realtimeSinceStartup >= _webLoginPendingTime)
                {
                    _webLoginPendingAction = 0;
                    ShowWebLoginNow();
                }
                else if (_webLoginPendingAction == 2 && Time.realtimeSinceStartup >= _webLoginPendingTime)
                {
                    if (!RustBridge.IsSpotifyWebVisible())
                        RestoreWebLoginFullscreen();
                    else
                        _webLoginPendingTime = Time.realtimeSinceStartup + 0.1f;
                }
                if (_webLoginRequestedVisible)
                {
                    bool visible = RustBridge.IsSpotifyWebVisible();
                    if (visible)
                        _webLoginSeenVisible = true;
                    else if (_webLoginSeenVisible)
                        RestoreWebLoginFullscreen();
                    else if (Time.realtimeSinceStartup - _webLoginRequestedAt > 5f)
                        RestoreWebLoginFullscreen();
                }
            }
            catch { }
        }

        public override void Tick()
        {
            TickWebLoginWindow();
            if (HasPremiumToken()) StartPremiumCheckIfNeeded();
            try
            {
                bool webLogged = RustBridge.IsSpotifyWebLoggedIn();
                if (webLogged) MarkWebLogin(true);
                else if (RustBridge.IsSpotifyWebMetaReceived()) MarkWebLogin(false);
            }
            catch { }
            string error = null;
            lock (_stateLock)
            {
                if (_hasPendingError)
                {
                    error = _pendingError;
                    _hasPendingError = false;
                    _pendingError = null;
                }
            }
            StationContext context = Context;
            if (context != null && error != null)
            {
                context.ReportError(error);
                context.LogError(error);
            }

            string status = BuildStatus();
            if (status != _lastStatus)
            {
                _lastStatus = status;
                Action<string> handler = StatusChanged;
                if (handler != null)
                {
                    try { handler(status); } catch { }
                }
            }
        }

        internal string GetStatusSnapshot()
        {
            return BuildStatus();
        }

        private string BuildStatus()
        {
            bool web = false;
            try { web = RustBridge.IsSpotifyWebLoggedIn() || HasSavedWebLogin(); } catch { web = HasSavedWebLogin(); }
            string status;
            bool premiumUsable, premiumChecked, premiumChecking;
            string premiumError;
            lock (_stateLock)
            {
                premiumUsable = _premiumUsable;
                premiumChecked = _premiumChecked;
                premiumChecking = _premiumChecking;
                premiumError = _premiumError;
            }
            if (HasPremiumToken() && premiumUsable)
            {
                status = Localization.Get("spotify_status_in") + " (Premium API / Web Playback SDK)";
            }
            else if (web)
            {
                status = Localization.Get("spotify_status_in") + " (web player)";
                if (HasPremiumToken() && !string.IsNullOrEmpty(premiumError))
                    status += " | " + premiumError;
            }
            else if (HasPremiumToken() && (premiumChecking || !premiumChecked))
            {
                status = Localization.Get("spotify_premium_checking");
            }
            else if (HasPremiumToken())
            {
                status = (string.IsNullOrEmpty(premiumError) ? Localization.Get("spotify_premium_required") : premiumError)
                    + " | " + Localization.Get("spotify_hidden_no_login");
            }
            else
            {
                status = Localization.Get("spotify_status_out") + " | " + Localization.Get("spotify_hidden_no_login");
            }
            string message = _premiumAuth.Message;
            if (!string.IsNullOrEmpty(message)) status += " | " + message;
            return status;
        }
    }

    internal sealed class SpotifyStationModule : IRadioStationModule
    {
        private Authorization _auth;
        private SpotifyPremiumAuth _premiumAuth;
        private SpotifyStation _station;

        public string Id { get { return "spotify"; } }
        public string Name { get { return "Spotify"; } }

        public void Initialize(IBetterRadioHost host)
        {
            ConfigureWebStorage();
            _auth = new Authorization();
            _auth.LoadTokensFromDisk();
            _premiumAuth = new SpotifyPremiumAuth();
            _station = new SpotifyStation(_auth, _premiumAuth);
            host.RegisterStation(_station);
            host.AddSettingsSection(BuildSettings);
        }

        private static void ConfigureWebStorage()
        {
            try
            {
                string gameDir = null;
                try
                {
                    string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                    gameDir = Path.GetDirectoryName(exe);
                }
                catch { }
                if (string.IsNullOrEmpty(gameDir))
                {
                    try { gameDir = AppDomain.CurrentDomain.BaseDirectory; } catch { }
                }
                string localAppData = null;
                try { localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } catch { }
                string temp = null;
                try { temp = Path.GetTempPath(); } catch { }
                string userDataDir = SpotifyWebStorage.PrepareUserDataDir(gameDir, localAppData, temp);
                RustBridge.SetSpotifyWebUserDataDir(userDataDir);
            }
            catch { }
        }

        private void BuildSettings(StationSettingsPanel panel)
        {
            panel.AddHeader(Localization.Get("spotify_name"));
            StationSettingsLabel label = panel.AddText(_station.GetStatusSnapshot());
            panel.AddButton(Localization.Get("spotify_login_button"), () =>
            {
                try { _station.ToggleWebLoginWindow(); }
                catch (Exception ex) { ModConsole.Error("[BetterRadio] " + Localization.Format("spotify_window_error", ex.Message)); }
            });
            StationSettingsButton signInButton = null;
            StationSettingsButton signOutButton = null;
            Action refreshButtons = () =>
            {
                bool signedIn = _station.HasPremiumToken();
                if (signInButton != null) signInButton.SetVisible(!signedIn);
                if (signOutButton != null) signOutButton.SetVisible(signedIn);
            };
            signInButton = panel.AddButtonWithVisibility(Localization.Get("spotify_premium_signin_button"), () =>
            {
                _premiumAuth.StartSignIn(_auth, () =>
                {
                    label.SetValue(_station.GetStatusSnapshot());
                    refreshButtons();
                });
                label.SetValue(_station.GetStatusSnapshot());
                refreshButtons();
            });
            signOutButton = panel.AddButtonWithVisibility(Localization.Get("spotify_premium_signout_button"), () =>
            {
                _premiumAuth.SignOut(_auth);
                label.SetValue(_station.GetStatusSnapshot());
                refreshButtons();
            });
            _station.StatusChanged += text =>
            {
                label.SetValue(text);
                refreshButtons();
            };
            refreshButtons();
        }
    }
}
