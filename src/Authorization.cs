using MSCLoader;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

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
    /// Stores provider tokens on disk and refreshes Yandex access tokens.
    /// Yandex Device Flow login lives in <see cref="YandexDeviceAuth"/>.
    /// </summary>
    public partial class Authorization
    {
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly Dictionary<string, TokenData> _tokens = new Dictionary<string, TokenData>();

        public TokenData GetToken(string provider)
        {
            TokenData data;
            return _tokens.TryGetValue(provider, out data) ? data : null;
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

        private static long NowSeconds()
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
                string path = GetTokensFilePath();
                var sb = new StringBuilder();
                sb.Append("{\n");
                bool first = true;
                foreach (var pair in _tokens)
                {
                    if (!first) sb.Append(",\n");
                    first = false;
                    string provider = pair.Key;
                    TokenData token = pair.Value;
                    sb.Append("  \"").Append(provider).Append("_access_token\": \"").Append(EscapeJson(token.AccessToken)).Append("\",\n");
                    sb.Append("  \"").Append(provider).Append("_refresh_token\": \"").Append(EscapeJson(token.RefreshToken)).Append("\",\n");
                    sb.Append("  \"").Append(provider).Append("_expires_at\": ").Append(token.ExpiresAt);
                }
                sb.Append("\n}");
                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
                ModConsole.Print("[BetterRadio] Токены сохранены в файл.");
            }
            catch (Exception ex)
            {
                ModConsole.Error("[BetterRadio] Ошибка сохранения токенов: " + ex.Message);
            }
        }

        public void LoadTokensFromDisk()
        {
            _tokens.Clear();
            try
            {
                string path = GetTokensFilePath();
                if (!File.Exists(path)) return;

                string json = File.ReadAllText(path, Encoding.UTF8);
                Dictionary<string, object> data = SimpleJson.ParseObject(json);
                LoadProviderTokens("yandex", data);
                LoadProviderTokens("spotify", data);

                if (_tokens.Count > 0)
                    ModConsole.Print($"[BetterRadio] Загружены токены для {_tokens.Count} сервисов.");
            }
            catch (Exception ex)
            {
                ModConsole.Error("[BetterRadio] Ошибка чтения токенов: " + ex.Message);
            }
        }

        private void LoadProviderTokens(string provider, Dictionary<string, object> data)
        {
            string access = SimpleJson.GetString(data, provider + "_access_token");
            if (string.IsNullOrEmpty(access)) return;

            _tokens[provider] = new TokenData
            {
                Provider = provider,
                AccessToken = access,
                RefreshToken = SimpleJson.GetString(data, provider + "_refresh_token"),
                ExpiresAt = SimpleJson.GetLong(data, provider + "_expires_at")
            };
        }

        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        /// <summary>Refreshes the provider access token when it expires within 5 minutes.</summary>
        public bool RefreshTokenIfNeeded(string provider, out string error)
        {
            error = null;
            TokenData token = GetToken(provider);
            if (token == null || string.IsNullOrEmpty(token.RefreshToken))
            {
                error = "Нет refresh токена для обновления";
                return false;
            }

            long now = NowSeconds();
            if (now < token.ExpiresAt - 300) return true;

            // Yandex refresh credentials are compiled into the native core from CI secrets.
            string json = RustBridge.RefreshToken(provider, token.RefreshToken, string.Empty);
            if (string.IsNullOrEmpty(json))
            {
                error = "Пустой ответ от ядра";
                return false;
            }

            Dictionary<string, object> data = SimpleJson.ParseObject(json);
            if (!SimpleJson.GetBool(data, "ok"))
            {
                error = SimpleJson.GetString(data, "error");
                if (error == "invalid_grant")
                {
                    _tokens.Remove(provider);
                    SaveTokensToDisk();
                }
                return false;
            }

            string newAccess = SimpleJson.GetString(data, "access_token");
            string newRefresh = SimpleJson.GetString(data, "refresh_token");
            long expiresIn = SimpleJson.GetLong(data, "expires_in");
            if (string.IsNullOrEmpty(newRefresh)) newRefresh = token.RefreshToken;

            _tokens[provider] = new TokenData
            {
                Provider = provider,
                AccessToken = newAccess,
                RefreshToken = newRefresh,
                ExpiresAt = now + expiresIn
            };
            SaveTokensToDisk();
            return true;
        }
    }
}
