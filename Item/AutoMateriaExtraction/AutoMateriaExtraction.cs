using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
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
    private readonly AutoEquipmentTaskRunner autoRunner;
    private readonly Queue<Candidate> candidates = [];
    private Candidate? pending;
    private bool submitted;
    private bool extractedAny;
    private long submittedAt;
    private long rejectSinceTick;

    public AutoMateriaExtraction(Settings config, IFeatureAccess access, EquipmentOperationCoordinator coordinator)
    {
        this.config = config;
        this.access = access;
        operation = new(nameof(AutoMateriaExtraction), access, coordinator);
        autoRunner = new(
            operation,
            AUTO_PRIORITY,
            AUTO_POLL_INTERVAL_MS,
            TASK_TIMEOUT_MS,
            "AutoMateriaExtraction update registration failed.",
            () => IsEnabled,
            () => Activation.IsStopping,
            () => IsAutomationRunning?.Invoke() == true,
            () => Finish(submitted ? OperationState.Unconfirmed : OperationState.Failed, "timeout"),
            () => Finish(submitted ? OperationState.Unconfirmed : OperationState.Failed, "execution_failed"),
            () => Finish(OperationState.Cancelled, "module_stopping"),
            () => Finish(OperationState.Cancelled, "cancelled"),
            HasPendingExtractionWork,
            EvaluateAutoDispatch,
            () => TryStart(config.ExtractEquipped, config.ExtractArmory, config.ExtractInventory, true, out _, out _),
            HasAutoExtractionCandidate);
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
        rejectSinceTick = 0;
        autoRunner.Start(activation);
    }

    protected override void OnStop()
    {
        autoRunner.Stop();
        rejectSinceTick = 0;
    }

    protected override bool OnInterruptAutomation() => autoRunner.InterruptAutomation();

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
            autoRunner.ResetCooldown();

        return changed;
    }

    public override bool ResetSettings()
    {
        if (config.ExtractEquipped && config.ExtractArmory && config.ExtractInventory)
            return false;
        config.ExtractEquipped = true;
        config.ExtractArmory = true;
        config.ExtractInventory = true;
        autoRunner.ResetCooldown();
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
        var tasks = autoRunner.Tasks;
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
            autoRunner.MarkAutoTriggered(isAuto);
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
                if (extractedAny && !AutoEquipmentTaskRunner.IsPlayerSettled())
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

    private bool HasAutoExtractionCandidate()
    {
        if (!config.ExtractEquipped && !config.ExtractArmory && !config.ExtractInventory)
            return false;

        var conditions = Conditions.Instance();
        var inventory = InventoryManager.Instance();
        return IsExtractionUnlocked() && conditions != null && conditions->HasPermission(133) && inventory != null &&
               HasExtractableCandidate(inventory, config.ExtractEquipped, config.ExtractArmory, config.ExtractInventory);
    }

    private static AutoDispatchAction EvaluateAutoDispatch()
    {
        var inventory = InventoryManager.Instance();
        return inventory == null || inventory->GetEmptySlotsInBag() == 0
            ? AutoDispatchAction.Cooldown
            : AutoDispatchAction.Dispatch;
    }

    private bool HasPendingExtractionWork()
    {
        if (!HasAutoExtractionCandidate())
            return false;
        var inventory = InventoryManager.Instance();
        return inventory != null && inventory->GetEmptySlotsInBag() > 0;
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
        if (!AutoEquipmentTaskRunner.IsPlayerSettled() || LocalPlayerState.Instance().IsMoving)
            return false;
        var conditions = Conditions.Instance();
        return conditions != null && conditions->HasPermission(133);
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
        autoRunner.Tasks?.Abort();
        candidates.Clear();
        pending = null;
        submitted = false;
        rejectSinceTick = 0;
        extractedAny = false;
        autoRunner.CompleteAutoAttempt(state);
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
    private const int TASK_TIMEOUT_MS = 600_000;
    private const long EXTRACTION_REJECT_TIMEOUT_MS = 5_000;

    #endregion
}
