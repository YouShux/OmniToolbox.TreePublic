using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace OmniToolbox.TreePublic;

internal readonly struct PartyListPosition
(
    bool crossWorld,
    int  groupNumber,
    int  memberIndex
)
{
    public bool CrossWorld { get; } = crossWorld;

    public int GroupNumber { get; } = groupNumber;

    public int MemberIndex { get; } = memberIndex;
}

internal static unsafe class PartyListHelper
{
    internal static bool IsActuallyVisible(AtkUnitBase* addon) =>
        addon != null &&
        addon->IsVisible &&
        addon->RootNode != null &&
        addon->RootNode->IsVisible() &&
        (addon->VisibilityFlags & 5) == 0;

    internal static bool IsVisiblePartySlot(AddonPartyList* partyList, int memberIndex) =>
        memberIndex is >= 0 and <= 7 &&
        partyList != null &&
        IsActuallyVisible(&partyList->AtkUnitBase);

    internal static bool IsVisibleAllianceSlot(AddonAllianceListX* allianceList, int memberIndex) =>
        memberIndex is >= 0 and <= 7 &&
        allianceList != null &&
        IsActuallyVisible(&allianceList->AtkUnitBase);

    internal static bool IsVisibleCrossWorldAllianceSlot
    (
        AddonAlliance48* allianceList,
        int              allianceIndex,
        int              memberIndex
    ) =>
        allianceIndex is >= 1 and <= 5 &&
        memberIndex is >= 0 and <= 7 &&
        allianceList != null &&
        IsActuallyVisible(&allianceList->AtkUnitBase);
}
