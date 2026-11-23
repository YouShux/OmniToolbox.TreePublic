using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using OmenTools;
using OmenTools.Extensions;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Operations;

namespace OmniToolbox.TreePublic;

internal sealed class EquipmentOperation
(
    string service,
    IFeatureAccess access,
    EquipmentOperationCoordinator coordinator
)
{
    internal OperationTracker Tracker { get; } = new(service);

    private uint classJob;

    internal bool IsBusy => Tracker.Current is not null;

    internal bool TryBegin(bool enabled, string kind, out string operationID, out string error)
    {
        operationID = string.Empty;
        if (!enabled || !access.CanUsePrivateFeature(out _))
        {
            error = "module_unavailable";
            return false;
        }
        if (!IsPlayerReady(out error))
            return false;
        var services = DService.Instance();
        if (services.ObjectTable.LocalPlayer is not { } player)
        {
            error = "character_unavailable";
            return false;
        }
        var condition = services.Condition;
        if (player.IsCasting ||
            condition[ConditionFlag.Occupied39] || condition[ConditionFlag.Occupied] ||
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
            operationID = Tracker.Begin(kind, services.PlayerState.ContentId).OperationID;
        }
        catch
        {
            coordinator.Release(this);
            throw;
        }
        error = string.Empty;
        return true;
    }

    internal bool Validate(out string error, bool allowQuestEvent = false)
    {
        if (!access.CanUsePrivateFeature(out _))
        {
            error = "access_denied";
            return false;
        }
        if (!IsPlayerReady(out error, allowQuestEvent))
            return false;
        var services = DService.Instance();
        if (services.ObjectTable.LocalPlayer is not { } player || Tracker.Current is not { } current ||
            current.CharacterContentID != services.PlayerState.ContentId ||
            classJob != player.ClassJob.RowId)
        {
            error = "character_changed";
            return false;
        }
        error = string.Empty;
        return true;
    }

    internal bool Owns(string operationID) =>
        Tracker.IsCurrent(operationID, DService.Instance().PlayerState.ContentId);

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

    private static bool IsPlayerReady(out string error, bool allowQuestEvent = false)
    {
        var services = DService.Instance();
        if (!services.ClientState.IsLoggedIn || services.PlayerState.ContentId == 0 ||
            services.ObjectTable.LocalPlayer is not { IsDead: false })
        {
            error = "character_unavailable";
            return false;
        }
        var condition = services.Condition;
        if (!UIModule.IsScreenReady() || condition[ConditionFlag.InCombat] || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78] ||
            condition[ConditionFlag.Crafting] || condition[ConditionFlag.Gathering] ||
            condition[ConditionFlag.Mounted] ||
            (!allowQuestEvent && condition[ConditionFlag.OccupiedInQuestEvent]))
        {
            error = "player_busy";
            return false;
        }
        error = string.Empty;
        return true;
    }
}
