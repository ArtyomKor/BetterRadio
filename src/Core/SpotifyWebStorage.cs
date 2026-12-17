using System;
using System.IO;

namespace BetterRadio
{
    /// <summary>
    /// Chooses the WebView2/Chromium user-data directory for the Spotify web
    /// player and migrates legacy data from %TEMP%. The path policy lives in
    /// C#; the native core only receives the final directory.
    /// </summary>
    internal static class SpotifyWebStorage
    {
        public static string PrepareUserDataDir(string gameDir, string localAppData, string temp)
        {
            if (!string.IsNullOrEmpty(gameDir))
            {
                string target = Path.Combine(Path.Combine(gameDir, "BetterRadio"), "SpotifyWebView2");
                if (!string.IsNullOrEmpty(temp))
                {
                    string legacy = Path.Combine(Path.Combine(temp, "BetterRadio"), "SpotifyWebView2");
                    MigrateLegacyUserData(legacy, target);
                }
                try
                {
                    Directory.CreateDirectory(target);
                    return target;
                }
                catch
                {
                }
            }
            if (!string.IsNullOrEmpty(localAppData))
            {
                string target = Path.Combine(Path.Combine(localAppData, "BetterRadio"), "SpotifyWebView2");
                try
                {
                    Directory.CreateDirectory(target);
                    return target;
                }
                catch
                {
                }
            }
            string root = !string.IsNullOrEmpty(temp) ? temp : Path.GetTempPath();
            string fallback = Path.Combine(Path.Combine(root, "BetterRadio"), "SpotifyWebView2");
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        private static void MigrateLegacyUserData(string legacy, string target)
        {
            if (Directory.Exists(target) || !Directory.Exists(legacy) ||
                string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                try
                {
                    Directory.Move(legacy, target);
                    return;
                }
                catch
                {
                }
                CopyDirRecursive(legacy, target);
                try { Directory.Delete(legacy, true); } catch { }
            }
            catch
            {
            }
        }

        private static void CopyDirRecursive(string from, string to)
        {
            Directory.CreateDirectory(to);
            string[] files = Directory.GetFiles(from);
            for (int i = 0; i < files.Length; i++)
                File.Copy(files[i], Path.Combine(to, Path.GetFileName(files[i])), true);
            string[] dirs = Directory.GetDirectories(from);
            for (int i = 0; i < dirs.Length; i++)
                CopyDirRecursive(dirs[i], Path.Combine(to, Path.GetFileName(dirs[i])));
        }
    }
}
