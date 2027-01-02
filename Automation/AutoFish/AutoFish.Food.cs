using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class AutoFish
{
    private const uint BASE_PARAM_GATHERING  = 72;
    private const uint BASE_PARAM_PERCEPTION = 73;
    private const uint ITEM_UI_CAT_MEAL      = 46;

    private readonly record struct FoodStatBonus
    (
        bool  IsRelative,
        sbyte ValueNQ,
        short MaxNQ,
        sbyte ValueHQ,
        short MaxHQ
    )
    {
        public bool HasBonus => ValueNQ > 0 || ValueHQ > 0;
    }

    private readonly record struct FishingFoodEntry
    (
        uint          ItemID,
        bool          CanBeHQ,
        FoodStatBonus Gathering,
        FoodStatBonus Perception
    );

    private static readonly List<FishingFoodEntry>                              FishingFoods       = [];
    private static readonly Dictionary<uint, (FishingFoodEntry Entry, bool HQ)> FishingFoodByParam = [];
    private static bool fishingFoodIndexBuilt;

    private static void EnsureFishingFoodIndex()
    {
        if (fishingFoodIndexBuilt)
            return;

        fishingFoodIndexBuilt = true;
        foreach (var item in LuminaGetter.Get<Item>())
        {
            if (item.ItemUICategory.RowId != ITEM_UI_CAT_MEAL || !item.ItemAction.IsValid)
                continue;

            var action = item.ItemAction.Value;
            if (action.Action.RowId is not (844 or 845 or 846) || action.Data.Count < 2)
                continue;
            if (action.Data[0] != AutoFishSolver.STATUS_WELL_FED)
                continue;

            if (!LuminaGetter.TryGetRow<ItemFood>(action.Data[1], out var food))
                continue;

            FoodStatBonus gatheringBonus = default;
            FoodStatBonus perceptionBonus = default;
            for (var i = 0; i < food.Params.Count; i++)
            {
                var p = food.Params[i];
                if (p.Value <= 0 && p.ValueHQ <= 0)
                    continue;

                if (p.BaseParam.RowId == BASE_PARAM_GATHERING)
                    gatheringBonus = new FoodStatBonus(p.IsRelative, p.Value, p.Max, p.ValueHQ, p.MaxHQ);
                else if (p.BaseParam.RowId == BASE_PARAM_PERCEPTION)
                    perceptionBonus = new FoodStatBonus(p.IsRelative, p.Value, p.Max, p.ValueHQ, p.MaxHQ);
            }

            if (!gatheringBonus.HasBonus && !perceptionBonus.HasBonus)
                continue;

            var entry = new FishingFoodEntry(item.RowId, item.CanBeHq, gatheringBonus, perceptionBonus);
            FishingFoods.Add(entry);

            var nqParam = (uint)action.Data[1];
            FishingFoodByParam.TryAdd(nqParam, (entry, false));
            if (item.CanBeHq && action.DataHQ.Count >= 2)
            {
                var hqParam = (uint)action.DataHQ[1] + 10_000u;
                FishingFoodByParam.TryAdd(hqParam, (entry, true));
            }
        }
    }

    public bool CanMeetFishGathering(int minGathering, out int maxReachableGathering) =>
        CanMeetFishStats(minGathering, 0, out maxReachableGathering, out _, out _);

    public bool CanMeetFishStats
    (
        int      minGathering,
        int      minPerception,
        out int  maxReachableGathering,
        out int  maxReachablePerception,
        out bool gatheringFailed
    )
    {
        maxReachableGathering  = 0;
        maxReachablePerception = 0;
        gatheringFailed        = false;

        if ((minGathering <= 0 && minPerception <= 0) ||
            !DalamudServices.ClientState.IsLoggedIn ||
            !DalamudServices.PlayerState.IsLoaded ||
            DalamudServices.PlayerState.ClassJob.RowId != 18)
            return true;

        var curGathering = ReadCurrentGathering();
        var curPerception = ReadCurrentPerception();
        maxReachableGathering  = curGathering;
        maxReachablePerception = curPerception;

        var gaOk = minGathering <= 0 || curGathering <= 0 || curGathering >= minGathering;
        var peOk = minPerception <= 0 || curPerception <= 0 || curPerception >= minPerception;
        if (gaOk && peOk)
            return true;

        if (config.AutoEatFood && DalamudServices.ObjectTable.LocalPlayer is { } player)
        {
            _ = HasActiveFishingFood(player, curGathering, curPerception, out var activeGaBonus, out var activePeBonus);
            var foodID = FindBestOwnedFishingFood(
                curGathering,
                minGathering,
                activeGaBonus,
                curPerception,
                minPerception,
                activePeBonus,
                out var bestReachableGa,
                out var bestReachablePe);

            if (bestReachableGa > maxReachableGathering)
                maxReachableGathering = bestReachableGa;
            if (bestReachablePe > maxReachablePerception)
                maxReachablePerception = bestReachablePe;

            if (foodID != 0)
                return true;
        }

        gatheringFailed = minGathering > 0 && curGathering > 0 && maxReachableGathering < minGathering;
        return false;
    }

    private static int ReadCurrentGathering()
    {
        var ps = PlayerState.Instance();
        return ps != null && ps->IsLoaded ? ps->Attributes[(int)BASE_PARAM_GATHERING] : 0;
    }

    private static int ReadCurrentPerception()
    {
        var ps = PlayerState.Instance();
        return ps != null && ps->IsLoaded ? ps->Attributes[(int)BASE_PARAM_PERCEPTION] : 0;
    }

    private static bool HasActiveFishingFood
    (
        IPlayerCharacter player,
        int              currentGathering,
        int              currentPerception,
        out int          activeGatheringBonus,
        out int          activePerceptionBonus
    )
    {
        activeGatheringBonus  = 0;
        activePerceptionBonus = 0;
        EnsureFishingFoodIndex();

        foreach (var status in player.StatusList)
        {
            if (status.StatusID != AutoFishSolver.STATUS_WELL_FED)
                continue;

            if (FishingFoodByParam.TryGetValue(status.Param, out var match))
            {
                activeGatheringBonus  = ComputeFoodStatGain(match.Entry.Gathering, match.HQ, currentGathering, alreadyIncluded: true);
                activePerceptionBonus = ComputeFoodStatGain(match.Entry.Perception, match.HQ, currentPerception, alreadyIncluded: true);
                return true;
            }
        }

        return false;
    }

    private static uint FindBestOwnedFishingFood
    (
        int     currentGathering,
        int     requiredGathering,
        int     activeGatheringBonus,
        int     currentPerception,
        int     requiredPerception,
        int     activePerceptionBonus,
        out int bestReachableGathering,
        out int bestReachablePerception
    )
    {
        bestReachableGathering  = currentGathering;
        bestReachablePerception = currentPerception;

        var needGa = requiredGathering > 0 && currentGathering > 0 && currentGathering < requiredGathering;
        var needPe = requiredPerception > 0 && currentPerception > 0 && currentPerception < requiredPerception;
        if (!needGa && !needPe)
            return 0;

        var inv = InventoryManager.Instance();
        if (inv == null)
            return 0;

        EnsureFishingFoodIndex();
        var baseGathering = Math.Max(0, currentGathering - Math.Max(0, activeGatheringBonus));
        var basePerception = Math.Max(0, currentPerception - Math.Max(0, activePerceptionBonus));

        var maxReachableGa = currentGathering;
        var maxReachablePe = currentPerception;
        uint bestSufficientRawID = 0;
        var bestSufficientExcess = int.MaxValue;

        void Consider(FishingFoodEntry entry, bool isHQ)
        {
            if (inv->GetInventoryItemCount(entry.ItemID, isHq: isHQ) <= 0)
                return;

            var gainGa = ComputeFoodStatGain(entry.Gathering, isHQ, baseGathering, alreadyIncluded: false);
            var gainPe = ComputeFoodStatGain(entry.Perception, isHQ, basePerception, alreadyIncluded: false);
            var resGa = baseGathering + gainGa;
            var resPe = basePerception + gainPe;

            if (resGa > maxReachableGa)
                maxReachableGa = resGa;
            if (resPe > maxReachablePe)
                maxReachablePe = resPe;

            if (resGa <= currentGathering && resPe <= currentPerception)
                return;

            var gaSatisfied = requiredGathering <= 0 || currentGathering <= 0 || resGa >= requiredGathering;
            var peSatisfied = requiredPerception <= 0 || currentPerception <= 0 || resPe >= requiredPerception;
            if (!gaSatisfied || !peSatisfied)
                return;

            var excess = Math.Max(0, resGa - Math.Max(requiredGathering, baseGathering)) +
                         Math.Max(0, resPe - Math.Max(requiredPerception, basePerception));
            if (excess < bestSufficientExcess)
            {
                bestSufficientExcess = excess;
                bestSufficientRawID  = isHQ ? entry.ItemID + 1_000_000u : entry.ItemID;
            }
        }

        for (var i = 0; i < FishingFoods.Count; i++)
        {
            var entry = FishingFoods[i];
            Consider(entry, isHQ: false);
            if (entry.CanBeHQ)
                Consider(entry, isHQ: true);
        }

        bestReachableGathering  = maxReachableGa;
        bestReachablePerception = maxReachablePe;
        return bestSufficientRawID;
    }

    private static int ComputeFoodStatGain(FoodStatBonus bonus, bool isHQ, int stat, bool alreadyIncluded)
    {
        var val = isHQ ? bonus.ValueHQ : bonus.ValueNQ;
        var max = isHQ ? bonus.MaxHQ : bonus.MaxNQ;
        if (val <= 0)
            return 0;

        if (!bonus.IsRelative)
            return val;

        if (alreadyIncluded)
        {
            var estBase = (int)MathF.Round(stat / (1f + val / 100f));
            var estGain = (int)MathF.Floor(estBase * (val / 100f));
            return Math.Clamp(estGain, 0, Math.Max(0, (int)max));
        }

        var pctGain = (int)MathF.Floor(stat * (val / 100f));
        return max > 0 ? Math.Min(pctGain, max) : pctGain;
    }

    private static bool TryEatFoodItem(uint rawItemID)
    {
        if (rawItemID == 0)
            return false;

        var mgr = ActionManager.Instance();
        if (mgr == null || mgr->AnimationLock > 0f)
            return false;

        if (mgr->GetActionStatus(ActionType.Item, rawItemID) == 0 &&
            mgr->UseAction(ActionType.Item, rawItemID, extraParam: 65535))
            return true;

        var ctx = AgentInventoryContext.Instance();
        if (ctx != null)
        {
            ctx->UseItem(rawItemID);
            return true;
        }

        return false;
    }
}
