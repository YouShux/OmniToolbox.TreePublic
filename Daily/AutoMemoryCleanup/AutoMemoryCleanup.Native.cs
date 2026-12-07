using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using OmenTools;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoMemoryCleanup
{
    internal enum CleanupTrigger
    {
        Manual,
        MemoryThreshold,
        ProcessLimit,
        Interval,
        TerritoryChange
    }

    internal readonly record struct MemorySnapshot
    (
        uint  SystemLoadPercent,
        ulong TotalPhysicalBytes,
        ulong AvailablePhysicalBytes,
        ulong ProcessWorkingSetBytes,
        ulong ManagedHeapBytes
    )
    {
        public ulong UsedPhysicalBytes => TotalPhysicalBytes > AvailablePhysicalBytes
            ? TotalPhysicalBytes - AvailablePhysicalBytes
            : 0UL;
    }

    internal readonly record struct CleanupExecutionPlan
    (
        CleanupRegion Regions,
        bool          PreferNonBlockingGC
    );

    internal sealed record CleanupExecutionResult
    (
        CleanupTrigger Trigger,
        ulong          ProcessWorkingSetFreedBytes,
        ulong          SystemPhysicalFreedBytes,
        ulong          ManagedHeapFreedBytes,
        CleanupRegion  ExecutedRegions,
        double         ElapsedMS,
        DateTime       CompletedAtUTC
    );

    private static unsafe class NativeMemoryCleaner
    {
        private const uint TOKEN_QUERY             = 0x0008;
        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_ELEVATION_CLASS   = 20;
        private const uint SE_PRIVILEGE_ENABLED    = 0x00000002;

        // Windows NT SYSTEM_INFORMATION_CLASS 常量（参考 phnt ntexapi.h 与 Mem Reduct）
        private const int SYSTEM_MEMORY_LIST_INFORMATION   = 80;
        private const int SYSTEM_FILE_CACHE_INFORMATION_EX = 81;

        // SYSTEM_MEMORY_LIST_COMMAND 常量
        private const int MEMORY_EMPTY_WORKING_SETS         = 2;
        private const int MEMORY_PURGE_LOW_PRIORITY_STANDBY = 5;

        private const string SE_PROFILE_SINGLE_PROCESS_NAME = "SeProfileSingleProcessPrivilege";
        private const string SE_INCREASE_QUOTA_NAME         = "SeIncreaseQuotaPrivilege";
        private const int    BACKGROUND_GC_WAIT_STEP_MS     = 20;
        private const int    BACKGROUND_GC_WAIT_TIMEOUT_MS  = 2000;

        private static bool privilegesInitialized;

        public static bool IsProcessElevated()
        {
            var token = nint.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out token) || token == nint.Zero)
                {
                    return false;
                }

                var elevation = 0U;
                return GetTokenInformation(
                    token,
                    TOKEN_ELEVATION_CLASS,
                    &elevation,
                    sizeof(uint),
                    out _) && elevation != 0U;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (token != nint.Zero)
                {
                    CloseHandle(token);
                }
            }
        }

        public static MemorySnapshot QueryMemorySnapshot()
        {
            var status = new MemoryStatusEx
            {
                Length = (uint)sizeof(MemoryStatusEx)
            };
            if (!GlobalMemoryStatusEx(&status))
            {
                status = default;
            }

            var counters = new ProcessMemoryCountersEx
            {
                Size = (uint)sizeof(ProcessMemoryCountersEx)
            };
            if (!K32GetProcessMemoryInfo(GetCurrentProcess(), &counters, counters.Size))
            {
                counters = default;
            }

            var managedHeap = GC.GetTotalMemory(false);
            return new(
                SystemLoadPercent: status.MemoryLoad,
                TotalPhysicalBytes: status.TotalPhys,
                AvailablePhysicalBytes: status.AvailPhys,
                ProcessWorkingSetBytes: counters.WorkingSetSize,
                ManagedHeapBytes: managedHeap > 0L ? (ulong)managedHeap : 0UL);
        }

        public static CleanupExecutionResult Execute
        (
            CleanupExecutionPlan plan,
            CleanupTrigger       trigger,
            bool                 isElevated,
            CancellationToken    cancellationToken
        )
        {
            var startTicks = Stopwatch.GetTimestamp();
            var before = QueryMemorySnapshot();
            var executed = CleanupRegion.None;
            var requestedRegions = plan.Regions;

            if ((requestedRegions & CleanupRegion.ManagedHeapGC) != 0)
            {
                CollectManagedHeap(plan.PreferNonBlockingGC, cancellationToken);
                executed |= CleanupRegion.ManagedHeapGC;
            }

            if (!cancellationToken.IsCancellationRequested &&
                (requestedRegions & CleanupRegion.ProcessWorkingSet) != 0)
            {
                if (SetProcessWorkingSetSizeEx(GetCurrentProcess(), new nint(-1), new nint(-1), 0U))
                {
                    executed |= CleanupRegion.ProcessWorkingSet;
                }
            }

            var systemRequested = requestedRegions & SYSTEM_ALL_REGIONS;
            if (!cancellationToken.IsCancellationRequested &&
                systemRequested != CleanupRegion.None &&
                isElevated)
            {
                EnsurePrivilegesEnabled();
                ExecuteSystemRegions(systemRequested, ref executed);
            }

            var after = QueryMemorySnapshot();
            var elapsedMS = (Stopwatch.GetTimestamp() - startTicks) * 1000d / Stopwatch.Frequency;
            return new(
                Trigger: trigger,
                ProcessWorkingSetFreedBytes: ComputeFreed(before.ProcessWorkingSetBytes, after.ProcessWorkingSetBytes),
                SystemPhysicalFreedBytes: ComputeFreed(before.UsedPhysicalBytes, after.UsedPhysicalBytes),
                ManagedHeapFreedBytes: ComputeFreed(before.ManagedHeapBytes, after.ManagedHeapBytes),
                ExecutedRegions: executed,
                ElapsedMS: elapsedMS,
                CompletedAtUTC: DateTime.UtcNow);
        }

        private static void CollectManagedHeap
        (
            bool              preferNonBlockingGC,
            CancellationToken cancellationToken
        )
        {
            if (preferNonBlockingGC)
            {
                var backgroundIndexBefore = GC.GetGCMemoryInfo(GCKind.Background).Index;
                var blockingIndexBefore = GC.GetGCMemoryInfo(GCKind.FullBlocking).Index;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, false, false);
                WaitForBackgroundGCCompletion(backgroundIndexBefore, blockingIndexBefore, cancellationToken);
                return;
            }

            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        }

        private static void WaitForBackgroundGCCompletion
        (
            long              backgroundIndexBefore,
            long              blockingIndexBefore,
            CancellationToken cancellationToken
        )
        {
            var deadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * BACKGROUND_GC_WAIT_TIMEOUT_MS / 1000L);
            while (!cancellationToken.IsCancellationRequested &&
                   GC.GetGCMemoryInfo(GCKind.Background).Index == backgroundIndexBefore &&
                   GC.GetGCMemoryInfo(GCKind.FullBlocking).Index == blockingIndexBefore &&
                   Stopwatch.GetTimestamp() < deadline)
            {
                if (cancellationToken.CanBeCanceled)
                {
                    cancellationToken.WaitHandle.WaitOne(BACKGROUND_GC_WAIT_STEP_MS);
                }
                else
                {
                    Thread.Sleep(BACKGROUND_GC_WAIT_STEP_MS);
                }
            }
        }

        private static void EnsurePrivilegesEnabled()
        {
            if (privilegesInitialized)
            {
                return;
            }

            privilegesInitialized = true;
            TryEnablePrivilege(SE_PROFILE_SINGLE_PROCESS_NAME);
            TryEnablePrivilege(SE_INCREASE_QUOTA_NAME);
        }

        private static void ExecuteSystemRegions
        (
            CleanupRegion     regions,
            ref CleanupRegion executed
        )
        {
            if ((regions & CleanupRegion.SystemWorkingSets) != 0)
            {
                RunMemoryListCommand(MEMORY_EMPTY_WORKING_SETS, CleanupRegion.SystemWorkingSets, ref executed);
            }

            if ((regions & CleanupRegion.SystemFileCache) != 0)
            {
                var cacheInfo = new SystemFileCacheInformation
                {
                    MinimumWorkingSet = nuint.MaxValue,
                    MaximumWorkingSet = nuint.MaxValue
                };
                var status = NtSetSystemInformation(
                    SYSTEM_FILE_CACHE_INFORMATION_EX,
                    &cacheInfo,
                    (uint)sizeof(SystemFileCacheInformation));
                RecordRegionStatus(status, CleanupRegion.SystemFileCache, ref executed);
            }

            if ((regions & CleanupRegion.StandbyPriority0List) != 0)
            {
                RunMemoryListCommand(MEMORY_PURGE_LOW_PRIORITY_STANDBY, CleanupRegion.StandbyPriority0List, ref executed);
            }
        }

        private static void RunMemoryListCommand
        (
            int               command,
            CleanupRegion     region,
            ref CleanupRegion executed
        )
        {
            var status = NtSetSystemInformation(SYSTEM_MEMORY_LIST_INFORMATION, &command, sizeof(int));
            RecordRegionStatus(status, region, ref executed);
        }

        private static void RecordRegionStatus
        (
            int               ntStatus,
            CleanupRegion     region,
            ref CleanupRegion executed
        )
        {
            if (ntStatus >= 0)
            {
                executed |= region;
            }
            else
            {
                DalamudServices.PluginLog.Warning($"[AutoMemoryCleanup] {region} failed with NTSTATUS 0x{ntStatus:X8}");
            }
        }

        private static bool TryEnablePrivilege(string privilegeName)
        {
            var token = nint.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token) ||
                    token == nint.Zero)
                {
                    return false;
                }

                if (!LookupPrivilegeValueW(null, privilegeName, out var luid))
                {
                    return false;
                }

                var privileges = new TokenPrivileges
                {
                    PrivilegeCount = 1U,
                    Luid           = luid,
                    Attributes     = SE_PRIVILEGE_ENABLED
                };
                return AdjustTokenPrivileges(token, false, &privileges, 0U, null, null) &&
                       Marshal.GetLastPInvokeError() == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (token != nint.Zero)
                {
                    CloseHandle(token);
                }
            }
        }

        private static ulong ComputeFreed(ulong before, ulong after) => before > after ? before - after : 0UL;

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint  Length;
            public uint  MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessMemoryCountersEx
        {
            public uint  Size;
            public uint  PageFaultCount;
            public nuint PeakWorkingSetSize;
            public nuint WorkingSetSize;
            public nuint QuotaPeakPagedPoolUsage;
            public nuint QuotaPagedPoolUsage;
            public nuint QuotaPeakNonPagedPoolUsage;
            public nuint QuotaNonPagedPoolUsage;
            public nuint PagefileUsage;
            public nuint PeakPagefileUsage;
            public nuint PrivateUsage;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemFileCacheInformation
        {
            public nuint CurrentSize;
            public nuint PeakSize;
            public uint  PageFaultCount;
            public nuint MinimumWorkingSet;
            public nuint MaximumWorkingSet;
            public nuint CurrentSizeIncludingTransitionInPages;
            public nuint PeakSizeIncludingTransitionInPages;
            public uint  TransitionRePurposeCount;
            public uint  Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint LowPart;
            public int  HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenPrivileges
        {
            public uint PrivilegeCount;
            public Luid Luid;
            public uint Attributes;
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern nint GetCurrentProcess();

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint handle);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(MemoryStatusEx* buffer);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool K32GetProcessMemoryInfo
        (
            nint                     process,
            ProcessMemoryCountersEx* counters,
            uint                     size
        );

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetProcessWorkingSetSizeEx
        (
            nint process,
            nint minimumWorkingSetSize,
            nint maximumWorkingSetSize,
            uint flags
        );

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken
        (
            nint     processHandle,
            uint     desiredAccess,
            out nint tokenHandle
        );

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation
        (
            nint     tokenHandle,
            uint     tokenInformationClass,
            void*    tokenInformation,
            uint     tokenInformationLength,
            out uint returnLength
        );

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool LookupPrivilegeValueW
        (
            string?  systemName,
            string   name,
            out Luid luid
        );

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AdjustTokenPrivileges
        (
            nint             tokenHandle,
            [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
            TokenPrivileges* newState,
            uint             bufferLength,
            TokenPrivileges* previousState,
            uint*            returnLength
        );

        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern int NtSetSystemInformation
        (
            int   systemInformationClass,
            void* systemInformation,
            uint  systemInformationLength
        );
    }

    internal static string FormatBytes(ulong bytes)
    {
        ReadOnlySpan<string> units = ["B", "KiB", "MiB", "GiB", "TiB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024d && unit < units.Length - 1)
        {
            value /= 1024d;
            unit++;
        }

        return $"{value:0.##} {units[unit]}";
    }
}
