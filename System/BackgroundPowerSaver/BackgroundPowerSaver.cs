using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.Interop;
using Microsoft.Win32.SafeHandles;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.UI.Theme;
using TreeTools.UI;
using ClientFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;
using KernelContext = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Context;
using KernelTexture = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class BackgroundPowerSaver(BackgroundPowerSaver.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "BackgroundPowerSaverTitle",
            ["Description"] = "BackgroundPowerSaverDescription",
            ["Feature.BackgroundPowerSaver.ModeSection"] = "Feature.BackgroundPowerSaver.ModeSection",
            ["Feature.BackgroundPowerSaver.Mode.Disable3DRender"] = "Feature.BackgroundPowerSaver.Mode.Disable3DRender",
            ["Feature.BackgroundPowerSaver.Mode.Disable3DRender.Help"] = "Feature.BackgroundPowerSaver.Mode.Disable3DRender.Help",
            ["Feature.BackgroundPowerSaver.Mode.FrameLimitOnly"] = "Feature.BackgroundPowerSaver.Mode.FrameLimitOnly",
            ["Feature.BackgroundPowerSaver.Mode.FrameLimitOnly.Help"] = "Feature.BackgroundPowerSaver.Mode.FrameLimitOnly.Help",
            ["Feature.BackgroundPowerSaver.ForegroundTargetFPS"] = "Feature.BackgroundPowerSaver.ForegroundTargetFPS",
            ["Feature.BackgroundPowerSaver.ForegroundTargetFPS.Help"] = "Feature.BackgroundPowerSaver.ForegroundTargetFPS.Help",
            ["Feature.BackgroundPowerSaver.ForegroundTargetFPS.UnlimitedLeft"] = "Feature.BackgroundPowerSaver.ForegroundTargetFPS.UnlimitedLeft",
            ["Feature.BackgroundPowerSaver.ForegroundTargetFPS.UnlimitedRight"] = "Feature.BackgroundPowerSaver.ForegroundTargetFPS.UnlimitedRight",
            ["Feature.BackgroundPowerSaver.TargetFPS"] = "Feature.BackgroundPowerSaver.TargetFPS",
            ["Feature.BackgroundPowerSaver.TargetFPS.Help"] = "Feature.BackgroundPowerSaver.TargetFPS.Help",
            ["Feature.BackgroundPowerSaver.BackgroundDelay"] = "Feature.BackgroundPowerSaver.BackgroundDelay",
            ["Feature.BackgroundPowerSaver.BackgroundDelay.Help"] = "Feature.BackgroundPowerSaver.BackgroundDelay.Help",
            ["Feature.BackgroundPowerSaver.BackgroundDelay.Immediate"] = "Feature.BackgroundPowerSaver.BackgroundDelay.Immediate",
            ["Feature.BackgroundPowerSaver.PauseDuringLoading"] = "Feature.BackgroundPowerSaver.PauseDuringLoading",
            ["Feature.BackgroundPowerSaver.PauseDuringLoading.Help"] = "Feature.BackgroundPowerSaver.PauseDuringLoading.Help",
            ["Feature.BackgroundPowerSaver.ClearExpiredEffectsOnResume"] = "Feature.BackgroundPowerSaver.ClearExpiredEffectsOnResume",
            ["Feature.BackgroundPowerSaver.ClearExpiredEffectsOnResume.Help"] = "Feature.BackgroundPowerSaver.ClearExpiredEffectsOnResume.Help",
            ["Feature.BackgroundPowerSaver.ShowBlackScreenNotice"] = "Feature.BackgroundPowerSaver.ShowBlackScreenNotice",
            ["Feature.BackgroundPowerSaver.ShowBlackScreenNotice.Help"] = "Feature.BackgroundPowerSaver.ShowBlackScreenNotice.Help",
            ["Feature.BackgroundPowerSaver.ShowDtrBar"] = "Feature.BackgroundPowerSaver.ShowDtrBar",
            ["Feature.BackgroundPowerSaver.ShowDtrBar.Help"] = "Feature.BackgroundPowerSaver.ShowDtrBar.Help",
            ["Feature.BackgroundPowerSaver.DtrTooltip"] = "Feature.BackgroundPowerSaver.DtrTooltip",
            ["Feature.BackgroundPowerSaver.BannerText"] = "Feature.BackgroundPowerSaver.BannerText",
            ["Feature.BackgroundPowerSaver.NvidiaPreferMaxWarning"] = "Feature.BackgroundPowerSaver.NvidiaPreferMaxWarning",
            ["Feature.BackgroundPowerSaver.NvidiaPowerRestartNotice"] = "Feature.BackgroundPowerSaver.NvidiaPowerRestartNotice",
            ["Feature.BackgroundPowerSaver.LockMicroHud"] = "Feature.BackgroundPowerSaver.LockMicroHud",
            ["Feature.BackgroundPowerSaver.LockMicroHud.Help"] = "Feature.BackgroundPowerSaver.LockMicroHud.Help",
            ["Feature.BackgroundPowerSaver.Telemetry.PopupTitle"] = "Feature.BackgroundPowerSaver.Telemetry.PopupTitle",
            ["Feature.BackgroundPowerSaver.Telemetry.NativeAndFrameGen"] = "Feature.BackgroundPowerSaver.Telemetry.NativeAndFrameGen",
            ["Feature.BackgroundPowerSaver.Telemetry.NativeFPS"] = "Feature.BackgroundPowerSaver.Telemetry.NativeFPS",
            ["Feature.BackgroundPowerSaver.Telemetry.FrameTime"] = "Feature.BackgroundPowerSaver.Telemetry.FrameTime",
            ["Feature.BackgroundPowerSaver.Telemetry.Lows"] = "Feature.BackgroundPowerSaver.Telemetry.Lows",
            ["Feature.BackgroundPowerSaver.Telemetry.LongestFrame"] = "Feature.BackgroundPowerSaver.Telemetry.LongestFrame",
            ["Feature.BackgroundPowerSaver.Telemetry.UpscalerResolution"] = "Feature.BackgroundPowerSaver.Telemetry.UpscalerResolution",
            ["Feature.BackgroundPowerSaver.Telemetry.NativeResolution"] = "Feature.BackgroundPowerSaver.Telemetry.NativeResolution",
            ["Feature.BackgroundPowerSaver.Telemetry.LatencyAndSync"] = "Feature.BackgroundPowerSaver.Telemetry.LatencyAndSync",
            ["Feature.BackgroundPowerSaver.Telemetry.Gpu3D"] = "Feature.BackgroundPowerSaver.Telemetry.Gpu3D",
            ["Feature.BackgroundPowerSaver.Telemetry.Gpu3DAndTemp"] = "Feature.BackgroundPowerSaver.Telemetry.Gpu3DAndTemp",
            ["Feature.BackgroundPowerSaver.Telemetry.CpuAndThread"] = "Feature.BackgroundPowerSaver.Telemetry.CpuAndThread",
            ["Feature.BackgroundPowerSaver.Telemetry.Ram"] = "Feature.BackgroundPowerSaver.Telemetry.Ram",
            ["Feature.BackgroundPowerSaver.Telemetry.VramBudget"] = "Feature.BackgroundPowerSaver.Telemetry.VramBudget",
            ["Feature.BackgroundPowerSaver.Telemetry.SharedVram"] = "Feature.BackgroundPowerSaver.Telemetry.SharedVram",
            ["Feature.BackgroundPowerSaver.Telemetry.NativeTag"] = "Feature.BackgroundPowerSaver.Telemetry.NativeTag",
            ["Feature.BackgroundPowerSaver.Telemetry.FrameGenTag"] = "Feature.BackgroundPowerSaver.Telemetry.FrameGenTag",
            ["Feature.BackgroundPowerSaver.Telemetry.ThreadTag"] = "Feature.BackgroundPowerSaver.Telemetry.ThreadTag",
            ["Feature.BackgroundPowerSaver.Telemetry.PcTotal"] = "Feature.BackgroundPowerSaver.Telemetry.PcTotal",
            ["Feature.BackgroundPowerSaver.Telemetry.CapFormat"] = "Feature.BackgroundPowerSaver.Telemetry.CapFormat",
            ["Feature.BackgroundPowerSaver.Telemetry.CapUnlimited"] = "Feature.BackgroundPowerSaver.Telemetry.CapUnlimited",
            ["Feature.BackgroundPowerSaver.Telemetry.LatencyOff"] = "Feature.BackgroundPowerSaver.Telemetry.LatencyOff",
            ["Feature.BackgroundPowerSaver.Telemetry.LatencyAntiLag"] = "Feature.BackgroundPowerSaver.Telemetry.LatencyAntiLag",
            ["Feature.BackgroundPowerSaver.Telemetry.LatencyGeneric"] = "Feature.BackgroundPowerSaver.Telemetry.LatencyGeneric",
            ["Feature.BackgroundPowerSaver.Telemetry.SyncRefreshLock"] = "Feature.BackgroundPowerSaver.Telemetry.SyncRefreshLock"
        });

    internal enum NvidiaPowerWarningKind
    {
        None,
        PreferMaxPerformance,
        RestartRequired
    }

    private static readonly uint   CurrentProcessID = (uint)Environment.ProcessId;
    private static readonly string CurrentEXEName   = Path.GetFileName(Process.GetCurrentProcess().MainModule?.FileName) ?? "ffxiv_dx11.exe";

    internal static volatile bool IsControllingBackgroundFPS;
    private static volatile int   activeForegroundTargetFPS;

    internal static int ActiveForegroundTargetFPS => activeForegroundTargetFPS;

    private static volatile bool seenPreferMaxPowerInProcess;

    private readonly Stopwatch frameTimer = new();
    private TelemetrySampler?  telemetry;
    private SafeWaitHandle?    frameWaitHandle;

    private HashSet<uint>? renderDisableRequests;
    private uint[]?        renderDisableProcessingFrame;
    private uint           renderDisableToken;
    private bool           hasRenderDisableRequest;
    private bool           sharedRenderDataAcquired;

    private Hook<Manager.Delegates.Render>? RenderManagerRenderHook;

    private Task<FrameOptimization.NvDriverInspector.DriverProfile?>? nvidiaPowerTask;
    private NvidiaPowerWarningKind                                    nvidiaPowerWarning;
    private DateTime                                                  nextNvidiaPowerCheckUTC = DateTime.MinValue;

    private bool  isLoadingPaused;
    private bool  is3DRenderSuppressed;
    private long? backgroundEnteredTick;
    private int   cachedMonitorRefreshHz = DEFAULT_MONITOR_REFRESH_HZ;
    private long  nextRefreshRateCheckTick;
    private (bool ToneAdjustActive, nint BackBuffer, nint ToneAdjustSource) lastToneSyncState;

    protected override void OnStart(FeatureLifetime activation)
    {
        config.TargetFPS              = ClampTargetFPS(config.TargetFPS);
        config.BackgroundDelaySeconds = ClampBackgroundDelaySeconds(config.BackgroundDelaySeconds);
        backgroundEnteredTick         = null;
        nextRefreshRateCheckTick      = 0L;
        lastToneSyncState             = default;
        ResetResumeEffectCleanupState();
        activeForegroundTargetFPS = config.ResolveEffectiveForegroundFPS(GetMonitorRefreshHz());

        activation.OnStopping(() => activeForegroundTargetFPS = 0);
        activation.OnStopping(() => DalamudServices.PluginInterface.UiBuilder.Draw -= OnDraw);
        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));

        try
        {
            frameWaitHandle = Win32Interop.CreateWaitableTimerExW(
                nint.Zero,
                nint.Zero,
                Win32Interop.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                TIMER_MODIFY_STATE | SYNCHRONIZE);
            if (frameWaitHandle.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            telemetry = new();
            AcquireSharedRenderData();
            InitializeDtrEntry();

            if (!FrameworkManager.Instance().Reg(OnUpdate))
            {
                throw new InvalidOperationException("Background power saver update registration failed.");
            }

            if (Manager.MemberFunctionPointers.Render != null &&
                KernelContext.MemberFunctionPointers.SetRenderTargets != null &&
                KernelContext.MemberFunctionPointers.AllocateCommand != null &&
                KernelContext.MemberFunctionPointers.PushBackCommand != null)
            {
                var renderHook = DalamudServices.Hook.HookFromAddress<Manager.Delegates.Render>(
                    (nint)Manager.MemberFunctionPointers.Render,
                    RenderManagerRenderDetour);
                activation.Add(renderHook);
                activation.OnStopping(renderHook.Disable);
                RenderManagerRenderHook = renderHook;
                renderHook.Enable();
            }

            DalamudServices.PluginInterface.UiBuilder.Draw += OnDraw;
            frameTimer.Restart();
            RefreshNvidiaPowerStatus();
        }
        catch
        {
            DisposeDtrEntry();
            telemetry?.Dispose();
            telemetry = null;
            Release3DRenderSuppression();
            ReleaseSharedRenderData();
            RenderManagerRenderHook = null;
            lastToneSyncState       = default;
            ResetResumeEffectCleanupState();
            frameWaitHandle?.Dispose();
            frameWaitHandle            = null;
            backgroundEnteredTick      = null;
            IsControllingBackgroundFPS = false;
            activeForegroundTargetFPS  = 0;
            throw;
        }
    }

    protected override void OnStop()
    {
        IsControllingBackgroundFPS = false;
        activeForegroundTargetFPS  = 0;
        isLoadingPaused            = false;
        backgroundEnteredTick      = null;
        RenderManagerRenderHook    = null;
        lastToneSyncState          = default;
        ResetResumeEffectCleanupState();

        DisposeDtrEntry();
        telemetry?.Dispose();
        telemetry = null;
        Release3DRenderSuppression();
        ReleaseSharedRenderData();

        frameWaitHandle?.Dispose();
        frameWaitHandle = null;
        frameTimer.Reset();
    }

    public override bool HasSettings => true;

    public override bool ResetSettings()
    {
        config.ResetToDefaults();
        backgroundEnteredTick = null;
        if (config.Mode != PowerSaveMode.Disable3DRender)
        {
            Release3DRenderSuppression();
        }

        SyncActiveForegroundTargetFPS();
        SyncDtrEntry(force: true);
        return true;
    }

    private void OnDraw()
    {
        DrawBlackScreenNotice();
        DrawMicroHud();
        DrawDtrPopup();
    }

    private bool ApplyMode(PowerSaveMode mode)
    {
        if (config.Mode == mode)
        {
            return false;
        }

        config.Mode = mode;
        if (mode != PowerSaveMode.Disable3DRender)
        {
            Release3DRenderSuppression();
        }

        SyncDtrTooltip();
        return true;
    }

    private void ApplyTargetFPS(int targetFPS)
    {
        var clamped = ClampTargetFPS(targetFPS);
        if (config.TargetFPS == clamped)
        {
            return;
        }

        config.TargetFPS = clamped;
        SyncDtrTooltip();
    }

    private void ApplyForegroundTargetFPS
    (
        int sliderValue,
        int maxRefreshHz
    )
    {
        config.ForegroundTargetFPS = NormalizeForegroundSetting(sliderValue, maxRefreshHz);
        SyncActiveForegroundTargetFPS(maxRefreshHz);
    }

    private void SyncActiveForegroundTargetFPS(int? refreshHz = null)
    {
        activeForegroundTargetFPS = IsEnabled && !Activation.IsStopping
            ? config.ResolveEffectiveForegroundFPS(refreshHz ?? GetMonitorRefreshHz())
            : 0;
    }

    private string FormatForegroundFPSSliderText
    (
        int sliderValue,
        int maxRefreshHz
    )
    {
        if (sliderValue <= FOREGROUND_SLIDER_UNLIMITED_LEFT)
        {
            return Text("ForegroundTargetFPS.UnlimitedLeft");
        }

        return sliderValue > maxRefreshHz
            ? Text("ForegroundTargetFPS.UnlimitedRight")
            : "%d FPS";
    }

    private bool DrawForegroundTargetFPSSlider
    (
        string sliderID,
        float  sliderWidth
    )
    {
        var maxRefreshHz = GetMonitorRefreshHz();
        var sliderValue = config.ResolveForegroundSliderValue(maxRefreshHz);
        var format = FormatForegroundFPSSliderText(sliderValue, maxRefreshHz);
        if (OmniControls.SliderInt(sliderID, ref sliderValue, FOREGROUND_SLIDER_UNLIMITED_LEFT, maxRefreshHz + 1, format, sliderWidth))
        {
            ApplyForegroundTargetFPS(sliderValue, maxRefreshHz);
        }

        return ImGui.IsItemDeactivatedAfterEdit();
    }

    private bool DrawBackgroundDelaySlider
    (
        string sliderID,
        float  sliderWidth
    )
    {
        var delaySeconds = config.ResolveBackgroundDelaySeconds();
        var format = delaySeconds <= 0
            ? Text("BackgroundDelay.Immediate")
            : OmniNumberFormatter.SecondsFormat("%d");
        if (OmniControls.SliderInt(
                sliderID,
                ref delaySeconds,
                MIN_BACKGROUND_DELAY_SECONDS,
                MAX_BACKGROUND_DELAY_SECONDS,
                format,
                sliderWidth))
        {
            config.BackgroundDelaySeconds = ClampBackgroundDelaySeconds(delaySeconds);
        }

        return ImGui.IsItemDeactivatedAfterEdit();
    }

    private int GetMonitorRefreshHz()
    {
        var now = Environment.TickCount64;
        if (now < nextRefreshRateCheckTick)
        {
            return cachedMonitorRefreshHz;
        }

        nextRefreshRateCheckTick = now + REFRESH_RATE_POLL_INTERVAL_MS;
        var framework = ClientFramework.Instance();
        var hwnd = framework != null && framework->GameWindow != null
            ? framework->GameWindow->WindowHandle
            : nint.Zero;
        if (hwnd == nint.Zero)
        {
            return cachedMonitorRefreshHz;
        }

        var monitor = Win32Interop.MonitorFromWindow(hwnd, Win32Interop.MONITOR_DEFAULT_TO_NEAREST);
        if (monitor == nint.Zero)
        {
            return cachedMonitorRefreshHz;
        }

        var info = new Win32Interop.MonitorInfoEx
        {
            Size = sizeof(Win32Interop.MonitorInfoEx)
        };
        if (!Win32Interop.GetMonitorInfoW(monitor, &info))
        {
            return cachedMonitorRefreshHz;
        }

        var devMode = stackalloc byte[220];
        new Span<byte>(devMode, 220).Clear();
        ((short*)devMode)[34] = 220;
        if (!Win32Interop.EnumDisplaySettingsW(info.DeviceName, Win32Interop.ENUM_CURRENT_SETTINGS, devMode))
        {
            return cachedMonitorRefreshHz;
        }

        var rawHz = ((uint*)devMode)[46];
        if (rawHz > 0U)
        {
            cachedMonitorRefreshHz = NormalizeMonitorRefreshHz(rawHz);
        }

        return cachedMonitorRefreshHz;
    }

    internal static int NormalizeMonitorRefreshHz(uint rawHz)
    {
        // Windows 整数刷新率常把 59.94/119.88/143.86/239.76 Hz 截断为小 1 的值，规整到标称整数档位。
        var normalized = rawHz switch
        {
            59U or 119U or 143U or 239U => (int)(rawHz + 1U),
            _                           => (int)rawHz
        };
        return ClampMonitorRefreshHz(normalized);
    }

    private void OnUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        if (telemetry is { } sampler)
        {
            if (config.ShowDtrBar || config.ShowMicroHud || dtrPopupOpen)
            {
                sampler.RecordFrame(Stopwatch.GetTimestamp());
            }

            if (dtrPopupOpen || config.ShowMicroHud)
            {
                sampler.RefreshIfNeeded(
                    Environment.TickCount64,
                    true,
                    FrameOptimization.ActiveFrameMultiplier,
                    Activation);
            }
        }

        SyncDtrEntry(force: false);

        var inBackground = IsGameInBackground();
        var backgroundActive = false;
        if (inBackground)
        {
            var now = Environment.TickCount64;
            backgroundEnteredTick ??= now;
            backgroundActive = IsBackgroundDelayElapsed(
                backgroundEnteredTick.Value,
                now,
                config.ResolveBackgroundDelaySeconds());
        }
        else
        {
            backgroundEnteredTick = null;
        }

        var foregroundFPS = config.ResolveEffectiveForegroundFPS(GetMonitorRefreshHz());
        activeForegroundTargetFPS = foregroundFPS;

        if (!backgroundActive)
        {
            isLoadingPaused            = false;
            IsControllingBackgroundFPS = false;
            Release3DRenderSuppression();

            // 仅在前台且画面与帧率优化正在接管限帧时让出 CPU 等待，避免双限帧叠加；切后台尚未触发延迟时立即由本模块兜底限帧。
            var handledByFrameOptimization = !inBackground && FrameOptimization.IsControllingForegroundFPS;
            if (foregroundFPS > 0 && !handledByFrameOptimization)
            {
                var nativeTargetFPS = Math.Max(1, foregroundFPS / FrameOptimization.ActiveFrameMultiplier);
                var delayTicks = GetFrameDelayTicks(nativeTargetFPS, frameTimer.ElapsedTicks, Stopwatch.Frequency);
                if (delayTicks > 0L)
                {
                    try
                    {
                        WaitForForegroundFrame(frameWaitHandle!, delayTicks);
                    }
                    catch (Win32Exception)
                    {
                        RequestEnabled(false);
                        throw;
                    }
                }
            }

            frameTimer.Restart();
            return;
        }

        var shouldDisable3DRender = config.Mode == PowerSaveMode.Disable3DRender;
        if (shouldDisable3DRender)
        {
            Apply3DRenderSuppression();
        }
        else
        {
            Release3DRenderSuppression();
        }

        var loading = config.PauseDuringLoading && IsInLoadingTransition();
        isLoadingPaused = loading;

        // 过图期间放宽限帧以缩短加载耗时；若已关闭 3D 渲染仍保留 60 FPS 兜底，防止主循环空转拉高 CPU。
        var effectiveFPS = ResolveEffectiveFPS(
            config.ResolveTargetFPS(),
            loading,
            is3DRenderSuppressed);
        IsControllingBackgroundFPS = effectiveFPS > 0;

        if (effectiveFPS > 0)
        {
            var delayTicks = GetFrameDelayTicks(effectiveFPS, frameTimer.ElapsedTicks, Stopwatch.Frequency);
            if (delayTicks > 0L)
            {
                try
                {
                    WaitForFrame(frameWaitHandle!, delayTicks);
                }
                catch (Win32Exception)
                {
                    IsControllingBackgroundFPS = false;
                    Release3DRenderSuppression();
                    RequestEnabled(false);
                    throw;
                }
            }
        }

        frameTimer.Restart();
    }

    private void DrawBlackScreenNotice()
    {
        if (!IsEnabled || !is3DRenderSuppressed || !config.ShowBlackScreenNotice)
        {
            return;
        }

        using var uiFont = Fonts.GetUIFont().Push();
        using var style = new OmniStyleScope();
        var viewport = ImGui.GetMainViewport();
        var centerX = viewport.WorkPos.X + viewport.WorkSize.X * 0.5f;
        var topY = viewport.WorkPos.Y + OmniTheme.Scale(18f);
        var tokens = OmniTheme.Tokens;

        ImGui.SetNextWindowPos(new Vector2(centerX, topY), ImGuiCond.Always, new Vector2(0.5f, 0f));
        ImGui.SetNextWindowViewport(viewport.ID);

        using var bgColor = ImRaii.PushColor(ImGuiCol.WindowBg, tokens.Background with { W = 0.90f });
        using var borderColor = ImRaii.PushColor(ImGuiCol.Border, tokens.Border);
        using var textColor = ImRaii.PushColor(ImGuiCol.Text, tokens.Text);
        using var borderSize = ImRaii.PushStyle(ImGuiStyleVar.WindowBorderSize, OmniTheme.BorderThickness());
        using var rounding = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, OmniTheme.Scale(tokens.BorderRadius));
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(OmniTheme.Scale(14f), OmniTheme.Scale(8f)));

        const ImGuiWindowFlags BANNER_FLAGS =
            ImGuiWindowFlags.NoDecoration |
            ImGuiWindowFlags.AlwaysAutoResize |
            ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoFocusOnAppearing |
            ImGuiWindowFlags.NoNav |
            ImGuiWindowFlags.NoInputs |
            ImGuiWindowFlags.NoMove;

        try
        {
            if (!ImGui.Begin("##OmniBackgroundPowerSaverBanner", BANNER_FLAGS))
            {
                return;
            }

            var shownFPS = isLoadingPaused ? LOADING_FALLBACK_FPS : config.ResolveTargetFPS();
            ImGui.TextUnformatted(string.Format(Text("BannerText"), shownFPS));
        }
        finally
        {
            ImGui.End();
        }
    }

    internal static int ResolveEffectiveFPS
    (
        int  configuredFPS,
        bool loadingPaused,
        bool is3DRenderDisabled
    )
    {
        var clamped = ClampTargetFPS(configuredFPS);
        if (!loadingPaused)
        {
            return clamped;
        }

        return is3DRenderDisabled ? LOADING_FALLBACK_FPS : 0;
    }

    internal static bool IsBackgroundDelayElapsed
    (
        long enteredTickMs,
        long nowTickMs,
        int  delaySeconds
    )
    {
        var clampedDelay = ClampBackgroundDelaySeconds(delaySeconds);
        if (clampedDelay <= 0)
        {
            return true;
        }

        return nowTickMs - enteredTickMs >= clampedDelay * 1000L;
    }

    internal static long GetFrameDelayTicks
    (
        int  targetFPS,
        long elapsedStopwatchTicks,
        long stopwatchFrequency
    )
    {
        if (targetFPS <= 0 || stopwatchFrequency <= 0L)
        {
            return 0L;
        }

        var targetTicks = TimeSpan.TicksPerSecond / targetFPS;
        var elapsedTicks = elapsedStopwatchTicks <= 0L
            ? 0L
            : (long)((double)elapsedStopwatchTicks * TimeSpan.TicksPerSecond / stopwatchFrequency);
        return Math.Max(0L, targetTicks - elapsedTicks);
    }

    internal static NvidiaPowerWarningKind ResolveNvidiaPowerWarning
    (
        FrameOptimization.NvDriverInspector.DriverProfile? profile,
        bool                                               seenPreferMaxInProcess
    )
    {
        if (IsPreferMaxPerformance(profile))
        {
            return NvidiaPowerWarningKind.PreferMaxPerformance;
        }

        return seenPreferMaxInProcess
            ? NvidiaPowerWarningKind.RestartRequired
            : NvidiaPowerWarningKind.None;
    }

    internal static bool IsPreferMaxPerformance(FrameOptimization.NvDriverInspector.DriverProfile? profile)
    {
        if (profile is null)
        {
            return false;
        }

        // 优先采用 ffxiv_dx11.exe 程序级显式覆盖，其次回落全局设置，最后检查驱动预置基线。
        var app = profile.AppPreferredPState;
        if (profile.Status == 0 && app.InProfile)
        {
            return app.Value == FrameOptimization.NvDriverInspector.PREFERRED_PSTATE_PREFER_MAX;
        }

        var global = profile.GlobalPreferredPState;
        if (global.Found)
        {
            return global.Value == FrameOptimization.NvDriverInspector.PREFERRED_PSTATE_PREFER_MAX;
        }

        return profile.Status == 0 &&
               app.Found &&
               app.Value == FrameOptimization.NvDriverInspector.PREFERRED_PSTATE_PREFER_MAX;
    }

    private void RefreshNvidiaPowerStatus()
    {
        if (nvidiaPowerTask is { IsCompleted: true } completed)
        {
            nvidiaPowerTask = null;
            if (completed.IsCompletedSuccessfully)
            {
                var profile = completed.Result;
                if (IsPreferMaxPerformance(profile))
                {
                    seenPreferMaxPowerInProcess = true;
                }

                nvidiaPowerWarning = ResolveNvidiaPowerWarning(profile, seenPreferMaxPowerInProcess);
            }
        }

        var nowUTC = DateTime.UtcNow;
        if (nvidiaPowerTask is not null || nowUTC < nextNvidiaPowerCheckUTC || IsDisposing)
        {
            return;
        }

        nextNvidiaPowerCheckUTC = nowUTC.AddSeconds(NVIDIA_POWER_CHECK_INTERVAL_SECONDS);
        try
        {
            var task = Task.Run(() =>
            {
                try
                {
                    return FrameOptimization.NvDriverInspector.ReadProfile(CurrentEXEName);
                }
                catch
                {
                    return null;
                }
            });
            nvidiaPowerTask = task;
            InstanceLifetime.Track(task);
        }
        catch (ObjectDisposedException)
        {
            nvidiaPowerTask = null;
        }
    }

    internal static bool IsGameInBackground()
    {
        var framework = ClientFramework.Instance();
        if (framework is null || framework->GameWindow is null || framework->GameWindow->WindowHandle == nint.Zero)
        {
            return false;
        }

        var gameHwnd = framework->GameWindow->WindowHandle;
        if (IsIconic(gameHwnd))
        {
            return true;
        }

        if (!framework->WindowInactive)
        {
            return false;
        }

        // 兼容 Dalamud / ImGui 多视口独立窗体：焦点仍在同进程窗口时不视为后台，避免配置或看副窗时黑屏。
        var foregroundHwnd = GetForegroundWindow();
        if (foregroundHwnd != nint.Zero)
        {
            _ = GetWindowThreadProcessID(foregroundHwnd, out var foregroundPid);
            if (foregroundPid == CurrentProcessID)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsInLoadingTransition() =>
        DalamudServices.Condition[ConditionFlag.BetweenAreas] ||
        DalamudServices.Condition[ConditionFlag.BetweenAreas51];

    private void AcquireSharedRenderData()
    {
        if (sharedRenderDataAcquired)
        {
            return;
        }

        // 与 ECommons RenderDisableManager 共用相同共享数据键，避免与 AutoRetainer 等插件抢写 Is3DRenderingDisabled。
        renderDisableRequests = DalamudServices.PluginInterface.GetOrCreateData<HashSet<uint>>(
            SHARED_RENDER_DISABLE_REQUESTS,
            static () => []);
        renderDisableProcessingFrame = DalamudServices.PluginInterface.GetOrCreateData<uint[]>(
            SHARED_RENDER_DISABLE_FRAMECOUNT,
            static () => [0U]);
        sharedRenderDataAcquired = true;

        var candidate = RENDER_DISABLE_TOKEN_BASE;
        while (candidate == 0U || renderDisableRequests.Contains(candidate))
        {
            candidate++;
        }

        renderDisableToken = candidate;
    }

    private void ReleaseSharedRenderData()
    {
        if (!sharedRenderDataAcquired)
        {
            return;
        }

        sharedRenderDataAcquired     = false;
        renderDisableRequests        = null;
        renderDisableProcessingFrame = null;
        renderDisableToken           = 0U;

        try
        {
            DalamudServices.PluginInterface.RelinquishData(SHARED_RENDER_DISABLE_REQUESTS);
            DalamudServices.PluginInterface.RelinquishData(SHARED_RENDER_DISABLE_FRAMECOUNT);
        }
        catch
        {
            // 宿主卸载时忽略共享数据回收异常。
        }
    }

    private void Apply3DRenderSuppression()
    {
        var manager = Manager.Instance();
        if (manager == null || manager->InitializationFlags != uint.MaxValue)
        {
            is3DRenderSuppressed = false;
            return;
        }

        if (renderDisableRequests is not null && !hasRenderDisableRequest)
        {
            renderDisableRequests.Add(renderDisableToken);
            hasRenderDisableRequest = true;
        }

        if (!manager->Is3DRenderingDisabled)
        {
            manager->Is3DRenderingDisabled = true;
        }

        suppressed3DStartTick ??= Environment.TickCount64;
        MarkRenderDisableFrameProcessed();
        is3DRenderSuppressed = true;
    }

    private void Release3DRenderSuppression()
    {
        if (!hasRenderDisableRequest && !is3DRenderSuppressed)
        {
            return;
        }

        var suppressedSeconds = ConsumeSuppressedDurationSeconds();

        if (renderDisableRequests is not null && hasRenderDisableRequest)
        {
            renderDisableRequests.Remove(renderDisableToken);
            hasRenderDisableRequest = false;
        }

        var otherPluginStillRequests = renderDisableRequests is { Count: > 0 };
        if (!otherPluginStillRequests)
        {
            var manager = Manager.Instance();
            if (manager != null && manager->Is3DRenderingDisabled)
            {
                manager->Is3DRenderingDisabled = false;
            }

            if (config.ClearExpiredEffectsOnResume && ShouldRunResumeEffectCleanup(suppressedSeconds))
            {
                if (RenderManagerRenderHook is { IsEnabled: true })
                {
                    pendingResumeEffectCleanup     = true;
                    pendingResumeSuppressedSeconds = suppressedSeconds;
                }
                else
                {
                    ClearExpiredEffectsAfterResume(suppressedSeconds);
                }
            }
        }

        MarkRenderDisableFrameProcessed();
        is3DRenderSuppressed = false;
    }

    private void MarkRenderDisableFrameProcessed()
    {
        var framework = ClientFramework.Instance();
        if (framework != null && renderDisableProcessingFrame is { Length: > 0 })
        {
            renderDisableProcessingFrame[0] = framework->FrameCounter;
        }
    }

    private void RenderManagerRenderDetour(Manager* manager)
    {
        var hook = RenderManagerRenderHook;
        if (hook is null)
        {
            return;
        }

        if (manager == null || !manager->Is3DRenderingDisabled || manager->InitializationFlags != uint.MaxValue)
        {
            lastToneSyncState = default;
            if (manager != null && !manager->Is3DRenderingDisabled && manager->InitializationFlags == uint.MaxValue && pendingResumeEffectCleanup)
            {
                var elapsedSeconds = pendingResumeSuppressedSeconds;
                pendingResumeEffectCleanup     = false;
                pendingResumeSuppressedSeconds = 0f;
                if (config.ClearExpiredEffectsOnResume)
                {
                    ClearExpiredEffectsAfterResume(elapsedSeconds);
                }
            }

            hook.Original(manager);
            return;
        }

        var rtm = RenderTargetManager.Instance();
        var device = Device.Instance();
        var backBuffer = device != null && device->SwapChain != null
            ? device->SwapChain->BackBuffer
            : null;
        if (rtm == null || backBuffer == null)
        {
            hook.Original(manager);
            return;
        }

        var postEffects = PostEffectManager.Instance();
        var toneActive = postEffects != null &&
            postEffects->InitializedEffects == ulong.MaxValue &&
            (!device->GammaCorrection.Equals(1f) || (device->ColorFilter != 0 && device->ColorFilterRange > 0f));
        var toneSource = rtm->ToneAdjustSource;
        var expectedUITarget = toneActive && toneSource != null ? toneSource : backBuffer;

        // 窗口缩放或在后台切换伽马/色觉过滤后，原生后处理输出目标会与 ToneAdjust 链脱节；放行单帧完整渲染以重建目标绑定。
        if (rtm->SwapChainBackBuffer != expectedUITarget)
        {
            var currentState = (toneActive, (nint)backBuffer, (nint)toneSource);
            if (lastToneSyncState != currentState)
            {
                lastToneSyncState              = currentState;
                manager->Is3DRenderingDisabled = false;
                try
                {
                    hook.Original(manager);
                }
                finally
                {
                    manager->Is3DRenderingDisabled = true;
                }

                return;
            }
        }
        else
        {
            lastToneSyncState = default;
        }

        hook.Original(manager);

        // 原生关闭 3D 渲染分支仅清除 SwapChain->BackBuffer；启用伽马或色觉过滤时原生 UI 绘制到 ToneAdjustSource，须在 AtkServer::Draw 前补清。
        var uiTarget = rtm->SwapChainBackBuffer;
        if (uiTarget != null && uiTarget != backBuffer)
        {
            ClearRenderTargetBeforeUI(uiTarget);
        }
    }

    private static void ClearRenderTargetBeforeUI(KernelTexture* target)
    {
        const int  MAIN_RENDER_VIEW_INDEX      = 30;
        const int  CONTEXT_SUBVIEW_FLAG_OFFSET = 0x2F70;
        const uint CLEAR_SUBVIEW_SORT_KEY      = 0xC0000000U;
        const uint CLEAR_SORT_KEY_OFFSET       = 1U;

        var tls = ThreadLocals.ThreadLocalInstance();
        var context = tls != null ? tls->GraphicsKernelContext : null;
        if (context == null)
        {
            return;
        }

        var savedView = context->ViewIndex;
        var savedSortKey = context->SortKey;
        try
        {
            var topNibble = *((byte*)context + CONTEXT_SUBVIEW_FLAG_OFFSET) == 0
                ? CLEAR_SUBVIEW_SORT_KEY
                : savedSortKey & 0xF0000000U;
            context->ViewIndex = MAIN_RENDER_VIEW_INDEX;
            context->SortKey   = topNibble | CLEAR_SORT_KEY_OFFSET;

            var targetSlot = target;
            context->SetRenderTargets(1, &targetSlot, null, 0, 0, 0, 0);

            var clearCommand = (RenderCommandClear*)context->AllocateCommand((ulong)sizeof(RenderCommandClear));
            if (clearCommand == null)
            {
                return;
            }

            *clearCommand                  = default;
            clearCommand->Type             = RenderCommandType.Clear;
            clearCommand->ClearFlags       = ClearFlags.Color;
            clearCommand->ColorA           = 1f;
            clearCommand->ClearDepth       = 1f;
            clearCommand->StencilReference = byte.MaxValue;
            context->PushBackCommand(clearCommand);
        }
        finally
        {
            context->ViewIndex = savedView;
            context->SortKey   = savedSortKey;
        }
    }

    private static void WaitForFrame
    (
        SafeWaitHandle timer,
        long           delayTicks
    )
    {
        // 负值表示相对等待时间，单位为 100 纳秒（与 TimeSpan.Ticks 一致）；等待期间挂起线程，零自旋耗电。
        var dueTime = -delayTicks;
        if (!Win32Interop.SetWaitableTimer(timer, in dueTime, 0, nint.Zero, nint.Zero, false) ||
            Win32Interop.WaitForSingleObject(timer, uint.MaxValue) == uint.MaxValue)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    private static void WaitForForegroundFrame
    (
        SafeWaitHandle timer,
        long           delayTicks
    )
    {
        var targetQPC = Stopwatch.GetTimestamp() +
                        (long)((double)delayTicks * Stopwatch.Frequency / TimeSpan.TicksPerSecond);
        var marginTicks = TimeSpan.TicksPerMillisecond / 2L;
        if (delayTicks > marginTicks)
        {
            WaitForFrame(timer, delayTicks - marginTicks);
        }

        while (Stopwatch.GetTimestamp() < targetQPC)
        {
            System.Threading.Thread.SpinWait(20);
        }
    }

    private string Text(string suffix) => OmniLoc.Get(this, $"Feature.BackgroundPowerSaver.{suffix}");

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessID
    (
        nint     hWnd,
        out uint processID
    );

    #region 常量

    private const uint TIMER_MODIFY_STATE                    = 0x00000002U;
    private const uint SYNCHRONIZE                           = 0x00100000U;

    private const int    LOADING_FALLBACK_FPS                = 60;
    private const double NVIDIA_POWER_CHECK_INTERVAL_SECONDS = 10d;
    private const long   REFRESH_RATE_POLL_INTERVAL_MS       = 1000L;

    private const string SHARED_RENDER_DISABLE_REQUESTS   = "ECommons.RenderDisableRequests";
    private const string SHARED_RENDER_DISABLE_FRAMECOUNT = "ECommons.RenderDisableProcessingFramecount";
    private const uint   RENDER_DISABLE_TOKEN_BASE        = 0x4F4D4E49U;

    #endregion
}
