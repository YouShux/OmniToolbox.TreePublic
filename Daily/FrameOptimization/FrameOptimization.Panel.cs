using System.Globalization;
using System.Threading.Tasks;
using Dalamud.Utility;
using OmenTools;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    private static readonly UpscaleBackend[] AllBackends =
    [
        UpscaleBackend.NvidiaDLSS,
        UpscaleBackend.AmdFSR,
        UpscaleBackend.IntelXeSS
    ];

    private static readonly OptimizationPreset[] AllPresets =
    [
        OptimizationPreset.UltraQuality,
        OptimizationPreset.Quality,
        OptimizationPreset.Balanced,
        OptimizationPreset.Performance,
        OptimizationPreset.Custom
    ];

    private static readonly AmdFSREngine[] AllFSREngines =
    [
        AmdFSREngine.NativeFSR31,
        AmdFSREngine.DX12FSR4
    ];

    private static readonly NvDLSSTransport[] AllDLSSTransports =
    [
        NvDLSSTransport.NativeDX11,
        NvDLSSTransport.DX12Bridge
    ];

    private static readonly DLSS5Style[] AllDLSS5Styles =
    [
        DLSS5Style.Standard,
        DLSS5Style.Enhanced,
        DLSS5Style.Soft
    ];

    private static readonly DLSSResolutionMode[] AllUpscaleModes =
    [
        DLSSResolutionMode.DLAA,
        DLSSResolutionMode.Quality,
        DLSSResolutionMode.Balanced,
        DLSSResolutionMode.Performance,
        DLSSResolutionMode.UltraPerformance,
        DLSSResolutionMode.Supersample125,
        DLSSResolutionMode.Supersample150,
        DLSSResolutionMode.Supersample175,
        DLSSResolutionMode.Supersample200,
        DLSSResolutionMode.Custom,
        DLSSResolutionMode.GameDefault
    ];

    private static readonly DLSSModelPreset[] AllModelPresets =
    [
        DLSSModelPreset.NvidiaDefault,
        DLSSModelPreset.M,
        DLSSModelPreset.L,
        DLSSModelPreset.K,
        DLSSModelPreset.J,
        DLSSModelPreset.F,
        DLSSModelPreset.Game
    ];

    private static readonly ReflexMode[] AllReflexModes =
    [
        ReflexMode.Off,
        ReflexMode.On,
        ReflexMode.Boost
    ];

    private static readonly int[] AllDLSSFrameGenMultipliers = [2, 3, 4, 6];

    private int lastConfigGridColumns;

    public override bool DrawSettings()
    {
        CollectHardwareDetection();
        FlushPendingConfigMigration();

        var frameNow = ImGui.GetFrameCount();
        var freshlyExpanded = frameNow - lastPanelDrawFrame > 2;
        lastPanelDrawFrame = frameNow;

        // 面板重新展开时：刷新本地运行库缓存，并保留用户已保存且当前显卡支持的方案。
        if (freshlyExpanded)
        {
            RefreshRuntimeVersions();
            SyncBackendFromPreferences();
        }

        var changed = false;
        var rebuild = false;
        var spacing = OmniTheme.Scale(12f);
        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();
        var profile = ResolveCurrentProfile();

        DrawStatusSummary(in profile);
        DrawSectionDivider();

        using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(OmniTheme.Scale(6f), OmniTheme.Scale(4f))))
        {
            var columns = ComputeConfigGridColumns(in profile, helpSpacing, helpSize);

            changed |= DrawCoreGrid(columns, helpSpacing, ref rebuild);
            DrawFrameGenerationRuntimeAndStatus(spacing);

            if (selectedBackend == UpscaleBackend.NvidiaDLSS &&
                hardwareInfo is { IsNvidiaRTX: true } &&
                config.DLSSTransport == NvDLSSTransport.DX12Bridge)
            {
                DrawSectionDivider();
                changed |= DrawDLSS5Section(columns, spacing, helpSpacing, ref rebuild);
            }

            if (config.Preset == OptimizationPreset.Custom)
            {
                DrawSectionDivider();
                changed |= DrawCustomSettings(columns, in profile, helpSpacing, ref rebuild);
            }
        }

        if (changed)
        {
            NotifySettingsChanged(rebuild);
        }

        runtimeFileDialog.Draw();
        return changed;
    }

    private int ComputeConfigGridColumns
    (
        in EffectiveProfile profile,
        float               helpSpacing,
        Vector2             helpSize
    )
    {
        var recommended = GetRecommendedBackend();
        var backend = selectedBackend;
        var useNativeAA = backend is UpscaleBackend.AmdFSR or UpscaleBackend.IntelXeSS;
        var minWidth = OmniTheme.Scale(145f);

        minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("BackendSection"), helpSize, helpSpacing));
        minWidth = MathF.Max(minWidth, OmniControls.MeasureCombo(GetBackendLabel(backend, recommended)).X);

        minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("PresetSection"), helpSize, helpSpacing));
        minWidth = MathF.Max(minWidth, OmniControls.MeasureCombo(GetPresetLabel(config.Preset, useNativeAA)).X);

        var (transportLabel, transportPreview) = ResolveTransportLabelAndPreview(backend);
        minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(transportLabel, helpSize, helpSpacing));
        minWidth = MathF.Max(minWidth, OmniControls.MeasureCombo(transportPreview).X);

        minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("FrameGenSection"), helpSize, helpSpacing));
        minWidth = MathF.Max(minWidth, OmniControls.MeasureCombo(GetFrameGenModePreview(IsNvidiaDLSSFrameGenSelected())).X);

        if (profile.UsesD3D12DLSS && config.EnableDLSS5Neural && dlss5Path.Length > 0)
        {
            minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("DLSS5.Style"), helpSize, helpSpacing));
            minWidth = MathF.Max(minWidth, OmniControls.MeasureCombo(GetDLSS5StyleLabel(config.DLSS5Style)).X);
            minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("DLSS5.Intensity"), helpSize, helpSpacing));
            minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("DLSS5.LocalStructure"), helpSize, helpSpacing));
            minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("DLSS5.LocalTone"), helpSize, helpSpacing));
        }

        if (config.Preset == OptimizationPreset.Custom)
        {
            minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("DLSSMode"), helpSize, helpSpacing));
            minWidth = MathF.Max(minWidth, OmniControls.MeasureCombo(FormatResolutionModePreview(config.Mode, useNativeAA)).X);
            minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("Sharpness"), helpSize, helpSpacing));
            minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("FrameCapSection"), helpSize, helpSpacing));
            minWidth = MathF.Max(minWidth, OmniControls.MeasureCheckbox(Text("FrameCapAuto")).X);

            if (backend == UpscaleBackend.NvidiaDLSS)
            {
                minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("ModelPreset"), helpSize, helpSpacing));
                minWidth = MathF.Max(minWidth, OmniControls.MeasureCombo(GetModelPresetLabel(config.ModelPreset)).X);
                minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("ReflexMode"), helpSize, helpSpacing));
                minWidth = MathF.Max(minWidth, OmniControls.MeasureCombo(GetReflexLabel(config.Reflex)).X);
            }
            else
            {
                minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("EffectResponsiveness"), helpSize, helpSpacing));
            }

            if (config.Mode == DLSSResolutionMode.Custom)
            {
                minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("CustomScale"), helpSize, helpSpacing));
            }

            if (!config.FrameCapAuto)
            {
                minWidth = MathF.Max(minWidth, MeasureFieldHeaderWidth(Text("FrameCapManual"), helpSize, helpSpacing));
            }
        }

        var step = MathF.Max(1f, MathF.Ceiling(minWidth) + ImGui.GetStyle().CellPadding.X * 2f);
        var avail = ImGui.GetContentRegionAvail().X;
        var rawColumns = Math.Clamp((int)(avail / step), 1, 4);
        if (lastConfigGridColumns is >= 1 and <= 4 && rawColumns > lastConfigGridColumns)
        {
            var hysteresis = ImGui.GetStyle().ScrollbarSize;
            while (rawColumns > lastConfigGridColumns && avail < rawColumns * step + hysteresis)
            {
                rawColumns--;
            }
        }

        lastConfigGridColumns = rawColumns;
        return rawColumns;
    }

    private static float MeasureFieldHeaderWidth
    (
        string  label,
        Vector2 helpSize,
        float   helpSpacing
    ) => OmniControls.MeasureGroup([OmniTextMeasurements.Measure(label), helpSize], helpSpacing).X;

    private void DrawStatusSummary(in EffectiveProfile profile)
    {
        var textColor = OmniTheme.Tokens.Text;
        var subtleText = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.78f);
        var backend = selectedBackend;

        string hardwareText;
        var hardwareColor = textColor;
        if (hardwareInfo is { } hw)
        {
            var techText = ResolveHardwareTechLabel(in hw, in profile, backend);
            hardwareText = string.Format(
                Text("StatusHardware"),
                hw.GPUName.Length > 0 ? hw.GPUName : "?",
                techText);
        }
        else
        {
            hardwareText  = Text("StatusHardwareDetecting");
            hardwareColor = subtleText;
        }

        if (!IsEnabled || pacingController is null)
        {
            OmniControls.TextWrapped(hardwareColor, hardwareText);
            DrawHardwareCompatibilityWarning(backend, subtleText);
            DrawActiveRuntimeBars(backend, in profile);
            return;
        }

        var (upscaleText, upscaleColor) = ResolveUpscalerStatusDisplay(in profile, backend, subtleText);

        using (var table = OmniControls.SettingsTable(
            "##frameOptStatusTable",
            [OmniTextMeasurements.Measure(hardwareText), OmniTextMeasurements.Measure(upscaleText)],
            ["##hardware", "##upscaler"],
            columnsPerRow: 2,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            if (table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                OmniControls.TextWrapped(hardwareColor, hardwareText);
                ImGui.TableNextColumn();
                OmniControls.TextWrapped(upscaleColor, upscaleText);
            }
        }

        DrawHardwareCompatibilityWarning(backend, subtleText);
        if (backend == UpscaleBackend.IntelXeSS && temporalController is { Backend: UpscaleBackend.IntelXeSS, DriverOldWarning: true })
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusXeSSOldDriver"));
        }

        DrawActiveRuntimeBars(backend, in profile);

        var shownFPS = renderedFPS * pacingController.FrameMultiplier;
        var frameTimeText = pacingController.FrameTimeP50MS > 0f
            ? string.Format(
                Text("StatusFrameTime"),
                pacingController.FrameTimeP50MS,
                OmniNumberFormatter.FormatMilliseconds(pacingController.FrameTimeP99MS, "0.0"))
            : string.Empty;
        var capShown = pacingController.GetCurrentCap().Shown;
        var capText = capShown > 0f
            ? string.Format(Text(profile.FrameCapAuto ? "StatusCapAuto" : "StatusCapManual"), capShown)
            : Text("StatusCapOff");

        var refreshText = pacingController.RefreshLockActive
            ? string.Format(Text("StatusRefreshLockOn"), pacingController.RefreshHz)
            : pacingController.VRRForGame == true
                ? string.Format(
                    Text(hardwareInfo?.Vendor switch
                    {
                        GPUVendor.Nvidia => "StatusGSync",
                        GPUVendor.Intel  => "StatusAdaptiveSync",
                        _                => "StatusFreeSync"
                    }),
                    pacingController.RefreshHz)
                : string.Format(Text("StatusFixedRefresh"), pacingController.RefreshHz);

        var latencyLabel = backend switch
        {
            UpscaleBackend.AmdFSR    => ResolveAMDLatencyStatusLabel(in profile, capShown),
            UpscaleBackend.IntelXeSS => capShown > 0f ? Text("AntiLag.Generic") : Text("Reflex.Off"),
            _                        => GetReflexLabel(profile.Reflex)
        };

        ImGui.Spacing();
        OmniControls.TextWrapped(
            subtleText,
            string.Format(
                Text("StatusPacing"),
                shownFPS,
                latencyLabel,
                capText,
                refreshText,
                frameTimeText));
    }

    private string ResolveHardwareTechLabel
    (
        in GPUDetectionResult hw,
        in EffectiveProfile   profile,
        UpscaleBackend        backend
    )
    {
        if (backend == UpscaleBackend.AmdFSR)
        {
            if (profile.FSREngine == AmdFSREngine.DX12FSR4)
            {
                if (temporalController is { ExecutionMode: TemporalExecutionMode.FSR4DX12, ActiveRuntimeLabel.Length: > 0 } activeFSR4)
                {
                    return activeFSR4.ActiveRuntimeLabel;
                }

                return fsr4FileVersion.Length > 0
                    ? $"FSR 4 ({fsr4FileVersion} · DX12)"
                    : Text("StatusFSR4Missing");
            }

            return Text("StatusFSRBackend");
        }

        if (backend == UpscaleBackend.IntelXeSS)
        {
            var useD3D12 = IsXeSSD3D12Mode();
            var version = useD3D12 ? xessDX12Version : xessDX11Version;
            if (version.Length > 0)
            {
                return useD3D12 ? $"XeSS {version} (DX12)" : $"XeSS {version}";
            }

            return Text("StatusXeSSMissing");
        }

        if (profile.UsesD3D12DLSS)
        {
            return hw.DLSSFileVersion.Length > 0
                ? $"DLSS {hw.DLSSFileVersion} (DX12)"
                : "DLSS (DX12)";
        }

        return hw.DLSSFileVersion.Length > 0
            ? $"DLSS {hw.DLSSFileVersion}"
            : Text("StatusNoDLSSFile");
    }

    private void DrawHardwareCompatibilityWarning
    (
        UpscaleBackend backend,
        Vector4        subtleText
    )
    {
        if (backend == UpscaleBackend.NvidiaDLSS && hardwareInfo is { IsNvidiaRTX: false })
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusNonRTX"));
        }
        else if (backend == UpscaleBackend.IntelXeSS && hardwareInfo is { } hw)
        {
            if (hw.Vendor != GPUVendor.Intel)
            {
                ImGui.Spacing();
                OmniControls.TextWrapped(subtleText, Text("StatusXeSSDX12Info"));
            }
            else if (!hw.IsIntelArc)
            {
                ImGui.Spacing();
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusIntelNonArc"));
            }
        }
    }

    private void DrawActiveRuntimeBars
    (
        UpscaleBackend      backend,
        in EffectiveProfile profile
    )
    {
        if (backend == UpscaleBackend.IntelXeSS)
        {
            DrawXeSSRuntimeBar(IsXeSSD3D12Mode());
        }
        else if (backend == UpscaleBackend.AmdFSR && profile.FSREngine == AmdFSREngine.DX12FSR4)
        {
            DrawFSR4RuntimeBar();
        }
    }

    private void DrawXeSSRuntimeBar(bool useD3D12)
    {
        var hasDLL = (useD3D12 ? xessDX12Path : xessDX11Path).Length > 0;
        var downloading = xessStore.IsDownloading;
        var runtimeError = xessImportError.Length > 0 ? xessImportError : xessStore.LastError;
        if (hasDLL && !downloading && runtimeError.Length == 0)
        {
            return;
        }

        ImGui.Spacing();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var downloadLabel = downloading
            ? Text("XeSS.CancelDownload")
            : $"{Text("XeSS.Download")} ({FormatByteSize(XeSSRuntimeStore.GetPackageBytes(useD3D12))})";
        var importLabel = Text("XeSS.ImportLocal");
        var repoLabel = Text("XeSS.OpenRepo");

        var downloadBtnSize = OmniControls.CompactButtonSize(downloadLabel);
        var importBtnSize = OmniControls.CompactButtonSize(importLabel);
        var repoBtnSize = OmniControls.CompactButtonSize(repoLabel);

        if (OmniControls.SmallButton($"{downloadLabel}##frameOptXeSSDownload", false, downloadBtnSize))
        {
            if (downloading)
            {
                xessStore.CancelDownload();
            }
            else
            {
                xessImportError = string.Empty;
                xessStore.StartDownload(useD3D12, InstanceLifetime, OnXeSSRuntimeReady);
            }
        }

        OmniControls.SameLineOrWrap(importBtnSize.X, spacing);
        using (ImRaii.Disabled(downloading))
        {
            if (OmniControls.SmallButton($"{importLabel}##frameOptXeSSImport", false, importBtnSize))
            {
                OpenXeSSLocalImportDialog(useD3D12);
            }
        }

        OmniControls.SameLineOrWrap(repoBtnSize.X, spacing);
        if (OmniControls.SmallButton($"{repoLabel}##frameOptXeSSRepo", false, repoBtnSize))
        {
            Util.OpenLink(XeSSRuntimeStore.OFFICIAL_RELEASE_URL);
        }

        if (runtimeError.Length > 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, string.Format(Text("XeSS.RuntimeError"), runtimeError));
        }
    }

    private void DrawFSR4RuntimeBar()
    {
        var hasDLLs = fsr4LoaderPath.Length > 0 && fsr4UpscalerPath.Length > 0;
        var downloading = fsr4Store.IsDownloading;
        var runtimeError = fsr4ImportError.Length > 0 ? fsr4ImportError : fsr4Store.LastError;
        if (hasDLLs && !downloading && runtimeError.Length == 0)
        {
            return;
        }

        ImGui.Spacing();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var pendingBytes = fsr4PendingDownloadBytes > 0L ? fsr4PendingDownloadBytes : FSR4RuntimeStore.PACKAGE_BYTES;
        var downloadLabel = downloading
            ? Text("XeSS.CancelDownload")
            : $"{Text("XeSS.Download")} ({FormatByteSize(pendingBytes)})";
        var importLabel = Text("XeSS.ImportLocal");
        var repoLabel = Text("XeSS.OpenRepo");

        var downloadBtnSize = OmniControls.CompactButtonSize(downloadLabel);
        var importBtnSize = OmniControls.CompactButtonSize(importLabel);
        var repoBtnSize = OmniControls.CompactButtonSize(repoLabel);

        if (OmniControls.SmallButton($"{downloadLabel}##frameOptFSR4Download", false, downloadBtnSize))
        {
            if (downloading)
            {
                fsr4Store.CancelDownload();
            }
            else
            {
                fsr4ImportError = string.Empty;
                fsr4Store.StartDownload(InstanceLifetime, OnFSR4RuntimeReady);
            }
        }

        OmniControls.SameLineOrWrap(importBtnSize.X, spacing);
        using (ImRaii.Disabled(downloading))
        {
            if (OmniControls.SmallButton($"{importLabel}##frameOptFSR4Import", false, importBtnSize))
            {
                OpenFSR4LocalImportDialog();
            }
        }

        OmniControls.SameLineOrWrap(repoBtnSize.X, spacing);
        if (OmniControls.SmallButton($"{repoLabel}##frameOptFSR4Repo", false, repoBtnSize))
        {
            Util.OpenLink(FSR4RuntimeStore.OFFICIAL_RELEASE_URL);
        }

        if (fsr4HasPartial && !downloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("FSR4.PartialHint"));
        }

        if (runtimeError.Length > 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, string.Format(Text("XeSS.RuntimeError"), runtimeError));
        }
    }

    private void OpenXeSSLocalImportDialog(bool useD3D12)
    {
        runtimeFileDialog.OpenFileDialog(
            Text(useD3D12 ? "XeSS.ImportDialogTitle.DX12" : "XeSS.ImportDialogTitle"),
            ".dll",
            (selected, path) =>
            {
                if (!selected || string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                var task = Task.Run(() =>
                {
                    var ok = xessStore.ImportLocalDLL(useD3D12, path, out var err);
                    _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
                    {
                        if (!ok)
                        {
                            xessImportError = err;
                            return;
                        }

                        xessImportError = string.Empty;
                        RefreshRuntimeVersions();
                        gameSettings.ForceNextTick();
                    });
                });
                InstanceLifetime.Track(task);
            });
    }

    private void OpenFSR4LocalImportDialog()
    {
        runtimeFileDialog.OpenFileDialog(
            Text("FSR4.ImportDialogTitle"),
            ".dll",
            (selected, path) =>
            {
                if (!selected || string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                var task = Task.Run(() =>
                {
                    var ok = fsr4Store.ImportLocalDLL(path, out var err);
                    _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
                    {
                        if (!ok)
                        {
                            fsr4ImportError = err;
                            return;
                        }

                        fsr4ImportError = string.Empty;
                        RefreshRuntimeVersions();
                        gameSettings.ForceNextTick();
                    });
                });
                InstanceLifetime.Track(task);
            });
    }

    private void OpenFrameGenLocalImportDialog()
    {
        runtimeFileDialog.OpenFileDialog(
            Text("FrameGen.ImportDialogTitle"),
            ".dll",
            (selected, path) =>
            {
                if (!selected || string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                var task = Task.Run(() =>
                {
                    var ok = frameGenStore.ImportLocalDLL(path, out var err);
                    _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
                    {
                        if (!ok)
                        {
                            fgImportError = err;
                            return;
                        }

                        fgImportError = string.Empty;
                        RefreshRuntimeVersions();
                        frameGenController?.SetRuntimePaths(fgLoaderPath, fgDLLPath);
                        frameGenController?.ResetFailure();
                    });
                });
                InstanceLifetime.Track(task);
            });
    }

    private void OpenDLSS5LocalImportDialog()
    {
        runtimeFileDialog.OpenFileDialog(
            Text("DLSS5.ImportDialogTitle"),
            ".dll",
            (selected, path) =>
            {
                if (!selected || string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                var task = Task.Run(() =>
                {
                    var ok = dlss5Store.ImportLocalDLL(path, out var err);
                    _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
                    {
                        if (!ok)
                        {
                            dlss5ImportError = err;
                            return;
                        }

                        dlss5ImportError = string.Empty;
                        RefreshRuntimeVersions();
                        NotifySettingsChanged(rebuild: true);
                    });
                });
                InstanceLifetime.Track(task);
            });
    }

    private (string Text, Vector4 Color) ResolveUpscalerStatusDisplay
    (
        in EffectiveProfile profile,
        UpscaleBackend      backend,
        Vector4             subtleText
    )
    {
        if (profile.UsesTemporalShim)
        {
            var isXeSS = backend == UpscaleBackend.IntelXeSS;
            var isFSR4 = backend == UpscaleBackend.AmdFSR && profile.FSREngine == AmdFSREngine.DX12FSR4;
            var isDLSSShim = backend == UpscaleBackend.NvidiaDLSS;

            if (isXeSS)
            {
                var useD3D12 = IsXeSSD3D12Mode();
                if (xessStore.IsDownloading)
                {
                    var totalBytes = xessStore.DownloadTotalBytes > 0L ? xessStore.DownloadTotalBytes : XeSSRuntimeStore.GetPackageBytes(useD3D12);
                    return (string.Format(
                        Text(useD3D12 ? "StatusXeSSDX12Downloading" : "StatusXeSSDownloading"),
                        xessStore.DownloadProgress * 100f,
                        FormatTransferProgress(xessStore.DownloadedBytes, totalBytes)), subtleText);
                }

                if ((useD3D12 ? xessDX12Path : xessDX11Path).Length == 0)
                {
                    return (Text(useD3D12 ? "StatusXeSSDX12NeedsRuntime" : "StatusXeSSNeedsRuntime"), OmniTheme.Tokens.Warning);
                }
            }
            else if (isFSR4)
            {
                if (fsr4Store.IsDownloading)
                {
                    return (string.Format(
                        Text("StatusFSR4Downloading"),
                        fsr4Store.DownloadProgress * 100f,
                        FormatTransferProgress(fsr4Store.DownloadedBytes, fsr4Store.DownloadTotalBytes)), subtleText);
                }

                if (fsr4LoaderPath.Length == 0 || fsr4UpscalerPath.Length == 0)
                {
                    return (Text("StatusFSR4NeedsRuntime"), OmniTheme.Tokens.Warning);
                }
            }

            var controller = temporalController is { } active && active.Backend == backend ? active : null;
            if (controller is null)
            {
                var waitKey = isDLSSShim ? "StatusDLSS12Waiting" : isXeSS ? "StatusXeSSWaiting" : "StatusFSRWaiting";
                return (Text(waitKey), subtleText);
            }

            if (!controller.HooksReady)
            {
                return (Text("StatusHooksFailed"), OmniTheme.Tokens.Error);
            }

            if (controller.LastError is { Length: > 0 } err)
            {
                var errKey = isDLSSShim ? "StatusDLSS12Error" : isXeSS ? "StatusXeSSError" : "StatusFSRError";
                return (string.Format(Text(errKey), err), OmniTheme.Tokens.Warning);
            }

            if (profile.Mode == DLSSResolutionMode.GameDefault)
            {
                return (Text(isXeSS ? "StatusXeSSGameDefault" : "StatusFSRGameDefault"), subtleText);
            }

            var status = controller.Status;
            if (status.OutputHeight != 0U)
            {
                var scalePct = 100.0 * status.RenderHeight / status.OutputHeight;
                var stability = status.Stable ? Text("StatusDLSSStable") : Text("StatusDLSSVarying");
                var activeText = string.Format(
                    Text("StatusRuntimeActive"),
                    controller.ActiveRuntimeLabel,
                    status.RenderWidth,
                    status.RenderHeight,
                    status.OutputWidth,
                    status.OutputHeight,
                    scalePct,
                    stability);
                return (activeText, status.Stable ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Warning);
            }

            var waitingKey = isDLSSShim ? "StatusDLSS12Waiting" : isXeSS ? "StatusXeSSWaiting" : "StatusFSRWaiting";
            return (Text(waitingKey), subtleText);
        }

        if (dlssController is null)
        {
            return (Text("StatusDLSSWaiting"), subtleText);
        }

        var dlssStatus = dlssController.Status;
        if (!dlssStatus.HooksReady)
        {
            return (Text("StatusHooksFailed"), OmniTheme.Tokens.Error);
        }

        if (dlssStatus.OutputHeight != 0U)
        {
            var scalePct = 100.0 * dlssStatus.RenderHeight / dlssStatus.OutputHeight;
            var stability = dlssStatus.Stable ? Text("StatusDLSSStable") : Text("StatusDLSSVarying");
            var activeText = string.Format(
                Text("StatusDLSSActive"),
                dlssStatus.RenderWidth,
                dlssStatus.RenderHeight,
                dlssStatus.OutputWidth,
                dlssStatus.OutputHeight,
                scalePct,
                stability);
            return (activeText, dlssStatus.Stable ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Warning);
        }

        return (Text("StatusDLSSWaiting"), subtleText);
    }

    private string ResolveAMDLatencyStatusLabel
    (
        in EffectiveProfile profile,
        float               capShown
    )
    {
        if (pacingController is { AntiLag2Available: true } && profile.AntiLag2)
        {
            return Text("AntiLag.On");
        }

        return capShown > 0f ? Text("AntiLag.Generic") : Text("Reflex.Off");
    }

    private bool DrawCoreGrid
    (
        int      columns,
        float    helpSpacing,
        ref bool rebuild
    )
    {
        using var table = BeginAlignedGrid("##frameOptCoreGrid", columns);
        if (!table)
        {
            return false;
        }

        var changed = false;
        var recommended = GetRecommendedBackend();
        var backend = selectedBackend;
        var useNativeAA = backend is UpscaleBackend.AmdFSR or UpscaleBackend.IntelXeSS;

        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        DrawFieldLabel(Text("BackendSection"), Text("BackendSection.Help"), helpSpacing);
        var backendWidth = GetCellControlWidth();
        using (var combo = OmniControls.Combo("##frameOptBackend", GetBackendLabel(backend, recommended), backendWidth))
        {
            if (combo)
            {
                foreach (var candidate in AllBackends)
                {
                    if (ImGui.Selectable(GetBackendLabel(candidate, recommended), backend == candidate))
                    {
                        changed |= SwitchBackendManually(candidate);
                    }
                }
            }
        }

        ImGui.TableNextColumn();
        DrawFieldLabel(Text("PresetSection"), Text("PresetSection.Help"), helpSpacing);
        var presetWidth = GetCellControlWidth();
        using (var combo = OmniControls.Combo("##frameOptPreset", GetPresetLabel(config.Preset, useNativeAA), presetWidth))
        {
            if (combo)
            {
                foreach (var preset in AllPresets)
                {
                    if (ImGui.Selectable(GetPresetLabel(preset, useNativeAA), config.Preset == preset))
                    {
                        if (preset == OptimizationPreset.Custom && config.Preset != OptimizationPreset.Custom)
                        {
                            config.CopyFromProfile(ResolveCurrentProfile());
                        }

                        if (config.Preset != preset)
                        {
                            config.Preset = preset;
                            changed       = true;
                            rebuild       = true;
                        }
                    }
                }
            }
        }

        ImGui.TableNextColumn();
        changed |= DrawTransportCell(backend, helpSpacing, ref rebuild);

        ImGui.TableNextColumn();
        changed |= DrawFrameGenCell(helpSpacing);

        return changed;
    }

    private bool DrawFrameGenCell(float helpSpacing)
    {
        var changed = false;
        var useNvidia = IsNvidiaDLSSFrameGenSelected();
        DrawFieldLabel(Text("FrameGenSection"), Text("FrameGen.Enable.Help"), helpSpacing);
        var cellWidth = GetCellControlWidth();
        using var combo = OmniControls.Combo("##frameOptFrameGen", GetFrameGenModePreview(useNvidia), cellWidth);
        if (combo)
        {
            if (ImGui.Selectable(Text("FrameGen.Mode.Off"), !config.EnableFrameGeneration) &&
                config.EnableFrameGeneration)
            {
                config.EnableFrameGeneration = false;
                frameGenController?.ResetFailure();
                changed = true;
            }

            if (useNvidia)
            {
                var maxMultiplier = frameGenController is { UsingNvidiaDLSSG: true, MaxSupportedMultiplier: > 1 } fg
                    ? fg.MaxSupportedMultiplier
                    : 6;
                var currentMultiplier = NormalizeFrameGenMultiplier(config.FrameGenMultiplier);
                foreach (var multiplier in AllDLSSFrameGenMultipliers)
                {
                    if (multiplier > maxMultiplier)
                    {
                        continue;
                    }

                    var isSelected = config.EnableFrameGeneration && currentMultiplier == multiplier;
                    if (ImGui.Selectable(GetDLSSFrameGenMultiplierLabel(multiplier), isSelected) && !isSelected)
                    {
                        config.EnableFrameGeneration = true;
                        config.FrameGenMultiplier    = multiplier;
                        frameGenController?.ResetFailure();
                        changed = true;
                    }
                }
            }
            else if (ImGui.Selectable(Text("FrameGen.Mode.FSR2x"), config.EnableFrameGeneration) &&
                     !config.EnableFrameGeneration)
            {
                config.EnableFrameGeneration = true;
                frameGenController?.ResetFailure();
                changed = true;
            }
        }

        return changed;
    }

    private bool DrawTransportCell
    (
        UpscaleBackend backend,
        float          helpSpacing,
        ref bool       rebuild
    )
    {
        var changed = false;

        if (backend == UpscaleBackend.AmdFSR)
        {
            DrawFieldLabel(Text("FSREngineSection"), Text("FSREngineSection.Help"), helpSpacing);
            var cellWidth = GetCellControlWidth();
            using var combo = OmniControls.Combo("##frameOptFSREngine", GetFSREngineLabel(config.FSREngine), cellWidth);
            if (combo)
            {
                foreach (var engine in AllFSREngines)
                {
                    if (ImGui.Selectable(GetFSREngineLabel(engine), config.FSREngine == engine) &&
                        config.FSREngine != engine)
                    {
                        config.FSREngine = engine;
                        changed          = true;
                        rebuild          = true;
                    }
                }
            }

            return changed;
        }

        if (backend == UpscaleBackend.NvidiaDLSS && hardwareInfo is { IsNvidiaRTX: true })
        {
            DrawFieldLabel(Text("DLSSTransportSection"), Text("DLSSTransportSection.Help"), helpSpacing);
            var cellWidth = GetCellControlWidth();
            using var combo = OmniControls.Combo("##frameOptDLSSTransport", GetDLSSTransportLabel(config.DLSSTransport), cellWidth);
            if (combo)
            {
                foreach (var transport in AllDLSSTransports)
                {
                    if (ImGui.Selectable(GetDLSSTransportLabel(transport), config.DLSSTransport == transport) &&
                        config.DLSSTransport != transport)
                    {
                        config.DLSSTransport = transport;
                        changed              = true;
                        rebuild              = true;
                    }
                }
            }

            return changed;
        }

        var (label, preview) = ResolveTransportLabelAndPreview(backend);
        DrawFieldLabel(label, Text("TransportSection.Help"), helpSpacing);
        var disabledWidth = GetCellControlWidth();
        using (ImRaii.Disabled())
        using (OmniControls.Combo("##frameOptAutoTransport", preview, disabledWidth))
        {
        }

        return false;
    }

    private void DrawFrameGenerationRuntimeAndStatus(float spacing)
    {
        var useNvidia = IsNvidiaDLSSFrameGenSelected();
        var hasDLLs = fgLoaderPath.Length > 0 && fgDLLPath.Length > 0;
        var downloading = frameGenStore.IsDownloading;
        var runtimeError = fgImportError.Length > 0 ? fgImportError : frameGenStore.LastError;
        var showSection = config.EnableFrameGeneration || downloading || (!useNvidia && runtimeError.Length > 0);
        if (!showSection)
        {
            return;
        }

        var textColor = OmniTheme.Tokens.Text;
        var subtleText = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.78f);

        if (selectedBackend == UpscaleBackend.NvidiaDLSS &&
            frameGenController is { DlssFGUnsupported: true } &&
            config.EnableFrameGeneration)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(subtleText, Text("FrameGen.DLSSFallbackHint"));
        }

        if ((!useNvidia && (!hasDLLs || runtimeError.Length > 0)) || downloading)
        {
            ImGui.Spacing();
            var pendingBytes = fgPendingDownloadBytes > 0L ? fgPendingDownloadBytes : FSRFrameGenRuntimeStore.PACKAGE_BYTES;
            var downloadLabel = downloading
                ? Text("XeSS.CancelDownload")
                : $"{Text("XeSS.Download")} ({FormatByteSize(pendingBytes)})";
            var importLabel = Text("XeSS.ImportLocal");
            var repoLabel = Text("XeSS.OpenRepo");

            var downloadBtnSize = OmniControls.CompactButtonSize(downloadLabel);
            var importBtnSize = OmniControls.CompactButtonSize(importLabel);
            var repoBtnSize = OmniControls.CompactButtonSize(repoLabel);

            if (OmniControls.SmallButton($"{downloadLabel}##frameOptFGDownload", false, downloadBtnSize))
            {
                if (downloading)
                {
                    frameGenStore.CancelDownload();
                }
                else
                {
                    fgImportError = string.Empty;
                    frameGenStore.StartDownload(InstanceLifetime, OnFrameGenRuntimeReady);
                }
            }

            if (!useNvidia)
            {
                OmniControls.SameLineOrWrap(importBtnSize.X, spacing);
                using (ImRaii.Disabled(downloading))
                {
                    if (OmniControls.SmallButton($"{importLabel}##frameOptFGImport", false, importBtnSize))
                    {
                        OpenFrameGenLocalImportDialog();
                    }
                }

                OmniControls.SameLineOrWrap(repoBtnSize.X, spacing);
                if (OmniControls.SmallButton($"{repoLabel}##frameOptFGRepo", false, repoBtnSize))
                {
                    Util.OpenLink(FSRFrameGenRuntimeStore.OFFICIAL_RELEASE_URL);
                }
            }
        }

        if (downloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(
                subtleText,
                string.Format(
                    Text("FrameGen.Downloading"),
                    frameGenStore.DownloadProgress * 100f,
                    FormatTransferProgress(frameGenStore.DownloadedBytes, frameGenStore.DownloadTotalBytes)));
        }

        if (!useNvidia && fgHasPartial && !downloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("FrameGen.PartialHint"));
        }

        if (!useNvidia && runtimeError.Length > 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, string.Format(Text("XeSS.RuntimeError"), runtimeError));
        }

        if (!config.EnableFrameGeneration)
        {
            return;
        }

        if (!useNvidia && !hasDLLs)
        {
            if (!downloading)
            {
                ImGui.Spacing();
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("FrameGen.NeedsRuntime"));
            }

            return;
        }

        if (!IsEnabled || frameGenController is null)
        {
            var readyLabel = useNvidia
                ? dlssgFileVersion.Length > 0 ? $"DLSS FG {dlssgFileVersion}" : "DLSS FG"
                : fgFileVersion.Length > 0 ? $"FSR FG {fgFileVersion}" : string.Empty;
            if (readyLabel.Length > 0)
            {
                ImGui.Spacing();
                OmniControls.TextWrapped(subtleText, string.Format(Text("FrameGen.StatusReady"), readyLabel));
            }

            return;
        }

        switch (frameGenController.State)
        {
            case FrameGenRuntimeState.Active:
                ImGui.Spacing();
                if (pacingController is { FrameGenKeepingUp: false })
                {
                    OmniControls.TextWrapped(
                        OmniTheme.Tokens.Warning,
                        string.Format(Text("FrameGen.StatusSlow"), frameGenController.ActiveLabel, frameGenController.ActiveMultiplier));
                }
                else
                {
                    OmniControls.TextWrapped(
                        OmniTheme.Tokens.Success,
                        string.Format(Text("FrameGen.StatusActive"), frameGenController.ActiveLabel, frameGenController.ActiveMultiplier));
                }

                break;

            case FrameGenRuntimeState.Starting:
                ImGui.Spacing();
                OmniControls.TextWrapped(subtleText, Text("FrameGen.Starting"));
                break;

            case FrameGenRuntimeState.WaitingUpscaler:
                ImGui.Spacing();
                OmniControls.TextWrapped(subtleText, Text("FrameGen.WaitingUpscaler"));
                break;

            case FrameGenRuntimeState.Paused:
                ImGui.Spacing();
                OmniControls.TextWrapped(subtleText, Text("FrameGen.Paused"));
                break;

            case FrameGenRuntimeState.DriverConflict:
                ImGui.Spacing();
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("FrameGen.DriverConflict"));
                break;

            case FrameGenRuntimeState.HooksUnavailable:
                ImGui.Spacing();
                OmniControls.TextWrapped(OmniTheme.Tokens.Error, Text("FrameGen.HooksUnavailable"));
                break;

            case FrameGenRuntimeState.Error:
                ImGui.Spacing();
                OmniControls.TextWrapped(
                    OmniTheme.Tokens.Warning,
                    string.Format(Text("FrameGen.StatusError"), frameGenController.LastError));
                break;
        }
    }

    private bool DrawDLSS5Section
    (
        int      columns,
        float    spacing,
        float    helpSpacing,
        ref bool rebuild
    )
    {
        var changed = false;
        var hasDLL = dlss5Path.Length > 0;
        var downloading = dlss5Store.IsDownloading;
        var runtimeError = dlss5ImportError.Length > 0 ? dlss5ImportError : dlss5Store.LastError;
        var enableLabel = Text("DLSS5.Enable");
        var downloadLabel = downloading
            ? Text("XeSS.CancelDownload")
            : string.Format(Text("DLSS5.DownloadCommunity"), FormatByteSize(DLSS5RuntimeStore.COMMUNITY_ZIP_BYTES));
        var importLabel = Text("DLSS5.ImportLocal");
        var mirrorLabel = Text("DLSS5.OpenMirror");

        var downloadBtnSize = OmniControls.CompactButtonSize(downloadLabel);
        var importBtnSize = OmniControls.CompactButtonSize(importLabel);
        var mirrorBtnSize = OmniControls.CompactButtonSize(mirrorLabel);

        using (ImRaii.Group())
        {
            if (OmniControls.Checkbox($"{enableLabel}##frameOptDLSS5Enable", ref config.EnableDLSS5Neural))
            {
                changed = true;
                rebuild = true;
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("DLSS5.Enable.Help"), referenceText: enableLabel);
        }

        if (!hasDLL || downloading || runtimeError.Length > 0)
        {
            OmniControls.SameLineOrWrap(downloadBtnSize.X, spacing);
            if (OmniControls.SmallButton($"{downloadLabel}##frameOptDLSS5Download", false, downloadBtnSize))
            {
                if (downloading)
                {
                    dlss5Store.CancelDownload();
                }
                else
                {
                    dlss5ImportError = string.Empty;
                    dlss5Store.StartDownload(InstanceLifetime, OnDLSS5RuntimeReady);
                }
            }

            OmniControls.SameLineOrWrap(importBtnSize.X, spacing);
            using (ImRaii.Disabled(downloading))
            {
                if (OmniControls.SmallButton($"{importLabel}##frameOptDLSS5Import", false, importBtnSize))
                {
                    OpenDLSS5LocalImportDialog();
                }
            }

            OmniControls.SameLineOrWrap(mirrorBtnSize.X, spacing);
            if (OmniControls.SmallButton($"{mirrorLabel}##frameOptDLSS5Mirror", false, mirrorBtnSize))
            {
                Util.OpenLink(DLSS5RuntimeStore.COMMUNITY_MIRROR_PAGE_URL);
            }
        }
        else
        {
            OmniControls.SameLineOrWrap(importBtnSize.X, spacing);
            if (OmniControls.SmallButton($"{importLabel}##frameOptDLSS5Import", false, importBtnSize))
            {
                OpenDLSS5LocalImportDialog();
            }
        }

        var textColor = OmniTheme.Tokens.Text;
        var subtleText = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.78f);

        if (downloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(
                subtleText,
                string.Format(
                    Text("DLSS5.Downloading"),
                    dlss5Store.DownloadProgress * 100f,
                    FormatTransferProgress(dlss5Store.DownloadedBytes, dlss5Store.DownloadTotalBytes)));
        }

        if (runtimeError.Length > 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, string.Format(Text("XeSS.RuntimeError"), runtimeError));
        }

        if (!hasDLL && !downloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(subtleText, Text("DLSS5.MirrorNotice"));
        }

        if (!config.EnableDLSS5Neural)
        {
            return changed;
        }

        if (!hasDLL)
        {
            if (!downloading)
            {
                ImGui.Spacing();
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("DLSS5.NeedsDLL"));
            }

            return changed;
        }

        if (temporalController is { ExecutionMode: TemporalExecutionMode.DLSSDX12, NeuralStatusLabel.Length: > 0 } activeController)
        {
            ImGui.Spacing();
            var isBypassed = activeController.NeuralStatusLabel.Contains(':', StringComparison.Ordinal);
            OmniControls.TextWrapped(
                isBypassed ? OmniTheme.Tokens.Warning : OmniTheme.Tokens.Success,
                string.Format(Text(isBypassed ? "DLSS5.StatusBypassed" : "DLSS5.StatusActive"), activeController.NeuralStatusLabel));
        }
        else if (dlss5FileVersion.Length > 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(subtleText, string.Format(Text("DLSS5.StatusReady"), $"nvngx_dlssnr.dll {dlss5FileVersion}"));
        }

        ImGui.Spacing();
        using var table = BeginAlignedGrid("##frameOptDLSS5Grid", columns);
        if (!table)
        {
            return changed;
        }

        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        DrawFieldLabel(Text("DLSS5.Style"), Text("DLSS5.Style.Help"), helpSpacing);
        var styleWidth = GetCellControlWidth();
        using (var combo = OmniControls.Combo("##frameOptDLSS5Style", GetDLSS5StyleLabel(config.DLSS5Style), styleWidth))
        {
            if (combo)
            {
                foreach (var style in AllDLSS5Styles)
                {
                    if (ImGui.Selectable(GetDLSS5StyleLabel(style), config.DLSS5Style == style) &&
                        config.DLSS5Style != style)
                    {
                        config.DLSS5Style = style;
                        changed           = true;
                    }
                }
            }
        }

        ImGui.TableNextColumn();
        changed |= DrawFieldFloatSlider(
            Text("DLSS5.Intensity"),
            Text("DLSS5.Intensity.Help"),
            "##frameOptDLSS5Int",
            ref config.DLSS5Intensity,
            0f,
            1f,
            "%.2f",
            helpSpacing);

        ImGui.TableNextColumn();
        changed |= DrawFieldFloatSlider(
            Text("DLSS5.LocalStructure"),
            Text("DLSS5.LocalStructure.Help"),
            "##frameOptDLSS5Struct",
            ref config.DLSS5LocalStructure,
            0f,
            2f,
            "%.2f",
            helpSpacing);

        ImGui.TableNextColumn();
        changed |= DrawFieldFloatSlider(
            Text("DLSS5.LocalTone"),
            Text("DLSS5.LocalTone.Help"),
            "##frameOptDLSS5Tone",
            ref config.DLSS5LocalTone,
            0f,
            2f,
            "%.2f",
            helpSpacing);

        return changed;
    }

    private bool DrawCustomSettings
    (
        int                 columns,
        in EffectiveProfile profile,
        float               helpSpacing,
        ref bool            rebuild
    )
    {
        var backend = selectedBackend;
        var sectionKey = backend switch
        {
            UpscaleBackend.AmdFSR    => "SectionFSR",
            UpscaleBackend.IntelXeSS => "SectionXeSS",
            _                        => "SectionDLSS"
        };

        OmniControls.SectionLabel(Text(sectionKey));
        ImGui.Spacing();

        using var table = BeginAlignedGrid("##frameOptCustomGrid", columns);
        if (!table)
        {
            return false;
        }

        var changed = false;
        var useNativeAA = backend is UpscaleBackend.AmdFSR or UpscaleBackend.IntelXeSS;
        var status = profile.UsesTemporalShim
            ? temporalController?.Status ?? default
            : dlssController?.Status ?? default;
        var modeHelpKey = backend switch
        {
            UpscaleBackend.AmdFSR    => "FSRMode.Help",
            UpscaleBackend.IntelXeSS => "XeSSMode.Help",
            _                        => "DLSSMode.Help"
        };
        var capAutoHelpKey = backend switch
        {
            UpscaleBackend.AmdFSR    => "FrameCapAuto.FSR.Help",
            UpscaleBackend.IntelXeSS => "FrameCapAuto.XeSS.Help",
            _                        => "FrameCapAuto.Help"
        };

        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        changed |= DrawUpscaleModeCell(
            useNativeAA,
            modeHelpKey,
            helpSpacing,
            status.OutputWidth,
            status.OutputHeight,
            ref rebuild);

        if (backend == UpscaleBackend.NvidiaDLSS)
        {
            ImGui.TableNextColumn();
            DrawFieldLabel(Text("ModelPreset"), Text("ModelPreset.Help"), helpSpacing);
            var modelWidth = GetCellControlWidth();
            using (var combo = OmniControls.Combo("##frameOptModelPreset", GetModelPresetLabel(config.ModelPreset), modelWidth))
            {
                if (combo)
                {
                    foreach (var preset in AllModelPresets)
                    {
                        if (ImGui.Selectable(GetModelPresetLabel(preset), config.ModelPreset == preset) &&
                            config.ModelPreset != preset)
                        {
                            config.ModelPreset = preset;
                            changed            = true;
                            rebuild            = true;
                        }
                    }
                }
            }

            ImGui.TableNextColumn();
            changed |= DrawSharpnessCell(helpSpacing);

            ImGui.TableNextColumn();
            DrawFieldLabel(Text("ReflexMode"), Text("ReflexMode.Help"), helpSpacing);
            var reflexWidth = GetCellControlWidth();
            using (var combo = OmniControls.Combo("##frameOptReflex", GetReflexLabel(config.Reflex), reflexWidth))
            {
                if (combo)
                {
                    foreach (var mode in AllReflexModes)
                    {
                        if (ImGui.Selectable(GetReflexLabel(mode), config.Reflex == mode) &&
                            config.Reflex != mode)
                        {
                            config.Reflex = mode;
                            changed       = true;
                        }
                    }
                }
            }

            ImGui.TableNextColumn();
            changed |= DrawFieldCheckbox(
                Text("FrameCapSection"),
                Text(capAutoHelpKey),
                Text("FrameCapAuto"),
                "frameOptFrameCapAuto",
                ref config.FrameCapAuto,
                helpSpacing);
        }
        else
        {
            ImGui.TableNextColumn();
            var reactValue = Math.Clamp(config.EffectResponsiveness, 0f, 10f);
            var reactFormat = reactValue < 0.05f ? Text("Sharpness.Off") : "%.1f";
            changed |= DrawFieldFloatSlider(
                Text("EffectResponsiveness"),
                Text("EffectResponsiveness.Help"),
                "##frameOptReactive",
                ref config.EffectResponsiveness,
                0f,
                10f,
                reactFormat,
                helpSpacing);

            ImGui.TableNextColumn();
            changed |= DrawSharpnessCell(helpSpacing);

            ImGui.TableNextColumn();
            changed |= DrawFieldCheckbox(
                Text("FrameCapSection"),
                Text(capAutoHelpKey),
                Text("FrameCapAuto"),
                "frameOptFrameCapAuto",
                ref config.FrameCapAuto,
                helpSpacing);
        }

        if (config.Mode == DLSSResolutionMode.Custom)
        {
            ImGui.TableNextColumn();
            if (DrawFieldFloatSlider(
                Text("CustomScale"),
                Text("CustomScale.Help"),
                "##frameOptCustomScale",
                ref config.CustomScalePercent,
                33f,
                100f,
                "%.1f%%",
                helpSpacing))
            {
                changed = true;
                rebuild = true;
            }
        }

        if (!config.FrameCapAuto)
        {
            ImGui.TableNextColumn();
            DrawFieldLabel(Text("FrameCapManual"), Text("FrameCapManual.Help"), helpSpacing);
            var capWidth = GetCellControlWidth();
            var cap = config.FrameCapFPS;
            if (OmniControls.InputFloat("##frameOptManualCap", ref cap, capWidth, 1f, 10f, "%.0f"))
            {
                config.FrameCapFPS = cap <= 0f ? 0f : Math.Clamp(cap, 20f, 1000f);
            }

            changed |= ImGui.IsItemDeactivatedAfterEdit();
        }

        return changed;
    }

    private bool DrawUpscaleModeCell
    (
        bool     useNativeAA,
        string   helpKey,
        float    helpSpacing,
        uint     outputWidth,
        uint     outputHeight,
        ref bool rebuild
    )
    {
        var changed = false;
        DrawFieldLabel(Text("DLSSMode"), Text(helpKey), helpSpacing);
        var cellWidth = GetCellControlWidth();
        var preview = FormatResolutionModePreview(config.Mode, useNativeAA);
        using var combo = OmniControls.Combo("##frameOptUpscaleMode", preview, cellWidth);
        if (combo)
        {
            foreach (var mode in AllUpscaleModes)
            {
                var itemLabel = FormatResolutionModeLabel(mode, useNativeAA, outputWidth, outputHeight);
                if (ImGui.Selectable(itemLabel, config.Mode == mode) && config.Mode != mode)
                {
                    config.Mode = mode;
                    changed     = true;
                    rebuild     = true;
                }
            }
        }

        return changed;
    }

    private bool DrawSharpnessCell(float helpSpacing)
    {
        var sharpPct = Math.Clamp(config.Sharpness * 100f, 0f, 100f);
        var sharpFormat = sharpPct < 0.5f ? Text("Sharpness.Off") : "%.0f%%";
        DrawFieldLabel(Text("Sharpness"), Text("Sharpness.Help"), helpSpacing);
        var cellWidth = GetCellControlWidth();
        if (OmniControls.SliderFloat("##frameOptSharpness", ref sharpPct, 0f, 100f, sharpFormat, cellWidth))
        {
            config.Sharpness = Math.Clamp(sharpPct / 100f, 0f, 1f);
        }

        return ImGui.IsItemDeactivatedAfterEdit();
    }

    private static ImRaii.TableDisposable BeginAlignedGrid
    (
        string id,
        int    columns
    )
    {
        var table = ImRaii.Table(
            id,
            columns,
            ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoPadOuterX | ImGuiTableFlags.NoSavedSettings,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (table)
        {
            for (var column = 0; column < columns; column++)
            {
                ImGui.TableSetupColumn($"##col{column}", ImGuiTableColumnFlags.WidthStretch, 1f);
            }
        }

        return table;
    }

    private static float GetCellControlWidth() =>
        MathF.Max(1f, MathF.Floor(ImGui.GetContentRegionAvail().X));

    private static void DrawFieldLabel
    (
        string label,
        string helpText,
        float  helpSpacing
    )
    {
        // 重置表行继承基线，防止首列带框控件的文本基线偏移下推同排其余列标签。
        ImGuiP.GetCurrentWindow().DC.CurrLineTextBaseOffset = 0f;
        ImGui.TextUnformatted(label);
        ImGui.SameLine(0f, helpSpacing);
        OmniControls.HelpIcon(helpText, referenceText: label);
    }

    private static bool DrawFieldCheckbox
    (
        string   fieldLabel,
        string   helpText,
        string   checkboxText,
        string   widgetID,
        ref bool value,
        float    helpSpacing
    )
    {
        DrawFieldLabel(fieldLabel, helpText, helpSpacing);
        var controlHeight = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var checkboxHeight = OmniControls.MeasureCheckbox(checkboxText).Y;
        var offsetY = MathF.Max(0f, (controlHeight - checkboxHeight) * 0.5f);
        if (offsetY > 0.5f)
        {
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + offsetY);
        }

        return OmniControls.Checkbox($"{checkboxText}##{widgetID}", ref value);
    }

    private static bool DrawFieldFloatSlider
    (
        string    label,
        string    helpText,
        string    id,
        ref float value,
        float     min,
        float     max,
        string    format,
        float     helpSpacing
    )
    {
        var current = Math.Clamp(value, min, max);
        DrawFieldLabel(label, helpText, helpSpacing);
        var cellWidth = GetCellControlWidth();
        if (OmniControls.SliderFloat(id, ref current, min, max, format, cellWidth))
        {
            value = Math.Clamp(current, min, max);
        }

        return ImGui.IsItemDeactivatedAfterEdit();
    }

    private static void DrawSectionDivider()
    {
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
    }

    private (string Label, string Preview) ResolveTransportLabelAndPreview(UpscaleBackend backend)
    {
        if (backend == UpscaleBackend.AmdFSR)
        {
            return (Text("FSREngineSection"), GetFSREngineLabel(config.FSREngine));
        }

        if (backend == UpscaleBackend.NvidiaDLSS && hardwareInfo is { IsNvidiaRTX: true })
        {
            return (Text("DLSSTransportSection"), GetDLSSTransportLabel(config.DLSSTransport));
        }

        var previewKey = backend == UpscaleBackend.IntelXeSS
            ? IsXeSSD3D12Mode() ? "Transport.AutoDX12" : "Transport.AutoDX11"
            : "Transport.NeedsRTX";
        return (Text("TransportSection"), Text(previewKey));
    }

    private string GetBackendLabel
    (
        UpscaleBackend backend,
        UpscaleBackend recommended
    )
    {
        var isCurrent = backend == recommended;
        var key = backend switch
        {
            UpscaleBackend.AmdFSR    => isCurrent ? "Backend.Amd.Current" : "Backend.Amd",
            UpscaleBackend.IntelXeSS => isCurrent ? "Backend.Intel.Current" : "Backend.Intel",
            _                        => isCurrent ? "Backend.Nvidia.Current" : "Backend.Nvidia"
        };
        return Text(key);
    }

    private string GetPresetLabel
    (
        OptimizationPreset preset,
        bool               useNativeAA
    ) => Text(preset == OptimizationPreset.UltraQuality && useNativeAA ? "Preset.UltraQuality.FSR" : $"Preset.{preset}");

    private string GetFSREngineLabel(AmdFSREngine engine) =>
        Text(engine == AmdFSREngine.DX12FSR4 ? "FSREngine.DX12FSR4" : "FSREngine.Native31");

    private bool IsNvidiaDLSSFrameGenSelected() =>
        selectedBackend == UpscaleBackend.NvidiaDLSS &&
        hardwareInfo is { IsNvidiaRTX: true } &&
        NvNgxD3D12Runtime.HasDriverDLSSG() &&
        frameGenController is not { DlssFGUnsupported: true };

    private string GetFrameGenModePreview(bool useNvidiaDLSSG)
    {
        if (!config.EnableFrameGeneration)
        {
            return Text("FrameGen.Mode.Off");
        }

        if (!useNvidiaDLSSG)
        {
            return Text("FrameGen.Mode.FSR2x");
        }

        var effective = NormalizeFrameGenMultiplier(config.FrameGenMultiplier);
        if (frameGenController is { UsingNvidiaDLSSG: true, MaxSupportedMultiplier: > 1 } fg)
        {
            effective = NormalizeFrameGenMultiplier(Math.Min(effective, fg.MaxSupportedMultiplier));
        }

        return GetDLSSFrameGenMultiplierLabel(effective);
    }

    private string GetDLSSFrameGenMultiplierLabel(int multiplier) => multiplier switch
    {
        6 => Text("FrameGen.Mode.DLSS6x"),
        4 => Text("FrameGen.Mode.DLSS4x"),
        3 => Text("FrameGen.Mode.DLSS3x"),
        _ => Text("FrameGen.Mode.DLSS2x")
    };

    private string GetDLSSTransportLabel(NvDLSSTransport transport) =>
        Text(transport == NvDLSSTransport.DX12Bridge ? "DLSSTransport.DX12Bridge" : "DLSSTransport.NativeDX11");

    private string GetDLSS5StyleLabel(DLSS5Style style) => Text($"DLSS5.Style.{style}");

    private string FormatResolutionModePreview
    (
        DLSSResolutionMode mode,
        bool               useNativeAA
    )
    {
        var modeKey = useNativeAA && mode == DLSSResolutionMode.DLAA ? "Mode.NativeAA" : $"Mode.{mode}";
        var baseName = Text(modeKey);
        return mode == DLSSResolutionMode.Custom
            ? string.Create(CultureInfo.InvariantCulture, $"{baseName} ({Math.Clamp(config.CustomScalePercent, 33f, 100f):0}%)")
            : baseName;
    }

    private string FormatResolutionModeLabel
    (
        DLSSResolutionMode mode,
        bool               useNativeAA,
        uint               outputWidth,
        uint               outputHeight
    )
    {
        var modeKey = useNativeAA && mode == DLSSResolutionMode.DLAA ? "Mode.NativeAA" : $"Mode.{mode}";
        var baseName = Text(modeKey);
        var size = DLSSController.FormatExpectedRenderSize(mode, config.CustomScalePercent, outputWidth, outputHeight, allowSupersample: true);
        return size.Length > 0 ? $"{baseName} ({size})" : baseName;
    }

    private string GetModelPresetLabel(DLSSModelPreset preset) => Text($"Model.{preset}");

    private string GetReflexLabel(ReflexMode mode) => Text($"Reflex.{mode}");

    internal static string FormatByteSize(long bytes)
    {
        if (bytes >= 1024L * 1024L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.0} MB");
        }

        if (bytes >= 1024L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0L, bytes)} B");
    }

    internal static string FormatTransferProgress
    (
        long downloadedBytes,
        long totalBytes
    )
    {
        if (totalBytes <= 0L)
        {
            return FormatByteSize(Math.Max(0L, downloadedBytes));
        }

        var clamped = Math.Clamp(downloadedBytes, 0L, totalBytes);
        if (totalBytes >= 1024L * 1024L)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{clamped / (1024.0 * 1024.0):0.0} / {totalBytes / (1024.0 * 1024.0):0.0} MB");
        }

        if (totalBytes >= 1024L)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{clamped / 1024.0:0} / {totalBytes / 1024.0:0} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{clamped} / {totalBytes} B");
    }
}
