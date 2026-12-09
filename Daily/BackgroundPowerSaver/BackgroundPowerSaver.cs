using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using Microsoft.Win32.SafeHandles;
using OmenTools;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.UI.Theme;
using ClientFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class BackgroundPowerSaver(BackgroundPowerSaver.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Daily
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
            ["Feature.BackgroundPowerSaver.TargetFPS"] = "Feature.BackgroundPowerSaver.TargetFPS",
            ["Feature.BackgroundPowerSaver.TargetFPS.Help"] = "Feature.BackgroundPowerSaver.TargetFPS.Help",
            ["Feature.BackgroundPowerSaver.PauseDuringLoading"] = "Feature.BackgroundPowerSaver.PauseDuringLoading",
            ["Feature.BackgroundPowerSaver.PauseDuringLoading.Help"] = "Feature.BackgroundPowerSaver.PauseDuringLoading.Help",
            ["Feature.BackgroundPowerSaver.ShowBlackScreenNotice"] = "Feature.BackgroundPowerSaver.ShowBlackScreenNotice",
            ["Feature.BackgroundPowerSaver.ShowBlackScreenNotice.Help"] = "Feature.BackgroundPowerSaver.ShowBlackScreenNotice.Help",
            ["Feature.BackgroundPowerSaver.BannerText"] = "Feature.BackgroundPowerSaver.BannerText",
            ["Feature.BackgroundPowerSaver.NvidiaPreferMaxWarning"] = "Feature.BackgroundPowerSaver.NvidiaPreferMaxWarning",
            ["Feature.BackgroundPowerSaver.NvidiaPowerRestartNotice"] = "Feature.BackgroundPowerSaver.NvidiaPowerRestartNotice"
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

    private static volatile bool seenPreferMaxPowerInProcess;

    private readonly Stopwatch frameTimer = new();
    private SafeWaitHandle?    frameWaitHandle;

    private HashSet<uint>? renderDisableRequests;
    private uint[]?        renderDisableProcessingFrame;
    private uint           renderDisableToken;
    private bool           hasRenderDisableRequest;
    private bool           sharedRenderDataAcquired;

    private Task<FrameOptimization.NvDriverInspector.DriverProfile?>? nvidiaPowerTask;
    private NvidiaPowerWarningKind                                    nvidiaPowerWarning;
    private DateTime                                                  nextNvidiaPowerCheckUTC = DateTime.MinValue;

    private bool isLoadingPaused;
    private bool is3DRenderSuppressed;

    protected override void OnStart(FeatureLifetime activation)
    {
        config.TargetFPS = ClampTargetFPS(config.TargetFPS);

        activation.OnStopping(() => DalamudServices.PluginInterface.UiBuilder.Draw -= DrawBlackScreenNotice);
        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));

        try
        {
            frameWaitHandle = CreateWaitableTimerExW(
                nint.Zero,
                nint.Zero,
                CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                TIMER_MODIFY_STATE | SYNCHRONIZE);
            if (frameWaitHandle.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            AcquireSharedRenderData();

            if (!FrameworkManager.Instance().Reg(OnUpdate))
            {
                throw new InvalidOperationException("Background power saver update registration failed.");
            }

            DalamudServices.PluginInterface.UiBuilder.Draw += DrawBlackScreenNotice;
            frameTimer.Restart();
            RefreshNvidiaPowerStatus();
        }
        catch
        {
            Release3DRenderSuppression();
            ReleaseSharedRenderData();
            frameWaitHandle?.Dispose();
            frameWaitHandle            = null;
            IsControllingBackgroundFPS = false;
            throw;
        }
    }

    protected override void OnStop()
    {
        IsControllingBackgroundFPS = false;
        isLoadingPaused            = false;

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
        if (config.Mode != PowerSaveMode.Disable3DRender)
        {
            Release3DRenderSuppression();
        }

        return true;
    }

    private void OnUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        if (!IsGameInBackground())
        {
            isLoadingPaused            = false;
            IsControllingBackgroundFPS = false;
            Release3DRenderSuppression();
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

        var viewport = ImGui.GetMainViewport();
        var centerX = viewport.WorkPos.X + viewport.WorkSize.X * 0.5f;
        var topY = viewport.WorkPos.Y + OmniTheme.Scale(18f);
        var tokens = OmniTheme.Tokens;

        ImGui.SetNextWindowPos(new Vector2(centerX, topY), ImGuiCond.Always, new Vector2(0.5f, 0f));
        ImGui.SetNextWindowViewport(viewport.ID);

        using var bgColor = ImRaii.PushColor(ImGuiCol.WindowBg, new Vector4(0.06f, 0.07f, 0.09f, 0.86f));
        using var borderColor = ImRaii.PushColor(ImGuiCol.Border, tokens.Border);
        using var textColor = ImRaii.PushColor(ImGuiCol.Text, tokens.Text);
        using var rounding = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, OmniTheme.Scale(6f));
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

    private static bool IsGameInBackground()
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

        MarkRenderDisableFrameProcessed();
        is3DRenderSuppressed = true;
    }

    private void Release3DRenderSuppression()
    {
        if (!hasRenderDisableRequest && !is3DRenderSuppressed)
        {
            return;
        }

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

    private static void WaitForFrame
    (
        SafeWaitHandle timer,
        long           delayTicks
    )
    {
        // 负值表示相对等待时间，单位为 100 纳秒（与 TimeSpan.Ticks 一致）；等待期间挂起线程，零自旋耗电。
        var dueTime = -delayTicks;
        if (!SetWaitableTimer(timer, in dueTime, 0, nint.Zero, nint.Zero, false) ||
            WaitForSingleObject(timer, uint.MaxValue) == uint.MaxValue)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    private string Text(string suffix) => OmniLoc.Get(this, $"Feature.BackgroundPowerSaver.{suffix}");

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
    private static extern uint WaitForSingleObject
    (
        SafeWaitHandle handle,
        uint           milliseconds
    );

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

    private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002U;
    private const uint TIMER_MODIFY_STATE                    = 0x00000002U;
    private const uint SYNCHRONIZE                           = 0x00100000U;

    private const int    LOADING_FALLBACK_FPS                = 60;
    private const double NVIDIA_POWER_CHECK_INTERVAL_SECONDS = 10d;

    private const string SHARED_RENDER_DISABLE_REQUESTS   = "ECommons.RenderDisableRequests";
    private const string SHARED_RENDER_DISABLE_FRAMECOUNT = "ECommons.RenderDisableProcessingFramecount";
    private const uint   RENDER_DISABLE_TOKEN_BASE        = 0x4F4D4E49U;

    #endregion
}
