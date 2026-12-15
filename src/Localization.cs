using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace BetterRadio
{
    /// <summary>
    /// Built-in UI/console localization: English by default, Russian when the
    /// game or OS language is Russian. Kept free of UnityEngine references so
    /// pure managed helpers (CorePacker, tests) can use it too.
    /// </summary>
    public static class Localization
    {
        public static bool IsRussian { get; private set; }

        private static readonly Dictionary<string, string> En = new Dictionary<string, string>
        {
            { "mod_description", "Improved radio for My Summer Car / My Winter Car" },
            { "mod_description_msc", "Improved radio for My Summer Car" },
            { "mod_description_mwc", "Improved radio for My Winter Car" },
            { "settings_header_services", "SERVICES" },
            { "settings_header_radio", "RADIO" },
            { "now_playing_empty", "Now playing: —" },
            { "now_playing_loading", "Now playing: loading..." },
            { "now_playing_connecting", "Now playing: connecting..." },
            { "now_playing_record", "Now playing: {0} — {1}" },
            { "stream_error", "Stream error: {0}" },
            { "unknown_error", "unknown" },
            { "settings_skip_track", "Skip track" },
            { "nothing_playing", "Nothing is playing." },
            { "skip_error", "Track skip error: {0}" },
            { "update_error", "Error in Update: {0}" },
            { "yandex_name", "Yandex Music (76–78 MHz)" },
            { "yandex_status_in", "Status: Yandex Music signed in" },
            { "yandex_status_out", "Status: Not signed in" },
            { "yandex_login_button", "Sign in to Yandex Music" },
            { "yandex_code_prompt", "Enter code {0} at {1}" },
            { "yandex_code_error", "Failed to request sign-in code: {0}" },
            { "yandex_auth_error", "Sign-in error: {0}" },
            { "yandex_auth_done", "Status: Yandex Music signed in" },
            { "yandex_auth_failed", "Status: Sign-in failed" },
            { "yandex_no_valid_token", "No valid Yandex token {0}: {1}" },
            { "yandex_no_token", "No Yandex token {0}." },
            { "yandex_start_error", "Error starting Yandex core: {0}: {1}" },
            { "yandex_start_failed", "Failed to start Yandex Music stream." },
            { "spotify_name", "Spotify (85-87 MHz)" },
            { "spotify_status_in", "Status: Spotify signed in" },
            { "spotify_status_out", "Status: Spotify not signed in" },
            { "spotify_login_button", "Spotify login window (show/hide)" },
            { "spotify_premium_signin_button", "Spotify Premium: sign in with browser" },
            { "spotify_premium_signout_button", "Spotify Premium: sign out" },
            { "spotify_premium_client_missing", "Spotify browser sign-in is unavailable." },
            { "spotify_premium_required", "Spotify Premium subscription is required for browser sign-in mode." },
            { "spotify_premium_region_unavailable", "Spotify API is not available in your country." },
            { "spotify_hidden_no_login", "Spotify is hidden: sign in via the web player or Spotify Premium." },
            { "spotify_premium_checking", "Checking Spotify Premium/API availability..." },
            { "spotify_premium_no_tracks", "No Spotify tracks found for playback." },
            { "spotify_premium_sdk_timeout", "Spotify Web Playback SDK did not become ready." },
            { "spotify_premium_waiting_browser", "Browser opened: sign in to Spotify Premium." },
            { "spotify_premium_signed_out", "Signed out." },
            { "spotify_login_needed", "Spotify: sign in through the web player (button in settings)." },
            { "spotify_window_error", "Spotify window: {0}" },
            { "spotify_start_error", "Spotify start error: {0}" },
            { "spotify_start_failed", "Failed to start Spotify stream." },
            { "station_id_required", "Station id is required" },
            { "station_start_failed", "Failed to start station {0}." },
            { "station_availability_error", "Station {0} availability error: {1}" },
            { "station_tick_error", "Station {0} tick error: {1}" },
            { "station_warmup_error", "Station {0} warm-up error: {1}" },
            { "station_stop_error", "Station {0} stop error: {1}" },
            { "module_failed", "Module {0} failed: {1}" },
            { "module_settings_error", "Module settings error: {0}" },
            { "station_registration_ignored", "Station registration ignored: missing descriptor/id." },
            { "native_function_missing", "Native function not found: {0}" },
            { "core_resource_missing", "Embedded radio_core resource not found in BetterRadio.dll: {0}" },
            { "core_invalid_payload", "Embedded radio_core resource is corrupted" },
            { "core_invalid_size", "Invalid embedded core size: {0}" },
            { "core_lz4_literals", "LZ4 decompression failed (literals)" },
            { "core_lz4_offset", "LZ4 decompression failed (offset)" },
            { "core_lz4_offset_value", "LZ4 decompression failed (offset value)" },
            { "core_lz4_match_overflow", "LZ4 decompression failed (match overflow)" },
            { "core_lz4_size_mismatch", "LZ4 decompression failed: size {0} != {1}" },
            { "core_load_failed", "Failed to load radio_core (LoadLibraryW, Win32={0}): {1}" },
            { "tokens_save_error", "Error saving tokens: {0}" },
            { "tokens_load_error", "Error reading tokens: {0}" },
            { "no_refresh_token", "No refresh token available" },
            { "empty_core_response", "Empty response from native core" }
        };

        private static readonly Dictionary<string, string> Ru = new Dictionary<string, string>
        {
            { "mod_description", "Улучшенное радио для My Summer Car / My Winter Car" },
            { "mod_description_msc", "Улучшенное радио для My Summer Car" },
            { "mod_description_mwc", "Улучшенное радио для My Winter Car" },
            { "settings_header_services", "СЕРВИСЫ" },
            { "settings_header_radio", "РАДИО" },
            { "now_playing_empty", "Сейчас играет: —" },
            { "now_playing_loading", "Сейчас играет: загрузка..." },
            { "now_playing_connecting", "Сейчас играет: подключение..." },
            { "now_playing_record", "Сейчас играет: {0} — {1}" },
            { "stream_error", "Ошибка потока: {0}" },
            { "unknown_error", "неизвестно" },
            { "settings_skip_track", "Пропустить трек" },
            { "nothing_playing", "Сейчас ничего не играет." },
            { "skip_error", "Ошибка пропуска трека: {0}" },
            { "update_error", "Ошибка в Update: {0}" },
            { "yandex_name", "Яндекс Музыка (76–78 МГц)" },
            { "yandex_status_in", "Статус: Авторизован Яндекс Музыка" },
            { "yandex_status_out", "Статус: Не авторизован" },
            { "yandex_login_button", "Войти в Яндекс Музыку" },
            { "yandex_code_prompt", "Введите код {0} на {1}" },
            { "yandex_code_error", "Ошибка запроса кода: {0}" },
            { "yandex_auth_error", "Ошибка авторизации: {0}" },
            { "yandex_auth_done", "Статус: Авторизован (Яндекс)" },
            { "yandex_auth_failed", "Статус: Ошибка входа" },
            { "yandex_no_valid_token", "Нет валидного токена {0}: {1}" },
            { "yandex_no_token", "Нет токена {0}." },
            { "yandex_start_error", "Ошибка запуска ядра: {0}: {1}" },
            { "yandex_start_failed", "Не удалось запустить поток Яндекс Музыки." },
            { "spotify_name", "Spotify (85–87 МГц)" },
            { "spotify_status_in", "Статус: Авторизован Spotify" },
            { "spotify_status_out", "Статус: Spotify не авторизован" },
            { "spotify_login_button", "Окно входа Spotify (показать/скрыть)" },
            { "spotify_premium_signin_button", "Spotify Premium: войти через браузер" },
            { "spotify_premium_signout_button", "Spotify Premium: выйти" },
            { "spotify_premium_client_missing", "Вход через браузер недоступен." },
            { "spotify_premium_required", "Для режима входа через браузер нужна подписка Spotify Premium." },
            { "spotify_premium_region_unavailable", "Spotify API недоступен в вашей стране." },
            { "spotify_hidden_no_login", "Spotify скрыт: войдите через веб-плеер или Spotify Premium." },
            { "spotify_premium_checking", "Проверка Spotify Premium/API..." },
            { "spotify_premium_no_tracks", "Не найдено треков Spotify для воспроизведения." },
            { "spotify_premium_sdk_timeout", "Spotify Web Playback SDK не запустился." },
            { "spotify_premium_waiting_browser", "Браузер открыт: войдите в Spotify Premium." },
            { "spotify_premium_signed_out", "Выход выполнен." },
            { "spotify_login_needed", "Spotify: войдите в веб-плеер (кнопка в настройках)." },
            { "spotify_window_error", "Spotify окно: {0}" },
            { "spotify_start_error", "Ошибка запуска Spotify: {0}" },
            { "spotify_start_failed", "Не удалось запустить поток Spotify." },
            { "station_id_required", "Не указан id станции" },
            { "station_start_failed", "Не удалось запустить станцию {0}." },
            { "station_availability_error", "Ошибка проверки доступности станции {0}: {1}" },
            { "station_tick_error", "Ошибка обновления станции {0}: {1}" },
            { "station_warmup_error", "Ошибка прогрева станции {0}: {1}" },
            { "station_stop_error", "Ошибка остановки станции {0}: {1}" },
            { "module_failed", "Ошибка модуля {0}: {1}" },
            { "module_settings_error", "Ошибка настроек модуля: {0}" },
            { "station_registration_ignored", "Регистрация станции отклонена: нет дескриптора/id." },
            { "native_function_missing", "Функция ядра не найдена: {0}" },
            { "core_resource_missing", "В BetterRadio.dll не найден встроенный ресурс radio_core: {0}" },
            { "core_invalid_payload", "Повреждён встроенный ресурс radio_core" },
            { "core_invalid_size", "Некорректный размер встроенного ядра: {0}" },
            { "core_lz4_literals", "Ошибка распаковки LZ4 (literals)" },
            { "core_lz4_offset", "Ошибка распаковки LZ4 (offset)" },
            { "core_lz4_offset_value", "Ошибка распаковки LZ4 (offset value)" },
            { "core_lz4_match_overflow", "Ошибка распаковки LZ4 (match overflow)" },
            { "core_lz4_size_mismatch", "Ошибка распаковки LZ4: размер {0} != {1}" },
            { "core_load_failed", "Не удалось загрузить radio_core (LoadLibraryW, Win32={0}): {1}" },
            { "tokens_save_error", "Ошибка сохранения токенов: {0}" },
            { "tokens_load_error", "Ошибка чтения токенов: {0}" },
            { "no_refresh_token", "Нет refresh токена для обновления" },
            { "empty_core_response", "Пустой ответ от ядра" }
        };

        static Localization()
        {
            bool russian = DetectUnityRussian();
            if (!russian)
            {
                try
                {
                    string ui = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                    string culture = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                    russian = ui == "ru" || culture == "ru";
                }
                catch
                {
                    russian = false;
                }
            }
            IsRussian = russian;
        }

        private static bool DetectUnityRussian()
        {
            try
            {
                Type appType = Type.GetType("UnityEngine.Application, UnityEngine");
                if (appType == null) return false;
                PropertyInfo property = appType.GetProperty("systemLanguage");
                if (property == null) return false;
                object value = property.GetValue(null, null);
                return value != null && value.ToString() == "Russian";
            }
            catch
            {
                return false;
            }
        }

        public static string Get(string key)
        {
            string value;
            if (IsRussian && Ru.TryGetValue(key, out value)) return value;
            if (En.TryGetValue(key, out value)) return value;
            if (Ru.TryGetValue(key, out value)) return value;
            return key;
        }

        public static string Format(string key, params object[] args)
        {
            return string.Format(Get(key), args);
        }
    }
}
