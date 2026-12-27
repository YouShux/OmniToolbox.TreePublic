using OmniToolbox.UI.Theme;

namespace OmniToolbox.TreePublic;

public sealed partial class CustomizeSightDistance
{
    private const float RADIANS_TO_DEGREES = 180f / MathF.PI;
    private const float DEGREES_TO_RADIANS = MathF.PI / 180f;

    private static class Panel
    {
        public static bool Draw
        (
            CustomizeSightDistance module,
            Settings               config
        )
        {
            var changed = false;

            if (module.IsEnabled && module.hooksPartiallyUnavailable)
            {
                ImGui.TextColored(
                    OmniTheme.Tokens.Warning,
                    OmniLoc.Get(module, "Feature.CustomizeSightDistance.PartialHooksWarning"));
                ImGui.Spacing();
            }

            if (OmniControls.SmallButton(OmniLoc.Get(module, "Feature.CustomizeSightDistance.PresetDefault"), false))
            {
                config.ApplyGameDefaults();
                changed = true;
                ApplyImmediate(module);
            }

            ImGui.SameLine();
            if (OmniControls.SmallButton(OmniLoc.Get(module, "Feature.CustomizeSightDistance.PresetWide"), false))
            {
                config.ApplyWidePreset();
                changed = true;
                ApplyImmediate(module);
            }

            var collisionLabel = OmniLoc.Get(module, "Feature.CustomizeSightDistance.IgnoreCollision");
            OmniControls.SameLineOrWrap(
                OmniControls.MeasureCheckbox(collisionLabel).X + ImGui.GetStyle().ItemSpacing.X +
                OmniControls.HelpIconSize().X);
            using (ImRaii.Disabled(module.IsEnabled && !module.collisionPatchAvailable))
            {
                if (OmniControls.Checkbox(collisionLabel, ref config.IgnoreCollision))
                {
                    changed = true;
                    if (module.IsEnabled)
                        module.ApplyCollisionPatch();
                }
            }

            ImGui.SameLine();
            OmniControls.HelpIcon(
                OmniLoc.Get(module, "Feature.CustomizeSightDistance.IgnoreCollision.Help"),
                referenceText: collisionLabel);

            if (module.IsEnabled && !module.collisionPatchAvailable)
            {
                ImGui.SameLine();
                ImGui.TextColored(
                    OmniTheme.Tokens.Warning,
                    OmniLoc.Get(module, "Feature.CustomizeSightDistance.CollisionUnavailable"));
            }

            ImGui.Spacing();

            var distanceLabel = OmniLoc.Get(module, "Feature.CustomizeSightDistance.DistanceRange");
            var pitchLabel = OmniLoc.Get(module, "Feature.CustomizeSightDistance.PitchRange");
            var fovRangeLabel = OmniLoc.Get(module, "Feature.CustomizeSightDistance.FoVRange");
            var labelWidth = ZoneProfilePanel.MeasureLabelWidth(distanceLabel, pitchLabel, fovRangeLabel);

            changed |= ZoneProfilePanel.DrawSettingRow(
                "##sightDistanceRangeRow",
                distanceLabel,
                labelWidth,
                () => DrawPairSliders(
                    module,
                    config,
                    "dist",
                    ref config.MinDistance,
                    ref config.MaxDistance,
                    MIN_ALLOWED_DISTANCE,
                    MAX_ALLOWED_DISTANCE,
                    "%.1f"));

            changed |= ZoneProfilePanel.DrawSettingRow(
                "##sightPitchRangeRow",
                pitchLabel,
                labelWidth,
                () => DrawDegreePairSliders(module, config));

            changed |= ZoneProfilePanel.DrawSettingRow(
                "##sightFoVRangeRow",
                fovRangeLabel,
                labelWidth,
                () => DrawPairSliders(
                    module,
                    config,
                    "fov",
                    ref config.MinFoV,
                    ref config.MaxFoV,
                    MIN_ALLOWED_FOV,
                    MAX_ALLOWED_FOV,
                    "%.3f"));

            return changed;
        }

        private static bool DrawPairSliders
        (
            CustomizeSightDistance module,
            Settings               config,
            string                 id,
            ref float              minValue,
            ref float              maxValue,
            float                  allowedMin,
            float                  allowedMax,
            string                 format
        )
        {
            var changed = false;
            var spacing = ImGui.GetStyle().ItemSpacing.X;
            var separatorWidth = ImGui.CalcTextSize("–").X;
            var sliderWidth = MathF.Max(
                OmniTheme.Scale(72f),
                MathF.Floor((ImGui.GetContentRegionAvail().X - separatorWidth - spacing * 2f) * 0.5f));

            changed |= DrawBoundedSlider(module, config, $"##{id}Min", ref minValue, allowedMin, allowedMax, format, sliderWidth);

            ImGui.SameLine(0f, spacing);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("–");
            ImGui.SameLine(0f, spacing);

            changed |= DrawBoundedSlider(module, config, $"##{id}Max", ref maxValue, allowedMin, allowedMax, format, sliderWidth);
            return changed;
        }

        private static bool DrawDegreePairSliders
        (
            CustomizeSightDistance module,
            Settings               config
        )
        {
            var changed = false;
            var spacing = ImGui.GetStyle().ItemSpacing.X;
            var separatorWidth = ImGui.CalcTextSize("–").X;
            var sliderWidth = MathF.Max(
                OmniTheme.Scale(72f),
                MathF.Floor((ImGui.GetContentRegionAvail().X - separatorWidth - spacing * 2f) * 0.5f));

            var minDeg = config.MinRotation * RADIANS_TO_DEGREES;
            var maxDeg = config.MaxRotation * RADIANS_TO_DEGREES;
            var allowedMinDeg = MIN_ALLOWED_ROTATION * RADIANS_TO_DEGREES;
            var allowedMaxDeg = MAX_ALLOWED_ROTATION * RADIANS_TO_DEGREES;

            if (OmniControls.SliderFloat("##pitchMin", ref minDeg, allowedMinDeg, allowedMaxDeg, "%.1f°", sliderWidth))
            {
                config.MinRotation = minDeg * DEGREES_TO_RADIANS;
                config.Normalize();
                if (module.IsEnabled)
                    module.ApplyConfigToCamera();
            }

            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                config.MinRotation = minDeg * DEGREES_TO_RADIANS;
                config.Normalize();
                changed = true;
                if (module.IsEnabled)
                    module.ApplyConfigToCamera();
            }

            ImGui.SameLine(0f, spacing);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("–");
            ImGui.SameLine(0f, spacing);

            if (OmniControls.SliderFloat("##pitchMax", ref maxDeg, allowedMinDeg, allowedMaxDeg, "%.1f°", sliderWidth))
            {
                config.MaxRotation = maxDeg * DEGREES_TO_RADIANS;
                config.Normalize();
                if (module.IsEnabled)
                    module.ApplyConfigToCamera();
            }

            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                config.MaxRotation = maxDeg * DEGREES_TO_RADIANS;
                config.Normalize();
                changed = true;
                if (module.IsEnabled)
                    module.ApplyConfigToCamera();
            }

            return changed;
        }

        private static bool DrawBoundedSlider
        (
            CustomizeSightDistance module,
            Settings               config,
            string                 id,
            ref float              value,
            float                  allowedMin,
            float                  allowedMax,
            string                 format,
            float                  width
        )
        {
            if (OmniControls.SliderFloat(id, ref value, allowedMin, allowedMax, format, width))
            {
                config.Normalize();
                if (module.IsEnabled)
                    module.ApplyConfigToCamera();
            }

            if (!ImGui.IsItemDeactivatedAfterEdit())
                return false;

            config.Normalize();
            if (module.IsEnabled)
                module.ApplyConfigToCamera();
            return true;
        }

        private static void ApplyImmediate(CustomizeSightDistance module)
        {
            if (!module.IsEnabled)
                return;

            module.ApplyConfigToCamera();
            module.ApplyCollisionPatch();
        }
    }
}
