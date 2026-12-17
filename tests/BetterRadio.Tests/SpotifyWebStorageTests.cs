using System;
using System.IO;
using Xunit;

namespace BetterRadio.Tests
{
    public class SpotifyWebStorageTests
    {
        private static string TempRoot(string prefix)
        {
            string root = Path.Combine(Path.GetTempPath(), prefix + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        [Fact]
        public void MigratesLegacyWebViewDataIntoGameFolder()
        {
            string root = TempRoot("BetterRadioWebViewMigrate");
            try
            {
                string game = Path.Combine(root, "game");
                Directory.CreateDirectory(game);
                string temp = Path.Combine(root, "temp");
                string legacy = Path.Combine(Path.Combine(temp, "BetterRadio"), "SpotifyWebView2");
                Directory.CreateDirectory(legacy);
                File.WriteAllText(Path.Combine(legacy, "Cookies"), "abc");

                string chosen = SpotifyWebStorage.PrepareUserDataDir(game, null, temp);

                Assert.Equal(Path.Combine(Path.Combine(game, "BetterRadio"), "SpotifyWebView2"), chosen);
                Assert.Equal("abc", File.ReadAllText(Path.Combine(chosen, "Cookies")));
                Assert.False(Directory.Exists(legacy));
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        [Fact]
        public void FallsBackToLocalAppDataWhenGameDirIsNotWritable()
        {
            string root = TempRoot("BetterRadioWebViewFallback");
            try
            {
                string notADir = Path.Combine(root, "game-file");
                File.WriteAllText(notADir, "x");
                string local = Path.Combine(root, "local");
                string temp = Path.Combine(root, "temp");

                string chosen = SpotifyWebStorage.PrepareUserDataDir(notADir, local, temp);

                Assert.Equal(Path.Combine(Path.Combine(local, "BetterRadio"), "SpotifyWebView2"), chosen);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }
    }
}
