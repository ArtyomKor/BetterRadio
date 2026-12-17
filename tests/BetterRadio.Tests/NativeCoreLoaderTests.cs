using System;
using System.IO;
using Xunit;

namespace BetterRadio.Tests
{
    public class NativeCoreLoaderTests
    {
        [Fact]
        public void CleansOldCoreFilesButKeepsCurrentAndOtherFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(),
                "BetterRadioCleanupTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string keep = Path.Combine(dir, "radio_core_new.extra");
                string old = Path.Combine(dir, "radio_core_old.extra");
                string pidCopy = Path.Combine(dir, "radio_core_new_1234.extra");
                string legacy = Path.Combine(dir, "radio_core.extra");
                string unrelated = Path.Combine(dir, "unrelated.txt");

                File.WriteAllText(keep, "current");
                File.WriteAllText(old, "old");
                File.WriteAllText(pidCopy, "pid");
                File.WriteAllText(legacy, "legacy");
                File.WriteAllText(unrelated, "keep");

                NativeCoreLoader.CleanupOldCoreFiles(dir, keep);

                Assert.True(File.Exists(keep));
                Assert.True(File.Exists(unrelated));
                Assert.False(File.Exists(old));
                Assert.False(File.Exists(pidCopy));
                Assert.False(File.Exists(legacy));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
