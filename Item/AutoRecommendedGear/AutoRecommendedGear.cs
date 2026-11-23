using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using OmenTools;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Equipment;
using OmniToolbox.Operations;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoRecommendedGear
(
    IFeatureAccess access,
    EquipmentOperationCoordinator coordinator
) : OmniModuleBase, IRecommendedGearService
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoRecommendedGearTitle",
            ["Description"] = "AutoRecommendedGearDescription",
            ["Start"] = "Feature.Equipment.Start",
            ["Stop"] = "Feature.Equipment.Stop",
            ["Idle"] = "Feature.Equipment.Idle",
            ["Unavailable"] = "Feature.Equipment.Unavailable",
            ["State.Running"] = "Feature.Equipment.State.Running",
            ["State.Succeeded"] = "Feature.Equipment.State.Succeeded",
            ["State.Failed"] = "Feature.Equipment.State.Failed",
            ["State.Cancelled"] = "Feature.Equipment.State.Cancelled",
            ["State.Unconfirmed"] = "Feature.Equipment.State.Unconfirmed"
        });

    private readonly EquipmentOperation operation = new(nameof(AutoRecommendedGear), access, coordinator);
    private readonly EquipmentIdentity?[] targets = new EquipmentIdentity?[EQUIPMENT_SLOT_COUNT];
    private TaskHelper? taskHelper;
    private bool stopping;
    private bool equipRequested;
    private bool requestRejected;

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
        using (ImRaii.Disabled(!IsEnabled || stopping || IsBusy))
        {
            if (OmniControls.IconButton("##equipRecommended", FontAwesomeIcon.Play, false, OmniLoc.Get(this, "Start")))
                requestRejected = !TryStart(out _, out _);
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(!IsBusy))
        {
            if (OmniControls.IconButton("##stopRecommended", FontAwesomeIcon.Stop, false, OmniLoc.Get(this, "Stop")) &&
                LatestOperation is { } current)
                CancelOperation(current.OperationID);
        }
        var stateKey = LatestOperation is { } latest ? $"State.{latest.State}" : "Idle";
        ImGui.TextUnformatted(OmniLoc.Get(this, stateKey));
        if (requestRejected)
            ImGui.TextUnformatted(OmniLoc.Get(this, "Unavailable"));
        return false;
    }

    public bool TryStart(out string operationID, out string error)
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
        requestRejected = false;
        Array.Clear(targets);
        try
        {
            helper.Enqueue(BeginRecommendation);
            helper.Enqueue(WaitAndEquip);
            helper.Enqueue(ConfirmEquipment);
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
        var player = DService.Instance().ObjectTable.LocalPlayer;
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
        var player = DService.Instance().ObjectTable.LocalPlayer;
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
        Finish(OperationState.Succeeded);
        return true;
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

    #endregion
}
