namespace OmniToolbox.TreePublic;

public sealed partial class LockedDutyPreview
{
    private static class LockedDutyPreviewPanel
    {
        public static bool Draw(Settings config)
        {
            var changed = false;
            if (OmniControls.SmallButton(OmniLoc.Get("Feature.LockedDutyPreview.ClearExcluded"), false))
            {
                changed = config.ExcludedContentFinderConditionIds.Count > 0;
                config.ExcludedContentFinderConditionIds.Clear();
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(string.Format(
                OmniLoc.Get("Feature.LockedDutyPreview.ExcludedCount"),
                config.ExcludedContentFinderConditionIds.Count));

            return changed;
        }
    }

}
