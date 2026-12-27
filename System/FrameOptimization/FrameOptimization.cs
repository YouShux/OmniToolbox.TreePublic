using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed partial class FrameOptimization : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System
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
            ["Feature.FrameOptimization.BackendSection.Help"] = "Feature.FrameOptimization.BackendSection.Help",
            ["Feature.FrameOptimization.Backend.Nvidia"] = "Feature.FrameOptimization.Backend.Nvidia",
            ["Feature.FrameOptimization.Backend.Nvidia.Current"] = "Feature.FrameOptimization.Backend.Nvidia.Current",
            ["Feature.FrameOptimization.Backend.Amd"] = "Feature.FrameOptimization.Backend.Amd",
            ["Feature.FrameOptimization.Backend.Amd.Current"] = "Feature.FrameOptimization.Backend.Amd.Current",
            ["Feature.FrameOptimization.Backend.Intel"] = "Feature.FrameOptimization.Backend.Intel",
            ["Feature.FrameOptimization.Backend.Intel.Current"] = "Feature.FrameOptimization.Backend.Intel.Current",
            ["Feature.FrameOptimization.PresetSection"] = "Feature.FrameOptimization.PresetSection",
            ["Feature.FrameOptimization.PresetSection.Help"] = "Feature.FrameOptimization.PresetSection.Help",
            ["Feature.FrameOptimization.Preset.UltraQuality"] = "Feature.FrameOptimization.Preset.UltraQuality",
            ["Feature.FrameOptimization.Preset.UltraQuality.FSR"] = "Feature.FrameOptimization.Preset.UltraQuality.FSR",
            ["Feature.FrameOptimization.Preset.Quality"] = "Feature.FrameOptimization.Preset.Quality",
            ["Feature.FrameOptimization.Preset.Balanced"] = "Feature.FrameOptimization.Preset.Balanced",
            ["Feature.FrameOptimization.Preset.Performance"] = "Feature.FrameOptimization.Preset.Performance",
            ["Feature.FrameOptimization.Preset.Custom"] = "Feature.FrameOptimization.Preset.Custom",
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
            ["Feature.FrameOptimization.Mode.Supersample125"] = "Feature.FrameOptimization.Mode.Supersample125",
            ["Feature.FrameOptimization.Mode.Supersample150"] = "Feature.FrameOptimization.Mode.Supersample150",
            ["Feature.FrameOptimization.Mode.Supersample175"] = "Feature.FrameOptimization.Mode.Supersample175",
            ["Feature.FrameOptimization.Mode.Supersample200"] = "Feature.FrameOptimization.Mode.Supersample200",
            ["Feature.FrameOptimization.Mode.Custom"] = "Feature.FrameOptimization.Mode.Custom",
            ["Feature.FrameOptimization.Mode.GameDefault"] = "Feature.FrameOptimization.Mode.GameDefault",
            ["Feature.FrameOptimization.CustomScale"] = "Feature.FrameOptimization.CustomScale",
            ["Feature.FrameOptimization.CustomScale.Help"] = "Feature.FrameOptimization.CustomScale.Help",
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
            ["Feature.FrameOptimization.ReflexMode"] = "Feature.FrameOptimization.ReflexMode",
            ["Feature.FrameOptimization.ReflexMode.Help"] = "Feature.FrameOptimization.ReflexMode.Help",
            ["Feature.FrameOptimization.Reflex.Off"] = "Feature.FrameOptimization.Reflex.Off",
            ["Feature.FrameOptimization.Reflex.On"] = "Feature.FrameOptimization.Reflex.On",
            ["Feature.FrameOptimization.Reflex.Boost"] = "Feature.FrameOptimization.Reflex.Boost",
            ["Feature.FrameOptimization.AntiLag.On"] = "Feature.FrameOptimization.AntiLag.On",
            ["Feature.FrameOptimization.AntiLag.Generic"] = "Feature.FrameOptimization.AntiLag.Generic",
            ["Feature.FrameOptimization.FrameCapSection"] = "Feature.FrameOptimization.FrameCapSection",
            ["Feature.FrameOptimization.FrameCapAuto"] = "Feature.FrameOptimization.FrameCapAuto",
            ["Feature.FrameOptimization.FrameCapAuto.Help"] = "Feature.FrameOptimization.FrameCapAuto.Help",
            ["Feature.FrameOptimization.FrameCapAuto.FSR.Help"] = "Feature.FrameOptimization.FrameCapAuto.FSR.Help",
            ["Feature.FrameOptimization.FrameCapAuto.XeSS.Help"] = "Feature.FrameOptimization.FrameCapAuto.XeSS.Help",
            ["Feature.FrameOptimization.FrameCapManual"] = "Feature.FrameOptimization.FrameCapManual",
            ["Feature.FrameOptimization.FrameCapManual.Help"] = "Feature.FrameOptimization.FrameCapManual.Help",
            ["Feature.FrameOptimization.XeSS.Download"] = "Feature.FrameOptimization.XeSS.Download",
            ["Feature.FrameOptimization.XeSS.CancelDownload"] = "Feature.FrameOptimization.XeSS.CancelDownload",
            ["Feature.FrameOptimization.XeSS.ImportLocal"] = "Feature.FrameOptimization.XeSS.ImportLocal",
            ["Feature.FrameOptimization.XeSS.ImportDialogTitle"] = "Feature.FrameOptimization.XeSS.ImportDialogTitle",
            ["Feature.FrameOptimization.XeSS.ImportDialogTitle.DX12"] = "Feature.FrameOptimization.XeSS.ImportDialogTitle.DX12",
            ["Feature.FrameOptimization.XeSS.OpenRepo"] = "Feature.FrameOptimization.XeSS.OpenRepo",
            ["Feature.FrameOptimization.XeSS.RuntimeError"] = "Feature.FrameOptimization.XeSS.RuntimeError",
            ["Feature.FrameOptimization.FSREngineSection"] = "Feature.FrameOptimization.FSREngineSection",
            ["Feature.FrameOptimization.FSREngineSection.Help"] = "Feature.FrameOptimization.FSREngineSection.Help",
            ["Feature.FrameOptimization.FSREngine.Native31"] = "Feature.FrameOptimization.FSREngine.Native31",
            ["Feature.FrameOptimization.FSREngine.DX12FSR4"] = "Feature.FrameOptimization.FSREngine.DX12FSR4",
            ["Feature.FrameOptimization.DLSSTransportSection"] = "Feature.FrameOptimization.DLSSTransportSection",
            ["Feature.FrameOptimization.DLSSTransportSection.Help"] = "Feature.FrameOptimization.DLSSTransportSection.Help",
            ["Feature.FrameOptimization.DLSSTransport.NativeDX11"] = "Feature.FrameOptimization.DLSSTransport.NativeDX11",
            ["Feature.FrameOptimization.DLSSTransport.DX12Bridge"] = "Feature.FrameOptimization.DLSSTransport.DX12Bridge",
            ["Feature.FrameOptimization.TransportSection"] = "Feature.FrameOptimization.TransportSection",
            ["Feature.FrameOptimization.TransportSection.Help"] = "Feature.FrameOptimization.TransportSection.Help",
            ["Feature.FrameOptimization.Transport.AutoDX12"] = "Feature.FrameOptimization.Transport.AutoDX12",
            ["Feature.FrameOptimization.Transport.AutoDX11"] = "Feature.FrameOptimization.Transport.AutoDX11",
            ["Feature.FrameOptimization.Transport.NeedsRTX"] = "Feature.FrameOptimization.Transport.NeedsRTX",
            ["Feature.FrameOptimization.StatusRuntimeActive"] = "Feature.FrameOptimization.StatusRuntimeActive",
            ["Feature.FrameOptimization.StatusFSR4Missing"] = "Feature.FrameOptimization.StatusFSR4Missing",
            ["Feature.FrameOptimization.StatusFSR4Downloading"] = "Feature.FrameOptimization.StatusFSR4Downloading",
            ["Feature.FrameOptimization.StatusFSR4NeedsRuntime"] = "Feature.FrameOptimization.StatusFSR4NeedsRuntime",
            ["Feature.FrameOptimization.FSR4.ImportDialogTitle"] = "Feature.FrameOptimization.FSR4.ImportDialogTitle",
            ["Feature.FrameOptimization.FSR4.PartialHint"] = "Feature.FrameOptimization.FSR4.PartialHint",
            ["Feature.FrameOptimization.StatusXeSSDX12Info"] = "Feature.FrameOptimization.StatusXeSSDX12Info",
            ["Feature.FrameOptimization.StatusXeSSDX12Downloading"] = "Feature.FrameOptimization.StatusXeSSDX12Downloading",
            ["Feature.FrameOptimization.StatusXeSSDX12NeedsRuntime"] = "Feature.FrameOptimization.StatusXeSSDX12NeedsRuntime",
            ["Feature.FrameOptimization.StatusDLSS12Waiting"] = "Feature.FrameOptimization.StatusDLSS12Waiting",
            ["Feature.FrameOptimization.StatusDLSS11Error"] = "Feature.FrameOptimization.StatusDLSS11Error",
            ["Feature.FrameOptimization.StatusDLSS12Error"] = "Feature.FrameOptimization.StatusDLSS12Error",
            ["Feature.FrameOptimization.DLSS5.Enable"] = "Feature.FrameOptimization.DLSS5.Enable",
            ["Feature.FrameOptimization.DLSS5.Enable.Help"] = "Feature.FrameOptimization.DLSS5.Enable.Help",
            ["Feature.FrameOptimization.DLSS5.DownloadCommunity"] = "Feature.FrameOptimization.DLSS5.DownloadCommunity",
            ["Feature.FrameOptimization.DLSS5.OpenMirror"] = "Feature.FrameOptimization.DLSS5.OpenMirror",
            ["Feature.FrameOptimization.DLSS5.MirrorNotice"] = "Feature.FrameOptimization.DLSS5.MirrorNotice",
            ["Feature.FrameOptimization.DLSS5.Downloading"] = "Feature.FrameOptimization.DLSS5.Downloading",
            ["Feature.FrameOptimization.DLSS5.ImportLocal"] = "Feature.FrameOptimization.DLSS5.ImportLocal",
            ["Feature.FrameOptimization.DLSS5.ImportDialogTitle"] = "Feature.FrameOptimization.DLSS5.ImportDialogTitle",
            ["Feature.FrameOptimization.DLSS5.NeedsDLL"] = "Feature.FrameOptimization.DLSS5.NeedsDLL",
            ["Feature.FrameOptimization.DLSS5.StatusReady"] = "Feature.FrameOptimization.DLSS5.StatusReady",
            ["Feature.FrameOptimization.DLSS5.StatusActive"] = "Feature.FrameOptimization.DLSS5.StatusActive",
            ["Feature.FrameOptimization.DLSS5.StatusBypassed"] = "Feature.FrameOptimization.DLSS5.StatusBypassed",
            ["Feature.FrameOptimization.DLSS5.Style"] = "Feature.FrameOptimization.DLSS5.Style",
            ["Feature.FrameOptimization.DLSS5.Style.Standard"] = "Feature.FrameOptimization.DLSS5.Style.Standard",
            ["Feature.FrameOptimization.DLSS5.Style.Enhanced"] = "Feature.FrameOptimization.DLSS5.Style.Enhanced",
            ["Feature.FrameOptimization.DLSS5.Style.Soft"] = "Feature.FrameOptimization.DLSS5.Style.Soft",
            ["Feature.FrameOptimization.DLSS5.Style.Help"] = "Feature.FrameOptimization.DLSS5.Style.Help",
            ["Feature.FrameOptimization.DLSS5.Intensity"] = "Feature.FrameOptimization.DLSS5.Intensity",
            ["Feature.FrameOptimization.DLSS5.Intensity.Help"] = "Feature.FrameOptimization.DLSS5.Intensity.Help",
            ["Feature.FrameOptimization.DLSS5.LocalStructure"] = "Feature.FrameOptimization.DLSS5.LocalStructure",
            ["Feature.FrameOptimization.DLSS5.LocalStructure.Help"] = "Feature.FrameOptimization.DLSS5.LocalStructure.Help",
            ["Feature.FrameOptimization.DLSS5.LocalTone"] = "Feature.FrameOptimization.DLSS5.LocalTone",
            ["Feature.FrameOptimization.DLSS5.LocalTone.Help"] = "Feature.FrameOptimization.DLSS5.LocalTone.Help",
            ["Feature.FrameOptimization.FrameGenSection"] = "Feature.FrameOptimization.FrameGenSection",
            ["Feature.FrameOptimization.FrameGen.Enable.Help"] = "Feature.FrameOptimization.FrameGen.Enable.Help",
            ["Feature.FrameOptimization.FrameGen.Mode.Off"] = "Feature.FrameOptimization.FrameGen.Mode.Off",
            ["Feature.FrameOptimization.FrameGen.Mode.FSR2x"] = "Feature.FrameOptimization.FrameGen.Mode.FSR2x",
            ["Feature.FrameOptimization.FrameGen.Mode.DLSS2x"] = "Feature.FrameOptimization.FrameGen.Mode.DLSS2x",
            ["Feature.FrameOptimization.FrameGen.Mode.DLSS3x"] = "Feature.FrameOptimization.FrameGen.Mode.DLSS3x",
            ["Feature.FrameOptimization.FrameGen.Mode.DLSS4x"] = "Feature.FrameOptimization.FrameGen.Mode.DLSS4x",
            ["Feature.FrameOptimization.FrameGen.Mode.DLSS6x"] = "Feature.FrameOptimization.FrameGen.Mode.DLSS6x",
            ["Feature.FrameOptimization.FrameGen.DLSSFallbackHint"] = "Feature.FrameOptimization.FrameGen.DLSSFallbackHint",
            ["Feature.FrameOptimization.FrameGen.Sm86.Download"] = "Feature.FrameOptimization.FrameGen.Sm86.Download",
            ["Feature.FrameOptimization.FrameGen.Sm86.OpenRelease"] = "Feature.FrameOptimization.FrameGen.Sm86.OpenRelease",
            ["Feature.FrameOptimization.FrameGen.Sm86.Downloading"] = "Feature.FrameOptimization.FrameGen.Sm86.Downloading",
            ["Feature.FrameOptimization.FrameGen.Sm86.PendingRestart"] = "Feature.FrameOptimization.FrameGen.Sm86.PendingRestart",
            ["Feature.FrameOptimization.FrameGen.Sm86.Uninstall"] = "Feature.FrameOptimization.FrameGen.Sm86.Uninstall",
            ["Feature.FrameOptimization.FrameGen.Sm86.UninstallPendingRestart"] = "Feature.FrameOptimization.FrameGen.Sm86.UninstallPendingRestart",
            ["Feature.FrameOptimization.FrameGen.Sm86.Notice"] = "Feature.FrameOptimization.FrameGen.Sm86.Notice",
            ["Feature.FrameOptimization.FrameGen.DLSSImportDialogTitle"] = "Feature.FrameOptimization.FrameGen.DLSSImportDialogTitle",
            ["Feature.FrameOptimization.FrameGen.DLSSDownloading"] = "Feature.FrameOptimization.FrameGen.DLSSDownloading",
            ["Feature.FrameOptimization.FrameGen.ImportDialogTitle"] = "Feature.FrameOptimization.FrameGen.ImportDialogTitle",
            ["Feature.FrameOptimization.FrameGen.PartialHint"] = "Feature.FrameOptimization.FrameGen.PartialHint",
            ["Feature.FrameOptimization.FrameGen.Downloading"] = "Feature.FrameOptimization.FrameGen.Downloading",
            ["Feature.FrameOptimization.FrameGen.NeedsRuntime"] = "Feature.FrameOptimization.FrameGen.NeedsRuntime",
            ["Feature.FrameOptimization.FrameGen.HooksUnavailable"] = "Feature.FrameOptimization.FrameGen.HooksUnavailable",
            ["Feature.FrameOptimization.FrameGen.DriverConflict"] = "Feature.FrameOptimization.FrameGen.DriverConflict",
            ["Feature.FrameOptimization.FrameGen.Paused"] = "Feature.FrameOptimization.FrameGen.Paused",
            ["Feature.FrameOptimization.FrameGen.WaitingUpscaler"] = "Feature.FrameOptimization.FrameGen.WaitingUpscaler",
            ["Feature.FrameOptimization.FrameGen.Starting"] = "Feature.FrameOptimization.FrameGen.Starting",
            ["Feature.FrameOptimization.FrameGen.StatusActive"] = "Feature.FrameOptimization.FrameGen.StatusActive",
            ["Feature.FrameOptimization.FrameGen.StatusSlow"] = "Feature.FrameOptimization.FrameGen.StatusSlow",
            ["Feature.FrameOptimization.FrameGen.StatusError"] = "Feature.FrameOptimization.FrameGen.StatusError",
            ["Feature.FrameOptimization.FrameGen.StatusReady"] = "Feature.FrameOptimization.FrameGen.StatusReady",
            ["Feature.FrameOptimization.DebugLog"] = "Feature.FrameOptimization.DebugLog"
        });

    internal enum TelemetryLatencyKind
    {
        Off,
        ReflexOn,
        ReflexBoost,
        AntiLag2,
        GenericCap
    }

    internal enum TelemetrySyncKind
    {
        FixedRefresh,
        GSync,
        FreeSync,
        AdaptiveSync,
        RefreshLock
    }

    internal sealed record PipelineTelemetrySnapshot
    (
        string               GPUName,
        string               UpscalerShortName,
        string               UpscalerLabel,
        uint                 RenderWidth,
        uint                 RenderHeight,
        uint                 OutputWidth,
        uint                 OutputHeight,
        bool                 ResolutionStable,
        int                  FrameMultiplier,
        string               FrameGenLabel,
        bool                 FrameGenKeepingUp,
        TelemetryLatencyKind LatencyKind,
        TelemetrySyncKind    SyncKind,
        double               RefreshHz,
        float                CapShownFPS,
        bool                 CapAuto,
        bool                 HasMeasuredPresentStats = false,
        float                MeasuredNativeFPS       = 0f,
        float                MeasuredPresentedFPS    = 0f,
        float                MeasuredGeneratedPerSec = 0f,
        float                PresentedP50MS          = 0f,
        float                PresentedP99MS          = 0f,
        float                FrameGenLateRatio       = 0f
    );

    private static int                        activeFrameMultiplier = 1;
    private static PipelineTelemetrySnapshot? currentTelemetry;
    private static int                        debugLogEnabled;

    internal static int ActiveFrameMultiplier => Math.Max(1, Volatile.Read(ref activeFrameMultiplier));

    internal static PipelineTelemetrySnapshot? CurrentTelemetry => Volatile.Read(ref currentTelemetry);

    private static bool IsDebugLogEnabled => Volatile.Read(ref debugLogEnabled) != 0;

    private void SyncDebugLogFlag() => Volatile.Write(ref debugLogEnabled, config.EnableDebugLog ? 1 : 0);

    private readonly Settings                config;
    private readonly Action                  saveConfig;
    private readonly GameSettingsManager     gameSettings;
    private readonly XeSSRuntimeStore        xessStore         = new();
    private readonly FSR4RuntimeStore        fsr4Store         = new();
    private readonly FSRFrameGenRuntimeStore frameGenStore     = new();
    private readonly DLSSGRuntimeStore       dlssgStore        = new();
    private readonly Sm86ProxyRuntimeStore   sm86Store         = new();
    private readonly DLSS5RuntimeStore       dlss5Store        = new();
    private readonly FrameGenFrameMailbox    frameGenMailbox   = new();
    private readonly FileDialogManager       runtimeFileDialog = new();

    private ResolvedNativeLayout?     nativeLayout;
    private Task<GPUDetectionResult>? hardwareTask;
    private GPUDetectionResult?       hardwareInfo;
    private bool                      hardwareDeviceRefined;
    private string                    xessDX11Path     = string.Empty;
    private string                    xessDX12Path     = string.Empty;
    private string                    fsr4LoaderPath           = string.Empty;
    private string                    fsr4UpscalerPath         = string.Empty;
    private bool                      fsr4HasPartial;
    private long                      fsr4PendingDownloadBytes = FSR4RuntimeStore.PACKAGE_BYTES;
    private string                    fgLoaderPath             = string.Empty;
    private string                    fgDLLPath                = string.Empty;
    private bool                      fgHasPartial;
    private long                      fgPendingDownloadBytes   = FSRFrameGenRuntimeStore.PACKAGE_BYTES;
    private string                    dlssgPath        = string.Empty;
    private string                    sm86ManagedProxyName = string.Empty;
    private bool                      sm86UninstalledPendingRestart;
    private string                    dlss5Path        = string.Empty;
    private string                    dlss5FileVersion = string.Empty;
    private string                    xessImportError  = string.Empty;
    private string                    fsr4ImportError  = string.Empty;
    private string                    fgImportError    = string.Empty;
    private string                    dlssgImportError = string.Empty;
    private string                    sm86ActionError  = string.Empty;
    private string                    dlss5ImportError = string.Empty;
    private UpscaleBackend            selectedBackend;
    private bool                      backendSyncedFromHardware;
    private bool                      pendingDLSS5MigrationSave;
    private bool                      pendingNGXSessionReload;
    private bool                      runtimeVersionsInitialized;
    private int                       lastPanelDrawFrame = -100;

    private DLSSController?           dlssController;
    private TemporalShimController?   temporalController;
    private FrameGenController?       frameGenController;
    private FramePacingController?    pacingController;
    private DateTime                  nextFPSRolloverUTC;
    private long                      nextTelemetryPublishTick;

    public FrameOptimization
    (
        Settings config,
        Action   saveConfig
    )
    {
        this.config               = config;
        this.saveConfig           = saveConfig;
        pendingDLSS5MigrationSave = config.MigrateDLSS5TuningIfNeeded();
        gameSettings              = new(config, saveConfig);
        selectedBackend           = config.Backend ?? UpscaleBackend.NvidiaDLSS;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        if (!runtimeVersionsInitialized)
            RefreshRuntimeVersions();
        EnsureHardwareDetection();
        CollectHardwareDetection();
        FlushPendingConfigMigration();

        if (hardwareInfo is { } hw && (!IsPanelCurrentlyOpen() || !hw.SupportsBackend(selectedBackend)))
        {
            SyncBackendFromPreferences();
        }

        nextFPSRolloverUTC       = DateTime.UtcNow.AddSeconds(1d);
        nextTelemetryPublishTick = 0L;
        pendingNGXSessionReload  = false;
        SyncDebugLogFlag();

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
        Volatile.Write(ref activeFrameMultiplier, 1);
        Volatile.Write(ref currentTelemetry, null);
        Volatile.Write(ref debugLogEnabled, 0);
        nextTelemetryPublishTick = 0L;
        pendingNGXSessionReload  = false;
    }

    protected override void OnDestroy()
    {
        xessStore.Dispose();
        fsr4Store.Dispose();
        frameGenStore.Dispose();
        dlssgStore.Dispose();
        sm86Store.Dispose();
        dlss5Store.Dispose();
    }

    public override bool HasSettings => true;

    public override bool ResetSettings()
    {
        config.ResetToDefaults();
        SyncDebugLogFlag();
        SyncBackendFromPreferences();
        NotifySettingsChanged(rebuild: true);
        return true;
    }

    private EffectiveProfile ResolveCurrentProfile() =>
        config.ResolveProfile(selectedBackend);

    private UpscaleBackend GetRecommendedBackend() =>
        hardwareInfo?.RecommendedBackend ?? UpscaleBackend.NvidiaDLSS;

    private bool IsXeSSD3D12Mode() =>
        hardwareInfo is not { Vendor: GPUVendor.Intel };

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

    private const long SETTINGS_REBUILD_DEBOUNCE_MS = 300L;

    private bool pendingSettingsRebuild;
    private long pendingSettingsRebuildDeadline;
    private long diagUpdateTotalTicks;
    private long diagUpdateMaxTicks;
    private int  diagUpdateFrames;
    private long nextUpdateDiagLogTick;

    private void OnUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        var debugLog = config.EnableDebugLog;
        Volatile.Write(ref debugLogEnabled, debugLog ? 1 : 0);
        var updateStartQPC = debugLog ? Stopwatch.GetTimestamp() : 0L;
        try
        {
            OnUpdateCore();
        }
        finally
        {
            if (debugLog)
            {
                RecordUpdateDiag(Stopwatch.GetTimestamp() - updateStartQPC);
            }
            else if (diagUpdateFrames != 0)
            {
                diagUpdateTotalTicks  = 0L;
                diagUpdateMaxTicks    = 0L;
                diagUpdateFrames      = 0;
                nextUpdateDiagLogTick = 0L;
            }
        }
    }

    private void RecordUpdateDiag(long elapsedTicks)
    {
        if (elapsedTicks < 0L)
        {
            return;
        }

        diagUpdateTotalTicks += elapsedTicks;
        if (elapsedTicks > diagUpdateMaxTicks)
        {
            diagUpdateMaxTicks = elapsedTicks;
        }

        diagUpdateFrames++;
        var nowTick = Environment.TickCount64;
        if (nowTick < nextUpdateDiagLogTick || diagUpdateFrames < 8)
        {
            return;
        }

        nextUpdateDiagLogTick = nowTick + 2_000L;
        var freq = (double)Stopwatch.Frequency;
        var avgMS = diagUpdateTotalTicks * 1000.0 / (freq * diagUpdateFrames);
        var maxMS = diagUpdateMaxTicks * 1000.0 / freq;
        DalamudServices.PluginLog.Information(
            $"[OmniPerfDiag] [FrameOptimization] OnUpdate: frames={diagUpdateFrames} avg={avgMS:0.00}ms max={maxMS:0.00}ms");
        diagUpdateTotalTicks = 0L;
        diagUpdateMaxTicks   = 0L;
        diagUpdateFrames     = 0;
    }

    private void OnUpdateCore()
    {

        FlushDebouncedSettingsRebuild();
        CollectHardwareDetection();
        var nowUTC = DateTime.UtcNow;
        if (nowUTC >= nextFPSRolloverUTC)
        {
            nextFPSRolloverUTC = nowUTC.AddSeconds(1d);
            pacingController?.RefreshPresentMetrics();
        }

        var pacing = pacingController;
        if (pacing is null)
        {
            return;
        }

        var currentProfile = ResolveCurrentProfile();
        var isNvidiaRTX = hardwareInfo is { IsNvidiaRTX: true };
        if (currentProfile.EnableFrameGeneration &&
            currentProfile.Backend == UpscaleBackend.NvidiaDLSS &&
            isNvidiaRTX &&
            dlssgPath.Length == 0 &&
            !NvNgxD3D12Runtime.HasSm86BundledRuntime())
        {
            dlssgStore.EnsureAutoPrepareStarted(InstanceLifetime, OnDLSSGRuntimeReady);
        }

        if (pendingNGXSessionReload)
        {
            var drainingTemporal = temporalController is { ExecutionMode: TemporalExecutionMode.DLSSDX12 } &&
                DrainTemporalController();
            var drainingFG = frameGenController is not null && frameGenController.TickReloadDrain();
            if (!drainingTemporal && !drainingFG)
            {
                pendingNGXSessionReload = false;
            }
            else
            {
                pacing.FrameStart(in currentProfile);
                pacing.Update(nowUTC);
                dlssController?.Update(nowUTC);
                temporalController?.Update(nowUTC);
                return;
            }
        }

        var transitioningTemporal = SyncUpscaleControllers(Activation);

        frameGenController?.SetRuntimePaths(fgLoaderPath, fgDLLPath);
        if (frameGenController is not null)
        {
            frameGenController.CollectGPUTimestamps = config.EnableDebugLog;
        }

        frameGenController?.Update(in currentProfile, isNvidiaRTX, dlssgPath.Length > 0, dlssgStore.IsPreparing);

        pacing.FrameStart(in currentProfile);
        pacing.Update(nowUTC);
        var multiplier = Math.Max(1, pacing.FrameMultiplier);
        Volatile.Write(ref activeFrameMultiplier, multiplier);
        dlssController?.Update(nowUTC);
        temporalController?.Update(nowUTC);
        PublishTelemetryIfNeeded(in currentProfile, pacing, multiplier);

        if (!transitioningTemporal && hardwareInfo is { } hw && gameSettings.Tick(nowUTC, currentProfile, hw, pacing))
        {
            dlssController?.OnSettingsChanged(rebuild: true);
            temporalController?.OnSettingsChanged(rebuild: true);
        }
    }

    private void InitializeControllers(FeatureLifetime activation)
    {
        nativeLayout       ??= NativeLayoutResolver.ResolveForCurrentProcess();
        pacingController     = new(ResolveCurrentProfile, nativeLayout, activation, () => frameGenController, () => config.EnableDebugLog);
        frameGenController   = new(
            frameGenMailbox,
            () => pacingController?.HasDriverFrameGenConflict == true,
            () => pacingController?.IsFullscreen == true,
            (startQPC, endQPC, isGenerated) => pacingController?.RecordExternalPresentSample(startQPC, endQPC, isGenerated));
        frameGenController.SetRuntimePaths(fgLoaderPath, fgDLLPath);
        SyncUpscaleControllers(activation);
    }

    private bool SyncUpscaleControllers(FeatureLifetime activation)
    {
        if (nativeLayout is null)
        {
            return false;
        }

        var profile = ResolveCurrentProfile();

        if (selectedBackend == UpscaleBackend.NvidiaDLSS && !profile.UsesTemporalShim)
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

            dlssController ??= new(ResolveCurrentProfile, nativeLayout, activation, frameGenMailbox);
            return false;
        }

        DisposeDLSSController();

        if (selectedBackend == UpscaleBackend.NvidiaDLSS)
        {
            if (hardwareInfo is { IsNvidiaRTX: false })
            {
                return DrainTemporalController();
            }

            if (profile.UsesNativeDX11DLSSSupersample)
            {
                if (temporalController is not null && !temporalController.MatchesRuntime(TemporalExecutionMode.DLSSNativeDX11, null))
                {
                    return DrainTemporalController();
                }

                temporalController ??= new(
                    UpscaleBackend.NvidiaDLSS,
                    TemporalExecutionMode.DLSSNativeDX11,
                    new(
                        XeSSPath: null,
                        FSR4LoaderPath: null,
                        FSR4UpscalerPath: null,
                        DLSS5Path: null,
                        DLSSFileVersion: hardwareInfo?.DLSSFileVersion ?? string.Empty,
                        DLSS5FileVersion: string.Empty,
                        AllowDLSS5Neural: false),
                    ResolveCurrentProfile,
                    nativeLayout,
                    frameGenMailbox);
                return false;
            }

            var resolvedDLSS5 = dlss5Path.Length > 0 ? dlss5Path : null;
            if (temporalController is not null && !temporalController.MatchesRuntime(TemporalExecutionMode.DLSSDX12, resolvedDLSS5))
            {
                return DrainTemporalController();
            }

            temporalController ??= new(
                UpscaleBackend.NvidiaDLSS,
                TemporalExecutionMode.DLSSDX12,
                new(
                    XeSSPath: null,
                    FSR4LoaderPath: null,
                    FSR4UpscalerPath: null,
                    DLSS5Path: resolvedDLSS5,
                    DLSSFileVersion: hardwareInfo?.DLSSFileVersion ?? string.Empty,
                    DLSS5FileVersion: dlss5FileVersion,
                    AllowDLSS5Neural: true),
                ResolveCurrentProfile,
                nativeLayout,
                frameGenMailbox);
            return false;
        }

        if (selectedBackend == UpscaleBackend.IntelXeSS)
        {
            if (!hardwareInfo.HasValue)
            {
                return false;
            }

            var useD3D12 = IsXeSSD3D12Mode();
            var mode = useD3D12 ? TemporalExecutionMode.XeSSDX12 : TemporalExecutionMode.XeSSNativeDX11;
            if (temporalController is not null && !temporalController.MatchesRuntime(mode, null))
            {
                return DrainTemporalController();
            }

            var dllPath = useD3D12 ? xessDX12Path : xessDX11Path;
            if (dllPath.Length == 0)
            {
                xessStore.EnsureAutoDownloadStarted(useD3D12, InstanceLifetime, OnXeSSRuntimeReady);
                return DrainTemporalController();
            }

            temporalController ??= new(
                UpscaleBackend.IntelXeSS,
                mode,
                new(
                    XeSSPath: dllPath,
                    FSR4LoaderPath: null,
                    FSR4UpscalerPath: null,
                    DLSS5Path: null,
                    DLSSFileVersion: string.Empty,
                    DLSS5FileVersion: string.Empty,
                    AllowDLSS5Neural: false),
                ResolveCurrentProfile,
                nativeLayout,
                frameGenMailbox);
            return false;
        }

        if (profile.FSREngine == AmdFSREngine.DX12FSR4)
        {
            if (temporalController is not null && !temporalController.MatchesRuntime(TemporalExecutionMode.FSR4DX12, null))
            {
                return DrainTemporalController();
            }

            if (fsr4LoaderPath.Length == 0 || fsr4UpscalerPath.Length == 0)
            {
                fsr4Store.EnsureAutoDownloadStarted(InstanceLifetime, OnFSR4RuntimeReady);
                return DrainTemporalController();
            }

            temporalController ??= new(
                UpscaleBackend.AmdFSR,
                TemporalExecutionMode.FSR4DX12,
                new(
                    XeSSPath: null,
                    FSR4LoaderPath: fsr4LoaderPath,
                    FSR4UpscalerPath: fsr4UpscalerPath,
                    DLSS5Path: null,
                    DLSSFileVersion: string.Empty,
                    DLSS5FileVersion: string.Empty,
                    AllowDLSS5Neural: false),
                ResolveCurrentProfile,
                nativeLayout,
                frameGenMailbox);
            return false;
        }

        if (temporalController is not null && !temporalController.MatchesRuntime(TemporalExecutionMode.FSR31Native, null))
        {
            return DrainTemporalController();
        }

        temporalController ??= new(
            UpscaleBackend.AmdFSR,
            TemporalExecutionMode.FSR31Native,
            new(null, null, null, null, string.Empty, string.Empty, false),
            ResolveCurrentProfile,
            nativeLayout,
            frameGenMailbox);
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

    private void RefreshRuntimeVersions()
    {
        runtimeVersionsInitialized = true;
        xessDX11Path = xessStore.TryResolveDLLPath(useD3D12: false, out var dx11) ? dx11 : string.Empty;
        xessDX12Path = xessStore.TryResolveDLLPath(useD3D12: true, out var dx12) ? dx12 : string.Empty;

        if (fsr4Store.TryResolvePaths(out var loader, out var upscaler))
        {
            fsr4LoaderPath           = loader;
            fsr4UpscalerPath         = upscaler;
            fsr4HasPartial           = false;
            fsr4PendingDownloadBytes = 0L;
        }
        else
        {
            fsr4LoaderPath           = string.Empty;
            fsr4UpscalerPath         = string.Empty;
            fsr4HasPartial           = fsr4Store.HasLoaderOnly || fsr4Store.HasUpscalerOnly;
            fsr4PendingDownloadBytes = fsr4Store.GetPendingDownloadBytes();
        }

        if (frameGenStore.TryResolvePaths(out var fgLoader, out var fgDll))
        {
            fgLoaderPath           = fgLoader;
            fgDLLPath              = fgDll;
            fgHasPartial           = false;
            fgPendingDownloadBytes = 0L;
        }
        else
        {
            fgLoaderPath           = string.Empty;
            fgDLLPath              = string.Empty;
            fgHasPartial           = frameGenStore.HasLoaderOnly || frameGenStore.HasFrameGenOnly;
            fgPendingDownloadBytes = frameGenStore.GetPendingDownloadBytes();
        }

        dlssgPath        = dlssgStore.TryResolveDLLPath(out var resolvedDLSSG) ? resolvedDLSSG : string.Empty;
        sm86ManagedProxyName = sm86Store.ReadManagedProxyName();
        dlss5Path        = dlss5Store.TryResolveDLLPath(out var nrPath) ? nrPath : string.Empty;
        dlss5FileVersion = dlss5Path.Length > 0 ? PEBinaryValidator.ReadFileVersion(dlss5Path) : string.Empty;
    }

    private void OnXeSSRuntimeReady() =>
        _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
        {
            xessImportError = string.Empty;
            RefreshRuntimeVersions();
            gameSettings.ForceNextTick();
        });

    private void OnFSR4RuntimeReady() =>
        _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
        {
            fsr4ImportError = string.Empty;
            RefreshRuntimeVersions();
            gameSettings.ForceNextTick();
        });

    private void OnFrameGenRuntimeReady() =>
        _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
        {
            fgImportError = string.Empty;
            RefreshRuntimeVersions();
            frameGenController?.SetRuntimePaths(fgLoaderPath, fgDLLPath);
            frameGenController?.ResetFailure();
        });

    private void OnDLSSGRuntimeReady() =>
        _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
        {
            dlssgImportError = string.Empty;
            RefreshRuntimeVersions();
            if (dlssgPath.Length > 0 && IsEnabled && !Activation.IsStopping)
            {
                pendingNGXSessionReload = true;
            }

            frameGenController?.ResetFailure();
        });

    private void OnSm86RuntimeReady() =>
        _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
        {
            sm86ActionError = string.Empty;
            RefreshRuntimeVersions();
        });

    private void OnDLSS5RuntimeReady() =>
        _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
        {
            dlss5ImportError = string.Empty;
            RefreshRuntimeVersions();
            NotifySettingsChanged(rebuild: true);
        });

    internal static bool ShouldFlushDebouncedRebuild
    (
        bool pending,
        long nowTick,
        long deadlineTick
    ) => pending && nowTick >= deadlineTick;

    private void FlushDebouncedSettingsRebuild()
    {
        if (!ShouldFlushDebouncedRebuild(pendingSettingsRebuild, Environment.TickCount64, pendingSettingsRebuildDeadline))
        {
            return;
        }

        pendingSettingsRebuild         = false;
        pendingSettingsRebuildDeadline = 0L;
        dlssController?.OnSettingsChanged(rebuild: true);
        temporalController?.OnSettingsChanged(rebuild: true);
        frameGenController?.ResetFailure();
        gameSettings.ForceNextTick();
    }

    private void NotifySettingsChanged(bool rebuild)
    {
        if (rebuild)
        {
            pendingSettingsRebuild         = true;
            pendingSettingsRebuildDeadline = Environment.TickCount64 + SETTINGS_REBUILD_DEBOUNCE_MS;
            return;
        }

        dlssController?.OnSettingsChanged(rebuild: false);
        temporalController?.OnSettingsChanged(rebuild: false);
        gameSettings.ForceNextTick();
    }

    private void FlushPendingConfigMigration()
    {
        if (!pendingDLSS5MigrationSave)
        {
            return;
        }

        pendingDLSS5MigrationSave = false;
        saveConfig();
    }

    private async ValueTask ShutdownControllersAsync()
    {
        var needDrain = false;
        await Dispatch(() =>
        {
            if (temporalController is { IsStopped: false })
            {
                temporalController.BeginStop();
                needDrain = true;
            }

            if (frameGenController is { IsDrained: false })
            {
                frameGenController.BeginStop();
                needDrain = true;
            }
        }).ConfigureAwait(false);

        if (needDrain)
        {
            for (var frame = 0; frame < 3; frame++)
            {
                await Dispatch(() =>
                {
                    temporalController?.Update(DateTime.UtcNow);
                    var profile = ResolveCurrentProfile();
                    frameGenController?.Update(in profile, hardwareInfo is { IsNvidiaRTX: true }, dlssgPath.Length > 0, preparingDLSSG: false);
                }).ConfigureAwait(false);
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

    private void PublishTelemetryIfNeeded
    (
        in EffectiveProfile   profile,
        FramePacingController pacing,
        int                   multiplier
    )
    {
        var nowTick = Environment.TickCount64;
        if (nowTick < nextTelemetryPublishTick)
        {
            return;
        }

        nextTelemetryPublishTick = nowTick + 250L;

        var backend = selectedBackend;
        var upscalerShort = string.Empty;
        var upscalerLabel = string.Empty;
        var renderW = 0U;
        var renderH = 0U;
        var outputW = 0U;
        var outputH = 0U;
        var stable = true;

        if (profile.UsesTemporalShim)
        {
            if (temporalController is { } tc && tc.Backend == backend && tc.Status.OutputHeight != 0U)
            {
                renderW       = tc.Status.RenderWidth;
                renderH       = tc.Status.RenderHeight;
                outputW       = tc.Status.OutputWidth;
                outputH       = tc.Status.OutputHeight;
                stable        = tc.Status.Stable;
                upscalerShort = backend switch
                {
                    UpscaleBackend.AmdFSR    => "FSR",
                    UpscaleBackend.IntelXeSS => "XeSS",
                    _                        => "DLSS"
                };
                var baseLabel = tc.ActiveRuntimeLabel.Length > 0 ? tc.ActiveRuntimeLabel : upscalerShort;
                upscalerLabel = tc.ExecutionMode == TemporalExecutionMode.DLSSDX12 &&
                                tc.NeuralStatusLabel.Length > 0 &&
                                !tc.NeuralStatusLabel.Contains(':', StringComparison.Ordinal)
                    ? $"{baseLabel} + NR"
                    : baseLabel;
            }
        }
        else if (dlssController is { } dc && dc.Status.OutputHeight != 0U)
        {
            renderW       = dc.Status.RenderWidth;
            renderH       = dc.Status.RenderHeight;
            outputW       = dc.Status.OutputWidth;
            outputH       = dc.Status.OutputHeight;
            stable        = dc.Status.Stable;
            upscalerShort = "DLSS";
            upscalerLabel = hardwareInfo is { DLSSFileVersion.Length: > 0 } hw
                ? $"DLSS {hw.DLSSFileVersion}"
                : "DLSS";
        }

        var fgLabel = string.Empty;
        if (frameGenController is { IsGeneratingActive: true } fg)
        {
            fgLabel = fg.ActiveLabel.Length > 0 ? fg.ActiveLabel : "FG";
        }
        else if (multiplier > 1)
        {
            fgLabel = "Smooth Motion";
        }

        var capShown = pacing.GetCurrentCap().Shown;
        var latencyKind = backend switch
        {
            UpscaleBackend.AmdFSR => pacing.AntiLag2Available && profile.AntiLag2
                ? TelemetryLatencyKind.AntiLag2
                : capShown > 0f ? TelemetryLatencyKind.GenericCap : TelemetryLatencyKind.Off,
            UpscaleBackend.IntelXeSS => capShown > 0f ? TelemetryLatencyKind.GenericCap : TelemetryLatencyKind.Off,
            _ => profile.Reflex switch
            {
                ReflexMode.Boost => TelemetryLatencyKind.ReflexBoost,
                ReflexMode.On    => TelemetryLatencyKind.ReflexOn,
                _                => TelemetryLatencyKind.Off
            }
        };

        var syncKind = pacing.RefreshLockActive
            ? TelemetrySyncKind.RefreshLock
            : pacing.VRRForGame == true
                ? hardwareInfo?.Vendor switch
                {
                    GPUVendor.Nvidia => TelemetrySyncKind.GSync,
                    GPUVendor.Intel  => TelemetrySyncKind.AdaptiveSync,
                    _                => TelemetrySyncKind.FreeSync
                }
                : TelemetrySyncKind.FixedRefresh;

        Volatile.Write(
            ref currentTelemetry,
            new PipelineTelemetrySnapshot(
                hardwareInfo?.GPUName ?? string.Empty,
                upscalerShort,
                upscalerLabel,
                renderW,
                renderH,
                outputW,
                outputH,
                stable,
                multiplier,
                fgLabel,
                pacing.FrameGenKeepingUp,
                latencyKind,
                syncKind,
                pacing.RefreshHz,
                capShown,
                profile.FrameCapAuto,
                pacing.HasMeasuredPresentStats,
                pacing.MeasuredNativeFPS,
                pacing.MeasuredPresentedFPS,
                pacing.MeasuredGeneratedPerSecond,
                pacing.FrameTimeP50MS,
                pacing.FrameTimeP99MS,
                pacing.FrameGenLateRatio));
    }

    private void DisposeControllersImmediate()
    {
        Volatile.Write(ref activeFrameMultiplier, 1);
        Volatile.Write(ref currentTelemetry, null);
        pacingController?.Dispose();
        pacingController = null;
        frameGenController?.Dispose();
        frameGenController = null;
        frameGenMailbox.Clear();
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
