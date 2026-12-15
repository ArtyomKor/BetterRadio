using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterRadio
{
    /// <summary>
    /// Extracts the embedded native core (LZ4 + XOR) from BetterRadio.dll to a
    /// temporary file named after its content hash and loads it with LoadLibraryW.
    /// Users only need a single DLL in the Mods folder.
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
                throw new InvalidOperationException("В BetterRadio.dll не найден встроенный ресурс " + ResourceName);

            byte[] payload = Xor(encrypted);
            byte[] dllBytes = CorePacker.Decompress(payload);
            string dir = Path.Combine(Path.GetTempPath(), "BetterRadio");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            string hash = CorePacker.ComputeHash(dllBytes);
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

            IntPtr module = LoadLibraryW(path);
            if (module == IntPtr.Zero)
                throw new InvalidOperationException(
                    "LoadLibraryW failed (Win32=" + Marshal.GetLastWin32Error() + "): " + path);
            return module;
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
