using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Equipment;
using OmniToolbox.Notifications;
using OmniToolbox.Operations;
using TreeTools.Threading;
using Item = Lumina.Excel.Sheets.Item;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoMateriaExtraction : OmniModuleBase, IMateriaExtractionService
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        RequiresPrivateProvider = true,
        Commands =
        [
            new("CommandDescription", OmniCommandCatalog.Format("extractmateria"))
        ]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoMateriaExtractionTitle",
            ["Description"] = "AutoMateriaExtractionDescription",
            ["CommandDescription"] = "Command.extractmateria.Description",
            ["equipped"] = "Feature.AutoMateriaExtraction.Equipped",
            ["armory"] = "Feature.AutoMateriaExtraction.Armory",
            ["inventory"] = "Feature.AutoMateriaExtraction.Inventory",
            ["Unavailable"] = "Feature.Equipment.Unavailable"
        });

    private readonly Settings config;
    private readonly IFeatureAccess access;
    private readonly EquipmentOperation operation;
    private readonly Queue<Candidate> candidates = [];
    private TaskHelper? tasks;
    private Candidate? pending;
    private bool submitted;
    private bool extractedAny;
    private bool autoTriggered;
    private bool wasInDuty;
    private long submittedAt;
    private long rejectSinceTick;
    private long idleSinceTick;
    private long autoCooldownUntilTick;

    public AutoMateriaExtraction(Settings config, IFeatureAccess access, EquipmentOperationCoordinator coordinator)
    {
        this.config = config;
        this.access = access;
        operation = new(nameof(AutoMateriaExtraction), access, coordinator);
    }

    public Func<bool>? IsAutomationRunning { get; set; }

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
        tasks = new() { RetryIntervalMS = 100, TimeoutMS = 600_000 };
        activation.Add(tasks);
        tasks.TaskTimeout += _ => Finish(submitted ? OperationState.Unconfirmed : OperationState.Failed, "timeout");
        tasks.TaskGetException += _ => Finish(submitted ? OperationState.Unconfirmed : OperationState.Failed, "execution_failed");
        activation.OnStopping(() => Finish(OperationState.Cancelled, "module_stopping"));
        wasInDuty = EquipmentOperation.IsInDuty();
        rejectSinceTick = 0;
        idleSinceTick = 0;
        autoCooldownUntilTick = 0;
        operation.RegisterAutoParticipant(AUTO_PRIORITY, HasPendingAutoWork);
        activation.OnStopping(() =>
        {
            operation.UnregisterAutoParticipant();
            FrameworkManager.Instance().Unreg(OnAutoUpdate);
        });
        if (!FrameworkManager.Instance().Reg(OnAutoUpdate, AUTO_POLL_INTERVAL_MS))
        {
            operation.UnregisterAutoParticipant();
            throw new InvalidOperationException("AutoMateriaExtraction update registration failed.");
        }
    }

    protected override void OnStop()
    {
        operation.UnregisterAutoParticipant();
        tasks = null;
        wasInDuty = false;
        rejectSinceTick = 0;
        idleSinceTick = 0;
        autoCooldownUntilTick = 0;
        autoTriggered = false;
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
        var changed = false;
        var equippedLabel = OmniLoc.Get(this, "equipped");
        var armoryLabel = OmniLoc.Get(this, "armory");
        var inventoryLabel = OmniLoc.Get(this, "inventory");

        using (ImRaii.Disabled(IsBusy))
        {
            using var table = OmniControls.SettingsTable(
                "##autoMateriaExtractionScopes",
                [
                    OmniControls.MeasureCheckbox(equippedLabel),
                    OmniControls.MeasureCheckbox(armoryLabel),
                    OmniControls.MeasureCheckbox(inventoryLabel)
                ],
                ["##equipped", "##armory", "##inventory"],
                columnsPerRow: 4,
                flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
            if (table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= OmniControls.Checkbox($"{equippedLabel}##autoMateriaExtractionEquipped", ref config.ExtractEquipped);
                ImGui.TableNextColumn();
                changed |= OmniControls.Checkbox($"{armoryLabel}##autoMateriaExtractionArmory", ref config.ExtractArmory);
                ImGui.TableNextColumn();
                changed |= OmniControls.Checkbox($"{inventoryLabel}##autoMateriaExtractionInventory", ref config.ExtractInventory);
            }
        }

        if (changed)
            autoCooldownUntilTick = 0;

        return changed;
    }

    public override bool ResetSettings()
    {
        if (config.ExtractEquipped && config.ExtractArmory && config.ExtractInventory)
            return false;
        config.ExtractEquipped = true;
        config.ExtractArmory = true;
        config.ExtractInventory = true;
        autoCooldownUntilTick = 0;
        return true;
    }

    public override bool TryHandleCommand
    (
        string command,
        string arguments
    )
    {
        if (!string.Equals(command, "extractmateria", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(arguments))
            return false;

        if (!TryStart(config.ExtractEquipped, config.ExtractArmory, config.ExtractInventory, false, out _, out _))
            OmniNotifier.ChatError(OmniLoc.Get(this, "Unavailable"));
        return true;
    }

    public bool TryStart(string scope, out string operationID, out string error)
    {
        operationID = string.Empty;
        switch (scope)
        {
            case "equipped":
                return TryStart(true, false, false, false, out operationID, out error);
            case "armory":
                return TryStart(false, true, false, false, out operationID, out error);
            case "inventory":
                return TryStart(false, false, true, false, out operationID, out error);
            case "all":
                return TryStart(true, true, true, false, out operationID, out error);
            default:
                error = "invalid_scope";
                return false;
        }
    }

    private bool TryStart
    (
        bool       includeEquipped,
        bool       includeArmory,
        bool       includeInventory,
        bool       isAuto,
        out string operationID,
        out string error
    )
    {
        operationID = string.Empty;
        if (!includeEquipped && !includeArmory && !includeInventory)
        {
            error = "invalid_scope";
            return false;
        }
        if (tasks is null || tasks.IsDisposed || tasks.IsBusy ||
            (DalamudServices.ClientState.IsLoggedIn && !IsExtractionUnlocked()))
        {
            error = "module_unavailable";
            return false;
        }
        var materialize = Addons.Materialize;
        var dialog = Addons.MaterializeDialog;
        if ((materialize != null && materialize->IsVisible) || (dialog != null && dialog->IsVisible))
        {
            error = "materialize_busy";
            return false;
        }
        if (!operation.TryBegin(IsEnabled && !Activation.IsStopping, "extractMateria", out operationID, out error))
            return false;
        try
        {
            autoTriggered = isAuto;
            candidates.Clear();
            pending = null;
            submitted = false;
            rejectSinceTick = 0;
            extractedAny = false;
            var inventory = InventoryManager.Instance();
            if (inventory == null)
            {
                Finish(OperationState.Failed, "inventory_unavailable");
                return true;
            }
            foreach (var type in GetContainers(includeEquipped, includeArmory, includeInventory))
            {
                var container = inventory->GetInventoryContainer(type);
                if (container == null || !container->IsLoaded)
                {
                    Finish(OperationState.Failed, "inventory_unavailable");
                    return true;
                }
                for (var slot = 0; slot < container->Size; slot++)
                {
                    var item = container->GetInventorySlot(slot);
                    if (!IsExtractableItem(item))
                        continue;
                    candidates.Enqueue(new(type, slot, item));
                }
            }
            tasks.Enqueue(Process, "extractMateria");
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

    private bool Process()
    {
        if (!operation.Validate(out var error))
        {
            Finish(submitted ? OperationState.Unconfirmed : OperationState.Failed, error);
            return true;
        }
        if (pending is null)
        {
            if (!candidates.TryDequeue(out pending))
            {
                if (extractedAny && !IsExtractSettled())
                    return false;
                Finish(OperationState.Succeeded);
                return true;
            }
        }
        var inventory = InventoryManager.Instance();
        var container = inventory == null ? null : inventory->GetInventoryContainer(pending.Container);
        var item = container == null || !container->IsLoaded ? null : container->GetInventorySlot(pending.Slot);
        if (item == null || !pending.Matches(item))
        {
            Finish(submitted ? OperationState.Unconfirmed : OperationState.Failed, "inventory_changed");
            return true;
        }
        if (item->SpiritbondOrCollectability < 10_000)
        {
            if (!submitted)
            {
                Finish(OperationState.Failed, "inventory_changed");
                return true;
            }
            extractedAny = true;
            pending = null;
            submitted = false;
            rejectSinceTick = 0;
            return false;
        }
        if (submitted)
        {
            if (Environment.TickCount64 - submittedAt >= 15_000)
                Finish(OperationState.Unconfirmed, "extraction_unconfirmed");
            return !IsBusy;
        }
        if (inventory->GetEmptySlotsInBag() == 0)
        {
            Finish(OperationState.Failed, "inventory_full");
            return true;
        }
        if (!IsAbleToExtract())
            return false;
        if (!TrySubmitExtraction(pending))
        {
            var now = Environment.TickCount64;
            if (rejectSinceTick == 0)
                rejectSinceTick = now;
            else if (now - rejectSinceTick >= EXTRACTION_REJECT_TIMEOUT_MS)
                Finish(OperationState.Failed, "extraction_rejected");
            return !IsBusy;
        }
        rejectSinceTick = 0;
        submitted = true;
        submittedAt = Environment.TickCount64;
        return false;
    }

    private void OnAutoUpdate(IFramework framework)
    {
        if (Activation.IsStopping || DalamudServices.IsUnloading || tasks is not { IsDisposed: false, IsBusy: false })
        {
            idleSinceTick = 0;
            return;
        }

        var inDuty = EquipmentOperation.IsInDuty();
        if (inDuty)
        {
            wasInDuty = true;
            idleSinceTick = 0;
            return;
        }

        var now = Environment.TickCount64;
        if (wasInDuty)
        {
            wasInDuty = false;
            autoCooldownUntilTick = 0;
            idleSinceTick = 0;
        }

        if ((!config.ExtractEquipped && !config.ExtractArmory && !config.ExtractInventory) ||
            IsBusy || operation.IsCoordinatorBusy || operation.IsAutoCoolingDown ||
            IsAutomationRunning?.Invoke() == true ||
            !EquipmentOperation.IsIdleForAutomation() ||
            IsEquipmentWindowBusy())
        {
            idleSinceTick = 0;
            return;
        }

        var conditions = Conditions.Instance();
        var inventory = InventoryManager.Instance();
        if (!IsExtractionUnlocked() || conditions == null || !conditions->HasPermission(133) || inventory == null ||
            !HasExtractableCandidate(inventory, config.ExtractEquipped, config.ExtractArmory, config.ExtractInventory))
        {
            idleSinceTick = 0;
            return;
        }

        if (operation.HasHigherPriorityAutoPending(AUTO_PRIORITY))
        {
            idleSinceTick = 0;
            return;
        }

        if (idleSinceTick == 0)
        {
            idleSinceTick = now;
            return;
        }

        if (now - idleSinceTick < AUTO_IDLE_DELAY_MS || now < autoCooldownUntilTick)
            return;

        if (inventory->GetEmptySlotsInBag() == 0)
        {
            autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
            return;
        }

        idleSinceTick = 0;
        if (!TryStart(config.ExtractEquipped, config.ExtractArmory, config.ExtractInventory, true, out _, out _))
            autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
    }

    private bool HasPendingAutoWork()
    {
        if (!IsEnabled || Activation.IsStopping || DalamudServices.IsUnloading ||
            tasks is not { IsDisposed: false, IsBusy: false })
            return false;
        if (EquipmentOperation.IsInDuty() || Environment.TickCount64 < autoCooldownUntilTick)
            return false;
        if ((!config.ExtractEquipped && !config.ExtractArmory && !config.ExtractInventory) ||
            IsEquipmentWindowBusy())
            return false;

        var conditions = Conditions.Instance();
        var inventory = InventoryManager.Instance();
        return IsExtractionUnlocked() && conditions != null && conditions->HasPermission(133) && inventory != null &&
               inventory->GetEmptySlotsInBag() > 0 &&
               HasExtractableCandidate(inventory, config.ExtractEquipped, config.ExtractArmory, config.ExtractInventory);
    }

    private static bool IsEquipmentWindowBusy()
    {
        var materialize = Addons.Materialize;
        var dialog = Addons.MaterializeDialog;
        if ((materialize != null && materialize->IsVisible) || (dialog != null && dialog->IsVisible))
            return true;
        if (Addons.Repair != null && Addons.Repair->IsVisible)
            return true;
        var repairAgent = AgentRepair.Instance();
        return repairAgent != null && repairAgent->RepairAutoAddonId != 0;
    }

    private static bool TrySubmitExtraction(Candidate candidate)
    {
        var conditions = Conditions.Instance();
        if (conditions == null ||
            ActionManager.Instance() == null ||
            DalamudServices.ObjectTable.LocalPlayer is not { IsDead: false, IsCasting: false } player)
            return false;

        MateriaCommand.Extract(candidate.Container, (uint)candidate.Slot);
        if (!UseActionManager.Instance().UseAction(ActionType.Action, EXTRACT_MATERIA_ACTION_ID, player.GameObjectID))
            return false;

        conditions->Occupied39 = true;
        return true;
    }

    private static bool IsAbleToExtract()
    {
        if (!IsExtractSettled() || LocalPlayerState.Instance().IsMoving)
            return false;
        var conditions = Conditions.Instance();
        return conditions != null && conditions->HasPermission(133);
    }

    private static bool IsExtractSettled()
    {
        if (!UIModule.IsScreenReady() || GameState.IsInPVPInstance)
            return false;

        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.Mounted] || condition[ConditionFlag.RidingPillion] ||
            condition[ConditionFlag.Gathering] || condition[ConditionFlag.Crafting] ||
            condition[ConditionFlag.Occupied39] || condition[ConditionFlag.Occupied] ||
            condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.OccupiedInQuestEvent] ||
            condition[ConditionFlag.MeldingMateria] || condition.IsCasting)
            return false;

        if (DalamudServices.ObjectTable.LocalPlayer is not { IsDead: false, IsCasting: false })
            return false;

        var actionManager = ActionManager.Instance();
        return actionManager != null && actionManager->AnimationLock <= 0;
    }

    private static bool IsExtractionUnlocked()
    {
        var uiState = UIState.Instance();
        return uiState != null && uiState->IsUnlockLinkUnlockedOrQuestCompleted(EXTRACT_MATERIA_UNLOCK_LINK);
    }

    private static bool IsExtractableItem(InventoryItem* item) =>
        item != null &&
        !item->IsSymbolic &&
        item->ItemId != 0 &&
        item->SpiritbondOrCollectability >= 10_000 &&
        (item->Flags & InventoryItem.ItemFlags.Collectable) == 0 &&
        LuminaGetter.TryGetRow(item->GetBaseItemId(), out Item row) &&
        row.EquipSlotCategory.RowId != 0 &&
        row.MaterializeType > 0;

    private static bool HasExtractableCandidate
    (
        InventoryManager* inventory,
        bool              includeEquipped,
        bool              includeArmory,
        bool              includeInventory
    )
    {
        foreach (var type in GetContainers(includeEquipped, includeArmory, includeInventory))
        {
            var container = inventory->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded)
                return false;
            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (!IsExtractableItem(item))
                    continue;
                return true;
            }
        }
        return false;
    }

    private void Finish(OperationState state, string error = "")
    {
        var wasAuto = autoTriggered;
        autoTriggered = false;
        tasks?.Abort();
        candidates.Clear();
        pending = null;
        submitted = false;
        rejectSinceTick = 0;
        extractedAny = false;
        if (wasAuto)
        {
            idleSinceTick = 0;
            if (state != OperationState.Succeeded)
                autoCooldownUntilTick = Environment.TickCount64 + AUTO_FAILURE_COOLDOWN_MS;
        }
        operation.Complete(state, error);
    }

    private static IEnumerable<InventoryType> GetContainers
    (
        bool includeEquipped,
        bool includeArmory,
        bool includeInventory
    )
    {
        if (includeEquipped)
            yield return InventoryType.EquippedItems;
        if (includeArmory)
        {
            foreach (var type in Inventories.PlayerWithArmory)
                if (type != InventoryType.EquippedItems &&
                    type != InventoryType.ArmoryWaist &&
                    !Inventories.Player.Contains(type))
                    yield return type;
        }
        if (includeInventory)
        {
            foreach (var type in Inventories.Player)
                yield return type;
        }
    }

    private sealed class Candidate(InventoryType container, int slot, InventoryItem* item)
    {
        internal InventoryType Container { get; } = container;
        internal int Slot { get; } = slot;
        private readonly uint itemID = item->ItemId;
        private readonly InventoryItem.ItemFlags flags = item->Flags;
        private readonly ulong crafterID = item->CrafterContentId;
        private readonly uint glamourID = item->GlamourId;
        private readonly ushort[] materia = item->Materia.ToArray();
        private readonly byte[] materiaGrades = item->MateriaGrades.ToArray();
        private readonly byte[] stains = item->Stains.ToArray();

        internal bool Matches(InventoryItem* current)
        {
            if (current->IsSymbolic || current->ItemId != itemID || current->Flags != flags ||
                current->CrafterContentId != crafterID || current->GlamourId != glamourID)
                return false;
            for (var index = 0; index < materia.Length; index++)
                if (current->Materia[index] != materia[index] || current->MateriaGrades[index] != materiaGrades[index])
                    return false;
            for (var index = 0; index < stains.Length; index++)
                if (current->Stains[index] != stains[index])
                    return false;
            return true;
        }
    }

    public sealed class Settings
    {
        public bool ExtractEquipped = true;
        public bool ExtractArmory = true;
        public bool ExtractInventory = true;
    }

    #region 常量

    private const uint EXTRACT_MATERIA_ACTION_ID = 2469;
    private const uint EXTRACT_MATERIA_UNLOCK_LINK = 13;
    private const int AUTO_PRIORITY = 2;
    private const uint AUTO_POLL_INTERVAL_MS = 500;
    private const long AUTO_IDLE_DELAY_MS = 2_500;
    private const long EXTRACTION_REJECT_TIMEOUT_MS = 5_000;
    private const long AUTO_RETRY_COOLDOWN_MS = 15_000;
    private const long AUTO_FAILURE_COOLDOWN_MS = 60_000;

    #endregion
}
