using MSCLoader;
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace BetterRadio
{
    public partial class Authorization
    {
        /// <summary>
        /// Starts Yandex OAuth Device Authorization Grant using the official
        /// Android music client credentials implemented in the native core.
        /// </summary>
        public void StartDeviceAuthFlow(SettingsText statusText)
        {
            string json = RustBridge.RequestYandexDeviceCode();
            Dictionary<string, object> data = SimpleJson.ParseObject(json);

            string deviceCode = SimpleJson.GetString(data, "device_code");
            string userCode = SimpleJson.GetString(data, "user_code");
            string verifyUrl = SimpleJson.GetString(data, "verification_url");

            if (string.IsNullOrEmpty(deviceCode))
            {
                ModConsole.Error($"[BetterRadio] Ошибка запроса кода: {json}");
                return;
            }

            ModConsole.Print($"[BetterRadio] Откройте {verifyUrl} и введите код: {userCode}");
            statusText.SetValue($"Введите код {userCode} на {verifyUrl}");
            Application.OpenURL(verifyUrl);

            var pollThread = new Thread(() => PollForToken(deviceCode, statusText));
            pollThread.IsBackground = true;
            pollThread.Start();
        }

        private void PollForToken(string deviceCode, SettingsText statusText)
        {
            while (true)
            {
                string json = RustBridge.PollYandexDeviceToken(deviceCode);
                Dictionary<string, object> data = SimpleJson.ParseObject(json);

                string access = SimpleJson.GetString(data, "access_token");
                if (SimpleJson.GetBool(data, "ok") || !string.IsNullOrEmpty(access))
                {
                    long expiresIn = SimpleJson.GetLong(data, "expires_in");
                    _tokens["yandex"] = new TokenData
                    {
                        Provider = "yandex",
                        AccessToken = access,
                        RefreshToken = SimpleJson.GetString(data, "refresh_token"),
                        ExpiresAt = NowSeconds() + expiresIn
                    };
                    SaveTokensToDisk();
                    statusText.SetValue("Статус: Авторизован (Яндекс)");
                    ModConsole.Print("[BetterRadio] Успешная авторизация в Яндексе!");
                    break;
                }

                string error = SimpleJson.GetString(data, "error");
                if (error != "authorization_pending")
                {
                    ModConsole.Error($"[BetterRadio] Ошибка авторизации: {error}");
                    statusText.SetValue("Статус: Ошибка входа");
                    break;
                }

                Thread.Sleep(5000);
            }
        }
    }
}
