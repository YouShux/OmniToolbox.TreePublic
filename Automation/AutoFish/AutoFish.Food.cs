using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class AutoFish
{
    private const uint BASE_PARAM_GATHERING = 72;
    private const uint ITEM_UI_CAT_MEAL     = 46;

    private readonly record struct GatheringFoodEntry
    (
        uint   ItemID,
        bool   CanBeHQ,
        bool   IsRelative,
        sbyte  ValueNQ,
        short  MaxNQ,
        sbyte  ValueHQ,
        short  MaxHQ
    );

    private static readonly List<GatheringFoodEntry>                            GatheringFoods        = [];
    private static readonly Dictionary<uint, (GatheringFoodEntry Entry, bool HQ)> GatheringFoodByParam = [];
    private static bool gatheringFoodIndexBuilt;

    private static void EnsureGatheringFoodIndex()
    {
        if (gatheringFoodIndexBuilt)
            return;

        gatheringFoodIndexBuilt = true;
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

            for (var i = 0; i < food.Params.Count; i++)
            {
                var p = food.Params[i];
                if (p.BaseParam.RowId != BASE_PARAM_GATHERING)
                    continue;
                if (p.Value <= 0 && p.ValueHQ <= 0)
                    continue;

                var entry = new GatheringFoodEntry(
                    item.RowId,
                    item.CanBeHq,
                    p.IsRelative,
                    p.Value,
                    p.Max,
                    p.ValueHQ,
                    p.MaxHQ);
                GatheringFoods.Add(entry);

                var nqParam = (uint)action.Data[1];
                GatheringFoodByParam.TryAdd(nqParam, (entry, false));
                if (item.CanBeHq && action.DataHQ.Count >= 2)
                {
                    var hqParam = (uint)action.DataHQ[1] + 10_000u;
                    GatheringFoodByParam.TryAdd(hqParam, (entry, true));
                }

                break;
            }
        }
    }

    public bool CanMeetFishGathering(int minGathering, out int currentGathering)
    {
        currentGathering = 0;
        if (minGathering <= 0 ||
            !DalamudServices.ClientState.IsLoggedIn ||
            !DalamudServices.PlayerState.IsLoaded ||
            DalamudServices.PlayerState.ClassJob.RowId != 18)
            return true;

        currentGathering = ReadCurrentGathering();
        if (currentGathering <= 0 || currentGathering >= minGathering)
            return true;

        if (!config.AutoEatFood || DalamudServices.ObjectTable.LocalPlayer is not { } player)
            return false;

        _ = HasActiveGatheringFood(player, out var activeBonus);
        return FindBestOwnedGatheringFood(currentGathering, minGathering, activeBonus) != 0;
    }

    private static int ReadCurrentGathering()
    {
        var ps = PlayerState.Instance();
        return ps != null && ps->IsLoaded ? ps->Attributes[(int)BASE_PARAM_GATHERING] : 0;
    }

    private static bool HasActiveGatheringFood(IPlayerCharacter player, out int activeGatheringBonus)
    {
        activeGatheringBonus = 0;
        EnsureGatheringFoodIndex();
        var currentGathering = ReadCurrentGathering();

        foreach (var status in player.StatusList)
        {
            if (status.StatusID != AutoFishSolver.STATUS_WELL_FED)
                continue;

            if (GatheringFoodByParam.TryGetValue(status.Param, out var match))
            {
                activeGatheringBonus = ComputeFoodGatheringGain(match.Entry, match.HQ, currentGathering, alreadyIncluded: true);
                return true;
            }
        }

        return false;
    }

    private static uint FindBestOwnedGatheringFood(int currentGathering, int requiredGathering, int activeFoodBonus)
    {
        if (requiredGathering <= 0 || currentGathering <= 0 || currentGathering >= requiredGathering)
            return 0;

        var inv = InventoryManager.Instance();
        if (inv == null)
            return 0;

        EnsureGatheringFoodIndex();
        var baseGathering = Math.Max(0, currentGathering - Math.Max(0, activeFoodBonus));

        uint bestSufficientRawID = 0;
        var bestSufficientGain = int.MaxValue;
        uint bestFallbackRawID = 0;
        var bestFallbackGain = 0;

        void Consider(GatheringFoodEntry entry, bool isHQ)
        {
            if (inv->GetInventoryItemCount(entry.ItemID, isHq: isHQ) <= 0)
                return;

            var gain = ComputeFoodGatheringGain(entry, isHQ, baseGathering, alreadyIncluded: false);
            var resulting = baseGathering + gain;
            if (resulting <= currentGathering)
                return;

            var rawID = isHQ ? entry.ItemID + 1_000_000u : entry.ItemID;
            if (resulting >= requiredGathering)
            {
                if (gain < bestSufficientGain)
                {
                    bestSufficientGain  = gain;
                    bestSufficientRawID = rawID;
                }
            }
            else if (gain > bestFallbackGain)
            {
                bestFallbackGain  = gain;
                bestFallbackRawID = rawID;
            }
        }

        for (var i = 0; i < GatheringFoods.Count; i++)
        {
            var entry = GatheringFoods[i];
            Consider(entry, isHQ: false);
            if (entry.CanBeHQ)
                Consider(entry, isHQ: true);
        }

        return bestSufficientRawID != 0 ? bestSufficientRawID : bestFallbackRawID;
    }

    private static int ComputeFoodGatheringGain(GatheringFoodEntry entry, bool isHQ, int stat, bool alreadyIncluded)
    {
        var val = isHQ ? entry.ValueHQ : entry.ValueNQ;
        var max = isHQ ? entry.MaxHQ : entry.MaxNQ;
        if (val <= 0)
            return 0;

        if (!entry.IsRelative)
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
