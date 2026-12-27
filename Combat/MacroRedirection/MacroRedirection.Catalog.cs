using System.Collections.Frozen;
using Dalamud.Game.ClientState.Keys;
using Newtonsoft.Json;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaClassJob = Lumina.Excel.Sheets.ClassJob;
using LuminaClassJobCategory = Lumina.Excel.Sheets.ClassJobCategory;

namespace OmniToolbox.TreePublic;

public sealed partial class MacroRedirection
{
    private readonly List<uint>                      catalogJobs = [];
    private readonly List<LuminaAction>              roleActionsPVE = [];
    private readonly List<LuminaAction>              roleActionsPVP = [];
    private readonly Dictionary<uint, List<LuminaAction>> jobActionsPVE = [];
    private readonly Dictionary<uint, List<LuminaAction>> jobActionsPVP = [];
    private bool                                     catalogLoaded;

    private void EnsureCatalogLoaded()
    {
        if (catalogLoaded)
        {
            return;
        }

        catalogLoaded = true;
        var actionSheet = LuminaGetter.Get<LuminaAction>();
        var jobSheet = LuminaGetter.Get<LuminaClassJob>();

        foreach (var action in actionSheet)
        {
            if (action.Icon != OBSOLETE_ACTION_ICON_ID && action.IsRoleAction &&
                action.ClassJobLevel != 0 && !action.IsPvP && HasOptionalTargeting(action))
            {
                roleActionsPVE.Add(action);
            }
        }

        var seenRolePVP = new HashSet<uint>();
        foreach (var action in actionSheet)
        {
            if (action.Icon != OBSOLETE_ACTION_ICON_ID &&
                (PVPRoleActionWhitelist.Contains(action.RowId) || (action.IsPvP && action.IsRoleAction)) &&
                HasOptionalTargeting(action) && seenRolePVP.Add(action.RowId))
            {
                roleActionsPVP.Add(action);
            }
        }

        var jobOrder = new Dictionary<uint, int>(JobDisplayOrder.Length);
        for (var index = 0; index < JobDisplayOrder.Length; index++)
        {
            jobOrder[JobDisplayOrder[index]] = index;
        }

        foreach (var job in jobSheet)
        {
            if (job.Role > 0 && job.ItemSoulCrystal.RowId > 0)
            {
                catalogJobs.Add(job.RowId);
            }
        }

        catalogJobs.Sort((left, right) =>
        {
            var leftIndex = jobOrder.TryGetValue(left, out var li) ? li : 999 + (int)left;
            var rightIndex = jobOrder.TryGetValue(right, out var ri) ? ri : 999 + (int)right;
            return leftIndex.CompareTo(rightIndex);
        });

        foreach (var jobID in catalogJobs)
        {
            var pveList = new List<LuminaAction>();
            var pvpList = new List<LuminaAction>();

            foreach (var action in actionSheet)
            {
                if (action.Icon == OBSOLETE_ACTION_ICON_ID || !HasOptionalTargeting(action))
                {
                    continue;
                }

                if (!action.IsPvP)
                {
                    // Action.ClassJob 为有符号 Int8，已移除技能常为 -1（RowId != 0 但 IsValid 为 false）。
                    if (action.ClassJob.IsValid && action.ClassJob.RowId != 0 &&
                        action.IsPlayerAction && !action.IsRoleAction &&
                        LuminaClassJobCategory.IsClassJobInCategory(jobID, action.ClassJobCategory.RowId))
                    {
                        pveList.Add(action);
                    }
                }
                else if (action.ClassJob.IsValid && action.ClassJob.RowId == jobID && !action.IsRoleAction)
                {
                    pvpList.Add(action);
                }
            }

            if (jobID == JOB_ID_AST)
            {
                AppendMissingActions(pveList, AstrologianExtraActions);
            }
            else if (jobID == JOB_ID_SMN)
            {
                AppendMissingActions(pveList, SummonerExtraActions);
            }
            else if (jobID == JOB_ID_BST)
            {
                AppendMissingActions(pveList, BeastmasterExtraActions);
            }

            if (PVPJobActionWhitelist.TryGetValue(jobID, out var whitelist))
            {
                AppendMissingActions(pvpList, whitelist);
            }

            jobActionsPVE[jobID] = pveList;
            jobActionsPVP[jobID] = pvpList;
        }
    }

    private void ClearCatalog()
    {
        catalogLoaded = false;
        catalogJobs.Clear();
        roleActionsPVE.Clear();
        roleActionsPVP.Clear();
        jobActionsPVE.Clear();
        jobActionsPVP.Clear();
    }

    private IReadOnlyList<LuminaAction> GetActionsForSelection
    (
        bool isRoleActions,
        uint jobID,
        bool isPVP
    )
    {
        EnsureCatalogLoaded();
        if (isRoleActions)
        {
            return isPVP ? roleActionsPVP : roleActionsPVE;
        }

        var map = isPVP ? jobActionsPVP : jobActionsPVE;
        return map.TryGetValue(jobID, out var actions) ? actions : [];
    }

    private static void AppendMissingActions
    (
        List<LuminaAction> target,
        IEnumerable<uint>  actionIDs
    )
    {
        foreach (var id in actionIDs)
        {
            if (target.All(action => action.RowId != id) && LuminaGetter.TryGetRow<LuminaAction>(id, out var action))
            {
                target.Add(action);
            }
        }
    }

    private static bool HasOptionalTargeting(LuminaAction action) =>
        action.CanTargetAlly || action.CanTargetHostile || action.CanTargetParty || action.TargetArea;

    private int ApplyPresetEntries(IReadOnlyList<PresetDefinition> presets)
    {
        var count = 0;
        foreach (var preset in presets)
        {
            UpsertRedirection(preset.ActionID, preset.JobID, preset.Modifier, preset.IsPVP, [.. preset.Targets]);
            count++;
        }

        selectedModifiers.Clear();
        saveConfig();
        return count;
    }

    private int ImportFromJSON(string json)
    {
        var items = ParsePresetItems(json);
        var count = 0;
        foreach (var item in items)
        {
            if (item is null)
            {
                continue;
            }

            var actionID = item.BaseID != 0 ? item.BaseID : item.ActionID;
            var jobID = item.JobIdx != 0 ? item.JobIdx : item.JobID;
            var targets = ExtractTargets(item);
            if (actionID == 0 || targets.Count == 0)
            {
                continue;
            }

            UpsertRedirection(actionID, jobID, item.Modifier, item.IsPvP, targets);
            count++;
        }

        selectedModifiers.Clear();
        saveConfig();
        return count;
    }

    private void UpsertRedirection
    (
        uint                    actionID,
        uint                    jobID,
        VirtualKey              modifier,
        bool                    isPVP,
        List<RedirectionTarget> targets
    )
    {
        if (targets.Count > MAX_REDIRECTS)
        {
            targets.RemoveRange(MAX_REDIRECTS, targets.Count - MAX_REDIRECTS);
        }

        var existing = config.Redirections.FirstOrDefault(entry =>
            entry.ActionID == actionID &&
            entry.JobID == jobID &&
            entry.Modifier == modifier &&
            entry.IsPVP == isPVP);
        if (existing is null)
        {
            config.Redirections.Add(new RedirectionEntry
            {
                ActionID       = actionID,
                JobID          = jobID,
                Modifier       = modifier,
                IsPVP          = isPVP,
                TargetPriority = targets
            });
        }
        else
        {
            existing.TargetPriority = targets;
        }
    }

    private string ExportToJSON()
    {
        var list = config.Redirections
            .OrderBy(entry => entry.JobID)
            .ThenBy(entry => entry.ActionID)
            .ThenBy(entry => (int)entry.Modifier)
            .Select(entry => new ExternalPresetItem
            {
                BaseID   = entry.ActionID,
                JobIdx   = entry.JobID,
                Modifier = entry.Modifier,
                IsPvP    = entry.IsPVP,
                Stack    = entry.TargetPriority.Select(target => new ExternalPresetTarget
                {
                    Item1 = ToExternalTargetName(target),
                    Item2 = 0
                }).ToList()
            })
            .ToList();

        return JsonConvert.SerializeObject(list, Formatting.None);
    }

    private static List<ExternalPresetItem> ParsePresetItems(string json)
    {
        var normalized = json.Trim().TrimStart('\uFEFF');
        try
        {
            return JsonConvert.DeserializeObject<List<ExternalPresetItem>>(normalized) ?? [];
        }
        catch (JsonSerializationException)
        {
            return JsonConvert.DeserializeObject<ExternalPresetCollection>(normalized)?.Redirections ?? [];
        }
    }

    private static List<RedirectionTarget> ExtractTargets(ExternalPresetItem item)
    {
        var rawTargets = item.TargetPriority is { Count: > 0 }
            ? item.TargetPriority
            : item.Stack?.Select(static entry => entry?.Item1) ?? [];

        var result = new List<RedirectionTarget>();
        foreach (var raw in rawTargets)
        {
            if (TryParseTargetName(raw, out var target) && !result.Contains(target))
            {
                result.Add(target);
            }
        }

        return result;
    }

    private static string ToExternalTargetName(RedirectionTarget target) => target switch
    {
        RedirectionTarget.UIMouseover => "UI Mouseover",
        RedirectionTarget.FieldMouseover => "Field Mouseover",
        RedirectionTarget.Crosshair => "Crosshair",
        RedirectionTarget.MouseLocation => "Mouse Location",
        RedirectionTarget.Target => "Target",
        RedirectionTarget.FocusTarget => "Focus Target",
        RedirectionTarget.TargetOfTarget => "Target of Target",
        RedirectionTarget.Self => "Self",
        RedirectionTarget.Party2 => "<2>",
        RedirectionTarget.Party3 => "<3>",
        RedirectionTarget.Party4 => "<4>",
        RedirectionTarget.Party5 => "<5>",
        RedirectionTarget.Party6 => "<6>",
        RedirectionTarget.Party7 => "<7>",
        RedirectionTarget.Party8 => "<8>",
        _ => string.Empty
    };

    private static bool TryParseTargetName
    (
        string?               name,
        out RedirectionTarget target
    )
    {
        switch (name?.Trim())
        {
            case "UI Mouseover":
                target = RedirectionTarget.UIMouseover;
                return true;
            case "Field Mouseover":
            case "Model Mouseover":
                target = RedirectionTarget.FieldMouseover;
                return true;
            case "Crosshair":
                target = RedirectionTarget.Crosshair;
                return true;
            case "Mouse Location":
            case "Cursor":
                target = RedirectionTarget.MouseLocation;
                return true;
            case "Target":
                target = RedirectionTarget.Target;
                return true;
            case "Focus Target":
            case "Focus":
                target = RedirectionTarget.FocusTarget;
                return true;
            case "Target of Target":
                target = RedirectionTarget.TargetOfTarget;
                return true;
            case "Self":
                target = RedirectionTarget.Self;
                return true;
            case "<2>":
                target = RedirectionTarget.Party2;
                return true;
            case "<3>":
                target = RedirectionTarget.Party3;
                return true;
            case "<4>":
                target = RedirectionTarget.Party4;
                return true;
            case "<5>":
                target = RedirectionTarget.Party5;
                return true;
            case "<6>":
                target = RedirectionTarget.Party6;
                return true;
            case "<7>":
                target = RedirectionTarget.Party7;
                return true;
            case "<8>":
                target = RedirectionTarget.Party8;
                return true;
            default:
                target = default;
                return false;
        }
    }

    private sealed record PresetDefinition(
        uint                ActionID,
        uint                JobID,
        VirtualKey          Modifier,
        bool                IsPVP,
        RedirectionTarget[] Targets);

    // 外部剪贴板 JSON 兼容原 Macro Redirection 与 MOAction 字段名。
    private sealed class ExternalPresetItem
    {
        [JsonProperty("BaseId")]
        public uint BaseID { get; set; }
        [JsonProperty("ActionId")]
        public uint ActionID { get; set; }
        public List<ExternalPresetTarget>? Stack { get; set; }
        public List<string>? TargetPriority { get; set; }
        public VirtualKey Modifier { get; set; }
        public uint JobIdx { get; set; }
        [JsonProperty("JobId")]
        public uint JobID { get; set; }
        public bool IsPvP { get; set; }
    }

    private sealed class ExternalPresetTarget
    {
        public string? Item1 { get; set; }
        public uint Item2 { get; set; }
    }

    private sealed class ExternalPresetCollection
    {
        public List<ExternalPresetItem>? Redirections { get; set; }
    }

    #region 预置数据

    private static readonly uint[][] JobRoleGroups =
    [
        [19, 21, 32, 37],
        [24, 28, 33, 40],
        [20, 22, 30, 34, 39, 41],
        [23, 31, 38],
        [25, 27, 35, 42],
        [36, 43]
    ];

    private static readonly uint[] JobDisplayOrder =
    [
        19, 21, 32, 37,
        24, 28, 33, 40,
        20, 22, 30, 34, 39, 41,
        23, 31, 38,
        25, 27, 35, 42,
        36, 43
    ];

    private static readonly uint[] AstrologianExtraActions = [37023, 37024, 37025, 37026, 37027, 37028];
    private static readonly uint[] SummonerExtraActions = [16514, 16515, 25830];
    private static readonly uint[] BeastmasterExtraActions = [44898, 44900, 44902, 44903, 44930, 44931, 44932, 44933, 47092];

    private static readonly FrozenSet<uint> PVPRoleActionWhitelist = FrozenSet.ToFrozenSet<uint>(
    [
        43245, 43255, 43257, 43248, 43250, 43251, 43252, 43291, 43254
    ]);

    private static readonly FrozenDictionary<uint, uint[]> PVPJobActionWhitelist = new Dictionary<uint, uint[]>
    {
        [19] = [29058, 29059, 29060, 29061, 29062, 29065, 29066, 41428, 41429, 41430, 41431, 42194, 29071, 29072, 29073],
        [21] = [29074, 29075, 29076, 29084, 29079, 29081, 29083, 29078, 41432, 29077],
        [32] = [29085, 29086, 29087, 29091, 29092, 29093, 29097, 41434, 41435, 41436, 41437],
        [37] = [29098, 29099, 29100, 29101, 29102, 29123, 29128, 41443, 29103, 29104, 29107, 29108, 29109, 29110],
        [24] = [29223, 29224, 29226, 29227, 29228, 29229, 29230, 41499],
        [28] = [29231, 29232, 29233, 29234, 29716, 29237, 41500],
        [33] = [29242, 29243, 29244, 29245, 29255, 41506, 41508],
        [40] = [29256, 29259, 29260, 29261, 29262, 29264, 29266, 29257, 41658, 29263],
        [20] = [29475, 29476, 29477, 41444, 41445, 41446, 29478, 41448, 41509, 29484, 29485],
        [22] = [29490, 29491, 29493, 29494, 29495, 29492, 29486, 29487, 29488, 41449, 29489, 41450],
        [30] = [29500, 29501, 29502, 29505, 41451, 29513, 29515, 41452, 29503, 29510, 29707, 29506, 29504],
        [34] = [29523, 29524, 29525, 29530, 29532, 29535, 29537, 29531, 41577, 41454, 41455],
        [39] = [29538, 29539, 29540, 29545, 29546, 29547, 29549, 29550, 29553, 41456, 29543, 29544, 29548, 29554, 41458],
        [41] = [39157, 39159, 39161, 39158, 39160, 39163, 39166, 39168, 39183, 39184, 39190, 39169, 39170, 39171, 39172, 39167, 39173, 39174, 39175, 39176, 39177, 39178, 39179, 39180, 39181, 39182, 39186],
        [23] = [29391, 29393, 41464, 29395, 29399, 29400, 29401, 29392, 29394, 41467],
        [31] = [29402, 29404, 29405, 41469, 29409, 29412, 29415, 41468, 29406, 29407, 29408],
        [38] = [29416, 29417, 29421, 29428, 29430, 29431, 29418, 29419, 29420, 41472, 29401],
        [25] = [29649, 29653, 29657, 29663, 29658, 41510, 29660, 29662, 30896, 29650, 41473, 29651, 30897, 29654, 41474, 29655, 41480, 41481],
        [27] = [29664, 29671, 29669, 29667, 41483, 29670, 29673, 29678, 41482, 29665, 29666, 29668, 41484, 41485, 29675, 29676, 29681],
        [42] = [39191, 39198, 39782, 39215, 39210, 39192, 39193, 39194, 39195, 39196, 39199, 39206, 39207, 39208, 39783, 39216],
        [35] = [41486, 41488, 41492, 29699, 29700, 41496, 41498, 41487, 41489, 41490, 41491, 41495, 41493]
    }.ToFrozenDictionary();

    private static readonly PresetDefinition[] MovementPresets =
    [
        new(16461, 19, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(25762, 20, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(7386, 21, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(36951, 22, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(155, 25, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(2262, 30, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(36926, 32, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(7492, 34, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(7506, 35, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(36934, 37, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(24295, 40, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(34646, 41, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover])
    ];

    private static readonly PresetDefinition[] HealerPresets =
    [
        new(16532, 24, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover]),
        new(25859, 24, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover]),
        new(25859, 24, VirtualKey.SHIFT, false, [RedirectionTarget.UIMouseover]),
        new(16540, 28, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover]),
        new(25865, 28, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover]),
        new(16554, 33, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover]),
        new(25871, 33, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover]),
        new(25872, 33, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover]),
        new(24285, 40, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover]),
        new(24307, 40, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover]),
        new(24312, 40, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover]),
        new(24316, 40, VirtualKey.NO_KEY, false, [RedirectionTarget.FieldMouseover, RedirectionTarget.UIMouseover])
    ];

    private static readonly RedirectionTarget[] AllTargets = Enum.GetValues<RedirectionTarget>();

    #endregion

    #region 常量

    private const uint JOB_ID_AST = 33;
    private const uint JOB_ID_SMN = 27;
    private const uint JOB_ID_BST = 43;
    private const ushort OBSOLETE_ACTION_ICON_ID = 784;

    #endregion
}
