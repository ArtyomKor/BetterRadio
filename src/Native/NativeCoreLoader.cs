using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterRadio
{
    /// <summary>
    /// Extracts the embedded native core (LZ4 + XOR) from BetterRadio.dll next
    /// to the mod DLL (the game's Mods folder) into a file named after its
    /// content hash and loads it with LoadLibraryW. Falls back to %TEMP% if the
    /// Mods folder is not writable. Users only need a single DLL in Mods.
    /// Stale extracted cores from previous runs are removed on startup.
    /// </summary>
    internal static class NativeCoreLoader
    {
        private const string ResourceName = "BetterRadio.Resources.radio_core.dat";

        // Must match Tools\pack_core.ps1
        private static readonly byte[] XorKey = Encoding.UTF8.GetBytes("BetterRadioCoreKey2026!Secure");

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryW(string lpFileName);

        public static IntPtr LoadCore()
        {
            byte[] encrypted = ReadResource();
            if (encrypted == null || encrypted.Length == 0)
                throw new InvalidOperationException(Localization.Format("core_resource_missing", ResourceName));

            byte[] payload = Xor(encrypted);
            byte[] dllBytes = CorePacker.Decompress(payload);
            string hash = CorePacker.ComputeHash(dllBytes);

            string modDir = GetModDirectory();
            string tempDir = Path.Combine(Path.GetTempPath(), "BetterRadio");

            int lastError = 0;
            string lastPath = "";
            if (!string.IsNullOrEmpty(modDir))
            {
                IntPtr module = TryLoadFromDirectory(modDir, dllBytes, hash, out lastError, out lastPath);
                if (module != IntPtr.Zero)
                {
                    OnCoreLoaded(lastPath, modDir, tempDir);
                    return module;
                }
            }

            if (!SameDirectory(modDir, tempDir))
            {
                IntPtr module = TryLoadFromDirectory(tempDir, dllBytes, hash, out lastError, out lastPath);
                if (module != IntPtr.Zero)
                {
                    OnCoreLoaded(lastPath, modDir, tempDir);
                    return module;
                }
            }

            throw new InvalidOperationException(
                Localization.Format("core_load_failed", lastError, lastPath));
        }

        private static void OnCoreLoaded(string loadedPath, string modDir, string tempDir)
        {
            // Remove stale builds from both candidate directories. Locked files
            // belonging to another running game instance are silently skipped.
            CleanupOldCoreFiles(modDir, loadedPath);
            if (!SameDirectory(modDir, tempDir))
                CleanupOldCoreFiles(tempDir, loadedPath);
        }

        internal static void CleanupOldCoreFiles(string dir, string keepPath)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            string keepFull = null;
            try
            {
                if (!string.IsNullOrEmpty(keepPath))
                    keepFull = Path.GetFullPath(keepPath);
            }
            catch
            {
                keepFull = null;
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(dir, "radio_core*.extra");
            }
            catch
            {
                return;
            }

            for (int i = 0; i < files.Length; i++)
            {
                try
                {
                    string full = Path.GetFullPath(files[i]);
                    if (keepFull != null &&
                        string.Equals(full, keepFull, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!IsCoreFileName(Path.GetFileName(full))) continue;
                    File.Delete(full);
                }
                catch
                {
                    // The file may still be loaded by another game process.
                }
            }
        }

        private static bool IsCoreFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (string.Equals(name, "radio_core.extra", StringComparison.OrdinalIgnoreCase))
                return true;
            return name.StartsWith("radio_core_", StringComparison.OrdinalIgnoreCase) &&
                   name.EndsWith(".extra", StringComparison.OrdinalIgnoreCase);
        }

        private static IntPtr TryLoadFromDirectory(
            string dir,
            byte[] dllBytes,
            string hash,
            out int lastError,
            out string lastPath)
        {
            lastError = 0;
            lastPath = "";
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                string path = Path.Combine(dir, "radio_core_" + hash + ".extra");
                CleanupOldCoreFiles(dir, path);
                if (!File.Exists(path) || new FileInfo(path).Length != dllBytes.Length)
                {
                    try
                    {
                        File.WriteAllBytes(path, dllBytes);
                    }
                    catch
                    {
                        // Another game instance may hold the same file: use a PID-specific copy.
                        path = Path.Combine(dir, "radio_core_" + hash + "_" +
                            Process.GetCurrentProcess().Id + ".extra");
                        CleanupOldCoreFiles(dir, path);
                        File.WriteAllBytes(path, dllBytes);
                    }
                }

                lastPath = path;
                IntPtr module = LoadLibraryW(path);
                if (module == IntPtr.Zero)
                    lastError = Marshal.GetLastWin32Error();
                return module;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private static string GetModDirectory()
        {
            try
            {
                string location = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(location))
                    return Path.GetDirectoryName(location);
            }
            catch
            {
            }
            return null;
        }

        private static bool SameDirectory(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                return string.Equals(
                    Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static byte[] ReadResource()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
            {
                if (stream == null) return null;
                using (var ms = new MemoryStream())
                {
                    byte[] buffer = new byte[8192];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        ms.Write(buffer, 0, read);
                    return ms.ToArray();
                }
            }
        }

        private static byte[] Xor(byte[] data)
        {
            byte[] result = new byte[data.Length];
            for (int i = 0; i < data.Length; i++)
                result[i] = (byte)(data[i] ^ XorKey[i % XorKey.Length]);
            return result;
        }
    }
}
