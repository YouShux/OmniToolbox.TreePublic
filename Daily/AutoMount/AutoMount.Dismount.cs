using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud;
using OmenTools.Extensions;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Helpers;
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

    private const uint  DISMOUNT_GENERAL_ACTION_ID         = 23;
    private const float GROUND_RAY_DISTANCE                = 3.5f;
    private const float FLIGHT_LANDING_RAY_DISTANCE        = 120f;
    private const float GROUND_MIN_NORMAL_Y                = 0.60f;
    private const float FLIGHT_MIN_NORMAL_Y                = 0.65f;
    private const float FOOTPRINT_OFFSET                   = 0.40f;
    private const float FOOTPRINT_MAX_HEIGHT_DELTA         = 0.75f;
    private const float FLIGHT_MESH_MAX_PLANAR_DIST        = 0.75f;
    private const float FLIGHT_MESH_MAX_VERTICAL_DELTA     = 1.5f;
    private const float GROUND_MESH_MAX_PLANAR_DIST        = 1.25f;
    private const float GROUND_MESH_MAX_VERTICAL_DELTA     = 2.0f;

    public static void DismountNow(AutoMount? autoMount = null, bool forceNativeWhileFlying = true) =>
        TryDismountNow(autoMount, forceNativeWhileFlying);

    public static bool TryDismountNow(AutoMount? autoMount = null, bool forceNativeWhileFlying = true) =>
        TryDismountNow(autoMount, forceNativeWhileFlying, out _);

    public static bool TryDismountNow(AutoMount? autoMount, bool forceNativeWhileFlying, out string rejectReason)
    {
        rejectReason = string.Empty;
        if (!DalamudServices.Condition[ConditionFlag.Mounted])
            return true;

        var inFlight = DalamudServices.Condition[ConditionFlag.InFlight];
        if (inFlight && !forceNativeWhileFlying)
        {
            rejectReason = "in_flight_disallowed";
            return false;
        }

        if (!CanDismountAtCurrentPosition(allowFlightLanding: inFlight, out _, out rejectReason))
            return false;

        if (inFlight || autoMount is null || !autoMount.RequestDismount())
            MovementManager.Instance().Dismount(restoreControlMode: false);

        return true;
    }

    public static bool CanDismountAtCurrentPosition(bool allowFlightLanding, out Vector3 groundPosition) =>
        CanDismountAtCurrentPosition(allowFlightLanding, out groundPosition, out _);

    public static bool CanDismountAtCurrentPosition(bool allowFlightLanding, out Vector3 groundPosition, out string rejectReason)
    {
        groundPosition = default;
        rejectReason   = string.Empty;
        if (!DalamudServices.ClientState.IsLoggedIn || DalamudServices.ObjectTable.LocalPlayer is not { } player)
        {
            rejectReason = "no_player";
            return false;
        }

        var condition = DalamudServices.Condition;
        if (!condition[ConditionFlag.Mounted] ||
            condition[ConditionFlag.Diving] ||
            condition[ConditionFlag.Swimming] ||
            player.IsSwimming ||
            condition[ConditionFlag.RidingPillion] ||
            condition[ConditionFlag.Mounting] ||
            condition[ConditionFlag.Mounting71])
        {
            rejectReason = "condition";
            return false;
        }

        var inFlight = condition[ConditionFlag.InFlight];
        if (inFlight && !allowFlightLanding)
        {
            rejectReason = "in_flight";
            return false;
        }

        if (!inFlight)
        {
            var manager = ActionManager.Instance();
            if (manager == null ||
                manager->GetActionStatus(ActionType.GeneralAction, DISMOUNT_GENERAL_ACTION_ID) != 0)
            {
                rejectReason = "action_status";
                return false;
            }
        }

        return TryGetNormalDismountGround(player.Position, inFlight, out groundPosition, out rejectReason);
    }

    public static bool TryGetNormalDismountGround(Vector3 position, bool inFlight, out Vector3 groundPosition) =>
        TryGetNormalDismountGround(position, inFlight, out groundPosition, out _);

    public static bool TryGetNormalDismountGround(Vector3 position, bool inFlight, out Vector3 groundPosition, out string rejectReason)
    {
        groundPosition = default;
        rejectReason   = string.Empty;
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
        {
            rejectReason = "non_finite";
            return false;
        }

        var originLift  = inFlight ? 0.25f : 0.5f;
        var maxDistance = inFlight ? FLIGHT_LANDING_RAY_DISTANCE : GROUND_RAY_DISTANCE;
        var rayOrigin   = position + new Vector3(0f, originLift, 0f);

        // BGCollisionModule.RaycastMaterialFilter 仅命中可站立/可落点地形材质，排除空气墙与禁落边界平面。
        if (!BGCollisionModule.RaycastMaterialFilter(rayOrigin, -Vector3.UnitY, out var groundHit, maxDistance))
        {
            rejectReason = "bg_ray";
            return false;
        }

        // 交叉核对未过滤射线：若上方存在非地形碰撞体（如边界空气层、水面碰撞或装饰阻挡），禁止下坐骑。
        if (!RaycastHelper.TryGetGroundHit(position, out var rawHit, maxDistance, originLift) ||
            rawHit.Point.Y > groundHit.Point.Y + 0.5f)
        {
            rejectReason = "raw_ray";
            return false;
        }

        var minNormalY = inFlight ? FLIGHT_MIN_NORMAL_Y : GROUND_MIN_NORMAL_Y;
        var hasNormal = TryResolveHitNormal(in groundHit, out var normal) ||
                        (MathF.Abs(rawHit.Point.Y - groundHit.Point.Y) <= 0.25f && TryResolveHitNormal(in rawHit, out normal));
        if (!hasNormal || normal.Y < minNormalY)
        {
            rejectReason = "normal";
            return false;
        }

        var clearancePoint = groundHit.Point + new Vector3(0f, 0.5f, 0f);
        if (RaycastHelper.IsInsideCollision(clearancePoint))
        {
            rejectReason = "inside_col";
            return false;
        }

        if (inFlight)
        {
            if (!RaycastHelper.HasLineOfSight(position, clearancePoint))
            {
                rejectReason = "los";
                return false;
            }

            if (!HasStableGroundFootprint(groundHit.Point))
            {
                rejectReason = "footprint";
                return false;
            }
        }

        if (NavexIPC.IsPluginEnabled())
        {
            if (NavexIPC.QueryIsUnderwater(groundHit.Point))
            {
                rejectReason = "underwater";
                return false;
            }

            if (NavexIPC.IsGroundReady)
            {
                var maxPlanar   = inFlight ? FLIGHT_MESH_MAX_PLANAR_DIST : GROUND_MESH_MAX_PLANAR_DIST;
                var maxVertical = inFlight ? FLIGHT_MESH_MAX_VERTICAL_DELTA : GROUND_MESH_MAX_VERTICAL_DELTA;
                var contains    = NavexIPC.QueryGroundContains(groundHit.Point, maxVertical);
                var nearest     = NavexIPC.QueryGroundNearestPoint(groundHit.Point, maxPlanar, maxVertical);
                if (!contains || nearest is not { } meshPoint)
                {
                    rejectReason = contains ? "mesh_nearest" : "mesh_contains";
                    return false;
                }

                var dx = meshPoint.X - groundHit.Point.X;
                var dz = meshPoint.Z - groundHit.Point.Z;
                if (dx * dx + dz * dz > maxPlanar * maxPlanar ||
                    MathF.Abs(meshPoint.Y - groundHit.Point.Y) > maxVertical)
                {
                    rejectReason = "mesh_dist";
                    return false;
                }
            }
        }

        groundPosition = groundHit.Point;
        return true;
    }

    private static bool HasStableGroundFootprint(Vector3 center)
    {
        ReadOnlySpan<Vector2> offsets =
        [
            new(FOOTPRINT_OFFSET, 0f),
            new(-FOOTPRINT_OFFSET, 0f),
            new(0f, FOOTPRINT_OFFSET),
            new(0f, -FOOTPRINT_OFFSET)
        ];

        var validCount = 0;
        for (var i = 0; i < offsets.Length; i++)
        {
            var probeOrigin = new Vector3(center.X + offsets[i].X, center.Y + 0.6f, center.Z + offsets[i].Y);
            if (!BGCollisionModule.RaycastMaterialFilter(probeOrigin, -Vector3.UnitY, out var hit, 1.6f))
                continue;

            if (TryResolveHitNormal(in hit, out var normal) &&
                normal.Y >= GROUND_MIN_NORMAL_Y &&
                MathF.Abs(hit.Point.Y - center.Y) <= FOOTPRINT_MAX_HEIGHT_DELTA)
                validCount++;
        }

        return validCount >= 3;
    }

    // BGCollision 对地形 Mesh 碰撞体仅填充命中三角形顶点 (V1/V2/V3) 而不写入 RaycastHit.Normal，需回退由顶点叉积求法线。
    internal static bool TryResolveHitNormal(in RaycastHit hit, out Vector3 normal)
    {
        if (float.IsFinite(hit.Normal.X) && float.IsFinite(hit.Normal.Y) && float.IsFinite(hit.Normal.Z))
        {
            var normalLenSq = hit.Normal.LengthSquared();
            if (normalLenSq > 1e-4f)
            {
                normal = hit.Normal / MathF.Sqrt(normalLenSq);
                return true;
            }
        }

        if (float.IsFinite(hit.V1.X) && float.IsFinite(hit.V1.Y) && float.IsFinite(hit.V1.Z) &&
            float.IsFinite(hit.V2.X) && float.IsFinite(hit.V2.Y) && float.IsFinite(hit.V2.Z) &&
            float.IsFinite(hit.V3.X) && float.IsFinite(hit.V3.Y) && float.IsFinite(hit.V3.Z))
        {
            var cross = Vector3.Cross(hit.V2 - hit.V1, hit.V3 - hit.V1);
            var crossLenSq = cross.LengthSquared();
            if (float.IsFinite(crossLenSq) && crossLenSq > 1e-6f)
            {
                normal = cross / MathF.Sqrt(crossLenSq);
                return true;
            }
        }

        normal = default;
        return false;
    }

    public bool RequestDismount()
    {
        if (IsAutomaticActionSuppressed?.Invoke() == true)
            return false;

        if (mountTasks is { IsDisposed: false } pendingMount)
            pendingMount.Abort();
        if (!DalamudServices.Condition.IsOnMount)
            return true;
        if (!CanDismountAtCurrentPosition(allowFlightLanding: false, out _))
            return false;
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
            condition[ConditionFlag.Swimming] ||
            condition[ConditionFlag.Jumping] || condition.IsOccupiedInEvent || condition.IsCasting ||
            type is not (ActionType.Action or ActionType.GeneralAction) ||
            !CanDismountAtCurrentPosition(allowFlightLanding: false, out _))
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
