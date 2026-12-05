using OmniToolbox.Config;
using OmniToolbox.UI.Theme;

namespace OmniToolbox.TreePublic;

public sealed partial class DesynthesisEnhancement
{
    internal sealed class DesynthesisEnhancementPanel
    {
        private readonly ProtectedItemExclusionEditor exclusionEditor = new();

        public bool Draw
        (
            DesynthesisEnhancementConfig config,
            ProtectedItemExclusionConfig sharedExclusions
        )
        {
            var changed = DrawSwitches(config);
            ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
            changed |= exclusionEditor.DrawAddControl(sharedExclusions, "desynthesis");
            changed |= exclusionEditor.DrawTable(sharedExclusions, "desynthesis");
            return changed;
        }

        private static bool DrawSwitches(DesynthesisEnhancementConfig config)
        {
            var changed = false;
            using var table = OmniControls.SettingsTable(
                "##desynthesisEnhancementSwitches",
                [OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(OmniLoc.Get("Feature.DesynthesisEnhancement.TooltipText")),
                    OmniControls.HelpIconSize()]),
                    OmniControls.MeasureCheckbox(OmniLoc.Get("Feature.DesynthesisEnhancement.LockGearsetItems"))],
                ["##desynthesisSwitch0", "##desynthesisSwitch1"],
                flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
                columnsPerRow: 2);
            if (!table)
            {
                return false;
            }

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var value = config.ShowTooltipText;
            if (DrawCheckbox(
                "Feature.DesynthesisEnhancement.TooltipText",
                "desynthesisTooltipText",
                ref value))
            {
                config.ShowTooltipText = value;
                changed                = true;
            }

            OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
            OmniControls.HelpIcon(
                OmniLoc.Get("Feature.DesynthesisEnhancement.TooltipText.Help"),
                referenceText: OmniLoc.Get("Feature.DesynthesisEnhancement.TooltipText"));

            ImGui.TableNextColumn();
            value = config.LockGearsetItems;
            if (DrawCheckbox(
                "Feature.DesynthesisEnhancement.LockGearsetItems",
                "desynthesisLockGearsetItems",
                ref value))
            {
                config.LockGearsetItems = value;
                changed                 = true;
            }

            return changed;
        }

        private static bool DrawCheckbox
        (
            string   labelKey,
            string   id,
            ref bool value
        ) =>
            OmniControls.Checkbox($"{OmniLoc.Get(labelKey)}##{id}", ref value);
    }
}
