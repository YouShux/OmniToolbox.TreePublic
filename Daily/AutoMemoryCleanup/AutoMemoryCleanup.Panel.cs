using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoMemoryCleanup
{
    public override bool DrawSettings()
    {
        CollectCompletedCleanup();
        RefreshSnapshot(force: false);

        var changed = false;
        var spacing = OmniTheme.Scale(12f);
        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();

        DrawStatusSummary();
        DrawSectionDivider();
        changed |= DrawPresetBar(spacing, helpSpacing, helpSize);

        var policy = config.ResolvePolicy();
        if (!isElevated && (policy.Regions & SYSTEM_ALL_REGIONS) != 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusAdminNotice"));
        }

        if (config.Preset == CleanupPreset.Custom)
        {
            DrawSectionDivider();
            changed |= DrawCustomSettings(helpSpacing, helpSize);
        }

        return changed;
    }

    private void DrawStatusSummary()
    {
        var snapshot = latestSnapshot;
        var processText = string.Format(
            Text("StatusProcess"),
            FormatBytes(snapshot.ProcessWorkingSetBytes),
            FormatBytes(snapshot.ManagedHeapBytes));
        var adminText = isElevated ? Text("StatusAdminAvailable") : Text("StatusAdminUnavailable");
        var systemText = string.Format(
            Text("StatusSystem"),
            snapshot.SystemLoadPercent,
            FormatBytes(snapshot.UsedPhysicalBytes),
            FormatBytes(snapshot.TotalPhysicalBytes),
            adminText);

        var processSize = OmniTextMeasurements.Measure(processText);
        var systemSize = OmniTextMeasurements.Measure(systemText);
        using (var table = OmniControls.SettingsTable(
            "##autoMemStatusTable",
            [processSize, systemSize],
            ["##process", "##system"],
            columnsPerRow: 2,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            if (table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                OmniControls.TextWrapped(processText);
                ImGui.TableNextColumn();
                OmniControls.TextWrapped(systemText);
            }
        }

        if (IsBusy)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Accent, Text("StatusRunning"));
        }
        else if (!string.IsNullOrEmpty(lastError))
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Error, string.Format(Text("StatusError"), lastError));
        }
        else if (lastResult is { } result)
        {
            ImGui.Spacing();
            var text = OmniTheme.Tokens.Text;
            var subtleText = new Vector4(text.X, text.Y, text.Z, 0.78f);
            var timeText = result.CompletedAtUTC.ToLocalTime().ToString("HH:mm:ss");
            var elapsedText = OmniNumberFormatter.FormatMilliseconds(result.ElapsedMS, "0");
            string summary;
            if ((result.ExecutedRegions & SYSTEM_ALL_REGIONS) != 0)
            {
                summary = string.Format(
                    Text("StatusLastResult"),
                    timeText,
                    FormatBytes(result.ProcessWorkingSetFreedBytes),
                    FormatBytes(result.SystemPhysicalFreedBytes),
                    elapsedText);
            }
            else if ((result.ExecutedRegions & CleanupRegion.ProcessWorkingSet) != 0)
            {
                summary = string.Format(
                    Text("StatusLastResultProcess"),
                    timeText,
                    FormatBytes(result.ProcessWorkingSetFreedBytes),
                    FormatBytes(result.ManagedHeapFreedBytes),
                    elapsedText);
            }
            else
            {
                summary = string.Format(
                    Text("StatusLastResultGC"),
                    timeText,
                    FormatBytes(result.ManagedHeapFreedBytes),
                    elapsedText);
            }

            OmniControls.TextWrapped(subtleText, summary);
        }
    }

    private bool DrawPresetBar
    (
        float   spacing,
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var changed = false;

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Text("PresetSection"));

        changed |= DrawPresetRadio(CleanupPreset.SafeLight, "Preset.SafeLight", spacing, helpSpacing, helpSize);
        changed |= DrawPresetRadio(CleanupPreset.Balanced, "Preset.Balanced", spacing, helpSpacing, helpSize);
        changed |= DrawPresetRadio(CleanupPreset.SystemDeep, "Preset.SystemDeep", spacing, helpSpacing, helpSize);
        changed |= DrawPresetRadio(CleanupPreset.Custom, "Preset.Custom", spacing, helpSpacing, helpSize);

        var policy = config.ResolvePolicy();
        var cleanNowLabel = Text("CleanNow");
        OmniControls.SameLineOrWrap(OmniControls.CompactButtonSize(cleanNowLabel).X, spacing);
        using (ImRaii.Disabled(IsBusy || policy.Regions == CleanupRegion.None))
        {
            if (OmniControls.SmallButton(cleanNowLabel, false))
            {
                BeginCleanup(CleanupTrigger.Manual, policy.Regions);
            }
        }

        var notifyLabel = Text("NotifyOnCleanup");
        OmniControls.SameLineOrWrap(
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(notifyLabel), helpSize], helpSpacing).X,
            spacing);
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(notifyLabel, ref config.NotifyOnCleanup);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("NotifyOnCleanup.Help"), referenceText: notifyLabel);
        }

        return changed;
    }

    private bool DrawPresetRadio
    (
        CleanupPreset preset,
        string        key,
        float         spacing,
        float         helpSpacing,
        Vector2       helpSize
    )
    {
        var label = Text(key);
        var groupWidth = OmniControls.MeasureGroup(
            [OmniControls.MeasureCheckbox(label), helpSize],
            helpSpacing).X;
        OmniControls.SameLineOrWrap(groupWidth, spacing);

        var changed = false;
        using (ImRaii.Group())
        {
            if (OmniControls.RadioButton($"{label}##autoMemPreset_{preset}", config.Preset == preset))
            {
                config.Preset = preset;
                changed       = true;
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text($"{key}.Help"), referenceText: label);
        }

        return changed;
    }

    private bool DrawCustomSettings
    (
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var changed = false;

        OmniControls.SectionLabel(Text("TriggerSection"));
        ImGui.Spacing();
        changed |= DrawTriggerGrid(helpSpacing, helpSize);

        DrawSectionDivider();

        OmniControls.SectionLabel(Text("GuardSection"));
        ImGui.Spacing();
        changed |= DrawGuardGrid(helpSpacing, helpSize);

        DrawSectionDivider();

        OmniControls.SectionLabel(Text("RegionSection"));
        ImGui.Spacing();
        changed |= DrawRegionGrids(helpSpacing, helpSize);

        return changed;
    }

    private bool DrawTriggerGrid
    (
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var sliderWidth = OmniTheme.Scale(110f);
        var inputWidth = OmniTheme.Scale(110f);
        var controlHeight = ImGui.GetFrameHeight();

        var thresholdLabel = Text("CleanOnThreshold");
        var processLimitLabel = Text("CleanOnProcessLimit");
        var intervalLabel = Text("CleanOnInterval");
        var intervalUnit = Text("IntervalUnit");
        var cooldownLabel = Text("Cooldown");
        var cooldownFormat = OmniNumberFormatter.SecondsFormat("%d");

        var minCellWidth = MathF.Max(
            OmniControls.MeasureGroup(
                [OmniControls.MeasureCheckbox(thresholdLabel), new Vector2(sliderWidth, controlHeight), helpSize],
                helpSpacing).X,
            OmniControls.MeasureGroup(
                [OmniControls.MeasureCheckbox(processLimitLabel), new Vector2(inputWidth, controlHeight),
                    OmniTextMeasurements.Measure("MB"), helpSize],
                helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup(
                [OmniControls.MeasureCheckbox(intervalLabel), new Vector2(inputWidth, controlHeight),
                    OmniTextMeasurements.Measure(intervalUnit), helpSize],
                helpSpacing).X);
        minCellWidth = MathF.Max(
            minCellWidth,
            OmniControls.MeasureGroup(
                [OmniTextMeasurements.Measure(cooldownLabel), new Vector2(sliderWidth, controlHeight), helpSize],
                helpSpacing).X);

        var columns = OmniControls.ColumnsThatFit(2, minCellWidth);
        using var table = ImRaii.Table(
            "##autoMemTriggerTable",
            columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (!table)
        {
            return false;
        }

        for (var column = 0; column < columns; column++)
        {
            ImGui.TableSetupColumn($"##triggerCol{column}", ImGuiTableColumnFlags.WidthStretch, 1f);
        }

        var changed = false;

        ImGui.TableNextRow();

        // 项 1：系统内存占用阈值
        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(thresholdLabel, ref config.CleanOnThreshold);
            ImGui.SameLine(0f, helpSpacing);
            using (ImRaii.Disabled(!config.CleanOnThreshold))
            {
                var threshold = Math.Clamp(config.MemoryThresholdPercent, 50, 98);
                if (OmniControls.SliderInt("##autoMemThreshold", ref threshold, 50, 98, "%d%%", sliderWidth))
                {
                    config.MemoryThresholdPercent = Math.Clamp(threshold, 50, 98);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("CleanOnThreshold.Help"), referenceText: thresholdLabel);
        }

        // 项 2：游戏进程工作集上限
        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(processLimitLabel, ref config.CleanOnProcessLimit);
            ImGui.SameLine(0f, helpSpacing);
            using (ImRaii.Disabled(!config.CleanOnProcessLimit))
            {
                var limitMB = Math.Clamp(config.ProcessWorkingSetLimitMB, 512, 32768);
                if (OmniControls.InputInt("##autoMemProcessLimit", ref limitMB, inputWidth, step: 256, stepFast: 1024))
                {
                    config.ProcessWorkingSetLimitMB = Math.Clamp(limitMB, 512, 32768);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
                ImGui.SameLine(0f, helpSpacing);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("MB");
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("CleanOnProcessLimit.Help"), referenceText: processLimitLabel);
        }

        // 项 3：固定时间间隔
        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(intervalLabel, ref config.CleanOnInterval);
            ImGui.SameLine(0f, helpSpacing);
            using (ImRaii.Disabled(!config.CleanOnInterval))
            {
                var intervalMin = Math.Clamp(config.IntervalMinutes, 1, 1440);
                if (OmniControls.InputInt("##autoMemInterval", ref intervalMin, inputWidth, step: 5, stepFast: 30))
                {
                    config.IntervalMinutes = Math.Clamp(intervalMin, 1, 1440);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
                ImGui.SameLine(0f, helpSpacing);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(intervalUnit);
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("CleanOnInterval.Help"), referenceText: intervalLabel);
        }

        // 项 4：最短冷却
        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(cooldownLabel);
            ImGui.SameLine(0f, helpSpacing);
            var cooldown = Math.Clamp(config.CooldownSeconds, 30, 600);
            if (OmniControls.SliderInt("##autoMemCooldown", ref cooldown, 30, 600, cooldownFormat, sliderWidth))
            {
                config.CooldownSeconds = Math.Clamp(cooldown, 30, 600);
            }

            changed |= ImGui.IsItemDeactivatedAfterEdit();
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("Cooldown.Help"), referenceText: cooldownLabel);
        }

        // 项 5：切图触发
        ImGui.TableNextColumn();
        changed |= DrawInlineCheckboxWithHelp("CleanOnTerritoryChange", ref config.CleanOnTerritoryChange, helpSpacing);

        // 项 6：后台触发
        ImGui.TableNextColumn();
        changed |= DrawInlineCheckboxWithHelp("CleanOnBackground", ref config.CleanOnBackground, helpSpacing);

        return changed;
    }

    private bool DrawGuardGrid
    (
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var columns = MeasureAlignedToggleColumns(
            ["SkipInCombat", "SkipInDuty", "SkipInCutscene"],
            helpSpacing,
            helpSize);
        using var table = ImRaii.Table(
            "##autoMemGuardTable",
            columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (!table)
        {
            return false;
        }

        for (var column = 0; column < columns; column++)
        {
            ImGui.TableSetupColumn($"##guardCol{column}", ImGuiTableColumnFlags.WidthStretch, 1f);
        }

        var changed = false;
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        changed |= DrawInlineCheckboxWithHelp("SkipInCombat", ref config.SkipInCombat, helpSpacing);
        ImGui.TableNextColumn();
        changed |= DrawInlineCheckboxWithHelp("SkipInDuty", ref config.SkipInDuty, helpSpacing);
        ImGui.TableNextColumn();
        changed |= DrawInlineCheckboxWithHelp("SkipInCutscene", ref config.SkipInCutscene, helpSpacing);
        return changed;
    }

    private bool DrawRegionGrids
    (
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        ReadOnlySpan<string> allRegionKeys =
        [
            "Region.ManagedHeapGC",
            "Region.ProcessWorkingSet",
            "Region.StandbyPriority0List",
            "Region.SystemFileCache",
            "Region.RegistryCache",
            "Region.CombineMemoryLists",
            "Region.SystemWorkingSets"
        ];
        var columns = MeasureAlignedToggleColumns(allRegionKeys, helpSpacing, helpSize);
        var changed = false;

        using (var processTable = ImRaii.Table(
            "##autoMemProcessRegionTable",
            columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f)))
        {
            if (processTable)
            {
                for (var column = 0; column < columns; column++)
                {
                    ImGui.TableSetupColumn($"##procRegionCol{column}", ImGuiTableColumnFlags.WidthStretch, 1f);
                }

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawRegionCell(CleanupRegion.ManagedHeapGC, "Region.ManagedHeapGC", helpSpacing);
                ImGui.TableNextColumn();
                changed |= DrawRegionCell(CleanupRegion.ProcessWorkingSet, "Region.ProcessWorkingSet", helpSpacing);
            }
        }

        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(4f)));
        OmniControls.SectionLabel(Text("RegionSystemSection"));
        ImGui.Spacing();

        using (ImRaii.Disabled(!isElevated))
        using (var systemTable = ImRaii.Table(
            "##autoMemSystemRegionTable",
            columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f)))
        {
            if (systemTable)
            {
                for (var column = 0; column < columns; column++)
                {
                    ImGui.TableSetupColumn($"##sysRegionCol{column}", ImGuiTableColumnFlags.WidthStretch, 1f);
                }

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawRegionCell(CleanupRegion.StandbyPriority0List, "Region.StandbyPriority0List", helpSpacing);
                ImGui.TableNextColumn();
                changed |= DrawRegionCell(CleanupRegion.SystemFileCache, "Region.SystemFileCache", helpSpacing);
                ImGui.TableNextColumn();
                changed |= DrawRegionCell(CleanupRegion.RegistryCache, "Region.RegistryCache", helpSpacing);
                ImGui.TableNextColumn();
                changed |= DrawRegionCell(CleanupRegion.CombineMemoryLists, "Region.CombineMemoryLists", helpSpacing);
                ImGui.TableNextColumn();
                changed |= DrawRegionCell(CleanupRegion.SystemWorkingSets, "Region.SystemWorkingSets", helpSpacing);
            }
        }

        return changed;
    }

    private int MeasureAlignedToggleColumns
    (
        ReadOnlySpan<string> keys,
        float                helpSpacing,
        Vector2              helpSize
    )
    {
        var minWidth = 0f;
        foreach (var key in keys)
        {
            var width = OmniControls.MeasureGroup(
                [OmniControls.MeasureCheckbox(Text(key)), helpSize],
                helpSpacing).X;
            minWidth = MathF.Max(minWidth, width);
        }

        return OmniControls.ColumnsThatFit(4, minWidth);
    }

    private bool DrawInlineCheckboxWithHelp
    (
        string   key,
        ref bool value,
        float    helpSpacing
    )
    {
        var label = Text(key);
        var changed = false;
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(label, ref value);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text($"{key}.Help"), referenceText: label);
        }

        return changed;
    }

    private bool DrawRegionCell
    (
        CleanupRegion region,
        string        key,
        float         helpSpacing
    )
    {
        var label = Text(key);
        var enabled = (config.CustomRegions & region) != 0;
        var changed = false;
        using (ImRaii.Group())
        {
            if (OmniControls.Checkbox(label, ref enabled))
            {
                config.CustomRegions = enabled
                    ? config.CustomRegions | region
                    : config.CustomRegions & ~region;
                changed = true;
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
}
