using OmniToolbox.Collections;
using OmniToolbox.Common.Fishing;

namespace OmniToolbox.TreePublic;

public enum FishScheduleSkipReason : byte
{
    None = 0,
    Caught,
    MissingFolklore,
    MissingBait,
    NoSpot,
    Cooldown
}

public enum FishScheduleDecisionKind : byte
{
    None = 0,
    FishNow,
    PreWindowPrep,
    WaitForNextWindow,
    Completed
}

public readonly record struct FishScheduleCandidate
(
    uint                FishItemID,
    uint                FishParameterID,
    string              FishName,
    uint                SpotID,
    uint                TerritoryID,
    FishTier            Tier,
    bool                HasTimeRestriction,
    bool                HasWeatherRestriction,
    bool                RequiresPredators,
    bool                IsCaught,
    bool                IsFolkloreUnlocked,
    bool                HasUsableBait,
    bool                CanAutoBuyBait,
    FishingWindowStatus Window,
    long                CooldownUntilUnixSec = 0,
    bool                RequiresMooch        = false
)
{
    public bool HasWindowRestriction => HasTimeRestriction || HasWeatherRestriction;

    public long PrepLeadSec => AutoFishSolver.ComputePreWindowLeadSeconds(Tier, RequiresPredators, RequiresMooch);

    public FishScheduleSkipReason GetStaticSkipReason()
    {
        if (IsCaught)
            return FishScheduleSkipReason.Caught;
        if (SpotID == 0)
            return FishScheduleSkipReason.NoSpot;
        if (!IsFolkloreUnlocked)
            return FishScheduleSkipReason.MissingFolklore;
        if (!HasUsableBait && !CanAutoBuyBait)
            return FishScheduleSkipReason.MissingBait;
        return FishScheduleSkipReason.None;
    }
}

public readonly record struct FishScheduleDecision
(
    FishScheduleDecisionKind Kind,
    uint                     FishItemID,
    long                     WaitSeconds,
    int                      PriorityScore,
    bool                     ShouldPreemptCurrent,
    string                   Reason
);

public readonly record struct OrderedFishScheduleEntry
(
    FishScheduleCandidate  Candidate,
    int                    PriorityScore,
    FishScheduleSkipReason SkipReason,
    bool                   IsActive,
    bool                   IsInCooldown,
    long                   CooldownRemainSec
);

/// <summary>
///     纯函数多鱼抢占式窗口调度器：在待补图鉴池中按稀有度、窗口稀缺度与剩余时间动态排序，
///     支持高优先级鱼王进窗前抢占常驻鱼、单鱼关窗/已钓/失败冷却后无缝切换下一目标。
/// </summary>
public static class AutoFishScheduler
{
    public const long MIN_OPEN_REMAIN_SEC        = 90;
    public const int  PREEMPT_HYSTERESIS_MARGIN  = 120;
    public const int  TIER_A_OPEN_BAND           = 1000;
    public const int  TIER_A_PREP_BAND           = 850;
    public const int  TIER_B_UNRESTRICTED_BAND   = 200;

    /// <summary>
    ///     返回与 <see cref="DecideNext" /> 完全一致优先级的排序视图，供独立窗口展示调度顺序队列。
    /// </summary>
    public static List<OrderedFishScheduleEntry> OrderCandidates
    (
        ReadOnlySpan<FishScheduleCandidate> candidates,
        uint                                activeFishItemID,
        uint                                currentTerritoryID,
        uint                                currentSpotID,
        long                                nowUnix
    )
    {
        var result = new List<OrderedFishScheduleEntry>(candidates.Length);
        for (var i = 0; i < candidates.Length; i++)
        {
            ref readonly var c = ref candidates[i];
            if (c.IsCaught)
                continue;

            var skip = c.GetStaticSkipReason();
            var isActive = activeFishItemID != 0 && c.FishItemID == activeFishItemID;
            var cdRemain = c.CooldownUntilUnixSec > nowUnix ? c.CooldownUntilUnixSec - nowUnix : 0L;
            var inCooldown = skip == FishScheduleSkipReason.None && cdRemain > 0;
            var score = skip == FishScheduleSkipReason.None && !inCooldown
                ? ComputePriorityScore(in c, currentTerritoryID, currentSpotID, isActiveFish: isActive)
                : 0;

            result.Add(new OrderedFishScheduleEntry(
                Candidate: c,
                PriorityScore: score,
                SkipReason: skip,
                IsActive: isActive,
                IsInCooldown: inCooldown,
                CooldownRemainSec: cdRemain));
        }

        result.Sort(static (a, b) =>
        {
            if (a.IsActive != b.IsActive)
                return a.IsActive ? -1 : 1;

            var rankA = GetDisplayBandRank(in a);
            var rankB = GetDisplayBandRank(in b);
            var rankCmp = rankA.CompareTo(rankB);
            if (rankCmp != 0)
                return rankCmp;

            // 同段排序：可钓/预备段按分数降序；待开窗段按距开窗时间升序；冷却段按剩余冷却升序
            if (rankA == 0)
            {
                var scoreCmp = b.PriorityScore.CompareTo(a.PriorityScore);
                if (scoreCmp != 0)
                    return scoreCmp;
            }
            else if (rankA == 1)
            {
                var waitA = a.Candidate.Window.HasWindow && a.Candidate.Window.StartsInSeconds > 0
                    ? a.Candidate.Window.StartsInSeconds
                    : long.MaxValue;
                var waitB = b.Candidate.Window.HasWindow && b.Candidate.Window.StartsInSeconds > 0
                    ? b.Candidate.Window.StartsInSeconds
                    : long.MaxValue;
                var waitCmp = waitA.CompareTo(waitB);
                if (waitCmp != 0)
                    return waitCmp;
            }
            else if (rankA == 2)
            {
                var cdCmp = a.CooldownRemainSec.CompareTo(b.CooldownRemainSec);
                if (cdCmp != 0)
                    return cdCmp;
            }

            return a.Candidate.FishItemID.CompareTo(b.Candidate.FishItemID);
        });

        return result;
    }

    private static int GetDisplayBandRank(in OrderedFishScheduleEntry entry)
    {
        if (entry.SkipReason != FishScheduleSkipReason.None)
            return 3;
        if (entry.IsInCooldown)
            return 2;
        return entry.PriorityScore > 0 ? 0 : 1;
    }

    public static int ComputePriorityScore
    (
        in FishScheduleCandidate c,
        uint                     currentTerritoryID,
        uint                     currentSpotID,
        bool                     isActiveFish = false
    )
    {
        var baseScore = c.Tier switch
        {
            FishTier.LivingLegend => 400,
            FishTier.BigFish      => 250,
            _                     => 100
        };

        var scarcity = (c.HasWeatherRestriction, c.HasTimeRestriction) switch
        {
            (true, true)  => 120,
            (true, false) => 80,
            (false, true) => 50,
            _             => 0
        };

        var predatorBonus = c.RequiresPredators ? 40 : 0;

        if (!c.HasWindowRestriction)
        {
            var locality = currentSpotID != 0 && c.SpotID == currentSpotID
                ? 30
                : currentTerritoryID != 0 && c.TerritoryID == currentTerritoryID
                    ? 15
                    : 0;
            return TIER_B_UNRESTRICTED_BAND + baseScore + predatorBonus + locality;
        }

        if (c.Window.IsOpenNow)
        {
            if (!isActiveFish && c.Window.EndsInSeconds > 0 && c.Window.EndsInSeconds < MIN_OPEN_REMAIN_SEC)
                return 0;

            var clampedRem = Math.Clamp(c.Window.EndsInSeconds, 0L, 600L);
            var urgency = (int)((600L - clampedRem) / 10L);
            return TIER_A_OPEN_BAND + baseScore + scarcity + predatorBonus + urgency;
        }

        if (c.Window.HasWindow && c.Window.StartsInSeconds > 0 && c.Window.StartsInSeconds <= c.PrepLeadSec)
        {
            var proximity = (int)Math.Clamp((c.PrepLeadSec - c.Window.StartsInSeconds) / 30L, 0L, 30L);
            return TIER_A_PREP_BAND + baseScore + scarcity + predatorBonus + proximity;
        }

        return 0;
    }

    public static FishScheduleDecision DecideNext
    (
        ReadOnlySpan<FishScheduleCandidate> candidates,
        uint                                activeFishItemID,
        bool                                isActiveBusyInBiteOrIntuition,
        uint                                currentTerritoryID,
        uint                                currentSpotID,
        long                                nowUnix
    )
    {
        var hasEligible = false;
        var hasActive = false;
        FishScheduleCandidate active = default;
        var activeScore = 0;

        var hasBest = false;
        FishScheduleCandidate best = default;
        var bestScore = 0;

        var hasNextWait = false;
        FishScheduleCandidate nextWait = default;
        var nextWaitSec = long.MaxValue;

        for (var i = 0; i < candidates.Length; i++)
        {
            ref readonly var c = ref candidates[i];
            if (c.GetStaticSkipReason() != FishScheduleSkipReason.None)
                continue;

            hasEligible = true;

            if (c.CooldownUntilUnixSec > nowUnix)
            {
                var cdRemain = c.CooldownUntilUnixSec - nowUnix;
                if (cdRemain < nextWaitSec)
                {
                    hasNextWait = true;
                    nextWait    = c;
                    nextWaitSec = cdRemain;
                }
                continue;
            }

            var isCurrent = activeFishItemID != 0 && c.FishItemID == activeFishItemID;
            var score = ComputePriorityScore(in c, currentTerritoryID, currentSpotID, isActiveFish: isCurrent);

            if (isCurrent)
            {
                hasActive   = true;
                active      = c;
                activeScore = score;
            }

            if (score > 0)
            {
                if (!hasBest ||
                    score > bestScore ||
                    (score == bestScore && c.FishItemID < best.FishItemID))
                {
                    hasBest   = true;
                    best      = c;
                    bestScore = score;
                }
            }
            else if (c.HasWindowRestriction)
            {
                var startsIn = c.Window.HasWindow && c.Window.StartsInSeconds > 0
                    ? c.Window.StartsInSeconds
                    : long.MaxValue;
                if (!hasNextWait || startsIn < nextWaitSec)
                {
                    hasNextWait = true;
                    nextWait    = c;
                    nextWaitSec = startsIn;
                }
            }
        }

        if (!hasEligible)
            return new(FishScheduleDecisionKind.Completed, 0, 0, 0, activeFishItemID != 0, "all_completed");

        if (!hasBest)
        {
            if (isActiveBusyInBiteOrIntuition && activeFishItemID != 0)
                return new(FishScheduleDecisionKind.FishNow, activeFishItemID, 0, activeScore, false, "finish_current_bite");

            var waitSec = hasNextWait && nextWaitSec < long.MaxValue ? nextWaitSec : 0L;
            var targetID = hasNextWait ? nextWait.FishItemID : 0u;
            var shouldStopActive = activeFishItemID != 0;
            return new(FishScheduleDecisionKind.WaitForNextWindow, targetID, waitSec, 0, shouldStopActive, "wait_next_window");
        }

        // 当前目标仍在池中且仍处于有效可钓/预备期
        if (hasActive && activeScore > 0)
        {
            if (best.FishItemID == active.FishItemID)
            {
                var sameKind = active.HasWindowRestriction && !active.Window.IsOpenNow
                    ? FishScheduleDecisionKind.PreWindowPrep
                    : FishScheduleDecisionKind.FishNow;
                return new(sameKind, active.FishItemID, active.Window.StartsInSeconds, activeScore, false, "continue_current");
            }

            if (isActiveBusyInBiteOrIntuition)
            {
                return new(FishScheduleDecisionKind.FishNow, active.FishItemID, 0, activeScore, false, "protect_active_bite_or_intuition");
            }

            var activeIsUnrestricted = !active.HasWindowRestriction;
            var bestIsWindowed = best.HasWindowRestriction;
            if (activeIsUnrestricted && bestIsWindowed)
            {
                var preemptKind = !best.Window.IsOpenNow
                    ? FishScheduleDecisionKind.PreWindowPrep
                    : FishScheduleDecisionKind.FishNow;
                return new(preemptKind, best.FishItemID, best.Window.StartsInSeconds, bestScore, true, "preempt_for_window_fish");
            }

            if (bestScore >= activeScore + PREEMPT_HYSTERESIS_MARGIN)
            {
                var preemptKind = best.HasWindowRestriction && !best.Window.IsOpenNow
                    ? FishScheduleDecisionKind.PreWindowPrep
                    : FishScheduleDecisionKind.FishNow;
                return new(preemptKind, best.FishItemID, best.Window.StartsInSeconds, bestScore, true, "preempt_for_higher_tier");
            }

            var stickKind = active.HasWindowRestriction && !active.Window.IsOpenNow
                ? FishScheduleDecisionKind.PreWindowPrep
                : FishScheduleDecisionKind.FishNow;
            return new(stickKind, active.FishItemID, active.Window.StartsInSeconds, activeScore, false, "stick_current");
        }

        // 当前目标已钓获、关窗或无运行任务
        if (isActiveBusyInBiteOrIntuition && activeFishItemID != 0)
            return new(FishScheduleDecisionKind.FishNow, activeFishItemID, 0, activeScore, false, "finish_current_bite");

        var nextKind = best.HasWindowRestriction && !best.Window.IsOpenNow
            ? FishScheduleDecisionKind.PreWindowPrep
            : FishScheduleDecisionKind.FishNow;
        var shouldSwitch = activeFishItemID != 0 && activeFishItemID != best.FishItemID;
        var reason = activeFishItemID == 0 ? "start_best" : "current_done_or_closed";
        return new(nextKind, best.FishItemID, best.Window.StartsInSeconds, bestScore, shouldSwitch, reason);
    }
}
