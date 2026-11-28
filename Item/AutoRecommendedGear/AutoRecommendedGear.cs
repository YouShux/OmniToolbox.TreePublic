using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Equipment;
using OmniToolbox.Notifications;
using OmniToolbox.Operations;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoRecommendedGear
(
    AutoRecommendedGear.Settings  config,
    IFeatureAccess                access,
    EquipmentOperationCoordinator coordinator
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

    private readonly EquipmentOperation operation = new(nameof(AutoRecommendedGear), access, coordinator);
    private readonly EquipmentIdentity?[] targets = new EquipmentIdentity?[EQUIPMENT_SLOT_COUNT];
    private readonly Queue<InventoryUpgrade> pendingUpgrades = [];
    private TaskHelper? taskHelper;
    private bool stopping;
    private bool equipRequested;
    private bool includeInventory;
    private PlayerEquipProfile equipProfile;
    private InventoryUpgrade? activeUpgrade;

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
        taskHelper = new()
        {
            RetryIntervalMS = 100,
            TimeoutMS = 15_000
        };
        activation.Add(taskHelper);
        taskHelper.TaskTimeout += _ => FinishUnknown("timeout");
        taskHelper.TaskGetException += _ => FinishUnknown("execution_failed");
        activation.OnStopping(() =>
        {
            stopping = true;
            Finish(OperationState.Cancelled, "module_disabled");
        });
    }

    protected override void OnStop()
    {
        taskHelper = null;
        Array.Clear(targets);
        pendingUpgrades.Clear();
        activeUpgrade = null;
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
        return OmniControls.CheckboxWithHelp(
            $"{label}##autoRecommendedGearEquipFromInventory",
            ref config.EquipFromInventory,
            OmniLoc.Get(this, "EquipFromInventoryHelp"),
            label);
    }

    public override bool ResetSettings()
    {
        if (!config.EquipFromInventory)
            return false;
        config.EquipFromInventory = false;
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
            OmniNotifier.ChatError(OmniLoc.Get(this, "Unavailable"));
        return true;
    }

    public bool TryStart(out string operationID, out string error) =>
        TryStartInternal(false, out operationID, out error);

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
        equipProfile = default;
        activeUpgrade = null;
        pendingUpgrades.Clear();
        Array.Clear(targets);
        try
        {
            helper.Enqueue(BeginRecommendation);
            helper.Enqueue(WaitAndEquip);
            helper.Enqueue(ConfirmEquipment);
            if (includeBagGear)
            {
                helper.Enqueue(PlanInventoryUpgrades);
                helper.Enqueue(ProcessInventoryUpgrades, timeoutMS: 30_000);
            }
        }
        catch
        {
            Finish(OperationState.Failed, "execution_failed");
        }
        return true;
    }

    public OperationSnapshot? GetOperation(string operationID) => operation.Tracker.Get(operationID);

    public bool CancelOperation(string operationID)
    {
        if (!operation.Owns(operationID))
            return false;
        Finish(OperationState.Cancelled, "cancelled");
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
        equipProfile = new(module->Race, module->Sex, module->Level, module->ClassJob, module->GrandCompany, module->PvpRank);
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
            if (item == null || item->GetItemId() == 0)
                continue;
            targets[slot] = CaptureIdentity(item);
            candidateCount++;
        }
        if (candidateCount == 0)
        {
            Finish(OperationState.Failed, "recommendation_unavailable");
            return true;
        }
        if (MatchesTargets(equipped))
        {
            if (!includeInventory)
                Finish(OperationState.Succeeded);
            return true;
        }
        equipRequested = true;
        module->EquipRecommendedGear();
        return true;
    }

    private bool ConfirmEquipment()
    {
        if (!ValidateRequest())
            return true;
        if (RecommendationWindowOpen())
        {
            FinishUnknown("recommendation_busy");
            return true;
        }
        var inventory = InventoryManager.Instance();
        var equipped = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null || !equipped->IsLoaded)
            return false;
        if (!MatchesTargets(equipped))
            return false;
        if (!includeInventory)
            Finish(OperationState.Succeeded);
        return true;
    }

    private bool PlanInventoryUpgrades()
    {
        if (!ValidateRequest())
            return true;
        var inventory = InventoryManager.Instance();
        var equipped = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (inventory == null || equipped == null || !equipped->IsLoaded || equipped->Size < EQUIPMENT_SLOT_COUNT)
        {
            Finish(OperationState.Failed, "inventory_unavailable");
            return true;
        }
        if (HasPendingInventoryOperations(inventory))
            return false;
        if (!LuminaGetter.TryGetRow<ClassJob>(equipProfile.ClassJob, out var job))
        {
            Finish(OperationState.Succeeded);
            return true;
        }

        foreach (var containerType in Inventories.Player)
        {
            var container = inventory->GetInventoryContainer(containerType);
            if (container == null || !container->IsLoaded)
            {
                Finish(OperationState.Failed, "inventory_unavailable");
                return true;
            }
        }

        var emptyBagSlots = (int)inventory->GetEmptySlotsInBag();
        var bagCandidatesBySlot = new List<GearCandidate>[EQUIPMENT_SLOT_COUNT];
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
            bagCandidatesBySlot[slot] = [];

        foreach (var containerType in Inventories.Player)
        {
            var container = inventory->GetInventoryContainer(containerType);
            for (var index = 0; index < container->Size; index++)
            {
                var item = container->GetInventorySlot(index);
                if (item == null || item->IsSymbolic || item->ItemId == 0 ||
                    (item->Flags & InventoryItem.ItemFlags.Collectable) != 0)
                    continue;
                var baseID = item->GetBaseItemId();
                if (!LuminaGetter.TryGetRow<Item>(baseID, out var data) ||
                    data.EquipSlotCategory.RowId == 0 ||
                    data.ClassJobCategory.RowId == 0 ||
                    !data.ClassJobCategory.Value.IsClassJobIn(equipProfile.ClassJob))
                    continue;
                var category = data.EquipSlotCategory.Value;
                if (category.SoulCrystal > 0)
                    continue;
                if (InventoryManager.CanEquip(
                        baseID, equipProfile.Race, equipProfile.Sex, equipProfile.Level,
                        equipProfile.ClassJob, equipProfile.GrandCompany, equipProfile.PvpRank, null) != 0)
                    continue;
                if (category.FingerL > 0 || category.FingerR > 0)
                {
                    var score = ScoreItem(item, data, job, RING_LEFT_SLOT);
                    if (score.IsUsable)
                        bagCandidatesBySlot[RING_LEFT_SLOT].Add(new(containerType, (ushort)index, baseID, data.IsUnique, CaptureIdentity(item), score, category, false));
                    continue;
                }
                var targetSlot = GetPrimaryEquipSlot(category);
                if (targetSlot < 0 || targetSlot == SOUL_CRYSTAL_SLOT)
                    continue;
                var candidateScore = ScoreItem(item, data, job, targetSlot);
                if (!candidateScore.IsUsable)
                    continue;
                bagCandidatesBySlot[targetSlot].Add(new(containerType, (ushort)index, baseID, data.IsUnique, CaptureIdentity(item), candidateScore, category, false));
            }
        }

        var currentEquipped = new GearCandidate?[EQUIPMENT_SLOT_COUNT];
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            if (slot is WAIST_SLOT or SOUL_CRYSTAL_SLOT)
                continue;
            var item = equipped->GetInventorySlot(slot);
            if (item == null || item->ItemId == 0 || !LuminaGetter.TryGetRow<Item>(item->GetBaseItemId(), out var data))
                continue;
            currentEquipped[slot] = new(InventoryType.EquippedItems, (ushort)slot, data.RowId, data.IsUnique,
                CaptureIdentity(item), ScoreItem(item, data, job, slot), data.EquipSlotCategory.Value, true);
        }

        var blockedSlots = new bool[EQUIPMENT_SLOT_COUNT];
        var remainingFreeBagSlots = emptyBagSlots;
        PlanMainAndOffHandUpgrades(job, currentEquipped, bagCandidatesBySlot, blockedSlots, ref remainingFreeBagSlots);
        foreach (var slot in StandardArmorAndAccessorySlots)
        {
            if (blockedSlots[slot])
                continue;
            var best = SelectBestForSlot(slot, currentEquipped, bagCandidatesBySlot[slot], remainingFreeBagSlots);
            if (best is not { } chosen)
                continue;
            if (!chosen.FromEquipped)
            {
                var unequippedExtra = CountOccupiedBlockedSlots(chosen.Category, currentEquipped);
                if (unequippedExtra > remainingFreeBagSlots)
                {
                    if (currentEquipped[slot] is { } fallback)
                        MarkBlockedSlots(fallback.Category, blockedSlots);
                    continue;
                }
                remainingFreeBagSlots -= unequippedExtra;
                pendingUpgrades.Enqueue(new(chosen.Container, chosen.Slot, (ushort)slot, chosen.Identity));
            }
            MarkBlockedSlots(chosen.Category, blockedSlots);
        }

        PlanRingUpgrades(currentEquipped, bagCandidatesBySlot[RING_LEFT_SLOT]);
        if (pendingUpgrades.Count == 0)
            Finish(OperationState.Succeeded);
        return true;
    }

    private void PlanMainAndOffHandUpgrades
    (
        ClassJob              job,
        GearCandidate?[]      currentEquipped,
        List<GearCandidate>[] bagCandidatesBySlot,
        bool[]                blockedSlots,
        ref int               remainingFreeBagSlots
    )
    {
        var isCrafterOrGatherer = job.ClassJobCategory.RowId is 32 or 33 || job.RowId is >= 8 and <= 18;
        if (isCrafterOrGatherer)
        {
            if (SelectBestForSlot(MAIN_HAND_SLOT, currentEquipped, bagCandidatesBySlot[MAIN_HAND_SLOT], remainingFreeBagSlots)
                is { FromEquipped: false } newToolMain)
                pendingUpgrades.Enqueue(new(newToolMain.Container, newToolMain.Slot, MAIN_HAND_SLOT, newToolMain.Identity));
            if (SelectBestForSlot(OFF_HAND_SLOT, currentEquipped, bagCandidatesBySlot[OFF_HAND_SLOT], remainingFreeBagSlots)
                is { FromEquipped: false } newToolOff)
                pendingUpgrades.Enqueue(new(newToolOff.Container, newToolOff.Slot, OFF_HAND_SLOT, newToolOff.Identity));
            return;
        }

        var currentMain = currentEquipped[MAIN_HAND_SLOT];
        var currentOff = currentEquipped[OFF_HAND_SLOT];
        var mainCandidates = new List<GearCandidate>();
        if (currentMain is { } existingMain)
            mainCandidates.Add(existingMain);
        mainCandidates.AddRange(bagCandidatesBySlot[MAIN_HAND_SLOT]);

        var offCandidates = new List<GearCandidate>();
        if (currentOff is { } existingOff)
            offCandidates.Add(existingOff);
        offCandidates.AddRange(bagCandidatesBySlot[OFF_HAND_SLOT]);

        GearCandidate? bestMain = currentMain;
        GearCandidate? bestOff = currentOff;
        var bestCombined = CombineWeaponScore(currentMain, currentOff);

        foreach (var main in mainCandidates)
        {
            var isTwoHanded = main.Category.OffHand < 0;
            if (isTwoHanded)
            {
                if (!main.FromEquipped && currentOff is not null && remainingFreeBagSlots < 1)
                    continue;
                var score = CombineWeaponScore(main, null);
                if (IsBetterWeaponChoice(score, bestCombined, main.FromEquipped, bestMain?.FromEquipped ?? false))
                {
                    bestMain = main;
                    bestOff = null;
                    bestCombined = score;
                }
                continue;
            }

            if (offCandidates.Count == 0)
            {
                var score = CombineWeaponScore(main, null);
                var keepsCurrent = main.FromEquipped && currentOff is null;
                var bestKeepsCurrent = (bestMain?.FromEquipped ?? false) && (bestOff?.FromEquipped ?? currentOff is null);
                if (IsBetterWeaponChoice(score, bestCombined, keepsCurrent, bestKeepsCurrent))
                {
                    bestMain = main;
                    bestOff = null;
                    bestCombined = score;
                }
                continue;
            }

            foreach (var off in offCandidates)
            {
                var score = CombineWeaponScore(main, off);
                var keepsCurrent = main.FromEquipped && off.FromEquipped;
                var bestKeepsCurrent = (bestMain?.FromEquipped ?? false) && (bestOff?.FromEquipped ?? currentOff is null);
                if (IsBetterWeaponChoice(score, bestCombined, keepsCurrent, bestKeepsCurrent))
                {
                    bestMain = main;
                    bestOff = off;
                    bestCombined = score;
                }
            }
        }

        if (bestMain is { FromEquipped: false } newMain)
        {
            if (newMain.Category.OffHand < 0 && currentOff is not null)
                remainingFreeBagSlots--;
            pendingUpgrades.Enqueue(new(newMain.Container, newMain.Slot, MAIN_HAND_SLOT, newMain.Identity));
        }
        blockedSlots[OFF_HAND_SLOT] = bestMain is { Category.OffHand: < 0 };
        if (!blockedSlots[OFF_HAND_SLOT] && bestOff is { FromEquipped: false } newOff)
            pendingUpgrades.Enqueue(new(newOff.Container, newOff.Slot, OFF_HAND_SLOT, newOff.Identity));
    }

    private void PlanRingUpgrades(GearCandidate?[] currentEquipped, List<GearCandidate> bagRings)
    {
        if (bagRings.Count == 0)
            return;
        var allRings = new List<GearCandidate>(bagRings.Count + 2);
        if (currentEquipped[RING_LEFT_SLOT] is { } leftRing)
            allRings.Add(leftRing);
        if (currentEquipped[RING_RIGHT_SLOT] is { } rightRing)
            allRings.Add(rightRing);
        allRings.AddRange(bagRings);
        allRings.Sort(static (left, right) =>
        {
            var scoreCmp = right.Score.CompareTo(left.Score);
            if (scoreCmp != 0)
                return scoreCmp;
            return right.FromEquipped.CompareTo(left.FromEquipped);
        });

        if (allRings.Count == 0)
            return;
        var first = allRings[0];
        GearCandidate? second = null;
        for (var index = 1; index < allRings.Count; index++)
        {
            var candidate = allRings[index];
            if (candidate.Container == first.Container && candidate.Slot == first.Slot)
                continue;
            if ((first.IsUnique || candidate.IsUnique) && candidate.ItemID == first.ItemID)
                continue;
            second = candidate;
            break;
        }

        GearCandidate? targetLeft = null;
        GearCandidate? targetRight = null;
        if (first.FromEquipped)
        {
            if (first.Slot == RING_LEFT_SLOT)
                targetLeft = first;
            else
                targetRight = first;
        }
        if (second is { FromEquipped: true } equippedSecond)
        {
            if (equippedSecond.Slot == RING_LEFT_SLOT && targetLeft is null)
                targetLeft = equippedSecond;
            else if (equippedSecond.Slot == RING_RIGHT_SLOT && targetRight is null)
                targetRight = equippedSecond;
        }

        if (!first.FromEquipped)
        {
            if (first.IsUnique && currentEquipped[RING_RIGHT_SLOT]?.ItemID == first.ItemID && targetRight is null)
                targetRight = first;
            else if (first.IsUnique && currentEquipped[RING_LEFT_SLOT]?.ItemID == first.ItemID && targetLeft is null)
                targetLeft = first;
            else if (targetLeft is null)
                targetLeft = first;
            else
                targetRight = first;
        }
        if (second is { FromEquipped: false } bagSecond)
        {
            if (bagSecond.IsUnique && currentEquipped[RING_RIGHT_SLOT]?.ItemID == bagSecond.ItemID && targetRight is null)
                targetRight = bagSecond;
            else if (bagSecond.IsUnique && currentEquipped[RING_LEFT_SLOT]?.ItemID == bagSecond.ItemID && targetLeft is null)
                targetLeft = bagSecond;
            else if (targetLeft is null)
                targetLeft = bagSecond;
            else if (targetRight is null)
                targetRight = bagSecond;
        }

        if (targetLeft is { FromEquipped: false } equipLeft)
            pendingUpgrades.Enqueue(new(equipLeft.Container, equipLeft.Slot, RING_LEFT_SLOT, equipLeft.Identity));
        if (targetRight is { FromEquipped: false } equipRight)
            pendingUpgrades.Enqueue(new(equipRight.Container, equipRight.Slot, RING_RIGHT_SLOT, equipRight.Identity));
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

    private static GearCandidate? SelectBestForSlot
    (
        int                 slot,
        GearCandidate?[]    currentEquipped,
        List<GearCandidate> candidates,
        int                 remainingFreeBagSlots
    )
    {
        var current = currentEquipped[slot];
        if (candidates.Count == 0)
            return current;
        var best = current;
        var bestBaseline = current?.Score ?? default;
        foreach (var candidate in candidates)
        {
            var extraBlocked = CountOccupiedBlockedSlots(candidate.Category, currentEquipped);
            if (extraBlocked > remainingFreeBagSlots)
                continue;
            var baseline = bestBaseline;
            if (extraBlocked > 0)
                baseline = CombineBlockedBaseline(slot, candidate.Category, currentEquipped);
            if (candidate.Score.CompareTo(baseline) > 0 &&
                (best is null || best.Value.FromEquipped || candidate.Score.CompareTo(best.Value.Score) > 0))
                best = candidate;
        }
        return best;
    }

    private static GearScore CombineBlockedBaseline(int slot, EquipSlotCategory category, GearCandidate?[] currentEquipped)
    {
        var score = currentEquipped[slot]?.Score ?? default;
        for (var index = 0; index < EQUIPMENT_SLOT_COUNT; index++)
        {
            if (index == slot || !BlocksSlot(category, index) || currentEquipped[index] is not { } blocked)
                continue;
            score = score.Add(blocked.Score);
        }
        return score;
    }

    private static int CountOccupiedBlockedSlots(EquipSlotCategory category, GearCandidate?[] currentEquipped)
    {
        var count = 0;
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
            if (BlocksSlot(category, slot) && currentEquipped[slot] is not null)
                count++;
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

    private static int GetPrimaryEquipSlot(EquipSlotCategory category)
    {
        if (category.MainHand > 0) return MAIN_HAND_SLOT;
        if (category.OffHand > 0) return OFF_HAND_SLOT;
        if (category.Head > 0) return 2;
        if (category.Body > 0) return 3;
        if (category.Gloves > 0) return 4;
        if (category.Legs > 0) return 6;
        if (category.Feet > 0) return 7;
        if (category.Ears > 0) return 8;
        if (category.Neck > 0) return 9;
        if (category.Wrists > 0) return 10;
        if (category.FingerL > 0 || category.FingerR > 0) return RING_LEFT_SLOT;
        if (category.SoulCrystal > 0) return SOUL_CRYSTAL_SLOT;
        return -1;
    }

    private static GearScore ScoreItem(InventoryItem* invItem, Item data, ClassJob job, int slot)
    {
        var isHQ = (invItem->Flags & InventoryItem.ItemFlags.HighQuality) != 0;
        var isCrafter = job.ClassJobCategory.RowId == 33 || job.RowId is >= 8 and <= 15;
        var isGatherer = job.ClassJobCategory.RowId == 32 || job.RowId is >= 16 and <= 18;
        var isTank = job.Role == 1;
        var isMagic = job.PrimaryStat is 4 or 5;

        int GetStat(byte paramID)
        {
            var total = 0;
            for (var index = 0; index < data.BaseParam.Count; index++)
                if (data.BaseParam[index].RowId == paramID)
                    total += data.BaseParamValue[index];
            if (isHQ)
                for (var index = 0; index < data.BaseParamSpecial.Count; index++)
                    if (data.BaseParamSpecial[index].RowId == paramID)
                        total += data.BaseParamValueSpecial[index];
            return total;
        }

        int GetSpecial(byte paramID)
        {
            if (!isHQ)
                return 0;
            var total = 0;
            for (var index = 0; index < data.BaseParamSpecial.Count; index++)
                if (data.BaseParamSpecial[index].RowId == paramID)
                    total += data.BaseParamValueSpecial[index];
            return total;
        }

        var weaponDamage = isMagic
            ? data.DamageMag + GetSpecial(13)
            : data.DamagePhys + GetSpecial(12);
        var totalDefense = data.DefensePhys + data.DefenseMag + GetSpecial(21) + GetSpecial(24);
        var block = data.Block + data.BlockRate + totalDefense;
        var vitality = GetStat(3);
        var primaryStat = isCrafter
            ? GetStat(70) + GetStat(71)
            : isGatherer
                ? GetStat(72) + GetStat(73)
                : job.PrimaryStat != 0
                    ? GetStat(job.PrimaryStat)
                    : 0;
        var secondaryUtility = isCrafter ? GetStat(11) : isGatherer ? GetStat(10) : vitality;
        var itemLevel = (int)data.LevelItem.RowId;
        var hqRank = isHQ ? 1 : 0;

        if (slot == MAIN_HAND_SLOT)
        {
            return isCrafter || isGatherer
                ? new(primaryStat, secondaryUtility, itemLevel, 0, hqRank)
                : new(weaponDamage, primaryStat, itemLevel, secondaryUtility, hqRank);
        }

        if (slot == OFF_HAND_SLOT)
        {
            return isCrafter || isGatherer
                ? new(primaryStat, secondaryUtility, itemLevel, 0, hqRank)
                : new(block, primaryStat, itemLevel, secondaryUtility, hqRank);
        }

        if (slot is 2 or 3 or 4 or 6 or 7)
        {
            if (isCrafter || isGatherer)
                return new(primaryStat, secondaryUtility, itemLevel, 0, hqRank);
            if (isTank)
                return new(primaryStat > 0 ? totalDefense : 0, primaryStat, totalDefense, itemLevel, hqRank);
            return new(primaryStat, itemLevel, totalDefense, vitality, hqRank);
        }

        return new(primaryStat, secondaryUtility, itemLevel, 0, hqRank);
    }

    private static GearScore CombineWeaponScore(GearCandidate? main, GearCandidate? off)
    {
        if (main is null && off is null)
            return default;
        if (main is null)
            return off!.Value.Score;
        if (off is null)
            return main.Value.Score;
        return new(
            main.Value.Score.Tier1,
            main.Value.Score.Tier2 + off.Value.Score.Tier2,
            main.Value.Score.Tier3 + off.Value.Score.Tier1,
            main.Value.Score.Tier4 + off.Value.Score.Tier4,
            Math.Max(main.Value.Score.Tier5, off.Value.Score.Tier5));
    }

    private static bool IsBetterWeaponChoice(GearScore candidate, GearScore best, bool candidateKeepsCurrent, bool bestKeepsCurrent)
    {
        var cmp = candidate.CompareTo(best);
        return cmp > 0 || cmp == 0 && candidateKeepsCurrent && !bestKeepsCurrent;
    }

    private static bool HasPendingInventoryOperations(InventoryManager* manager)
    {
        foreach (ref var operation in manager->PendingOperations)
            if (!operation.IsEmpty)
                return true;
        return false;
    }

    private bool ValidateRequest()
    {
        if (!IsBusy)
            return false;
        if (operation.Validate(out var error))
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
        Array.Clear(targets);
        pendingUpgrades.Clear();
        activeUpgrade = null;
        includeInventory = false;
    }

    private bool MatchesTargets(InventoryContainer* equipped)
    {
        for (var slot = 0; slot < EQUIPMENT_SLOT_COUNT; slot++)
        {
            if (targets[slot] is not { } target)
                continue;
            var current = equipped->GetInventorySlot(slot);
            if (current == null || CaptureIdentity(current) != target)
                return false;
        }
        return true;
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
        public bool EquipFromInventory;
    }

    private readonly record struct PlayerEquipProfile
    (
        byte   Race,
        byte   Sex,
        ushort Level,
        byte   ClassJob,
        byte   GrandCompany,
        byte   PvpRank
    );

    private readonly record struct GearScore(int Tier1, int Tier2, int Tier3, int Tier4, int Tier5)
        : IComparable<GearScore>
    {
        internal bool IsUsable => Tier1 > 0 || Tier2 > 0 || Tier3 > 0;

        internal GearScore Add(GearScore other) =>
            new(Tier1 + other.Tier1, Tier2 + other.Tier2, Tier3 + other.Tier3, Tier4 + other.Tier4, Tier5 + other.Tier5);

        public int CompareTo(GearScore other)
        {
            var cmp = Tier1.CompareTo(other.Tier1);
            if (cmp != 0) return cmp;
            cmp = Tier2.CompareTo(other.Tier2);
            if (cmp != 0) return cmp;
            cmp = Tier3.CompareTo(other.Tier3);
            if (cmp != 0) return cmp;
            cmp = Tier4.CompareTo(other.Tier4);
            return cmp != 0 ? cmp : Tier5.CompareTo(other.Tier5);
        }
    }

    private readonly record struct GearCandidate
    (
        InventoryType     Container,
        ushort            Slot,
        uint              ItemID,
        bool              IsUnique,
        EquipmentIdentity Identity,
        GearScore         Score,
        EquipSlotCategory Category,
        bool              FromEquipped
    );

    private readonly record struct InventoryUpgrade
    (
        InventoryType     SourceContainer,
        ushort            SourceSlot,
        ushort            TargetSlot,
        EquipmentIdentity Identity
    );

    private readonly record struct EquipmentIdentity
    (
        uint ItemID,
        InventoryItem.ItemFlags Flags,
        ulong CrafterContentID,
        ushort Condition,
        ushort Spiritbond,
        uint GlamourID,
        ulong MateriaIDs,
        ushort LastMateriaID,
        ulong MateriaGrades,
        ushort Stains
    );

    #region 常量

    private const int EQUIPMENT_SLOT_COUNT = 14;
    private const int MAIN_HAND_SLOT = 0;
    private const int OFF_HAND_SLOT = 1;
    private const int WAIST_SLOT = 5;
    private const int RING_LEFT_SLOT = 11;
    private const int RING_RIGHT_SLOT = 12;
    private const int SOUL_CRYSTAL_SLOT = 13;
    private static readonly int[] StandardArmorAndAccessorySlots = [3, 2, 4, 6, 7, 8, 9, 10];

    #endregion
}
