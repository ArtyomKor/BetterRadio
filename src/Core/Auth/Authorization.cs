using MSCLoader;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using BetterRadio.Api;

namespace BetterRadio
{
    /// <summary>Cached OAuth token data for a music provider.</summary>
    public class TokenData
    {
        public string AccessToken;
        public string RefreshToken;
        public long ExpiresAt;
        public string Provider;
    }

    /// <summary>
    /// Stores provider tokens on disk and refreshes Yandex/Spotify access tokens
    /// through the native HTTP API (all logic lives in C#).
    /// </summary>
    public partial class Authorization
    {
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private readonly object _sync = new object();
        private readonly Dictionary<string, TokenData> _tokens = new Dictionary<string, TokenData>();

        public TokenData GetToken(string provider)
        {
            lock (_sync)
            {
                TokenData data;
                return _tokens.TryGetValue(provider, out data) ? data : null;
            }
        }

        public bool HasValidToken(string provider)
        {
            TokenData token = GetToken(provider);
            if (token == null) return false;
            return NowSeconds() < token.ExpiresAt;
        }

        public string GetAccessToken(string provider)
        {
            TokenData token = GetToken(provider);
            return token != null ? token.AccessToken : null;
        }

        public void StoreToken(string provider, string accessToken, string refreshToken, long expiresAt)
        {
            lock (_sync)
            {
                _tokens[provider] = new TokenData
                {
                    Provider = provider,
                    AccessToken = accessToken ?? "",
                    RefreshToken = refreshToken ?? "",
                    ExpiresAt = expiresAt
                };
            }
            SaveTokensToDisk();
        }

        public void RemoveToken(string provider)
        {
            lock (_sync) { _tokens.Remove(provider); }
            SaveTokensToDisk();
        }

        internal static long NowSeconds()
        {
            return (long)(DateTime.UtcNow - UnixEpoch).TotalSeconds;
        }

        private static string GetTokensFilePath()
        {
            string folder = Path.Combine(Application.persistentDataPath, "BetterRadio");
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            return Path.Combine(folder, "BetterRadio_tokens.json");
        }

        public void SaveTokensToDisk()
        {
            try
            {
                var data = new Dictionary<string, object>();
                lock (_sync)
                {
                    foreach (var pair in _tokens)
                    {
                        TokenData token = pair.Value;
                        string provider = pair.Key;
                        data[provider + "_access_token"] = token.AccessToken ?? "";
                        data[provider + "_refresh_token"] = token.RefreshToken ?? "";
                        data[provider + "_expires_at"] = token.ExpiresAt;
                    }
                }
                File.WriteAllText(GetTokensFilePath(), Json.Serialize(data), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                ModConsole.Error("[BetterRadio] " + Localization.Format("tokens_save_error", ex.Message));
            }
        }

        public void LoadTokensFromDisk()
        {
            lock (_sync) { _tokens.Clear(); }
            try
            {
                string path = GetTokensFilePath();
                if (!File.Exists(path)) return;
                string json = File.ReadAllText(path, Encoding.UTF8);
                Dictionary<string, object> data = Json.ParseObject(json);
                LoadProviderTokens("yandex", data);
                LoadProviderTokens("spotify", data);
            }
            catch (Exception ex)
            {
                ModConsole.Error("[BetterRadio] " + Localization.Format("tokens_load_error", ex.Message));
            }
        }

        private void LoadProviderTokens(string provider, Dictionary<string, object> data)
        {
            string access = Json.GetString(data, provider + "_access_token");
            if (string.IsNullOrEmpty(access)) return;
            lock (_sync)
            {
                _tokens[provider] = new TokenData
                {
                    Provider = provider,
                    AccessToken = access,
                    RefreshToken = Json.GetString(data, provider + "_refresh_token"),
                    ExpiresAt = Json.GetLong(data, provider + "_expires_at")
                };
            }
        }

        /// <summary>Loads/refreshes a provider token and returns a usable access token.</summary>
        public bool EnsureValidAccessToken(string provider, out string token, out string error)
        {
            token = null;
            error = null;
            lock (_sync)
            {
                if (!HasValidToken(provider))
                    LoadTokensFromDisk();
                if (!HasValidToken(provider))
                {
                    string refreshError;
                    if (!RefreshTokenIfNeeded(provider, out refreshError))
                    {
                        error = Localization.Format("token_no_valid", provider, refreshError);
                        return false;
                    }
                }
                TokenData tokenData = GetToken(provider);
                if (tokenData == null || string.IsNullOrEmpty(tokenData.AccessToken))
                {
                    error = Localization.Format("token_no_token", provider);
                    return false;
                }
                token = tokenData.AccessToken;
                return true;
            }
        }

        /// <summary>Refreshes the provider access token when it expires within 5 minutes.</summary>
        public bool RefreshTokenIfNeeded(string provider, out string error)
        {
            error = null;
            TokenData token = GetToken(provider);
            if (token == null || string.IsNullOrEmpty(token.RefreshToken))
            {
                error = Localization.Get("no_refresh_token");
                return false;
            }

            long now = NowSeconds();
            if (token.ExpiresAt > 0 && now < token.ExpiresAt - 300) return true;

            var fields = new Dictionary<string, string>
            {
                { "grant_type", "refresh_token" },
                { "refresh_token", token.RefreshToken }
            };
            string tokenUrl;
            if (provider == "yandex")
            {
                if (string.IsNullOrEmpty(BuildCredentials.YandexClientId) ||
                    string.IsNullOrEmpty(BuildCredentials.YandexClientSecret))
                {
                    error = "Yandex OAuth credentials are not configured at build time";
                    return false;
                }
                fields["client_id"] = BuildCredentials.YandexClientId;
                fields["client_secret"] = BuildCredentials.YandexClientSecret;
                tokenUrl = "https://oauth.yandex.ru/token";
            }
            else if (provider == "spotify")
            {
                string clientId = SpotifyPremiumAuth.ClientId;
                if (string.IsNullOrEmpty(clientId) || clientId.StartsWith("YOUR_"))
                {
                    error = "Spotify Client ID is not configured";
                    return false;
                }
                fields["client_id"] = clientId;
                tokenUrl = "https://accounts.spotify.com/api/token";
            }
            else
            {
                error = Localization.Get("empty_core_response");
                return false;
            }

            HttpResponse response = Http.PostForm(tokenUrl, fields, null, 15000);
            if (!response.Ok)
            {
                error = response.Error;
                return false;
            }
            Dictionary<string, object> data = Json.ParseObject(response.Body);
            string newAccess = Json.GetString(data, "access_token");
            if (string.IsNullOrEmpty(newAccess))
            {
                error = Json.GetString(data, "error_description")
                    ?? Json.GetString(data, "error")
                    ?? ("HTTP " + response.StatusCode);
                if (error == "invalid_grant")
                    RemoveToken(provider);
                return false;
            }

            string newRefresh = Json.GetString(data, "refresh_token");
            long expiresIn = Json.GetLong(data, "expires_in");
            if (string.IsNullOrEmpty(newRefresh)) newRefresh = token.RefreshToken;
            StoreToken(provider, newAccess, newRefresh, now + Math.Max(1, expiresIn));
            return true;
        }
    }
}
