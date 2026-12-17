using System;
using System.Collections.Generic;
using BetterRadio.Api;
using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Yandex Music "My Wave" station implemented entirely in C# on the public
    /// BetterRadio API and TrackListStation engine (native HTTP/WebSocket, JSON,
    /// URL queue, automatic preload/refill/resume). Ynison sync is layered on
    /// top through TrackListSession.
    /// </summary>
    internal sealed class YandexStation : TrackListStation
    {
        private readonly Authorization _auth;
        private readonly StationDescriptor _descriptor;
        private readonly object _stateLock = new object();

        private YandexYnisonClient _ynison;
        private bool _pendingYnisonStart;
        private string _activeToken = "";
        private string _lastYnisonStatus = "";
        private float _nextYnisonCheck;
        private string _lastStatus;

        internal event Action<string> StatusChanged;

        public YandexStation(Authorization auth)
        {
            _auth = auth;
            _descriptor = new StationDescriptor("yandex", Localization.Get("yandex_name"), "YANDEX")
            {
                MinFrequencyMHz = 76.0f,
                MaxFrequencyMHz = 77.0f,
                ChannelOrder = 10
            };
        }

        public override StationDescriptor Descriptor { get { return _descriptor; } }

        public bool HasCredentials
        {
            get
            {
                TokenData t = _auth.GetToken("yandex");
                if (t == null) return false;
                if (_auth.HasValidToken("yandex")) return true;
                return !string.IsNullOrEmpty(t.RefreshToken);
            }
        }

        public override StationAvailability GetAvailability()
        {
            return HasCredentials ? StationAvailability.Available : StationAvailability.Unavailable;
        }

        public override bool ShowInWindow { get { return false; } }

        protected override bool OnStart(StationContext context)
        {
            string token;
            string error;
            if (!_auth.EnsureValidAccessToken("yandex", out token, out error))
            {
                context.ReportError(error);
                context.LogError(error);
                return false;
            }

            lock (_stateLock)
            {
                _activeToken = token;
                _pendingYnisonStart = true;
                _lastYnisonStatus = "";
            }
            return true;
        }

        protected override void OnStop()
        {
            YandexYnisonClient ynison;
            lock (_stateLock)
            {
                ynison = _ynison;
                _ynison = null;
                _pendingYnisonStart = false;
                _activeToken = "";
            }
            ClearFeedSession();
            if (ynison != null) ynison.Stop();
        }

        internal override void OnApplicationQuit()
        {
            YandexYnisonClient ynison;
            lock (_stateLock)
            {
                ynison = _ynison;
                _ynison = null;
                _pendingYnisonStart = false;
            }
            if (ynison != null)
            {
                try { ynison.Stop(); } catch { }
            }
        }

        public override void Tick()
        {
            base.Tick();

            YandexYnisonClient startClient = null;
            YandexYnisonClient ynison;
            lock (_stateLock)
            {
                if (_ynison == null && _pendingYnisonStart &&
                    !string.IsNullOrEmpty(_activeToken) && Session != null && Context != null)
                {
                    startClient = new YandexYnisonClient(
                        _activeToken, Session, AdoptRemoteQueue, delegate { return FeedSessionId; });
                    _ynison = startClient;
                    _pendingYnisonStart = false;
                }
                ynison = _ynison;
            }
            if (startClient != null)
            {
                try { startClient.Start(); } catch { }
            }

            if (ynison != null && Time.time >= _nextYnisonCheck)
            {
                _nextYnisonCheck = Time.time + 2f;
                string status = ynison.Status;
                if (!string.IsNullOrEmpty(status) && status != _lastYnisonStatus)
                {
                    _lastYnisonStatus = status;
                    if (status.StartsWith("error", StringComparison.Ordinal) || status == "connection ended")
                        ModConsole.Error("[BetterRadio] Ynison: " + status);
                }
            }

            // Update module settings label (Tick runs on the main thread for all stations).
            string statusText = HasCredentials
                ? Localization.Get("yandex_status_in")
                : Localization.Get("yandex_status_out");
            if (ynison != null && !string.IsNullOrEmpty(ynison.Status) && Context != null)
                statusText += " | Ynison: " + ynison.Status;
            if (statusText != _lastStatus)
            {
                _lastStatus = statusText;
                Action<string> handler = StatusChanged;
                if (handler != null)
                {
                    try { handler(statusText); } catch { }
                }
            }
        }

        protected override bool CanResolveTracks
        {
            get { return true; }
        }

        protected override ITrack ResolveTrack(ITrack track)
        {
            return ResolveTrackCached(track, 15, delegate(ITrack item)
            {
                string token;
                string error;
                if (!_auth.EnsureValidAccessToken("yandex", out token, out error)) return null;
                try
                {
                    return YandexMusicApi.ResolveTrackForPlayback(token, item);
                }
                catch
                {
                    return null;
                }
            });
        }

        public override TrackBatch FetchTracks(int maxTracks)
        {
            maxTracks = NormalizeMaxTracks(maxTracks);
            string token;
            string error;
            if (!_auth.EnsureValidAccessToken("yandex", out token, out error))
                return ErrorBatch(error);

            try
            {
                Converter<YandexTrack, string> idOf = delegate(YandexTrack t) { return t.Id; };
                TrackBatch batch = FetchFilteredBatch(
                    delegate { return FetchRotorTracks(token); },
                    idOf,
                    delegate(ITrack t)
                    {
                        var yandex = t as YandexTrack;
                        return yandex != null ? yandex.Key : "";
                    },
                    maxTracks);
                if (batch.Tracks.Count == 0)
                    return ErrorBatch("No playable tracks");
                return batch;
            }
            catch (Exception ex)
            {
                return ErrorBatch(ex.Message);
            }
        }

        private List<YandexTrack> FetchRotorTracks(string token)
        {
            try
            {
                YandexRotorBatch rotor = YandexMusicApi.FetchRotorTracks(
                    token, FeedSessionId, SnapshotFeedTailKeys());
                SetFeedSession(rotor.RadioSessionId);
                return rotor.Tracks;
            }
            catch
            {
                ClearFeedSession();
                return YandexMusicApi.FetchRotorBatch(token);
            }
        }
    }

    internal sealed class YandexStationModule : IRadioStationModule
    {
        private Authorization _auth;
        private YandexStation _station;

        public string Id { get { return "yandex"; } }
        public string Name { get { return "Yandex Music"; } }

        public void Initialize(IBetterRadioHost host)
        {
            _auth = new Authorization();
            _auth.LoadTokensFromDisk();
            _station = new YandexStation(_auth);
            host.RegisterStation(_station);
            host.AddSettingsSection(BuildSettings);
        }

        private void BuildSettings(StationSettingsPanel panel)
        {
            panel.AddHeader(Localization.Get("yandex_name"));
            string status = Localization.Get(_station.HasCredentials ? "yandex_status_in" : "yandex_status_out");
            StationSettingsLabel label = panel.AddText(status);
            _station.StatusChanged += text => label.SetValue(text);
            panel.AddButton(Localization.Get("yandex_login_button"), () =>
            {
                _auth.StartDeviceAuthFlow(label.Text);
            });
        }
    }
}
