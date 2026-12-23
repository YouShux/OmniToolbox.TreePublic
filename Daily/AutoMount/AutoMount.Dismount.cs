using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Lumina;
using OmenTools.Interop.Game.Models;
using OmenTools.OmenService;
using LuminaAction = Lumina.Excel.Sheets.Action;
using GameControl = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class AutoMount
{
    public bool IsAvailable => mountTasks is { IsDisposed: false };

    public bool RequestMount()
    {
        if (IsAutomaticActionSuppressed?.Invoke() == true)
            return false;
        if (pendingInteraction is not null || replayingInteraction)
            return false;

        if (DalamudServices.Condition.IsOnMount)
            return true;
        var tasks = mountTasks;
        if (tasks is null || tasks.IsDisposed || DalamudServices.ObjectTable.LocalPlayer is null)
            return false;

        if (tasks.IsBusy)
            return true;

        var request = new MountRequest(
            DalamudServices.PlayerState.ContentId,
            DalamudServices.ClientState.TerritoryType,
            MountTrigger.Navigation);
        if (!IsMountRequestValid(request))
            return false;

        tasks.Abort();
        tasks.TimeoutMS = 10_000;
        tasks.Enqueue(() => TryMount(request), "Mount for navigation", 5_000);
        tasks.Enqueue(() => DalamudServices.Condition.IsOnMount, "Wait for mount", 5_000);
        return true;
    }

    public static void DismountNow(AutoMount? autoMount = null, bool forceNativeWhileFlying = true)
    {
        var flying = forceNativeWhileFlying && DalamudServices.Condition[ConditionFlag.InFlight];
        if (flying || autoMount is null || !autoMount.RequestDismount())
            MovementManager.Instance().Dismount(restoreControlMode: false);
    }

    public bool RequestDismount()
    {
        if (IsAutomaticActionSuppressed?.Invoke() == true)
            return false;

        if (mountTasks is { IsDisposed: false } pendingMount)
            pendingMount.Abort();
        if (!DalamudServices.Condition.IsOnMount)
            return true;
        var tasks = dismountTasks;
        if (tasks is null || tasks.IsDisposed)
            return false;
        if (tasks.IsBusy)
            return true;

        tasks.Abort();
        MountCommand.Dismount();
        tasks.Enqueue(
            () => !DalamudServices.Condition.IsOnMount && !DalamudServices.Condition[ConditionFlag.Jumping],
            "Wait for dismount",
            1_500);
        return true;
    }

    private static readonly CompSig IsActionUsableSig = new("48 89 5C 24 ?? 55 56 57 48 83 EC ?? 32 DB 41 8B F8 48 83 3D ?? ?? ?? ?? ?? 8B F2 48 8B E9");

    private delegate byte IsActionUsableDelegate
    (
        ActionManager* manager,
        ActionType     type,
        uint           actionID
    );

    private IsActionUsableDelegate IsActionUsable = null!;

    private void OnPreUseAction
    (
        ref bool                        isPrevented,
        ref ActionType                  actionType,
        ref uint                        actionID,
        ref ulong                       targetID,
        ref uint                        extraParam,
        ref ActionManager.UseActionMode queueState,
        ref uint                        comboRouteID
    )
    {
        if (isPrevented || Activation.IsStopping || issuingAutomaticAction ||
            observingInteraction || replayingInteraction)
            return;

        mountTasks?.Abort();
        if (IsAutomaticActionSuppressed?.Invoke() == true)
        {
            CancelDismount();
            return;
        }

        if (!DalamudServices.Condition.IsOnMount)
        {
            CancelDismount();
            return;
        }
        var replayTargetID = targetID;
        if (!config.AutoDismount || dismountTasks is null ||
            !TryPrepareDismount(actionType, actionID, ref replayTargetID))
            return;

        var territoryID = DalamudServices.ClientState.TerritoryType;
        var contentID = DalamudServices.PlayerState.ContentId;
        var classJob = LocalPlayerState.ClassJob;
        var replayActionType = actionType;
        var replayActionID = actionID;
        var replayExtraParam = extraParam;
        var replayQueueState = queueState;
        var replayComboRouteID = comboRouteID;
        CancelDismount();
        MountCommand.Dismount();
        isPrevented = true;
        dismountTasks.Enqueue(() =>
        {
            if (IsAutomaticActionSuppressed?.Invoke() == true ||
                Activation.IsStopping || !config.AutoDismount || !DalamudServices.ClientState.IsLoggedIn ||
                contentID != DalamudServices.PlayerState.ContentId ||
                territoryID != DalamudServices.ClientState.TerritoryType || classJob != LocalPlayerState.ClassJob ||
                DalamudServices.Condition.IsBetweenAreas || DalamudServices.ObjectTable.LocalPlayer is null)
                return true;
            if (DalamudServices.Condition.IsOnMount || DalamudServices.Condition[ConditionFlag.Jumping])
                return false;
            if (replayTargetID is not (0 or 0xE0000000) &&
                DalamudServices.ObjectTable.SearchByID(replayTargetID) is null)
                return true;

            return UseActionManager.Instance().UseAction(replayActionType, replayActionID, replayTargetID,
                replayExtraParam, replayQueueState, replayComboRouteID);
        }, "Use action after dismounting");
    }

    private bool TryPrepareDismount(ActionType type, uint actionID, ref ulong targetID)
    {
        var condition = DalamudServices.Condition;
        var manager = ActionManager.Instance();
        var player = GameControl.GetLocalPlayer();
        if (!DalamudServices.ClientState.IsLoggedIn || DalamudServices.ClientState.IsPvP || player == null || manager == null ||
            !condition[ConditionFlag.Mounted] || condition[ConditionFlag.RidingPillion] ||
            condition[ConditionFlag.InFlight] || condition[ConditionFlag.Diving] ||
            condition[ConditionFlag.Jumping] || condition.IsOccupiedInEvent || condition.IsCasting ||
            type is not (ActionType.Action or ActionType.GeneralAction))
            return false;

        uint adjustedActionID;
        if (type == ActionType.Action)
            adjustedActionID = manager->GetAdjustedActionId(actionID);
        else if (LuminaGetter.TryGetRow<GeneralAction>(actionID, out var generalAction))
            adjustedActionID = generalAction.Action.RowId;
        else
            return false;

        var checkedActionID = type == ActionType.Action ? adjustedActionID : actionID;
        if (!LuminaGetter.TryGetRow<LuminaAction>(adjustedActionID, out var action) ||
            manager->GetActionStatus(type, checkedActionID, targetID, false, false) == 0 ||
            action.CanUseWhileMounted ||
            !manager->IsActionOffCooldown(type, checkedActionID) ||
            manager->CheckActionResources(ActionType.Action, adjustedActionID) != 0 ||
            IsActionUsable(manager, ActionType.Action, adjustedActionID) == 0)
            return false;

        if (action.TargetArea || action.Range == 0)
            return true;

        var target = targetID is 0 or 0xE0000000
            ? TargetSystem.Instance()->Target
            : GameObjectManager.Instance()->Objects.GetObjectByGameObjectId(targetID);
        if (action.CanTargetSelf && (target == null || !ActionManager.CanUseActionOnTarget(adjustedActionID, target)))
            target = (GameObject*)player;
        if (target == null || !ActionManager.CanUseActionOnTarget(adjustedActionID, target) ||
            ActionManager.GetActionInRangeOrLoS(adjustedActionID, (GameObject*)player, target) != 0)
            return false;

        targetID = target->GetGameObjectId();
        return true;
    }
}
