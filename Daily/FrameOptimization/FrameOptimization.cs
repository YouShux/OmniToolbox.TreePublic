using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using OmenTools;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using TreeTools.Lifecycle;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed partial class FrameOptimization : OmniModuleBase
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
            ["Feature.FrameOptimization.StatusNonIntelArc"] = "Feature.FrameOptimization.StatusNonIntelArc",
            ["Feature.FrameOptimization.StatusIntelNonArc"] = "Feature.FrameOptimization.StatusIntelNonArc",
            ["Feature.FrameOptimization.StatusHooksFailed"] = "Feature.FrameOptimization.StatusHooksFailed",
            ["Feature.FrameOptimization.StatusDLSSActive"] = "Feature.FrameOptimization.StatusDLSSActive",
            ["Feature.FrameOptimization.StatusDLSSWaiting"] = "Feature.FrameOptimization.StatusDLSSWaiting",
            ["Feature.FrameOptimization.StatusDLSSStable"] = "Feature.FrameOptimization.StatusDLSSStable",
            ["Feature.FrameOptimization.StatusDLSSVarying"] = "Feature.FrameOptimization.StatusDLSSVarying",
            ["Feature.FrameOptimization.StatusFSRBackend"] = "Feature.FrameOptimization.StatusFSRBackend",
            ["Feature.FrameOptimization.StatusFSRActive"] = "Feature.FrameOptimization.StatusFSRActive",
            ["Feature.FrameOptimization.StatusFSRWaiting"] = "Feature.FrameOptimization.StatusFSRWaiting",
            ["Feature.FrameOptimization.StatusFSRGameDefault"] = "Feature.FrameOptimization.StatusFSRGameDefault",
            ["Feature.FrameOptimization.StatusFSRError"] = "Feature.FrameOptimization.StatusFSRError",
            ["Feature.FrameOptimization.StatusXeSSMissing"] = "Feature.FrameOptimization.StatusXeSSMissing",
            ["Feature.FrameOptimization.StatusXeSSActive"] = "Feature.FrameOptimization.StatusXeSSActive",
            ["Feature.FrameOptimization.StatusXeSSWaiting"] = "Feature.FrameOptimization.StatusXeSSWaiting",
            ["Feature.FrameOptimization.StatusXeSSDownloading"] = "Feature.FrameOptimization.StatusXeSSDownloading",
            ["Feature.FrameOptimization.StatusXeSSNeedsRuntime"] = "Feature.FrameOptimization.StatusXeSSNeedsRuntime",
            ["Feature.FrameOptimization.StatusXeSSGameDefault"] = "Feature.FrameOptimization.StatusXeSSGameDefault",
            ["Feature.FrameOptimization.StatusXeSSError"] = "Feature.FrameOptimization.StatusXeSSError",
            ["Feature.FrameOptimization.StatusXeSSOldDriver"] = "Feature.FrameOptimization.StatusXeSSOldDriver",
            ["Feature.FrameOptimization.StatusPacing"] = "Feature.FrameOptimization.StatusPacing",
            ["Feature.FrameOptimization.StatusFrameTime"] = "Feature.FrameOptimization.StatusFrameTime",
            ["Feature.FrameOptimization.StatusCapAuto"] = "Feature.FrameOptimization.StatusCapAuto",
            ["Feature.FrameOptimization.StatusCapManual"] = "Feature.FrameOptimization.StatusCapManual",
            ["Feature.FrameOptimization.StatusCapOff"] = "Feature.FrameOptimization.StatusCapOff",
            ["Feature.FrameOptimization.StatusRefreshLockOn"] = "Feature.FrameOptimization.StatusRefreshLockOn",
            ["Feature.FrameOptimization.StatusGSync"] = "Feature.FrameOptimization.StatusGSync",
            ["Feature.FrameOptimization.StatusFreeSync"] = "Feature.FrameOptimization.StatusFreeSync",
            ["Feature.FrameOptimization.StatusAdaptiveSync"] = "Feature.FrameOptimization.StatusAdaptiveSync",
            ["Feature.FrameOptimization.StatusFixedRefresh"] = "Feature.FrameOptimization.StatusFixedRefresh",
            ["Feature.FrameOptimization.BackendSection"] = "Feature.FrameOptimization.BackendSection",
            ["Feature.FrameOptimization.Backend.Nvidia"] = "Feature.FrameOptimization.Backend.Nvidia",
            ["Feature.FrameOptimization.Backend.Nvidia.Current"] = "Feature.FrameOptimization.Backend.Nvidia.Current",
            ["Feature.FrameOptimization.Backend.Nvidia.Help"] = "Feature.FrameOptimization.Backend.Nvidia.Help",
            ["Feature.FrameOptimization.Backend.Amd"] = "Feature.FrameOptimization.Backend.Amd",
            ["Feature.FrameOptimization.Backend.Amd.Current"] = "Feature.FrameOptimization.Backend.Amd.Current",
            ["Feature.FrameOptimization.Backend.Amd.Help"] = "Feature.FrameOptimization.Backend.Amd.Help",
            ["Feature.FrameOptimization.Backend.Intel"] = "Feature.FrameOptimization.Backend.Intel",
            ["Feature.FrameOptimization.Backend.Intel.Current"] = "Feature.FrameOptimization.Backend.Intel.Current",
            ["Feature.FrameOptimization.Backend.Intel.Help"] = "Feature.FrameOptimization.Backend.Intel.Help",
            ["Feature.FrameOptimization.PresetSection"] = "Feature.FrameOptimization.PresetSection",
            ["Feature.FrameOptimization.Preset.UltraQuality"] = "Feature.FrameOptimization.Preset.UltraQuality",
            ["Feature.FrameOptimization.Preset.UltraQuality.Help"] = "Feature.FrameOptimization.Preset.UltraQuality.Help",
            ["Feature.FrameOptimization.Preset.UltraQuality.FSR"] = "Feature.FrameOptimization.Preset.UltraQuality.FSR",
            ["Feature.FrameOptimization.Preset.UltraQuality.FSR.Help"] = "Feature.FrameOptimization.Preset.UltraQuality.FSR.Help",
            ["Feature.FrameOptimization.Preset.UltraQuality.XeSS.Help"] = "Feature.FrameOptimization.Preset.UltraQuality.XeSS.Help",
            ["Feature.FrameOptimization.Preset.Quality"] = "Feature.FrameOptimization.Preset.Quality",
            ["Feature.FrameOptimization.Preset.Quality.Help"] = "Feature.FrameOptimization.Preset.Quality.Help",
            ["Feature.FrameOptimization.Preset.Quality.FSR.Help"] = "Feature.FrameOptimization.Preset.Quality.FSR.Help",
            ["Feature.FrameOptimization.Preset.Quality.XeSS.Help"] = "Feature.FrameOptimization.Preset.Quality.XeSS.Help",
            ["Feature.FrameOptimization.Preset.Balanced"] = "Feature.FrameOptimization.Preset.Balanced",
            ["Feature.FrameOptimization.Preset.Balanced.Help"] = "Feature.FrameOptimization.Preset.Balanced.Help",
            ["Feature.FrameOptimization.Preset.Balanced.FSR.Help"] = "Feature.FrameOptimization.Preset.Balanced.FSR.Help",
            ["Feature.FrameOptimization.Preset.Balanced.XeSS.Help"] = "Feature.FrameOptimization.Preset.Balanced.XeSS.Help",
            ["Feature.FrameOptimization.Preset.Performance"] = "Feature.FrameOptimization.Preset.Performance",
            ["Feature.FrameOptimization.Preset.Performance.Help"] = "Feature.FrameOptimization.Preset.Performance.Help",
            ["Feature.FrameOptimization.Preset.Performance.FSR.Help"] = "Feature.FrameOptimization.Preset.Performance.FSR.Help",
            ["Feature.FrameOptimization.Preset.Performance.XeSS.Help"] = "Feature.FrameOptimization.Preset.Performance.XeSS.Help",
            ["Feature.FrameOptimization.Preset.Custom"] = "Feature.FrameOptimization.Preset.Custom",
            ["Feature.FrameOptimization.Preset.Custom.Help"] = "Feature.FrameOptimization.Preset.Custom.Help",
            ["Feature.FrameOptimization.SectionDLSS"] = "Feature.FrameOptimization.SectionDLSS",
            ["Feature.FrameOptimization.SectionFSR"] = "Feature.FrameOptimization.SectionFSR",
            ["Feature.FrameOptimization.SectionXeSS"] = "Feature.FrameOptimization.SectionXeSS",
            ["Feature.FrameOptimization.DLSSMode"] = "Feature.FrameOptimization.DLSSMode",
            ["Feature.FrameOptimization.DLSSMode.Help"] = "Feature.FrameOptimization.DLSSMode.Help",
            ["Feature.FrameOptimization.FSRMode.Help"] = "Feature.FrameOptimization.FSRMode.Help",
            ["Feature.FrameOptimization.XeSSMode.Help"] = "Feature.FrameOptimization.XeSSMode.Help",
            ["Feature.FrameOptimization.Mode.DLAA"] = "Feature.FrameOptimization.Mode.DLAA",
            ["Feature.FrameOptimization.Mode.NativeAA"] = "Feature.FrameOptimization.Mode.NativeAA",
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
            ["Feature.FrameOptimization.EffectResponsiveness"] = "Feature.FrameOptimization.EffectResponsiveness",
            ["Feature.FrameOptimization.EffectResponsiveness.Help"] = "Feature.FrameOptimization.EffectResponsiveness.Help",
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
            ["Feature.FrameOptimization.AntiLagMode"] = "Feature.FrameOptimization.AntiLagMode",
            ["Feature.FrameOptimization.AntiLagMode.Help"] = "Feature.FrameOptimization.AntiLagMode.Help",
            ["Feature.FrameOptimization.AntiLag.On"] = "Feature.FrameOptimization.AntiLag.On",
            ["Feature.FrameOptimization.AntiLag.Generic"] = "Feature.FrameOptimization.AntiLag.Generic",
            ["Feature.FrameOptimization.FrameCapAuto"] = "Feature.FrameOptimization.FrameCapAuto",
            ["Feature.FrameOptimization.FrameCapAuto.Help"] = "Feature.FrameOptimization.FrameCapAuto.Help",
            ["Feature.FrameOptimization.FrameCapAuto.FSR.Help"] = "Feature.FrameOptimization.FrameCapAuto.FSR.Help",
            ["Feature.FrameOptimization.FrameCapAuto.XeSS.Help"] = "Feature.FrameOptimization.FrameCapAuto.XeSS.Help",
            ["Feature.FrameOptimization.FrameCapManual"] = "Feature.FrameOptimization.FrameCapManual",
            ["Feature.FrameOptimization.FrameCapManual.Help"] = "Feature.FrameOptimization.FrameCapManual.Help",
            ["Feature.FrameOptimization.RefreshLock"] = "Feature.FrameOptimization.RefreshLock",
            ["Feature.FrameOptimization.RefreshLock.Help"] = "Feature.FrameOptimization.RefreshLock.Help",
            ["Feature.FrameOptimization.SectionGameSettings"] = "Feature.FrameOptimization.SectionGameSettings",
            ["Feature.FrameOptimization.AutoGameSettings"] = "Feature.FrameOptimization.AutoGameSettings",
            ["Feature.FrameOptimization.AutoGameSettings.Help"] = "Feature.FrameOptimization.AutoGameSettings.Help",
            ["Feature.FrameOptimization.ManageUpscaling"] = "Feature.FrameOptimization.ManageUpscaling",
            ["Feature.FrameOptimization.ManageUpscaling.Help"] = "Feature.FrameOptimization.ManageUpscaling.Help",
            ["Feature.FrameOptimization.ManageUpscaling.FSR"] = "Feature.FrameOptimization.ManageUpscaling.FSR",
            ["Feature.FrameOptimization.ManageUpscaling.FSR.Help"] = "Feature.FrameOptimization.ManageUpscaling.FSR.Help",
            ["Feature.FrameOptimization.ManageUpscaling.XeSS"] = "Feature.FrameOptimization.ManageUpscaling.XeSS",
            ["Feature.FrameOptimization.ManageUpscaling.XeSS.Help"] = "Feature.FrameOptimization.ManageUpscaling.XeSS.Help",
            ["Feature.FrameOptimization.ManageFrameLimit"] = "Feature.FrameOptimization.ManageFrameLimit",
            ["Feature.FrameOptimization.ManageFrameLimit.Help"] = "Feature.FrameOptimization.ManageFrameLimit.Help",
            ["Feature.FrameOptimization.ManageRadialBlur"] = "Feature.FrameOptimization.ManageRadialBlur",
            ["Feature.FrameOptimization.ManageRadialBlur.Help"] = "Feature.FrameOptimization.ManageRadialBlur.Help",
            ["Feature.FrameOptimization.XeSS.Download"] = "Feature.FrameOptimization.XeSS.Download",
            ["Feature.FrameOptimization.XeSS.CancelDownload"] = "Feature.FrameOptimization.XeSS.CancelDownload",
            ["Feature.FrameOptimization.XeSS.ImportLocal"] = "Feature.FrameOptimization.XeSS.ImportLocal",
            ["Feature.FrameOptimization.XeSS.ImportDialogTitle"] = "Feature.FrameOptimization.XeSS.ImportDialogTitle",
            ["Feature.FrameOptimization.XeSS.OpenRepo"] = "Feature.FrameOptimization.XeSS.OpenRepo",
            ["Feature.FrameOptimization.XeSS.RuntimeError"] = "Feature.FrameOptimization.XeSS.RuntimeError"
        });

    private readonly Settings            config;
    private readonly Action              saveConfig;
    private readonly GameSettingsManager gameSettings;
    private readonly XeSSRuntimeStore    xessStore      = new();
    private readonly FileDialogManager   xessFileDialog = new();

    private ResolvedNativeLayout?     nativeLayout;
    private Task<GPUDetectionResult>? hardwareTask;
    private GPUDetectionResult?       hardwareInfo;
    private bool                      hardwareDeviceRefined;
    private string                    xessFileVersion = string.Empty;
    private string                    xessImportError = string.Empty;
    private UpscaleBackend            selectedBackend;
    private bool                      backendSyncedFromHardware;
    private int                       lastPanelDrawFrame = -100;

    private DLSSController?           dlssController;
    private TemporalShimController?   temporalController;
    private FramePacingController?    pacingController;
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
        selectedBackend = config.Backend ?? UpscaleBackend.NvidiaDLSS;
        RefreshXeSSVersion();
        EnsureHardwareDetection();
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        EnsureHardwareDetection();
        CollectHardwareDetection();

        if (hardwareInfo is { } hw && (!IsPanelCurrentlyOpen() || !hw.SupportsBackend(selectedBackend)))
        {
            SyncBackendFromPreferences();
        }

        frameCounter        = 0;
        renderedFPS         = 0;
        nextFPSRolloverUTC  = DateTime.UtcNow.AddSeconds(1d);

        try
        {
            // 直接挂载 Dalamud IFramework.Update，避免经过 FrameworkManager 无序字典导致帧起点低延迟节流抖动。
            activation.OnStopping(() => DalamudServices.Framework.Update -= OnUpdate);
            DalamudServices.Framework.Update += OnUpdate;

            activation.AddAsync(ShutdownControllersAsync);

            InitializeControllers(activation);
        }
        catch (Exception exception)
        {
            DisposeControllersImmediate();
            DalamudServices.PluginLog.Error(exception, "[FrameOptimization] Failed to start module.");
            throw;
        }
    }

    protected override void OnStop()
    {
        frameCounter        = 0;
        renderedFPS         = 0;
    }

    protected override void OnDestroy()
    {
        xessStore.Dispose();
    }

    public override bool HasSettings => true;

    public override bool ResetSettings()
    {
        config.ResetToDefaults();
        SyncBackendFromPreferences();
        NotifySettingsChanged(rebuild: true);
        return true;
    }

    private EffectiveProfile ResolveCurrentProfile() =>
        config.ResolveProfile(selectedBackend);

    private UpscaleBackend GetRecommendedBackend() =>
        hardwareInfo?.RecommendedBackend ?? UpscaleBackend.NvidiaDLSS;

    private bool IsPanelCurrentlyOpen() =>
        ImGui.GetFrameCount() - lastPanelDrawFrame <= 2;

    internal static UpscaleBackend ResolvePreferredBackend
    (
        UpscaleBackend?       savedBackend,
        in GPUDetectionResult hardware
    ) => savedBackend is { } saved && hardware.SupportsBackend(saved)
        ? saved
        : hardware.RecommendedBackend;

    private void SyncBackendFromPreferences()
    {
        if (hardwareInfo is { } hw)
        {
            selectedBackend           = ResolvePreferredBackend(config.Backend, in hw);
            backendSyncedFromHardware = true;
        }
    }

    private bool SwitchBackendManually(UpscaleBackend backend)
    {
        var persistSelection = hardwareInfo is not { } hw || hw.SupportsBackend(backend);
        var configChanged = persistSelection && config.Backend != backend;
        if (configChanged)
        {
            config.Backend = backend;
        }

        if (selectedBackend != backend)
        {
            selectedBackend           = backend;
            backendSyncedFromHardware = true;
            gameSettings.ForceNextTick();
        }

        return configChanged;
    }

    private void OnUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        CollectHardwareDetection();
        var nowUTC = DateTime.UtcNow;
        if (nowUTC >= nextFPSRolloverUTC)
        {
            nextFPSRolloverUTC = nowUTC.AddSeconds(1d);
            renderedFPS        = frameCounter;
            frameCounter       = 0;
            pacingController?.RefreshPresentMetrics();
        }

        var pacing = pacingController;
        if (pacing is null)
        {
            return;
        }

        var transitioningTemporal = SyncUpscaleControllers(Activation);

        pacing.FrameStart();
        pacing.Update(nowUTC);
        dlssController?.Update(nowUTC);
        temporalController?.Update(nowUTC);

        if (!transitioningTemporal && hardwareInfo is { } hw && gameSettings.Tick(nowUTC, ResolveCurrentProfile(), hw, pacing))
        {
            dlssController?.OnSettingsChanged(rebuild: true);
            temporalController?.OnSettingsChanged(rebuild: true);
        }

        frameCounter++;
    }

    private void InitializeControllers(FeatureLifetime activation)
    {
        nativeLayout    ??= NativeLayoutResolver.ResolveForCurrentProcess();
        pacingController  = new(ResolveCurrentProfile, nativeLayout, activation);
        SyncUpscaleControllers(activation);
    }

    private bool SyncUpscaleControllers(FeatureLifetime activation)
    {
        if (nativeLayout is null)
        {
            return false;
        }

        if (selectedBackend == UpscaleBackend.NvidiaDLSS)
        {
            if (DrainTemporalController())
            {
                return true;
            }

            if (hardwareInfo is { IsNvidiaRTX: false })
            {
                DisposeDLSSController();
                return false;
            }

            dlssController ??= new(ResolveCurrentProfile, nativeLayout, activation);
            return false;
        }

        DisposeDLSSController();

        if (selectedBackend == UpscaleBackend.IntelXeSS)
        {
            if (hardwareInfo is not { Vendor: GPUVendor.Intel })
            {
                return DrainTemporalController();
            }

            if (temporalController is not null && temporalController.Backend != UpscaleBackend.IntelXeSS)
            {
                return DrainTemporalController();
            }

            if (!xessStore.TryResolveDLLPath(out var dllPath))
            {
                xessStore.EnsureAutoDownloadStarted(InstanceLifetime, OnXeSSRuntimeReady);
                return DrainTemporalController();
            }

            temporalController ??= new(UpscaleBackend.IntelXeSS, dllPath, ResolveCurrentProfile, nativeLayout);
            return false;
        }

        if (temporalController is not null && temporalController.Backend != UpscaleBackend.AmdFSR)
        {
            return DrainTemporalController();
        }

        temporalController ??= new(UpscaleBackend.AmdFSR, null, ResolveCurrentProfile, nativeLayout);
        return false;
    }

    private bool DrainTemporalController()
    {
        if (temporalController is null)
        {
            return false;
        }

        if (!temporalController.IsStopped)
        {
            temporalController.BeginStop();
            return true;
        }

        temporalController.Dispose();
        temporalController = null;
        gameSettings.ForceNextTick();
        return false;
    }

    private void DisposeDLSSController()
    {
        if (dlssController is not null)
        {
            dlssController.Dispose();
            dlssController = null;
        }
    }

    private void RefreshXeSSVersion() =>
        xessFileVersion = xessStore.ReadInstalledVersion();

    private void OnXeSSRuntimeReady() =>
        _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
        {
            xessImportError = string.Empty;
            RefreshXeSSVersion();
            gameSettings.ForceNextTick();
        });

    private void NotifySettingsChanged(bool rebuild)
    {
        dlssController?.OnSettingsChanged(rebuild);
        temporalController?.OnSettingsChanged(rebuild);
        gameSettings.ForceNextTick();
    }

    private async ValueTask ShutdownControllersAsync()
    {
        var needTemporalDrain = false;
        await Dispatch(() =>
        {
            if (temporalController is { IsStopped: false })
            {
                temporalController.BeginStop();
                needTemporalDrain = true;
            }
        }).ConfigureAwait(false);

        if (needTemporalDrain)
        {
            for (var frame = 0; frame < 3; frame++)
            {
                await Dispatch(() => temporalController?.Update(DateTime.UtcNow)).ConfigureAwait(false);
            }
        }

        await Dispatch(() =>
        {
            DisposeControllersImmediate();
            if (gameSettings.HasSavedBackups)
            {
                gameSettings.RestoreAll();
            }
        }).ConfigureAwait(false);
    }

    private void DisposeControllersImmediate()
    {
        pacingController?.Dispose();
        pacingController = null;
        temporalController?.Dispose();
        temporalController = null;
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
        if (!hardwareInfo.HasValue && hardwareTask is { IsCompleted: true } completed)
        {
            hardwareTask = null;
            hardwareInfo = completed.IsCompletedSuccessfully
                ? completed.Result
                : new(string.Empty, GPUVendor.Unknown, false, false, false, string.Empty);
        }

        if (hardwareInfo is { } current && !hardwareDeviceRefined)
        {
            var refined = RefineHardwareFromLiveDevice(current);
            if (refined != current)
            {
                hardwareInfo = refined;
                if (backendSyncedFromHardware && (!config.Backend.HasValue || !refined.SupportsBackend(selectedBackend)))
                {
                    selectedBackend = ResolvePreferredBackend(config.Backend, in refined);
                }
            }

            if (IsGameDeviceReady())
            {
                hardwareDeviceRefined = true;
            }
        }

        if (hardwareInfo is { } detected && !backendSyncedFromHardware)
        {
            selectedBackend           = ResolvePreferredBackend(config.Backend, in detected);
            backendSyncedFromHardware = true;
        }
    }

    private static unsafe bool IsGameDeviceReady() =>
        FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance() != null;



    private string Text(string suffix) => OmniLoc.Get(this, $"Feature.FrameOptimization.{suffix}");
}
