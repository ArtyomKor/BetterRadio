using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using BetterRadio.Api;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Spotify Premium browser OAuth (Authorization Code + PKCE) and Web API
    /// helper. Audio playback uses the official Spotify Web Playback SDK inside
    /// the hidden WebView2 (captured by the native WASAPI engine).
    /// </summary>
    internal sealed class SpotifyPremiumAuth
    {
        private const string RedirectUri = "http://127.0.0.1:8766/callback";
        private const string Scopes = "streaming user-read-private user-read-email user-read-playback-state user-modify-playback-state user-read-currently-playing user-library-read user-top-read user-read-recently-played";
        private readonly object _sync = new object();
        private string _message = "";

        public static string ClientId
        {
            get { return BuildCredentials.SpotifyClientId ?? ""; }
        }

        public static bool IsConfigured
        {
            get
            {
                string id = ClientId;
                return !string.IsNullOrEmpty(id) && !id.StartsWith("YOUR_", StringComparison.Ordinal);
            }
        }

        public string Message { get { lock (_sync) { return _message; } } }

        private void SetMessage(string message)
        {
            lock (_sync) { _message = message ?? ""; }
        }

        public void StartSignIn(Authorization auth, Action onChanged)
        {
            if (!IsConfigured)
            {
                SetMessage(Localization.Get("spotify_premium_client_missing"));
                if (onChanged != null) onChanged();
                return;
            }
            string verifier = RandomUrlSafe(32);
            string challenge = Challenge(verifier);
            string state = RandomUrlSafe(16);
            string authUrl =
                "https://accounts.spotify.com/authorize?client_id=" + Uri.EscapeDataString(ClientId) +
                "&response_type=code&redirect_uri=" + Uri.EscapeDataString(RedirectUri) +
                "&code_challenge_method=S256&code_challenge=" + Uri.EscapeDataString(challenge) +
                "&state=" + Uri.EscapeDataString(state) +
                "&scope=" + Uri.EscapeDataString(Scopes);
            SetMessage(Localization.Get("spotify_premium_waiting_browser"));
            if (onChanged != null) onChanged();
            try { Application.OpenURL(authUrl); } catch (Exception ex) { SetMessage(ex.Message); return; }

            var thread = new Thread(() =>
            {
                try
                {
                    HttpCallbackResult callback = Http.WaitCallback(8766, 300000);
                    if (!callback.Ok) { SetMessage(callback.Error); return; }
                    Dictionary<string, string> query = ParseQuery(callback.Query);
                    string code, returnedState, error;
                    query.TryGetValue("code", out code);
                    query.TryGetValue("state", out returnedState);
                    query.TryGetValue("error", out error);
                    if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code) || returnedState != state)
                    {
                        SetMessage(error ?? "state mismatch or missing code");
                        return;
                    }
                    var fields = new Dictionary<string, string>
                    {
                        { "grant_type", "authorization_code" },
                        { "code", code },
                        { "redirect_uri", RedirectUri },
                        { "client_id", ClientId },
                        { "code_verifier", verifier }
                    };
                    HttpResponse response = Http.PostForm("https://accounts.spotify.com/api/token", fields, null, 15000);
                    if (!response.Ok) { SetMessage(response.Error); return; }
                    Dictionary<string, object> data = Json.ParseObject(response.Body);
                    string access = Json.GetString(data, "access_token");
                    if (string.IsNullOrEmpty(access))
                    {
                        SetMessage(Json.GetString(data, "error_description") ?? Json.GetString(data, "error") ?? "no access_token");
                        return;
                    }
                    long expiresIn = Json.GetLong(data, "expires_in");
                    if (expiresIn <= 0) expiresIn = 3600;
                    auth.StoreToken("spotify", access, Json.GetString(data, "refresh_token"),
                        Authorization.NowSeconds() + expiresIn);
                    SetMessage("");
                }
                catch (Exception ex) { SetMessage(ex.Message); }
                finally { if (onChanged != null) { try { onChanged(); } catch { } } }
            });
            thread.IsBackground = true;
            thread.Name = "SpotifyPremiumAuth";
            thread.Start();
        }

        public void SignOut(Authorization auth)
        {
            auth.RemoveToken("spotify");
            SetMessage(Localization.Get("spotify_premium_signed_out"));
        }

        public static string GetValidAccessToken(Authorization auth, out string error)
        {
            error = null;
            TokenData token = auth.GetToken("spotify");
            if (token == null || (string.IsNullOrEmpty(token.AccessToken) && string.IsNullOrEmpty(token.RefreshToken)))
            {
                error = "not signed in";
                return null;
            }
            if (!auth.RefreshTokenIfNeeded("spotify", out error)) return null;
            return auth.GetAccessToken("spotify");
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(query)) return result;
            string[] pairs = query.Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                string pair = pairs[i];
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                string key = eq >= 0 ? pair.Substring(0, eq) : pair;
                string value = eq >= 0 ? pair.Substring(eq + 1) : "";
                try
                {
                    key = Uri.UnescapeDataString(key.Replace('+', ' '));
                    value = Uri.UnescapeDataString(value.Replace('+', ' '));
                }
                catch { }
                result[key] = value;
            }
            return result;
        }

        private static string RandomUrlSafe(int count)
        {
            byte[] bytes = new byte[count];
            var rng = new RNGCryptoServiceProvider();
            rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string Challenge(string verifier)
        {
            using (var sha = new SHA256Managed())
            {
                byte[] hash = sha.ComputeHash(Encoding.ASCII.GetBytes(verifier));
                return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            }
        }
    }

    internal static class SpotifyWebApi
    {
        private static Dictionary<string, string> AuthHeaders(string token)
        {
            return new Dictionary<string, string> { { "Authorization", "Bearer " + token } };
        }

        public static HttpResponse Get(string token, string url)
        {
            return Http.Get(url, AuthHeaders(token), 15000);
        }

        public static HttpResponse Put(string token, string url, string jsonBody)
        {
            return Http.Request("PUT", url, jsonBody ?? "", "application/json", AuthHeaders(token), 15000);
        }

        public static bool IsPremium(string token, out string error)
        {
            bool premium;
            bool market;
            return CheckPremiumAndMarket(token, out premium, out market, out error);
        }

        /// <summary>
        /// Checks Spotify account product and whether Web API is available for
        /// the account's country/market.
        /// </summary>
        public static bool CheckPremiumAndMarket(
            string token, out bool premium, out bool marketAvailable, out string error)
        {
            premium = false;
            marketAvailable = false;
            error = null;
            HttpResponse response = Get(token, "https://api.spotify.com/v1/me");
            if (!response.Ok) { error = response.Error; return false; }
            if (!response.IsSuccess)
            {
                error = "HTTP " + response.StatusCode;
                return false;
            }
            Dictionary<string, object> me = Json.ParseObject(response.Body);
            string product = Json.GetString(me, "product") ?? "";
            string country = Json.GetString(me, "country") ?? "";
            premium = product == "premium";
            marketAvailable = true;
            HttpResponse markets = Get(token, "https://api.spotify.com/v1/markets");
            if (markets.IsSuccess)
            {
                List<object> list = Json.GetArray(Json.ParseObject(markets.Body), "markets");
                if (list != null && !string.IsNullOrEmpty(country))
                {
                    marketAvailable = false;
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (string.Equals(list[i] as string, country, StringComparison.OrdinalIgnoreCase))
                        {
                            marketAvailable = true;
                            break;
                        }
                    }
                }
            }
            else if (markets.StatusCode == 403 || markets.StatusCode == 404)
            {
                // Some accounts/regions restrict /v1/markets; /v1/me working is enough.
                marketAvailable = true;
            }
            if (!premium)
            {
                error = Localization.Get("spotify_premium_required");
                return false;
            }
            if (!marketAvailable)
            {
                error = Localization.Get("spotify_premium_region_unavailable");
                return false;
            }
            return true;
        }

        public static List<string> GetTrackUris(string token)
        {
            var uris = new List<string>();
            AddUris(uris, Get(token, "https://api.spotify.com/v1/me/top/tracks?limit=20&time_range=medium_term"));
            if (uris.Count == 0)
                AddUris(uris, Get(token, "https://api.spotify.com/v1/me/tracks?limit=20"));
            if (uris.Count == 0)
                AddUris(uris, Get(token, "https://api.spotify.com/v1/me/player/recently-played?limit=20"));
            return uris;
        }

        private static void AddUris(List<string> uris, HttpResponse response)
        {
            if (!response.Ok || !response.IsSuccess) return;
            Dictionary<string, object> data = Json.ParseObject(response.Body);
            List<object> items = Json.GetArray(data, "items");
            if (items == null) return;
            var seen = new HashSet<string>(uris);
            for (int i = 0; i < items.Count && uris.Count < 50; i++)
            {
                var item = items[i] as Dictionary<string, object>;
                if (item == null) continue;
                Dictionary<string, object> track = Json.GetObject(item, "track");
                if (track == null) track = item;
                string uri = Json.GetString(track, "uri");
                if (!string.IsNullOrEmpty(uri) && seen.Add(uri)) uris.Add(uri);
            }
        }

        public static bool Play(string token, string deviceId, List<string> uris, out string error)
        {
            error = null;
            var uriObjects = new List<object>();
            for (int i = 0; i < uris.Count; i++) uriObjects.Add(uris[i]);
            var body = new Dictionary<string, object> { { "uris", uriObjects } };
            string url = "https://api.spotify.com/v1/me/player/play?device_id=" + Uri.EscapeDataString(deviceId);
            HttpResponse response = Put(token, url, Json.Serialize(body));
            if (!response.Ok) { error = response.Error; return false; }
            if (!response.IsSuccess)
            {
                error = "HTTP " + response.StatusCode + " " + (response.Body ?? "");
                return false;
            }
            return true;
        }
    }
}
