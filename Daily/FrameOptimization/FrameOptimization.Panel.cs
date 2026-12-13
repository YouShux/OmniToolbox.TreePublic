using System.Threading.Tasks;
using Dalamud.Utility;
using OmenTools;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    private static readonly DLSSResolutionMode[] AllDLSSModes =
    [
        DLSSResolutionMode.DLAA,
        DLSSResolutionMode.Quality,
        DLSSResolutionMode.Balanced,
        DLSSResolutionMode.Performance,
        DLSSResolutionMode.UltraPerformance,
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

    public override bool DrawSettings()
    {
        CollectHardwareDetection();

        var frameNow = ImGui.GetFrameCount();
        var freshlyExpanded = frameNow - lastPanelDrawFrame > 2;
        lastPanelDrawFrame = frameNow;

        // 面板重新展开时：保留用户已保存且当前显卡支持的方案；未设置或上次仅预览了不兼容方案时回到有效首选方案。
        if (freshlyExpanded)
        {
            SyncBackendFromPreferences();
        }

        var changed = false;
        var rebuild = false;
        var spacing = OmniTheme.Scale(12f);
        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();

        DrawStatusSummary();
        DrawSectionDivider();
        changed |= DrawBackendBar(spacing, helpSpacing, helpSize);
        ImGui.Spacing();
        changed |= DrawPresetBar(spacing, helpSpacing, helpSize, ref rebuild);

        if (config.Preset == OptimizationPreset.Custom)
        {
            DrawSectionDivider();
            changed |= DrawCustomSettings(helpSpacing, helpSize, ref rebuild);
        }

        if (changed)
        {
            NotifySettingsChanged(rebuild);
        }

        xessFileDialog.Draw();
        return changed;
    }

    private void DrawStatusSummary()
    {
        var textColor = OmniTheme.Tokens.Text;
        var subtleText = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.78f);
        var backend = selectedBackend;


        string hardwareText;
        var hardwareColor = textColor;
        if (hardwareInfo is { } hw)
        {
            var techText = backend switch
            {
                UpscaleBackend.AmdFSR    => Text("StatusFSRBackend"),
                UpscaleBackend.IntelXeSS => xessFileVersion.Length > 0
                    ? $"XeSS {xessFileVersion}"
                    : Text("StatusXeSSMissing"),
                _ => hw.DLSSFileVersion.Length > 0
                    ? $"DLSS {hw.DLSSFileVersion}"
                    : Text("StatusNoDLSSFile")
            };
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
            DrawHardwareCompatibilityWarning(backend);
            if (backend == UpscaleBackend.IntelXeSS)
            {
                DrawXeSSRuntimeBar();
            }

            return;
        }

        var profile = ResolveCurrentProfile();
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

        DrawHardwareCompatibilityWarning(backend);
        if (backend == UpscaleBackend.IntelXeSS)
        {
            if (temporalController is { Backend: UpscaleBackend.IntelXeSS, DriverOldWarning: true })
            {
                ImGui.Spacing();
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusXeSSOldDriver"));
            }

            DrawXeSSRuntimeBar();
        }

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

    private void DrawHardwareCompatibilityWarning(UpscaleBackend backend)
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
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusNonIntelArc"));
            }
            else if (!hw.IsIntelArc)
            {
                ImGui.Spacing();
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusIntelNonArc"));
            }
        }
    }

    private void DrawXeSSRuntimeBar()
    {
        var hasDLL = xessStore.TryResolveDLLPath(out _);
        var downloading = xessStore.IsDownloading;
        var runtimeError = xessImportError.Length > 0 ? xessImportError : xessStore.LastError;
        if (hasDLL && !downloading && runtimeError.Length == 0)
        {
            return;
        }

        ImGui.Spacing();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var downloadLabel = downloading ? Text("XeSS.CancelDownload") : Text("XeSS.Download");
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
                xessStore.StartDownload(InstanceLifetime, OnXeSSRuntimeReady);
            }
        }

        OmniControls.SameLineOrWrap(importBtnSize.X, spacing);
        using (ImRaii.Disabled(downloading))
        {
            if (OmniControls.SmallButton($"{importLabel}##frameOptXeSSImport", false, importBtnSize))
            {
                OpenXeSSLocalImportDialog();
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

    private void OpenXeSSLocalImportDialog()
    {
        xessFileDialog.OpenFileDialog(
            Text("XeSS.ImportDialogTitle"),
            ".dll",
            (selected, path) =>
            {
                if (!selected || string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                var task = Task.Run(() =>
                {
                    var ok = xessStore.ImportLocalDLL(path, out var err);
                    _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
                    {
                        if (!ok)
                        {
                            xessImportError = err;
                            return;
                        }

                        xessImportError = string.Empty;
                        RefreshXeSSVersion();
                        gameSettings.ForceNextTick();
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
        if (backend is UpscaleBackend.AmdFSR or UpscaleBackend.IntelXeSS)
        {
            var isXeSS = backend == UpscaleBackend.IntelXeSS;
            if (isXeSS)
            {
                if (xessStore.IsDownloading)
                {
                    return (string.Format(Text("StatusXeSSDownloading"), xessStore.DownloadProgress * 100f), subtleText);
                }

                if (!xessStore.TryResolveDLLPath(out _))
                {
                    return (Text("StatusXeSSNeedsRuntime"), OmniTheme.Tokens.Warning);
                }
            }

            var controller = temporalController is { } active && active.Backend == backend ? active : null;
            if (controller is null)
            {
                return (Text(isXeSS ? "StatusXeSSWaiting" : "StatusFSRWaiting"), subtleText);
            }

            if (!controller.HooksReady)
            {
                return (Text("StatusHooksFailed"), OmniTheme.Tokens.Error);
            }

            if (controller.LastError is { Length: > 0 } err)
            {
                return (string.Format(Text(isXeSS ? "StatusXeSSError" : "StatusFSRError"), err), OmniTheme.Tokens.Warning);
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
                    Text(isXeSS ? "StatusXeSSActive" : "StatusFSRActive"),
                    status.RenderWidth,
                    status.RenderHeight,
                    status.OutputWidth,
                    status.OutputHeight,
                    scalePct,
                    stability);
                return (activeText, status.Stable ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Warning);
            }

            return (Text(isXeSS ? "StatusXeSSWaiting" : "StatusFSRWaiting"), subtleText);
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

    private bool DrawBackendBar
    (
        float   spacing,
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var recommended = GetRecommendedBackend();
        var changed = false;

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Text("BackendSection"));

        changed |= DrawBackendRadio(
            UpscaleBackend.NvidiaDLSS,
            recommended == UpscaleBackend.NvidiaDLSS ? "Backend.Nvidia.Current" : "Backend.Nvidia",
            "Backend.Nvidia.Help",
            spacing,
            helpSpacing,
            helpSize);
        changed |= DrawBackendRadio(
            UpscaleBackend.AmdFSR,
            recommended == UpscaleBackend.AmdFSR ? "Backend.Amd.Current" : "Backend.Amd",
            "Backend.Amd.Help",
            spacing,
            helpSpacing,
            helpSize);
        changed |= DrawBackendRadio(
            UpscaleBackend.IntelXeSS,
            recommended == UpscaleBackend.IntelXeSS ? "Backend.Intel.Current" : "Backend.Intel",
            "Backend.Intel.Help",
            spacing,
            helpSpacing,
            helpSize);

        return changed;
    }

    private bool DrawBackendRadio
    (
        UpscaleBackend backend,
        string         labelKey,
        string         helpKey,
        float          spacing,
        float          helpSpacing,
        Vector2        helpSize
    )
    {
        var label = Text(labelKey);
        OmniControls.SameLineOrWrap(
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(label), helpSize], helpSpacing).X,
            spacing);

        var changed = false;
        using (ImRaii.Group())
        {
            if (OmniControls.RadioButton($"{label}##frameOptBackend_{backend}", selectedBackend == backend))
            {
                changed |= SwitchBackendManually(backend);
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text(helpKey), referenceText: label);
        }

        return changed;
    }

    private bool DrawPresetBar
    (
        float    spacing,
        float    helpSpacing,
        Vector2  helpSize,
        ref bool rebuild
    )
    {
        var changed = false;
        var backend = selectedBackend;
        var isTemporalShim = backend is UpscaleBackend.AmdFSR or UpscaleBackend.IntelXeSS;
        var helpSuffix = backend switch
        {
            UpscaleBackend.AmdFSR    => ".FSR.Help",
            UpscaleBackend.IntelXeSS => ".XeSS.Help",
            _                        => ".Help"
        };

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Text("PresetSection"));

        changed |= DrawPresetRadio(
            OptimizationPreset.UltraQuality,
            isTemporalShim ? "Preset.UltraQuality.FSR" : "Preset.UltraQuality",
            $"Preset.UltraQuality{helpSuffix}",
            spacing,
            helpSpacing,
            helpSize,
            ref rebuild);
        changed |= DrawPresetRadio(
            OptimizationPreset.Quality,
            "Preset.Quality",
            $"Preset.Quality{helpSuffix}",
            spacing,
            helpSpacing,
            helpSize,
            ref rebuild);
        changed |= DrawPresetRadio(
            OptimizationPreset.Balanced,
            "Preset.Balanced",
            $"Preset.Balanced{helpSuffix}",
            spacing,
            helpSpacing,
            helpSize,
            ref rebuild);
        changed |= DrawPresetRadio(
            OptimizationPreset.Performance,
            "Preset.Performance",
            $"Preset.Performance{helpSuffix}",
            spacing,
            helpSpacing,
            helpSize,
            ref rebuild);
        changed |= DrawPresetRadio(
            OptimizationPreset.Custom,
            "Preset.Custom",
            "Preset.Custom.Help",
            spacing,
            helpSpacing,
            helpSize,
            ref rebuild);

        return changed;
    }

    private bool DrawPresetRadio
    (
        OptimizationPreset preset,
        string             labelKey,
        string             helpKey,
        float              spacing,
        float              helpSpacing,
        Vector2            helpSize,
        ref bool           rebuild
    )
    {
        var label = Text(labelKey);
        OmniControls.SameLineOrWrap(
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(label), helpSize], helpSpacing).X,
            spacing);

        var changed = false;
        using (ImRaii.Group())
        {
            if (OmniControls.RadioButton($"{label}##frameOptPreset_{preset}", config.Preset == preset))
            {
                if (preset == OptimizationPreset.Custom && config.Preset != OptimizationPreset.Custom)
                {
                    config.CopyFromProfile(ResolveCurrentProfile());
                }

                config.Preset = preset;
                changed       = true;
                rebuild       = true;
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text(helpKey), referenceText: label);
        }

        return changed;
    }

    private bool DrawCustomSettings
    (
        float    helpSpacing,
        Vector2  helpSize,
        ref bool rebuild
    )
    {
        var changed = false;
        var backend = selectedBackend;
        var sectionKey = backend switch
        {
            UpscaleBackend.AmdFSR    => "SectionFSR",
            UpscaleBackend.IntelXeSS => "SectionXeSS",
            _                        => "SectionDLSS"
        };

        OmniControls.SectionLabel(Text(sectionKey));
        ImGui.Spacing();
        changed |= backend == UpscaleBackend.NvidiaDLSS
            ? DrawDLSSGrid(helpSpacing, helpSize, ref rebuild)
            : DrawTemporalGrid(backend == UpscaleBackend.IntelXeSS, helpSpacing, helpSize, ref rebuild);

        DrawSectionDivider();

        OmniControls.SectionLabel(Text("SectionPacing"));
        ImGui.Spacing();
        changed |= DrawPacingGrid(backend, helpSpacing, helpSize);

        DrawSectionDivider();

        OmniControls.SectionLabel(Text("SectionGameSettings"));
        ImGui.Spacing();
        changed |= DrawGameSettingsGrid(backend, helpSpacing, helpSize);

        return changed;
    }

    private bool DrawDLSSGrid
    (
        float    helpSpacing,
        Vector2  helpSize,
        ref bool rebuild
    )
    {
        var comboWidth = OmniTheme.Scale(210f);
        var sliderWidth = OmniTheme.Scale(160f);
        var controlHeight = ImGui.GetFrameHeight();

        var modeLabel = Text("DLSSMode");
        var modelLabel = Text("ModelPreset");
        var sharpLabel = Text("Sharpness");
        var scaleLabel = Text("CustomScale");

        var minCellWidth = MathF.Max(
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(modeLabel), new Vector2(comboWidth, controlHeight), helpSize], helpSpacing).X,
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(modelLabel), new Vector2(comboWidth, controlHeight), helpSize], helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(sharpLabel), new Vector2(sliderWidth, controlHeight), helpSize], helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(scaleLabel), new Vector2(sliderWidth, controlHeight), helpSize], helpSpacing).X);

        var columns = OmniControls.ColumnsThatFit(2, minCellWidth);
        using var table = ImRaii.Table(
            "##frameOptDLSSGrid",
            columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (!table)
        {
            return false;
        }

        for (var column = 0; column < columns; column++)
        {
            ImGui.TableSetupColumn($"##dlssCol{column}", ImGuiTableColumnFlags.WidthStretch, 1f);
        }

        var changed = false;
        var dlssStatus = dlssController?.Status ?? default;

        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        changed |= DrawUpscaleModeCombo(useNativeAA: false, modeLabel, "DLSSMode.Help", comboWidth, helpSpacing, dlssStatus.OutputWidth, dlssStatus.OutputHeight, ref rebuild);

        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(modelLabel);
            ImGui.SameLine(0f, helpSpacing);
            using (var combo = OmniControls.Combo("##frameOptModelPreset", GetModelPresetLabel(config.ModelPreset), comboWidth))
            {
                if (combo)
                {
                    foreach (var preset in AllModelPresets)
                    {
                        if (ImGui.Selectable(GetModelPresetLabel(preset), config.ModelPreset == preset))
                        {
                            config.ModelPreset = preset;
                            changed            = true;
                            rebuild            = true;
                        }
                    }
                }
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("ModelPreset.Help"), referenceText: modelLabel);
        }

        ImGui.TableNextColumn();
        changed |= DrawSharpnessSlider(sharpLabel, sliderWidth, helpSpacing);

        ImGui.TableNextColumn();
        if (DrawCellCheckboxWithHelp("LockResolution", "LockResolution.Help", ref config.LockResolution, helpSpacing))
        {
            changed = true;
            rebuild = true;
        }

        if (config.Mode == DLSSResolutionMode.Custom)
        {
            ImGui.TableNextColumn();
            changed |= DrawCustomScaleSlider(scaleLabel, sliderWidth, helpSpacing, ref rebuild);
        }

        return changed;
    }

    private bool DrawTemporalGrid
    (
        bool     isXeSS,
        float    helpSpacing,
        Vector2  helpSize,
        ref bool rebuild
    )
    {
        var comboWidth = OmniTheme.Scale(210f);
        var sliderWidth = OmniTheme.Scale(160f);
        var controlHeight = ImGui.GetFrameHeight();

        var modeLabel = Text("DLSSMode");
        var reactiveLabel = Text("EffectResponsiveness");
        var sharpLabel = Text("Sharpness");
        var scaleLabel = Text("CustomScale");

        var minCellWidth = MathF.Max(
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(modeLabel), new Vector2(comboWidth, controlHeight), helpSize], helpSpacing).X,
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(reactiveLabel), new Vector2(sliderWidth, controlHeight), helpSize], helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(sharpLabel), new Vector2(sliderWidth, controlHeight), helpSize], helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(scaleLabel), new Vector2(sliderWidth, controlHeight), helpSize], helpSpacing).X);

        var columns = OmniControls.ColumnsThatFit(2, minCellWidth);
        using var table = ImRaii.Table(
            "##frameOptTemporalGrid",
            columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (!table)
        {
            return false;
        }

        for (var column = 0; column < columns; column++)
        {
            ImGui.TableSetupColumn($"##temporalCol{column}", ImGuiTableColumnFlags.WidthStretch, 1f);
        }

        var changed = false;
        var temporalStatus = temporalController?.Status ?? default;

        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        changed |= DrawUpscaleModeCombo(
            useNativeAA: true,
            modeLabel,
            isXeSS ? "XeSSMode.Help" : "FSRMode.Help",
            comboWidth,
            helpSpacing,
            temporalStatus.OutputWidth,
            temporalStatus.OutputHeight,
            ref rebuild);

        ImGui.TableNextColumn();
        var reactValue = Math.Clamp(config.EffectResponsiveness, 0f, 10f);
        var reactFormat = reactValue < 0.05f ? Text("Sharpness.Off") : "%.1f";
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(reactiveLabel);
            ImGui.SameLine(0f, helpSpacing);
            if (OmniControls.SliderFloat("##frameOptReactive", ref reactValue, 0f, 10f, reactFormat, sliderWidth))
            {
                config.EffectResponsiveness = Math.Clamp(reactValue, 0f, 10f);
            }

            changed |= ImGui.IsItemDeactivatedAfterEdit();
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("EffectResponsiveness.Help"), referenceText: reactiveLabel);
        }

        ImGui.TableNextColumn();
        changed |= DrawSharpnessSlider(sharpLabel, sliderWidth, helpSpacing);

        ImGui.TableNextColumn();
        if (DrawCellCheckboxWithHelp("LockResolution", "LockResolution.Help", ref config.LockResolution, helpSpacing))
        {
            changed = true;
            rebuild = true;
        }

        if (config.Mode == DLSSResolutionMode.Custom)
        {
            ImGui.TableNextColumn();
            changed |= DrawCustomScaleSlider(scaleLabel, sliderWidth, helpSpacing, ref rebuild);
        }

        return changed;
    }

    private bool DrawUpscaleModeCombo
    (
        bool     useNativeAA,
        string   modeLabel,
        string   helpKey,
        float    comboWidth,
        float    helpSpacing,
        uint     outputWidth,
        uint     outputHeight,
        ref bool rebuild
    )
    {
        var changed = false;
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(modeLabel);
            ImGui.SameLine(0f, helpSpacing);
            var preview = FormatResolutionModeLabel(config.Mode, useNativeAA, outputWidth, outputHeight);
            using (var combo = OmniControls.Combo("##frameOptUpscaleMode", preview, comboWidth))
            {
                if (combo)
                {
                    foreach (var mode in AllDLSSModes)
                    {
                        var itemLabel = FormatResolutionModeLabel(mode, useNativeAA, outputWidth, outputHeight);
                        if (ImGui.Selectable(itemLabel, config.Mode == mode))
                        {
                            config.Mode = mode;
                            changed     = true;
                            rebuild     = true;
                        }
                    }
                }
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text(helpKey), referenceText: modeLabel);
        }

        return changed;
    }

    private bool DrawSharpnessSlider
    (
        string sharpLabel,
        float  sliderWidth,
        float  helpSpacing
    )
    {
        var sharpPct = Math.Clamp(config.Sharpness * 100f, 0f, 100f);
        var sharpFormat = sharpPct < 0.5f ? Text("Sharpness.Off") : "%.0f%%";
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(sharpLabel);
            ImGui.SameLine(0f, helpSpacing);
            if (OmniControls.SliderFloat("##frameOptSharpness", ref sharpPct, 0f, 100f, sharpFormat, sliderWidth))
            {
                config.Sharpness = Math.Clamp(sharpPct / 100f, 0f, 1f);
            }

            var changed = ImGui.IsItemDeactivatedAfterEdit();
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("Sharpness.Help"), referenceText: sharpLabel);
            return changed;
        }
    }

    private bool DrawCustomScaleSlider
    (
        string   scaleLabel,
        float    sliderWidth,
        float    helpSpacing,
        ref bool rebuild
    )
    {
        var changed = false;
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(scaleLabel);
            ImGui.SameLine(0f, helpSpacing);
            var pct = Math.Clamp(config.CustomScalePercent, 33f, 100f);
            if (OmniControls.SliderFloat("##frameOptCustomScale", ref pct, 33f, 100f, "%.1f%%", sliderWidth))
            {
                config.CustomScalePercent = Math.Clamp(pct, 33f, 100f);
            }

            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                changed = true;
                rebuild = true;
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("CustomScale.Help"), referenceText: scaleLabel);
        }

        return changed;
    }

    private bool DrawPacingGrid
    (
        UpscaleBackend backend,
        float          helpSpacing,
        Vector2        helpSize
    )
    {
        var smallComboWidth = OmniTheme.Scale(140f);
        var capWidth = OmniTheme.Scale(110f);
        var controlHeight = ImGui.GetFrameHeight();

        var reflexLabel = Text("ReflexMode");
        var antiLagLabel = Text("AntiLagMode");
        var capAutoLabel = Text("FrameCapAuto");
        var capManualLabel = Text("FrameCapManual");

        var minCellWidth = MathF.Max(
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(capAutoLabel), helpSize], helpSpacing).X,
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(capManualLabel), new Vector2(capWidth, controlHeight), helpSize], helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(Text("RefreshLock")), helpSize], helpSpacing).X);
        if (backend == UpscaleBackend.NvidiaDLSS)
        {
            minCellWidth = MathF.Max(
                minCellWidth,
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(reflexLabel), new Vector2(smallComboWidth, controlHeight), helpSize], helpSpacing).X);
        }
        else if (backend == UpscaleBackend.AmdFSR)
        {
            minCellWidth = MathF.Max(
                minCellWidth,
                OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(antiLagLabel), helpSize], helpSpacing).X);
        }

        var columns = OmniControls.ColumnsThatFit(2, minCellWidth);
        using var table = ImRaii.Table(
            "##frameOptPacingGrid",
            columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (!table)
        {
            return false;
        }

        for (var column = 0; column < columns; column++)
        {
            ImGui.TableSetupColumn($"##pacingCol{column}", ImGuiTableColumnFlags.WidthStretch, 1f);
        }

        var changed = false;

        ImGui.TableNextRow();

        if (backend == UpscaleBackend.AmdFSR)
        {
            ImGui.TableNextColumn();
            changed |= DrawCellCheckboxWithHelp("AntiLagMode", "AntiLagMode.Help", ref config.AntiLag2, helpSpacing);
        }
        else if (backend == UpscaleBackend.NvidiaDLSS)
        {
            ImGui.TableNextColumn();
            using (ImRaii.Group())
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(reflexLabel);
                ImGui.SameLine(0f, helpSpacing);
                using (var combo = OmniControls.Combo("##frameOptReflex", GetReflexLabel(config.Reflex), smallComboWidth))
                {
                    if (combo)
                    {
                        foreach (var mode in AllReflexModes)
                        {
                            if (ImGui.Selectable(GetReflexLabel(mode), config.Reflex == mode))
                            {
                                config.Reflex = mode;
                                changed       = true;
                            }
                        }
                    }
                }

                ImGui.SameLine(0f, helpSpacing);
                OmniControls.HelpIcon(Text("ReflexMode.Help"), referenceText: reflexLabel);
            }
        }

        var capAutoHelpKey = backend switch
        {
            UpscaleBackend.AmdFSR    => "FrameCapAuto.FSR.Help",
            UpscaleBackend.IntelXeSS => "FrameCapAuto.XeSS.Help",
            _                        => "FrameCapAuto.Help"
        };

        ImGui.TableNextColumn();
        changed |= DrawCellCheckboxWithHelp(
            "FrameCapAuto",
            capAutoHelpKey,
            ref config.FrameCapAuto,
            helpSpacing);

        ImGui.TableNextColumn();
        changed |= DrawCellCheckboxWithHelp("RefreshLock", "RefreshLock.Help", ref config.RefreshLock, helpSpacing);

        if (!config.FrameCapAuto)
        {
            ImGui.TableNextColumn();
            using (ImRaii.Group())
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(capManualLabel);
                ImGui.SameLine(0f, helpSpacing);
                var cap = config.FrameCapFPS;
                if (OmniControls.InputFloat("##frameOptManualCap", ref cap, capWidth, 1f, 10f, "%.0f"))
                {
                    config.FrameCapFPS = cap <= 0f ? 0f : Math.Clamp(cap, 20f, 1000f);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
                ImGui.SameLine(0f, helpSpacing);
                OmniControls.HelpIcon(Text("FrameCapManual.Help"), referenceText: capManualLabel);
            }
        }

        return changed;
    }

    private bool DrawGameSettingsGrid
    (
        UpscaleBackend backend,
        float          helpSpacing,
        Vector2        helpSize
    )
    {
        var upscaleKey = backend switch
        {
            UpscaleBackend.AmdFSR    => "ManageUpscaling.FSR",
            UpscaleBackend.IntelXeSS => "ManageUpscaling.XeSS",
            _                        => "ManageUpscaling"
        };
        var upscaleHelpKey = backend switch
        {
            UpscaleBackend.AmdFSR    => "ManageUpscaling.FSR.Help",
            UpscaleBackend.IntelXeSS => "ManageUpscaling.XeSS.Help",
            _                        => "ManageUpscaling.Help"
        };

        ReadOnlySpan<string> keys =
        [
            "AutoGameSettings",
            upscaleKey,
            "ManageFrameLimit",
            "ManageRadialBlur"
        ];
        var minWidth = 0f;
        foreach (var key in keys)
        {
            minWidth = MathF.Max(
                minWidth,
                OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(Text(key)), helpSize], helpSpacing).X);
        }

        var columns = OmniControls.ColumnsThatFit(4, minWidth);
        using var table = ImRaii.Table(
            "##frameOptGameSettingsGrid",
            columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (!table)
        {
            return false;
        }

        for (var column = 0; column < columns; column++)
        {
            ImGui.TableSetupColumn($"##gameSetCol{column}", ImGuiTableColumnFlags.WidthStretch, 1f);
        }

        var changed = false;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        changed |= DrawCellCheckboxWithHelp("AutoGameSettings", "AutoGameSettings.Help", ref config.AutoGameSettings, helpSpacing);

        using (ImRaii.Disabled(!config.AutoGameSettings))
        {
            ImGui.TableNextColumn();
            changed |= DrawCellCheckboxWithHelp(upscaleKey, upscaleHelpKey, ref config.ManageUpscaling, helpSpacing);
            ImGui.TableNextColumn();
            changed |= DrawCellCheckboxWithHelp("ManageFrameLimit", "ManageFrameLimit.Help", ref config.ManageFrameLimit, helpSpacing);
            ImGui.TableNextColumn();
            changed |= DrawCellCheckboxWithHelp("ManageRadialBlur", "ManageRadialBlur.Help", ref config.ManageRadialBlur, helpSpacing);
        }

        return changed;
    }

    private bool DrawCellCheckboxWithHelp
    (
        string   labelKey,
        string   helpKey,
        ref bool value,
        float    helpSpacing
    )
    {
        var label = Text(labelKey);
        var changed = false;
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(label, ref value);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text(helpKey), referenceText: label);
        }

        return changed;
    }

    private static void DrawSectionDivider()
    {
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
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
        var size = DLSSController.FormatExpectedRenderSize(mode, config.CustomScalePercent, outputWidth, outputHeight);
        return size.Length > 0 ? $"{baseName} ({size})" : baseName;
    }

    private string GetModelPresetLabel(DLSSModelPreset preset) => Text($"Model.{preset}");

    private string GetReflexLabel(ReflexMode mode) => Text($"Reflex.{mode}");
}
