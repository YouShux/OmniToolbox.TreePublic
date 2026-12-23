using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OmniToolbox.TreePublic;

internal static unsafe class Win32Interop
{
    internal const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002U;
    internal const uint MONITOR_DEFAULT_TO_NEAREST            = 2U;
    internal const int  ENUM_CURRENT_SETTINGS                 = -1;
    internal const uint FLASH_ALL                             = 3U;
    internal const uint FLASH_TIMER_NO_FOREGROUND             = 12U;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MonitorInfoEx
    {
        public int        Size;
        public int        MonitorLeft;
        public int        MonitorTop;
        public int        MonitorRight;
        public int        MonitorBottom;
        public int        WorkLeft;
        public int        WorkTop;
        public int        WorkRight;
        public int        WorkBottom;
        public uint       Flags;
        public fixed char DeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessMemoryCountersEx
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
    internal struct FlashWindowInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern SafeWaitHandle CreateWaitableTimerExW
    (
        nint timerAttributes,
        nint timerName,
        uint flags,
        uint desiredAccess
    );

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWaitableTimer
    (
        SafeWaitHandle timer,
        in long        dueTime,
        int            period,
        nint           completionRoutine,
        nint           argument,
        [MarshalAs(UnmanagedType.Bool)] bool resume
    );

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern uint WaitForSingleObject
    (
        SafeWaitHandle handle,
        uint           milliseconds
    );

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool K32GetProcessMemoryInfo
    (
        nint                     process,
        ProcessMemoryCountersEx* counters,
        uint                     size
    );

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint MonitorFromWindow
    (
        nint hwnd,
        uint flags
    );

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfoW
    (
        nint           monitor,
        MonitorInfoEx* info
    );

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumDisplaySettingsW
    (
        char* deviceName,
        int   modeNum,
        byte* devMode
    );

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FlashWindowEx(ref FlashWindowInfo info);

    internal static void FlashCurrentProcessTaskbar(uint count)
    {
        using var process = Process.GetCurrentProcess();
        var window = process.MainWindowHandle;
        if (window == nint.Zero)
        {
            return;
        }

        var info = new FlashWindowInfo
        {
            Size   = (uint)Marshal.SizeOf<FlashWindowInfo>(),
            Window = window,
            Flags  = FLASH_ALL | FLASH_TIMER_NO_FOREGROUND,
            Count  = count
        };
        FlashWindowEx(ref info);
    }
}
