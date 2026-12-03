using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace Client.Agent.Wpf.Services;

internal static class ClientMemoryHelper
{
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    private static readonly object SyncLock = new();
    private static DateTime _lastTrimUtc = DateTime.MinValue;

    /// <summary>
    /// Trims unused managed heap & Windows working set off the UI thread (debounced).
    /// </summary>
    public static void TrimWorkingSet(bool forceGc = false, int minIntervalSeconds = 4)
    {
        lock (SyncLock)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastTrimUtc).TotalSeconds < minIntervalSeconds)
            {
                return;
            }
            _lastTrimUtc = now;
        }

        _ = Task.Run(() =>
        {
            try
            {
                if (forceGc)
                {
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                }

                using var proc = Process.GetCurrentProcess();
                var handle = proc.Handle;
                if (handle != IntPtr.Zero)
                {
                    if (!EmptyWorkingSet(handle))
                    {
                        _ = SetProcessWorkingSetSize(handle, new IntPtr(-1), new IntPtr(-1));
                    }
                }
            }
            catch
            {
                // Best-effort memory trim; never crash client agent.
            }
        });
    }
}
