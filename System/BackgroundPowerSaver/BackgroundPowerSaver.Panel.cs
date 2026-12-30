using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class BackgroundPowerSaver
{
    public override bool DrawSettings()
    {
        RefreshNvidiaPowerStatus();

        var changed = false;
        var spacing = OmniTheme.Scale(12f);
        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();

        if (DrawNvidiaPowerWarning())
        {
            OmniControls.SectionDivider();
        }

        changed |= DrawModeRow(spacing, helpSpacing, helpSize);
        OmniControls.SectionDivider();
        changed |= DrawOptionsAndFrameRateRow(helpSpacing, helpSize);

        return changed;
    }

    private bool DrawNvidiaPowerWarning()
    {
        var key = nvidiaPowerWarning switch
        {
            NvidiaPowerWarningKind.PreferMaxPerformance => "NvidiaPreferMaxWarning",
            NvidiaPowerWarningKind.RestartRequired      => "NvidiaPowerRestartNotice",
            _                                           => null
        };
        if (key is null)
        {
            return false;
        }

        OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text(key));
        return true;
    }

    private bool DrawModeRow
    (
        float   spacing,
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var changed = false;

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Text("ModeSection"));

        changed |= DrawModeRadio(PowerSaveMode.Disable3DRender, "Mode.Disable3DRender", spacing, helpSpacing, helpSize);
        changed |= DrawModeRadio(PowerSaveMode.FrameLimitOnly, "Mode.FrameLimitOnly", spacing, helpSpacing, helpSize);

        return changed;
    }

    private bool DrawModeRadio
    (
        PowerSaveMode mode,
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
            if (OmniControls.RadioButton($"{label}##bgPowerSaverMode_{mode}", config.Mode == mode))
            {
                changed |= ApplyMode(mode);
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text($"{key}.Help"), referenceText: label);
        }

        return changed;
    }

    private bool DrawOptionsAndFrameRateRow
    (
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var changed = false;
        changed |= DrawToggleOptionsRow(helpSpacing, helpSize);
        changed |= DrawFrameRateSlidersRow(helpSpacing, helpSize);
        return changed;
    }

    private bool DrawToggleOptionsRow
    (
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var loadingLabel = Text("PauseDuringLoading");
        var clearEffectsLabel = Text("ClearExpiredEffectsOnResume");
        var noticeLabel = Text("ShowBlackScreenNotice");
        var dtrLabel = Text("ShowDtrBar");

        var loadingSize = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(loadingLabel), helpSize], helpSpacing);
        var clearEffectsSize = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(clearEffectsLabel), helpSize], helpSpacing);
        var noticeSize = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(noticeLabel), helpSize], helpSpacing);
        var dtrSize = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(dtrLabel), helpSize], helpSpacing);

        using var table = OmniControls.SettingsTable(
            "##bgPowerSaverToggles",
            [loadingSize, clearEffectsSize, noticeSize, dtrSize],
            ["##loading", "##clearEffects", "##notice", "##dtrBar"],
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            columnsPerRow: 4);
        if (!table)
        {
            return false;
        }

        var changed = false;
        var disable3DOnly = config.Mode != PowerSaveMode.Disable3DRender;
        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(loadingLabel, ref config.PauseDuringLoading);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("PauseDuringLoading.Help"), referenceText: loadingLabel);
        }

        ImGui.TableNextColumn();
        using (ImRaii.Disabled(disable3DOnly))
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(clearEffectsLabel, ref config.ClearExpiredEffectsOnResume);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("ClearExpiredEffectsOnResume.Help"), referenceText: clearEffectsLabel);
        }

        ImGui.TableNextColumn();
        using (ImRaii.Disabled(disable3DOnly))
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(noticeLabel, ref config.ShowBlackScreenNotice);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("ShowBlackScreenNotice.Help"), referenceText: noticeLabel);
        }

        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            if (OmniControls.Checkbox(dtrLabel, ref config.ShowDtrBar))
            {
                changed = true;
                SyncDtrEntry(force: true);
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("ShowDtrBar.Help"), referenceText: dtrLabel);
        }

        return changed;
    }

    private bool DrawFrameRateSlidersRow
    (
        float   helpSpacing,
        Vector2 helpSize
    )
    {
        var fgFPSLabel = Text("ForegroundTargetFPS");
        var fpsLabel = Text("TargetFPS");
        var delayLabel = Text("BackgroundDelay");
        var sliderWidth = OmniTheme.Scale(140f);
        var controlHeight = ImGui.GetFrameHeight();

        var fgFPSSize = OmniControls.MeasureGroup(
            [OmniTextMeasurements.Measure(fgFPSLabel), new Vector2(sliderWidth, controlHeight), helpSize],
            helpSpacing);
        var fpsSize = OmniControls.MeasureGroup(
            [OmniTextMeasurements.Measure(fpsLabel), new Vector2(sliderWidth, controlHeight), helpSize],
            helpSpacing);
        var delaySize = OmniControls.MeasureGroup(
            [OmniTextMeasurements.Measure(delayLabel), new Vector2(sliderWidth, controlHeight), helpSize],
            helpSpacing);

        using var table = OmniControls.SettingsTable(
            "##bgPowerSaverSliders",
            [fgFPSSize, fpsSize, delaySize],
            ["##foregroundTargetFPS", "##targetFPS", "##backgroundDelay"],
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            columnsPerRow: 3);
        if (!table)
        {
            return false;
        }

        var changed = false;
        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(fgFPSLabel);
            ImGui.SameLine(0f, helpSpacing);

            changed |= DrawForegroundTargetFPSSlider("##bgPowerSaverForegroundTargetFPS", sliderWidth);

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("ForegroundTargetFPS.Help"), referenceText: fgFPSLabel);
        }

        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(fpsLabel);
            ImGui.SameLine(0f, helpSpacing);

            var targetFPS = config.ResolveTargetFPS();
            if (OmniControls.SliderInt("##bgPowerSaverTargetFPS", ref targetFPS, MIN_TARGET_FPS, MAX_TARGET_FPS, "%d FPS", sliderWidth))
            {
                ApplyTargetFPS(targetFPS);
            }

            changed |= ImGui.IsItemDeactivatedAfterEdit();

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("TargetFPS.Help"), referenceText: fpsLabel);
        }

        ImGui.TableNextColumn();
        using (ImRaii.Group())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(delayLabel);
            ImGui.SameLine(0f, helpSpacing);

            changed |= DrawBackgroundDelaySlider("##bgPowerSaverBackgroundDelay", sliderWidth);

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("BackgroundDelay.Help"), referenceText: delayLabel);
        }

        return changed;
    }
}
