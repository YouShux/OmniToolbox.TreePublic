using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;
using OmniToolbox.Items;

namespace OmniToolbox.TreePublic;

internal static unsafe class InventoryGridAddonHelper
{
    public static readonly string[] InventoryAddonNames =
    [
        "InventoryGrid",
        "InventoryGrid0",
        "InventoryGrid1",
        "InventoryGrid0E",
        "InventoryGrid1E",
        "InventoryGrid2E",
        "InventoryGrid3E",
        "InventoryBuddy",
        "InventoryBuddy2",
        "InventoryRetainer",
        "InventoryRetainerLarge",
        "RetainerGrid",
        "RetainerGrid0",
        "RetainerGrid1",
        "RetainerGrid2",
        "RetainerGrid3",
        "RetainerGrid4"
    ];

    public static ulong GetInventoryHolderID(string addonName)
    {
        if (!IsRetainerGridAddon(addonName) && !IsRetainerInventoryParent(addonName))
        {
            return DalamudServices.PlayerState.ContentId;
        }

        var retainerManager = RetainerManager.Instance();
        var retainer = retainerManager == null ? null : retainerManager->GetActiveRetainer();
        return retainer == null ? 0 : retainer->RetainerId;
    }

    public static AtkComponentDragDrop* GetInventorySlot
    (
        AtkUnitBase* addon,
        string       addonName,
        int          index
    )
    {
        var slotsOffset = addonName is "InventoryBuddy" or "InventoryBuddy2"
            ? 0x248
            : 0x238;
        return ((Pointer<AtkComponentDragDrop>*)((byte*)addon + slotsOffset))[index].Value;
    }

    public static ItemOrderModuleSorter* GetInventorySorter
    (
        AtkUnitBase*     addon,
        string           addonName,
        ItemOrderModule* itemOrderModule
    ) =>
        addonName switch
        {
            _ when IsInventoryGridAddon(addonName) => itemOrderModule->InventorySorter,
            "InventoryBuddy" or "InventoryBuddy2" => ((AddonInventoryBuddy*)addon)->TabIndex switch
            {
                0 => itemOrderModule->SaddleBagSorter,
                1 => itemOrderModule->PremiumSaddleBagSorter,
                _ => null,
            },
            _ when IsRetainerGridAddon(addonName) || IsRetainerInventoryParent(addonName) =>
                GetActiveRetainerSorter(itemOrderModule),
            _ => null,
        };

    public static ItemOrderModuleSorter* GetActiveRetainerSorter(ItemOrderModule* itemOrderModule)
    {
        var retainerID = itemOrderModule->ActiveRetainerId;
        return retainerID != 0 &&
               itemOrderModule->RetainerSorter.TryGetValue(retainerID, out var sorter, false)
            ? sorter.Value
            : null;
    }

    public static int GetInventoryTab(AtkUnitBase* addon)
    {
        ReadOnlySpan<byte> addonName = addon->Name;
        addonName = addonName[..addonName.IndexOf((byte)0)];
        return addonName switch
        {
            _ when addonName.SequenceEqual("Inventory"u8) => ((AddonInventory*)addon)->TabIndex,
            _ when addonName.SequenceEqual("InventoryLarge"u8) => ((AddonInventoryLarge*)addon)->TabIndex,
            _ when addonName.SequenceEqual("InventoryExpansion"u8) => ((AddonInventoryExpansion*)addon)->TabIndex,
            _ when addonName.SequenceEqual("InventoryRetainer"u8) => ((AddonInventoryRetainer*)addon)->TabIndex,
            _ when addonName.SequenceEqual("InventoryRetainerLarge"u8) => ((AddonInventoryRetainerLarge*)addon)->TabIndex,
            _ when addonName.SequenceEqual("InventoryBuddy"u8) || addonName.SequenceEqual("InventoryBuddy2"u8) =>
                ((AddonInventoryBuddy*)addon)->TabIndex,
            _ => 0,
        };
    }

    public static int GetParentInventoryTab(AtkUnitBase* addon)
    {
        if (addon->ParentId == 0)
        {
            return 0;
        }

        var unitManager = RaptureAtkUnitManager.Instance();
        var parent = unitManager == null ? null : unitManager->GetAddonById(addon->ParentId);
        return parent == null ? 0 : GetInventoryTab(parent);
    }

    public static bool IsInventoryGridAddon(string addonName) =>
        addonName is
            "InventoryGrid" or
            "InventoryGrid0" or
            "InventoryGrid1" or
            "InventoryGrid0E" or
            "InventoryGrid1E" or
            "InventoryGrid2E" or
            "InventoryGrid3E";

    public static bool IsRetainerInventoryParent(string addonName) =>
        addonName is "InventoryRetainer" or "InventoryRetainerLarge";

    public static bool IsRetainerGridAddon(string addonName) =>
        addonName is
            "RetainerGrid" or
            "RetainerGrid0" or
            "RetainerGrid1" or
            "RetainerGrid2" or
            "RetainerGrid3" or
            "RetainerGrid4";

    public static AtkResNode* GetIconOverlayTarget(AtkComponentIcon* icon)
    {
        if (icon == null)
        {
            return null;
        }

        return icon->IconImage == null
            ? icon->OuterResNode
            : &icon->IconImage->AtkResNode;
    }

    public static AtkResNode* GetDragDropOverlayTarget(AtkComponentDragDrop* dragDrop)
    {
        if (dragDrop == null)
        {
            return null;
        }

        var iconTarget = GetIconOverlayTarget(dragDrop->AtkComponentIcon);
        return iconTarget != null
            ? iconTarget
            : dragDrop->OwnerNode == null
                ? null
                : &dragDrop->OwnerNode->AtkResNode;
    }

    public static AtkComponentList* FindFirstListComponent
    (
        AtkUldManager* uld,
        int            depth
    )
    {
        if (uld == null || depth > MAX_NODE_DEPTH || uld->NodeList == null)
        {
            return null;
        }

        for (var index = 0; index < uld->NodeListCount; index++)
        {
            var node = uld->NodeList[index];
            var componentNode = node == null ? null : node->GetAsAtkComponentNode();
            if (componentNode == null)
            {
                continue;
            }

            var component = componentNode->Component;
            if (component == null)
            {
                continue;
            }

            var info = (AtkUldComponentInfo*)component->UldManager.Objects;
            if (info != null && info->ComponentType == ComponentType.List)
            {
                return (AtkComponentList*)component;
            }

            var nested = FindFirstListComponent(&component->UldManager, depth + 1);
            if (nested != null)
            {
                return nested;
            }
        }

        return null;
    }

    #region 常量

    private const int MAX_NODE_DEPTH = 12;

    #endregion
}

public sealed partial class RealItemIcon
{
    internal sealed class RealItemIconInventoryIndex(IInventorySnapshotReader inventoryService)
    {
        private readonly Dictionary<InventorySlotKey, uint> itemIdsBySlot    = new(1024);
        private long                                        indexedRevision  = -1;
        private ulong                                       indexedContentID;

        public bool Refresh()
        {
            var revision = inventoryService.GetSnapshotRevision();
            var contentID = DalamudServices.PlayerState.ContentId;
            if (revision == indexedRevision && contentID == indexedContentID)
            {
                return false;
            }

            indexedRevision  = revision;
            indexedContentID = contentID;
            itemIdsBySlot.Clear();
            var items = inventoryService.GetItemsSnapshot();
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                var holderID = item.HolderID == 0 ? contentID : item.HolderID;
                if (holderID != 0 && item.ItemID != 0)
                {
                    itemIdsBySlot[new(holderID, item.ContainerType, item.SlotIndex)] = item.ItemID;
                }
            }

            return true;
        }

        public bool TryGetItemID
        (
            ulong         holderID,
            InventoryType containerType,
            ushort        slotIndex,
            out uint      itemID
        ) =>
            itemIdsBySlot.TryGetValue(new(holderID, containerType, slotIndex), out itemID);

        public static int GetSortedIndex
        (
            string addonName,
            int    parentTab,
            int    visibleSlot
        )
        {
            if (visibleSlot < 0 || !IsVisibleSlotValid(addonName, visibleSlot))
            {
                return -1;
            }

            return addonName switch
            {
                "InventoryBuddy" or "InventoryBuddy2" => visibleSlot,
                "RetainerGrid" => parentTab < 0 ? -1 : parentTab * SLOTS_PER_INVENTORY_PAGE + visibleSlot,
                _ when TryGetRetainerGridIndex(addonName, out var gridIndex) =>
                    gridIndex * SLOTS_PER_INVENTORY_PAGE + visibleSlot,
                _ => GetInventoryPage(addonName, parentTab) is var page && page >= 0
                    ? page * SLOTS_PER_INVENTORY_PAGE + visibleSlot
                    : -1,
            };
        }

        private static int GetInventoryPage
        (
            string addonName,
            int    parentTab
        ) =>
            addonName switch
            {
                "InventoryGrid0E" => 0,
                "InventoryGrid1E" => 1,
                "InventoryGrid2E" => 2,
                "InventoryGrid3E" => 3,
                "InventoryGrid0" => parentTab switch
                {
                    0 => 0,
                    1 => 2,
                    _ => -1,
                },
                "InventoryGrid1" => parentTab switch
                {
                    0 => 1,
                    1 => 3,
                    _ => -1,
                },
                "InventoryGrid" => parentTab is >= 0 and <= 3 ? parentTab : -1,
                _ => -1,
            };

        private static bool IsVisibleSlotValid
        (
            string addonName,
            int    visibleSlot
        ) =>
            addonName switch
            {
                "InventoryBuddy" or "InventoryBuddy2" => visibleSlot < SLOTS_PER_INVENTORY_PAGE * 2,
                "RetainerGrid" => visibleSlot < SLOTS_PER_INVENTORY_PAGE,
                _ when TryGetRetainerGridIndex(addonName, out _) => visibleSlot < SLOTS_PER_INVENTORY_PAGE,
                "InventoryGrid" or "InventoryGrid0" or "InventoryGrid1" or
                    "InventoryGrid0E" or "InventoryGrid1E" or "InventoryGrid2E" or "InventoryGrid3E" =>
                    visibleSlot < SLOTS_PER_INVENTORY_PAGE,
                _ => false,
            };

        private static bool TryGetRetainerGridIndex
        (
            string  addonName,
            out int gridIndex
        )
        {
            gridIndex = addonName switch
            {
                "RetainerGrid0" => 0,
                "RetainerGrid1" => 1,
                "RetainerGrid2" => 2,
                "RetainerGrid3" => 3,
                "RetainerGrid4" => 4,
                _ => -1,
            };
            return gridIndex >= 0;
        }

        private readonly record struct InventorySlotKey
        (
            ulong         HolderID,
            InventoryType ContainerType,
            ushort        SlotIndex
        );

        #region 常量

        private const int SLOTS_PER_INVENTORY_PAGE = 35;

        #endregion
    }

}
