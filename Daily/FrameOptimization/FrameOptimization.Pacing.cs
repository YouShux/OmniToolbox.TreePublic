using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using Microsoft.Win32.SafeHandles;
using OmenTools;
using TerraFX.Interop.DirectX;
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

        private const uint   MONITOR_DEFAULT_TO_NEAREST            = 2U;
        private const int    ENUM_CURRENT_SETTINGS                 = -1;
        private const uint   CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002U;
        private const uint   TIMER_ALL_ACCESS                      = 0x001F0003U;
        private const uint   NVIDIA_VENDOR_ID                      = 0x10DEU;
        private const uint   AMD_VENDOR_ID                         = 0x1002U;
        private const double LOCK_REFLEX_SHARE                     = 0.94;
        private const double DROP_ZONE_MS                          = 1.2;
        private const double SMOOTH_MOTION_PRESENT_DELAY_MS        = 1.95;
        private const double PLAIN_PRESENT_DELAY_MS                = -0.5;
        private const string SMOOTH_MOTION_DLL                     = "NvPresent64.dll";
        private const int    MAX_PRESENT_SAMPLES                   = 512;
        private const int    MAX_REFLEX_INIT_ATTEMPTS              = 5;
        private const int    MAX_ANTILAG_INIT_ATTEMPTS             = 3;
        private const double REFLEX_INIT_RETRY_SECONDS             = 2d;
        private const double REFLEX_SLEEP_RETRY_SECONDS            = 1d;

        private static readonly Guid   IIDD3D11Device = new("db6f6ddb-ac77-4e88-8253-819df9bbf140");
        private static readonly string EXEName        = Path.GetFileName(Process.GetCurrentProcess().MainModule?.FileName) ?? "ffxiv_dx11.exe";

        private readonly Func<EffectiveProfile>    profileProvider;
        private readonly ResolvedNativeLayout      nativeLayout;
        private readonly FeatureLifetime           activation;
        private readonly Func<FrameGenController?> frameGenProvider;
        private readonly object                    phaseGate = new();

        private Hook<SwapChain.Delegates.Present>? presentHook;
        private NvReflexSession?                   reflex;
        private AmdAntiLag2Session?                antiLag2;
        private int                                reflexInitAttempts;
        private int                                antiLagInitAttempts;
        private DateTime                           nextReflexInitUTC       = DateTime.MinValue;
        private DateTime                           nextAntiLagInitUTC      = DateTime.MinValue;
        private DateTime                           nextReflexSleepRetryUTC = DateTime.MinValue;
        private volatile bool                      reflexLive;
        private volatile bool                      antiLagLive;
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
        private uint                              activeVendorID;
        private NvDriverInspector.DriverProfile?  driverProfile;
        private NvDriverInspector.VRRInfo?        liveVRR;
        private bool?                             nonNvidiaVRR;
        private bool?                             vrrForGame;

        private volatile VBlankAnchor?            vblankAnchor;
        private SafeWaitHandle?                   lockTimer;
        private double                            lockTheta;
        private bool                              lockThetaSet;
        private long                              lastLockStart;
        private long                              lastCPUCapTargetQPC;
        private DateTime                          nextLockAdjustUTC;
        private double                            phaseSin;
        private double                            phaseCos;
        private int                               phaseCount;
        private readonly float[]                  presentIntervals = new float[MAX_PRESENT_SAMPLES];
        private readonly float[]                  sortScratch      = new float[MAX_PRESENT_SAMPLES];
        private int                               presentSampleCount;
        private long                              lastPresentQPC;
        private long                              lastFGRealPresentStartQPC;
        private ID3D11Texture2D*                  fgHeldBackBuffer;
        private readonly bool[]                   fgLateWindow = new bool[60];
        private int                               fgLateIndex;
        private int                               fgLateCount;

        private uint   windowHz;
        private uint   limitMode;
        private bool   fullscreen;
        private double dwmRefreshHz;
        private bool   smoothMotionLoaded;
        private int    driverFGMultiplier;
        private int    refreshLockRefreshes;

        public bool ReflexAvailable => reflex is not null;

        public bool AntiLag2Available => antiLag2 is not null;

        public bool LimiterAvailable =>
            profileProvider().Backend == UpscaleBackend.NvidiaDLSS ? ReflexAvailable : true;

        public bool HasDriverFrameGenConflict =>
            smoothMotionLoaded ||
            driverFGMultiplier > 1 && frameGenProvider() is not { UsingNvidiaDLSSG: true };

        public bool FrameGenKeepingUp { get; private set; } = true;

        public int FrameMultiplier
        {
            get
            {
                if (frameGenProvider() is { IsGeneratingActive: true } fg)
                {
                    return fg.ActiveMultiplier;
                }

                return profileProvider().Backend == UpscaleBackend.NvidiaDLSS
                    ? Math.Max(smoothMotionLoaded ? 2 : 1, driverFGMultiplier)
                    : 1;
            }
        }

        public bool RefreshLockActive { get; private set; }

        public bool? VRRForGame => vrrForGame;

        public float FrameTimeP50MS { get; private set; }

        public float FrameTimeP99MS { get; private set; }

        public double RefreshHz
        {
            get
            {
                var hz = windowHz;
                if (!fullscreen && dwmRefreshHz > 0.0 && Math.Abs(dwmRefreshHz - hz) < 2.0)
                {
                    return dwmRefreshHz;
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
            : smoothMotionLoaded ? 2 : 1;

        private bool SeparateRenderThread =>
            presentThreadID != 0 && mainThreadID != 0 && presentThreadID != mainThreadID;

        private bool FrameGenPacingActive =>
            frameGenProvider() is { IsGeneratingActive: true };

        public FramePacingController
        (
            Func<EffectiveProfile>    profileProvider,
            ResolvedNativeLayout      nativeLayout,
            FeatureLifetime           activation,
            Func<FrameGenController?> frameGenProvider
        )
        {
            this.profileProvider  = profileProvider;
            this.nativeLayout     = nativeLayout;
            this.activation       = activation;
            this.frameGenProvider = frameGenProvider;

            if (nativeLayout.SwapChainPresentAddress == nint.Zero)
            {
                DalamudServices.PluginLog.Warning("[FrameOptimization] Hook SwapChain::Present skipped: target address is zero.");
                return;
            }

            try
            {
                presentHook = DalamudServices.Hook.HookFromAddress(
                    nativeLayout.SwapChainPresentAddress,
                    (SwapChain.Delegates.Present)PresentDetour);
                presentHook.Enable();
            }
            catch (Exception exception)
            {
                presentHook?.Dispose();
                presentHook = null;
                DalamudServices.PluginLog.Warning(
                    exception,
                    $"[FrameOptimization] Failed to enable hook SwapChain::Present at 0x{nativeLayout.SwapChainPresentAddress:X}.");
            }
        }

        public (float Shown, float Rendered) GetCurrentCap()
        {
            var profile = profileProvider();
            var multiplier = FrameMultiplier;
            var useAuto = profile.FrameCapAuto || multiplier > 1 && profile.FrameCapFPS <= 0f;
            var shown = useAuto ? ComputeAutoCapFPS(RefreshHz, vrrForGame) : profile.FrameCapFPS;
            return shown > 0f
                ? (shown, shown / multiplier)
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

        internal static (bool LowLatency, bool Boost, uint IntervalUS) ResolveDesiredReflexSleepMode
        (
            ReflexMode                                      reflexMode,
            float                                           renderedCap,
            int                                             intervalScale,
            double                                          reflexShare,
            bool                                            yieldingToBackground,
            (bool LowLatency, bool Boost, uint IntervalUS)? applied
        )
        {
            if (yieldingToBackground)
            {
                return (false, false, 0U);
            }

            var safeScale = Math.Max(1, intervalScale);
            var intervalUS = renderedCap > 0f
                ? (uint)Math.Round(1_000_000.0 / Math.Clamp(renderedCap, 20f, 1000f) * reflexShare / safeScale)
                : 0U;
            var lowLatency = reflexMode != ReflexMode.Off;
            var boost = reflexMode == ReflexMode.Boost;

            if (applied is { } current &&
                current.LowLatency == lowLatency &&
                current.Boost == boost &&
                current.IntervalUS != 0U &&
                intervalUS != 0U &&
                Math.Abs((double)intervalUS - current.IntervalUS) <= current.IntervalUS * 0.003)
            {
                intervalUS = current.IntervalUS;
            }

            return (lowLatency, boost, intervalUS);
        }

        public void FrameStart()
        {
            mainThreadID = Environment.CurrentManagedThreadId;

            // 游戏切到后台时主动让出低延迟节流与 VBlank 锁相，避免与 Omni 后台省电（BackgroundPowerSaver）叠加阻塞。
            if (IsYieldingToBackground())
            {
                lastLockStart       = 0L;
                lockThetaSet        = false;
                lastCPUCapTargetQPC = 0L;
                return;
            }

            var profile = profileProvider();
            if (profile.Backend == UpscaleBackend.AmdFSR)
            {
                FrameStartAMD(in profile);
                return;
            }

            if (profile.Backend == UpscaleBackend.IntelXeSS)
            {
                FrameStartGeneric();
                return;
            }

            lastCPUCapTargetQPC = 0L;
            var session = reflex;
            if (session is null || !reflexLive)
            {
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

        private void FrameStartAMD(in EffectiveProfile profile)
        {
            var renderedCap = FrameGenPacingActive ? 0f : GetCurrentCap().Rendered;
            var al2 = antiLagLive ? antiLag2 : null;
            if (al2 is not null)
            {
                if (RefreshLockActive)
                {
                    lastCPUCapTargetQPC = 0L;
                    _                   = al2.Update(profile.AntiLag2, 0U);
                    RefreshLockWait();
                    return;
                }

                if (profile.AntiLag2)
                {
                    lastCPUCapTargetQPC = 0L;
                    var driverCap = renderedCap > 0f
                        ? (uint)Math.Clamp(Math.Round(renderedCap), 20.0, 1000.0)
                        : 0U;
                    _ = al2.Update(true, driverCap);
                    return;
                }

                _ = al2.Update(false, 0U);
            }

            if (RefreshLockActive)
            {
                lastCPUCapTargetQPC = 0L;
                RefreshLockWait();
            }
            else if (renderedCap > 0f)
            {
                CPUFrameCapWait(renderedCap);
            }
            else
            {
                lastCPUCapTargetQPC = 0L;
            }
        }

        private void FrameStartGeneric()
        {
            var renderedCap = FrameGenPacingActive ? 0f : GetCurrentCap().Rendered;
            if (RefreshLockActive)
            {
                lastCPUCapTargetQPC = 0L;
                RefreshLockWait();
            }
            else if (renderedCap > 0f)
            {
                CPUFrameCapWait(renderedCap);
            }
            else
            {
                lastCPUCapTargetQPC = 0L;
            }
        }

        private void CPUFrameCapWait(float renderedCap)
        {
            var clamped = Math.Clamp(renderedCap, 20f, 1000f);
            var frameTicks = (long)Math.Round(Stopwatch.Frequency / (double)clamped);
            if (frameTicks <= 0L)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            var target = lastCPUCapTargetQPC + frameTicks;
            if (lastCPUCapTargetQPC == 0L || now - target > frameTicks || target - now > frameTicks * 2L)
            {
                lastCPUCapTargetQPC = now;
                return;
            }

            if (target > now)
            {
                WaitUntilQPC(target);
            }

            lastCPUCapTargetQPC = target;
        }

        public void Update(DateTime nowUTC)
        {
            if (nowUTC >= nextDisplayCheckUTC)
            {
                nextDisplayCheckUTC = nowUTC.AddSeconds(1d);
                CheckDisplay(nowUTC);
            }

            var profile = profileProvider();
            if (profile.Backend == UpscaleBackend.AmdFSR)
            {
                SuspendReflexIfNeeded();
                EnsureAntiLag(nowUTC, in profile);
                return;
            }

            if (profile.Backend == UpscaleBackend.IntelXeSS)
            {
                SuspendReflexIfNeeded();
                SuspendAntiLagIfNeeded();
                UpdateGenericPacing(in profile);
                return;
            }

            SuspendAntiLagIfNeeded();
            EnsureReflex(nowUTC, in profile);

            if (nowUTC >= nextStatusPollUTC)
            {
                nextStatusPollUTC = nowUTC.AddSeconds(2d);
                PollReflexSleepStatus(nowUTC);
            }
        }

        private void SuspendReflexIfNeeded()
        {
            if (!reflexLive && reflexApplied is not { LowLatency: true } and not { IntervalUS: > 0U })
            {
                return;
            }

            reflexLive = false;
            if (reflex is { } session)
            {
                _             = session.SetSleepMode(false, false, 0U);
                reflexApplied = (false, false, 0U);
            }
        }

        private void SuspendAntiLagIfNeeded()
        {
            if (!antiLagLive)
            {
                return;
            }

            antiLagLive = false;
            antiLag2?.ResetToDisabled();
        }

        private void UpdateGenericPacing(in EffectiveProfile profile)
        {
            if (IsYieldingToBackground())
            {
                refreshLockRefreshes = 0;
                RefreshLockActive    = false;
                return;
            }

            var renderedCap = GetCurrentCap().Rendered;
            var lockRefreshes = ComputeRefreshLockFactor(profile, renderedCap);
            refreshLockRefreshes = lockRefreshes;
            RefreshLockActive    = lockRefreshes > 0;
        }

        private void EnsureAntiLag
        (
            DateTime            nowUTC,
            in EffectiveProfile profile
        )
        {
            var renderedCap = FrameGenPacingActive ? 0f : GetCurrentCap().Rendered;
            var shouldUseDriver = profile.AntiLag2 && AmdAntiLag2Session.IsDriverEntryPresent();
            if (shouldUseDriver &&
                antiLag2 is null &&
                antiLagInitAttempts < MAX_ANTILAG_INIT_ATTEMPTS &&
                nowUTC >= nextAntiLagInitUTC)
            {
                nextAntiLagInitUTC = nowUTC.AddSeconds(REFLEX_INIT_RETRY_SECONDS);
                antiLagInitAttempts++;
                antiLag2 = AmdAntiLag2Session.TryCreate(out var antiLagError);
                if (antiLag2 is null)
                {
                    DalamudServices.PluginLog.Debug(
                        $"[FrameOptimization] AMD Radeon Anti-Lag 2 unavailable (attempt {antiLagInitAttempts}/{MAX_ANTILAG_INIT_ATTEMPTS}): {antiLagError}");
                }
            }

            var yieldingToBackground = IsYieldingToBackground();
            if (yieldingToBackground)
            {
                antiLag2?.ResetToDisabled();
                antiLagLive          = false;
                refreshLockRefreshes = 0;
                RefreshLockActive    = false;
                return;
            }

            var lockRefreshes = ComputeRefreshLockFactor(profile, renderedCap);
            refreshLockRefreshes = lockRefreshes;
            RefreshLockActive    = lockRefreshes > 0;
            antiLagLive          = antiLag2 is not null && (profile.AntiLag2 || renderedCap > 0f);
            if (!antiLagLive)
            {
                antiLag2?.ResetToDisabled();
            }
        }

        private void EnsureReflex
        (
            DateTime            nowUTC,
            in EffectiveProfile profile
        )
        {
            // 帧生成激活时由渲染线程 PresentWithFrameGen 统一节拍；取消主线程 IntervalUS 避免双限帧相位错位。
            var renderedCap = FrameGenPacingActive ? 0f : GetCurrentCap().Rendered;
            var shouldRun = profile.Reflex != ReflexMode.Off || renderedCap > 0f;

            if (shouldRun && reflex is null && reflexInitAttempts < MAX_REFLEX_INIT_ATTEMPTS && nowUTC >= nextReflexInitUTC)
            {
                nextReflexInitUTC = nowUTC.AddSeconds(REFLEX_INIT_RETRY_SECONDS);
                var device = Device.Instance();
                var forwarder = device != null ? (nint)device->D3D11Forwarder : nint.Zero;
                if (forwarder != nint.Zero)
                {
                    reflexInitAttempts++;
                    var d3d11Device = nint.Zero;
                    if (Marshal.QueryInterface(forwarder, in IIDD3D11Device, out d3d11Device) != 0)
                    {
                        d3d11Device = nint.Zero;
                    }

                    reflex = NvReflexSession.TryCreate(d3d11Device, out var reflexError);
                    if (reflex is null)
                    {
                        if (d3d11Device != nint.Zero)
                        {
                            Marshal.Release(d3d11Device);
                        }

                        DalamudServices.PluginLog.Debug(
                            $"[FrameOptimization] NVIDIA Reflex unavailable (attempt {reflexInitAttempts}/{MAX_REFLEX_INIT_ATTEMPTS}): {reflexError}");
                    }
                }
            }

            if (reflex is null)
            {
                RefreshLockActive    = false;
                refreshLockRefreshes = 0;
                return;
            }

            // 切到后台或由后台省电接管时主动释放 Reflex 低延迟与 Boost 锁频，避免 GPU 停在高频耗电；回到前台立即恢复。
            var yieldingToBackground = IsYieldingToBackground();
            var lockRefreshes = yieldingToBackground ? 0 : ComputeRefreshLockFactor(profile, renderedCap);
            var activeShouldRun = shouldRun && !yieldingToBackground;
            var desired = ResolveDesiredReflexSleepMode(
                profile.Reflex,
                renderedCap,
                DriverIntervalScale,
                lockRefreshes > 0 ? LOCK_REFLEX_SHARE : 1.0,
                yieldingToBackground,
                reflexApplied);

            if ((!reflexApplied.HasValue || reflexApplied.Value != desired) && nowUTC >= nextReflexSleepRetryUTC)
            {
                var status = reflex.SetSleepMode(desired.LowLatency, desired.Boost, desired.IntervalUS);
                if (status == 0)
                {
                    reflexApplied      = desired;
                    reflexAppliedAtUTC = nowUTC;
                    reflexLive         = activeShouldRun;
                }
                else
                {
                    reflexApplied           = null;
                    reflexLive              = false;
                    nextReflexSleepRetryUTC = nowUTC.AddSeconds(REFLEX_SLEEP_RETRY_SECONDS);
                    DalamudServices.PluginLog.Debug(
                        $"[FrameOptimization] Reflex SetSleepMode failed with status {status} (lowLatency={desired.LowLatency}, boost={desired.Boost}, intervalUS={desired.IntervalUS}).");
                }
            }
            else if (reflexApplied.HasValue && reflexApplied.Value == desired)
            {
                reflexLive = activeShouldRun;
            }

            refreshLockRefreshes = lockRefreshes;
            RefreshLockActive    = lockRefreshes > 0 && reflexLive;
        }

        private static bool IsYieldingToBackground() =>
            BackgroundPowerSaver.IsGameInBackground() || BackgroundPowerSaver.IsControllingBackgroundFPS;

        private void PollReflexSleepStatus(DateTime nowUTC)
        {
            var session = reflex;
            if (session is null || !reflexLive || BackgroundPowerSaver.IsGameInBackground())
            {
                return;
            }

            var status = session.GetSleepStatus();
            if (status.Result != 0)
            {
                return;
            }

            driverFGMultiplier = status.FGMultiplier;
            if (!smoothMotionLoaded && (status.FGMultiplier <= 1 || frameGenProvider() is { UsingNvidiaDLSSG: true }))
            {
                driverIntervalScale = 1;
                return;
            }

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

            activeVendorID = device->VendorId;
            var hwnd = (nint)device->hWnd;
            limitMode  = device->FrameRateLimitPresetPresent;
            fullscreen = nativeLayout.DeviceFullscreenOffset is { } fullscreenOffset &&
                *((byte*)device + fullscreenOffset) != 0;

            var gameHz = device->FrameRate;
            originalGameHz ??= gameHz;

            if (hwnd != nint.Zero)
            {
                var (deviceName, hz) = DescribeMonitor(MonitorFromWindow(hwnd, MONITOR_DEFAULT_TO_NEAREST));
                windowDeviceName = deviceName;
                windowHz         = hz;
            }

            var targetHz = (int)(windowHz == 59U ? 60U : windowHz);
            if (targetHz is >= 24 and <= 1000 && gameHz != targetHz)
            {
                device->FrameRate = targetHz;
                wroteRefreshRate  = true;
            }

            smoothMotionLoaded = GetModuleHandleW(SMOOTH_MOTION_DLL) != nint.Zero;

            ScheduleBackgroundDriverPolls(nowUTC);
            vrrForGame = DecideVRR();
        }

        private void ScheduleBackgroundDriverPolls(DateTime nowUTC)
        {
            if (activation.IsStopping)
            {
                return;
            }

            var isNvidiaDevice = activeVendorID == NVIDIA_VENDOR_ID;
            if (isNvidiaDevice && nowUTC >= nextProfileReadUTC && (profileTask is null || profileTask.IsCompleted))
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
                if (isNvidiaDevice)
                {
                    try
                    {
                        liveVRR = NvDriverInspector.GetVRR(devName);
                    }
                    catch
                    {
                        liveVRR = null;
                    }
                }
                else
                {
                    try
                    {
                        nonNvidiaVRR = AmdDriverInspector.GetFreeSyncOrWindowsVRR(devName, queryAmdDriver: activeVendorID == AMD_VENDOR_ID);
                    }
                    catch
                    {
                        nonNvidiaVRR = null;
                    }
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
            if (activeVendorID != NVIDIA_VENDOR_ID)
            {
                return nonNvidiaVRR ?? vrrForGame;
            }

            var profile = driverProfile;
            if (profile is not null)
            {
                if (profile.Status == 0)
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
                }

                if (profile.GlobalRequested.Found && profile.GlobalRequested.Value == 0U &&
                    (!profile.AppRequested.Found || profile.AppRequested.Value == 0U))
                {
                    return false;
                }

                var mode = profile.Status == 0 && profile.AppMode.Found
                    ? profile.AppMode.Value
                    : profile.GlobalMode.Found ? profile.GlobalMode.Value : uint.MaxValue;
                if (mode == 0U || mode == 1U && !fullscreen)
                {
                    return false;
                }

                if (mode is 1U or 2U)
                {
                    return true;
                }
            }

            if (!BackgroundPowerSaver.IsGameInBackground() && liveVRR is { Status: 0 } vrr)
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
                dwmRefreshHz = (double)timing.RateRefreshNum / timing.RateRefreshDen;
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
            if (frameGenProvider() is { IsEnabledForPresent: true } ||
                !profile.RefreshLock || vrrForGame != false || fullscreen || renderedCap <= 0f || limitMode != 0U)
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
            var refreshes = refreshLockRefreshes;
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

            var useSmoothDelay = smoothMotionLoaded && profileProvider().Backend == UpscaleBackend.NvidiaDLSS;
            var measured = (Math.Atan2(sinSum, cosSum) / (Math.PI * 2.0) * periodTicks + periodTicks) % periodTicks;
            var periodMS = periodTicks * 1000.0 / Stopwatch.Frequency;
            var targetMS = (periodMS - DROP_ZONE_MS) / 2.0 -
                (useSmoothDelay ? SMOOTH_MOTION_PRESENT_DELAY_MS : PLAIN_PRESENT_DELAY_MS);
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

        public void RefreshPresentMetrics()
        {
            int count;
            lock (phaseGate)
            {
                count = presentSampleCount;
                if (count > 0)
                {
                    presentIntervals.AsSpan(0, count).CopyTo(sortScratch);
                }

                presentSampleCount = 0;
            }

            if (count < 4)
            {
                FrameTimeP50MS = 0f;
                FrameTimeP99MS = 0f;
                return;
            }

            var span = sortScratch.AsSpan(0, count);
            span.Sort();
            FrameTimeP50MS = span[Math.Clamp(count / 2, 0, count - 1)];
            FrameTimeP99MS = span[Math.Clamp((int)(count * 0.99), 0, count - 1)];
        }

        private void RecordPresentSampleAndPhase
        (
            long beforeQPC,
            long afterQPC
        )
        {
            var anchor = vblankAnchor;
            var freq = (double)Stopwatch.Frequency;
            var hasPhase = anchor is not null && !fullscreen;
            var angle = hasPhase
                ? Wrap(afterQPC - anchor!.QPC, anchor.PeriodTicks) / anchor.PeriodTicks * 2.0 * Math.PI
                : 0.0;

            lock (phaseGate)
            {
                if (lastPresentQPC != 0L && beforeQPC > lastPresentQPC)
                {
                    var dtMS = (float)((beforeQPC - lastPresentQPC) * 1000.0 / freq);
                    if (dtMS is > 0.2f and < 1000f && presentSampleCount < MAX_PRESENT_SAMPLES)
                    {
                        presentIntervals[presentSampleCount++] = dtMS;
                    }
                }

                lastPresentQPC = beforeQPC;

                if (hasPhase)
                {
                    phaseSin += Math.Sin(angle);
                    phaseCos += Math.Cos(angle);
                    phaseCount++;
                }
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
            var beforeQPC = Stopwatch.GetTimestamp();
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
                }
            }

            var device = Device.Instance();
            var isGameSwapChain = device != null && swapChain == device->SwapChain;
            var fg = isGameSwapChain ? frameGenProvider() : null;
            if (fg is { IsEnabledForPresent: true })
            {
                PresentWithFrameGen(device, swapChain, fg, beforeQPC, session, frameID);
            }
            else
            {
                fg?.DiscardRegenerated();
                ResetFGHeadroom();
                if (session is not null && frameID != 0UL)
                {
                    session.Marker(frameID, NvReflexSession.MARKER_PRESENT_START);
                }

                presentHook!.Original(swapChain);
                var afterQPC = Stopwatch.GetTimestamp();
                if (session is not null && frameID != 0UL)
                {
                    session.Marker(frameID, NvReflexSession.MARKER_PRESENT_END);
                }

                RecordPresentSampleAndPhase(beforeQPC, afterQPC);
            }

            presentThreadID = Environment.CurrentManagedThreadId;
        }

        internal static (long TargetQPC, long OverrunTicks) ComputeFGFirstPresentTarget
        (
            long beforeQPC,
            long lastRealPresentStartQPC,
            long stepTicks
        )
        {
            if (stepTicks <= 0L ||
                lastRealPresentStartQPC == 0L ||
                beforeQPC < lastRealPresentStartQPC ||
                beforeQPC - lastRealPresentStartQPC > stepTicks * 6L)
            {
                return (beforeQPC, 0L);
            }

            var desired = lastRealPresentStartQPC + stepTicks;
            return beforeQPC < desired
                ? (desired, 0L)
                : (beforeQPC, beforeQPC - desired);
        }

        internal static bool IsFGFrameLate
        (
            long overrunTicks,
            long stepTicks,
            long frequency
        )
        {
            if (overrunTicks <= 0L)
            {
                return false;
            }

            var tolerance = Math.Max(frequency / 1000L, stepTicks / 3L);
            return overrunTicks > tolerance;
        }

        private void PresentWithFrameGen
        (
            Device*            device,
            SwapChain*         swapChain,
            FrameGenController fg,
            long               beforeQPC,
            NvReflexSession?   session,
            ulong              frameID
        )
        {
            var shownCap = GetCurrentCap().Shown;
            if (shownCap <= 0f)
            {
                shownCap = RefreshHz >= 30.0 ? (float)RefreshHz : 60f;
            }

            var stepTicks = (long)Math.Round(Stopwatch.Frequency / Math.Clamp((double)shownCap, 40.0, 1000.0));
            var (firstTarget, overrunTicks) = ComputeFGFirstPresentTarget(beforeQPC, lastFGRealPresentStartQPC, stepTicks);
            TrackFGHeadroom(IsFGFrameLate(overrunTicks, stepTicks, Stopwatch.Frequency));

            var savedPreset = device->FrameRateLimitPresetPresent;
            var savedCap = device->FrameRateLimitPresent;
            device->FrameRateLimitPresent       = 0;
            device->FrameRateLimitPresetPresent = fullscreen && vrrForGame == false ? 1U : 0U;

            try
            {
                var context = (ID3D11DeviceContext*)device->D3D11DeviceContext;
                var backBuffer = swapChain->BackBuffer != null ? (ID3D11Texture2D*)swapChain->BackBuffer->D3D11Texture2D : null;
                if (context == null || backBuffer == null)
                {
                    fg.DiscardRegenerated();
                    lastFGRealPresentStartQPC = 0L;
                    if (session is not null && frameID != 0UL)
                    {
                        session.Marker(frameID, NvReflexSession.MARKER_PRESENT_START);
                    }

                    presentHook!.Original(swapChain);
                    var fallbackAfter = Stopwatch.GetTimestamp();
                    if (session is not null && frameID != 0UL)
                    {
                        session.Marker(frameID, NvReflexSession.MARKER_PRESENT_END);
                    }

                    RecordPresentSampleAndPhase(beforeQPC, fallbackAfter);
                    return;
                }

                var genCount = fg.TakeReadyCount();
                if (genCount <= 0)
                {
                    lastFGRealPresentStartQPC = 0L;
                    if (session is not null && frameID != 0UL)
                    {
                        session.Marker(frameID, NvReflexSession.MARKER_PRESENT_START);
                    }

                    presentHook!.Original(swapChain);
                    var singleAfter = Stopwatch.GetTimestamp();
                    if (session is not null && frameID != 0UL)
                    {
                        session.Marker(frameID, NvReflexSession.MARKER_PRESENT_END);
                    }

                    RecordPresentSampleAndPhase(beforeQPC, singleAfter);
                    return;
                }

                EnsureFGHeldBackBuffer(context, backBuffer);
                context->CopyResource((ID3D11Resource*)fgHeldBackBuffer, (ID3D11Resource*)backBuffer);

                var baseQPC = beforeQPC;
                var presentedGenerated = 0;
                for (var index = 0; index < genCount; index++)
                {
                    if (!fg.CopyRegeneratedAt(swapChain, index))
                    {
                        break;
                    }

                    long presentStart;
                    if (presentedGenerated == 0)
                    {
                        if (firstTarget > Stopwatch.GetTimestamp())
                        {
                            WaitUntilQPC(firstTarget);
                        }

                        baseQPC      = Stopwatch.GetTimestamp();
                        presentStart = baseQPC;
                    }
                    else
                    {
                        var target = baseQPC + stepTicks * presentedGenerated;
                        if (target > Stopwatch.GetTimestamp())
                        {
                            WaitUntilQPC(target);
                        }

                        presentStart = Stopwatch.GetTimestamp();
                    }

                    presentHook!.Original(swapChain);
                    RecordPresentSampleAndPhase(presentStart, Stopwatch.GetTimestamp());
                    presentedGenerated++;
                }

                context->CopyResource((ID3D11Resource*)backBuffer, (ID3D11Resource*)fgHeldBackBuffer);
                if (presentedGenerated > 0)
                {
                    var realTarget = baseQPC + stepTicks * presentedGenerated;
                    if (realTarget > Stopwatch.GetTimestamp())
                    {
                        WaitUntilQPC(realTarget);
                    }
                }

                var beforeReal = presentedGenerated > 0 ? Stopwatch.GetTimestamp() : beforeQPC;
                if (session is not null && frameID != 0UL)
                {
                    session.Marker(frameID, NvReflexSession.MARKER_PRESENT_START);
                }

                presentHook!.Original(swapChain);
                var afterReal = Stopwatch.GetTimestamp();
                if (session is not null && frameID != 0UL)
                {
                    session.Marker(frameID, NvReflexSession.MARKER_PRESENT_END);
                }

                lastFGRealPresentStartQPC = beforeReal;
                RecordPresentSampleAndPhase(beforeReal, afterReal);
            }
            finally
            {
                device->FrameRateLimitPresetPresent = savedPreset;
                device->FrameRateLimitPresent       = savedCap;
            }
        }

        private void EnsureFGHeldBackBuffer
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     backBuffer
        )
        {
            var desc = FSRD3D11.GetDesc(backBuffer);
            if (fgHeldBackBuffer != null)
            {
                var heldDesc = FSRD3D11.GetDesc(fgHeldBackBuffer);
                if (heldDesc.Width == desc.Width && heldDesc.Height == desc.Height && heldDesc.Format == desc.Format)
                {
                    return;
                }

                FSRD3D11.Release(fgHeldBackBuffer);
                fgHeldBackBuffer = null;
            }

            ID3D11Device* dev = null;
            context->GetDevice(&dev);
            if (dev == null)
            {
                throw new InvalidOperationException("ID3D11DeviceContext::GetDevice returned null.");
            }

            try
            {
                fgHeldBackBuffer = FSRD3D11.CreateTexture(dev, desc.Width, desc.Height, desc.Format, 1U, 0U);
            }
            finally
            {
                dev->Release();
            }
        }

        private void TrackFGHeadroom(bool missed)
        {
            if (fgLateWindow[fgLateIndex])
            {
                fgLateCount--;
            }

            fgLateWindow[fgLateIndex] = missed;
            if (missed)
            {
                fgLateCount++;
            }

            fgLateIndex = (fgLateIndex + 1) % fgLateWindow.Length;
            if (FrameGenKeepingUp && fgLateCount > fgLateWindow.Length / 10)
            {
                FrameGenKeepingUp = false;
            }
            else if (!FrameGenKeepingUp && fgLateCount <= fgLateWindow.Length / 30)
            {
                FrameGenKeepingUp = true;
            }
        }

        private void ResetFGHeadroom()
        {
            lastFGRealPresentStartQPC = 0L;
            if (fgLateCount == 0 && FrameGenKeepingUp)
            {
                return;
            }

            Array.Clear(fgLateWindow);
            fgLateCount       = 0;
            fgLateIndex       = 0;
            FrameGenKeepingUp = true;
        }

        public void Dispose()
        {
            reflexLive           = false;
            antiLagLive          = false;
            RefreshLockActive    = false;
            refreshLockRefreshes = 0;

            presentHook?.Disable();
            presentHook?.Dispose();
            presentHook = null;

            FSRD3D11.Release(fgHeldBackBuffer);
            fgHeldBackBuffer = null;

            lockTimer?.Dispose();
            lockTimer = null;

            antiLag2?.Dispose();
            antiLag2 = null;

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

        private static double Wrap
        (
            double value,
            double period
        ) => (value % period + period) % period;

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
