using System;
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
                if (module != IntPtr.Zero) return module;
            }

            if (!SameDirectory(modDir, tempDir))
            {
                IntPtr module = TryLoadFromDirectory(tempDir, dllBytes, hash, out lastError, out lastPath);
                if (module != IntPtr.Zero) return module;
            }

            throw new InvalidOperationException(
                Localization.Format("core_load_failed", lastError, lastPath));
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
                            System.Diagnostics.Process.GetCurrentProcess().Id + ".extra");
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
