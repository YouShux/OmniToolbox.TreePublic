using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.TreePublic;

internal static unsafe class QuestAddonHelpers
{
    private static readonly uint[] HQConfirmationAddonIDs = [5450, 11514, 102434];

    public static bool ClickQuestButton
    (
        AtkUnitBase*        addon,
        AtkComponentButton* button
    )
    {
        if (addon == null || button == null || !button->IsEnabled || button->AtkComponentBase.OwnerNode == null)
            return false;

        var node = button->AtkComponentBase.OwnerNode;
        var registered = node->AtkResNode.AtkEventManager.Event;
        if (registered == null)
            return false;

        addon->ClickComponent(node, (int)registered->Param, registered->State.EventType);
        return true;
    }

    public static bool MatchesHandOverRequirement
    (
        InventoryItem* item,
        uint           baseItemID,
        int            quantity,
        bool           requireHQ
    ) =>
        item != null &&
        item->GetBaseItemId() == baseItemID &&
        item->GetQuantity() >= quantity &&
        (!requireHQ || item->IsHighQuality()) &&
        !item->IsCollectable();

    public static bool MatchesHQConfirmationText(string prompt)
    {
        if (string.IsNullOrEmpty(prompt))
            return false;

        foreach (var id in HQConfirmationAddonIDs)
        {
            if (LuminaGetter.TryGetRow<Addon>(id, out var row) &&
                string.Equals(row.Text.ToString(), prompt, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
