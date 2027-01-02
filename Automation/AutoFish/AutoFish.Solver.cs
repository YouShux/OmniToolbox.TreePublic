using OmniToolbox.Common.Fishing;

namespace OmniToolbox.TreePublic;

public enum FishSolverStage : byte
{
    Idle,
    PoleReady,
    CastingOut,
    LineInWater,
    Bite,
    Hooking,
    ConfirmingCollectable,
    Busy
}

public enum FishExecutionPhase : byte
{
    TargetCatch = 0,
    WaitWindow,
    PreWindowPrep,
    PredatorHunt,
    IntuitionBurst
}

public enum FishAwarenessLevel : byte
{
    None = 0,
    Soft = 1,
    Hard = 2
}

public enum FishSolverActionKind : byte
{
    Wait = 0,
    UseAction,
    UseItem,
    SelectSwimbait,
    ConfirmCollectable,
    QuitAndReposition,
    TriggerAwarenessReset
}

public readonly record struct FishSolverDecision
(
    FishSolverActionKind Kind,
    uint                 ActionOrItemID,
    string               Reason,
    FishExecutionPhase   Phase = FishExecutionPhase.TargetCatch
)
{
    public static readonly FishSolverDecision WaitDecision = new(FishSolverActionKind.Wait, 0, "wait");
}

public readonly record struct FishSkillAvailability
(
    bool CanIdenticalCastAction,
    bool CanSurfaceSlapAction,
    bool CanChum,
    bool CanThaliaksFavor,
    bool CanDoubleHook,
    bool CanTripleHook,
    bool CanPrecisionHookset,
    bool CanPowerfulHookset,
    bool CanPatience,
    bool CanPatience2,
    bool CanMooch,
    bool CanMooch2,
    bool CanMakeshiftBait,
    bool CanPrizeCatch,
    bool CanSnagging,
    bool CanCollectorsGlove,
    bool CanRest,
    bool CanAmbitiousLure,
    bool CanModestLure,
    bool CanSparefulHand         = false,
    bool HasUnlockedSurfaceSlap  = false,
    bool HasUnlockedSparefulHand = false,
    bool CanFishEyes             = false
);

public readonly record struct FishSolverOptions
(
    bool UseCordials            = true,
    bool UseOptimalBuffs        = true,
    bool UseEarlyRest           = true,
    bool UseLureSkills          = true,
    bool AutoConfirmCollectable = true,
    bool UseSwimbait            = true,
    bool WaitForWindow          = true,
    bool UseCollectablePrepHold = true,
    bool AutoEatFood            = true
)
{
    public FishSolverOptions()
        : this(true, true, true, true, true, true, true, true, true)
    {
    }
}

public readonly record struct FishSolverState
(
    FishSolverStage       Stage,
    uint                  CurrentGP,
    uint                  MaxGP,
    byte                  AnglersArtStacks,
    bool                  HasIdenticalCast,
    bool                  HasSurfaceSlap,
    bool                  HasChum,
    bool                  HasPatience,
    bool                  HasSnagging,
    bool                  HasCollectorsGlove,
    bool                  HasMakeshiftBait,
    bool                  HasPrizeCatch,
    byte                  LureStacksApplied,
    bool                  CanMoochPrevious,
    bool                  CanMooch2Previous,
    bool                  CanIdenticalCastPrevious,
    bool                  CanSurfaceSlapPrevious,
    bool                  IsMoochCast,
    FishCatalogEntry?     TargetFish,
    FishCatalogEntry?     ActiveStepFish,
    SpotCompetitionInfo   Competition,
    int                   RemainingTargetCount,
    uint                  LastCaughtItemID,
    int                   ConsecutiveSlips,
    float                 ElapsedCastSec,
    FishTug               BiteTug,
    uint                  BestCordialItemID,
    uint                  BestCordialRestoreGP,
    bool                  IsCordialReady,
    FishSkillAvailability Skills,
    FishSolverOptions     Options,
    bool                  HasFishersIntuition           = false,
    bool                  IsHuntingPredator             = false,
    int                   RemainingPredatorCount        = 0,
    uint                  SwimBaitSlot0                 = 0,
    uint                  SwimBaitSlot1                 = 0,
    uint                  SwimBaitSlot2                 = 0,
    sbyte                 SelectedSwimBaitSlot          = -1,
    float                 LastCaughtBiteRate            = 0f,
    bool                  HasGuaranteedBite             = false,
    bool                  IsWindowOpen                  = true,
    long                  WindowStartsInSec             = 0,
    long                  WindowEndsInSec               = 0,
    int                   CurrentGathering              = 0,
    uint                  BestFoodItemID                = 0,
    bool                  HasGatheringFood              = false,
    FishAwarenessLevel    AwarenessLevel                 = FishAwarenessLevel.None,
    bool                  IsLastPredatorBeforeIntuition  = false,
    bool                  CanHoldLastPredatorCollectable = false,
    FishCatalogEntry?     GoalFish                       = null,
    bool                  HasFishEyes                    = false,
    bool                  IsGoalWindowOpen               = true,
    bool                  CanOpenGoalWithFishEyes        = false,
    bool                  TargetRequiresCollectable      = false,
    int                   LastHookPredictedYield         = 1,
    int                   CurrentPerception              = 0,
    bool                  NeedsStatFood                  = false
);

/// <summary>
///     纯函数多阶段钓鱼求解器：融合天气/ET 守窗、窗前预备（前置鱼收藏品卡窗、预拍水、预存游动饵）、
///     自动吃食补获得力、鱼识爆发期策略、警戒联动及 <see cref="AutoFishEVModel" /> 期望产率决策。
/// </summary>
public static class AutoFishSolver
{
    public const uint ACTION_CAST             = 289;
    public const uint ACTION_HOOK             = 296;
    public const uint ACTION_MOOCH            = 297;
    public const uint ACTION_MOOCH2           = 268;
    public const uint ACTION_DOUBLE_HOOK      = 269;
    public const uint ACTION_QUIT             = 299;
    public const uint ACTION_SNAGGING         = 4100;
    public const uint ACTION_COLLECTORS_GLOVE = 4101;
    public const uint ACTION_PATIENCE         = 4102;
    public const uint ACTION_POWERFUL_HS      = 4103;
    public const uint ACTION_CHUM             = 4104;
    public const uint ACTION_FISH_EYES        = 4105;
    public const uint ACTION_PATIENCE2        = 4106;
    public const uint ACTION_PRECISION_HS     = 4179;
    public const uint ACTION_SURFACE_SLAP     = 4595;
    public const uint ACTION_IDENTICAL_CAST   = 4596;
    public const uint ACTION_THALIAKS_FAVOR   = 26804;
    public const uint ACTION_MAKESHIFT_BAIT   = 26805;
    public const uint ACTION_PRIZE_CATCH      = 26806;
    public const uint ACTION_TRIPLE_HOOK      = 27523;
    public const uint ACTION_SPAREFUL_HAND    = 37045;
    public const uint ACTION_REST             = 37047;
    public const uint ACTION_AMBITIOUS_LURE   = 37594;
    public const uint ACTION_MODEST_LURE      = 37595;

    public const uint STATUS_WELL_FED            = 48;
    public const uint STATUS_FISHERS_INTUITION   = 568;
    public const uint STATUS_SNAGGING            = 761;
    public const uint STATUS_FISH_EYES           = 762;
    public const uint STATUS_CHUM                = 763;
    public const uint STATUS_INEFFICIENT_HOOKING = 764;
    public const uint STATUS_COLLECTORS_GLOVE    = 805;
    public const uint STATUS_ANGLERS_FORTUNE     = 850;
    public const uint STATUS_SURFACE_SLAP      = 1803;
    public const uint STATUS_IDENTICAL_CAST    = 1804;
    public const uint STATUS_ANGLERS_ART       = 2778;
    public const uint STATUS_MAKESHIFT_BAIT    = 2779;
    public const uint STATUS_PRIZE_CATCH       = 2780;
    public const uint STATUS_AMBITIOUS_LURE    = 3972;
    public const uint STATUS_MODEST_LURE       = 3973;

    public const uint GP_HOOKSET        = 50;
    public const uint GP_CHUM           = 100;
    public const uint GP_MOOCH2         = 100;
    public const uint GP_LURE           = 100;
    public const uint GP_SPAREFUL_HAND  = 100;
    public const uint GP_SURFACE_SLAP   = 200;
    public const uint GP_PATIENCE       = 200;
    public const uint GP_PRIZE_CATCH    = 200;
    public const uint GP_IDENTICAL_CAST = 350;
    public const uint GP_DOUBLE_HOOK    = 400;
    public const uint GP_FISH_EYES      = 550;
    public const uint GP_PATIENCE2      = 560;
    public const uint GP_TRIPLE_HOOK    = 700;

    public const long PRE_WINDOW_MIN_LEAD_SEC       = 180;
    public const long PRE_WINDOW_BIG_FISH_LEAD_SEC  = 360;
    public const long PRE_WINDOW_LEGEND_LEAD_SEC    = 420;
    public const long PRE_WINDOW_MOOCH_EXTRA_SEC    = 300;
    public const long PRE_WINDOW_PREDATOR_EXTRA_SEC = 600;
    public const long PRE_WINDOW_MAX_LEAD_SEC       = 1200;
    public const long PRE_WINDOW_PREP_LEAD_SEC      = 360;
    public const long PRE_WINDOW_SLAP_LEAD_SEC      = 210;
    public const long PRE_WINDOW_FOOD_LEAD_SEC      = 120;
    public const uint PRE_WINDOW_SLAP_MIN_GP        = 400;

    public static long ComputePreWindowLeadSeconds(FishTier tier, bool requiresPredators, bool requiresMooch)
    {
        var lead = tier switch
        {
            FishTier.LivingLegend => PRE_WINDOW_LEGEND_LEAD_SEC,
            FishTier.BigFish      => PRE_WINDOW_BIG_FISH_LEAD_SEC,
            _                     => 0L
        };

        if (requiresMooch)
            lead += PRE_WINDOW_MOOCH_EXTRA_SEC;
        if (requiresPredators)
            lead += PRE_WINDOW_PREDATOR_EXTRA_SEC;

        return Math.Clamp(Math.Max(lead, PRE_WINDOW_MIN_LEAD_SEC), PRE_WINDOW_MIN_LEAD_SEC, PRE_WINDOW_MAX_LEAD_SEC);
    }

    public static long ComputePreWindowLeadSeconds(FishCatalogEntry? entry) =>
        entry is null
            ? PRE_WINDOW_MIN_LEAD_SEC
            : ComputePreWindowLeadSeconds(entry.Tier, entry.RequiresPredators, entry.RequiresMooch);

    public static FishExecutionPhase ResolvePhase(in FishSolverState s)
    {
        var target = s.TargetFish;
        var goal = ResolveCurrentGoal(in s);
        var windowClosed = !s.IsWindowOpen && s.Options.WaitForWindow && target is { HasEffectiveWindowRestriction: true };

        if (windowClosed)
        {
            // 已弹出最后一批可收藏前置鱼的收藏品确认窗：保持窗前预备状态卡窗，等待本体开窗瞬间放行。
            if (s.Stage == FishSolverStage.ConfirmingCollectable &&
                s.Options.UseCollectablePrepHold &&
                ShouldHoldPredatorCollectableOnConfirm(in s))
                return FishExecutionPhase.PreWindowPrep;

            var prepLeadSec = ComputePreWindowLeadSeconds(target);
            if (s.WindowStartsInSec is > 0 && s.WindowStartsInSec <= prepLeadSec)
            {
                if (s.IsHuntingPredator)
                {
                    var predatorAccessible = s.IsGoalWindowOpen || s.HasFishEyes || (s.CanOpenGoalWithFishEyes && s.Skills.CanFishEyes);
                    if (predatorAccessible)
                    {
                        var predictedYield = ComputeMaxSingleCatchYield(in s, goal, Math.Max(1, s.RemainingPredatorCount));
                        if (s.RemainingPredatorCount > predictedYield ||
                            (s.Options.UseCollectablePrepHold && s.CanHoldLastPredatorCollectable))
                            return FishExecutionPhase.PreWindowPrep;
                    }

                    // 前置鱼自身尚未开窗（如 16-24 雷雨前的 ET 14-16）时，仍可提前把以小钓大垫刀鱼（如岩盐咸鱼）存入游动饵槽。
                    var starterBankGoal = goal is { RequiresMooch: true } ? goal : target;
                    var canPrepPredSwimbait = s.Skills.HasUnlockedSparefulHand || s.Skills.CanSparefulHand;
                    if (starterBankGoal is { RequiresMooch: true } &&
                        s.Options.UseSwimbait &&
                        canPrepPredSwimbait &&
                        CountSwimbaitSlots(in s) < 3 &&
                        (!TryFindMatchingSwimbaitSlot(in s, starterBankGoal, out _) || s.WindowStartsInSec > 90))
                        return FishExecutionPhase.PreWindowPrep;

                    return FishExecutionPhase.WaitWindow;
                }

                // 窗前预存游动饵：未存到匹配游动饵时持续垂钓存饵；已有匹配饵且距开窗 >90s 时可继续补满 3 槽，最后 90s 静候回满 GP
                var canPrepSwimbait = s.Skills.HasUnlockedSparefulHand || s.Skills.CanSparefulHand;
                if (target!.RequiresMooch &&
                    s.Options.UseSwimbait &&
                    canPrepSwimbait &&
                    CountSwimbaitSlots(in s) < 3 &&
                    (!TryFindMatchingSwimbaitSlot(in s, target, out _) || s.WindowStartsInSec > 90))
                    return FishExecutionPhase.PreWindowPrep;

                // 窗前预拍击高权重杂鱼（使用技能解锁态判定，避免首竿前因未钓获而误判不可预备；已拍击则转 WaitWindow 静候回满 GP）
                var canPrepSlap = s.Skills.HasUnlockedSurfaceSlap || s.Skills.CanSurfaceSlapAction;
                if (!target.RequiresMooch &&
                    s.Options.UseOptimalBuffs &&
                    canPrepSlap &&
                    !s.HasSurfaceSlap &&
                    s.Competition.TotalFishOnBait >= 2 &&
                    s.WindowStartsInSec <= PRE_WINDOW_SLAP_LEAD_SEC &&
                    (s.CanSurfaceSlapPrevious || s.CurrentGP >= PRE_WINDOW_SLAP_MIN_GP))
                    return FishExecutionPhase.PreWindowPrep;
            }

            return FishExecutionPhase.WaitWindow;
        }

        if (s.HasFishersIntuition && target is { RequiresPredators: true })
            return FishExecutionPhase.IntuitionBurst;

        if (s.IsHuntingPredator)
            return FishExecutionPhase.PredatorHunt;

        return FishExecutionPhase.TargetCatch;
    }

    public static FishSolverDecision Decide(in FishSolverState s)
    {
        var phase = ResolvePhase(in s);
        return s.Stage switch
        {
            FishSolverStage.ConfirmingCollectable             => DecideCollectable(in s, phase),
            FishSolverStage.Idle or FishSolverStage.PoleReady => DecideBeforeCast(in s, phase),
            FishSolverStage.LineInWater                       => DecideInWater(in s, phase),
            FishSolverStage.Bite                              => DecideOnBite(in s, phase),
            _                                                 => new FishSolverDecision(FishSolverActionKind.Wait, 0, "wait", phase)
        };
    }

    private static FishSolverDecision DecideCollectable(in FishSolverState s, FishExecutionPhase phase)
    {
        // 收藏品预备卡窗：开窗前卡住足以触发直感的最后一批可收藏前置鱼（含双提 2/2 雕塑家），开窗瞬间点“否”转普通鱼立即触发满时长鱼识。
        if (s.Options.UseCollectablePrepHold &&
            ShouldHoldPredatorCollectableOnConfirm(in s) &&
            s.Options.WaitForWindow &&
            s.TargetFish is { HasEffectiveWindowRestriction: true })
        {
            if (!s.IsWindowOpen)
                return new FishSolverDecision(FishSolverActionKind.Wait, 0, "hold_collectable_for_window", FishExecutionPhase.PreWindowPrep);

            return new FishSolverDecision(FishSolverActionKind.ConfirmCollectable, 0u, "release_prep_collectable_no", phase);
        }

        if (!s.Options.AutoConfirmCollectable)
            return new FishSolverDecision(FishSolverActionKind.Wait, 0, "wait", phase);

        var accept = !s.IsHuntingPredator && (s.TargetRequiresCollectable || s.HasCollectorsGlove);
        return new FishSolverDecision(
            FishSolverActionKind.ConfirmCollectable,
            accept ? 1u : 0u,
            accept ? "confirm_collectable_yes" : "decline_collectable_no",
            phase);
    }

    private static FishSolverDecision DecideBeforeCast(in FishSolverState s, FishExecutionPhase phase)
    {
        // 0. 警戒联动：硬警戒（3516）立即消除；软警戒（5517）在鱼识爆发期暂缓以保住剩余爆发时间，其余阶段主动消除。
        if (s.AwarenessLevel == FishAwarenessLevel.Hard)
            return new FishSolverDecision(FishSolverActionKind.TriggerAwarenessReset, ACTION_QUIT, "awareness_hard_reset", phase);

        if (s.AwarenessLevel == FishAwarenessLevel.Soft && phase != FishExecutionPhase.IntuitionBurst)
            return new FishSolverDecision(FishSolverActionKind.TriggerAwarenessReset, ACTION_QUIT, "awareness_soft_reset", phase);

        var needsFood = s.Options.AutoEatFood &&
                        s.BestFoodItemID != 0 &&
                        (s.NeedsStatFood ||
                         (s.TargetFish is { EffectiveMinGathering: > 0 } &&
                          s.CurrentGathering > 0 &&
                          s.CurrentGathering < s.TargetFish.EffectiveMinGathering &&
                          !s.HasGatheringFood));

        // 0.5 守窗等待阶段：临近开窗前 2 分钟内自动补获得力/鉴别力食物，其余时间不抛竿、不浪费技能
        if (phase == FishExecutionPhase.WaitWindow)
        {
            if (needsFood && s.WindowStartsInSec is > 0 and <= PRE_WINDOW_FOOD_LEAD_SEC)
                return new FishSolverDecision(FishSolverActionKind.UseItem, s.BestFoodItemID, "eat_gathering_food", phase);

            var reason = s.IsHuntingPredator && s.IsLastPredatorBeforeIntuition
                ? "wait_window_before_last_predator"
                : s.HasSurfaceSlap
                    ? "wait_window_prep_ready"
                    : "wait_for_window";
            return new FishSolverDecision(FishSolverActionKind.Wait, 0, reason, phase);
        }

        var target = s.TargetFish;
        var active = s.ActiveStepFish ?? target;
        var currentGoal = ResolveCurrentGoal(in s);
        var effectiveRemaining = s.IsHuntingPredator
            ? Math.Max(1, s.RemainingPredatorCount)
            : Math.Max(1, s.RemainingTargetCount);
        var isBigFishGoal = currentGoal is { IsBigFish: true };
        var isMoochGoal = currentGoal is { RequiresMooch: true };
        var predatorAccessibleNow = !s.IsHuntingPredator || s.IsGoalWindowOpen || s.HasFishEyes;
        var onlyBankingSwimbaitPreWindow = phase == FishExecutionPhase.PreWindowPrep &&
                                           (!s.IsHuntingPredator || !predatorAccessibleNow);
        var hooksetReserve = s.HasPatience ? GP_HOOKSET : 0u;
        var multiHookReserve = ComputeMultiHookGPReserve(in s, currentGoal, effectiveRemaining);

        // 1. 获得力 / 鉴别力阈值自动吃食
        if (needsFood)
            return new FishSolverDecision(FishSolverActionKind.UseItem, s.BestFoodItemID, "eat_gathering_food", phase);

        // 2. 沙利亚克之恩宠与强心剂（鱼识爆发期或当前阶段需多提/鱼眼补足采集力时积极触发）
        var missingGP = s.MaxGP > s.CurrentGP ? s.MaxGP - s.CurrentGP : 0u;
        if (s.Skills.CanThaliaksFavor && s.AnglersArtStacks >= 3 && missingGP >= 150)
            return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_THALIAKS_FAVOR, "thaliaks_favor", phase);

        var burstNeed = ComputeBurstGPNeed(in s, currentGoal, effectiveRemaining, isBigFishGoal, phase, multiHookReserve);
        if (s.Options.UseCordials &&
            s.IsCordialReady &&
            s.BestCordialItemID != 0 &&
            s.BestCordialRestoreGP > 0)
        {
            var allowTopOffCordial = phase != FishExecutionPhase.PreWindowPrep;
            var threshold = phase == FishExecutionPhase.IntuitionBurst
                ? (uint)MathF.Ceiling(s.BestCordialRestoreGP * 0.65f)
                : (uint)MathF.Ceiling(s.BestCordialRestoreGP * 0.85f);
            if ((allowTopOffCordial && missingGP >= threshold) || (burstNeed > s.CurrentGP && missingGP >= 150))
                return new FishSolverDecision(FishSolverActionKind.UseItem, s.BestCordialItemID, "cordial", phase);
        }

        // 3. 必备前置状态：钓组 / 鱼眼 / 收藏品手套
        var needsSnagging = target is { RequiresSnagging: true } ||
                            currentGoal is { RequiresSnagging: true } ||
                            active is { RequiresSnagging: true };
        if (needsSnagging && !s.HasSnagging && s.Skills.CanSnagging)
            return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_SNAGGING, "snagging", phase);

        if (s.CanOpenGoalWithFishEyes &&
            !s.HasFishEyes &&
            s.Skills.CanFishEyes &&
            s.CurrentGP >= GP_FISH_EYES + hooksetReserve)
        {
            return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_FISH_EYES, "fish_eyes", phase);
        }

        var predictedPredatorYield = s.IsHuntingPredator
            ? ComputeMaxSingleCatchYield(in s, currentGoal, effectiveRemaining)
            : 1;
        var needsPrepGlove = phase == FishExecutionPhase.PreWindowPrep &&
                             s.IsHuntingPredator &&
                             predatorAccessibleNow &&
                             s.CanHoldLastPredatorCollectable &&
                             s.Options.UseCollectablePrepHold &&
                             effectiveRemaining <= predictedPredatorYield;
        var needsTargetGlove = !s.IsHuntingPredator && s.TargetRequiresCollectable;
        if ((needsPrepGlove || needsTargetGlove) && !s.HasCollectorsGlove && s.Skills.CanCollectorsGlove)
        {
            return new FishSolverDecision(
                FishSolverActionKind.UseAction,
                ACTION_COLLECTORS_GLOVE,
                needsPrepGlove ? "prep_collectable_glove" : "collectors_glove",
                phase);
        }

        if (!needsPrepGlove && !needsTargetGlove && s.HasCollectorsGlove && target is not null && s.Skills.CanCollectorsGlove)
            return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_COLLECTORS_GLOVE, "disable_collectors_glove", phase);

        // 4. 游动饵存鱼（熟练渔技 / Spareful Hand）与「鱼篓专一」双倍垫刀机制：
        //    a) 窗前预备或跨阶段捕获本体垫刀鱼时直接入篓；
        //    b) 正式追猎/直感期钓获大尺寸垫刀鱼且采集力足以覆盖「熟练妙招 100 + 专一垂钓 350 + 下游多提/提钩保留」时，
        //       先入篓保留第 1 条游动饵，紧接下一拍释放专一垂钓复制第 2 条垫刀鱼（1 条垫刀鱼 -> 2 次以小钓大机会）。
        var matchesGoalMooch = currentGoal is { RequiresMooch: true } && IsMoochStepMatch(currentGoal, s.LastCaughtItemID);
        var matchesTargetMooch = target is { RequiresMooch: true } && IsMoochStepMatch(target, s.LastCaughtItemID);
        if (s.Options.UseSwimbait &&
            s.SelectedSwimBaitSlot < 0 &&
            s.CanMoochPrevious &&
            (matchesGoalMooch || matchesTargetMooch) &&
            CountSwimbaitSlots(in s) < 3 &&
            s.Skills.CanSparefulHand &&
            s.CurrentGP >= GP_SPAREFUL_HAND + hooksetReserve)
        {
            var bankForPreWindow = onlyBankingSwimbaitPreWindow;
            var bankTargetWhilePredator = s.IsHuntingPredator && matchesTargetMooch && !matchesGoalMooch;
            var canSwimbaitIdenticalCombo = !bankForPreWindow &&
                                            matchesGoalMooch &&
                                            s.Options.UseOptimalBuffs &&
                                            !s.HasIdenticalCast &&
                                            s.CanIdenticalCastPrevious &&
                                            s.Skills.CanIdenticalCastAction &&
                                            (s.WindowEndsInSec <= 0 || s.WindowEndsInSec >= 75) &&
                                            s.CurrentGP >= GP_SPAREFUL_HAND + GP_IDENTICAL_CAST + hooksetReserve &&
                                            EstimateEffectiveGPAfterCast(in s, GP_SPAREFUL_HAND + GP_IDENTICAL_CAST) >= multiHookReserve + hooksetReserve;

            if (bankForPreWindow || bankTargetWhilePredator || canSwimbaitIdenticalCombo)
            {
                var bankReason = bankForPreWindow
                    ? "bank_swimbait_pre_window"
                    : canSwimbaitIdenticalCombo
                        ? "bank_swimbait_identical_combo"
                        : "bank_swimbait_for_intuition";
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_SPAREFUL_HAND, bankReason, phase);
            }
        }

        var hasLiveMoochReady = isMoochGoal &&
                                currentGoal is not null &&
                                !onlyBankingSwimbaitPreWindow &&
                                IsMoochChainOrSelfMatch(currentGoal, s.LastCaughtItemID) &&
                                (s.CanMoochPrevious ||
                                 s.HasMakeshiftBait ||
                                 (s.CanMooch2Previous &&
                                  ((s.Skills.CanMooch2 && s.CurrentGP >= GP_MOOCH2 + hooksetReserve) ||
                                   (s.Skills.CanMakeshiftBait && s.AnglersArtStacks >= 5))));

        // 4.5 「鱼篓专一」第二拍 / 普通尺寸垫刀鱼专一复制：刚存入游动饵或以小钓大II冷却中时，用专一垂钓再锁定 1 条垫刀鱼。
        if (s.Options.UseOptimalBuffs &&
            isMoochGoal &&
            currentGoal is not null &&
            !hasLiveMoochReady &&
            s.SelectedSwimBaitSlot < 0 &&
            !s.HasIdenticalCast &&
            s.CanIdenticalCastPrevious &&
            s.Skills.CanIdenticalCastAction &&
            IsMoochStepMatch(currentGoal, s.LastCaughtItemID) &&
            (!onlyBankingSwimbaitPreWindow || CountSwimbaitSlots(in s) < 3) &&
            (s.WindowEndsInSec <= 0 || s.WindowEndsInSec >= 60) &&
            s.CurrentGP >= GP_IDENTICAL_CAST + hooksetReserve &&
            EstimateEffectiveGPAfterCast(in s, GP_IDENTICAL_CAST) >= multiHookReserve + hooksetReserve)
        {
            return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_IDENTICAL_CAST, "identical_cast_mooch_starter", phase);
        }

        // 5. 即时以小钓大链优先消费（置于消费游动饵之前，防止选游动饵冲掉刚钓上的即时以小钓大机会）
        if (!onlyBankingSwimbaitPreWindow &&
            s.SelectedSwimBaitSlot < 0 &&
            isMoochGoal &&
            currentGoal is not null &&
            IsMoochChainOrSelfMatch(currentGoal, s.LastCaughtItemID))
        {
            if (s.CanMoochPrevious && s.Skills.CanMooch)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_MOOCH, "mooch", phase);

            if (s.HasMakeshiftBait && s.Skills.CanMooch)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_MOOCH, "makeshift_mooch", phase);

            if (s.Skills.CanMakeshiftBait && !s.HasMakeshiftBait && s.AnglersArtStacks >= 5 && s.CanMooch2Previous)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_MAKESHIFT_BAIT, "makeshift_bait", phase);

            if (s.CanMooch2Previous && s.Skills.CanMooch2 && s.CurrentGP >= GP_MOOCH2 + hooksetReserve)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_MOOCH2, "mooch2", phase);
        }

        // 6. 消耗已存入的游动饵（专一垂钓生效中不切换游动饵，避免覆盖专一状态；需多提时确保投出游动饵后够多提 GP）
        if (s.Options.UseSwimbait &&
            !onlyBankingSwimbaitPreWindow &&
            !s.HasIdenticalCast &&
            isMoochGoal &&
            currentGoal is not null &&
            TryFindMatchingSwimbaitSlot(in s, currentGoal, out var swimSlot))
        {
            var canAffordSwimbaitHook = multiHookReserve == 0 ||
                                        EstimateEffectiveGPAfterCast(in s, 0) >= multiHookReserve ||
                                        (s.WindowEndsInSec is > 0 and <= 45);
            if (canAffordSwimbaitHook)
            {
                if (s.SelectedSwimBaitSlot != swimSlot)
                    return new FishSolverDecision(FishSolverActionKind.SelectSwimbait, (uint)swimSlot, "select_swimbait", phase);

                if (s.Options.UseOptimalBuffs &&
                    !s.HasChum &&
                    s.Skills.CanChum &&
                    s.CurrentGP >= GP_CHUM + hooksetReserve &&
                    EstimateEffectiveGPAfterCast(in s, GP_CHUM) >= multiHookReserve + hooksetReserve)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_CHUM, "chum_swimbait", phase);

                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_CAST, "cast_swimbait", phase);
            }
        }

        // 7. 可解释 EV 增益决策（大鱼猎手 / 耐心 / 专一垂钓 / 拍击水面 / 撒饵）
        if (s.Options.UseOptimalBuffs && currentGoal is not null)
        {
            if (isMoochGoal)
            {
                // 大鱼猎手无提钩成功率惩罚（不附加 764 状态），与多提（如双提雕塑家）和专一垂钓完全兼容
                var prizeReserve = multiHookReserve > 0 ? multiHookReserve : 0u;
                if (!s.HasPrizeCatch &&
                    !s.HasPatience &&
                    s.Skills.CanPrizeCatch &&
                    s.CurrentGP >= GP_PRIZE_CATCH + hooksetReserve &&
                    EstimateEffectiveGPAfterCast(in s, GP_PRIZE_CATCH) >= prizeReserve + hooksetReserve &&
                    (s.HasIdenticalCast || !s.Skills.CanMooch2 || s.CurrentGP >= GP_PRIZE_CATCH + prizeReserve + 100u))
                {
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_PRIZE_CATCH, "prize_catch_mooch", phase);
                }

                // 计划使用双重/三重提钩（multiHookReserve > 0）时严禁开启耐心/耐心II，避免 764 状态导致多提大概率脱钩
                if (multiHookReserve == 0 && !s.HasPatience && !s.HasPrizeCatch)
                {
                    if (s.Skills.CanPatience2 && s.CurrentGP >= GP_PATIENCE2 + GP_HOOKSET)
                        return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_PATIENCE2, "patience2_mooch", phase);

                    if (s.Skills.CanPatience && s.CurrentGP >= GP_PATIENCE + GP_HOOKSET)
                        return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_PATIENCE, "patience_mooch", phase);
                }

                var slapMooch = AutoFishEVModel.EvaluateSurfaceSlap(in s, active ?? currentGoal, effectiveRemaining, isBigFishGoal, phase, multiHookReserve);
                if (slapMooch.Recommended)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_SURFACE_SLAP, "surface_slap_mooch", phase);

                var chumMooch = AutoFishEVModel.EvaluateChum(in s, active ?? currentGoal, effectiveRemaining, isBigFishGoal, phase, multiHookReserve);
                if (chumMooch.Recommended)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_CHUM, chumMooch.Reason, phase);
            }
            else
            {
                // 7a. 专一垂钓（所有非鱼王普通鱼/直感前置鱼均可专一+双/三提；最后一批已满额卡窗的前置鱼若单提即满则无需专一）
                if (!isBigFishGoal &&
                    !s.TargetRequiresCollectable &&
                    !s.HasIdenticalCast &&
                    s.CanIdenticalCastPrevious &&
                    s.LastCaughtItemID == currentGoal.ItemID &&
                    effectiveRemaining >= 2 &&
                    s.Skills.CanIdenticalCastAction &&
                    s.CurrentGP >= GP_IDENTICAL_CAST + hooksetReserve)
                {
                    var canAffordTriple = effectiveRemaining >= 3 && !s.HasPatience && s.Skills.CanTripleHook &&
                                          EstimateEffectiveGPAfterCast(in s, GP_IDENTICAL_CAST) >= GP_TRIPLE_HOOK;
                    var canAffordDouble = effectiveRemaining >= 2 && !s.HasPatience && s.Skills.CanDoubleHook &&
                                          EstimateEffectiveGPAfterCast(in s, GP_IDENTICAL_CAST) >= GP_DOUBLE_HOOK;

                    if (canAffordTriple || canAffordDouble || s.Competition.SameTugCompetitors > 0)
                        return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_IDENTICAL_CAST, "identical_cast", phase);
                }

                // 7b. 拍击水面（由 EV 模型基于实测权重与阶段判断是否正收益）
                var slapDecision = AutoFishEVModel.EvaluateSurfaceSlap(in s, currentGoal, effectiveRemaining, isBigFishGoal, phase, multiHookReserve);
                if (slapDecision.Recommended)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_SURFACE_SLAP, slapDecision.Reason, phase);

                // 7c. 撒饵（由 EV 模型综合剩余窗口、爆发阶段与 GP 保留评估）
                var chumDecision = AutoFishEVModel.EvaluateChum(in s, currentGoal, effectiveRemaining, isBigFishGoal, phase, multiHookReserve);
                if (chumDecision.Recommended)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_CHUM, chumDecision.Reason, phase);
            }
        }

        // 8. 常规抛竿
        return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_CAST, "cast", phase);
    }

    private static FishSolverDecision DecideInWater(in FishSolverState s, FishExecutionPhase phase)
    {
        var active = s.ActiveStepFish ?? s.TargetFish;
        var currentGoal = ResolveCurrentGoal(in s);
        var effectiveRemaining = s.IsHuntingPredator
            ? Math.Max(1, s.RemainingPredatorCount)
            : Math.Max(1, s.RemainingTargetCount);
        var hooksetReserve = s.HasPatience ? GP_HOOKSET : 0u;
        var multiHookReserve = ComputeMultiHookGPReserve(in s, currentGoal, effectiveRemaining);

        // 1. 诱饵技能（7.0 显式要求或老版本鱼种在采集力充裕且存在反向提钩竞争鱼时择机触发；严格保留耐心提钩 50 GP 与多提预算）
        if (s.Options.UseLureSkills &&
            active is not null &&
            !s.HasIdenticalCast &&
            !s.HasGuaranteedBite)
        {
            var lureType = active.LureType;
            var desiredStacks = Math.Max((byte)1, active.LureStack);
            var minRequiredGP = GP_LURE + hooksetReserve;

            if (lureType == FishLureType.None &&
                s.LureStacksApplied == 0 &&
                phase is FishExecutionPhase.TargetCatch or FishExecutionPhase.IntuitionBurst &&
                (active.IsBigFish || phase == FishExecutionPhase.IntuitionBurst) &&
                s.Competition.OppositeHooksetBiteRate >= 0.12f)
            {
                lureType      = active.Hookset == FishHookset.Precision ? FishLureType.Modest : active.Hookset == FishHookset.Powerful ? FishLureType.Ambitious : FishLureType.None;
                desiredStacks = 1;
                minRequiredGP = Math.Max(450u, s.MaxGP > 200u ? s.MaxGP - 200u : 350u) + hooksetReserve;
            }

            if (lureType != FishLureType.None &&
                s.LureStacksApplied < desiredStacks &&
                s.CurrentGP >= minRequiredGP &&
                (multiHookReserve == 0 || s.CurrentGP >= GP_LURE + multiHookReserve + hooksetReserve))
            {
                if (lureType == FishLureType.Ambitious && s.Skills.CanAmbitiousLure)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_AMBITIOUS_LURE, "ambitious_lure", phase);
                if (lureType == FishLureType.Modest && s.Skills.CanModestLure)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_MODEST_LURE, "modest_lure", phase);
            }
        }

        // 2. 超窗早断（平息 / Rest）：由 EV 模型评估，必咬生效时强制禁止早断
        var restDecision = AutoFishEVModel.EvaluateEarlyRest(in s, active, phase);
        if (restDecision.Recommended)
            return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_REST, restDecision.Reason, phase);

        // 3. 异常长时未咬钩（>70s）：原地平息或收线重抛，不离开已验证钓位
        if (s.ElapsedCastSec > 70f)
        {
            if (s.Skills.CanRest)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_REST, "cast_stalled_rest", phase);

            return new FishSolverDecision(FishSolverActionKind.QuitAndReposition, ACTION_QUIT, "cast_stalled", phase);
        }

        return new FishSolverDecision(FishSolverActionKind.Wait, 0, "wait", phase);
    }

    private static FishSolverDecision DecideOnBite(in FishSolverState s, FishExecutionPhase phase)
    {
        var active = s.ActiveStepFish ?? s.TargetFish;
        var currentGoal = ResolveCurrentGoal(in s);
        var isGoalStep = active is not null && currentGoal is not null && active.ItemID == currentGoal.ItemID;
        var isTargetStep = !s.IsHuntingPredator && (active is null || s.TargetFish is null || active.ItemID == s.TargetFish.ItemID);
        var isBigFishStep = active is { IsBigFish: true } || (isTargetStep && s.TargetFish is { IsBigFish: true });
        var effectiveRemaining = s.IsHuntingPredator
            ? Math.Max(1, s.RemainingPredatorCount)
            : Math.Max(1, s.RemainingTargetCount);
        var wantsMultiHookHere = isGoalStep &&
                                 !isBigFishStep &&
                                 !s.HasPatience &&
                                 effectiveRemaining >= 2 &&
                                 (!s.TargetRequiresCollectable || s.IsHuntingPredator);

        // 窗前预备仅做预拍水时：咬钩一律直接单提以便拿到高权重杂鱼后立刻拍击水面
        if (phase == FishExecutionPhase.PreWindowPrep && !s.IsHuntingPredator && s.TargetFish is { RequiresMooch: false })
            return ChooseSingleHook(in s, active, phase);

        // 1. 专一垂钓生效：100% 锁定当前阶段鱼种
        if (s.HasIdenticalCast && !isBigFishStep)
        {
            return isGoalStep
                ? ChooseOptimalHookForConfirmedTarget(in s, active, effectiveRemaining, isBigFishStep, phase)
                : ChooseSingleHook(in s, active, phase);
        }

        // 2. 窗内高权重杂鱼预采样拍水（如 spot=30 黎明少女窗内尚未拍水时，先提 1 条 39% 绯红鳟/樱鳟立即触发拍击水面）
        if (ShouldHookCompetitorForSurfaceSlap(in s, active, phase))
            return ChooseSingleHook(in s, null, phase, reasonOverride: "hook_for_surface_slap");

        // 3. 放竿跳过评估（错竿型 / 同竿型干扰鱼早咬或超时；命中跳过时优先释放「平息」0.8s 瞬断，免等 10s 脱竿）
        var skipDecision = AutoFishEVModel.EvaluateBiteSkip(in s, active, isBigFishStep, wantsMultiHookHere);
        if (skipDecision.Recommended)
        {
            return s.Skills.CanRest
                ? new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_REST, skipDecision.Reason, phase)
                : new FishSolverDecision(FishSolverActionKind.Wait, 0, skipDecision.Reason, phase);
        }

        // 4. 非鱼王目标鱼（含以小钓大前置鱼如雕塑家 ×2、唯一竿型或高占比直感前置鱼）：通过咬钩窗过滤后直出双/三提
        if (wantsMultiHookHere &&
            s.Options.UseOptimalBuffs &&
            active is not null &&
            (active.Tug == FishTug.Unknown || s.BiteTug == active.Tug))
        {
            var confirmedOrMoochGoal = s.Competition.TargetTugIsUnique ||
                                       s.IsMoochCast ||
                                       (s.IsHuntingPredator &&
                                        (!s.Skills.CanIdenticalCastAction ||
                                         (s.Competition.HasEmpiricalRates && s.Competition.TargetBiteRate >= 0.55f)));
            if (confirmedOrMoochGoal)
                return ChooseOptimalHookForConfirmedTarget(in s, active, effectiveRemaining, isBigFishStep, phase);
        }

        // 5. 单提（耐心/764 状态下严格按精准/强力提钩，非耐心下常规提钩）
        return ChooseSingleHook(in s, active, phase);
    }

    private static bool ShouldHookCompetitorForSurfaceSlap
    (
        in FishSolverState s,
        FishCatalogEntry?  active,
        FishExecutionPhase phase
    )
    {
        if (active is null ||
            s.HasSurfaceSlap ||
            s.HasIdenticalCast ||
            s.HasGuaranteedBite ||
            s.IsMoochCast ||
            s.CanSurfaceSlapPrevious ||
            !s.Options.UseOptimalBuffs ||
            !s.Skills.CanSurfaceSlapAction ||
            phase is not (FishExecutionPhase.TargetCatch or FishExecutionPhase.IntuitionBurst))
            return false;

        if (!active.IsBigFish && phase != FishExecutionPhase.IntuitionBurst)
            return false;

        if (s.WindowEndsInSec is > 0 and < 55)
            return false;

        var hooksetCost = s.HasPatience ? GP_HOOKSET : 0u;
        if (s.CurrentGP < GP_SURFACE_SLAP + GP_CHUM + hooksetCost)
            return false;

        if (!s.Competition.HasEmpiricalRates || s.Competition.MaxCompetitorBiteRate < 0.25f)
            return false;

        if (active.Tug == FishTug.Unknown || s.BiteTug == FishTug.Unknown || s.BiteTug == active.Tug)
            return false;

        return s.Competition.BestSurfaceSlapFishTug == FishTug.Unknown ||
               s.BiteTug == s.Competition.BestSurfaceSlapFishTug;
    }

    private static FishSolverDecision ChooseOptimalHookForConfirmedTarget
    (
        in FishSolverState s,
        FishCatalogEntry?  active,
        int                effectiveRemaining,
        bool               isBigFishStep,
        FishExecutionPhase phase
    )
    {
        var willAcceptCollectable = !s.IsHuntingPredator && (s.TargetRequiresCollectable || s.HasCollectorsGlove);
        var canMulti = !isBigFishStep && !s.HasPatience && !willAcceptCollectable;
        if (canMulti && s.Options.UseOptimalBuffs)
        {
            if (effectiveRemaining >= 3 && s.Skills.CanTripleHook && s.CurrentGP >= GP_TRIPLE_HOOK)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_TRIPLE_HOOK, "triple_hook", phase);

            if (effectiveRemaining >= 2 && s.Skills.CanDoubleHook && s.CurrentGP >= GP_DOUBLE_HOOK)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_DOUBLE_HOOK, "double_hook", phase);
        }

        return ChooseSingleHook(in s, active, phase);
    }

    private static FishSolverDecision ChooseSingleHook
    (
        in FishSolverState s,
        FishCatalogEntry?  active,
        FishExecutionPhase phase,
        string?            reasonOverride = null
    )
    {
        if (s.HasPatience && s.CurrentGP >= GP_HOOKSET)
        {
            var hookset = active?.Hookset ?? FishHookset.Normal;
            if (hookset == FishHookset.Normal)
            {
                var tug = s.BiteTug != FishTug.Unknown ? s.BiteTug : (active?.Tug ?? FishTug.Unknown);
                hookset = tug == FishTug.Weak ? FishHookset.Precision : FishHookset.Powerful;
            }

            if (hookset == FishHookset.Precision && s.Skills.CanPrecisionHookset)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_PRECISION_HS, reasonOverride ?? "precision_hookset", phase);

            if (hookset == FishHookset.Powerful && s.Skills.CanPowerfulHookset)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_POWERFUL_HS, reasonOverride ?? "powerful_hookset", phase);
        }

        return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_HOOK, reasonOverride ?? "hook", phase);
    }

    private static FishCatalogEntry? ResolveCurrentGoal(in FishSolverState s)
    {
        if (s.GoalFish is not null)
            return s.GoalFish;

        return s.IsHuntingPredator ? (s.ActiveStepFish ?? s.TargetFish) : s.TargetFish;
    }

    private static bool ShouldHoldPredatorCollectableOnConfirm(in FishSolverState s)
    {
        if (!s.CanHoldLastPredatorCollectable)
            return false;

        if (s.IsLastPredatorBeforeIntuition)
            return true;

        var yield = Math.Max(1, s.LastHookPredictedYield);
        return s.IsHuntingPredator && s.RemainingPredatorCount > 0 && s.RemainingPredatorCount <= yield;
    }

    private static int ComputeMaxSingleCatchYield(in FishSolverState s, FishCatalogEntry? goal, int effectiveRemaining)
    {
        if (goal is { IsBigFish: true } || s.HasPatience || !s.Options.UseOptimalBuffs)
            return 1;

        var maxRecoverableGP = EstimateEffectiveGPAfterCast(in s, 0);
        if (effectiveRemaining >= 3 && s.Skills.CanTripleHook && maxRecoverableGP >= GP_TRIPLE_HOOK)
            return 3;
        if (effectiveRemaining >= 2 && s.Skills.CanDoubleHook && maxRecoverableGP >= GP_DOUBLE_HOOK)
            return 2;

        return 1;
    }

    private static uint ComputeMultiHookGPReserve(in FishSolverState s, FishCatalogEntry? goal, int effectiveRemaining)
    {
        if (goal is null || goal.IsBigFish || s.HasPatience || !s.Options.UseOptimalBuffs || effectiveRemaining < 2)
            return 0;

        var willAcceptCollectable = !s.IsHuntingPredator && (s.TargetRequiresCollectable || s.HasCollectorsGlove);
        if (willAcceptCollectable)
            return 0;

        if (goal.RequiresMooch || s.HasIdenticalCast || s.Competition.TargetTugIsUnique)
        {
            if (effectiveRemaining >= 3 && s.Skills.CanTripleHook && s.MaxGP >= GP_TRIPLE_HOOK)
                return GP_TRIPLE_HOOK;
            if (s.Skills.CanDoubleHook && s.MaxGP >= GP_DOUBLE_HOOK)
                return GP_DOUBLE_HOOK;
        }

        return 0;
    }

    private static uint ComputeBurstGPNeed
    (
        in FishSolverState s,
        FishCatalogEntry?  goal,
        int                effectiveRemaining,
        bool               isBigFishGoal,
        FishExecutionPhase phase,
        uint               multiHookReserve
    )
    {
        if (s.CanOpenGoalWithFishEyes && !s.HasFishEyes && s.Skills.CanFishEyes)
            return GP_FISH_EYES;

        if (phase == FishExecutionPhase.IntuitionBurst)
            return GP_SURFACE_SLAP + GP_CHUM;

        if (multiHookReserve > 0)
            return multiHookReserve;

        if (isBigFishGoal)
            return GP_CHUM;

        if (s.HasIdenticalCast)
        {
            if (effectiveRemaining >= 3 && s.Skills.CanTripleHook)
                return GP_TRIPLE_HOOK;
            if (effectiveRemaining >= 2 && s.Skills.CanDoubleHook)
                return GP_DOUBLE_HOOK;
        }

        if (goal is { RequiresMooch: false, IsBigFish: false } &&
            effectiveRemaining >= 2 &&
            s.LastCaughtItemID == goal.ItemID &&
            s.CanIdenticalCastPrevious)
        {
            if (effectiveRemaining >= 3 && s.Skills.CanTripleHook)
                return GP_IDENTICAL_CAST + GP_TRIPLE_HOOK;
            if (s.Skills.CanDoubleHook)
                return GP_IDENTICAL_CAST + GP_DOUBLE_HOOK;
        }

        return 0;
    }

    private static uint EstimateEffectiveGPAfterCast(in FishSolverState s, uint immediateSpend)
    {
        var baseGP = s.CurrentGP > immediateSpend ? s.CurrentGP - immediateSpend : 0u;
        var bonus = 30u;
        if (s.Skills.CanThaliaksFavor && s.AnglersArtStacks >= 3)
            bonus += 150u;
        if (s.Options.UseCordials && s.IsCordialReady && s.BestCordialItemID != 0)
            bonus += s.BestCordialRestoreGP;

        return Math.Min(s.MaxGP, baseGP + bonus);
    }

    private static int CountSwimbaitSlots(in FishSolverState s)
    {
        var n = 0;
        if (s.SwimBaitSlot0 != 0) n++;
        if (s.SwimBaitSlot1 != 0) n++;
        if (s.SwimBaitSlot2 != 0) n++;
        return n;
    }

    private static bool TryFindMatchingSwimbaitSlot(in FishSolverState s, FishCatalogEntry goal, out sbyte bestSlot)
    {
        bestSlot = -1;
        if (!goal.RequiresMooch)
            return false;

        ReadOnlySpan<uint> slots = [s.SwimBaitSlot0, s.SwimBaitSlot1, s.SwimBaitSlot2];
        // 多段以小钓大链优先消耗更靠后的高阶游动饵。
        for (var chainIdx = goal.MoochChain.Length - 1; chainIdx >= 0; chainIdx--)
        {
            var needed = goal.MoochChain[chainIdx];
            for (sbyte slot = 0; slot < 3; slot++)
            {
                if (slots[slot] == needed)
                {
                    bestSlot = slot;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsMoochStepMatch(FishCatalogEntry target, uint caughtItemID)
    {
        if (caughtItemID == 0)
            return false;

        for (var i = 0; i < target.MoochChain.Length; i++)
        {
            if (target.MoochChain[i] == caughtItemID)
                return true;
        }

        return false;
    }

    private static bool IsMoochChainOrSelfMatch(FishCatalogEntry target, uint caughtItemID) =>
        IsMoochStepMatch(target, caughtItemID) ||
        (target.IsBitingSelf && caughtItemID != 0 && caughtItemID == target.ItemID);
}
