using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class CursorHighlight
{
    public override bool DrawSettings()
    {
        lastSettingsFrame = ImGui.GetFrameCount();

        var changed = false;
        var labelGap = OmniTheme.Scale(6f);
        var buttonGap = OmniTheme.Scale(6f);
        var helpGap = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();

        changed |= DrawPresetRow(labelGap, buttonGap);
        changed |= DrawSettingsGrid(labelGap, helpGap, helpSize);

        if (changed)
        {
            config.Normalize();
        }

        return changed;
    }

    private bool DrawPresetRow
    (
        float labelGap,
        float buttonGap
    )
    {
        var changed = false;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Text("Presets"));

        for (var index = 0; index < Presets.Length; index++)
        {
            var preset = Presets[index];
            var label = Text(preset.LocalizationKey);
            var size = OmniControls.CompactButtonSize(label);
            OmniControls.SameLineOrWrap(size.X, index == 0 ? labelGap : buttonGap);

            if (!OmniControls.SmallButton($"{label}##chPreset_{preset.Preset}", config.MatchesPreset(preset), size))
            {
                continue;
            }

            TriggerEditPreview();
            if (config.ApplyPreset(preset))
            {
                ResetRevealState();
                changed = true;
            }
        }

        return changed;
    }

    private bool DrawSettingsGrid
    (
        float   labelGap,
        float   helpGap,
        Vector2 helpSize
    )
    {
        var changed = false;
        var controlHeight = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var sliderMinWidth = OmniTheme.Scale(116f);
        var sliderMaxWidth = OmniTheme.Scale(148f);
        var swatchSize = new Vector2(MathF.Max(OmniTheme.CheckboxSize(), ImGui.GetFrameHeight()), controlHeight);

        var styleLabel = Text("Style");
        var colorLabel = Text("Color");
        var sizeLabel = Text("Size");
        var isGlow = config.Style == HighlightStyle.Glow;
        var glowSoftnessLabel = Text("GlowSoftness");
        var thicknessLabel = Text("Thickness");
        var fourthMetricLabel = isGlow ? glowSoftnessLabel : thicknessLabel;
        var fourthMetricLabelWidth = MathF.Max(
            OmniTextMeasurements.Measure(glowSoftnessLabel).X,
            OmniTextMeasurements.Measure(thicknessLabel).X);
        var outlineLabel = Text("ShowOutline");
        var centerDotLabel = Text("ShowCenterDot");
        var fullCrosshairLabel = Text("FullScreenCrosshair");
        var cameraDragLabel = Text("CameraDrag");
        var onlyCombatLabel = Text("OnlyInCombat");
        var onlyDutyLabel = Text("OnlyInDuty");
        var hideUILabel = Text("HideWhenUIHidden");
        var shakeLabel = Text("ShakeToReveal");

        var styleComboWidth = MeasureMaxStyleComboWidth();
        var cameraComboWidth = MeasureMaxCameraDragComboWidth();

        using var cellPadding = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(OmniTheme.Scale(8f), OmniTheme.Scale(4f)));
        using var table = OmniControls.SettingsTable(
            "##cursorHighlightSettingsGrid",
            [
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(styleLabel), new(styleComboWidth, controlHeight)], labelGap),
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(colorLabel), swatchSize], labelGap),
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(sizeLabel), new(sliderMinWidth, controlHeight)], labelGap),
                OmniControls.MeasureGroup([new(fourthMetricLabelWidth, controlHeight), new(sliderMinWidth, controlHeight)], labelGap),
                OmniControls.MeasureCheckbox(outlineLabel),
                OmniControls.MeasureCheckbox(centerDotLabel),
                OmniControls.MeasureCheckbox(fullCrosshairLabel),
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(cameraDragLabel), new(cameraComboWidth, controlHeight), helpSize], labelGap),
                OmniControls.MeasureCheckbox(onlyCombatLabel),
                OmniControls.MeasureCheckbox(onlyDutyLabel),
                OmniControls.MeasureCheckbox(hideUILabel),
                OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(shakeLabel), helpSize], helpGap)
            ],
            [
                "##chColStyle", "##chColColor", "##chColSize", "##chColMetric"
            ],
            columnsPerRow: 4,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
        if (!table)
        {
            return false;
        }

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(styleLabel);
        ImGui.SameLine(0f, labelGap);
        var currentStyleName = GetStyleName(config.Style);
        using (var combo = OmniControls.Combo(
                   "##chStyleCombo",
                   currentStyleName,
                   MathF.Min(styleComboWidth, MathF.Max(1f, ImGui.GetContentRegionAvail().X))))
        {
            if (combo)
            {
                foreach (var style in SupportedStyles)
                {
                    if (!ImGui.Selectable(GetStyleName(style), config.Style == style) || config.Style == style)
                    {
                        continue;
                    }

                    config.Style = style;
                    TriggerEditPreview();
                    changed = true;
                }
            }
        }

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(colorLabel);
        ImGui.SameLine(0f, labelGap);
        var color = config.Color;
        if (OmniControls.ColorEdit("##chColor", ref color))
        {
            config.Color = color;
            TriggerEditPreview();
        }

        if (ImGui.IsItemActive())
        {
            TriggerEditPreview();
        }

        changed |= ImGui.IsItemDeactivatedAfterEdit();

        ImGui.TableNextColumn();
        using (ImRaii.Disabled(config.Style == HighlightStyle.Crosshair && config.FullScreenCrosshair))
        {
            changed |= DrawCellSlider(sizeLabel, "##chSize", ref config.Radius, 4f, 96f, "%.0f px", labelGap, sliderMaxWidth);
        }

        ImGui.TableNextColumn();
        if (isGlow)
        {
            var softnessPercent = config.GlowSoftness * 100f;
            var originalSoftness = softnessPercent;
            if (DrawCellSlider(fourthMetricLabel, "##chGlowSoftness", ref softnessPercent, 20f, 100f, "%.0f%%", labelGap, sliderMaxWidth))
            {
                changed = true;
            }

            if (!softnessPercent.Equals(originalSoftness))
            {
                config.GlowSoftness = Math.Clamp(softnessPercent / 100f, 0.20f, 1.00f);
            }
        }
        else
        {
            using (ImRaii.Disabled(config.Style == HighlightStyle.Dot))
            {
                changed |= DrawCellSlider(fourthMetricLabel, "##chThickness", ref config.Thickness, 1f, 8f, "%.1f px", labelGap, sliderMaxWidth);
            }
        }

        ImGui.TableNextColumn();
        using (ImRaii.Disabled(isGlow))
        {
            if (OmniControls.Checkbox($"{outlineLabel}##chOutline", ref config.ShowOutline))
            {
                TriggerEditPreview();
                changed = true;
            }
        }

        ImGui.TableNextColumn();
        using (ImRaii.Disabled(config.Style == HighlightStyle.Dot))
        {
            if (OmniControls.Checkbox($"{centerDotLabel}##chCenterDot", ref config.ShowCenterDot))
            {
                TriggerEditPreview();
                changed = true;
            }
        }

        ImGui.TableNextColumn();
        using (ImRaii.Disabled(config.Style != HighlightStyle.Crosshair))
        {
            if (OmniControls.Checkbox($"{fullCrosshairLabel}##chFullCrosshair", ref config.FullScreenCrosshair))
            {
                TriggerEditPreview();
                changed = true;
            }
        }

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(cameraDragLabel);
        ImGui.SameLine(0f, labelGap);
        var currentCameraName = GetCameraDragName(config.CameraDragBehavior);
        using (var combo = OmniControls.Combo(
                   "##chCameraDragCombo",
                   currentCameraName,
                   MathF.Min(cameraComboWidth, MathF.Max(1f, ImGui.GetContentRegionAvail().X - helpSize.X - helpGap))))
        {
            if (combo)
            {
                foreach (var mode in SupportedCameraDragModes)
                {
                    if (!ImGui.Selectable(GetCameraDragName(mode), config.CameraDragBehavior == mode) ||
                        config.CameraDragBehavior == mode)
                    {
                        continue;
                    }

                    config.CameraDragBehavior = mode;
                    changed                   = true;
                }
            }
        }

        ImGui.SameLine(0f, helpGap);
        OmniControls.HelpIcon(Text("CameraDrag.Help"), referenceText: currentCameraName);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{onlyCombatLabel}##chOnlyCombat", ref config.OnlyInCombat);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{onlyDutyLabel}##chOnlyDuty", ref config.OnlyInDuty);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{hideUILabel}##chHideUI", ref config.HideWhenUIHidden);

        ImGui.TableNextColumn();
        if (OmniControls.Checkbox($"{shakeLabel}##chShakeToReveal", ref config.ShakeToReveal))
        {
            ResetRevealState();
            changed = true;
        }

        ImGui.SameLine(0f, helpGap);
        OmniControls.HelpIcon(Text("ShakeToReveal.Help"), referenceText: shakeLabel);

        return changed;
    }

    private bool DrawCellSlider
    (
        string    label,
        string    id,
        ref float value,
        float     min,
        float     max,
        string    format,
        float     labelGap,
        float     maxWidth
    )
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.SameLine(0f, labelGap);
        var width = MathF.Min(maxWidth, MathF.Max(1f, ImGui.GetContentRegionAvail().X));
        if (OmniControls.SliderFloat(id, ref value, min, max, format, width) || ImGui.IsItemActive())
        {
            TriggerEditPreview();
        }

        return ImGui.IsItemDeactivatedAfterEdit();
    }

    private float MeasureMaxStyleComboWidth()
    {
        var width = OmniTheme.Scale(96f);
        foreach (var style in SupportedStyles)
        {
            width = MathF.Max(width, OmniControls.MeasureCombo(GetStyleName(style)).X);
        }

        return width;
    }

    private float MeasureMaxCameraDragComboWidth()
    {
        var width = OmniTheme.Scale(108f);
        foreach (var mode in SupportedCameraDragModes)
        {
            width = MathF.Max(width, OmniControls.MeasureCombo(GetCameraDragName(mode)).X);
        }

        return width;
    }

    private string GetStyleName(HighlightStyle style) => Text(style switch
    {
        HighlightStyle.Ring      => "Style.Ring",
        HighlightStyle.Reticle   => "Style.Reticle",
        HighlightStyle.Crosshair => "Style.Crosshair",
        HighlightStyle.Dot       => "Style.Dot",
        _                        => "Style.Glow"
    });

    private string GetCameraDragName(CameraDragMode mode) => Text(mode switch
    {
        CameraDragMode.AnchorDot => "CameraDrag.AnchorDot",
        CameraDragMode.Keep      => "CameraDrag.Keep",
        _                        => "CameraDrag.Hide"
    });
}
