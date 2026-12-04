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
        DLSSModelPreset.K,
        DLSSModelPreset.J,
        DLSSModelPreset.M,
        DLSSModelPreset.L,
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

        var changed = false;
        var rebuild = false;
        var spacing = OmniTheme.Scale(12f);
        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();

        DrawStatusSummary();
        DrawSectionDivider();
        changed |= DrawPresetAndActionBar(spacing, helpSpacing, helpSize, ref rebuild);

        if (config.Preset == OptimizationPreset.Custom)
        {
            DrawSectionDivider();
            changed |= DrawCustomSettings(helpSpacing, helpSize, ref rebuild);
        }

        if (changed)
        {
            NotifySettingsChanged(rebuild);
        }

        return changed;
    }

    private void DrawStatusSummary()
    {
        var textColor = OmniTheme.Tokens.Text;
        var subtleText = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.78f);

        if (conflictingPlugin is not null)
        {
            OmniControls.TextWrapped(OmniTheme.Tokens.Error, string.Format(Text("StatusConflict"), conflictingPlugin));
            ImGui.Spacing();
        }

        string hardwareText;
        var hardwareColor = textColor;
        if (hardwareInfo is { } hw)
        {
            var dlssVerText = hw.DLSSFileVersion.Length > 0 ? $"DLSS {hw.DLSSFileVersion}" : Text("StatusNoDLSSFile");
            hardwareText = string.Format(
                Text("StatusHardware"),
                hw.GPUName.Length > 0 ? hw.GPUName : "?",
                dlssVerText);
        }
        else
        {
            hardwareText  = Text("StatusHardwareDetecting");
            hardwareColor = subtleText;
        }

        if (!IsEnabled || dlssController is null || pacingController is null)
        {
            OmniControls.TextWrapped(hardwareColor, hardwareText);
            if (hardwareInfo is { IsNvidiaRTX: false })
            {
                ImGui.Spacing();
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusNonRTX"));
            }

            return;
        }

        var dlssStatus = dlssController.Status;
        string dlssText;
        Vector4 dlssColor;
        if (!dlssStatus.HooksReady)
        {
            dlssText  = Text("StatusHooksFailed");
            dlssColor = OmniTheme.Tokens.Error;
        }
        else if (dlssStatus.OutputHeight != 0U)
        {
            var scalePct = 100.0 * dlssStatus.RenderHeight / dlssStatus.OutputHeight;
            var stability = dlssStatus.Stable ? Text("StatusDLSSStable") : Text("StatusDLSSVarying");
            dlssText = string.Format(
                Text("StatusDLSSActive"),
                dlssStatus.RenderWidth,
                dlssStatus.RenderHeight,
                dlssStatus.OutputWidth,
                dlssStatus.OutputHeight,
                scalePct,
                stability);
            dlssColor = dlssStatus.Stable ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Warning;
        }
        else
        {
            dlssText  = Text("StatusDLSSWaiting");
            dlssColor = subtleText;
        }

        using (var table = OmniControls.SettingsTable(
            "##frameOptStatusTable",
            [OmniTextMeasurements.Measure(hardwareText), OmniTextMeasurements.Measure(dlssText)],
            ["##hardware", "##dlss"],
            columnsPerRow: 2,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            if (table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                OmniControls.TextWrapped(hardwareColor, hardwareText);
                ImGui.TableNextColumn();
                OmniControls.TextWrapped(dlssColor, dlssText);
            }
        }

        if (hardwareInfo is { IsNvidiaRTX: false })
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusNonRTX"));
        }

        var profile = config.ResolveProfile();
        var shownFPS = renderedFPS * pacingController.FrameMultiplier;
        var capShown = pacingController.GetCurrentCap().Shown;
        var capText = capShown > 0f
            ? string.Format(Text(profile.FrameCapAuto ? "StatusCapAuto" : "StatusCapManual"), capShown)
            : Text("StatusCapOff");
        var refreshText = pacingController.RefreshLockActive
            ? string.Format(Text("StatusRefreshLockOn"), pacingController.RefreshHz)
            : pacingController.VRRForGame == true
                ? string.Format(Text("StatusGSync"), pacingController.RefreshHz)
                : string.Format(Text("StatusFixedRefresh"), pacingController.RefreshHz);

        ImGui.Spacing();
        OmniControls.TextWrapped(
            subtleText,
            string.Format(
                Text("StatusPacing"),
                shownFPS,
                GetReflexLabel(profile.Reflex),
                capText,
                refreshText));
    }

    private bool DrawPresetAndActionBar
    (
        float    spacing,
        float    helpSpacing,
        Vector2  helpSize,
        ref bool rebuild
    )
    {
        var changed = false;

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Text("PresetSection"));

        changed |= DrawPresetRadio(OptimizationPreset.UltraQuality, "Preset.UltraQuality", spacing, helpSpacing, helpSize, ref rebuild);
        changed |= DrawPresetRadio(OptimizationPreset.Quality, "Preset.Quality", spacing, helpSpacing, helpSize, ref rebuild);
        changed |= DrawPresetRadio(OptimizationPreset.Balanced, "Preset.Balanced", spacing, helpSpacing, helpSize, ref rebuild);
        changed |= DrawPresetRadio(OptimizationPreset.Performance, "Preset.Performance", spacing, helpSpacing, helpSize, ref rebuild);
        changed |= DrawPresetRadio(OptimizationPreset.UltraPerformance, "Preset.UltraPerformance", spacing, helpSpacing, helpSize, ref rebuild);
        changed |= DrawPresetRadio(OptimizationPreset.SmoothnessOnly, "Preset.SmoothnessOnly", spacing, helpSpacing, helpSize, ref rebuild);
        changed |= DrawPresetRadio(OptimizationPreset.Custom, "Preset.Custom", spacing, helpSpacing, helpSize, ref rebuild);

        var canControl = IsEnabled && dlssController is not null && conflictingPlugin is null;

        DrawInlineActionButton(
            "ActionReapply",
            canControl,
            spacing,
            helpSpacing,
            helpSize,
            () => dlssController?.OnSettingsChanged(rebuild: true));

        DrawInlineActionButton(
            "ActionResetHistory",
            canControl && (dlssController?.CanResetHistory ?? false),
            spacing,
            helpSpacing,
            helpSize,
            () => dlssController?.RequestHistoryReset());

        DrawInlineActionButton(
            "ActionRestoreGameSettings",
            gameSettings.HasSavedBackups,
            spacing,
            helpSpacing,
            helpSize,
            RestoreGameSettings);

        return changed;
    }

    private bool DrawPresetRadio
    (
        OptimizationPreset preset,
        string             key,
        float              spacing,
        float              helpSpacing,
        Vector2            helpSize,
        ref bool           rebuild
    )
    {
        var label = Text(key);
        OmniControls.SameLineOrWrap(
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(label), helpSize], helpSpacing).X,
            spacing);

        var changed = false;
        using (ImRaii.Group())
        {
            if (OmniControls.RadioButton($"{label}##frameOptPreset_{preset}", config.Preset == preset))
            {
                config.Preset = preset;
                changed       = true;
                rebuild       = true;
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text($"{key}.Help"), referenceText: label);
        }

        return changed;
    }

    private void DrawInlineActionButton
    (
        string  key,
        bool    enabled,
        float   spacing,
        float   helpSpacing,
        Vector2 helpSize,
        Action  onClick
    )
    {
        var label = Text(key);
        OmniControls.SameLineOrWrap(
            OmniControls.MeasureGroup([OmniControls.CompactButtonSize(label), helpSize], helpSpacing).X,
            spacing);
        using (ImRaii.Group())
        {
            using (ImRaii.Disabled(!enabled))
            {
                if (OmniControls.SmallButton(label, false))
                {
                    onClick();
                }
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text($"{key}.Help"), referenceText: label);
        }
    }

    private bool DrawCustomSettings
    (
        float    helpSpacing,
        Vector2  helpSize,
        ref bool rebuild
    )
    {
        var changed = false;

        OmniControls.SectionLabel(Text("SectionDLSS"));
        ImGui.Spacing();
        changed |= DrawDLSSGrid(helpSpacing, helpSize, ref rebuild);

        DrawSectionDivider();

        OmniControls.SectionLabel(Text("SectionPacing"));
        ImGui.Spacing();
        changed |= DrawPacingGrid(helpSpacing, helpSize);

        DrawSectionDivider();

        OmniControls.SectionLabel(Text("SectionGameSettings"));
        ImGui.Spacing();
        changed |= DrawGameSettingsGrid(helpSpacing, helpSize);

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

        // 项 1：分辨率档位
        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(modeLabel);
            ImGui.SameLine(0f, helpSpacing);
            var preview = FormatDLSSModeLabel(config.Mode, dlssStatus.OutputWidth, dlssStatus.OutputHeight);
            using (var combo = OmniControls.Combo("##frameOptDLSSMode", preview, comboWidth))
            {
                if (combo)
                {
                    foreach (var mode in AllDLSSModes)
                    {
                        var itemLabel = FormatDLSSModeLabel(mode, dlssStatus.OutputWidth, dlssStatus.OutputHeight);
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
            OmniControls.HelpIcon(Text("DLSSMode.Help"), referenceText: modeLabel);
        }

        // 项 2：DLSS 模型预设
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

        // 项 3：CAS 锐化
        ImGui.TableNextColumn();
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

            changed |= ImGui.IsItemDeactivatedAfterEdit();
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("Sharpness.Help"), referenceText: sharpLabel);
        }

        // 项 4：锁定当前分辨率
        ImGui.TableNextColumn();
        changed |= DrawCellCheckboxWithHelp("LockResolution", ref config.LockResolution, helpSpacing, ref rebuild, triggerRebuild: true);

        // 可选项 5：自定义渲染比例（仅 Custom 模式显示）
        if (config.Mode == DLSSResolutionMode.Custom)
        {
            ImGui.TableNextColumn();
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
        }

        return changed;
    }

    private bool DrawPacingGrid
    (
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var smallComboWidth = OmniTheme.Scale(140f);
        var capWidth = OmniTheme.Scale(110f);
        var controlHeight = ImGui.GetFrameHeight();

        var reflexLabel = Text("ReflexMode");
        var capAutoLabel = Text("FrameCapAuto");
        var capManualLabel = Text("FrameCapManual");

        var minCellWidth = MathF.Max(
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(reflexLabel), new Vector2(smallComboWidth, controlHeight), helpSize], helpSpacing).X,
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(capAutoLabel), helpSize], helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(capManualLabel), new Vector2(capWidth, controlHeight), helpSize], helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(Text("RefreshLock")), helpSize], helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(Text("FixRefreshRate")), helpSize], helpSpacing).X);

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
        var dummyRebuild = false;

        ImGui.TableNextRow();

        // 项 1：NVIDIA Reflex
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

        // 项 2：自动计算帧率上限
        ImGui.TableNextColumn();
        changed |= DrawCellCheckboxWithHelp("FrameCapAuto", ref config.FrameCapAuto, helpSpacing, ref dummyRebuild, triggerRebuild: false);

        // 项 3：无边框刷新率锁
        ImGui.TableNextColumn();
        changed |= DrawCellCheckboxWithHelp("RefreshLock", ref config.RefreshLock, helpSpacing, ref dummyRebuild, triggerRebuild: false);

        // 项 4：修正多屏刷新率
        ImGui.TableNextColumn();
        changed |= DrawCellCheckboxWithHelp("FixRefreshRate", ref config.FixRefreshRate, helpSpacing, ref dummyRebuild, triggerRebuild: false);

        // 可选项 5：手动帧率上限（仅关闭自动帧率上限时显示）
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
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        ReadOnlySpan<string> keys =
        [
            "AutoGameSettings",
            "ManageUpscaling",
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
        var dummyRebuild = false;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        changed |= DrawCellCheckboxWithHelp("AutoGameSettings", ref config.AutoGameSettings, helpSpacing, ref dummyRebuild, triggerRebuild: false);

        using (ImRaii.Disabled(!config.AutoGameSettings))
        {
            ImGui.TableNextColumn();
            changed |= DrawCellCheckboxWithHelp("ManageUpscaling", ref config.ManageUpscaling, helpSpacing, ref dummyRebuild, triggerRebuild: false);
            ImGui.TableNextColumn();
            changed |= DrawCellCheckboxWithHelp("ManageFrameLimit", ref config.ManageFrameLimit, helpSpacing, ref dummyRebuild, triggerRebuild: false);
            ImGui.TableNextColumn();
            changed |= DrawCellCheckboxWithHelp("ManageRadialBlur", ref config.ManageRadialBlur, helpSpacing, ref dummyRebuild, triggerRebuild: false);
        }

        return changed;
    }

    private bool DrawCellCheckboxWithHelp
    (
        string   key,
        ref bool value,
        float    helpSpacing,
        ref bool rebuild,
        bool     triggerRebuild
    )
    {
        var label = Text(key);
        var changed = false;
        using (ImRaii.Group())
        {
            if (OmniControls.Checkbox(label, ref value))
            {
                changed = true;
                if (triggerRebuild)
                {
                    rebuild = true;
                }
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text($"{key}.Help"), referenceText: label);
        }

        return changed;
    }

    private static void DrawSectionDivider()
    {
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
    }

    private string FormatDLSSModeLabel
    (
        DLSSResolutionMode mode,
        uint               outputWidth,
        uint               outputHeight
    )
    {
        var baseName = Text($"Mode.{mode}");
        var size = DLSSController.FormatExpectedRenderSize(mode, config.CustomScalePercent, outputWidth, outputHeight);
        return size.Length > 0 ? $"{baseName} ({size})" : baseName;
    }

    private string GetModelPresetLabel(DLSSModelPreset preset) => Text($"Model.{preset}");

    private string GetReflexLabel(ReflexMode mode) => Text($"Reflex.{mode}");
}
