using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using Microsoft.Win32.SafeHandles;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.OmenService;
using TreeTools.Lifecycle;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    private sealed unsafe class FramePacingController : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfoEx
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

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct DWMTimingInfo
        {
            public uint       Size;
            public uint       RateRefreshNum;
            public uint       RateRefreshDen;
            public ulong      QPCRefreshPeriod;
            public uint       RateComposeNum;
            public uint       RateComposeDen;
            public ulong      QPCVBlank;
            public ulong      CRefresh;
            public uint       CDXRefresh;
            public ulong      QPCCompose;
            public ulong      CFrame;
            public fixed byte Rest[228];
        }

        private sealed record VBlankAnchor(long QPC, double PeriodTicks, long ReadAt);

        private const uint MONITOR_DEFAULT_TO_NEAREST            = 2U;
        private const int  ENUM_CURRENT_SETTINGS                 = -1;
        private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002U;
        private const uint TIMER_ALL_ACCESS                      = 0x001F0003U;
        private const double LOCK_REFLEX_SHARE                   = 0.94;
        private const double DROP_ZONE_MS                        = 1.2;
        private const double SMOOTH_MOTION_PRESENT_DELAY_MS      = 1.95;
        private const double PLAIN_PRESENT_DELAY_MS              = -0.5;
        private const string SMOOTH_MOTION_DLL                   = "NvPresent64.dll";

        private static readonly Guid   IIDD3D11Device = new("db6f6ddb-ac77-4e88-8253-819df9bbf140");
        private static readonly string EXEName        = Path.GetFileName(Process.GetCurrentProcess().MainModule?.FileName) ?? "ffxiv_dx11.exe";

        private readonly Func<EffectiveProfile> profileProvider;
        private readonly ResolvedNativeLayout   nativeLayout;
        private readonly FeatureLifetime        activation;
        private readonly object                 phaseGate = new();

        private Hook<SwapChain.Delegates.Present>? presentHook;
        private NvReflexSession?                   reflex;
        private bool                               reflexTried;
        private volatile bool                      reflexLive;
        private (bool LowLatency, bool Boost, uint IntervalUS)? reflexApplied;
        private DateTime                           reflexAppliedAtUTC;
        private int                                driverIntervalScale;
        private long                               simFrameID;
        private ulong                              lastPresentFrameID;
        private int                                mainThreadID;
        private int                                presentThreadID;

        private int?                              originalGameHz;
        private bool                              wroteRefreshRate;
        private DateTime                          nextDisplayCheckUTC = DateTime.MinValue;
        private DateTime                          nextProfileReadUTC  = DateTime.MinValue;
        private DateTime                          nextStatusPollUTC   = DateTime.MinValue;
        private Task?                             profileTask;
        private Task?                             vrrTask;

        private string                            windowDeviceName = string.Empty;
        private NvDriverInspector.DriverProfile?  driverProfile;
        private NvDriverInspector.VRRInfo?        liveVRR;
        private bool?                             vrrForGame;

        private volatile VBlankAnchor?            vblankAnchor;
        private SafeWaitHandle?                   lockTimer;
        private double                            lockTheta;
        private bool                              lockThetaSet;
        private long                              lastLockStart;
        private DateTime                          nextLockAdjustUTC;
        private double                            phaseSin;
        private double                            phaseCos;
        private int                               phaseCount;

        public uint WindowHz { get; private set; }

        public int GameHzNow { get; private set; }

        public uint LimitMode { get; private set; }

        public bool Fullscreen { get; private set; }

        public double DWMRefreshHz { get; private set; }

        public bool ReflexAvailable => reflex is not null;

        public bool SmoothMotionLoaded { get; private set; }

        public int DriverFGMultiplier { get; private set; }

        public int FrameMultiplier => Math.Max(SmoothMotionLoaded ? 2 : 1, DriverFGMultiplier);

        public bool RefreshLockActive { get; private set; }

        public int RefreshLockRefreshes { get; private set; }

        public bool? VRRForGame => vrrForGame;

        public double RefreshHz
        {
            get
            {
                var hz = WindowHz;
                if (!Fullscreen && DWMRefreshHz > 0.0 && Math.Abs(DWMRefreshHz - hz) < 2.0)
                {
                    return DWMRefreshHz;
                }

                return hz switch
                {
                    59U  => 59.94005994005994,
                    119U => 119.88011988011988,
                    143U => 143.85614385614386,
                    _    => hz
                };
            }
        }

        private int DriverIntervalScale => driverIntervalScale > 0
            ? driverIntervalScale
            : SmoothMotionLoaded ? 2 : 1;

        private bool SeparateRenderThread =>
            presentThreadID != 0 && mainThreadID != 0 && presentThreadID != mainThreadID;

        public FramePacingController
        (
            Func<EffectiveProfile> profileProvider,
            ResolvedNativeLayout   nativeLayout,
            FeatureLifetime        activation
        )
        {
            this.profileProvider = profileProvider;
            this.nativeLayout    = nativeLayout;
            this.activation      = activation;

            try
            {
                presentHook = DalamudServices.Hook.HookFromMemberFunction(
                    typeof(SwapChain.MemberFunctionPointers),
                    "Present",
                    (SwapChain.Delegates.Present)PresentDetour);
                presentHook.Enable();
            }
            catch
            {
                presentHook?.Dispose();
                presentHook = null;
            }
        }

        public (float Shown, float Rendered) GetCurrentCap()
        {
            var profile = profileProvider();
            var useAuto = profile.FrameCapAuto || FrameMultiplier > 1 && profile.FrameCapFPS <= 0f;
            var shown = useAuto ? ComputeAutoCapFPS(RefreshHz, vrrForGame) : profile.FrameCapFPS;
            return shown > 0f
                ? (shown, shown / FrameMultiplier)
                : (0f, 0f);
        }

        internal static float ComputeAutoCapFPS
        (
            double refreshHz,
            bool?  vrrEnabled
        )
        {
            if (refreshHz < 30.0)
            {
                return 0f;
            }

            if (vrrEnabled != false)
            {
                return (float)Math.Floor(3600.0 * refreshHz / (refreshHz + 3600.0));
            }

            return (float)refreshHz;
        }

        public void FrameStart()
        {
            mainThreadID = Environment.CurrentManagedThreadId;
            var session = reflex;
            if (session is null || !reflexLive)
            {
                return;
            }

            // 游戏切到后台时主动让出 Reflex 节流与 VBlank 锁相，避免与 Omni 后台限帧（BackgroundFPSLimit）叠加阻塞。
            if (!GameState.IsForeground)
            {
                lastLockStart = 0L;
                lockThetaSet  = false;
                return;
            }

            var previousFrameID = (ulong)Interlocked.Read(ref simFrameID);
            if (previousFrameID != 0UL && SeparateRenderThread)
            {
                session.Marker(previousFrameID, NvReflexSession.MARKER_SIMULATION_END);
            }

            session.Sleep();
            RefreshLockWait();
            var nextFrameID = (ulong)Interlocked.Increment(ref simFrameID);
            session.Marker(nextFrameID, NvReflexSession.MARKER_SIMULATION_START);
        }

        public void Update(DateTime nowUTC)
        {
            EnsureReflex(nowUTC);
            if (nowUTC >= nextDisplayCheckUTC)
            {
                nextDisplayCheckUTC = nowUTC.AddSeconds(1d);
                CheckDisplay(nowUTC);
            }

            if (nowUTC >= nextStatusPollUTC)
            {
                nextStatusPollUTC = nowUTC.AddSeconds(2d);
                PollReflexSleepStatus(nowUTC);
            }
        }

        private void EnsureReflex(DateTime nowUTC)
        {
            var profile = profileProvider();
            var renderedCap = GetCurrentCap().Rendered;
            var shouldRun = profile.Reflex != ReflexMode.Off || renderedCap > 0f;

            if (shouldRun && reflex is null && !reflexTried)
            {
                reflexTried = true;
                var device = Device.Instance();
                var forwarder = device != null ? (nint)device->D3D11Forwarder : nint.Zero;
                var d3d11Device = nint.Zero;
                if (forwarder != nint.Zero && Marshal.QueryInterface(forwarder, in IIDD3D11Device, out d3d11Device) != 0)
                {
                    d3d11Device = nint.Zero;
                }

                reflex = NvReflexSession.TryCreate(d3d11Device, out _);
                if (reflex is null && d3d11Device != nint.Zero)
                {
                    Marshal.Release(d3d11Device);
                }
            }

            if (reflex is null)
            {
                RefreshLockActive    = false;
                RefreshLockRefreshes = 0;
                return;
            }

            var intervalScale = DriverIntervalScale;
            var lockRefreshes = ComputeRefreshLockFactor(profile, renderedCap);
            var reflexShare = lockRefreshes > 0 ? LOCK_REFLEX_SHARE : 1.0;
            var intervalUS = renderedCap > 0f
                ? (uint)Math.Round(1_000_000.0 / Math.Clamp(renderedCap, 20f, 1000f) * reflexShare / intervalScale)
                : 0U;

            var lowLatency = profile.Reflex != ReflexMode.Off;
            var boost = profile.Reflex == ReflexMode.Boost;

            if (reflexApplied is { } applied &&
                applied.LowLatency == lowLatency &&
                applied.Boost == boost &&
                applied.IntervalUS != 0U &&
                intervalUS != 0U &&
                Math.Abs((double)intervalUS - applied.IntervalUS) <= applied.IntervalUS * 0.003)
            {
                intervalUS = applied.IntervalUS;
            }

            var desired = (lowLatency, boost, intervalUS);
            if (!reflexApplied.HasValue || reflexApplied.Value != desired)
            {
                reflex.SetSleepMode(desired.lowLatency, desired.boost, desired.intervalUS);
                reflexApplied      = desired;
                reflexAppliedAtUTC = nowUTC;
                reflexLive         = shouldRun;
            }

            RefreshLockRefreshes = lockRefreshes;
            RefreshLockActive    = lockRefreshes > 0 && reflexLive;
        }

        private void PollReflexSleepStatus(DateTime nowUTC)
        {
            var session = reflex;
            if (session is null || !reflexLive)
            {
                return;
            }

            var status = session.GetSleepStatus();
            if (status.Result != 0)
            {
                return;
            }

            DriverFGMultiplier = status.FGMultiplier;
            if (reflexApplied is { IntervalUS: > 0U } applied &&
                status.SleepIntervalUS != 0U &&
                (nowUTC - reflexAppliedAtUTC).TotalSeconds >= 1.5)
            {
                var ratio = (double)status.SleepIntervalUS / applied.IntervalUS;
                var rounded = (int)Math.Round(ratio);
                if (rounded is >= 1 and <= 4 && Math.Abs(ratio - rounded) <= 0.05)
                {
                    driverIntervalScale = rounded;
                }
            }
        }

        private void CheckDisplay(DateTime nowUTC)
        {
            var device = Device.Instance();
            if (device == null)
            {
                return;
            }

            var profile = profileProvider();
            var hwnd = (nint)device->hWnd;
            LimitMode  = device->FrameRateLimitPresetPresent;
            Fullscreen = nativeLayout.DeviceFullscreenOffset is { } fullscreenOffset &&
                *((byte*)device + fullscreenOffset) != 0;

            var gameHz = device->FrameRate;
            originalGameHz ??= gameHz;

            if (hwnd != nint.Zero)
            {
                var (deviceName, hz) = DescribeMonitor(MonitorFromWindow(hwnd, MONITOR_DEFAULT_TO_NEAREST));
                windowDeviceName = deviceName;
                WindowHz         = hz;
            }

            var targetHz = (int)(WindowHz == 59U ? 60U : WindowHz);
            if (profile.FixRefreshRate && targetHz is >= 24 and <= 1000 && gameHz != targetHz)
            {
                device->FrameRate = targetHz;
                wroteRefreshRate  = true;
                gameHz            = targetHz;
            }
            else if (!profile.FixRefreshRate && wroteRefreshRate && originalGameHz is { } original && gameHz != original)
            {
                device->FrameRate = original;
                wroteRefreshRate  = false;
                gameHz            = original;
            }

            GameHzNow          = gameHz;
            SmoothMotionLoaded = GetModuleHandleW(SMOOTH_MOTION_DLL) != nint.Zero;

            ScheduleBackgroundDriverPolls(nowUTC);
            vrrForGame = DecideVRR();
        }

        private void ScheduleBackgroundDriverPolls(DateTime nowUTC)
        {
            if (activation.IsStopping)
            {
                return;
            }

            if (nowUTC >= nextProfileReadUTC && (profileTask is null || profileTask.IsCompleted))
            {
                nextProfileReadUTC = nowUTC.AddSeconds(15d);
                profileTask = Task.Run(() =>
                {
                    try
                    {
                        driverProfile = NvDriverInspector.ReadProfile(EXEName);
                    }
                    catch
                    {
                        // 忽略 NVAPI DRS 读取失败。
                    }
                });
                activation.Track(profileTask);
            }

            var devName = windowDeviceName;
            if (devName.Length == 0 || vrrTask is { IsCompleted: false })
            {
                return;
            }

            vrrTask = Task.Run(() =>
            {
                try
                {
                    liveVRR = NvDriverInspector.GetVRR(devName);
                }
                catch
                {
                    liveVRR = null;
                }

                try
                {
                    SampleDWMTiming();
                }
                catch
                {
                    // 忽略 DWM 不可用情况。
                }
            });
            activation.Track(vrrTask);
        }

        private bool? DecideVRR()
        {
            var profile = driverProfile;
            if (profile is { Status: 0 })
            {
                if (profile.AppOverride.Found && profile.AppOverride.Value != 0U)
                {
                    return false;
                }

                if (profile.AppMode.InProfile && profile.AppMode.Value == 0U ||
                    profile.AppRequested.InProfile && profile.AppRequested.Value == 0U)
                {
                    return false;
                }

                var mode = profile.AppMode.Found
                    ? profile.AppMode.Value
                    : profile.GlobalMode.Found ? profile.GlobalMode.Value : uint.MaxValue;
                if (mode == 0U || mode == 1U && !Fullscreen)
                {
                    return false;
                }

                if (mode is 1U or 2U)
                {
                    return true;
                }
            }

            if (GameState.IsForeground && liveVRR is { Status: 0 } vrr)
            {
                return vrr.Active;
            }

            return vrrForGame;
        }

        private void SampleDWMTiming()
        {
            var timing = new DWMTimingInfo
            {
                Size = (uint)sizeof(DWMTimingInfo)
            };
            if (DwmGetCompositionTimingInfo(nint.Zero, &timing) != 0)
            {
                return;
            }

            if (timing.RateRefreshDen != 0U)
            {
                DWMRefreshHz = (double)timing.RateRefreshNum / timing.RateRefreshDen;
            }

            if (timing.QPCVBlank != 0UL && (long)timing.QPCRefreshPeriod > Stopwatch.Frequency / 1000L)
            {
                vblankAnchor = new((long)timing.QPCVBlank, timing.QPCRefreshPeriod, Stopwatch.GetTimestamp());
            }
        }

        private int ComputeRefreshLockFactor
        (
            EffectiveProfile profile,
            float            renderedCap
        )
        {
            if (!profile.RefreshLock || vrrForGame != false || Fullscreen || renderedCap <= 0f || LimitMode != 0U)
            {
                return 0;
            }

            var anchor = vblankAnchor;
            if (anchor is null || Stopwatch.GetTimestamp() - anchor.ReadAt > 3L * Stopwatch.Frequency)
            {
                return 0;
            }

            var ratio = RefreshHz / renderedCap;
            var refreshes = (int)Math.Round(ratio);
            return refreshes is >= 1 and <= 4 && Math.Abs(ratio - refreshes) < 0.02 ? refreshes : 0;
        }

        private void RefreshLockWait()
        {
            var anchor = vblankAnchor;
            var refreshes = RefreshLockRefreshes;
            if (!RefreshLockActive || anchor is null || refreshes == 0)
            {
                lastLockStart = 0L;
                lockThetaSet  = false;
                return;
            }

            var period = anchor.PeriodTicks;
            AdjustLockPhase(period);

            var now = Stopwatch.GetTimestamp();
            var stride = period * refreshes;
            double target;
            if (lastLockStart == 0L)
            {
                var steps = Math.Ceiling((now - anchor.QPC - lockTheta) / period);
                target = anchor.QPC + lockTheta + steps * period;
            }
            else
            {
                var steps = Math.Round((lastLockStart + stride - anchor.QPC - lockTheta) / period);
                target = anchor.QPC + lockTheta + steps * period;
            }

            if (target - now > stride)
            {
                target = now;
            }

            if (target > now)
            {
                WaitUntilQPC((long)target);
                lastLockStart = (long)target;
            }
            else if (now - target > stride)
            {
                lastLockStart = now;
            }
            else
            {
                lastLockStart = (long)target;
            }
        }

        private void AdjustLockPhase(double periodTicks)
        {
            var nowUTC = DateTime.UtcNow;
            if (nowUTC < nextLockAdjustUTC)
            {
                return;
            }

            nextLockAdjustUTC = nowUTC.AddMilliseconds(500d);
            int samples;
            double sinSum;
            double cosSum;
            lock (phaseGate)
            {
                samples    = phaseCount;
                sinSum     = phaseSin;
                cosSum     = phaseCos;
                phaseCount = 0;
                phaseSin   = 0.0;
                phaseCos   = 0.0;
            }

            if (samples < 10)
            {
                return;
            }

            var measured = (Math.Atan2(sinSum, cosSum) / (Math.PI * 2.0) * periodTicks + periodTicks) % periodTicks;
            var periodMS = periodTicks * 1000.0 / Stopwatch.Frequency;
            var targetMS = (periodMS - DROP_ZONE_MS) / 2.0 -
                (SmoothMotionLoaded ? SMOOTH_MOTION_PRESENT_DELAY_MS : PLAIN_PRESENT_DELAY_MS);
            var delta = Wrap(targetMS * Stopwatch.Frequency / 1000.0, periodTicks) - measured;
            delta -= Math.Round(delta / periodTicks) * periodTicks;

            if (!lockThetaSet)
            {
                lockTheta    = Wrap(lockTheta + delta, periodTicks);
                lockThetaSet = true;
            }
            else
            {
                var maxStep = Stopwatch.Frequency * 0.0005;
                lockTheta = Wrap(lockTheta + Math.Clamp(delta * 0.7, -maxStep, maxStep), periodTicks);
            }
        }

        private void RecordPresentPhase(long qpc)
        {
            var anchor = vblankAnchor;
            if (anchor is null || Fullscreen)
            {
                return;
            }

            var phase = Wrap(qpc - anchor.QPC, anchor.PeriodTicks);
            var angle = phase / anchor.PeriodTicks * 2.0 * Math.PI;
            lock (phaseGate)
            {
                phaseSin += Math.Sin(angle);
                phaseCos += Math.Cos(angle);
                phaseCount++;
            }
        }

        private void WaitUntilQPC(long targetQPC)
        {
            var freq = Stopwatch.Frequency;
            var remaining = targetQPC - Stopwatch.GetTimestamp();
            if (remaining > freq * 3L / 4000L)
            {
                lockTimer ??= CreateWaitableTimerExW(
                    nint.Zero,
                    nint.Zero,
                    CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                    TIMER_ALL_ACCESS);
                if (!lockTimer.IsInvalid)
                {
                    var dueTime = -(long)((remaining - freq / 2000L) * 10_000_000.0 / freq);
                    if (SetWaitableTimer(lockTimer, in dueTime, 0, nint.Zero, nint.Zero, false))
                    {
                        WaitForSingleObject(lockTimer, 50U);
                    }
                }
            }

            while (Stopwatch.GetTimestamp() < targetQPC)
            {
                Thread.SpinWait(20);
            }
        }

        private void PresentDetour(SwapChain* swapChain)
        {
            var session = reflexLive ? reflex : null;
            var frameID = 0UL;
            if (session is not null)
            {
                var current = (ulong)Interlocked.Read(ref simFrameID);
                frameID = Environment.CurrentManagedThreadId == mainThreadID
                    ? current
                    : current != 0UL ? current - 1UL : 0UL;

                if (frameID == 0UL || frameID <= lastPresentFrameID)
                {
                    frameID = 0UL;
                }
                else
                {
                    lastPresentFrameID = frameID;
                    if (!SeparateRenderThread)
                    {
                        session.Marker(frameID, NvReflexSession.MARKER_SIMULATION_END);
                    }

                    session.Marker(frameID, NvReflexSession.MARKER_RENDER_SUBMIT_START);
                    session.Marker(frameID, NvReflexSession.MARKER_RENDER_SUBMIT_END);
                    session.Marker(frameID, NvReflexSession.MARKER_PRESENT_START);
                }
            }

            presentHook!.Original(swapChain);
            var afterQPC = Stopwatch.GetTimestamp();

            if (session is not null && frameID != 0UL)
            {
                session.Marker(frameID, NvReflexSession.MARKER_PRESENT_END);
            }

            presentThreadID = Environment.CurrentManagedThreadId;
            RecordPresentPhase(afterQPC);
        }

        public void Dispose()
        {
            reflexLive           = false;
            RefreshLockActive    = false;
            RefreshLockRefreshes = 0;

            presentHook?.Disable();
            presentHook?.Dispose();
            presentHook = null;

            lockTimer?.Dispose();
            lockTimer = null;

            reflex?.Dispose();
            reflex = null;

            try
            {
                var device = Device.Instance();
                if (device != null && wroteRefreshRate && originalGameHz is { } original)
                {
                    device->FrameRate = original;
                    wroteRefreshRate  = false;
                }
            }
            catch
            {
                // 停用阶段忽略刷新率恢复异常。
            }
        }

        private static double Wrap(double value, double period) => (value % period + period) % period;

        private static (string Name, uint Hz) DescribeMonitor(nint monitor)
        {
            if (monitor == nint.Zero)
            {
                return (string.Empty, 0U);
            }

            var info = new MonitorInfoEx
            {
                Size = sizeof(MonitorInfoEx)
            };
            if (!GetMonitorInfoW(monitor, &info))
            {
                return (string.Empty, 0U);
            }

            var name = new string(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(info.DeviceName));
            var devMode = stackalloc byte[220];
            new Span<byte>(devMode, 220).Clear();
            ((short*)devMode)[34] = 220;
            var hz = EnumDisplaySettingsW(info.DeviceName, ENUM_CURRENT_SETTINGS, devMode)
                ? ((uint*)devMode)[46]
                : 0U;
            return (name, hz);
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern nint MonitorFromWindow(nint hwnd, uint flags);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfoW(nint monitor, MonitorInfoEx* info);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplaySettingsW(char* deviceName, int modeNum, byte* devMode);

        [DllImport("dwmapi.dll", ExactSpelling = true)]
        private static extern int DwmGetCompositionTimingInfo(nint hwnd, DWMTimingInfo* timingInfo);

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern nint GetModuleHandleW(string moduleName);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern SafeWaitHandle CreateWaitableTimerExW
        (
            nint timerAttributes,
            nint timerName,
            uint flags,
            uint desiredAccess
        );

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWaitableTimer
        (
            SafeWaitHandle timer,
            in long        dueTime,
            int            period,
            nint           completionRoutine,
            nint           argument,
            [MarshalAs(UnmanagedType.Bool)] bool resume
        );

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
    }
}
