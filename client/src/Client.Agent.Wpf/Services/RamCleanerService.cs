using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Client.Agent.Wpf.Services;

public sealed record RamSnapshot(
    long TotalMb,
    long AvailableMb,
    long UsedMb,
    int UsedPercent);

public sealed record RamCleanResult(
    long FreedMb,
    long TotalMb,
    long AvailableMb,
    int UsedPercentBefore,
    int UsedPercentAfter,
    int TrimmedProcesses);

public static class RamCleanerService
{
    private static readonly SemaphoreSlim CleanLock = new(1, 1);

    private static readonly HashSet<string> CriticalSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle",
        "System",
        "Secure System",
        "Registry",
        "MemCompression",
        "Memory Compression",
        "smss",
        "csrss",
        "wininit",
        "services",
        "lsass",
        "winlogon",
        "dwm",
        "fontdrvhost",
        "audiodg",
        "WUDFHost",
        "MsMpEng",
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public static RamSnapshot GetMemorySnapshot()
    {
        try
        {
            var memStatus = new MEMORYSTATUSEX
            {
                dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>(),
            };

            if (GlobalMemoryStatusEx(ref memStatus) && memStatus.ullTotalPhys > 0)
            {
                var totalMb = (long)(memStatus.ullTotalPhys / (1024UL * 1024UL));
                var availMb = (long)(memStatus.ullAvailPhys / (1024UL * 1024UL));
                var usedMb = Math.Max(0L, totalMb - availMb);
                var usedBytes = memStatus.ullTotalPhys >= memStatus.ullAvailPhys
                    ? memStatus.ullTotalPhys - memStatus.ullAvailPhys
                    : 0UL;
                var usedPercent = (int)Math.Clamp(
                    Math.Round(usedBytes * 100.0 / memStatus.ullTotalPhys),
                    0.0,
                    100.0);

                return new RamSnapshot(totalMb, availMb, usedMb, usedPercent);
            }
        }
        catch
        {
            // Fallback below if Win32 query fails unexpectedly.
        }

        return new RamSnapshot(0, 0, 0, 0);
    }

    public static Task<RamCleanResult> CleanSystemMemoryAsync(bool aggressive = false)
    {
        return Task.Run(async () =>
        {
            await CleanLock.WaitAsync().ConfigureAwait(false);
            try
            {
                return await ExecuteCleanCoreAsync(aggressive).ConfigureAwait(false);
            }
            finally
            {
                CleanLock.Release();
            }
        });
    }

    private static async Task<RamCleanResult> ExecuteCleanCoreAsync(bool aggressive)
    {
        var before = GetMemorySnapshot();
        var trimmed = 0;

        int currentPid;
        using (var self = Process.GetCurrentProcess())
        {
            currentPid = self.Id;
        }

        var skipForegroundPid = 0;
        if (!aggressive)
        {
            try
            {
                var fgHwnd = GetForegroundWindow();
                if (fgHwnd != IntPtr.Zero)
                {
                    _ = GetWindowThreadProcessId(fgHwnd, out var fgPid);
                    if (fgPid != 0 && (int)fgPid != currentPid)
                    {
                        skipForegroundPid = (int)fgPid;
                    }
                }
            }
            catch
            {
                // Ignore foreground inspection issues.
            }
        }

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            processes = Array.Empty<Process>();
        }

        foreach (var proc in processes)
        {
            try
            {
                var pid = proc.Id;
                if (pid <= 4 || pid == currentPid)
                {
                    continue;
                }

                if (!aggressive && skipForegroundPid != 0 && pid == skipForegroundPid)
                {
                    continue;
                }

                var name = proc.ProcessName;
                if (string.IsNullOrWhiteSpace(name) || CriticalSystemProcesses.Contains(name))
                {
                    continue;
                }

                var handle = proc.Handle;
                if (handle != IntPtr.Zero &&
                    (EmptyWorkingSet(handle) || SetProcessWorkingSetSize(handle, new IntPtr(-1), new IntPtr(-1))))
                {
                    trimmed++;
                }
            }
            catch
            {
                // Protected/elevated or already-exited process; skip safely.
            }
            finally
            {
                proc.Dispose();
            }
        }

        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, false, true);
        }
        catch
        {
            // Ignore managed heap compaction issues.
        }

        try
        {
            using var selfProc = Process.GetCurrentProcess();
            var selfHandle = selfProc.Handle;
            if (selfHandle != IntPtr.Zero &&
                (EmptyWorkingSet(selfHandle) || SetProcessWorkingSetSize(selfHandle, new IntPtr(-1), new IntPtr(-1))))
            {
                trimmed++;
            }
        }
        catch
        {
            // Ignore self working-set trim errors.
        }

        await Task.Delay(150).ConfigureAwait(false);

        var after = GetMemorySnapshot();
        var freedMb = Math.Max(0L, after.AvailableMb - before.AvailableMb);

        return new RamCleanResult(
            FreedMb: freedMb,
            TotalMb: after.TotalMb,
            AvailableMb: after.AvailableMb,
            UsedPercentBefore: before.UsedPercent,
            UsedPercentAfter: after.UsedPercent,
            TrimmedProcesses: trimmed);
    }

    public static void TrimSelfProcessMemory()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, false, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, false, true);

            using var selfProc = Process.GetCurrentProcess();
            var selfHandle = selfProc.Handle;
            if (selfHandle != IntPtr.Zero)
            {
                _ = EmptyWorkingSet(selfHandle) || SetProcessWorkingSetSize(selfHandle, new IntPtr(-1), new IntPtr(-1));
            }
        }
        catch
        {
            // Ignore self working-set trim errors.
        }
    }
}
