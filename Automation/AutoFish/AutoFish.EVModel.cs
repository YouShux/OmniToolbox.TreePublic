using OmniToolbox.Common.Fishing;

namespace OmniToolbox.TreePublic;

public readonly record struct FishEVDecision
(
    bool   Recommended,
    float  ExpectedGain,
    string Reason
);

/// <summary>
///     可解释的钓鱼期望产率（EV）评估层：基于按饵实测咬钩率、钓场竞争池、咬钩窗经验分布、
///     剩余窗口时间与采集力机会成本，给出拍击水面、撒饵、早断平息与放竿跳过的数值决策。
/// </summary>
public static class AutoFishEVModel
{
    private const float CAST_OVERHEAD_SEC       = 4.5f;
    private const float DEFAULT_BITE_SEC        = 14.0f;
    private const float CHUM_WAIT_FACTOR        = 0.52f;
    private const float SLAP_EV_LIFT_THRESHOLD  = 0.22f;
    private const float MIN_CHUM_TIME_SAVED_SEC = 2.8f;

    public static float EstimateCastCycleSeconds(FishCatalogEntry? goal, bool hasChum)
    {
        var waitSec = goal is { HasBiteTimer: true }
            ? Math.Clamp(goal.BiteMedianSec, 4.0f, 35.0f)
            : DEFAULT_BITE_SEC;
        if (hasChum)
            waitSec *= CHUM_WAIT_FACTOR;

        return CAST_OVERHEAD_SEC + waitSec;
    }

    public static float ComputeExpectedYieldPerSecond
    (
        in FishSolverState s,
        FishCatalogEntry?  goal,
        bool               withSlap,
        bool               withChum
    )
    {
        var baseProb = s.Competition.HasEmpiricalRates && s.Competition.TargetBiteRate > 0f
            ? Math.Clamp(s.Competition.TargetBiteRate, 0.01f, 0.99f)
            : 1.0f / Math.Max(1, s.Competition.TotalFishOnBait);

        if (withSlap && s.Competition.HasEmpiricalRates && s.LastCaughtBiteRate > 0f)
        {
            var removed = Math.Clamp(s.LastCaughtBiteRate, 0.001f, 0.95f);
            baseProb = MathF.Min(1.0f, baseProb / (1.0f - removed));
        }
        else if (withSlap && s.Competition.TotalFishOnBait >= 2)
        {
            baseProb = MathF.Min(1.0f, baseProb * (s.Competition.TotalFishOnBait / (float)(s.Competition.TotalFishOnBait - 1)));
        }

        var expectedHookYield = 1.0f;
        var isBigFish = goal is { IsBigFish: true };
        var willAcceptCollectable = !s.IsHuntingPredator && (s.TargetRequiresCollectable || s.HasCollectorsGlove);
        if (!isBigFish && !willAcceptCollectable && !s.HasPatience && (s.HasIdenticalCast || s.Competition.TargetTugIsUnique || s.IsMoochCast))
        {
            var rem = s.IsHuntingPredator ? s.RemainingPredatorCount : s.RemainingTargetCount;
            if (rem >= 3 && s.Skills.CanTripleHook && s.CurrentGP >= AutoFishSolver.GP_TRIPLE_HOOK)
                expectedHookYield = 3.0f;
            else if (rem >= 2 && s.Skills.CanDoubleHook && s.CurrentGP >= AutoFishSolver.GP_DOUBLE_HOOK)
                expectedHookYield = 2.0f;
        }

        var cycleSec = EstimateCastCycleSeconds(goal, withChum);
        return (baseProb * expectedHookYield) / MathF.Max(1.0f, cycleSec);
    }

    public static FishEVDecision EvaluateSurfaceSlap
    (
        in FishSolverState s,
        FishCatalogEntry   goal,
        int                effectiveRemaining,
        bool               isBigFishGoal,
        FishExecutionPhase phase,
        uint               multiHookReserve = 0
    )
    {
        var hooksetReserve = s.HasPatience ? AutoFishSolver.GP_HOOKSET : 0u;
        if (s.HasSurfaceSlap ||
            s.HasIdenticalCast ||
            !s.CanSurfaceSlapPrevious ||
            s.LastCaughtItemID == 0 ||
            s.LastCaughtItemID == goal.ItemID ||
            !s.Skills.CanSurfaceSlapAction ||
            s.CurrentGP < AutoFishSolver.GP_SURFACE_SLAP + hooksetReserve)
            return new(false, 0f, "slap_precondition_unmet");

        for (var i = 0; i < goal.MoochChain.Length; i++)
        {
            if (goal.MoochChain[i] == s.LastCaughtItemID)
                return new(false, 0f, "slap_skip_mooch_step");
        }

        if (multiHookReserve > 0 && s.CurrentGP < AutoFishSolver.GP_SURFACE_SLAP + multiHookReserve + hooksetReserve)
            return new(false, 0f, "slap_preserve_multi_hook_gp");

        // 唯一竿型普通鱼优先保留双提 GP，避免盲拍导致失去多提收益。
        if (!isBigFishGoal &&
            s.Competition.TargetTugIsUnique &&
            effectiveRemaining >= 2 &&
            s.CurrentGP < AutoFishSolver.GP_SURFACE_SLAP + AutoFishSolver.GP_DOUBLE_HOOK + hooksetReserve)
            return new(false, 0f, "slap_preserve_multi_hook_gp");

        // 鱼识爆发临近结束且 GP 紧张时，优先把剩余 GP 留给最后 1-2 次撒饵。
        if (phase == FishExecutionPhase.IntuitionBurst &&
            s.WindowEndsInSec is > 0 and < 25 &&
            s.CurrentGP < AutoFishSolver.GP_SURFACE_SLAP + AutoFishSolver.GP_CHUM + hooksetReserve)
            return new(false, 0f, "slap_window_closing_save_chum");

        if (s.Competition.HasEmpiricalRates && s.LastCaughtBiteRate > 0f)
        {
            var pJunk = Math.Clamp(s.LastCaughtBiteRate, 0.001f, 0.95f);
            var liftRatio = pJunk / (1.0f - pJunk);

            var protectionFactor = 1.15f;
            if (phase == FishExecutionPhase.PreWindowPrep)
                protectionFactor = 1.60f;
            else if (isBigFishGoal || phase == FishExecutionPhase.IntuitionBurst)
                protectionFactor = 1.50f;
            else if (s.Competition.BestSurfaceSlapFishID == s.LastCaughtItemID)
                protectionFactor = 1.45f;

            var weightedGain = liftRatio * protectionFactor;
            if (weightedGain >= SLAP_EV_LIFT_THRESHOLD)
            {
                var reason = phase == FishExecutionPhase.PreWindowPrep
                    ? "pre_window_surface_slap"
                    : "surface_slap";
                return new(true, weightedGain, reason);
            }

            return new(false, weightedGain, "slap_low_empirical_ev");
        }

        if (s.Competition.SameTugCompetitors > 0 || s.Competition.TotalFishOnBait >= 3)
        {
            var fallbackReason = phase == FishExecutionPhase.PreWindowPrep
                ? "pre_window_surface_slap"
                : "surface_slap";
            return new(true, 0.25f, fallbackReason);
        }

        return new(false, 0f, "slap_no_competition");
    }

    public static FishEVDecision EvaluateChum
    (
        in FishSolverState s,
        FishCatalogEntry   goal,
        int                effectiveRemaining,
        bool               isBigFishGoal,
        FishExecutionPhase phase,
        uint               multiHookReserve = 0
    )
    {
        var hooksetReserve = s.HasPatience ? AutoFishSolver.GP_HOOKSET : 0u;
        if (s.HasChum || !s.Skills.CanChum || s.CurrentGP < AutoFishSolver.GP_CHUM + hooksetReserve)
            return new(false, 0f, "chum_precondition_unmet");

        // 窗前预备阶段（非追赶已开窗前置鱼）不消耗撒饵，留满 GP 进入正式窗口。
        if (phase == FishExecutionPhase.PreWindowPrep && (!s.IsHuntingPredator || (!s.IsGoalWindowOpen && !s.HasFishEyes)))
            return new(false, 0f, "chum_deferred_pre_window");

        var baseWait = goal.HasBiteTimer ? Math.Clamp(goal.BiteMedianSec, 4.0f, 35.0f) : DEFAULT_BITE_SEC;
        var savedSec = baseWait * (1.0f - CHUM_WAIT_FACTOR);
        if (savedSec < MIN_CHUM_TIME_SAVED_SEC)
            return new(false, savedSec, "chum_bite_already_fast");

        var reserveGP = Math.Max(multiHookReserve + hooksetReserve, ComputeChumGPReserve(in s, effectiveRemaining, isBigFishGoal, phase));
        if (s.CurrentGP < reserveGP + AutoFishSolver.GP_CHUM)
            return new(false, savedSec, "chum_preserve_gp");

        var reason = phase == FishExecutionPhase.IntuitionBurst ? "chum_intuition_burst" : "chum";
        return new(true, savedSec, reason);
    }

    public static FishEVDecision EvaluateEarlyRest
    (
        in FishSolverState s,
        FishCatalogEntry?  active,
        FishExecutionPhase phase
    )
    {
        if (!s.Options.UseEarlyRest ||
            !s.Skills.CanRest ||
            s.HasIdenticalCast ||
            s.HasGuaranteedBite ||
            active is not { HasBiteTimer: true } ||
            s.Competition.TotalFishOnBait <= 1)
            return new(false, 0f, "early_rest_disabled");

        // 以小钓大抛竿仅在鱼识爆发期或存在更慢同饵竞争鱼（如胸脊鲨 max=22s vs 珍珠眼/雕塑家 35-37s）时执行超时平息，杜绝误断稀有以小机会。
        if (s.IsMoochCast &&
            phase != FishExecutionPhase.IntuitionBurst &&
            (s.Competition.LatestCompetitorMaxSec <= active.BiteMaxSec + 3.0f))
            return new(false, 0f, "early_rest_mooch_guarded");

        var upperBound = s.HasChum
            ? MathF.Max(7.0f, active.BiteWhiskerMaxSec * 0.62f + 2.0f)
            : MathF.Max(12.0f, active.BiteMaxSec + 2.5f);

        // 鱼识或窗口临近结束且最大咬钩与上须差距较大时适度收紧早断上限，但始终保留 whiskerMax + 2s 安全垫。
        if ((phase == FishExecutionPhase.IntuitionBurst || s.WindowEndsInSec is > 0 and <= 120) &&
            !s.HasChum &&
            active.BiteWhiskerMaxSec > 0f &&
            active.BiteMaxSec > active.BiteWhiskerMaxSec + 4.0f)
        {
            upperBound = MathF.Max(active.BiteWhiskerMaxSec + 2.0f, upperBound - 1.5f);
        }

        return s.ElapsedCastSec > upperBound
            ? new(true, s.ElapsedCastSec - upperBound, "early_rest_timeout")
            : new(false, upperBound - s.ElapsedCastSec, "early_rest_within_window");
    }

    public static FishEVDecision EvaluateBiteSkip
    (
        in FishSolverState s,
        FishCatalogEntry?  active,
        bool               isBigFishStep,
        bool               wantsMultiHook = false
    )
    {
        if (active is null)
            return new(false, 0f, "bite_no_target");

        if (s.HasGuaranteedBite)
            return new(false, 0f, "bite_guaranteed");

        if (s.HasIdenticalCast && !isBigFishStep)
            return new(false, 0f, "bite_identical_locked");

        if (active.Tug != FishTug.Unknown &&
            s.BiteTug != FishTug.Unknown &&
            s.BiteTug != active.Tug)
            return new(true, 1.0f, "skip_wrong_tug");

        if (!active.HasBiteTimer ||
            s.Competition.SameTugCompetitors <= 0 ||
            s.ElapsedCastSec <= 0.5f)
            return new(false, 0f, "bite_accept");

        var maxAccept = s.HasChum
            ? MathF.Max(8.5f, active.BiteMaxSec * 0.68f + 2.5f)
            : active.BiteMaxSec + 3.0f;
        if (s.ElapsedCastSec > maxAccept)
            return new(true, s.ElapsedCastSec - maxAccept, "skip_late_bite");

        // 同竿型早咬杂鱼过滤（含以小钓大双提雕塑家 >=19.8s 过滤 12-19s 珍珠眼，以及鱼王早咬过滤）
        if (isBigFishStep || wantsMultiHook)
        {
            var hasDistinctEarlyCompetitor = s.Competition.EarliestCompetitorMinSec > 0f &&
                                             s.Competition.EarliestCompetitorMinSec + 3.0f < active.BiteWhiskerMinSec;
            if (!s.HasChum)
            {
                if (hasDistinctEarlyCompetitor && active.BiteWhiskerMinSec >= 10f && s.ElapsedCastSec < active.BiteWhiskerMinSec - 1.2f)
                    return new(true, active.BiteWhiskerMinSec - s.ElapsedCastSec, "skip_early_same_tug_competitor");

                if (isBigFishStep && active.BiteWhiskerMinSec >= 10f && s.ElapsedCastSec < active.BiteWhiskerMinSec - 3.5f)
                    return new(true, active.BiteWhiskerMinSec - s.ElapsedCastSec, "skip_early_bite");

                if (isBigFishStep && s.HasSurfaceSlap && active.BiteWhiskerMinSec >= 8f && s.ElapsedCastSec < active.BiteWhiskerMinSec - 2.5f)
                    return new(true, active.BiteWhiskerMinSec - s.ElapsedCastSec, "skip_early_bite_preserve_slap");
            }
            else if (hasDistinctEarlyCompetitor && active.BiteWhiskerMinSec >= 14f)
            {
                var chumEarlyCutoff = active.BiteWhiskerMinSec * CHUM_WAIT_FACTOR - 1.2f;
                if (s.ElapsedCastSec < chumEarlyCutoff)
                    return new(true, chumEarlyCutoff - s.ElapsedCastSec, "skip_early_chum_competitor");
            }
        }

        return new(false, 0f, "bite_accept");
    }

    private static uint ComputeChumGPReserve
    (
        in FishSolverState s,
        int                effectiveRemaining,
        bool               isBigFishGoal,
        FishExecutionPhase phase
    )
    {
        if (phase == FishExecutionPhase.IntuitionBurst || isBigFishGoal)
            return s.HasPatience ? AutoFishSolver.GP_HOOKSET : 0u;

        if (s.HasIdenticalCast)
        {
            if (effectiveRemaining >= 3 && s.Skills.CanTripleHook)
                return AutoFishSolver.GP_TRIPLE_HOOK;
            if (effectiveRemaining >= 2 && s.Skills.CanDoubleHook)
                return AutoFishSolver.GP_DOUBLE_HOOK;
            return 0u;
        }

        if (s.Competition.TargetTugIsUnique && effectiveRemaining >= 2)
        {
            if (effectiveRemaining >= 3 && s.Skills.CanTripleHook)
                return AutoFishSolver.GP_TRIPLE_HOOK;
            if (s.Skills.CanDoubleHook)
                return AutoFishSolver.GP_DOUBLE_HOOK;
        }

        if (s.WindowEndsInSec is > 0 and <= 180)
            return 0u;

        return effectiveRemaining >= 2 && s.Skills.CanIdenticalCastAction ? 250u : 0u;
    }
}
