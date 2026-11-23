using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Equipment;
using OmniToolbox.Operations;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoRepair : OmniModuleBase, IAutoRepairService
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoRepairTitle",
            ["Description"] = "AutoRepairDescription",
            ["Threshold"] = "Feature.AutoRepair.Threshold",
            ["Mode"] = "Feature.AutoRepair.Mode",
            ["Self"] = "Feature.AutoRepair.Self",
            ["NearbyNPC"] = "Feature.AutoRepair.NearbyNPC",
            ["Auto"] = "Feature.AutoRepair.Auto",
            ["Start"] = "Feature.Equipment.Start",
            ["Stop"] = "Feature.Equipment.Stop",
            ["Unavailable"] = "Feature.Equipment.Unavailable",
            ["Running"] = "Feature.Equipment.State.Running",
            ["Succeeded"] = "Feature.Equipment.State.Succeeded",
            ["Failed"] = "Feature.Equipment.State.Failed",
            ["Cancelled"] = "Feature.Equipment.State.Cancelled",
            ["Unconfirmed"] = "Feature.Equipment.State.Unconfirmed"
        });

    private readonly Settings config;
    private readonly IFeatureAccess featureGate;
    private readonly EquipmentOperation operation;
    private TaskHelper? tasks;
    private bool npcRepair;
    private bool pendingRepair;
    private bool interacting;
    private bool startRejected;
    private ushort ownedRepairAddonID;
    private int targetCondition;

    public AutoRepair(Settings config, IFeatureAccess featureGate, EquipmentOperationCoordinator coordinator)
    {
        this.config = config;
        this.featureGate = featureGate;
        operation = new(nameof(AutoRepair), featureGate, coordinator);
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
        if (!featureGate.CanUsePrivateFeature(out var reason))
            throw new InvalidOperationException(reason);
        tasks = new() { RetryIntervalMS = 100, TimeoutMS = 15_000 };
        activation.Add(tasks);
        activation.OnStopping(() => Finish(OperationState.Cancelled, "module_disabled"));
        tasks.TaskTimeout += _ => Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "timeout");
        tasks.TaskGetException += _ => Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "operation_exception");
    }

    protected override void OnStop()
    {
        tasks = null;
        startRejected = false;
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
        ImGui.SetNextItemWidth(140);
        OmniControls.InputInt(OmniLoc.Get(this, "Threshold"), ref config.ThresholdPercent);
        var changed = ImGui.IsItemDeactivatedAfterEdit();
        if (changed)
            config.ThresholdPercent = Math.Clamp(config.ThresholdPercent, 1, 100);
        var modeKey = config.Mode switch { "nearbyNpc" => "NearbyNPC", "auto" => "Auto", _ => "Self" };
        using (var combo = ImRaii.Combo(OmniLoc.Get(this, "Mode"), OmniLoc.Get(this, modeKey)))
        {
            if (combo)
            {
                foreach (var (value, key) in RepairModes)
                {
                    if (ImGui.Selectable(OmniLoc.Get(this, key), config.Mode == value))
                    {
                        config.Mode = value;
                        changed = true;
                    }
                }
            }
        }
        using (ImRaii.Disabled(!IsEnabled || IsBusy))
        {
            if (OmniControls.IconButton("autoRepairStart", FontAwesomeIcon.Wrench, false, OmniLoc.Get(this, "Start")))
                startRejected = !TryStart(config.ThresholdPercent, config.Mode, out _, out _);
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(!IsBusy))
        {
            if (OmniControls.IconButton("autoRepairStop", FontAwesomeIcon.Stop, false, OmniLoc.Get(this, "Stop")))
                Finish(OperationState.Cancelled, "cancelled");
        }
        if (startRejected)
        {
            ImGui.SameLine();
            ImGui.TextUnformatted(OmniLoc.Get(this, "Unavailable"));
        }
        else if (LatestOperation is { } latest)
        {
            ImGui.SameLine();
            ImGui.TextUnformatted(OmniLoc.Get(this, latest.State switch
            {
                OperationState.Running => "Running",
                OperationState.Succeeded => "Succeeded",
                OperationState.Cancelled => "Cancelled",
                OperationState.Unconfirmed => "Unconfirmed",
                _ => "Failed"
            }));
        }
        return changed;
    }

    public override bool ResetSettings()
    {
        if (config.ThresholdPercent == 20 && config.Mode == "self")
            return false;
        config.ThresholdPercent = 20;
        config.Mode = "self";
        return true;
    }

    public bool TryStart(int thresholdPercent, string mode, out string operationID, out string error)
    {
        operationID = string.Empty;
        error = "invalid_argument";
        if (thresholdPercent is < 1 or > 100 || mode is not ("self" or "nearbyNpc" or "auto"))
            return false;
        if (tasks is null || tasks.IsBusy)
        {
            error = "busy";
            return false;
        }
        if (!operation.TryBegin(IsEnabled && !Activation.IsStopping, "repair", out operationID, out error))
            return false;
        try
        {
            pendingRepair = false;
            interacting = false;
            npcRepair = false;
            targetCondition = thresholdPercent * 300;
            var targets = CollectTargets();
            if (targets is null)
            {
                Finish(OperationState.Failed, "inventory_unavailable");
                return true;
            }
            if (targets.Count == 0)
            {
                Finish(OperationState.Succeeded);
                return true;
            }
            var selfRepairable = CanSelfRepair(targets);
            npcRepair = mode == "nearbyNpc" || mode == "auto" && !selfRepairable;
            if (!npcRepair && !selfRepairable)
            {
                Finish(OperationState.Failed, "self_repair_unavailable");
                return true;
            }
            if (npcRepair)
            {
                tasks.Enqueue(OpenMender);
                tasks.Enqueue(WaitForMender);
            }
            foreach (var target in targets)
            {
                tasks.Enqueue(() => Repair(target));
                tasks.Enqueue(() => WaitForRepair(target));
            }
            tasks.Enqueue(() => Finish(OperationState.Succeeded));
        }
        catch
        {
            Finish(OperationState.Failed, "initialization_failed");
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

    private List<RepairTarget>? CollectTargets()
    {
        var manager = InventoryManager.Instance();
        var container = manager == null ? null : manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (container == null || !container->IsLoaded)
            return null;
        List<RepairTarget> targets = [];
        for (var index = 0; index < container->Size; index++)
        {
            var item = container->GetInventorySlot(index);
            if (item == null || item->ItemId == 0 || item->Condition >= targetCondition)
                continue;
            if (!LuminaGetter.TryGetRow<Item>(item->ItemId, out var data) || data.ClassJobRepair.RowId == 0)
                continue;
            targets.Add(new((ushort)index, item->ItemId, (byte)item->Flags, item->Condition));
        }
        return targets;
    }

    private static bool CanSelfRepair(IReadOnlyList<RepairTarget> targets)
    {
        var resources = LuminaGetter.Get<ItemRepairResource>()
            .Where(row => row.Item.RowId != 0)
            .OrderBy(row => row.RowId)
            .ToDictionary(row => row.RowId, row => LocalPlayerState.GetItemCount(row.Item.RowId));
        foreach (var target in targets)
        {
            if (!LuminaGetter.TryGetRow<Item>(target.ItemID, out var data) ||
                LocalPlayerState.GetClassJobLevel(data.ClassJobRepair.RowId) < Math.Max(1, data.LevelEquip - 10))
                return false;
            var resource = resources.FirstOrDefault(pair => pair.Key >= data.ItemRepair.RowId && pair.Value > 0);
            if (resource.Key == 0)
                return false;
            resources[resource.Key]--;
        }
        return true;
    }

    private bool OpenMender()
    {
        if (!CanContinue() || !IsAbleToRepair())
            return false;
        if (Addons.Repair != null && Addons.Repair->IsVisible)
        {
            Finish(OperationState.Failed, "repair_window_busy");
            return true;
        }
        var player = DService.Instance().ObjectTable.LocalPlayer;
        if (player is null)
        {
            Finish(OperationState.Failed, "character_unavailable");
            return true;
        }
        var npc = DService.Instance().ObjectTable.Where(gameObject =>
                gameObject.IsTargetable && gameObject.IsReachable() &&
                LuminaGetter.TryGetRow<ENpcBase>(gameObject.DataID, out var data) &&
                data.ENpcData.Any(entry => entry.RowId == REPAIR_EVENT_ID))
            .MinBy(gameObject => Vector3.DistanceSquared(player.Position, gameObject.Position));
        if (npc is null || !npc.Interact())
        {
            Finish(OperationState.Failed, "nearby_mender_unavailable");
            return true;
        }
        interacting = true;
        return true;
    }

    private bool WaitForMender()
    {
        if (!CanContinue())
            return true;
        var addon = Addons.Repair;
        if (addon == null || !addon->IsAddonAndNodesReady() || !addon->IsVisible)
            return false;
        ownedRepairAddonID = addon->Id;
        return true;
    }

    private bool Repair(RepairTarget target)
    {
        if (!CanContinue())
            return true;
        if (!IsAbleToRepair())
            return false;
        var item = GetItem(target);
        if (item == null)
        {
            Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "equipment_changed");
            return true;
        }
        if (item->Condition >= targetCondition)
            return true;
        if (npcRepair && (Addons.Repair == null || !Addons.Repair->IsVisible ||
                          Addons.Repair->Id != ownedRepairAddonID))
        {
            Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "repair_window_closed");
            return true;
        }
        var manager = RepairManager.Instance();
        if (manager == null || !manager->RepairItem(InventoryType.EquippedItems, target.Slot, npcRepair))
        {
            Finish(OperationState.Failed, "repair_rejected");
            return true;
        }
        pendingRepair = true;
        return true;
    }

    private bool WaitForRepair(RepairTarget target)
    {
        if (!CanContinue())
            return true;
        var item = GetItem(target);
        if (item == null)
        {
            Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "equipment_changed");
            return true;
        }
        if (item->Condition < targetCondition || item->Condition <= target.Condition)
            return false;
        pendingRepair = false;
        return true;
    }

    private bool CanContinue()
    {
        if (!operation.IsBusy)
            return false;
        if (operation.Validate(out var error, interacting))
            return true;
        Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, error);
        return false;
    }

    private static bool IsAbleToRepair()
    {
        var services = DService.Instance();
        return UIModule.IsScreenReady() && !GameState.IsInPVPInstance &&
               !services.Condition[ConditionFlag.Mounted] && !services.Condition[ConditionFlag.Gathering] &&
               !services.Condition[ConditionFlag.Crafting] && services.ObjectTable.LocalPlayer is { IsCasting: false };
    }

    private static InventoryItem* GetItem(RepairTarget target)
    {
        var manager = InventoryManager.Instance();
        var item = manager == null ? null : manager->GetInventorySlot(InventoryType.EquippedItems, target.Slot);
        return item != null && item->ItemId == target.ItemID && (byte)item->Flags == target.Flags ? item : null;
    }

    private void Finish(OperationState state, string error = "")
    {
        try
        {
            tasks?.Abort();
            var addon = Addons.Repair;
            if (ownedRepairAddonID != 0 && addon != null && addon->Id == ownedRepairAddonID &&
                operation.Tracker.Current?.CharacterContentID == DService.Instance().PlayerState.ContentId)
                addon->Close(true);
        }
        finally
        {
            ownedRepairAddonID = 0;
            interacting = false;
            pendingRepair = false;
            npcRepair = false;
            targetCondition = 0;
            operation.Complete(state, error);
        }
    }

    private readonly record struct RepairTarget(ushort Slot, uint ItemID, byte Flags, ushort Condition);

    public sealed class Settings
    {
        public int ThresholdPercent = 20;
        public string Mode = "self";
    }

    #region 常量

    private const uint REPAIR_EVENT_ID = 720915;
    private static readonly (string Value, string Key)[] RepairModes =
        [("self", "Self"), ("nearbyNpc", "NearbyNPC"), ("auto", "Auto")];

    #endregion
}
