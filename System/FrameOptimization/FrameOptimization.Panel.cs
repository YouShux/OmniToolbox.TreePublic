using System.Globalization;
using System.Threading.Tasks;
using Dalamud.Utility;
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

        if (DrawStatusSummary(in profile))
        {
            DrawSectionDivider();
        }

        using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(OmniTheme.Scale(6f), OmniTheme.Scale(4f))))
        {
            var gridLayout = ComputeConfigGridLayout(helpSpacing, helpSize);

            changed |= DrawCoreGrid(in gridLayout, helpSpacing, ref rebuild);
            DrawFrameGenerationRuntimeControls(spacing);

            if (selectedBackend == UpscaleBackend.NvidiaDLSS &&
                hardwareInfo is { IsNvidiaRTX: true } &&
                config.DLSSTransport == NvDLSSTransport.DX12Bridge)
            {
                DrawSectionDivider();
                changed |= DrawDLSS5Section(in gridLayout, spacing, helpSpacing, ref rebuild);
            }

            if (config.Preset == OptimizationPreset.Custom)
            {
                DrawSectionDivider();
                changed |= DrawCustomSettings(in gridLayout, in profile, helpSpacing, ref rebuild);
            }
        }

        DrawSectionDivider();
        var debugLogChanged = DrawDebugLogRow(spacing);

        if (changed)
        {
            NotifySettingsChanged(rebuild);
        }

        runtimeFileDialog.Draw();
        return changed || debugLogChanged;
    }

    private bool DrawDebugLogRow(float spacing)
    {
        var toggled = OmniControls.Checkbox($"{Text("DebugLog")}##frameOptDebugLog", ref config.EnableDebugLog);

        if (ResolveFrameGenRuntimeStatus() is { } status)
        {
            var checkboxMaxX = ImGui.GetItemRectMax().X;
            var rightEdge = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            var inlineAvail = rightEdge - MathF.Floor(checkboxMaxX + spacing);
            var fitsInline = !status.Text.Contains('\n') &&
                !status.Text.Contains('\r') &&
                MathF.Ceiling(OmniTextMeasurements.Measure(status.Text).X) + 1f <= inlineAvail;

            if (fitsInline)
            {
                ImGui.SameLine(0f, spacing);
                OmniControls.TextWrapped(status.Color, status.Text);
            }
            else
            {
                ImGui.Spacing();
                OmniControls.TextWrapped(status.Color, status.Text);
            }
        }

        return toggled;
    }

    private (string Text, Vector4 Color)? ResolveFrameGenRuntimeStatus()
    {
        if (!config.EnableFrameGeneration || !IsEnabled || frameGenController is null)
        {
            return null;
        }

        var useNvidia = IsNvidiaDLSSFrameGenSelected();
        var hasFSRDLLs = fgLoaderPath.Length > 0 && fgDLLPath.Length > 0;
        if (!useNvidia && !hasFSRDLLs)
        {
            return null;
        }

        var textColor = OmniTheme.Tokens.Text;
        var subtleText = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.78f);

        return frameGenController.State switch
        {
            FrameGenRuntimeState.Active when pacingController is { FrameGenKeepingUp: false } =>
                (string.Format(Text("FrameGen.StatusSlow"), frameGenController.ActiveLabel, frameGenController.ActiveMultiplier), OmniTheme.Tokens.Warning),
            FrameGenRuntimeState.Starting         => (Text("FrameGen.Starting"), subtleText),
            FrameGenRuntimeState.WaitingUpscaler  => (Text("FrameGen.WaitingUpscaler"), subtleText),
            FrameGenRuntimeState.Paused           => (Text("FrameGen.Paused"), subtleText),
            FrameGenRuntimeState.DriverConflict   => (Text("FrameGen.DriverConflict"), OmniTheme.Tokens.Warning),
            FrameGenRuntimeState.HooksUnavailable => (Text("FrameGen.HooksUnavailable"), OmniTheme.Tokens.Error),
            FrameGenRuntimeState.Error            => (string.Format(Text("FrameGen.StatusError"), frameGenController.LastError), OmniTheme.Tokens.Warning),
            _                                     => null
        };
    }

    internal readonly struct ConfigGridLayout
    {
        public int Columns { get; init; }
        public float Column0 { get; init; }
        public float Column1 { get; init; }
        public float Column2 { get; init; }
        public float Column3 { get; init; }

        public float GetColumnWidth(int index) => index switch
        {
            0 => Column0,
            1 => Column1,
            2 => Column2,
            3 => Column3,
            _ => 1f
        };
    }

    private ConfigGridLayout ComputeConfigGridLayout
    (
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var recommended = GetRecommendedBackend();
        var backend = selectedBackend;
        var useNativeAA = backend is UpscaleBackend.AmdFSR or UpscaleBackend.IntelXeSS;
        var minControlWidth = OmniTheme.Scale(145f);
        var (transportLabel, transportPreview) = ResolveTransportLabelAndPreview(backend);

        Span<float> coreItems =
        [
            MeasureFieldCellWidth(minControlWidth, Text("BackendSection"), helpSize, helpSpacing,
                OmniControls.MeasureCombo(GetBackendLabel(backend, recommended)).X),
            MeasureFieldCellWidth(minControlWidth, Text("PresetSection"), helpSize, helpSpacing,
                OmniControls.MeasureCombo(GetPresetLabel(config.Preset, useNativeAA)).X),
            MeasureFieldCellWidth(minControlWidth, transportLabel, helpSize, helpSpacing,
                OmniControls.MeasureCombo(transportPreview).X),
            MeasureFieldCellWidth(minControlWidth, Text("FrameGenSection"), helpSize, helpSpacing,
                OmniControls.MeasureCombo(GetFrameGenModePreview(IsNvidiaDLSSFrameGenSelected())).X)
        ];

        Span<float> dlss5Buffer = stackalloc float[4];
        var dlss5Count = 0;
        if (backend == UpscaleBackend.NvidiaDLSS &&
            hardwareInfo is { IsNvidiaRTX: true } &&
            config.DLSSTransport == NvDLSSTransport.DX12Bridge &&
            config.EnableDLSS5Neural &&
            dlss5Path.Length > 0)
        {
            dlss5Buffer[dlss5Count++] = MeasureFieldCellWidth(minControlWidth, Text("DLSS5.Style"), helpSize, helpSpacing,
                OmniControls.MeasureCombo(GetDLSS5StyleLabel(config.DLSS5Style)).X);
            dlss5Buffer[dlss5Count++] = MeasureFieldCellWidth(minControlWidth, Text("DLSS5.Intensity"), helpSize, helpSpacing);
            dlss5Buffer[dlss5Count++] = MeasureFieldCellWidth(minControlWidth, Text("DLSS5.LocalStructure"), helpSize, helpSpacing);
            dlss5Buffer[dlss5Count++] = MeasureFieldCellWidth(minControlWidth, Text("DLSS5.LocalTone"), helpSize, helpSpacing);
        }

        Span<float> customBuffer = stackalloc float[7];
        var customCount = 0;
        if (config.Preset == OptimizationPreset.Custom)
        {
            customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("DLSSMode"), helpSize, helpSpacing,
                OmniControls.MeasureCombo(FormatResolutionModePreview(config.Mode, useNativeAA)).X);

            if (backend == UpscaleBackend.NvidiaDLSS)
            {
                customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("ModelPreset"), helpSize, helpSpacing,
                    OmniControls.MeasureCombo(GetModelPresetLabel(config.ModelPreset)).X);
                customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("Sharpness"), helpSize, helpSpacing);
                customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("ReflexMode"), helpSize, helpSpacing,
                    OmniControls.MeasureCombo(GetReflexLabel(config.Reflex)).X);
                customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("FrameCapSection"), helpSize, helpSpacing,
                    OmniControls.MeasureCheckbox(Text("FrameCapAuto")).X);
            }
            else
            {
                customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("EffectResponsiveness"), helpSize, helpSpacing);
                customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("Sharpness"), helpSize, helpSpacing);
                customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("FrameCapSection"), helpSize, helpSpacing,
                    OmniControls.MeasureCheckbox(Text("FrameCapAuto")).X);
            }

            if (config.Mode == DLSSResolutionMode.Custom)
            {
                customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("CustomScale"), helpSize, helpSpacing);
            }

            if (!config.FrameCapAuto)
            {
                customBuffer[customCount++] = MeasureFieldCellWidth(minControlWidth, Text("FrameCapManual"), helpSize, helpSpacing,
                    OmniControls.MeasureInput("1000").X);
            }
        }

        var style = ImGui.GetStyle();
        var layout = ComputeConfigGridLayout(
            coreItems,
            dlss5Buffer[..dlss5Count],
            customBuffer[..customCount],
            ImGui.GetContentRegionAvail().X,
            style.CellPadding.X,
            style.ScrollbarSize,
            lastConfigGridColumns);

        lastConfigGridColumns = layout.Columns;
        return layout;
    }

    internal static ConfigGridLayout ComputeConfigGridLayout
    (
        float[]  coreItems,
        float[]? dlss5Items,
        float[]? customItems,
        float    availableWidth,
        float    cellPaddingX,
        float    hysteresis,
        int      previousColumns
    ) => ComputeConfigGridLayout(
        coreItems.AsSpan(),
        dlss5Items is null ? ReadOnlySpan<float>.Empty : dlss5Items.AsSpan(),
        customItems is null ? ReadOnlySpan<float>.Empty : customItems.AsSpan(),
        availableWidth,
        cellPaddingX,
        hysteresis,
        previousColumns);

    internal static ConfigGridLayout ComputeConfigGridLayout
    (
        ReadOnlySpan<float> coreItems,
        ReadOnlySpan<float> dlss5Items,
        ReadOnlySpan<float> customItems,
        float               availableWidth,
        float               cellPaddingX,
        float               hysteresis,
        int                 previousColumns
    )
    {
        var avail = MathF.Max(1f, availableWidth);
        // NoPadOuterX 表仅有 (columns - 1) 处列间内边距，不产生外侧列边距。
        var innerPadding = MathF.Max(0f, cellPaddingX) * 2f;
        var hysteresisWidth = MathF.Max(0f, hysteresis);
        var maxColumns = Math.Clamp(Math.Max(coreItems.Length, Math.Max(dlss5Items.Length, customItems.Length)), 1, 4);

        Span<float> colMins = stackalloc float[4];

        static float MeasureRequiredWidth
        (
            int                 columns,
            ReadOnlySpan<float> core,
            ReadOnlySpan<float> dlss5,
            ReadOnlySpan<float> custom,
            float               columnGap,
            Span<float>         mins
        )
        {
            mins[..columns].Clear();

            static void Accumulate(ReadOnlySpan<float> items, int cols, Span<float> target)
            {
                for (var i = 0; i < items.Length; i++)
                {
                    var col = i % cols;
                    // +1px 缓冲避免 ImGui 列宽向下取整导致 OmniControls.Combo 右侧裁切。
                    var minWidth = MathF.Max(1f, MathF.Ceiling(items[i]) + 1f);
                    if (minWidth > target[col])
                    {
                        target[col] = minWidth;
                    }
                }
            }

            Accumulate(core, columns, mins);
            Accumulate(dlss5, columns, mins);
            Accumulate(custom, columns, mins);

            var required = columnGap * (columns - 1);
            for (var col = 0; col < columns; col++)
            {
                required += mins[col];
            }

            return required;
        }

        var rawColumns = 1;
        for (var candidate = maxColumns; candidate >= 1; candidate--)
        {
            if (candidate == 1 ||
                MeasureRequiredWidth(candidate, coreItems, dlss5Items, customItems, innerPadding, colMins) <= avail)
            {
                rawColumns = candidate;
                break;
            }
        }

        if (previousColumns is >= 1 and <= 4 && rawColumns > previousColumns)
        {
            while (rawColumns > previousColumns &&
                   avail < MeasureRequiredWidth(rawColumns, coreItems, dlss5Items, customItems, innerPadding, colMins) + hysteresisWidth)
            {
                rawColumns--;
            }
        }

        MeasureRequiredWidth(rawColumns, coreItems, dlss5Items, customItems, innerPadding, colMins);
        var contentWidth = MathF.Max(1f, MathF.Floor(avail - innerPadding * (rawColumns - 1)));
        Span<float> widths = stackalloc float[4];

        if (rawColumns == 1)
        {
            widths[0] = contentWidth;
        }
        else
        {
            var slotWidth = MathF.Max(1f, contentWidth / rawColumns);
            Span<float> desired = stackalloc float[rawColumns];
            var minSum = 0f;
            var desiredSum = 0f;
            for (var i = 0; i < rawColumns; i++)
            {
                desired[i] = MathF.Max(colMins[i], slotWidth);
                minSum += colMins[i];
                desiredSum += MathF.Ceiling(desired[i]);
            }

            if (minSum >= contentWidth)
            {
                for (var i = 0; i < rawColumns; i++)
                {
                    widths[i] = colMins[i];
                }
            }
            else
            {
                var proportion = desiredSum > minSum
                    ? Math.Clamp((contentWidth - minSum) / (desiredSum - minSum), 0f, 1f)
                    : 0f;
                var allocated = 0f;
                for (var i = 0; i < rawColumns; i++)
                {
                    widths[i] = colMins[i] + MathF.Floor((MathF.Ceiling(desired[i]) - colMins[i]) * proportion);
                    allocated += widths[i];
                }

                widths[rawColumns - 1] += MathF.Max(0f, contentWidth - allocated);
            }
        }

        return new ConfigGridLayout
        {
            Columns = rawColumns,
            Column0 = widths[0],
            Column1 = widths[1],
            Column2 = widths[2],
            Column3 = widths[3]
        };
    }

    private static float MeasureFieldCellWidth
    (
        float   minControlWidth,
        string  label,
        Vector2 helpSize,
        float   helpSpacing,
        float   controlWidth = 0f
    ) => MathF.Max(minControlWidth, MathF.Max(MeasureFieldHeaderWidth(label, helpSize, helpSpacing), controlWidth));

    private static float MeasureFieldHeaderWidth
    (
        string  label,
        Vector2 helpSize,
        float   helpSpacing
    ) => OmniControls.MeasureGroup([OmniTextMeasurements.Measure(label), helpSize], helpSpacing).X;

    private bool DrawStatusSummary(in EffectiveProfile profile)
    {
        var textColor = OmniTheme.Tokens.Text;
        var subtleText = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.78f);
        var backend = selectedBackend;
        var drewAny = false;

        void SpaceBeforeNext()
        {
            if (drewAny)
            {
                ImGui.Spacing();
            }

            drewAny = true;
        }

        if (DrawHardwareCompatibilityWarning(backend, subtleText))
        {
            drewAny = true;
        }

        if (backend == UpscaleBackend.NvidiaDLSS &&
            hardwareInfo is { IsNvidiaRTX: true, DLSSFileVersion.Length: 0 } &&
            !profile.UsesD3D12DLSS)
        {
            SpaceBeforeNext();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusNoDLSSFile"));
        }

        if (IsEnabled && backend == UpscaleBackend.IntelXeSS &&
            temporalController is { Backend: UpscaleBackend.IntelXeSS, DriverOldWarning: true })
        {
            SpaceBeforeNext();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusXeSSOldDriver"));
        }

        if (IsEnabled && ResolveActionableUpscalerNotice(in profile, backend, subtleText) is { } notice)
        {
            SpaceBeforeNext();
            OmniControls.TextWrapped(notice.Color, notice.Text);
        }

        if (DrawActiveRuntimeBars(backend, in profile, drewAny))
        {
            drewAny = true;
        }

        return drewAny;
    }

    private bool DrawHardwareCompatibilityWarning
    (
        UpscaleBackend backend,
        Vector4        subtleText
    )
    {
        if (backend == UpscaleBackend.NvidiaDLSS && hardwareInfo is { IsNvidiaRTX: false })
        {
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusNonRTX"));
            return true;
        }

        if (backend == UpscaleBackend.IntelXeSS && hardwareInfo is { } hw)
        {
            if (hw.Vendor != GPUVendor.Intel)
            {
                OmniControls.TextWrapped(subtleText, Text("StatusXeSSDX12Info"));
                return true;
            }

            if (!hw.IsIntelArc)
            {
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusIntelNonArc"));
                return true;
            }
        }

        return false;
    }

    private bool DrawActiveRuntimeBars
    (
        UpscaleBackend      backend,
        in EffectiveProfile profile,
        bool                hasContentAbove
    )
    {
        if (backend == UpscaleBackend.IntelXeSS)
        {
            return DrawXeSSRuntimeBar(IsXeSSD3D12Mode(), hasContentAbove);
        }

        if (backend == UpscaleBackend.AmdFSR && profile.FSREngine == AmdFSREngine.DX12FSR4)
        {
            return DrawFSR4RuntimeBar(hasContentAbove);
        }

        return false;
    }

    private bool DrawXeSSRuntimeBar
    (
        bool useD3D12,
        bool hasContentAbove
    )
    {
        var hasDLL = (useD3D12 ? xessDX12Path : xessDX11Path).Length > 0;
        var downloading = xessStore.IsDownloading;
        var runtimeError = xessImportError.Length > 0 ? xessImportError : xessStore.LastError;
        if (hasDLL && !downloading && runtimeError.Length == 0)
        {
            return false;
        }

        if (hasContentAbove)
        {
            ImGui.Spacing();
        }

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

        return true;
    }

    private bool DrawFSR4RuntimeBar(bool hasContentAbove)
    {
        var hasDLLs = fsr4LoaderPath.Length > 0 && fsr4UpscalerPath.Length > 0;
        var downloading = fsr4Store.IsDownloading;
        var runtimeError = fsr4ImportError.Length > 0 ? fsr4ImportError : fsr4Store.LastError;
        if (hasDLLs && !downloading && runtimeError.Length == 0)
        {
            return false;
        }

        if (hasContentAbove)
        {
            ImGui.Spacing();
        }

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
            Util.OpenLink(FidelityFXPairRuntimeStore.OFFICIAL_RELEASE_URL);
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

        return true;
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

    private void OpenDLSSGLocalImportDialog()
    {
        runtimeFileDialog.OpenFileDialog(
            Text("FrameGen.DLSSImportDialogTitle"),
            ".dll",
            (selected, path) =>
            {
                if (!selected || string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                var task = Task.Run(() =>
                {
                    if (dlssgStore.ImportLocalDLL(path, out var err))
                    {
                        OnDLSSGRuntimeReady();
                        return;
                    }

                    _ = DalamudServices.Framework.RunOnFrameworkThread(() => dlssgImportError = err);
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

    private (string Text, Vector4 Color)? ResolveActionableUpscalerNotice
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
                    return (string.Format(CultureInfo.CurrentCulture, 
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
                    return (string.Format(CultureInfo.CurrentCulture, 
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
                return null;
            }

            if (!controller.HooksReady)
            {
                return (Text("StatusHooksFailed"), OmniTheme.Tokens.Error);
            }

            if (controller.LastError is { Length: > 0 } err)
            {
                var errKey = isDLSSShim
                    ? controller.ExecutionMode == TemporalExecutionMode.DLSSNativeDX11
                        ? "StatusDLSS11Error"
                        : "StatusDLSS12Error"
                    : isXeSS
                        ? "StatusXeSSError"
                        : "StatusFSRError";
                return (string.Format(Text(errKey), err), OmniTheme.Tokens.Warning);
            }

            return null;
        }

        if (dlssController is { } dlss && !dlss.Status.HooksReady)
        {
            return (Text("StatusHooksFailed"), OmniTheme.Tokens.Error);
        }

        return null;
    }

    private bool DrawCoreGrid
    (
        in ConfigGridLayout gridLayout,
        float               helpSpacing,
        ref bool            rebuild
    )
    {
        using var table = BeginAlignedGrid("##frameOptCoreGrid", in gridLayout);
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
                        var previousProfile = ResolveCurrentProfile();
                        if (preset == OptimizationPreset.Custom && config.Preset != OptimizationPreset.Custom)
                        {
                            config.CopyFromProfile(previousProfile);
                        }

                        if (config.Preset != preset)
                        {
                            config.Preset = preset;
                            var nextProfile = ResolveCurrentProfile();
                            changed = true;
                            rebuild = previousProfile.Mode != nextProfile.Mode ||
                                MathF.Abs(previousProfile.CustomScalePercent - nextProfile.CustomScalePercent) > 0.01f ||
                                previousProfile.LockResolution != nextProfile.LockResolution ||
                                previousProfile.ModelPreset != nextProfile.ModelPreset ||
                                previousProfile.EnableDLSS5Neural != nextProfile.EnableDLSS5Neural ||
                                previousProfile.DLSSTransport != nextProfile.DLSSTransport ||
                                previousProfile.FSREngine != nextProfile.FSREngine;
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
                        var wasEnabled = config.EnableFrameGeneration;
                        config.EnableFrameGeneration = true;
                        config.FrameGenMultiplier    = multiplier;
                        if (!wasEnabled)
                        {
                            frameGenController?.ResetFailure();
                            frameGenController?.ResetFlipFallback();
                        }

                        changed = true;
                    }
                }
            }
            else if (ImGui.Selectable(Text("FrameGen.Mode.FSR2x"), config.EnableFrameGeneration) &&
                     !config.EnableFrameGeneration)
            {
                config.EnableFrameGeneration = true;
                frameGenController?.ResetFailure();
                frameGenController?.ResetFlipFallback();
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

    private void DrawFrameGenerationRuntimeControls(float spacing)
    {
        var useNvidia = IsNvidiaDLSSFrameGenSelected();
        var hasFSRDLLs = fgLoaderPath.Length > 0 && fgDLLPath.Length > 0;
        var fsrDownloading = frameGenStore.IsDownloading;
        var fsrRuntimeError = fgImportError.Length > 0 ? fgImportError : frameGenStore.LastError;
        var hasDLSSGDLL = dlssgPath.Length > 0;
        var dlssgDownloading = dlssgStore.IsDownloading;
        var dlssgRuntimeError = dlssgImportError.Length > 0 ? dlssgImportError : dlssgStore.LastError;
        var sm86Downloading = sm86Store.IsDownloading;
        var sm86Error = sm86ActionError.Length > 0 ? sm86ActionError : sm86Store.LastError;
        var sm86Loaded = NvNgxD3D12Runtime.IsSm86ProxyLoaded();
        var sm86BundledPresent = NvNgxD3D12Runtime.HasSm86BundledRuntime();
        var isNvidiaFallback = selectedBackend == UpscaleBackend.NvidiaDLSS &&
            hardwareInfo is { IsNvidiaRTX: true } &&
            frameGenController is { DlssFGUnsupported: true };
        var showSm86Bar = sm86Downloading ||
            sm86Error.Length > 0 ||
            sm86UninstalledPendingRestart ||
            (selectedBackend == UpscaleBackend.NvidiaDLSS &&
             hardwareInfo is { IsNvidiaRTX: true } &&
             config.EnableFrameGeneration &&
             (!sm86BundledPresent || sm86ManagedProxyName.Length > 0));
        var showDLSSGBar = dlssgDownloading ||
            (useNvidia && !hasDLSSGDLL && (dlssgRuntimeError.Length > 0 || (config.EnableFrameGeneration && !dlssgStore.IsPreparing)));
        var showSection = config.EnableFrameGeneration ||
            fsrDownloading ||
            dlssgDownloading ||
            sm86Downloading ||
            sm86Error.Length > 0 ||
            (!useNvidia && fsrRuntimeError.Length > 0) ||
            (useNvidia && dlssgRuntimeError.Length > 0);
        if (!showSection)
        {
            return;
        }

        var textColor = OmniTheme.Tokens.Text;
        var subtleText = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.78f);

        if (isNvidiaFallback && config.EnableFrameGeneration)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(subtleText, Text("FrameGen.DLSSFallbackHint"));
        }

        if (showSm86Bar)
        {
            DrawSm86ProxyBar(spacing, subtleText, sm86Downloading, sm86Loaded, sm86BundledPresent, sm86Error);
        }

        if (showDLSSGBar)
        {
            ImGui.Spacing();
            var downloadLabel = dlssgDownloading
                ? Text("XeSS.CancelDownload")
                : $"{Text("XeSS.Download")} ({FormatByteSize(DLSSGRuntimeStore.OFFICIAL_DLL_BYTES)})";
            var importLabel = Text("XeSS.ImportLocal");
            var repoLabel = Text("XeSS.OpenRepo");

            var downloadBtnSize = OmniControls.CompactButtonSize(downloadLabel);
            var importBtnSize = OmniControls.CompactButtonSize(importLabel);
            var repoBtnSize = OmniControls.CompactButtonSize(repoLabel);

            if (OmniControls.SmallButton($"{downloadLabel}##frameOptDLSSGDownload", false, downloadBtnSize))
            {
                if (dlssgDownloading)
                {
                    dlssgStore.CancelDownload();
                }
                else
                {
                    dlssgImportError = string.Empty;
                    dlssgStore.StartDownload(InstanceLifetime, OnDLSSGRuntimeReady);
                }
            }

            if (useNvidia)
            {
                OmniControls.SameLineOrWrap(importBtnSize.X, spacing);
                using (ImRaii.Disabled(dlssgDownloading))
                {
                    if (OmniControls.SmallButton($"{importLabel}##frameOptDLSSGImport", false, importBtnSize))
                    {
                        OpenDLSSGLocalImportDialog();
                    }
                }

                OmniControls.SameLineOrWrap(repoBtnSize.X, spacing);
                if (OmniControls.SmallButton($"{repoLabel}##frameOptDLSSGRepo", false, repoBtnSize))
                {
                    Util.OpenLink(DLSSGRuntimeStore.OFFICIAL_RELEASE_URL);
                }
            }
        }

        if (dlssgDownloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(
                subtleText,
                string.Format(CultureInfo.CurrentCulture, 
                    Text("FrameGen.DLSSDownloading"),
                    dlssgStore.DownloadProgress * 100f,
                    FormatTransferProgress(dlssgStore.DownloadedBytes, dlssgStore.DownloadTotalBytes)));
        }

        if (useNvidia && dlssgRuntimeError.Length > 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, string.Format(Text("XeSS.RuntimeError"), dlssgRuntimeError));
        }

        if ((!useNvidia && (!hasFSRDLLs || fsrRuntimeError.Length > 0)) || fsrDownloading)
        {
            ImGui.Spacing();
            var pendingBytes = fgPendingDownloadBytes > 0L ? fgPendingDownloadBytes : FSRFrameGenRuntimeStore.PACKAGE_BYTES;
            var downloadLabel = fsrDownloading
                ? Text("XeSS.CancelDownload")
                : $"{Text("XeSS.Download")} ({FormatByteSize(pendingBytes)})";
            var importLabel = Text("XeSS.ImportLocal");
            var repoLabel = Text("XeSS.OpenRepo");

            var downloadBtnSize = OmniControls.CompactButtonSize(downloadLabel);
            var importBtnSize = OmniControls.CompactButtonSize(importLabel);
            var repoBtnSize = OmniControls.CompactButtonSize(repoLabel);

            if (OmniControls.SmallButton($"{downloadLabel}##frameOptFGDownload", false, downloadBtnSize))
            {
                if (fsrDownloading)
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
                using (ImRaii.Disabled(fsrDownloading))
                {
                    if (OmniControls.SmallButton($"{importLabel}##frameOptFGImport", false, importBtnSize))
                    {
                        OpenFrameGenLocalImportDialog();
                    }
                }

                OmniControls.SameLineOrWrap(repoBtnSize.X, spacing);
                if (OmniControls.SmallButton($"{repoLabel}##frameOptFGRepo", false, repoBtnSize))
                {
                    Util.OpenLink(FidelityFXPairRuntimeStore.OFFICIAL_RELEASE_URL);
                }
            }
        }

        if (fsrDownloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(
                subtleText,
                string.Format(CultureInfo.CurrentCulture, 
                    Text("FrameGen.Downloading"),
                    frameGenStore.DownloadProgress * 100f,
                    FormatTransferProgress(frameGenStore.DownloadedBytes, frameGenStore.DownloadTotalBytes)));
        }

        if (!useNvidia && fgHasPartial && !fsrDownloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("FrameGen.PartialHint"));
        }

        if (!useNvidia && fsrRuntimeError.Length > 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, string.Format(Text("XeSS.RuntimeError"), fsrRuntimeError));
        }

        if (!config.EnableFrameGeneration)
        {
            return;
        }

        if (!useNvidia && !hasFSRDLLs && !fsrDownloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("FrameGen.NeedsRuntime"));
        }
    }

    private void DrawSm86ProxyBar
    (
        float   spacing,
        Vector4 subtleText,
        bool    downloading,
        bool    loaded,
        bool    bundledPresent,
        string  errorText
    )
    {
        var hasManaged = sm86ManagedProxyName.Length > 0;
        var showDownloadButton = downloading || (!hasManaged && !bundledPresent && !loaded);

        ImGui.Spacing();
        var drewButton = false;

        if (showDownloadButton)
        {
            var downloadLabel = downloading
                ? Text("XeSS.CancelDownload")
                : string.Format(Text("FrameGen.Sm86.Download"), FormatByteSize(Sm86ProxyRuntimeStore.RELEASE_ZIP_BYTES));
            var downloadBtnSize = OmniControls.CompactButtonSize(downloadLabel);
            if (OmniControls.SmallButton($"{downloadLabel}##frameOptSm86Download", false, downloadBtnSize))
            {
                if (downloading)
                {
                    sm86Store.CancelDownload();
                }
                else
                {
                    sm86ActionError = string.Empty;
                    sm86UninstalledPendingRestart = false;
                    sm86Store.StartDownloadAndDeploy(InstanceLifetime, OnSm86RuntimeReady);
                }
            }

            drewButton = true;
        }

        if (hasManaged && !downloading)
        {
            var uninstallLabel = Text("FrameGen.Sm86.Uninstall");
            var uninstallBtnSize = OmniControls.CompactButtonSize(uninstallLabel);
            if (drewButton)
            {
                OmniControls.SameLineOrWrap(uninstallBtnSize.X, spacing);
            }

            if (OmniControls.SmallButton($"{uninstallLabel}##frameOptSm86Uninstall", false, uninstallBtnSize))
            {
                if (sm86Store.TryUninstall(out var requiresRestart, out var err))
                {
                    sm86ActionError = string.Empty;
                    sm86UninstalledPendingRestart = requiresRestart;
                    RefreshRuntimeVersions();
                    hasManaged = false;
                }
                else
                {
                    sm86ActionError = err;
                }
            }

            drewButton = true;
        }

        var releaseLabel = Text("FrameGen.Sm86.OpenRelease");
        var releaseBtnSize = OmniControls.CompactButtonSize(releaseLabel);
        if (drewButton)
        {
            OmniControls.SameLineOrWrap(releaseBtnSize.X, spacing);
        }

        if (OmniControls.SmallButton($"{releaseLabel}##frameOptSm86Release", false, releaseBtnSize))
        {
            Util.OpenLink(Sm86ProxyRuntimeStore.RELEASE_PAGE_URL);
        }

        ImGui.SameLine(0f, OmniTheme.Scale(4f));
        OmniControls.HelpIcon(Text("FrameGen.Sm86.Notice"), referenceText: releaseLabel);

        if (downloading)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(
                subtleText,
                string.Format(CultureInfo.CurrentCulture, 
                    Text("FrameGen.Sm86.Downloading"),
                    sm86Store.DownloadProgress * 100f,
                    FormatTransferProgress(sm86Store.DownloadedBytes, sm86Store.DownloadTotalBytes)));
        }
        else if (hasManaged && !loaded)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(
                subtleText,
                string.Format(Text("FrameGen.Sm86.PendingRestart"), sm86ManagedProxyName));
        }
        else if (sm86UninstalledPendingRestart)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(subtleText, Text("FrameGen.Sm86.UninstallPendingRestart"));
        }

        if (errorText.Length > 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, string.Format(Text("XeSS.RuntimeError"), errorText));
        }
    }

    private bool DrawDLSS5Section
    (
        in ConfigGridLayout gridLayout,
        float               spacing,
        float               helpSpacing,
        ref bool            rebuild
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
                string.Format(CultureInfo.CurrentCulture, 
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

        if (temporalController is { ExecutionMode: TemporalExecutionMode.DLSSDX12, NeuralStatusLabel.Length: > 0 } activeController &&
            activeController.NeuralStatusLabel.Contains(':', StringComparison.Ordinal))
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(
                OmniTheme.Tokens.Warning,
                string.Format(Text("DLSS5.StatusBypassed"), activeController.NeuralStatusLabel));
        }

        ImGui.Spacing();
        using var table = BeginAlignedGrid("##frameOptDLSS5Grid", in gridLayout);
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
        in ConfigGridLayout gridLayout,
        in EffectiveProfile profile,
        float               helpSpacing,
        ref bool            rebuild
    )
    {
        var backend = selectedBackend;

        using var table = BeginAlignedGrid("##frameOptCustomGrid", in gridLayout);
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
            if (OmniControls.InputFloat("##frameOptManualCap", ref cap, capWidth, 0f, 0f, "%.0f"))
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

    private static unsafe ImRaii.TableDisposable BeginAlignedGrid
    (
        string              id,
        in ConfigGridLayout layout
    )
    {
        var table = ImRaii.Table(
            id,
            layout.Columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX | ImGuiTableFlags.NoSavedSettings,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (table)
        {
            var nativeTable = ImGuiP.GetCurrentTable();
            for (var column = 0; column < layout.Columns; column++)
            {
                var weight = MathF.Max(1f, layout.GetColumnWidth(column));
                ImGui.TableSetupColumn($"##col{column}", ImGuiTableColumnFlags.WidthStretch, weight);
                if (!nativeTable.IsNull && nativeTable.Columns.Data is not null && column < nativeTable.ColumnsCount)
                {
                    nativeTable.Columns.Data[column].StretchWeight = weight;
                }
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
        NvNgxD3D12Runtime.HasDriverDLSSG(dlssgPath.Length > 0) &&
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
