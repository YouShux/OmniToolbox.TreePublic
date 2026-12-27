using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class LightingAdjustment
{
    private static class Panel
    {
        public static bool Draw(LightingAdjustment module, Settings config)
        {
            var changed = false;
            var labelGap = OmniTheme.Scale(6f);
            var buttonGap = OmniTheme.Scale(6f);
            var helpGap = OmniTheme.Scale(4f);
            var helpSize = OmniControls.HelpIconSize();

            if (module.IsEnabled && module.replacer is { } activeReplacer)
            {
                DrawAlerts(module, activeReplacer);
            }

            changed |= DrawPresetRow(module, config, labelGap, buttonGap, helpGap, helpSize);
            changed |= DrawSettingsGrid(module, config, labelGap, helpGap, helpSize);

            if (changed)
            {
                config.Normalize();
                module.PushParams();
            }

            return changed;
        }

        private static void DrawAlerts(LightingAdjustment module, LightingShaderReplacer replacer)
        {
            var drew = false;
            if (replacer.HookState == ReplacerHookState.Retrying)
            {
                OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text(module, "Status.HookRetrying"));
                drew = true;
            }
            else
            {
                if (IsUnavailable(replacer.GlareState))
                {
                    OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text(module, "Status.GlareUnavailable"));
                    drew = true;
                }

                if (IsUnavailable(replacer.ToneMapState))
                {
                    OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text(module, "Status.ToneMapUnavailable"));
                    drew = true;
                }
            }

            if (drew)
                ImGui.Spacing();
        }

        private static bool IsUnavailable(PassState state) =>
            state is PassState.ShaderChanged or PassState.Missing or PassState.Failed;

        private static bool DrawPresetRow
        (
            LightingAdjustment module,
            Settings           config,
            float              labelGap,
            float              buttonGap,
            float              helpGap,
            Vector2            helpSize
        )
        {
            var changed = false;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Text(module, "Presets"));

            for (var index = 0; index < Presets.Length; index++)
            {
                var preset = Presets[index];
                var label = Text(module, preset.Key);
                var size = OmniControls.CompactButtonSize(label);
                OmniControls.SameLineOrWrap(size.X, index == 0 ? labelGap : buttonGap);

                if (!OmniControls.SmallButton($"{label}##laPreset_{preset.Key}", config.MatchesPreset(preset), size))
                    continue;

                if (!config.MatchesPreset(preset))
                {
                    config.ApplyPreset(preset);
                    changed = true;
                }
            }

            if (module.replacer is { } compareReplacer)
            {
                var holdLabel = Text(module, "HoldOriginal");
                var holdSize = OmniControls.CompactButtonSize(holdLabel);
                OmniControls.SameLineOrWrap(holdSize.X + helpGap + helpSize.X, buttonGap);
                OmniControls.SmallButton($"{holdLabel}##laHoldOriginal", compareReplacer.Bypass, holdSize);
                var holdBypass = ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left);
                compareReplacer.Bypass = holdBypass;
                if (holdBypass)
                    module.EnsureUpdateSubscribed();
                ImGui.SameLine(0f, helpGap);
                OmniControls.HelpIcon(Text(module, "HoldOriginal.Help"), referenceText: holdLabel);
            }

            return changed;
        }

        private static bool DrawSettingsGrid
        (
            LightingAdjustment module,
            Settings           config,
            float              labelGap,
            float              helpGap,
            Vector2            helpSize
        )
        {
            var changed = false;
            var controlHeight = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
            var sliderMinWidth = OmniTheme.Scale(108f);
            var sliderMaxWidth = OmniTheme.Scale(156f);

            var glareIntensityLabel = Text(module, "GlareIntensity");
            var glareThresholdLabel = Text(module, "GlareThreshold");
            var exposureLabel = Text(module, "Exposure");
            var suppressionLabel = Text(module, "HighlightSuppression");

            using var cellPadding = ImRaii.PushStyle(
                ImGuiStyleVar.CellPadding,
                new Vector2(OmniTheme.Scale(8f), OmniTheme.Scale(4f)));
            using var table = OmniControls.SettingsTable(
                "##lightingAdjustmentSettingsGrid",
                [
                    OmniControls.MeasureGroup([OmniTextMeasurements.Measure(glareIntensityLabel), new(sliderMinWidth, controlHeight), helpSize], labelGap),
                    OmniControls.MeasureGroup([OmniTextMeasurements.Measure(glareThresholdLabel), new(sliderMinWidth, controlHeight), helpSize], labelGap),
                    OmniControls.MeasureGroup([OmniTextMeasurements.Measure(exposureLabel), new(sliderMinWidth, controlHeight), helpSize], labelGap),
                    OmniControls.MeasureGroup([OmniTextMeasurements.Measure(suppressionLabel), new(sliderMinWidth, controlHeight), helpSize], labelGap)
                ],
                ["##laColGlare", "##laColThreshold", "##laColExposure", "##laColHighlight"],
                columnsPerRow: 4,
                flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
            if (!table)
                return false;

            ImGui.TableNextColumn();
            var glarePercent = config.GlareIntensity * 100f;
            if (DrawCellSlider(
                    glareIntensityLabel,
                    "##laGlareIntensity",
                    ref glarePercent,
                    0f,
                    150f,
                    "%.0f%%",
                    Text(module, "GlareIntensity.Help"),
                    labelGap,
                    helpGap,
                    helpSize,
                    sliderMaxWidth,
                    out var glareCommitted))
            {
                config.GlareIntensity = Math.Clamp(glarePercent / 100f, 0f, 1.5f);
                module.PushParams();
            }

            changed |= glareCommitted;

            ImGui.TableNextColumn();
            if (DrawCellSlider(
                    glareThresholdLabel,
                    "##laGlareThreshold",
                    ref config.GlareThreshold,
                    0.5f,
                    4.0f,
                    "%.2fx",
                    Text(module, "GlareThreshold.Help"),
                    labelGap,
                    helpGap,
                    helpSize,
                    sliderMaxWidth,
                    out var thresholdCommitted))
            {
                module.PushParams();
            }

            changed |= thresholdCommitted;

            ImGui.TableNextColumn();
            if (DrawCellSlider(
                    exposureLabel,
                    "##laExposure",
                    ref config.ExposureEv,
                    -2.0f,
                    1.0f,
                    "%+.2f EV",
                    Text(module, "Exposure.Help"),
                    labelGap,
                    helpGap,
                    helpSize,
                    sliderMaxWidth,
                    out var exposureCommitted))
            {
                module.PushParams();
            }

            changed |= exposureCommitted;

            ImGui.TableNextColumn();
            var suppressionPercent = config.HighlightSuppression * 100f;
            if (DrawCellSlider(
                    suppressionLabel,
                    "##laHighlightSuppression",
                    ref suppressionPercent,
                    0f,
                    100f,
                    "%.0f%%",
                    Text(module, "HighlightSuppression.Help"),
                    labelGap,
                    helpGap,
                    helpSize,
                    sliderMaxWidth,
                    out var suppressionCommitted))
            {
                config.HighlightSuppression = Math.Clamp(suppressionPercent / 100f, 0f, 1.0f);
                module.PushParams();
            }

            changed |= suppressionCommitted;
            return changed;
        }

        private static bool DrawCellSlider
        (
            string    label,
            string    id,
            ref float value,
            float     min,
            float     max,
            string    format,
            string    help,
            float     labelGap,
            float     helpGap,
            Vector2   helpSize,
            float     maxWidth,
            out bool  committed
        )
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(label);
            ImGui.SameLine(0f, labelGap);
            var available = ImGui.GetContentRegionAvail().X - helpSize.X - helpGap;
            var width = MathF.Min(maxWidth, MathF.Max(OmniTheme.Scale(60f), available));
            var liveChanged = OmniControls.SliderFloat(id, ref value, min, max, format, width);
            committed = ImGui.IsItemDeactivatedAfterEdit();
            ImGui.SameLine(0f, helpGap);
            OmniControls.HelpIcon(help, referenceText: label);
            return liveChanged;
        }

        private static string Text(LightingAdjustment module, string key) => OmniLoc.Get(module, key);
    }
}
