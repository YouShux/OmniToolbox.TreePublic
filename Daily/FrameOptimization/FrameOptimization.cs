using System.Threading.Tasks;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using OmenTools;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Notifications;
using TreeTools.Lifecycle;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class FrameOptimization : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Daily
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "FrameOptimizationTitle",
            ["Description"] = "FrameOptimizationDescription",
            ["Feature.FrameOptimization.StatusHardware"] = "Feature.FrameOptimization.StatusHardware",
            ["Feature.FrameOptimization.StatusHardwareDetecting"] = "Feature.FrameOptimization.StatusHardwareDetecting",
            ["Feature.FrameOptimization.StatusNoDLSSFile"] = "Feature.FrameOptimization.StatusNoDLSSFile",
            ["Feature.FrameOptimization.StatusNonRTX"] = "Feature.FrameOptimization.StatusNonRTX",
            ["Feature.FrameOptimization.StatusConflict"] = "Feature.FrameOptimization.StatusConflict",
            ["Feature.FrameOptimization.StatusHooksFailed"] = "Feature.FrameOptimization.StatusHooksFailed",
            ["Feature.FrameOptimization.StatusDLSSActive"] = "Feature.FrameOptimization.StatusDLSSActive",
            ["Feature.FrameOptimization.StatusDLSSWaiting"] = "Feature.FrameOptimization.StatusDLSSWaiting",
            ["Feature.FrameOptimization.StatusDLSSStable"] = "Feature.FrameOptimization.StatusDLSSStable",
            ["Feature.FrameOptimization.StatusDLSSVarying"] = "Feature.FrameOptimization.StatusDLSSVarying",
            ["Feature.FrameOptimization.StatusPacing"] = "Feature.FrameOptimization.StatusPacing",
            ["Feature.FrameOptimization.StatusCapAuto"] = "Feature.FrameOptimization.StatusCapAuto",
            ["Feature.FrameOptimization.StatusCapManual"] = "Feature.FrameOptimization.StatusCapManual",
            ["Feature.FrameOptimization.StatusCapOff"] = "Feature.FrameOptimization.StatusCapOff",
            ["Feature.FrameOptimization.StatusRefreshLockOn"] = "Feature.FrameOptimization.StatusRefreshLockOn",
            ["Feature.FrameOptimization.StatusGSync"] = "Feature.FrameOptimization.StatusGSync",
            ["Feature.FrameOptimization.StatusFixedRefresh"] = "Feature.FrameOptimization.StatusFixedRefresh",
            ["Feature.FrameOptimization.PresetSection"] = "Feature.FrameOptimization.PresetSection",
            ["Feature.FrameOptimization.Preset.UltraQuality"] = "Feature.FrameOptimization.Preset.UltraQuality",
            ["Feature.FrameOptimization.Preset.UltraQuality.Help"] = "Feature.FrameOptimization.Preset.UltraQuality.Help",
            ["Feature.FrameOptimization.Preset.Quality"] = "Feature.FrameOptimization.Preset.Quality",
            ["Feature.FrameOptimization.Preset.Quality.Help"] = "Feature.FrameOptimization.Preset.Quality.Help",
            ["Feature.FrameOptimization.Preset.Balanced"] = "Feature.FrameOptimization.Preset.Balanced",
            ["Feature.FrameOptimization.Preset.Balanced.Help"] = "Feature.FrameOptimization.Preset.Balanced.Help",
            ["Feature.FrameOptimization.Preset.Performance"] = "Feature.FrameOptimization.Preset.Performance",
            ["Feature.FrameOptimization.Preset.Performance.Help"] = "Feature.FrameOptimization.Preset.Performance.Help",
            ["Feature.FrameOptimization.Preset.UltraPerformance"] = "Feature.FrameOptimization.Preset.UltraPerformance",
            ["Feature.FrameOptimization.Preset.UltraPerformance.Help"] = "Feature.FrameOptimization.Preset.UltraPerformance.Help",
            ["Feature.FrameOptimization.Preset.SmoothnessOnly"] = "Feature.FrameOptimization.Preset.SmoothnessOnly",
            ["Feature.FrameOptimization.Preset.SmoothnessOnly.Help"] = "Feature.FrameOptimization.Preset.SmoothnessOnly.Help",
            ["Feature.FrameOptimization.Preset.Custom"] = "Feature.FrameOptimization.Preset.Custom",
            ["Feature.FrameOptimization.Preset.Custom.Help"] = "Feature.FrameOptimization.Preset.Custom.Help",
            ["Feature.FrameOptimization.ActionReapply"] = "Feature.FrameOptimization.ActionReapply",
            ["Feature.FrameOptimization.ActionReapply.Help"] = "Feature.FrameOptimization.ActionReapply.Help",
            ["Feature.FrameOptimization.ActionResetHistory"] = "Feature.FrameOptimization.ActionResetHistory",
            ["Feature.FrameOptimization.ActionResetHistory.Help"] = "Feature.FrameOptimization.ActionResetHistory.Help",
            ["Feature.FrameOptimization.ActionRestoreGameSettings"] = "Feature.FrameOptimization.ActionRestoreGameSettings",
            ["Feature.FrameOptimization.ActionRestoreGameSettings.Help"] = "Feature.FrameOptimization.ActionRestoreGameSettings.Help",
            ["Feature.FrameOptimization.NotifyRestored"] = "Feature.FrameOptimization.NotifyRestored",
            ["Feature.FrameOptimization.SectionDLSS"] = "Feature.FrameOptimization.SectionDLSS",
            ["Feature.FrameOptimization.DLSSMode"] = "Feature.FrameOptimization.DLSSMode",
            ["Feature.FrameOptimization.DLSSMode.Help"] = "Feature.FrameOptimization.DLSSMode.Help",
            ["Feature.FrameOptimization.Mode.DLAA"] = "Feature.FrameOptimization.Mode.DLAA",
            ["Feature.FrameOptimization.Mode.Quality"] = "Feature.FrameOptimization.Mode.Quality",
            ["Feature.FrameOptimization.Mode.Balanced"] = "Feature.FrameOptimization.Mode.Balanced",
            ["Feature.FrameOptimization.Mode.Performance"] = "Feature.FrameOptimization.Mode.Performance",
            ["Feature.FrameOptimization.Mode.UltraPerformance"] = "Feature.FrameOptimization.Mode.UltraPerformance",
            ["Feature.FrameOptimization.Mode.Custom"] = "Feature.FrameOptimization.Mode.Custom",
            ["Feature.FrameOptimization.Mode.GameDefault"] = "Feature.FrameOptimization.Mode.GameDefault",
            ["Feature.FrameOptimization.CustomScale"] = "Feature.FrameOptimization.CustomScale",
            ["Feature.FrameOptimization.CustomScale.Help"] = "Feature.FrameOptimization.CustomScale.Help",
            ["Feature.FrameOptimization.LockResolution"] = "Feature.FrameOptimization.LockResolution",
            ["Feature.FrameOptimization.LockResolution.Help"] = "Feature.FrameOptimization.LockResolution.Help",
            ["Feature.FrameOptimization.Sharpness"] = "Feature.FrameOptimization.Sharpness",
            ["Feature.FrameOptimization.Sharpness.Off"] = "Feature.FrameOptimization.Sharpness.Off",
            ["Feature.FrameOptimization.Sharpness.Help"] = "Feature.FrameOptimization.Sharpness.Help",
            ["Feature.FrameOptimization.ModelPreset"] = "Feature.FrameOptimization.ModelPreset",
            ["Feature.FrameOptimization.ModelPreset.Help"] = "Feature.FrameOptimization.ModelPreset.Help",
            ["Feature.FrameOptimization.Model.NvidiaDefault"] = "Feature.FrameOptimization.Model.NvidiaDefault",
            ["Feature.FrameOptimization.Model.K"] = "Feature.FrameOptimization.Model.K",
            ["Feature.FrameOptimization.Model.J"] = "Feature.FrameOptimization.Model.J",
            ["Feature.FrameOptimization.Model.M"] = "Feature.FrameOptimization.Model.M",
            ["Feature.FrameOptimization.Model.L"] = "Feature.FrameOptimization.Model.L",
            ["Feature.FrameOptimization.Model.F"] = "Feature.FrameOptimization.Model.F",
            ["Feature.FrameOptimization.Model.Game"] = "Feature.FrameOptimization.Model.Game",
            ["Feature.FrameOptimization.SectionPacing"] = "Feature.FrameOptimization.SectionPacing",
            ["Feature.FrameOptimization.ReflexMode"] = "Feature.FrameOptimization.ReflexMode",
            ["Feature.FrameOptimization.ReflexMode.Help"] = "Feature.FrameOptimization.ReflexMode.Help",
            ["Feature.FrameOptimization.Reflex.Off"] = "Feature.FrameOptimization.Reflex.Off",
            ["Feature.FrameOptimization.Reflex.On"] = "Feature.FrameOptimization.Reflex.On",
            ["Feature.FrameOptimization.Reflex.Boost"] = "Feature.FrameOptimization.Reflex.Boost",
            ["Feature.FrameOptimization.FrameCapAuto"] = "Feature.FrameOptimization.FrameCapAuto",
            ["Feature.FrameOptimization.FrameCapAuto.Help"] = "Feature.FrameOptimization.FrameCapAuto.Help",
            ["Feature.FrameOptimization.FrameCapManual"] = "Feature.FrameOptimization.FrameCapManual",
            ["Feature.FrameOptimization.FrameCapManual.Help"] = "Feature.FrameOptimization.FrameCapManual.Help",
            ["Feature.FrameOptimization.RefreshLock"] = "Feature.FrameOptimization.RefreshLock",
            ["Feature.FrameOptimization.RefreshLock.Help"] = "Feature.FrameOptimization.RefreshLock.Help",
            ["Feature.FrameOptimization.FixRefreshRate"] = "Feature.FrameOptimization.FixRefreshRate",
            ["Feature.FrameOptimization.FixRefreshRate.Help"] = "Feature.FrameOptimization.FixRefreshRate.Help",
            ["Feature.FrameOptimization.SectionGameSettings"] = "Feature.FrameOptimization.SectionGameSettings",
            ["Feature.FrameOptimization.AutoGameSettings"] = "Feature.FrameOptimization.AutoGameSettings",
            ["Feature.FrameOptimization.AutoGameSettings.Help"] = "Feature.FrameOptimization.AutoGameSettings.Help",
            ["Feature.FrameOptimization.ManageUpscaling"] = "Feature.FrameOptimization.ManageUpscaling",
            ["Feature.FrameOptimization.ManageUpscaling.Help"] = "Feature.FrameOptimization.ManageUpscaling.Help",
            ["Feature.FrameOptimization.ManageFrameLimit"] = "Feature.FrameOptimization.ManageFrameLimit",
            ["Feature.FrameOptimization.ManageFrameLimit.Help"] = "Feature.FrameOptimization.ManageFrameLimit.Help",
            ["Feature.FrameOptimization.ManageRadialBlur"] = "Feature.FrameOptimization.ManageRadialBlur",
            ["Feature.FrameOptimization.ManageRadialBlur.Help"] = "Feature.FrameOptimization.ManageRadialBlur.Help"
        });

    private readonly Settings            config;
    private readonly Action              saveConfig;
    private readonly GameSettingsManager gameSettings;

    private ResolvedNativeLayout?     nativeLayout;
    private Task<GPUDetectionResult>? hardwareTask;
    private GPUDetectionResult?       hardwareInfo;
    private DLSSController?           dlssController;
    private FramePacingController?    pacingController;
    private string?                   conflictingPlugin;
    private DateTime                  nextFPSRolloverUTC;
    private int                       frameCounter;
    private int                       renderedFPS;

    public FrameOptimization
    (
        Settings     config,
        Action       saveConfig,
        HookRegistry _
    )
    {
        this.config  = config;
        this.saveConfig = saveConfig;
        gameSettings = new(config, saveConfig);
        EnsureHardwareDetection();
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        EnsureHardwareDetection();
        conflictingPlugin = FindConflictingPlugin();
        if (conflictingPlugin is not null)
        {
            return;
        }

        frameCounter       = 0;
        renderedFPS        = 0;
        nextFPSRolloverUTC = DateTime.UtcNow.AddSeconds(1d);

        nativeLayout ??= NativeLayoutResolver.ResolveForCurrentProcess();
        dlssController   = new(config.ResolveProfile, nativeLayout, activation);
        pacingController = new(config.ResolveProfile, nativeLayout, activation);

        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));
        if (!FrameworkManager.Instance().Reg(OnUpdate))
        {
            DisposeControllers();
            throw new InvalidOperationException("Frame optimization update registration failed.");
        }
    }

    protected override void OnStop()
    {
        DisposeControllers();
        if (gameSettings.HasSavedBackups)
        {
            gameSettings.RestoreAll();
        }

        frameCounter      = 0;
        renderedFPS       = 0;
        conflictingPlugin = null;
    }

    public override bool HasSettings => true;

    public override bool ResetSettings()
    {
        config.ResetToDefaults();
        NotifySettingsChanged(rebuild: true);
        return true;
    }

    private void OnUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        CollectHardwareDetection();
        var pacing = pacingController;
        var dlss = dlssController;
        if (pacing is null || dlss is null)
        {
            return;
        }

        pacing.FrameStart();

        var nowUTC = DateTime.UtcNow;
        pacing.Update(nowUTC);
        dlss.Update(nowUTC);
        if (hardwareInfo is { } hw)
        {
            gameSettings.Tick(nowUTC, config.ResolveProfile(), hw, pacing);
        }

        frameCounter++;
        if (nowUTC >= nextFPSRolloverUTC)
        {
            nextFPSRolloverUTC = nowUTC.AddSeconds(1d);
            renderedFPS        = frameCounter;
            frameCounter       = 0;
        }
    }

    private void NotifySettingsChanged(bool rebuild)
    {
        dlssController?.OnSettingsChanged(rebuild);
        gameSettings.ForceNextTick();
    }

    private void RestoreGameSettings()
    {
        config.Preset           = OptimizationPreset.Custom;
        config.AutoGameSettings = false;
        var restored = gameSettings.RestoreAll();
        saveConfig();
        if (restored)
        {
            OmniNotifier.Popup(Title, Text("NotifyRestored"), NotificationType.Info);
        }
    }

    private void DisposeControllers()
    {
        pacingController?.Dispose();
        pacingController = null;
        dlssController?.Dispose();
        dlssController = null;
    }

    private void EnsureHardwareDetection()
    {
        if (hardwareInfo.HasValue || hardwareTask is not null)
        {
            return;
        }

        var task = Task.Run(DetectHardware);
        hardwareTask = task;
        InstanceLifetime.Track(task);
    }

    private void CollectHardwareDetection()
    {
        if (hardwareInfo.HasValue || hardwareTask is not { IsCompleted: true } completed)
        {
            return;
        }

        hardwareTask = null;
        hardwareInfo = completed.IsCompletedSuccessfully
            ? completed.Result
            : new(string.Empty, false, false, string.Empty);
    }

    private static string? FindConflictingPlugin()
    {
        foreach (var plugin in DalamudServices.PluginInterface.InstalledPlugins)
        {
            if (plugin.IsLoaded &&
                (string.Equals(plugin.InternalName, "FramePerfect", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(plugin.InternalName, "XivDlssFix", StringComparison.OrdinalIgnoreCase)))
            {
                return plugin.InternalName;
            }
        }

        return null;
    }

    private string Text(string suffix) => OmniLoc.Get(this, $"Feature.FrameOptimization.{suffix}");
}
