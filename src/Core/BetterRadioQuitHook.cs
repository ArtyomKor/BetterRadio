using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Persistent managed-only quit hook: stops station background services
    /// and provides a last-resort process exit watchdog if Unity gets stuck
    /// while shutting down. It never launches external processes or deletes
    /// files.
    /// </summary>
    internal sealed class BetterRadioQuitHook : MonoBehaviour
    {
        private const int ExitWatchdogMs = 20000;
        private static bool _created;
        private static int _watchdogStarted;

        [DllImport("kernel32.dll")]
        private static extern System.IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool TerminateProcess(System.IntPtr process, uint exitCode);

        internal static void Ensure()
        {
            if (_created) return;
            try
            {
                GameObject go = new GameObject("BetterRadioQuitHook");
                Object.DontDestroyOnLoad(go);
                go.AddComponent<BetterRadioQuitHook>();
                _created = true;
            }
            catch
            {
            }
        }

        void OnApplicationQuit()
        {
            try { StationRegistry.NotifyApplicationQuit(); } catch { }
            StartExitWatchdog();
        }

        private static void StartExitWatchdog()
        {
            if (Interlocked.Exchange(ref _watchdogStarted, 1) != 0) return;
            try
            {
                var thread = new Thread(WatchdogLoop);
                thread.IsBackground = true;
                thread.Name = "BetterRadioExitWatchdog";
                thread.Start();
            }
            catch
            {
            }
        }

        private static void WatchdogLoop()
        {
            try
            {
                Thread.Sleep(ExitWatchdogMs);
                TerminateProcess(GetCurrentProcess(), 0);
            }
            catch
            {
            }
        }
    }
}
