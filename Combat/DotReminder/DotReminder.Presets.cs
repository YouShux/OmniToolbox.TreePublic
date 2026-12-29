using FFXIVClientStructs.FFXIV.Client.Game;
using OmenTools.Interop.Game.Lumina;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace OmniToolbox.TreePublic;

public sealed partial class DotReminder
{
    internal enum PresetBehavior : byte
    {
        Standard,
        Eukrasia,
        BardIronJaws,
        DragoonCombo
    }

    internal sealed class PresetDefinition
    (
        string         id,
        uint           displayJobID,
        uint[]         classJobIDs,
        byte           unlockLevel,
        uint[]         statusIDs,
        uint[]         actionIDs,
        float          referenceDurationSeconds,
        PresetBehavior behavior = PresetBehavior.Standard,
        uint           refreshActionID = 0,
        byte           refreshUnlockLevel = 0,
        float          defaultLeadBonusSeconds = 0f
    )
    {
        public string         ID                       { get; } = id;
        public uint           DisplayJobID             { get; } = displayJobID;
        public uint[]         ClassJobIDs              { get; } = classJobIDs;
        public byte           UnlockLevel              { get; } = unlockLevel;
        public uint[]         StatusIDs                { get; } = statusIDs;
        public uint[]         ActionIDs                { get; } = actionIDs;
        public float          ReferenceDurationSeconds { get; } = referenceDurationSeconds;
        public PresetBehavior Behavior                 { get; } = behavior;
        public uint           RefreshActionID          { get; } = refreshActionID;
        public byte           RefreshUnlockLevel       { get; } = refreshUnlockLevel;
        public float          DefaultLeadBonusSeconds  { get; } = defaultLeadBonusSeconds;

        public uint DisplayStatusID => StatusIDs[^1];

        public uint DisplayActionID => Behavior == PresetBehavior.Eukrasia ? ACTION_EUKRASIAN_DOSIS_III : ActionIDs[^1];

        public float DefaultThresholdSeconds =>
            Math.Clamp(DEFAULT_THRESHOLD_SECONDS + DefaultLeadBonusSeconds, MIN_THRESHOLD_SECONDS, MAX_THRESHOLD_SECONDS);

        public bool MatchesJob(uint classJobID)
        {
            for (var index = 0; index < ClassJobIDs.Length; index++)
            {
                if (ClassJobIDs[index] == classJobID)
                {
                    return true;
                }
            }

            return false;
        }

        public bool MatchesStatus(uint statusID)
        {
            for (var index = 0; index < StatusIDs.Length; index++)
            {
                if (StatusIDs[index] == statusID)
                {
                    return true;
                }
            }

            return false;
        }

        public float ResolveThreshold(Settings settings) =>
            settings.GetPresetThresholdOverride(ID) ?? DefaultThresholdSeconds;
    }

    internal enum RuleAlertKind : byte
    {
        None,
        ActiveHealthy,
        Expiring,
        Expired,
        Missing,
        Refreshed
    }

    internal static RuleAlertKind EvaluateDotState
    (
        bool  hasActiveStatus,
        float remainingSeconds,
        float thresholdSeconds,
        bool  wasPreviouslyApplied,
        bool  keepAfterExpire,
        bool  remindWhenMissing
    )
    {
        if (hasActiveStatus && float.IsFinite(remainingSeconds) && remainingSeconds > 0f)
        {
            return remainingSeconds <= thresholdSeconds
                ? RuleAlertKind.Expiring
                : RuleAlertKind.ActiveHealthy;
        }

        if (wasPreviouslyApplied && keepAfterExpire)
        {
            return RuleAlertKind.Expired;
        }

        return remindWhenMissing
            ? RuleAlertKind.Missing
            : RuleAlertKind.None;
    }

    internal static unsafe uint ResolveDisplayActionID
    (
        ActionManager*     actionManager,
        ReadOnlySpan<uint> candidateActionIDs,
        byte               playerLevel
    )
    {
        uint bestID = 0;
        var bestLevel = -1;
        for (var index = 0; index < candidateActionIDs.Length; index++)
        {
            var candidate = candidateActionIDs[index];
            var resolved = actionManager != null ? actionManager->GetAdjustedActionId(candidate) : candidate;
            if (resolved == 0)
            {
                resolved = candidate;
            }

            if (LuminaGetter.TryGetRow<LuminaAction>(resolved, out var row))
            {
                if (row.ClassJobLevel <= playerLevel && row.ClassJobLevel >= bestLevel)
                {
                    bestID    = resolved;
                    bestLevel = row.ClassJobLevel;
                }
            }
            else if (bestID == 0)
            {
                bestID = resolved;
            }
        }

        return bestID != 0 ? bestID : candidateActionIDs[^1];
    }

    // 7.x PvE 续毒预设，全部职业/状态/技能 ID 与基础持续秒数均按当前国服客户端 EXD 核对。
    internal static readonly PresetDefinition[] BuiltinPresets =
    [
        new("WHM.Aero", 24, [6, 24], 4, [143, 144, 1871], [121, 132, 16532], 30f),
        new("SCH.Bio", 28, [28], 2, [179, 189, 1895], [17864, 17865, 16540], 30f),
        new("AST.Combust", 33, [33], 4, [838, 843, 1881], [3599, 3608, 16554], 30f),
        new("SGE.EukrasianDosis", 40, [40], 30, [2614, 2615, 2616, 3897], [24290, 24293, 24308, 24314, 37032], 30f, PresetBehavior.Eukrasia),
        new("BRD.Venom", 23, [5, 23], 6, [124, 1200], [100, 7406], 45f, PresetBehavior.BardIronJaws, 3560, 56),
        new("BRD.Wind", 23, [5, 23], 30, [129, 1201], [113, 7407], 45f, PresetBehavior.BardIronJaws, 3560, 56),
        new("DRG.Chaos", 22, [4, 22], 50, [118, 2719], [88, 25772], 24f, PresetBehavior.DragoonCombo, defaultLeadBonusSeconds: 5.0f),
        new("SAM.Higanbana", 34, [34], 30, [1228], [7489, 7867], 60f),
        new("BLM.Thunder", 25, [7, 25], 6, [161, 162, 163, 1210, 3871, 3872], [144, 7447, 153, 7420, 36986, 36987], 30f),
        new("RPR.DeathsDesign", 39, [39], 10, [2586], [24378, 24379], 30f),
        new("BLU.Bleeding", 36, [36], 1, [1714], [11386, 23290], 30f),
        new("BLU.BreathOfMagic", 36, [36], 1, [3712], [34567], 60f)
    ];

    #region 常量

    internal const uint STATUS_EUKRASIA            = 2606;
    internal const uint ACTION_EUKRASIA            = 24290;
    internal const uint ACTION_EUKRASIAN_DOSIS     = 24293;
    internal const uint ACTION_EUKRASIAN_DOSIS_II  = 24308;
    internal const uint ACTION_EUKRASIAN_DOSIS_III = 24314;
    internal const uint ACTION_EUKRASIAN_DYSKRASIA = 37032;

    internal static readonly uint[] DragoonComboStarters  = [75, 16479];
    internal static readonly uint[] DragoonComboMiddle    = [87, 36955];
    internal static readonly uint[] DragoonComboFinishers = [88, 25772];
    internal static readonly uint[] EukrasiaFollowUpIDs   = [ACTION_EUKRASIAN_DOSIS, ACTION_EUKRASIAN_DOSIS_II, ACTION_EUKRASIAN_DOSIS_III, ACTION_EUKRASIAN_DYSKRASIA];

    #endregion
}
