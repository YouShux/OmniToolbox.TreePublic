using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.Helpers;
using OmniToolbox.Items;
using OmniToolbox.Notifications;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

public sealed partial class DesynthesisEnhancement
{
    internal sealed unsafe partial class DesynthesisEnhancementNativeUI
    {
        private readonly TaskHelper                   batchTasks;
        private readonly DesynthesisEnhancementWindow operationWindow;
        private ulong                                 batchContentID;
        private AgentSalvage.SalvageItemCategory      batchCategory;
        private InventoryType                         batchSelectedContainer;
        private uint                                  batchSelectedSlot;
        private uint                                  batchSelectedItemID;
        private bool                                  dialogConfirmed;

        private void UpdateBatchWindow(AtkUnitBase* selector)
        {
            if (!selector->IsVisible)
                return;

            if (!operationWindow.IsOpen)
                operationWindow.Open();
            operationWindow.SyncPosition(selector);
        }

        public bool CancelBatch()
        {
            if (!batchTasks.IsBusy)
                return false;
            ClearBatchSelection();
            batchTasks.Abort();
            if (AddonHelper.TryGetByName("SalvageDialog", out var dialog) && dialog->IsVisible)
                dialog->Close(true);
            return true;
        }

        private void ClearBatchSelection()
        {
            batchSelectedContainer = InventoryType.Invalid;
            batchSelectedSlot      = 0;
            batchSelectedItemID    = 0;
        }

        private void ToggleBatch()
        {
            if (activation.IsStopping)
                return;

            if (batchTasks.IsBusy)
            {
                ClearBatchSelection();
                batchTasks.Abort();
                return;
            }

            var agent = AgentSalvage.Instance();
            if (agent == null || !DalamudServices.ClientState.IsLoggedIn ||
                !AddonHelper.TryGetByName(ADDON_NAME, out var selector) ||
                !selector->IsAddonAndNodesReady() || !selector->IsVisible ||
                AddonHelper.TryGetByName("SalvageDialog", out var dialog) && dialog->IsVisible)
                return;

            RefreshCaches();
            batchContentID = DalamudServices.PlayerState.ContentId;
            batchCategory  = agent->SelectedCategory;
            batchTasks.Enqueue(SelectNextDesynthesisItem, "Select desynthesis item", timeoutMS: 15_000);
        }

        private bool CanContinueBatch()
        {
            if (activation.IsStopping)
                return false;

            var agent = AgentSalvage.Instance();
            if (DalamudServices.ClientState.IsLoggedIn &&
                batchContentID == DalamudServices.PlayerState.ContentId &&
                agent != null && agent->SelectedCategory == batchCategory &&
                AddonHelper.TryGetByName(ADDON_NAME, out var selector) && selector->IsAddonAndNodesReady())
                return true;

            ClearBatchSelection();
            batchTasks.Abort();
            return false;
        }

        private bool SelectNextDesynthesisItem()
        {
            if (!CanContinueBatch())
                return true;
            if (DalamudServices.Condition.IsOccupiedInEvent)
                return false;
            if (AddonHelper.TryGetByName("SalvageDialog", out var openDialog) && openDialog->IsVisible)
                return false;
            if (AddonHelper.TryGetByName("SalvageResult", out var result) && result->IsVisible)
            {
                result->Close(true);
                return false;
            }
            if (Inventories.Player.IsFull(3))
            {
                RaptureLogModule.Instance()->ShowLogMessage(3974);
                return true;
            }

            var agent = AgentSalvage.Instance();
            var inventory = InventoryManager.Instance();
            if (agent == null || inventory == null || agent->ItemList == null)
                return true;

            for (var index = 0; index < agent->ItemCount; index++)
            {
                var entry = agent->ItemList[index];
                var slot = inventory->GetInventorySlot(entry.InventoryType, (int)entry.InventorySlot);
                if (slot == null || slot->ItemId == 0)
                    continue;

                // 列表与背包尚未同步时等待下一帧，防止按旧索引选到相邻 HQ 物品。
                if (entry.ItemId != 0 && ItemUtil.GetBaseId(entry.ItemId).ItemId != slot->GetBaseItemId())
                    return false;

                if (IsItemLocked(slot))
                    continue;

                var itemID = slot->ItemId;
                var quantity = slot->Quantity;
                var container = entry.InventoryType;
                var inventorySlot = entry.InventorySlot;
                batchSelectedContainer = container;
                batchSelectedSlot      = inventorySlot;
                batchSelectedItemID    = itemID;
                AgentId.Salvage.SendEvent(0, 12, index);
                batchTasks.Enqueue(() => WaitForDesynthesis(container, inventorySlot, itemID, quantity),
                    "Wait for desynthesis", timeoutMS: 15_000);
                batchTasks.Enqueue(SelectNextDesynthesisItem, "Select desynthesis item", timeoutMS: 15_000);
                return true;
            }

            ClearBatchSelection();
            OmniNotifier.Chat(OmniLoc.Get("Feature.DesynthesisEnhancement.NoCandidates"));
            return true;
        }

        private bool WaitForDesynthesis
        (
            InventoryType container,
            uint          inventorySlot,
            uint          itemID,
            int           quantity
        )
        {
            if (!CanContinueBatch())
                return true;

            var inventory = InventoryManager.Instance();
            var slot = inventory == null ? null : inventory->GetInventorySlot(container, (int)inventorySlot);
            if (slot == null || slot->ItemId == itemID && slot->Quantity >= quantity)
                return false;

            if (AddonHelper.TryGetByName("SalvageResult", out var result) && result->IsVisible)
                result->Close(true);
            if (DalamudServices.Condition.IsOccupiedInEvent)
                return false;

            ClearBatchSelection();
            return true;
        }

        private void OnSalvageDialog
        (
            AddonEvent type,
            AddonArgs  args
        )
        {
            if (type == AddonEvent.PostSetup)
                dialogConfirmed = false;

            var dialog = (AddonSalvageDialog*)args.Addon.Address;
            if (!dialog->AtkUnitBase.IsAddonAndNodesReady() || !dialog->IsVisible)
                return;

            var isBatch = batchTasks.IsBusy;
            if (config.SkipHQ && IsPendingDialogItemHighQuality(isBatch))
            {
                if (isBatch)
                {
                    ClearBatchSelection();
                    batchTasks.Abort();
                    dialog->Close(true);
                }

                return;
            }

            var automatic = isBatch || config.ConfirmWhenManual;
            foreach (ref var slot in dialog->Checkboxes)
            {
                if (slot.Checkbox == null)
                    continue;
                var desired = slot.Type switch
                {
                    SalvageDialogCheckboxType.GuaranteeNQ => config.GuaranteeNQ,
                    SalvageDialogCheckboxType.BulkDesynth when isBatch => false,
                    SalvageDialogCheckboxType.Warning when automatic => true,
                    _ => slot.Checkbox->IsChecked
                };
                if (slot.Checkbox->IsChecked != desired)
                    slot.Checkbox->SetChecked(desired);
                slot.IsCheckedCached = desired;
            }

            if (dialogConfirmed || !isBatch && !config.ConfirmWhenManual ||
                dialog->DesynthesizeButton == null || !dialog->DesynthesizeButton->IsEnabled)
                return;

            dialogConfirmed = true;
            dialog->AtkUnitBase.Callback(0, 0);
        }

        private bool IsPendingDialogItemHighQuality(bool isBatch)
        {
            var agent = AgentSalvage.Instance();
            if (agent != null)
            {
                ref readonly var pending = ref agent->DesynthItemSlot;
                if (pending.ItemId != 0)
                {
                    var pendingBaseID = ItemUtil.GetBaseId(pending.ItemId).ItemId;
                    if (pending.Container != InventoryType.Invalid && pending.Slot >= 0 &&
                        InventorySlotAccess.TryGet(pending.Container, (ushort)pending.Slot, out var liveSlot) &&
                        liveSlot->ItemId != 0 && liveSlot->GetBaseItemId() == pendingBaseID)
                    {
                        return liveSlot->IsHighQuality();
                    }

                    return (pending.Flags & InventoryItem.ItemFlags.HighQuality) != 0;
                }
            }

            if (isBatch && batchSelectedItemID != 0 && batchSelectedSlot <= ushort.MaxValue &&
                InventorySlotAccess.TryGet(batchSelectedContainer, (ushort)batchSelectedSlot, out var selectedSlot) &&
                selectedSlot->ItemId != 0 &&
                ItemUtil.GetBaseId(selectedSlot->ItemId).ItemId == ItemUtil.GetBaseId(batchSelectedItemID).ItemId)
            {
                return selectedSlot->IsHighQuality();
            }

            return false;
        }
    }
}
