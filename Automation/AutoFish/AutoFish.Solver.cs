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
    bool CanSparefulHand = false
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
    FishAwarenessLevel    AwarenessLevel                = FishAwarenessLevel.None,
    bool                  IsLastPredatorBeforeIntuition = false,
    bool                  CanHoldLastPredatorCollectable = false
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

    public const uint STATUS_WELL_FED          = 48;
    public const uint STATUS_FISHERS_INTUITION = 568;
    public const uint STATUS_SNAGGING          = 761;
    public const uint STATUS_CHUM              = 763;
    public const uint STATUS_COLLECTORS_GLOVE  = 805;
    public const uint STATUS_ANGLERS_FORTUNE   = 850;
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
    public const uint GP_PATIENCE2      = 560;
    public const uint GP_TRIPLE_HOOK    = 700;

    public const long PRE_WINDOW_PREP_LEAD_SEC      = 300;
    public const long PRE_WINDOW_SLAP_LEAD_SEC      = 150;
    public const uint PRE_WINDOW_SLAP_MIN_GP        = 400;

    public static FishExecutionPhase ResolvePhase(in FishSolverState s)
    {
        var target = s.TargetFish;
        var windowClosed = !s.IsWindowOpen && s.Options.WaitForWindow && target is { HasWindowRestriction: true };

        if (windowClosed)
        {
            // 已弹出最后一条可收藏前置鱼的收藏品确认窗：保持窗前预备状态卡窗，等待开窗瞬间放行。
            if (s.Stage == FishSolverStage.ConfirmingCollectable &&
                s.Options.UseCollectablePrepHold &&
                s.IsLastPredatorBeforeIntuition &&
                s.CanHoldLastPredatorCollectable)
                return FishExecutionPhase.PreWindowPrep;

            if (s.WindowStartsInSec is > 0 and <= PRE_WINDOW_PREP_LEAD_SEC)
            {
                if (s.IsHuntingPredator)
                {
                    if (!s.IsLastPredatorBeforeIntuition ||
                        (s.Options.UseCollectablePrepHold && s.CanHoldLastPredatorCollectable))
                        return FishExecutionPhase.PreWindowPrep;

                    return FishExecutionPhase.WaitWindow;
                }

                // 窗前预存游动饵
                if (target!.RequiresMooch &&
                    s.Options.UseSwimbait &&
                    s.Skills.CanSparefulHand &&
                    CountSwimbaitSlots(in s) < 3 &&
                    !TryFindMatchingSwimbaitSlot(in s, target, out _))
                    return FishExecutionPhase.PreWindowPrep;

                // 窗前 150s 内可预拍击高权重杂鱼（已拍击则转 WaitWindow 静候开窗）
                if (!target.RequiresMooch &&
                    s.Options.UseOptimalBuffs &&
                    s.Skills.CanSurfaceSlapAction &&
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
        // 收藏品预备卡窗：开窗前卡住最后一条可收藏前置鱼的确认窗，开窗瞬间点“否”立即触发满时长鱼识。
        if (s.Options.UseCollectablePrepHold &&
            s.IsLastPredatorBeforeIntuition &&
            s.CanHoldLastPredatorCollectable &&
            s.Options.WaitForWindow &&
            s.TargetFish is { HasWindowRestriction: true })
        {
            if (!s.IsWindowOpen)
                return new FishSolverDecision(FishSolverActionKind.Wait, 0, "hold_collectable_for_window", FishExecutionPhase.PreWindowPrep);

            return new FishSolverDecision(FishSolverActionKind.ConfirmCollectable, 0u, "release_prep_collectable_no", phase);
        }

        if (!s.Options.AutoConfirmCollectable)
            return new FishSolverDecision(FishSolverActionKind.Wait, 0, "wait", phase);

        var accept = !s.IsHuntingPredator && (s.HasCollectorsGlove || s.TargetFish is { IsCollectable: true });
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

        // 0.5 守窗等待阶段：不抛竿、不浪费食物与技能
        if (phase == FishExecutionPhase.WaitWindow)
        {
            var reason = s.IsHuntingPredator && s.IsLastPredatorBeforeIntuition
                ? "wait_window_before_last_predator"
                : s.HasSurfaceSlap
                    ? "wait_window_prep_ready"
                    : "wait_for_window";
            return new FishSolverDecision(FishSolverActionKind.Wait, 0, reason, phase);
        }

        var target = s.TargetFish;
        var active = s.ActiveStepFish ?? target;
        var currentGoal = s.IsHuntingPredator ? active : target;
        var effectiveRemaining = s.IsHuntingPredator
            ? Math.Max(1, s.RemainingPredatorCount)
            : Math.Max(1, s.RemainingTargetCount);
        var isBigFishGoal = !s.IsHuntingPredator && target is { IsBigFish: true };
        var isMoochGoal = currentGoal is { RequiresMooch: true };

        // 1. 获得力阈值自动吃食：当前获得力低于目标鱼门槛、尚未吃到获得力食物且背包有增益食物时优先补食
        if (s.Options.AutoEatFood &&
            target is { MinGathering: > 0 } &&
            s.CurrentGathering > 0 &&
            s.CurrentGathering < target.MinGathering &&
            s.BestFoodItemID != 0 &&
            !s.HasGatheringFood)
        {
            return new FishSolverDecision(FishSolverActionKind.UseItem, s.BestFoodItemID, "eat_gathering_food", phase);
        }

        // 2. 强心剂与熟练妙招（优先补足采集力；鱼识爆发期更积极补满）
        var missingGP = s.MaxGP > s.CurrentGP ? s.MaxGP - s.CurrentGP : 0u;
        if (s.Skills.CanThaliaksFavor && s.AnglersArtStacks >= 3 && missingGP >= 150)
            return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_THALIAKS_FAVOR, "thaliaks_favor", phase);

        if (s.Options.UseCordials &&
            s.IsCordialReady &&
            s.BestCordialItemID != 0 &&
            s.BestCordialRestoreGP > 0 &&
            phase != FishExecutionPhase.PreWindowPrep)
        {
            var burstNeed = ComputeBurstGPNeed(in s, currentGoal, effectiveRemaining, isBigFishGoal, phase);
            var threshold = phase == FishExecutionPhase.IntuitionBurst
                ? (uint)MathF.Ceiling(s.BestCordialRestoreGP * 0.65f)
                : (uint)MathF.Ceiling(s.BestCordialRestoreGP * 0.85f);
            if (missingGP >= threshold || (burstNeed > s.CurrentGP && missingGP >= 150))
                return new FishSolverDecision(FishSolverActionKind.UseItem, s.BestCordialItemID, "cordial", phase);
        }

        // 3. 必备前置状态：钓组 / 收藏品手套（收藏品目标或窗前最后一条前置鱼卡窗开启；离开该状态后自动关闭手套）
        var needsSnagging = (target is { RequiresSnagging: true } || active is { RequiresSnagging: true });
        if (needsSnagging && !s.HasSnagging && s.Skills.CanSnagging)
            return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_SNAGGING, "snagging", phase);

        var needsPrepGlove = phase == FishExecutionPhase.PreWindowPrep &&
                             s.IsHuntingPredator &&
                             s.IsLastPredatorBeforeIntuition &&
                             s.CanHoldLastPredatorCollectable &&
                             s.Options.UseCollectablePrepHold;
        var needsTargetGlove = !s.IsHuntingPredator && target is { IsCollectable: true };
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

        // 4. 游动饵存鱼（熟练渔技 / Spareful Hand）：前置鱼阶段或窗前预备阶段钓到本体以小钓大垫刀鱼时优先存入游动饵槽
        if (s.Options.UseSwimbait &&
            (s.IsHuntingPredator || phase == FishExecutionPhase.PreWindowPrep) &&
            target is { RequiresMooch: true } &&
            s.CanMoochPrevious &&
            IsMoochStepMatch(target, s.LastCaughtItemID) &&
            CountSwimbaitSlots(in s) < 3 &&
            s.Skills.CanSparefulHand &&
            s.CurrentGP >= GP_SPAREFUL_HAND)
        {
            return new FishSolverDecision(
                FishSolverActionKind.UseAction,
                ACTION_SPAREFUL_HAND,
                phase == FishExecutionPhase.PreWindowPrep ? "bank_swimbait_pre_window" : "bank_swimbait_for_intuition",
                phase);
        }

        // 5. 消耗已存入的游动饵（窗前预备非前置鱼阶段保留游动饵待开窗再消耗）
        if (s.Options.UseSwimbait &&
            !(phase == FishExecutionPhase.PreWindowPrep && !s.IsHuntingPredator) &&
            isMoochGoal &&
            currentGoal is not null &&
            TryFindMatchingSwimbaitSlot(in s, currentGoal, out var swimSlot))
        {
            if (s.SelectedSwimBaitSlot != swimSlot)
                return new FishSolverDecision(FishSolverActionKind.SelectSwimbait, (uint)swimSlot, "select_swimbait", phase);

            if (s.Options.UseOptimalBuffs &&
                !s.HasChum &&
                s.Skills.CanChum &&
                s.CurrentGP >= GP_CHUM + (s.HasPatience ? GP_HOOKSET : 0u))
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_CHUM, "chum_swimbait", phase);

            return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_CAST, "cast_swimbait", phase);
        }

        // 6. 即时以小钓大链优先消费（窗前预备非前置鱼阶段若无法存游动饵则不消耗于空窗）
        if (!(phase == FishExecutionPhase.PreWindowPrep && !s.IsHuntingPredator) &&
            isMoochGoal &&
            currentGoal is not null &&
            IsMoochStepMatch(currentGoal, s.LastCaughtItemID))
        {
            if (s.CanMoochPrevious && s.Skills.CanMooch)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_MOOCH, "mooch", phase);

            if (s.HasMakeshiftBait && s.Skills.CanMooch)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_MOOCH, "makeshift_mooch", phase);

            if (s.CanMooch2Previous && s.Skills.CanMooch2 && s.CurrentGP >= GP_MOOCH2)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_MOOCH2, "mooch2", phase);

            if (s.Skills.CanMakeshiftBait && !s.HasMakeshiftBait && s.AnglersArtStacks >= 5 && s.CanMooch2Previous)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_MAKESHIFT_BAIT, "makeshift_bait", phase);
        }

        // 7. 可解释 EV 增益决策（专一垂钓 / 拍击水面 / 撒饵 / 耐心）
        if (s.Options.UseOptimalBuffs && currentGoal is not null)
        {
            if (isMoochGoal)
            {
                if (!s.HasPrizeCatch && !s.HasPatience && s.Skills.CanPrizeCatch && s.CurrentGP >= GP_PRIZE_CATCH + GP_MOOCH2)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_PRIZE_CATCH, "prize_catch_mooch", phase);

                if (!s.HasPatience && !s.HasPrizeCatch && s.Skills.CanPatience2 && s.CurrentGP >= GP_PATIENCE2 + GP_HOOKSET)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_PATIENCE2, "patience2_mooch", phase);

                if (!s.HasPatience && !s.HasPrizeCatch && s.Skills.CanPatience && s.CurrentGP >= GP_PATIENCE + GP_HOOKSET)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_PATIENCE, "patience_mooch", phase);

                var slapMooch = AutoFishEVModel.EvaluateSurfaceSlap(in s, currentGoal, effectiveRemaining, isBigFishGoal, phase);
                if (slapMooch.Recommended)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_SURFACE_SLAP, "surface_slap_mooch", phase);
            }
            else
            {
                // 7a. 专一垂钓（普通鱼与直感前置鱼均可专一+双/三提；鱼王/收藏品/最后一条卡窗前置鱼禁用）
                if (!isBigFishGoal &&
                    !currentGoal.IsCollectable &&
                    !needsPrepGlove &&
                    !s.HasIdenticalCast &&
                    s.CanIdenticalCastPrevious &&
                    s.LastCaughtItemID == currentGoal.ItemID &&
                    effectiveRemaining >= 2 &&
                    s.Skills.CanIdenticalCastAction &&
                    s.CurrentGP >= GP_IDENTICAL_CAST)
                {
                    var canAffordTriple = effectiveRemaining >= 3 && s.Skills.CanTripleHook &&
                                          EstimateEffectiveGPAfterCast(in s, GP_IDENTICAL_CAST) >= GP_TRIPLE_HOOK;
                    var canAffordDouble = effectiveRemaining >= 2 && s.Skills.CanDoubleHook &&
                                          EstimateEffectiveGPAfterCast(in s, GP_IDENTICAL_CAST) >= GP_DOUBLE_HOOK;

                    if (canAffordTriple || canAffordDouble || s.Competition.SameTugCompetitors > 0)
                        return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_IDENTICAL_CAST, "identical_cast", phase);
                }

                // 7b. 拍击水面（由 EV 模型基于实测权重与阶段判断是否正收益）
                var slapDecision = AutoFishEVModel.EvaluateSurfaceSlap(in s, currentGoal, effectiveRemaining, isBigFishGoal, phase);
                if (slapDecision.Recommended)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_SURFACE_SLAP, slapDecision.Reason, phase);

                // 7c. 撒饵（由 EV 模型综合剩余窗口、爆发阶段与 GP 保留评估）
                var chumDecision = AutoFishEVModel.EvaluateChum(in s, currentGoal, effectiveRemaining, isBigFishGoal, phase);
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

        // 1. 诱饵技能（雄心/谦逊之诱；已触发必咬音效后停止再叠诱饵）
        if (s.Options.UseLureSkills &&
            active is not null &&
            active.LureType != FishLureType.None &&
            !s.HasIdenticalCast &&
            !s.HasGuaranteedBite)
        {
            var desiredStacks = Math.Max((byte)1, active.LureStack);
            if (s.LureStacksApplied < desiredStacks && s.CurrentGP >= GP_LURE)
            {
                if (active.LureType == FishLureType.Ambitious && s.Skills.CanAmbitiousLure)
                    return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_AMBITIOUS_LURE, "ambitious_lure", phase);
                if (active.LureType == FishLureType.Modest && s.Skills.CanModestLure)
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
        var isTargetStep = !s.IsHuntingPredator && (active is null || s.TargetFish is null || active.ItemID == s.TargetFish.ItemID);
        var isBigFishStep = isTargetStep && active is { IsBigFish: true };
        var effectiveRemaining = s.IsHuntingPredator
            ? Math.Max(1, s.RemainingPredatorCount)
            : Math.Max(1, s.RemainingTargetCount);

        // 窗前预备仅做预拍水时：咬钩一律直接单提以便拿到高权重杂鱼后立刻拍击水面
        if (phase == FishExecutionPhase.PreWindowPrep && !s.IsHuntingPredator && s.TargetFish is { RequiresMooch: false })
            return ChooseSingleHook(in s, active, phase);

        // 1. 专一垂钓生效：100% 锁定当前阶段目标鱼
        if (s.HasIdenticalCast && !isBigFishStep)
            return ChooseOptimalHookForConfirmedTarget(in s, active, effectiveRemaining, isBigFishStep, phase);

        // 2. 放竿跳过评估（错竿型 / 明显超时或鱼王过早咬钩；必咬生效时永不跳过）
        var skipDecision = AutoFishEVModel.EvaluateBiteSkip(in s, active, isBigFishStep);
        if (skipDecision.Recommended)
            return new FishSolverDecision(FishSolverActionKind.Wait, 0, skipDecision.Reason, phase);

        // 3. 目标竿型唯一且非鱼王：免专一直出双/三提
        if (!isBigFishStep &&
            !s.IsMoochCast &&
            s.Options.UseOptimalBuffs &&
            s.Competition.TargetTugIsUnique &&
            active is not null &&
            s.BiteTug == active.Tug)
        {
            return ChooseOptimalHookForConfirmedTarget(in s, active, effectiveRemaining, isBigFishStep, phase);
        }

        // 4. 单提（耐心下严格按精准/强力提钩，非耐心下常规提钩）
        return ChooseSingleHook(in s, active, phase);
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
        var canMulti = !isBigFishStep && (active is null || !active.IsCollectable);
        if (canMulti && s.Options.UseOptimalBuffs)
        {
            if (effectiveRemaining >= 3 && s.Skills.CanTripleHook && s.CurrentGP >= GP_TRIPLE_HOOK)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_TRIPLE_HOOK, "triple_hook", phase);

            if (effectiveRemaining >= 2 && s.Skills.CanDoubleHook && s.CurrentGP >= GP_DOUBLE_HOOK)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_DOUBLE_HOOK, "double_hook", phase);
        }

        return ChooseSingleHook(in s, active, phase);
    }

    private static FishSolverDecision ChooseSingleHook(in FishSolverState s, FishCatalogEntry? active, FishExecutionPhase phase)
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
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_PRECISION_HS, "precision_hookset", phase);

            if (hookset == FishHookset.Powerful && s.Skills.CanPowerfulHookset)
                return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_POWERFUL_HS, "powerful_hookset", phase);
        }

        return new FishSolverDecision(FishSolverActionKind.UseAction, ACTION_HOOK, "hook", phase);
    }

    private static uint ComputeBurstGPNeed
    (
        in FishSolverState s,
        FishCatalogEntry?  goal,
        int                effectiveRemaining,
        bool               isBigFishGoal,
        FishExecutionPhase phase
    )
    {
        if (phase == FishExecutionPhase.IntuitionBurst)
            return GP_SURFACE_SLAP + GP_CHUM;

        if (isBigFishGoal)
            return GP_CHUM;

        if (s.HasIdenticalCast)
        {
            if (effectiveRemaining >= 3 && s.Skills.CanTripleHook)
                return GP_TRIPLE_HOOK;
            if (effectiveRemaining >= 2 && s.Skills.CanDoubleHook)
                return GP_DOUBLE_HOOK;
        }

        if (goal is { RequiresMooch: false, IsCollectable: false } &&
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
}
