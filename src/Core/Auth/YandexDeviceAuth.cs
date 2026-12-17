using MSCLoader;
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using BetterRadio.Api;

namespace BetterRadio
{
    public partial class Authorization
    {
        /// <summary>
        /// Starts Yandex OAuth Device Authorization Grant in C# through the
        /// native HTTP API, using build-time Yandex Music credentials.
        /// </summary>
        public void StartDeviceAuthFlow(SettingsText statusText)
        {
            if (string.IsNullOrEmpty(BuildCredentials.YandexClientId) ||
                string.IsNullOrEmpty(BuildCredentials.YandexClientSecret))
            {
                string message = "Yandex OAuth credentials are not configured at build time";
                ModConsole.Error("[BetterRadio] " + message);
                statusText.SetValue(message);
                return;
            }

            var fields = new Dictionary<string, string>
            {
                { "client_id", BuildCredentials.YandexClientId },
                { "device_id", "BetterRadio-" + Guid.NewGuid().ToString("N") },
                { "device_name", "BetterRadio Mod" }
            };
            HttpResponse response = Http.PostForm("https://oauth.yandex.ru/device/code", fields, null, 15000);
            string json = response.Ok ? response.Body : ("ERROR: " + response.Error);
            Dictionary<string, object> data = Json.ParseObject(json);

            string deviceCode = Json.GetString(data, "device_code");
            string userCode = Json.GetString(data, "user_code");
            string verifyUrl = Json.GetString(data, "verification_url");

            if (string.IsNullOrEmpty(deviceCode))
            {
                ModConsole.Error("[BetterRadio] " + Localization.Format("yandex_code_error", json));
                return;
            }

            statusText.SetValue(Localization.Format("yandex_code_prompt", userCode, verifyUrl));
            Application.OpenURL(verifyUrl);

            var pollThread = new Thread(() => PollForToken(deviceCode, statusText));
            pollThread.IsBackground = true;
            pollThread.Start();
        }

        private void PollForToken(string deviceCode, SettingsText statusText)
        {
            while (true)
            {
                var fields = new Dictionary<string, string>
                {
                    { "grant_type", "device_code" },
                    { "code", deviceCode },
                    { "client_id", BuildCredentials.YandexClientId },
                    { "client_secret", BuildCredentials.YandexClientSecret }
                };
                HttpResponse response = Http.PostForm("https://oauth.yandex.ru/token", fields, null, 15000);
                string json = response.Ok ? response.Body : "";
                Dictionary<string, object> data = Json.ParseObject(json);

                string access = Json.GetString(data, "access_token");
                if (!string.IsNullOrEmpty(access))
                {
                    long expiresIn = Json.GetLong(data, "expires_in");
                    long expiresAt = NowSeconds() + Math.Max(3600, expiresIn);
                    StoreToken("yandex", access, Json.GetString(data, "refresh_token"), expiresAt);
                    statusText.SetValue(Localization.Get("yandex_auth_done"));
                    break;
                }

                string error = Json.GetString(data, "error");
                if (!response.Ok && string.IsNullOrEmpty(error)) error = response.Error;
                if (error != "authorization_pending")
                {
                    ModConsole.Error("[BetterRadio] " + Localization.Format("yandex_auth_error", error ?? "unknown"));
                    statusText.SetValue(Localization.Get("yandex_auth_failed"));
                    break;
                }

                Thread.Sleep(5000);
            }
        }
    }
}
