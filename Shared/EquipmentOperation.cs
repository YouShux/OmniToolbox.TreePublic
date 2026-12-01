using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Operations;

namespace OmniToolbox.TreePublic;

internal sealed unsafe class EquipmentOperation
(
    string service,
    IFeatureAccess access,
    EquipmentOperationCoordinator coordinator
)
{
    private static readonly ConditionFlag[] AutoIdleAllowedConditions =
    [
        ConditionFlag.None,
        ConditionFlag.NormalConditions,
        ConditionFlag.Emoting,
        ConditionFlag.InDuelingArea,
        ConditionFlag.Stealthed,
        ConditionFlag.WaitingForDutyFinder,
        ConditionFlag.UsingPartyFinder,
        ConditionFlag.OnFreeTrial,
        ConditionFlag.Swimming,
        ConditionFlag.ParticipatingInCrossWorldPartyOrAlliance,
        ConditionFlag.InDutyQueue,
        ConditionFlag.UsingFashionAccessory,
        ConditionFlag.RecruitingWorldOnly
    ];

    internal OperationTracker Tracker { get; } = new(service);

    private uint classJob;

    internal bool IsBusy => Tracker.Current is not null;

    internal bool IsCoordinatorBusy => coordinator.IsBusy;

    internal bool IsAutoCoolingDown => coordinator.IsAutoCoolingDown;

    internal void RegisterAutoParticipant(int priority, Func<bool> hasPendingAutoWork) =>
        coordinator.RegisterAutoParticipant(this, priority, hasPendingAutoWork);

    internal void UnregisterAutoParticipant() =>
        coordinator.UnregisterAutoParticipant(this);

    internal bool HasHigherPriorityAutoPending(int priority) =>
        coordinator.HasHigherPriorityAutoPending(this, priority);

    internal static bool IsInDuty() =>
        DalamudServices.Condition.Any(
            ConditionFlag.BoundByDuty,
            ConditionFlag.BoundByDuty56,
            ConditionFlag.BoundByDuty95);

    internal static bool IsIdleForAutomation()
    {
        if (!DalamudServices.ClientState.IsLoggedIn || !DalamudServices.PlayerState.IsLoaded ||
            DalamudServices.PlayerState.ContentId == 0 ||
            DalamudServices.ObjectTable.LocalPlayer is not { IsDead: false, IsCasting: false } ||
            !UIModule.IsScreenReady() || GameState.IsInPVPInstance ||
            LocalPlayerState.Instance().IsMoving)
            return false;

        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.Diving] || condition[ConditionFlag.InFlight] ||
            condition[ConditionFlag.Mounted] || condition[ConditionFlag.RidingPillion] ||
            condition[ConditionFlag.Jumping])
            return false;

        if (condition.AsReadOnlySet().Except(AutoIdleAllowedConditions).Any())
            return false;

        var actionManager = ActionManager.Instance();
        return actionManager != null && actionManager->AnimationLock <= 0;
    }

    internal bool TryBegin(bool enabled, string kind, out string operationID, out string error, bool allowMounted = false)
    {
        operationID = string.Empty;
        if (!enabled || !access.CanUsePrivateFeature(out _))
        {
            error = "module_unavailable";
            return false;
        }
        if (!IsPlayerReady(out error, allowMounted: allowMounted))
            return false;
        if (DalamudServices.ObjectTable.LocalPlayer is not { } player)
        {
            error = "character_unavailable";
            return false;
        }
        var condition = DalamudServices.Condition;
        if (player.IsCasting || condition.IsCasting ||
            condition[ConditionFlag.Occupied39] || condition[ConditionFlag.Occupied] ||
            condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.MeldingMateria] ||
            condition[ConditionFlag.OccupiedSummoningBell] || condition[ConditionFlag.TradeOpen])
        {
            error = "player_busy";
            return false;
        }
        if (IsBusy || !coordinator.TryAcquire(this))
        {
            error = "busy";
            return false;
        }
        classJob = player.ClassJob.RowId;
        try
        {
            operationID = Tracker.Begin(kind, DalamudServices.PlayerState.ContentId).OperationID;
        }
        catch
        {
            coordinator.Release(this);
            throw;
        }
        error = string.Empty;
        return true;
    }

    internal bool Validate(out string error, bool allowQuestEvent = false, bool allowMounted = false)
    {
        if (!access.CanUsePrivateFeature(out _))
        {
            error = "access_denied";
            return false;
        }
        if (!IsPlayerReady(out error, allowQuestEvent, allowMounted))
            return false;
        if (DalamudServices.ObjectTable.LocalPlayer is not { } player || Tracker.Current is not { } current ||
            current.CharacterContentID != DalamudServices.PlayerState.ContentId ||
            classJob != player.ClassJob.RowId)
        {
            error = "character_changed";
            return false;
        }
        error = string.Empty;
        return true;
    }

    internal bool Owns(string operationID) =>
        Tracker.IsCurrent(operationID, DalamudServices.PlayerState.ContentId);

    internal void Complete(OperationState state, string error = "")
    {
        try
        {
            Tracker.Complete(state, error);
        }
        finally
        {
            coordinator.Release(this);
        }
    }

    private static bool IsPlayerReady(out string error, bool allowQuestEvent = false, bool allowMounted = false)
    {
        if (!DalamudServices.ClientState.IsLoggedIn || DalamudServices.PlayerState.ContentId == 0 ||
            DalamudServices.ObjectTable.LocalPlayer is not { IsDead: false })
        {
            error = "character_unavailable";
            return false;
        }
        var condition = DalamudServices.Condition;
        if (!UIModule.IsScreenReady() || condition[ConditionFlag.InCombat] || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78] ||
            condition[ConditionFlag.Crafting] || condition[ConditionFlag.Gathering] ||
            (!allowMounted && condition[ConditionFlag.Mounted]) ||
            (!allowQuestEvent && condition[ConditionFlag.OccupiedInQuestEvent]))
        {
            error = "player_busy";
            return false;
        }
        error = string.Empty;
        return true;
    }
}
