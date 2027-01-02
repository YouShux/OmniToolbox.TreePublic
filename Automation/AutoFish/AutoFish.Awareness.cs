using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using OmenTools.Dalamud;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Info.Game.Enums;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.Interop.Game.Models;
using OmenTools.OmenService;
using TreeTools.Dalamud;
using TreeTools.Interop;

namespace OmniToolbox.TreePublic;

public enum FishAwarenessResetStep : byte
{
    None = 0,
    QuittingFishing,
    ShoreMovingAway,
    ShoreVerifyCast,
    DutyRequesting,
    DutyWaitingCommence,
    DutyWaitingEnter,
    DutyLeaving,
    DutyWaitingReturn,
    ZoneTeleportFallback
}

public sealed unsafe partial class AutoFish
{
    private const uint   LOG_AWARENESS_HARD               = 3516;
    private const uint   LOG_AWARENESS_SOFT               = 5517;
    private const uint   LOG_AWARENESS_GLOBAL             = 5518;
    private const uint   LOG_MOOCH_EXPIRED                = 5557;
    private const uint   COLLECTABLE_CONFIRM_ADDON_ROW    = 3815;
    private const uint   AWARENESS_RESET_DUTY_ID          = 195;   // 九宫幻卡：幻卡对局室（单人秒排进退消除钓点警戒）
    private const uint   AWARENESS_RESET_DUTY_QUEST_ID    = 65973; // 解锁幻卡对局室的前置任务
    private const float  AWARENESS_MIN_SHORE_SHIFT_DIST   = 10.5f;
    private const long   AWARENESS_DUTY_STEP_TIMEOUT_MS   = 35_000;
    private const string SELECT_YESNO_ADDON_NAME          = "SelectYesno";

    private string                 collectablePromptPrefix = string.Empty;
    private FishAwarenessResetStep awarenessStep;
    private bool                   awarenessHardRequested;
    private bool                   awarenessPending;
    private int                    awarenessShoreShiftCount;
    private Vector3                awarenessOriginPos;
    private float                  awarenessOriginRot;
    private Vector3                awarenessShiftTarget;
    private bool                   awarenessNavDispatched;
    private long                   awarenessStepStartedAt;
    private long                   awarenessNextActionAt;

    private FishAwarenessLevel CurrentAwarenessLevel =>
        awarenessStep != FishAwarenessResetStep.None || !awarenessPending
            ? FishAwarenessLevel.None
            : awarenessHardRequested
                ? FishAwarenessLevel.Hard
                : FishAwarenessLevel.Soft;

    private void BeginAwarenessReset(IPlayerCharacter player, long now)
    {
        if (awarenessStep != FishAwarenessResetStep.None)
            return;

        awarenessPending       = false;
        awarenessOriginPos     = player.Position;
        awarenessOriginRot     = player.Rotation;
        awarenessStep          = FishAwarenessResetStep.QuittingFishing;
        awarenessStepStartedAt = now;
        awarenessNextActionAt  = now;
        statusText             = OmniLoc.Get(this, "Feature.AutoFish.ResettingAwareness");
        DebugLog($"启动钓场警戒消除 hard={awarenessHardRequested} origin=({awarenessOriginPos.X:F1},{awarenessOriginPos.Y:F1},{awarenessOriginPos.Z:F1})");
    }

    private void InitializeAwarenessAndCollectableHooks(FeatureLifetime activation)
    {
        collectablePromptPrefix = ResolveCollectablePromptPrefix();

        LogMessageManager.Instance().RegPost(OnPostLogMessage);
        activation.OnStopping(() => LogMessageManager.Instance().Unreg(OnPostLogMessage));

        var lifecycle = DalamudServices.AddonLifecycle;
        activation.OnStopping(() => lifecycle.UnregisterListener(OnSelectYesnoLifecycle));
        lifecycle.RegisterListener(AddonEvent.PostSetup, SELECT_YESNO_ADDON_NAME, OnSelectYesnoLifecycle);
        lifecycle.RegisterListener(AddonEvent.PostUpdate, SELECT_YESNO_ADDON_NAME, OnSelectYesnoLifecycle);
    }

    private void ResetAwarenessState()
    {
        awarenessStep            = FishAwarenessResetStep.None;
        awarenessHardRequested   = false;
        awarenessPending         = false;
        awarenessShoreShiftCount = 0;
        awarenessOriginPos       = Vector3.Zero;
        awarenessOriginRot       = 0f;
        awarenessShiftTarget     = Vector3.Zero;
        awarenessNavDispatched   = false;
        awarenessStepStartedAt   = 0;
        awarenessNextActionAt    = 0;
    }

    private void OnPostLogMessage(uint logMessageID, LogMessageQueueItem item)
    {
        if (Activation.IsStopping || (!isRunning && !config.AutoAssistManualFishing))
            return;

        switch (logMessageID)
        {
            case LOG_MOOCH_EXPIRED:
                lastCaughtItemID = 0;
                break;

            case LOG_AWARENESS_GLOBAL:
                if (isRunning)
                    Stop(OmniLoc.Get(this, "Feature.AutoFish.GlobalAwareness"));
                break;

            case LOG_AWARENESS_SOFT:
            case LOG_AWARENESS_HARD:
                if (!isRunning || !config.AutoResetAwareness)
                    return;

                var isHard = logMessageID == LOG_AWARENESS_HARD;
                if (awarenessStep == FishAwarenessResetStep.ShoreVerifyCast)
                {
                    // 换位验证抛竿仍触发警戒 -> 直接升级至对局室进退重置
                    awarenessHardRequested = true;
                    awarenessStep          = FishAwarenessResetStep.QuittingFishing;
                    awarenessStepStartedAt = Environment.TickCount64;
                    awarenessNextActionAt  = awarenessStepStartedAt;
                    return;
                }

                if (awarenessStep != FishAwarenessResetStep.None)
                    return;

                awarenessPending       = true;
                awarenessHardRequested |= isHard;
                DebugLog($"收到钓场警戒提示 logId={logMessageID} hard={isHard}");
                break;
        }
    }

    private void OnSelectYesnoLifecycle(AddonEvent type, AddonArgs args)
    {
        if (Activation.IsStopping || !config.AutoConfirmCollectable)
            return;
        if (!isRunning && !config.AutoAssistManualFishing)
            return;

        var handler = GetFishingHandler();
        if (handler == null || handler->State != FishingState.ConfirmingCollectable)
            return;

        // 收藏品预备卡窗生效期间保留确认窗不点，待开窗瞬间由求解器放行。
        if (ShouldHoldCollectableForWindow())
            return;

        var addon = (AddonSelectYesno*)args.Addon.Address;
        if (addon == null)
            return;

        var accept = ShouldAcceptCollectable();
        TryClickCollectableYesno(addon, accept);
    }

    private bool ShouldHoldCollectableForWindow()
    {
        if (!isRunning || !config.WaitForWindow || !config.UseCollectablePrepHold)
            return false;
        if (targetCatalogEntry is not { HasEffectiveWindowRestriction: true, RequiresPredators: true })
            return false;

        RefreshFishingWindow(Environment.TickCount64, force: true);
        if (currentWindowStatus.IsOpenNow)
            return false;

        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is not null && HasStatus(player, AutoFishSolver.STATUS_FISHERS_INTUITION))
            return false;

        return CanCompleteAllPredatorsWithYield(Math.Max(1, lastHookPredictedYield)) &&
               DoesFishSupportCollectable(activeGoalFishID);
    }

    private bool ShouldAcceptCollectable()
    {
        if (isRunning && activeGoalFishID != 0 && activeGoalFishID != targetItemID)
            return false;

        if (isRunning && targetItemID != 0 && IsItemAlwaysCollectable(targetItemID))
            return true;

        var player = DalamudServices.ObjectTable.LocalPlayer;
        return player is not null && HasStatus(player, AutoFishSolver.STATUS_COLLECTORS_GLOVE);
    }

    private bool TryConfirmCollectableDialog(bool accept)
    {
        var ptr = DalamudServices.GameGUI.GetAddonByName(SELECT_YESNO_ADDON_NAME);
        if (ptr == nint.Zero)
            return false;

        return TryClickCollectableYesno((AddonSelectYesno*)ptr.Address, accept);
    }

    private bool TryClickCollectableYesno(AddonSelectYesno* addon, bool accept)
    {
        if (addon == null || !addon->AtkUnitBase.IsAddonAndNodesReady() || addon->AtkValuesCount == 0)
            return false;

        var val = addon->AtkValues[0];
        if (val.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) ||
            !val.String.HasValue)
            return false;

        var prompt = GameUIHelper.NormalizePromptLine(new ReadOnlySeStringSpan(val.String.AsSpan()).ToString());
        if (string.IsNullOrEmpty(prompt))
            return false;

        if (!string.IsNullOrEmpty(collectablePromptPrefix) &&
            !prompt.StartsWith(collectablePromptPrefix, StringComparison.Ordinal))
            return false;

        var checkbox = addon->ConfirmCheckBox;
        if (checkbox != null && checkbox->OwnerNode != null && checkbox->OwnerNode->AtkResNode.IsVisible())
            return false;

        var targetButton = accept ? addon->YesButton : addon->NoButton;
        if (targetButton == null || targetButton->OwnerNode == null ||
            !targetButton->OwnerNode->AtkResNode.IsVisible() || !targetButton->IsEnabled)
            return false;

        addon->AtkUnitBase.Callback(accept ? 0 : 1);
        return true;
    }

    private static string ResolveCollectablePromptPrefix()
    {
        if (!LuminaGetter.TryGetRow<Addon>(COLLECTABLE_CONFIRM_ADDON_ROW, out var row) || row.Text.IsEmpty)
            return string.Empty;

        var raw = row.Text.ToString();
        var nl = raw.IndexOfAny(['\r', '\n']);
        var firstLine = nl > 0 ? raw[..nl] : raw;
        return GameUIHelper.NormalizePromptLine(firstLine);
    }

    /// <summary>
    ///     执行钓场警戒消除流程（两级恢复）：
    ///     1. 优先沿岸换至距离原警戒点 >=10.5m 的另一安全岸点试抛；
    ///     2. 若仍提示硬警戒（3516）或无远处安全岸点，则复刻 DR 幻卡对局室单人秒进退重置钓场警戒并原位续钓；
    ///     未解锁幻卡对局室时回退至同图最近以太之光传送重返。
    /// </summary>
    private bool TickAwarenessRecovery(IPlayerCharacter player, long now)
    {
        if (awarenessStep == FishAwarenessResetStep.None)
        {
            if (!awarenessPending)
                return false;

            // 处于钓鱼持竿循环中时，由求解器结合鱼识爆发与咬钩阶段决定何时下发 TriggerAwarenessReset；
            // 仅在已脱竿时直接启动消除流程。
            var inFishing = IsInFishingStance(GetFishingHandler());
            if (inFishing)
                return false;

            BeginAwarenessReset(player, now);
        }

        if (now - awarenessStepStartedAt > AWARENESS_DUTY_STEP_TIMEOUT_MS &&
            awarenessStep is not (FishAwarenessResetStep.DutyWaitingEnter or FishAwarenessResetStep.DutyWaitingReturn))
        {
            // 单步超时兜底：重置状态并重新定位安全岸点继续，避免卡死
            NavexNavigation.StopPathfind();
            awarenessNavDispatched = false;
            awarenessStep          = FishAwarenessResetStep.None;
            awarenessHardRequested = false;
            arrivedAtCandidate     = false;
            return false;
        }

        switch (awarenessStep)
        {
            case FishAwarenessResetStep.QuittingFishing:
                if (IsInFishingStance(GetFishingHandler()))
                {
                    if (now >= awarenessNextActionAt)
                    {
                        TryQuitFishing();
                        awarenessNextActionAt = now + 500;
                    }
                    return true;
                }

                if (DalamudServices.Condition.IsOccupiedInEvent)
                    return true;

                // 优先尝试同钓场远处安全岸点换位；若已换位仍触发硬警戒或无远点，升级至对局室进退重置。
                if ((!awarenessHardRequested || awarenessShoreShiftCount == 0) &&
                    TryPickDistantShoreCandidate(awarenessOriginPos, out var shiftPos))
                {
                    awarenessShiftTarget   = shiftPos;
                    awarenessNavDispatched = false;
                    awarenessStep          = FishAwarenessResetStep.ShoreMovingAway;
                    awarenessStepStartedAt = now;
                    awarenessNextActionAt  = now + 300;
                    awarenessShoreShiftCount++;
                    return true;
                }

                if (!DalamudServices.Condition[ConditionFlag.BoundByDuty] &&
                    QuestManager.IsQuestComplete(AWARENESS_RESET_DUTY_QUEST_ID))
                {
                    awarenessStep          = FishAwarenessResetStep.DutyRequesting;
                    awarenessStepStartedAt = now;
                    awarenessNextActionAt  = now + 400;
                    return true;
                }

                // 未解锁幻卡对局室：回退同图最近以太之光传送再回原钓点
                awarenessStep          = FishAwarenessResetStep.ZoneTeleportFallback;
                awarenessStepStartedAt = now;
                awarenessNextActionAt  = now + 400;
                return true;

            case FishAwarenessResetStep.ShoreMovingAway:
                return TickAwarenessShoreShift(player, now);

            case FishAwarenessResetStep.ShoreVerifyCast:
                if (IsInFishingStance(GetFishingHandler()))
                {
                    // 成功入竿且超过 1.2s 未再收到 3516/5517 -> 换位消警戒完成
                    if (now - awarenessStepStartedAt >= 1_200)
                    {
                        awarenessStep          = FishAwarenessResetStep.None;
                        awarenessHardRequested = false;
                        ClearTransientCastExpectations();
                        lastProgressAt         = now;
                        return false;
                    }
                    return true;
                }

                if (now >= awarenessNextActionAt)
                {
                    var facing = ComputeWaterFacingRotation(player.Position, targetWaterCenter, 0);
                    FaceDirection(player, facing);
                    UseFishingAction(AutoFishSolver.ACTION_CAST);
                    awarenessNextActionAt = now + 900;
                }
                return true;

            case FishAwarenessResetStep.DutyRequesting:
                if (now < awarenessNextActionAt)
                    return true;

                if (DalamudServices.Condition[ConditionFlag.BoundByDuty])
                {
                    awarenessStep          = FishAwarenessResetStep.DutyLeaving;
                    awarenessStepStartedAt = now;
                    return true;
                }

                if (ContentsFinderHelper.RequestDutyNormal(AWARENESS_RESET_DUTY_ID, ContentsFinderOption.Default))
                {
                    awarenessStep          = FishAwarenessResetStep.DutyWaitingCommence;
                    awarenessStepStartedAt = now;
                    awarenessNextActionAt  = now + 500;
                }
                else
                {
                    awarenessStep          = FishAwarenessResetStep.ZoneTeleportFallback;
                    awarenessStepStartedAt = now;
                    awarenessNextActionAt  = now + 400;
                }
                return true;

            case FishAwarenessResetStep.DutyWaitingCommence:
                if (GameState.ContentFinderCondition == AWARENESS_RESET_DUTY_ID)
                {
                    awarenessStep          = FishAwarenessResetStep.DutyLeaving;
                    awarenessStepStartedAt = now;
                    awarenessNextActionAt  = now + 600;
                    return true;
                }

                if (now >= awarenessNextActionAt)
                {
                    if (AutoCommenceDuty.TryCommence(AWARENESS_RESET_DUTY_ID))
                    {
                        awarenessStep          = FishAwarenessResetStep.DutyWaitingEnter;
                        awarenessStepStartedAt = now;
                        awarenessNextActionAt  = now + 1_000;
                    }
                    else
                    {
                        awarenessNextActionAt = now + 350;
                    }
                }
                return true;

            case FishAwarenessResetStep.DutyWaitingEnter:
                if (GameState.ContentFinderCondition == AWARENESS_RESET_DUTY_ID &&
                    UIModule.IsScreenReady() &&
                    !DalamudServices.Condition.IsBetweenAreas)
                {
                    awarenessStep          = FishAwarenessResetStep.DutyLeaving;
                    awarenessStepStartedAt = now;
                    awarenessNextActionAt  = now + 400;
                }
                else if (now - awarenessStepStartedAt > 45_000)
                {
                    awarenessStep          = FishAwarenessResetStep.None;
                    awarenessHardRequested = false;
                }
                return true;

            case FishAwarenessResetStep.DutyLeaving:
                if (!DalamudServices.Condition[ConditionFlag.BoundByDuty] &&
                    GameState.ContentFinderCondition == 0)
                {
                    awarenessStep          = FishAwarenessResetStep.DutyWaitingReturn;
                    awarenessStepStartedAt = now;
                    return true;
                }

                if (now >= awarenessNextActionAt && UIModule.IsScreenReady() && !DalamudServices.Condition.IsBetweenAreas)
                {
                    ExecuteCommandManager.Instance().ExecuteCommand(ExecuteCommandFlag.NotifyTerritoryReady);
                    DutyCommand.Leave();
                    awarenessNextActionAt = now + 1_200;
                }
                return true;

            case FishAwarenessResetStep.DutyWaitingReturn:
                if (!DalamudServices.Condition[ConditionFlag.BoundByDuty] &&
                    GameState.ContentFinderCondition == 0 &&
                    UIModule.IsScreenReady() &&
                    !DalamudServices.Condition.IsBetweenAreas)
                {
                    // 已返回原位且钓场警戒清空，恢复朝向并重置残留状态预期后继续主钓鱼循环
                    FaceDirection(player, awarenessOriginRot);
                    awarenessStep            = FishAwarenessResetStep.None;
                    awarenessHardRequested   = false;
                    awarenessShoreShiftCount = 0;
                    arrivedAtCandidate       = true;
                    castAngleAttempts        = 0;
                    ClearTransientCastExpectations();
                    lastProgressAt           = now;
                    nextActionAt             = now + 600;
                    return false;
                }
                return true;

            case FishAwarenessResetStep.ZoneTeleportFallback:
                if (now < awarenessNextActionAt)
                    return true;

                if (!isTeleportBusy())
                {
                    var teleportRef = ResolveSpotTeleportReference(targetSpotID, targetTerritoryID, targetWaterCenter, config.CachedSpots);
                    var ok = tryTeleportToNearest(targetTerritoryID, teleportRef);
                    awarenessStep            = FishAwarenessResetStep.None;
                    awarenessHardRequested   = false;
                    awarenessShoreShiftCount = 0;
                    arrivedAtCandidate       = false;
                    navDispatched            = false;
                    ClearTransientCastExpectations();
                    nextActionAt             = now + (ok ? 2_200 : 1_000);
                    return false;
                }
                return true;
        }

        return false;
    }

    private bool TickAwarenessShoreShift(IPlayerCharacter player, long now)
    {
        var distSq = Vector3.DistanceSquared(player.Position, awarenessShiftTarget);
        if (distSq <= 2.2f * 2.2f && MathF.Abs(player.Position.Y - awarenessShiftTarget.Y) <= 2.5f)
        {
            NavexNavigation.StopPathfind();
            awarenessNavDispatched = false;

            if (DalamudServices.Condition[ConditionFlag.Mounted])
            {
                if (now >= awarenessNextActionAt)
                {
                    AutoMount.TryDismountNow(autoMount, forceNativeWhileFlying: true);
                    awarenessNextActionAt = now + 650;
                }
                return true;
            }

            awarenessStep          = FishAwarenessResetStep.ShoreVerifyCast;
            awarenessStepStartedAt = now;
            awarenessNextActionAt  = now + 300;
            return true;
        }

        if (!NavexNavigation.IsPluginEnabled() || !NavexNavigation.IsGroundReady)
        {
            awarenessStep          = FishAwarenessResetStep.DutyRequesting;
            awarenessStepStartedAt = now;
            return true;
        }

        if (!awarenessNavDispatched)
        {
            if (now < awarenessNextActionAt)
                return true;

            if (NavexNavigation.PathfindAndMoveToClosely(awarenessShiftTarget, fly: false, 1.5f))
            {
                awarenessNavDispatched = true;
                awarenessNextActionAt  = now + 450;
            }
            else
            {
                awarenessStep          = FishAwarenessResetStep.DutyRequesting;
                awarenessStepStartedAt = now;
            }
            return true;
        }

        var planInfo = NavexNavigation.GetActiveMovePlanInfo();
        if (planInfo.State == NavexIPC.PlanState.Ready)
        {
            NavexNavigation.ExecuteActiveMovePlan();
            return true;
        }

        if (planInfo.State is NavexIPC.PlanState.Planning or NavexIPC.PlanState.Moving or NavexIPC.PlanState.Paused)
            return true;

        NavexNavigation.StopPathfind();
        awarenessNavDispatched = false;
        if (distSq <= 4.5f * 4.5f)
        {
            awarenessStep          = FishAwarenessResetStep.ShoreVerifyCast;
            awarenessStepStartedAt = now;
            awarenessNextActionAt  = now + 300;
            return true;
        }

        awarenessStep          = FishAwarenessResetStep.DutyRequesting;
        awarenessStepStartedAt = now;
        return true;
    }

    private bool TryPickDistantShoreCandidate(Vector3 alertedPos, out Vector3 targetPos)
    {
        targetPos = Vector3.Zero;
        var minDistSq = AWARENESS_MIN_SHORE_SHIFT_DIST * AWARENESS_MIN_SHORE_SHIFT_DIST;
        var bestDistSq = float.MaxValue;

        for (var i = 0; i < shoreCandidates.Count; i++)
        {
            var pos = shoreCandidates[i].Position;
            var dSq = Vector3.DistanceSquared(alertedPos, pos);
            if (dSq >= minDistSq && dSq < bestDistSq)
            {
                bestDistSq = dSq;
                targetPos  = pos;
            }
        }

        return bestDistSq < float.MaxValue;
    }
}
