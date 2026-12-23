using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoGather
{
    private const uint STATUS_BOUNTIFUL     = 756;
    private const uint STATUS_BOUNTIFUL_II  = 1286;
    private const uint STATUS_SOLID_AGE     = 2765;
    private const uint STATUS_YIELD         = 219;
    private const uint STATUS_GIFT_1        = 2666;
    private const uint STATUS_GIFT_2        = 759;
    private const uint STATUS_TIDINGS       = 2667;
    private const uint STATUS_TWELVES_BOUNTY = 825;
    private const uint STATUS_GIVING_LAND   = 1802;

    private const uint QUEST_GP_REGEN       = 68160;
    private const uint ITEM_UI_CAT_CRYSTAL  = 59;
    private const int  GIVING_LAND_YIELD    = 20;

    [Flags]
    private enum GatherEffectFlags : byte
    {
        None          = 0,
        TwelvesBounty = 1 << 0,
        Bountiful     = 1 << 1,
        Yield1        = 1 << 2,
        Yield2        = 1 << 3,
        GivingLand    = 1 << 4,
        Gift1         = 1 << 5,
        Gift2         = 1 << 6,
        Tidings       = 1 << 7
    }

    private readonly record struct GatherActionDef
    (
        uint              BotanistActionID,
        uint              MinerActionID,
        uint              StatusID,
        byte              MinLevel,
        ushort            GpCost,
        uint              BotanistQuestID,
        uint              MinerQuestID,
        GatherEffectFlags Effect
    )
    {
        public uint GetActionID(uint classJobID) => classJobID == 17 ? BotanistActionID : MinerActionID;
        public uint GetQuestID(uint classJobID)  => classJobID == 17 ? BotanistQuestID : MinerQuestID;
    }

    // 所有技能 ID、状态 ID、GP 消耗、等级与前置任务均已对照国服 EXD 与 AtmoOmen/GatherBuddyReborn 核对。
    private static readonly GatherActionDef ActLuck          = new(4095,  4081,  0,                     55, 200, 67586, 67618, GatherEffectFlags.None);
    private static readonly GatherActionDef ActWise          = new(26522, 26521, STATUS_SOLID_AGE,      90, 0,   0,     0,     GatherEffectFlags.None);
    private static readonly GatherActionDef ActSolidAge      = new(215,   232,   STATUS_SOLID_AGE,      25, 300, 0,     0,     GatherEffectFlags.None);
    private static readonly GatherActionDef ActYield1        = new(222,   239,   STATUS_YIELD,          30, 400, 0,     0,     GatherEffectFlags.Yield1);
    private static readonly GatherActionDef ActYield2        = new(224,   241,   STATUS_YIELD,          40, 500, 0,     0,     GatherEffectFlags.Yield2);
    private static readonly GatherActionDef ActBountiful1    = new(4087,  4073,  STATUS_BOUNTIFUL,      24, 100, 0,     0,     GatherEffectFlags.Bountiful);
    private static readonly GatherActionDef ActBountiful2    = new(273,   272,   STATUS_BOUNTIFUL_II,   68, 100, 68159, 68093, GatherEffectFlags.Bountiful);
    private static readonly GatherActionDef ActGift1         = new(21178, 21177, STATUS_GIFT_1,         15, 50,  0,     0,     GatherEffectFlags.Gift1);
    private static readonly GatherActionDef ActGift2         = new(25590, 25589, STATUS_GIFT_2,         50, 100, 0,     0,     GatherEffectFlags.Gift2);
    private static readonly GatherActionDef ActTidings       = new(21204, 21203, STATUS_TIDINGS,        81, 200, 0,     0,     GatherEffectFlags.Tidings);
    private static readonly GatherActionDef ActTwelvesBounty = new(282,   280,   STATUS_TWELVES_BOUNTY, 20, 150, 0,     0,     GatherEffectFlags.TwelvesBounty);
    private static readonly GatherActionDef ActGivingLand    = new(4590,  4589,  STATUS_GIVING_LAND,    74, 200, 0,     0,     GatherEffectFlags.GivingLand);

    private readonly record struct GatherSlotSnapshot
    (
        int   Index,
        uint  ItemID,
        sbyte Yield,
        sbyte BoonChance,
        bool  HasBonus,
        bool  HasGivingLandBuff,
        bool  IsCollectable,
        bool  IsHidden,
        bool  IsRare
    );

    private sealed class SolverContext
    {
        public required uint                       ClassJobID      { get; init; }
        public required int                        PlayerLevel     { get; init; }
        public required uint                       MaxGP           { get; init; }
        public required uint                       InitialGP       { get; init; }
        public required int                        MaxIntegrity    { get; init; }
        public required int                        BountifulYield  { get; init; }
        public required int                        BountyYield     { get; init; }
        public required uint                       GPRegenPerHit   { get; init; }
        public required uint                       GPRegenPerTick  { get; init; }
        public required bool                       OptimizeForCost { get; init; }
        public required List<GatherActionDef>      Available       { get; init; }
        public          uint                       BaselineYield   { get; set; }
        public          uint                       BestYield       { get; set; }
        public          int                        BestGP          { get; set; }
        public          List<uint>                 BestActions     { get; } = [];
        public          Stack<uint>                UsedActions     { get; } = [];
    }

    private readonly record struct SolverState
    (
        SolverContext     Context,
        uint              TotalYield,
        ushort            GP,
        byte              Integrity,
        byte              BoonChance,
        byte              Yield,
        byte              BoonYield,
        GatherEffectFlags Effects,
        byte              RestoredGP
    );

    // 依据 AddonGathering.AtkValues 布局（同 AtmoOmen/GatherBuddyReborn GatheringReader/ItemSlotReader）读取槽位与耐久。
    private static unsafe bool TryReadGatherWindow
    (
        AddonGathering*              addon,
        uint                         targetItemID,
        out GatherSlotSnapshot       targetSlot,
        out int                      integrityRemaining,
        out int                      integrityMax,
        out bool                     hasUnhidden
    )
    {
        targetSlot         = default;
        integrityRemaining = 0;
        integrityMax       = 0;
        hasUnhidden        = false;

        if (addon == null || !addon->IsVisible || addon->AtkValues == null || addon->AtkValuesCount <= 110)
            return false;

        var values = addon->AtkValues;
        var slotFlags = values[98].UInt;
        integrityRemaining = (int)values[109].UInt;
        integrityMax       = (int)values[110].UInt;

        var found = false;
        for (var i = 0; i < 8; i++)
        {
            var offset = 5 + i * 11;
            var itemID = values[offset + 1].UInt;
            if (itemID == 0)
                continue;

            var isHidden = (slotFlags & (1u << i)) != 0;
            if (isHidden)
                hasUnhidden = true;

            if (itemID != targetItemID)
                continue;

            var flagsRaw = values[offset + 5].UInt;
            var buffsRaw = values[offset + 7].UInt;
            targetSlot = new GatherSlotSnapshot(
                Index: i,
                ItemID: itemID,
                Yield: (sbyte)(buffsRaw & 0xFF),
                BoonChance: (sbyte)((buffsRaw >> 8) & 0xFF),
                HasBonus: (flagsRaw & 4) != 0,
                HasGivingLandBuff: values[offset + 9].Bool,
                IsCollectable: values[offset + 10].UInt == 2,
                IsHidden: isHidden,
                IsRare: (slotFlags & (1u << (16 + i))) != 0);
            found = true;
        }

        return found;
    }

    private static unsafe uint TryReadGivingLandCooldown()
    {
        if (!LuminaGetter.TryGetRow<Lumina.Excel.Sheets.Action>(ActGivingLand.BotanistActionID, out var row) || row.CooldownGroup == 0)
            return 0;

        var detail = ActionManager.Instance()->GetRecastGroupDetail(row.CooldownGroup - 1);
        if (detail == null)
            return 0;

        var remain = detail->Total - detail->Elapsed;
        return remain > 0f ? (uint)MathF.Ceiling(remain) : 0u;
    }

    private static bool IsCrystalItem(uint itemID) =>
        LuminaGetter.TryGetRow<Item>(itemID, out var row) && row.ItemUICategory.RowId == ITEM_UI_CAT_CRYSTAL;

    private static bool IsActionUnlocked(uint classJobID, uint playerLevel, GatherActionDef def)
    {
        if (playerLevel < def.MinLevel)
            return false;

        var questID = def.GetQuestID(classJobID);
        return questID == 0 || QuestManager.IsQuestComplete(questID);
    }

    private static unsafe Queue<uint> BuildOptimalGatherPlan
    (
        IPlayerCharacter   player,
        uint               classJobID,
        GatherSlotSnapshot slot,
        int                integrityRemaining,
        int                integrityMax,
        bool               isTimedNode,
        int                remainingNeeded
    )
    {
        var result = new Queue<uint>();
        if (slot.IsRare || slot.IsCollectable || integrityRemaining <= 0 || remainingNeeded <= slot.Yield)
            return result;

        var playerLevel = (uint)player.Level;
        var currentGP = player.CurrentGp;
        var maxGP = player.MaxGp;
        var isCrystal = IsCrystalItem(slot.ItemID);
        var hasBountiful2 = IsActionUnlocked(classJobID, playerLevel, ActBountiful2);
        var activeBountiful = hasBountiful2 ? ActBountiful2 : ActBountiful1;
        // 未内置 GatherBuddy 外部 CSV 转换表；高产II/丰收II 保守按 +2 计算，确保普通点优先用高产、加成点优先用理智/王土。
        var bountifulYield = hasBountiful2 ? 2 : 1;
        var gpQuestDone = QuestManager.IsQuestComplete(QUEST_GP_REGEN);
        var gpPerTick = gpQuestDone ? (playerLevel >= 83 ? 8u : playerLevel >= 80 ? 7u : 6u) : 5u;
        var gpPerHit = gpQuestDone && playerLevel >= 80 ? 6u : 5u;
        var givingLandCd = TryReadGivingLandCooldown();

        var available = new List<GatherActionDef>(9);
        if (isCrystal && IsActionUnlocked(classJobID, playerLevel, ActTwelvesBounty))
            available.Add(ActTwelvesBounty);
        if (IsActionUnlocked(classJobID, playerLevel, ActSolidAge))
            available.Add(ActSolidAge);
        if (IsActionUnlocked(classJobID, playerLevel, ActYield1))
            available.Add(ActYield1);
        if (IsActionUnlocked(classJobID, playerLevel, ActYield2))
            available.Add(ActYield2);
        if (slot.BoonChance > 0 && IsActionUnlocked(classJobID, playerLevel, ActGift1))
            available.Add(ActGift1);
        if (slot.BoonChance > 0 && IsActionUnlocked(classJobID, playerLevel, ActGift2))
            available.Add(ActGift2);
        if (slot.BoonChance > 0 && IsActionUnlocked(classJobID, playerLevel, ActTidings))
            available.Add(ActTidings);
        if (IsActionUnlocked(classJobID, playerLevel, activeBountiful))
            available.Add(activeBountiful);
        if (isCrystal && givingLandCd == 0 && IsActionUnlocked(classJobID, playerLevel, ActGivingLand))
            available.Add(ActGivingLand);

        var hasBountiful = HasStatus(player, STATUS_BOUNTIFUL) || HasStatus(player, STATUS_BOUNTIFUL_II);
        var hasTidings = HasStatus(player, STATUS_TIDINGS);
        var effects = GatherEffectFlags.None;
        foreach (var def in available)
        {
            if (def.StatusID != 0 && HasStatus(player, def.StatusID))
                effects |= def.Effect;
        }
        if (hasBountiful)
            effects |= GatherEffectFlags.Bountiful;

        var baseYield = Math.Max(1,
            slot.Yield
            - (hasBountiful ? bountifulYield : 0)
            + (slot.HasGivingLandBuff ? GIVING_LAND_YIELD : 0)
            - (slot.HasBonus ? 1 : 0));
        var boonChance = (byte)Math.Clamp((int)slot.BoonChance, 0, 100);
        var boonYield = (byte)(hasTidings ? 2 : 1);

        var context = new SolverContext
        {
            ClassJobID      = classJobID,
            PlayerLevel     = (int)playerLevel,
            MaxGP           = maxGP,
            InitialGP       = currentGP,
            MaxIntegrity    = integrityMax,
            BountifulYield  = bountifulYield,
            BountyYield     = playerLevel >= 71 ? 3 : 2,
            GPRegenPerHit   = gpPerHit,
            GPRegenPerTick  = gpPerTick,
            OptimizeForCost = !isTimedNode,
            Available       = available
        };

        var state = new SolverState(
            context,
            TotalYield: 0,
            GP: (ushort)Math.Min(currentGP, ushort.MaxValue),
            Integrity: (byte)Math.Clamp(integrityRemaining, 0, 20),
            BoonChance: boonChance,
            Yield: (byte)Math.Clamp(baseYield, 1, 255),
            BoonYield: boonYield,
            Effects: effects,
            RestoredGP: 0);

        if (isTimedNode)
            SolveGatherDFS(state, allowMultiStep: true);
        else
            SolveRegularNode(state, activeBountiful, isCrystal, givingLandCd);

        for (var i = context.BestActions.Count - 1; i >= 0; i--)
            result.Enqueue(context.BestActions[i]);

        return result;
    }

    private static void SolveRegularNode(SolverState state, GatherActionDef activeBountiful, bool isCrystal, uint givingLandCd)
    {
        var context = state.Context;
        if (isCrystal && givingLandCd == 0 && state.Integrity >= 4 &&
            context.Available.Exists(a => a.BotanistActionID == ActGivingLand.BotanistActionID) &&
            state.GP >= ActGivingLand.GpCost &&
            (state.Effects & GatherEffectFlags.GivingLand) == 0)
        {
            context.BestActions.Add(ActGivingLand.GetActionID(context.ClassJobID));
            return;
        }

        var hasBountiful = context.Available.Exists(a => a.Effect == GatherEffectFlags.Bountiful);
        var hasBounty = isCrystal && context.Available.Exists(a => a.Effect == GatherEffectFlags.TwelvesBounty);
        var bountifulYield = hasBountiful ? (uint)context.BountifulYield * 1000u : 0u;
        var bountyYield = hasBounty ? (uint)context.BountyYield * 1000u * state.Integrity * 100u / ActTwelvesBounty.GpCost : 0u;
        var fillerYield = Math.Max(bountifulYield, bountyYield);

        context.Available.RemoveAll(a => a.Effect is GatherEffectFlags.Bountiful or GatherEffectFlags.GivingLand);
        context.BaselineYield = (uint)(state.Yield * 1000 + state.BoonChance * 10 * state.BoonYield) * state.Integrity;

        SolveGatherDFS(state, allowMultiStep: false);

        var beatsFiller = context.BestActions.Count > 0 && context.BestYield > fillerYield;
        if (!beatsFiller)
        {
            context.BestActions.Clear();
            var canUseGiving = isCrystal && context.PlayerLevel >= ActGivingLand.MinLevel;
            var keepGP = canUseGiving
                ? (int)ActGivingLand.GpCost - Math.Max((int)((givingLandCd - 10 - state.Integrity * 2 - 2) * context.GPRegenPerTick / 3), 0)
                : 0;
            if (fillerYield <= 1000 && context.PlayerLevel >= ActTidings.MinLevel)
                keepGP = Math.Max(keepGP, ActTidings.GpCost);
            keepGP = Math.Clamp(keepGP, 0, (int)context.MaxGP);

            var simGP = (int)state.GP;
            var simEffects = state.Effects;

            if (hasBounty &&
                (simEffects & GatherEffectFlags.TwelvesBounty) == 0 &&
                simGP >= ActTwelvesBounty.GpCost &&
                simGP - ActTwelvesBounty.GpCost + (int)(context.GPRegenPerHit * state.Integrity) >= keepGP)
            {
                context.BestActions.Add(ActTwelvesBounty.GetActionID(context.ClassJobID));
                return;
            }

            if (hasBountiful && !hasBounty &&
                (simEffects & GatherEffectFlags.Bountiful) == 0 &&
                simGP >= activeBountiful.GpCost &&
                simGP - activeBountiful.GpCost + (int)context.GPRegenPerHit >= keepGP)
            {
                context.BestActions.Add(activeBountiful.GetActionID(context.ClassJobID));
            }
        }
    }

    private static void SolveGatherDFS(SolverState state, bool allowMultiStep)
    {
        var context = state.Context;
        if (state.Integrity == 0)
        {
            if (context.OptimizeForCost)
            {
                var extraYield = state.TotalYield > context.BaselineYield ? state.TotalYield - context.BaselineYield : 0u;
                var totalAvailable = context.InitialGP + state.RestoredGP;
                var usedGP = totalAvailable > state.GP ? totalAvailable - state.GP : 0u;
                var yieldPer100 = usedGP == 0 ? 0u : (uint)((long)extraYield * 100 / usedGP);

                if (yieldPer100 > context.BestYield || (yieldPer100 == context.BestYield && usedGP > context.BestGP && yieldPer100 > 0))
                {
                    context.BestYield = yieldPer100;
                    context.BestGP    = (int)usedGP;
                    context.BestActions.Clear();
                    context.BestActions.AddRange(context.UsedActions);
                }
            }
            else if (state.TotalYield > context.BestYield || (state.TotalYield == context.BestYield && state.GP > context.BestGP))
            {
                context.BestYield = state.TotalYield;
                context.BestGP    = state.GP;
                context.BestActions.Clear();
                context.BestActions.AddRange(context.UsedActions);
            }
            return;
        }

        // 每次递归先尝试直接挥镐采集（actionID = 0），作为无技能基线及收尾分支。
        var hitYield = (uint)(state.Yield * 1000 + state.BoonYield * state.BoonChance * 10);
        var bonus = (state.Effects & GatherEffectFlags.Bountiful) != 0 ? (uint)context.BountifulYield * 1000u : 0u;
        var nextEffects = (state.Effects & GatherEffectFlags.Bountiful) != 0 ? state.Effects ^ GatherEffectFlags.Bountiful : state.Effects;
        var regen = Math.Min(context.GPRegenPerHit, context.MaxGP - state.GP);
        context.UsedActions.Push(0);
        SolveGatherDFS(state with
        {
            TotalYield = state.TotalYield + hitYield + bonus,
            Integrity  = (byte)(state.Integrity - 1),
            GP         = (ushort)(state.GP + regen),
            RestoredGP = (byte)Math.Min(byte.MaxValue, state.RestoredGP + regen),
            Effects    = nextEffects
        }, allowMultiStep);
        context.UsedActions.Pop();

        foreach (var def in context.Available)
        {
            if (def.GpCost > state.GP)
                continue;
            if (def.Effect != GatherEffectFlags.None && (def.Effect & state.Effects) != 0)
                continue;
            if (def.BotanistActionID == ActSolidAge.BotanistActionID && state.Integrity >= context.MaxIntegrity - 1)
                continue;
            if (def.BotanistActionID == ActYield1.BotanistActionID && (state.Effects & GatherEffectFlags.Yield2) != 0)
                continue;
            if (def.BotanistActionID == ActYield2.BotanistActionID && (state.Effects & GatherEffectFlags.Yield1) != 0)
                continue;

            var isSingleUse = def.Effect == GatherEffectFlags.Bountiful || def.BotanistActionID == ActSolidAge.BotanistActionID;
            if (!isSingleUse && state.TotalYield != 0 && state.GP - state.RestoredGP >= def.GpCost)
                continue;

            if (!allowMultiStep && !isSingleUse && context.UsedActions.Count >= 4)
                continue;

            var nextState = state with
            {
                GP      = (ushort)(state.GP - def.GpCost),
                Effects = state.Effects | def.Effect
            };

            if (def.BotanistActionID == ActSolidAge.BotanistActionID)
            {
                nextState = nextState with
                {
                    Integrity  = (byte)(nextState.Integrity + 1),
                    TotalYield = context.PlayerLevel >= 90
                        ? nextState.TotalYield + hitYield / 2
                        : nextState.TotalYield
                };
            }
            else if (def.BotanistActionID == ActYield1.BotanistActionID)
            {
                nextState = nextState with { Yield = (byte)Math.Min(255, nextState.Yield + 1) };
            }
            else if (def.BotanistActionID == ActYield2.BotanistActionID)
            {
                nextState = nextState with { Yield = (byte)Math.Min(255, nextState.Yield + 2) };
            }
            else if (def.BotanistActionID == ActGift1.BotanistActionID)
            {
                nextState = nextState with { BoonChance = (byte)Math.Min(100, nextState.BoonChance + 10) };
            }
            else if (def.BotanistActionID == ActGift2.BotanistActionID)
            {
                nextState = nextState with { BoonChance = (byte)Math.Min(100, nextState.BoonChance + 30) };
            }
            else if (def.BotanistActionID == ActTidings.BotanistActionID)
            {
                nextState = nextState with { BoonYield = 2 };
            }
            else if (def.BotanistActionID == ActTwelvesBounty.BotanistActionID)
            {
                nextState = nextState with { Yield = (byte)Math.Min(255, nextState.Yield + context.BountyYield) };
            }
            else if (def.BotanistActionID == ActGivingLand.BotanistActionID)
            {
                nextState = nextState with { Yield = (byte)Math.Min(255, nextState.Yield + GIVING_LAND_YIELD) };
            }

            context.UsedActions.Push(def.GetActionID(context.ClassJobID));
            SolveGatherDFS(nextState, allowMultiStep);
            context.UsedActions.Pop();
        }
    }
}
