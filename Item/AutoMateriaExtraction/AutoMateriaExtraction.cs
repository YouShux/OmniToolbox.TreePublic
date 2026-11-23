using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Equipment;
using OmniToolbox.Operations;
using OmniToolbox.UI.Theme;
using TreeTools.Threading;
using Item = Lumina.Excel.Sheets.Item;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoMateriaExtraction : OmniModuleBase, IMateriaExtractionService
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoMateriaExtractionTitle",
            ["Description"] = "AutoMateriaExtractionDescription",
            ["Scope"] = "Feature.AutoMateriaExtraction.Scope",
            ["equipped"] = "Feature.AutoMateriaExtraction.Equipped",
            ["armory"] = "Feature.AutoMateriaExtraction.Armory",
            ["inventory"] = "Feature.AutoMateriaExtraction.Inventory",
            ["all"] = "Feature.AutoMateriaExtraction.All",
            ["Start"] = "Feature.Equipment.Start",
            ["Stop"] = "Feature.Equipment.Stop",
            ["Idle"] = "Feature.Equipment.Idle",
            ["Unavailable"] = "Feature.Equipment.Unavailable",
            ["Running"] = "Feature.Equipment.State.Running",
            ["Succeeded"] = "Feature.Equipment.State.Succeeded",
            ["Failed"] = "Feature.Equipment.State.Failed",
            ["Cancelled"] = "Feature.Equipment.State.Cancelled",
            ["Unconfirmed"] = "Feature.Equipment.State.Unconfirmed"
        });

    private readonly Settings config;
    private readonly IFeatureAccess access;
    private readonly EquipmentOperation operation;
    private readonly Queue<Candidate> candidates = [];
    private TaskHelper? tasks;
    private Candidate? pending;
    private bool submitted;
    private long submittedAt;
    private string requestError = string.Empty;

    public AutoMateriaExtraction(Settings config, IFeatureAccess access, EquipmentOperationCoordinator coordinator)
    {
        this.config = config;
        this.access = access;
        operation = new(nameof(AutoMateriaExtraction), access, coordinator);
    }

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
        tasks = new() { RetryIntervalMS = 200, TimeoutMS = 600_000 };
        activation.Add(tasks);
        tasks.TaskTimeout += _ => Finish(submitted ? OperationState.Unconfirmed : OperationState.Failed, "timeout");
        tasks.TaskGetException += _ => Finish(submitted ? OperationState.Unconfirmed : OperationState.Failed, "execution_failed");
        activation.OnStopping(() => Finish(OperationState.Cancelled, "module_stopping"));
    }

    protected override void OnStop() => tasks = null;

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
        ImGui.BeginDisabled(IsBusy);
        if (ImGui.BeginCombo(OmniLoc.Get(this, "Scope"), OmniLoc.Get(this, config.Scope)))
        {
            foreach (var scope in Scopes)
                if (ImGui.Selectable(OmniLoc.Get(this, scope), config.Scope == scope) && config.Scope != scope)
                {
                    config.Scope = scope;
                    changed = true;
                }
            ImGui.EndCombo();
        }
        if (OmniControls.IconButton("extractMateria", FontAwesomeIcon.Play, false, OmniLoc.Get(this, "Start")))
            TryStart(config.Scope, out _, out requestError);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!IsBusy);
        if (OmniControls.IconButton("stopExtractMateria", FontAwesomeIcon.Stop, false, OmniLoc.Get(this, "Stop")) &&
            LatestOperation is { } latest)
            CancelOperation(latest.OperationID);
        ImGui.EndDisabled();
        ImGui.TextUnformatted(OmniLoc.Get(this, LatestOperation?.State.ToString() ?? "Idle"));
        if (!string.IsNullOrEmpty(requestError))
            ImGui.TextUnformatted(OmniLoc.Get(this, "Unavailable"));
        return changed;
    }

    public override bool ResetSettings()
    {
        if (config.Scope == "equipped")
            return false;
        config.Scope = "equipped";
        return true;
    }

    public bool TryStart(string scope, out string operationID, out string error)
    {
        operationID = string.Empty;
        if (!Scopes.Contains(scope, StringComparer.Ordinal))
        {
            error = "invalid_scope";
            return false;
        }
        if (tasks is null || tasks.IsDisposed || tasks.IsBusy)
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
            candidates.Clear();
            pending = null;
            submitted = false;
            requestError = string.Empty;
            var inventory = InventoryManager.Instance();
            if (inventory == null)
            {
                Finish(OperationState.Failed, "inventory_unavailable");
                return true;
            }
            foreach (var type in GetContainers(scope))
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
                    if (item == null || item->IsSymbolic || item->ItemId == 0 ||
                        item->SpiritbondOrCollectability < 10_000 ||
                        (item->Flags & InventoryItem.ItemFlags.Collectable) != 0 ||
                        !LuminaGetter.TryGetRow(item->ItemId, out Item row) || row.EquipSlotCategory.RowId == 0)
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
            pending = null;
            submitted = false;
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
        var conditions = Conditions.Instance();
        if (conditions == null || !conditions->HasPermission(133))
            return false;
        submitted = true;
        submittedAt = Environment.TickCount64;
        MateriaCommand.Extract(pending.Container, (uint)pending.Slot);
        return false;
    }

    private void Finish(OperationState state, string error = "")
    {
        tasks?.Abort();
        candidates.Clear();
        pending = null;
        submitted = false;
        operation.Complete(state, error);
    }

    private static IEnumerable<InventoryType> GetContainers(string scope) => scope switch
    {
        "equipped" => [InventoryType.EquippedItems],
        "inventory" => Inventories.Player,
        "armory" => Inventories.PlayerWithArmory.Except(Inventories.Player).Where(type => type != InventoryType.EquippedItems),
        _ => Inventories.PlayerWithArmory
    };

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
        public string Scope = "equipped";
    }

    #region 常量

    private static readonly string[] Scopes = ["equipped", "armory", "inventory", "all"];

    #endregion
}
