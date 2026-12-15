using FFXIVClientStructs.FFXIV.Client.Game;
using OmniToolbox.Items;
using OmniToolbox.NativeUI;

namespace OmniToolbox.TreePublic;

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
        ) =>
            InventoryGridAddonHelper.GetSortedIndex(addonName, parentTab, visibleSlot);

        private readonly record struct InventorySlotKey
        (
            ulong         HolderID,
            InventoryType ContainerType,
            ushort        SlotIndex
        );
    }

}
