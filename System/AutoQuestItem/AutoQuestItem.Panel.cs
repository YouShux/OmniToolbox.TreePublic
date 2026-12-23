namespace OmniToolbox.TreePublic;

public sealed partial class AutoQuestItem
{
    private static class Panel
    {
        public static bool Draw
        (
            AutoQuestItem module,
            Settings      config
        )
        {
            using var table = ImRaii.Table(
                "##autoQuestItemOptions",
                4,
                ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoPadOuterX);
            if (!table)
                return false;

            ImGui.TableNextRow();
            var changed = DrawOptionCell(
                module,
                "Feature.AutoQuestItem.SubmitHQItem",
                "Feature.AutoQuestItem.SubmitHQItem.Help",
                ref config.SubmitHQItem);
            changed |= DrawOptionCell(
                module,
                "Feature.AutoQuestItem.AutoUseEventItem",
                "Feature.AutoQuestItem.AutoUseEventItem.Help",
                ref config.AutoUseEventItem);
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();

            return changed;
        }

        private static bool DrawOptionCell
        (
            AutoQuestItem module,
            string        labelKey,
            string        helpKey,
            ref bool      value
        )
        {
            ImGui.TableNextColumn();
            var label = OmniLoc.Get(module, labelKey);
            var changed = OmniControls.Checkbox(label, ref value);
            ImGui.SameLine();
            OmniControls.HelpIcon(OmniLoc.Get(module, helpKey), referenceText: label);
            return changed;
        }
    }
}
