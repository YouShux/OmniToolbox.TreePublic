using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using OmenTools;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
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
            ["Feature.FrameOptimization.StatusFrameTime"] = "Feature.FrameOptimization.StatusFrameTime",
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
            ["Feature.FrameOptimization.Preset.Custom"] = "Feature.FrameOptimization.Preset.Custom",
            ["Feature.FrameOptimization.Preset.Custom.Help"] = "Feature.FrameOptimization.Preset.Custom.Help",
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
    private int                       pluginConflictDirty;
    private DateTime                  nextFPSRolloverUTC;
    private int                       frameCounter;
    private int                       renderedFPS;

    public FrameOptimization
    (
        Settings config,
        Action   saveConfig
    )
    {
        this.config     = config;
        this.saveConfig = saveConfig;
        gameSettings    = new(config, saveConfig);
        EnsureHardwareDetection();
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        EnsureHardwareDetection();
        frameCounter        = 0;
        renderedFPS         = 0;
        pluginConflictDirty = 0;
        nextFPSRolloverUTC  = DateTime.UtcNow.AddSeconds(1d);

        try
        {
            activation.OnStopping(() => DalamudServices.PluginInterface.ActivePluginsChanged -= OnActivePluginsChanged);
            DalamudServices.PluginInterface.ActivePluginsChanged += OnActivePluginsChanged;

            // 直接挂载 Dalamud IFramework.Update，避免经过 FrameworkManager 无序字典导致帧起点 Reflex Sleep 抖动。
            activation.OnStopping(() => DalamudServices.Framework.Update -= OnUpdate);
            DalamudServices.Framework.Update += OnUpdate;

            conflictingPlugin = FindConflictingPlugin();
            if (conflictingPlugin is null)
            {
                InitializeControllers(activation);
            }
        }
        catch (Exception exception)
        {
            DisposeControllers();
            DalamudServices.PluginLog.Error(exception, "[FrameOptimization] Failed to start module.");
            throw;
        }
    }

    protected override void OnStop()
    {
        DisposeControllers();
        if (gameSettings.HasSavedBackups)
        {
            gameSettings.RestoreAll();
        }

        frameCounter        = 0;
        renderedFPS         = 0;
        pluginConflictDirty = 0;
        conflictingPlugin   = null;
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
        if (Interlocked.Exchange(ref pluginConflictDirty, 0) != 0)
        {
            var detectedConflict = FindConflictingPlugin();
            if (detectedConflict != conflictingPlugin)
            {
                conflictingPlugin = detectedConflict;
                if (detectedConflict is not null)
                {
                    DisposeControllers();
                    DalamudServices.PluginLog.Debug(
                        $"[FrameOptimization] Paused hooks because conflicting plugin '{detectedConflict}' is loaded.");
                }
                else if (!Activation.IsStopping)
                {
                    InitializeControllers(Activation);
                }
            }
        }

        var nowUTC = DateTime.UtcNow;

        if (nowUTC >= nextFPSRolloverUTC)
        {
            nextFPSRolloverUTC = nowUTC.AddSeconds(1d);
            renderedFPS        = frameCounter;
            frameCounter       = 0;
            pacingController?.RefreshPresentMetrics();
        }

        var pacing = pacingController;
        var dlss = dlssController;
        if (pacing is null || dlss is null)
        {
            return;
        }

        pacing.FrameStart();

        pacing.Update(nowUTC);
        dlss.Update(nowUTC);
        if (hardwareInfo is { } hw && gameSettings.Tick(nowUTC, config.ResolveProfile(), hw, pacing))
        {
            dlss.OnSettingsChanged(rebuild: true);
        }

        frameCounter++;
    }

    private void InitializeControllers(FeatureLifetime activation)
    {
        nativeLayout ??= NativeLayoutResolver.ResolveForCurrentProcess();
        dlssController   = new(config.ResolveProfile, nativeLayout, activation);
        pacingController = new(config.ResolveProfile, nativeLayout, activation);
    }

    private void NotifySettingsChanged(bool rebuild)
    {
        dlssController?.OnSettingsChanged(rebuild);
        gameSettings.ForceNextTick();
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
            : new(string.Empty, false, string.Empty);
    }

    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs _) =>
        Interlocked.Exchange(ref pluginConflictDirty, 1);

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
