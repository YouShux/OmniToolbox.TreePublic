using System.Runtime.CompilerServices;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.Exd;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.Lumina;
using OmenTools.Interop.Game.Models;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Equipment;
using OmniToolbox.Notifications;
using OmniToolbox.Operations;
using TreeTools.Threading;
using ExpansionAgentRecommendEquip = FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent.AgentRecommendEquip;
using ExpansionRecommendEquipModule = FFXIVClientStructs.Expansion.FFXIV.Client.UI.Misc.RecommendEquipModule;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class RecommendedGearEnhancement
(
    RecommendedGearEnhancement.Settings config,
    IFeatureAccess                      access,
    EquipmentOperationCoordinator       coordinator
) : OmniModuleBase, IRecommendedGearService
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        RequiresPrivateProvider = true,
        Commands =
        [
            new("CommandDescription", OmniCommandCatalog.Format("recommendedgear"))
        ]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoRecommendedGearTitle",
            ["Description"] = "AutoRecommendedGearDescription",
            ["CommandDescription"] = "Command.recommendedgear.Description",
            ["EquipFromInventory"] = "Feature.AutoRecommendedGear.EquipFromInventory",
            ["EquipFromInventoryHelp"] = "Feature.AutoRecommendedGear.EquipFromInventory.Help",
            ["Unavailable"] = "Feature.Equipment.Unavailable"
        });

    private static readonly CompSig CompareEquipCandidateSig = new(
        "48 89 5C 24 ?? 55 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 ?? ?? ?? ?? 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 85 ?? ?? ?? ?? 48 8B BD ?? ?? ?? ?? 45 8B E9 48 8B 9D",
        "E8 ?? ?? ?? ?? 84 C0 74 18 8B 45 ?? 4C 8B");
    private delegate byte CompareEquipCandidateDelegate
    (
        byte            equipSlotIndex,
        byte            classJobID,
        InventoryItem** recommendedItems,
        int             compareType,
        InventoryItem*  currentBest,
        void*           currentBestRow,
        int             currentPrimary,
        int             currentSecondary,
        int             currentTertiary,
        InventoryItem*  candidate,
        void*           candidateRow,
        int             candidatePrimary,
        int             candidateSecondary,
        int             candidateTertiary
    );
    private CompareEquipCandidateDelegate? compareEquipCandidate;

    private Hook<ExpansionRecommendEquipModule.Delegates.FindBestEquipmentForSlot>? FindBestEquipmentForSlotHook;
    private Hook<RecommendEquipModule.Delegates.EquipRecommendedGear>?              EquipRecommendedGearHook;

    private readonly EquipmentOperation       operation            = new(nameof(RecommendedGearEnhancement), access, coordinator);
    private readonly EquipmentIdentity?[]     stage1Targets        = new EquipmentIdentity?[EQUIPMENT_SLOT_COUNT];
    private readonly bool[]                   stage1UnequipTargets = new bool[EQUIPMENT_SLOT_COUNT];
    private readonly Queue<InventoryUpgrade>  pendingUpgrades      = [];
    private          TaskHelper?              taskHelper;
    private          InventoryUpgrade?        activeUpgrade;
    private          bool                     stopping;
    private          bool                     equipRequested;
    private          bool                     includeInventory;
    private          bool                     allowMountedOperation;
    private          bool                     reenteringNativeEquip;

    public bool IsBusy => operation.IsBusy;

    public OperationSnapshot? LatestOperation => operation.Tracker.Latest;

    public event Action<OperationSnapshot>? OperationChanged
    {
        add => operation.Tracker.Changed += value;
        remove => operation.Tracker.Changed -= value;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        if (!access.CanUsePrivateFeature(out var reason))
            throw new InvalidOperationException(reason);

        stopping = false;
        compareEquipCandidate = CompareEquipCandidateSig.ScanText() != nint.Zero
            ? CompareEquipCandidateSig.GetDelegate<CompareEquipCandidateDelegate>()
            : null;

        taskHelper = new()
        {
            RetryIntervalMS = 100,
            TimeoutMS = 15_000
        };
        activation.Add(taskHelper);
        taskHelper.TaskTimeout += _ => FinishUnknown("timeout");
        taskHelper.TaskGetException += _ => FinishUnknown("execution_failed");

        FindBestEquipmentForSlotHook = DalamudServices.Hook.HookFromMemberFunction(
            typeof(ExpansionRecommendEquipModule.MemberFunctionPointers),
            nameof(ExpansionRecommendEquipModule.MemberFunctionPointers.FindBestEquipmentForSlot),
            (ExpansionRecommendEquipModule.Delegates.FindBestEquipmentForSlot)FindBestEquipmentForSlotDetour);
        activation.Add(FindBestEquipmentForSlotHook);
        activation.OnStopping(FindBestEquipmentForSlotHook.Disable);
        activation.Add(() => FindBestEquipmentForSlotHook = null);

        EquipRecommendedGearHook = DalamudServices.Hook.HookFromMemberFunction(
            typeof(RecommendEquipModule.MemberFunctionPointers),
            nameof(RecommendEquipModule.MemberFunctionPointers.EquipRecommendedGear),
            (RecommendEquipModule.Delegates.EquipRecommendedGear)EquipRecommendedGearDetour);
        activation.Add(EquipRecommendedGearHook);
        activation.OnStopping(EquipRecommendedGearHook.Disable);
        activation.Add(() => EquipRecommendedGearHook = null);

        activation.OnStopping(() =>
        {
            stopping = true;
            Finish(OperationState.Cancelled, "module_disabled");
        });

        FindBestEquipmentForSlotHook.Enable();
        EquipRecommendedGearHook.Enable();
    }

    protected override void OnStop()
    {
        taskHelper = null;
        compareEquipCandidate = null;
        Array.Clear(stage1Targets);
        Array.Clear(stage1UnequipTargets);
        pendingUpgrades.Clear();
        activeUpgrade = null;
        includeInventory = false;
        allowMountedOperation = false;
        reenteringNativeEquip = false;
    }

    protected override bool OnInterruptAutomation()
    {
        if (!IsBusy)
            return false;
        Finish(OperationState.Cancelled, "cancelled");
        return true;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var label = OmniLoc.Get(this, "EquipFromInventory");
        using (ImRaii.Disabled(IsBusy))
        {
            return OmniControls.CheckboxWithHelp(
                $"{label}##autoRecommendedGearEquipFromInventory",
                ref config.EquipFromInventory,
                OmniLoc.Get(this, "EquipFromInventoryHelp"),
                label);
        }
    }

    public override bool ResetSettings()
    {
        if (config.EquipFromInventory)
            return false;
        config.EquipFromInventory = true;
        return true;
    }

    public override bool TryHandleCommand
    (
        string command,
        string arguments
    )
    {
        if (!string.Equals(command, "recommendedgear", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(arguments))
            return false;

        if (!TryStartInternal(config.EquipFromInventory, out _, out _))
            OmniNotifier.ChatError(string.Format(OmniLoc.Get(this, "Unavailable"), Title));
        return true;
    }

    public bool TryStart(out string operationID, out string error) =>
        TryStartInternal(false, out operationID, out error);

    public OperationSnapshot? GetOperation(string operationID) => operation.Tracker.Get(operationID);

    public bool CancelOperation(string operationID)
    {
        if (!operation.Owns(operationID))
            return false;
        Finish(OperationState.Cancelled, "cancelled");
        return true;
    }

    private byte FindBestEquipmentForSlotDetour
    (
        InventoryItem** recommendedItems,
        InventoryItem*  equippedItem,
        byte            equipSlotIndex,
        byte            race,
        byte            sex,
        ushort          level,
        byte            classJobID,
        byte            grandCompany,
        byte            pvpRank,
        InventoryItem*  secondRingEquippedItem,
        byte            useSubStatCategory2
    )
    {
        var hook = FindBestEquipmentForSlotHook;
        if (hook is null)
            return 0;

        var result = hook.Original(
            recommendedItems, equippedItem, equipSlotIndex, race, sex, level,
            classJobID, grandCompany, pvpRank, secondRingEquippedItem, useSubStatCategory2);
        if (result == 0 || Activation.IsStopping || stopping || !ShouldIncludeInventoryInRecommendation(recommendedItems))
            return result;

        TrySelectBetterInventoryItem(
            recommendedItems, equipSlotIndex, race, sex, level,
            classJobID, grandCompany, pvpRank, useSubStatCategory2);
        return result;
    }

    private void EquipRecommendedGearDetour(RecommendEquipModule* module)
    {
        var hook = EquipRecommendedGearHook;
        if (hook is null)
            return;

        if (reenteringNativeEquip || Activation.IsStopping || stopping || module == null || module->IsUpdating)
        {
            hook.Original(module);
            return;
        }

        if (!HasInventoryRecommendation(module))
        {
            hook.Original(module);
            return;
        }

        var inventory = InventoryManager.Instance();
        var equipped = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (inventory == null || equipped == null || !equipped->IsLoaded || equipped->Size < EQUIPMENT_SLOT_COUNT)
        {
            RestoreInventoryDependentSlots(module, equipped);
            if (HasAnyStage1Change(module, equipped))
                InvokeOriginalEquip(module);
            else
                module->Clear();
            return;
        }

        // 任意推荐槽位已变更时交回原函数，以保留原生过期提示（LogMessage 7983）与清理逻辑。
        if (!AreRecommendedItemsCurrent(module, inventory))
        {
            InvokeOriginalEquip(module);
            return;
        }

        if (taskHelper is not { IsDisposed: false } helper || helper.IsBusy ||
            !operation.TryBegin(IsEnabled && !stopping && !Activation.IsStopping,
                "equipRecommended", out _, out _, allowMounted: true))
        {
            RestoreInventoryDependentSlots(module, equipped);
            if (HasAnyStage1Change(module, equipped))
                InvokeOriginalEquip(module);
            else
                module->Clear();
            OmniNotifier.ChatError(string.Format(OmniLoc.Get(this, "Unavailable"), Title));
            return;
        }

        equipRequested = false;
        includeInventory = true;
        allowMountedOperation = true;
        activeUpgrade = null;
        pendingUpgrades.Clear();
        Array.Clear(stage1Targets);
        Array.Clear(stage1UnequipTargets);

        try
        {
            ExecuteSplitRecommendedGear(module, equipped, helper);
        }
        catch
        {
            FinishUnknown("execution_failed");
        }
    }

    private bool TryStartInternal(bool includeBagGear, out string operationID, out string error)
    {
        operationID = string.Empty;
        if (RecommendationInUse())
        {
            error = "recommendation_busy";
            return false;
        }
        if (taskHelper is not { IsDisposed: false } helper)
        {
            error = "module_unavailable";
            return false;
        }
        if (helper.IsBusy)
        {
            error = "busy";
            return false;
        }
        if (!operation.TryBegin(IsEnabled && !stopping && !Activation.IsStopping && taskHelper is not null,
                "equipRecommended", out operationID, out error))
            return false;

        equipRequested = false;
        includeInventory = includeBagGear;
        allowMountedOperation = false;
        activeUpgrade = null;
        pendingUpgrades.Clear();
        Array.Clear(stage1Targets);
        Array.Clear(stage1UnequipTargets);
        try
        {
            helper.Enqueue(BeginRecommendation);
            helper.Enqueue(WaitAndEquip);
        }
        catch
        {
            Finish(OperationState.Failed, "execution_failed");
        }
        return true;
    }

    private bool BeginRecommendation()
    {
        if (!ValidateRequest())
            return true;
        if (RecommendationInUse())
        {
            Finish(OperationState.Failed, "recommendation_busy");
            return true;
        }
        var module = RecommendEquipModule.Instance();
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (module == null || player is null || !module->SetupForClassJob((byte)player.ClassJob.RowId))
            Finish(OperationState.Failed, "recommendation_unavailable");
        return true;
    }

    private bool WaitAndEquip()
    {
        if (!ValidateRequest())
            return true;
        if (RecommendationWindowOpen())
        {
            Finish(OperationState.Failed, "recommendation_busy");
            return true;
        }
        var module = RecommendEquipModule.Instance();
        if (module == null)
        {
            Finish(OperationState.Failed, "recommendation_unavailable");
            return true;
        }
        if (module->IsUpdating)
            return false;
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null || module->ClassJob != player.ClassJob.RowId ||
            module->IsSetupForDifferentClassJob)
        {
            Finish(OperationState.Failed, "recommendation_changed");
            return true;
        }

        var inventory = InventoryManager.Instance();
        var equipped = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null || !equipped->IsLoaded || equipped->Size < EQUIPMENT_SLOT_COUNT)
        {
            Finish(OperationState.Failed, "inventory_unavailable");
            return true;
        }

        var candidateCount = 0;
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            var item = module->RecommendedItems[slot].Value;
            if (item != null && item->GetItemId() != 0)
                candidateCount++;
        }
        if (candidateCount == 0)
        {
            Finish(OperationState.Failed, "recommendation_unavailable");
            return true;
        }

        if (taskHelper is not { IsDisposed: false } helper)
        {
            Finish(OperationState.Failed, "module_unavailable");
            return true;
        }

        ExecuteSplitRecommendedGear(module, equipped, helper);
        return true;
    }

    private bool ConfirmStage1Equipment()
    {
        if (!ValidateRequest())
            return true;
        var inventory = InventoryManager.Instance();
        var equipped = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (inventory == null || equipped == null || !equipped->IsLoaded)
            return false;
        if (HasPendingInventoryOperations(inventory) || !MatchesStage1Targets(equipped))
            return false;
        if (pendingUpgrades.Count == 0)
            Finish(OperationState.Succeeded);
        return true;
    }

    private bool ProcessInventoryUpgrades()
    {
        if (!ValidateRequest())
            return true;
        var inventory = InventoryManager.Instance();
        var equipped = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (inventory == null || equipped == null || !equipped->IsLoaded)
        {
            FinishUnknown("inventory_unavailable");
            return true;
        }
        if (HasPendingInventoryOperations(inventory))
            return false;

        if (activeUpgrade is { } current)
        {
            var slotItem = equipped->GetInventorySlot(current.TargetSlot);
            if (slotItem == null || CaptureIdentity(slotItem) != current.Identity)
                return false;
            activeUpgrade = null;
        }

        if (!pendingUpgrades.TryDequeue(out var next))
        {
            Finish(OperationState.Succeeded);
            return true;
        }

        var sourceContainer = inventory->GetInventoryContainer(next.SourceContainer);
        var sourceItem = sourceContainer == null || !sourceContainer->IsLoaded
            ? null
            : sourceContainer->GetInventorySlot(next.SourceSlot);
        if (sourceItem == null || CaptureIdentity(sourceItem) != next.Identity)
        {
            FinishUnknown("inventory_changed");
            return true;
        }

        equipRequested = true;
        if (inventory->MoveItemSlot(next.SourceContainer, next.SourceSlot, InventoryType.EquippedItems, next.TargetSlot, true) != 0)
        {
            FinishUnknown("equip_failed");
            return true;
        }

        activeUpgrade = next;
        return false;
    }

    private void ExecuteSplitRecommendedGear
    (
        RecommendEquipModule* module,
        InventoryContainer*   equipped,
        TaskHelper            helper
    )
    {
        PrepareSplitEquip(module, equipped, out var hasStage1ArmoryChanges);

        if (!hasStage1ArmoryChanges && pendingUpgrades.Count == 0)
        {
            module->Clear();
            Finish(OperationState.Succeeded);
            return;
        }

        if (hasStage1ArmoryChanges)
        {
            equipRequested = true;
            InvokeOriginalEquip(module);
            helper.Enqueue(ConfirmStage1Equipment);
        }
        else
        {
            module->Clear();
        }

        if (pendingUpgrades.Count > 0)
            helper.Enqueue(ProcessInventoryUpgrades, timeoutMS: 30_000);
    }

    private void PrepareSplitEquip
    (
        RecommendEquipModule* module,
        InventoryContainer*   equipped,
        out bool              hasStage1ArmoryChanges
    )
    {
        hasStage1ArmoryChanges = false;
        pendingUpgrades.Clear();
        Array.Clear(stage1Targets);
        Array.Clear(stage1UnequipTargets);

        var bagBlockedSlots = new bool[EQUIPMENT_SLOT_COUNT];
        var unblockedByBagSlots = new bool[EQUIPMENT_SLOT_COUNT];
        CollectBagBlockingRelations(module, equipped, bagBlockedSlots, unblockedByBagSlots);

        var keepCurrentInStage1 = new bool[EQUIPMENT_SLOT_COUNT];
        foreach (var slot in Stage2SlotOrder)
        {
            var rec = module->RecommendedItems[slot].Value;
            var cur = equipped->GetInventorySlot(slot);
            var recHasItem = rec != null && rec->GetItemId() != 0;
            var curHasItem = cur != null && cur->GetItemId() != 0;

            if (recHasItem && Inventories.Player.Contains(rec->GetInventoryType()))
            {
                pendingUpgrades.Enqueue(new(rec->GetInventoryType(), rec->GetSlot(), (ushort)slot, CaptureIdentity(rec)));
                keepCurrentInStage1[slot] = true;
                continue;
            }

            if (recHasItem && rec->GetInventoryType() != InventoryType.EquippedItems)
            {
                if (unblockedByBagSlots[slot])
                {
                    pendingUpgrades.Enqueue(new(rec->GetInventoryType(), rec->GetSlot(), (ushort)slot, CaptureIdentity(rec)));
                    keepCurrentInStage1[slot] = true;
                }
                else
                {
                    stage1Targets[slot] = CaptureIdentity(rec);
                    hasStage1ArmoryChanges = true;
                }
                continue;
            }

            if (!recHasItem && curHasItem)
            {
                if (bagBlockedSlots[slot])
                {
                    keepCurrentInStage1[slot] = true;
                }
                else
                {
                    stage1UnequipTargets[slot] = true;
                    hasStage1ArmoryChanges = true;
                }
            }
        }

        var soulRec = module->RecommendedItems[SOUL_CRYSTAL_SLOT].Value;
        if (soulRec != null && soulRec->GetItemId() != 0 &&
            soulRec->GetInventoryType() != InventoryType.EquippedItems &&
            !Inventories.Player.Contains(soulRec->GetInventoryType()))
        {
            stage1Targets[SOUL_CRYSTAL_SLOT] = CaptureIdentity(soulRec);
            hasStage1ArmoryChanges = true;
        }

        if (!hasStage1ArmoryChanges)
            return;

        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            if (keepCurrentInStage1[slot])
                RestoreSlotToCurrentEquipped(module, equipped, slot);
        }
    }

    private void TrySelectBetterInventoryItem
    (
        InventoryItem** recommendedItems,
        byte            equipSlotIndex,
        byte            race,
        byte            sex,
        ushort          level,
        byte            classJobID,
        byte            grandCompany,
        byte            pvpRank,
        byte            useSubStatCategory2
    )
    {
        if (equipSlotIndex >= EQUIPMENT_SLOT_COUNT || equipSlotIndex is WAIST_SLOT or SOUL_CRYSTAL_SLOT)
            return;

        var targetSlotPtr = recommendedItems[equipSlotIndex];
        if (targetSlotPtr == null)
            return;

        var inventory = InventoryManager.Instance();
        var equipped = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (inventory == null || equipped == null || !equipped->IsLoaded || equipped->Size < EQUIPMENT_SLOT_COUNT)
            return;

        var compareType = useSubStatCategory2 != 0
            ? SUB_STAT_CATEGORY_2_COMPARE_TYPE
            : ExpansionRecommendEquipModule.GetEquipCompareType(equipSlotIndex, classJobID);

        var bestItem = targetSlotPtr->GetItemId() != 0 ? targetSlotPtr : null;
        var bestRow = bestItem != null ? ExdModule.GetItemRowById(bestItem->GetItemId()) : null;
        int bestPrimary = 0, bestSecondary = 0, bestTertiary = 0;
        if (bestItem != null)
        {
            ExpansionRecommendEquipModule.CalcEquipScore(
                &bestPrimary, &bestSecondary, &bestTertiary, compareType, classJobID, bestItem, bestRow);
        }

        var emptyBagSlots = (int)inventory->GetEmptySlotsInBag();
        var isRing = equipSlotIndex is RING_LEFT_SLOT or RING_RIGHT_SLOT;
        InventoryItem* winningBagItem = null;

        foreach (var containerType in Inventories.Player)
        {
            var container = inventory->GetInventoryContainer(containerType);
            if (container == null || !container->IsLoaded)
                continue;

            for (var index = 0; index < container->Size; index++)
            {
                var item = container->GetInventorySlot(index);
                if (item == null || item->IsSymbolic || item->IsEmpty() || item->IsCollectable())
                    continue;

                var itemID = item->GetItemId();
                if (itemID == 0)
                    continue;

                var baseID = item->GetBaseItemId();
                if (!LuminaGetter.TryGetRow<Item>(baseID, out var data) || data.EquipSlotCategory.RowId == 0)
                    continue;

                var category = data.EquipSlotCategory.Value;
                if (!MatchesEquipSlot(category, equipSlotIndex))
                    continue;

                if (isRing && IsRingSelectedInOtherSlot(recommendedItems, equipSlotIndex, item, baseID, data.IsUnique))
                    continue;

                var itemRow = ExdModule.GetItemRowById(itemID);
                if (itemRow == null)
                    continue;

                if (InventoryManager.CanEquip(itemID, race, sex, level, classJobID, grandCompany, pvpRank, itemRow) != 0)
                    continue;

                if (CountOccupiedBlockedSlots(category, equipSlotIndex, equipped) > emptyBagSlots)
                    continue;

                int candPrimary = 0, candSecondary = 0, candTertiary = 0;
                ExpansionRecommendEquipModule.CalcEquipScore(
                    &candPrimary, &candSecondary, &candTertiary, compareType, classJobID, item, itemRow);

                if (!IsCandidateBetter(
                        equipSlotIndex, classJobID, recommendedItems, compareType,
                        bestItem, bestRow, bestPrimary, bestSecondary, bestTertiary,
                        item, itemRow, candPrimary, candSecondary, candTertiary, category))
                    continue;

                bestItem = item;
                bestRow = itemRow;
                bestPrimary = candPrimary;
                bestSecondary = candSecondary;
                bestTertiary = candTertiary;
                winningBagItem = item;
            }
        }

        if (winningBagItem == null)
            return;

        targetSlotPtr->Copy(winningBagItem);
        targetSlotPtr->SetInventoryType(winningBagItem->GetInventoryType());
        targetSlotPtr->SetSlot(winningBagItem->GetSlot());
    }

    private bool IsCandidateBetter
    (
        byte              equipSlotIndex,
        byte              classJobID,
        InventoryItem**   recommendedItems,
        int               compareType,
        InventoryItem*    currentBest,
        void*             currentBestRow,
        int               currentPrimary,
        int               currentSecondary,
        int               currentTertiary,
        InventoryItem*    candidate,
        void*             candidateRow,
        int               candidatePrimary,
        int               candidateSecondary,
        int               candidateTertiary,
        EquipSlotCategory candidateCategory
    )
    {
        if (compareEquipCandidate is { } compare)
        {
            return compare(
                equipSlotIndex, classJobID, recommendedItems, compareType,
                currentBest, currentBestRow, currentPrimary, currentSecondary, currentTertiary,
                candidate, candidateRow, candidatePrimary, candidateSecondary, candidateTertiary) != 0;
        }

        if (currentBest == null || currentBest->GetItemId() == 0)
            return true;

        if (!LuminaGetter.TryGetRow<Item>(currentBest->GetBaseItemId(), out var bestData) ||
            bestData.EquipSlotCategory.RowId != candidateCategory.RowId)
            return false;

        var primaryCmp = ((uint)candidatePrimary).CompareTo((uint)currentPrimary);
        if (primaryCmp != 0)
            return primaryCmp > 0;

        var secondaryCmp = ((uint)candidateSecondary).CompareTo((uint)currentSecondary);
        if (secondaryCmp != 0)
            return secondaryCmp > 0;

        var tertiaryCmp = ((uint)candidateTertiary).CompareTo((uint)currentTertiary);
        if (tertiaryCmp != 0)
            return tertiaryCmp > 0;

        return equipSlotIndex != SOUL_CRYSTAL_SLOT &&
               currentBest->GetSpiritbondOrCollectability() == 0 &&
               candidate->GetSpiritbondOrCollectability() != 0;
    }

    private bool ShouldIncludeInventoryInRecommendation(InventoryItem** recommendedItems)
    {
        var module = RecommendEquipModule.Instance();
        if (module == null || module->IsSetupForDifferentClassJob)
            return false;

        if (recommendedItems != (InventoryItem**)Unsafe.AsPointer(ref module->RecommendedItems[0]))
            return false;

        if (!access.CanUsePrivateFeature(out _))
            return false;

        if (IsBusy)
            return includeInventory;

        return config.EquipFromInventory && !operation.IsCoordinatorBusy && IsPlayerRecommendEquipWindowOpen();
    }

    private void InvokeOriginalEquip(RecommendEquipModule* module)
    {
        var hook = EquipRecommendedGearHook;
        if (hook is null)
            return;

        reenteringNativeEquip = true;
        try
        {
            hook.Original(module);
        }
        finally
        {
            reenteringNativeEquip = false;
        }
    }

    private bool ValidateRequest()
    {
        if (!IsBusy)
            return false;
        if (operation.Validate(out var error, allowMounted: allowMountedOperation))
            return true;
        FinishUnknown(error);
        return false;
    }

    private void FinishUnknown(string error) =>
        Finish(equipRequested ? OperationState.Unconfirmed : OperationState.Failed, error);

    private void Finish(OperationState state, string error = "")
    {
        taskHelper?.Abort();
        operation.Complete(state, error);
        Array.Clear(stage1Targets);
        Array.Clear(stage1UnequipTargets);
        pendingUpgrades.Clear();
        activeUpgrade = null;
        includeInventory = false;
        allowMountedOperation = false;
    }

    private bool MatchesStage1Targets(InventoryContainer* equipped)
    {
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            var current = equipped->GetInventorySlot(slot);
            if (stage1UnequipTargets[slot])
            {
                if (current != null && current->GetItemId() != 0)
                    return false;
                continue;
            }
            if (stage1Targets[slot] is not { } target)
                continue;
            if (current == null || CaptureIdentity(current) != target)
                return false;
        }
        return true;
    }

    private static void CollectBagBlockingRelations
    (
        RecommendEquipModule* module,
        InventoryContainer*   equipped,
        bool[]                bagBlockedSlots,
        bool[]                unblockedByBagSlots
    )
    {
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            if (slot is WAIST_SLOT or SOUL_CRYSTAL_SLOT)
                continue;

            var rec = module->RecommendedItems[slot].Value;
            if (rec == null || rec->GetItemId() == 0 || !Inventories.Player.Contains(rec->GetInventoryType()))
                continue;

            if (LuminaGetter.TryGetRow<Item>(rec->GetBaseItemId(), out var recData) &&
                recData.EquipSlotCategory.RowId != 0)
                MarkBlockedSlots(recData.EquipSlotCategory.Value, bagBlockedSlots);

            var cur = equipped == null ? null : equipped->GetInventorySlot(slot);
            if (cur != null && cur->GetItemId() != 0 &&
                LuminaGetter.TryGetRow<Item>(cur->GetBaseItemId(), out var curData) &&
                curData.EquipSlotCategory.RowId != 0)
                MarkBlockedSlots(curData.EquipSlotCategory.Value, unblockedByBagSlots);
        }
    }

    private static void RestoreInventoryDependentSlots(RecommendEquipModule* module, InventoryContainer* equipped)
    {
        var bagBlockedSlots = new bool[EQUIPMENT_SLOT_COUNT];
        var unblockedByBagSlots = new bool[EQUIPMENT_SLOT_COUNT];
        CollectBagBlockingRelations(module, equipped, bagBlockedSlots, unblockedByBagSlots);

        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            var rec = module->RecommendedItems[slot].Value;
            var isBagItem = rec != null && rec->GetItemId() != 0 && Inventories.Player.Contains(rec->GetInventoryType());
            if (isBagItem || bagBlockedSlots[slot] || unblockedByBagSlots[slot])
                RestoreSlotToCurrentEquipped(module, equipped, slot);
        }
    }

    private static void RestoreSlotToCurrentEquipped
    (
        RecommendEquipModule* module,
        InventoryContainer*   equipped,
        int                   slot
    )
    {
        var rec = module->RecommendedItems[slot].Value;
        if (rec == null)
            return;

        var cur = equipped == null ? null : equipped->GetInventorySlot(slot);
        if (cur != null && cur->GetItemId() != 0)
        {
            rec->Copy(cur);
            rec->SetInventoryType(InventoryType.EquippedItems);
            rec->SetSlot((ushort)slot);
        }
        else
        {
            rec->Clear();
            rec->SetInventoryType(InventoryType.Invalid);
            rec->SetSlot(0);
        }
    }

    private static bool HasInventoryRecommendation(RecommendEquipModule* module)
    {
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            var rec = module->RecommendedItems[slot].Value;
            if (rec != null && rec->GetItemId() != 0 && Inventories.Player.Contains(rec->GetInventoryType()))
                return true;
        }
        return false;
    }

    private static bool HasAnyStage1Change(RecommendEquipModule* module, InventoryContainer* equipped)
    {
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            if (slot == WAIST_SLOT)
                continue;

            var rec = module->RecommendedItems[slot].Value;
            var cur = equipped == null ? null : equipped->GetInventorySlot(slot);
            var recHasItem = rec != null && rec->GetItemId() != 0;
            var curHasItem = cur != null && cur->GetItemId() != 0;

            if (recHasItem && rec->GetInventoryType() != InventoryType.EquippedItems)
                return true;
            if (!recHasItem && curHasItem)
                return true;
        }
        return false;
    }

    private static bool AreRecommendedItemsCurrent(RecommendEquipModule* module, InventoryManager* inventory)
    {
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            var rec = module->RecommendedItems[slot].Value;
            if (rec == null || rec->GetItemId() == 0)
                continue;

            var container = inventory->GetInventoryContainer(rec->GetInventoryType());
            if (container == null || !container->IsLoaded)
                continue;

            var actual = container->GetInventorySlot(rec->GetSlot());
            if (actual != null && !rec->EqualTo(actual))
                return false;
        }
        return true;
    }

    private static bool IsRingSelectedInOtherSlot
    (
        InventoryItem** recommendedItems,
        byte            equipSlotIndex,
        InventoryItem*  candidate,
        uint            baseID,
        bool            isUnique
    )
    {
        var otherSlot = equipSlotIndex == RING_LEFT_SLOT ? RING_RIGHT_SLOT : RING_LEFT_SLOT;
        var other = recommendedItems[otherSlot];
        if (other == null || other->GetItemId() == 0)
            return false;

        if (other->GetInventoryType() == candidate->GetInventoryType() &&
            other->GetSlot() == candidate->GetSlot())
            return true;

        return isUnique && other->GetBaseItemId() == baseID;
    }

    private static int CountOccupiedBlockedSlots
    (
        EquipSlotCategory   category,
        byte                equipSlotIndex,
        InventoryContainer* equipped
    )
    {
        var count = 0;
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            if (slot == equipSlotIndex || !BlocksSlot(category, slot))
                continue;
            var cur = equipped->GetInventorySlot(slot);
            if (cur != null && cur->GetItemId() != 0)
                count++;
        }
        return count;
    }

    private static void MarkBlockedSlots(EquipSlotCategory category, bool[] blockedSlots)
    {
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
            if (BlocksSlot(category, slot))
                blockedSlots[slot] = true;
    }

    private static bool BlocksSlot(EquipSlotCategory category, int slot) => slot switch
    {
        OFF_HAND_SLOT => category.OffHand < 0,
        2 => category.Head < 0,
        3 => category.Body < 0,
        4 => category.Gloves < 0,
        6 => category.Legs < 0,
        7 => category.Feet < 0,
        _ => false
    };

    private static bool MatchesEquipSlot(EquipSlotCategory category, byte equipSlotIndex) => equipSlotIndex switch
    {
        MAIN_HAND_SLOT => category.MainHand > 0,
        OFF_HAND_SLOT => category.OffHand > 0,
        2 => category.Head > 0,
        3 => category.Body > 0,
        4 => category.Gloves > 0,
        6 => category.Legs > 0,
        7 => category.Feet > 0,
        8 => category.Ears > 0,
        9 => category.Neck > 0,
        10 => category.Wrists > 0,
        RING_LEFT_SLOT or RING_RIGHT_SLOT => category.FingerL > 0 || category.FingerR > 0,
        _ => false
    };

    private static bool HasPendingInventoryOperations(InventoryManager* manager)
    {
        foreach (ref var operation in manager->PendingOperations)
            if (!operation.IsEmpty)
                return true;
        return false;
    }

    private static bool RecommendationInUse()
    {
        var module = RecommendEquipModule.Instance();
        return module != null && module->IsUpdating || RecommendationWindowOpen();
    }

    private static bool RecommendationWindowOpen()
    {
        var agentModule = AgentModule.Instance();
        var agent = agentModule == null ? null : agentModule->GetAgentByInternalId(AgentId.RecommendEquip);
        return agent != null && agent->IsAgentActive();
    }

    private static bool IsPlayerRecommendEquipWindowOpen()
    {
        var agentModule = AgentModule.Instance();
        var agent = agentModule == null ? null : agentModule->GetAgentByInternalId(AgentId.RecommendEquip);
        if (agent == null || !agent->IsAgentActive())
            return false;

        var recommendAgent = (ExpansionAgentRecommendEquip*)agent;
        return recommendAgent->TargetContainer == InventoryType.EquippedItems;
    }

    private static EquipmentIdentity CaptureIdentity(InventoryItem* item)
    {
        ulong materiaIDs = 0;
        ulong materiaGrades = 0;
        for (byte index = 0; index < 5; index++)
        {
            if (index < 4)
                materiaIDs |= (ulong)item->GetMateriaId(index) << (index * 16);
            materiaGrades |= (ulong)item->GetMateriaGrade(index) << (index * 8);
        }
        return new(
            item->GetItemId(), item->GetFlags(), item->GetCrafterContentId(),
            item->GetCondition(), item->GetSpiritbondOrCollectability(), item->GetGlamourId(),
            materiaIDs, item->GetMateriaId(4), materiaGrades,
            (ushort)(item->GetStain(0) | item->GetStain(1) << 8));
    }

    public sealed class Settings
    {
        public bool EquipFromInventory = true;
    }

    private readonly record struct InventoryUpgrade
    (
        InventoryType     SourceContainer,
        ushort            SourceSlot,
        ushort            TargetSlot,
        EquipmentIdentity Identity
    );

    private readonly record struct EquipmentIdentity
    (
        uint                    ItemID,
        InventoryItem.ItemFlags Flags,
        ulong                   CrafterContentID,
        ushort                  Condition,
        ushort                  Spiritbond,
        uint                    GlamourID,
        ulong                   MateriaIDs,
        ushort                  LastMateriaID,
        ulong                   MateriaGrades,
        ushort                  Stains
    );

    #region 常量

    private const int EQUIPMENT_SLOT_COUNT = 14;
    private const int MAIN_HAND_SLOT = 0;
    private const int OFF_HAND_SLOT = 1;
    private const int WAIST_SLOT = 5;
    private const int RING_LEFT_SLOT = 11;
    private const int RING_RIGHT_SLOT = 12;
    private const int SOUL_CRYSTAL_SLOT = 13;
    private const int SUB_STAT_CATEGORY_2_COMPARE_TYPE = 24;
    private static readonly int[] Stage2SlotOrder = [0, 1, 3, 2, 4, 6, 7, 8, 9, 10, 11, 12];

    #endregion
}
