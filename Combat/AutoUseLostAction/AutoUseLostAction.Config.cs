namespace OmniToolbox.TreePublic;

public sealed partial class AutoUseLostAction
{
    public override bool ResetSettings()
    {
        var changed = false;
        if (!config.AutoReplenishFromHolster)
        {
            config.AutoReplenishFromHolster = true;
            changed = true;
        }

        foreach (var def in Catalog)
        {
            if (!config.Skills.TryGetValue(def.ActionID, out var entry))
            {
                config.Skills[def.ActionID] = new SkillSetting
                {
                    Enabled = def.DefaultEnabled,
                    Threshold = def.DefaultThreshold
                };
                changed = true;
                continue;
            }

            if (entry.Enabled != def.DefaultEnabled)
            {
                entry.Enabled = def.DefaultEnabled;
                changed = true;
            }

            if (entry.Threshold != def.DefaultThreshold)
            {
                entry.Threshold = def.DefaultThreshold;
                changed = true;
            }
        }

        return changed;
    }

    internal static void NormalizeConfig(Settings settings)
    {
        settings.Skills ??= [];
        foreach (var def in Catalog)
        {
            if (!settings.Skills.TryGetValue(def.ActionID, out var entry) || entry is null)
            {
                settings.Skills[def.ActionID] = new SkillSetting
                {
                    Enabled = def.DefaultEnabled,
                    Threshold = def.DefaultThreshold
                };
                continue;
            }

            if (def.ThresholdKind != ThresholdKind.None)
            {
                entry.Threshold = Math.Clamp(entry.Threshold, def.MinValue, def.MaxValue);
            }
        }
    }

    internal static SkillSetting GetOrCreateSkillSetting
    (
        Settings      settings,
        LostActionDef def
    )
    {
        if (!settings.Skills.TryGetValue(def.ActionID, out var entry) || entry is null)
        {
            entry = new SkillSetting
            {
                Enabled = def.DefaultEnabled,
                Threshold = def.DefaultThreshold
            };
            settings.Skills[def.ActionID] = entry;
        }

        return entry;
    }

    public sealed class Settings
    {
        public bool AutoReplenishFromHolster { get; set; } = true;

        public Dictionary<uint, SkillSetting> Skills { get; set; } = [];
    }

    public sealed class SkillSetting
    {
        public bool Enabled { get; set; } = true;

        public int Threshold { get; set; }
    }

    internal enum LostActionCategory : byte
    {
        Offensive = 1,
        Defensive = 2,
        Restorative = 3,
        Beneficial = 4,
        Tactical = 5,
        Detrimental = 6
    }

    internal enum ThresholdKind : byte
    {
        None = 0,
        Percent = 1,
        Seconds = 2,
        Count = 3
    }

    internal enum SkillBehavior : byte
    {
        EmergencyDefense,
        TargetHeal,
        FullCure,
        Raise,
        SacrificeRaise,
        SelfBuffAnytime,
        PartyBuffAnytime,
        SelfCombatBuff,
        BannerBuff,
        BannerMeditation,
        FocusStack,
        ProvokeBuff,
        AversionBuff,
        AversionAoe,
        HostileDot,
        HostileDebuff,
        SeraphStrike,
        HostileCooldown,
        HostileLowHp,
        Dispel,
        MovementBuff,
        Stealth,
        Perception
    }

    internal sealed record LostActionDef
    (
        byte               MycRowID,
        uint               ActionID,
        LostActionCategory Category,
        SkillBehavior      Behavior,
        int                Priority,
        bool               HasLimitedUses,
        bool               RequiresStationary,
        bool               DefaultEnabled,
        ThresholdKind      ThresholdKind,
        int                DefaultThreshold,
        int                MinValue,
        int                MaxValue,
        string             HelpKey,
        uint               PrimaryStatusID = 0,
        uint               SecondaryStatusID = 0,
        uint               EnemyRequiredStatusID = 0
    );

    internal static readonly LostActionDef[] Catalog =
    [
        // 进攻系技能 (Category 1)
        new(14, 20714, LostActionCategory.Offensive, SkillBehavior.FocusStack, 45, true, false, true,
            ThresholdKind.Count, 1, 1, 16, "Help.Focus", STATUS_BOOST),
        new(15, 20715, LostActionCategory.Offensive, SkillBehavior.SelfCombatBuff, 40, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.SelfCombatBuff", STATUS_LOST_FONT_OF_MAGIC),
        new(17, 20717, LostActionCategory.Offensive, SkillBehavior.SelfCombatBuff, 40, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.SelfCombatBuff", STATUS_LOST_FONT_OF_POWER),
        new(18, 20718, LostActionCategory.Offensive, SkillBehavior.HostileCooldown, 55, true, false, true,
            ThresholdKind.Percent, 0, 0, 50, "Help.HostileCooldown"),
        new(19, 20719, LostActionCategory.Offensive, SkillBehavior.HostileLowHp, 52, true, true, true,
            ThresholdKind.Percent, 100, 1, 100, "Help.HostileLowHp"),
        new(20, 20720, LostActionCategory.Offensive, SkillBehavior.BannerBuff, 42, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.BannerBuff", STATUS_BANNER_NOBLE_ENDS),
        new(21, 20721, LostActionCategory.Offensive, SkillBehavior.BannerBuff, 42, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.BannerBuff", STATUS_BANNER_HONORED_SACRIFICE),
        new(25, 20725, LostActionCategory.Offensive, SkillBehavior.BannerBuff, 42, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.BannerBuff", STATUS_BANNER_HONED_ACUITY, STATUS_BANNER_GODSPEED),
        new(32, 20732, LostActionCategory.Offensive, SkillBehavior.HostileCooldown, 58, true, false, false,
            ThresholdKind.Percent, 10, 0, 50, "Help.FairTrade"),
        new(79, 22352, LostActionCategory.Offensive, SkillBehavior.HostileDot, 48, false, false, true,
            ThresholdKind.Percent, 5, 0, 50, "Help.HostileDot", STATUS_LOST_FLARE_STAR),
        new(90, 23913, LostActionCategory.Offensive, SkillBehavior.SelfCombatBuff, 40, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.SelfCombatBuff", STATUS_LOST_CHAINSPELL),
        new(91, 23914, LostActionCategory.Offensive, SkillBehavior.HostileCooldown, 55, true, false, true,
            ThresholdKind.Percent, 0, 0, 50, "Help.HostileCooldown"),

        // 防守系技能 (Category 2)
        new(3, 20703, LostActionCategory.Defensive, SkillBehavior.EmergencyDefense, 5, true, false, true,
            ThresholdKind.Percent, 50, 1, 99, "Help.EmergencyDefense", STATUS_LOST_MANAWALL),
        new(22, 20722, LostActionCategory.Defensive, SkillBehavior.BannerBuff, 42, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.BannerBuff", STATUS_BANNER_TIRELESS_CONVICTION, STATUS_BANNER_IRON_WALL),
        new(23, 20723, LostActionCategory.Defensive, SkillBehavior.BannerBuff, 42, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.BannerBuff", STATUS_BANNER_FIRM_RESOLVE, STATUS_BANNER_IRON_WALL),
        new(31, 20731, LostActionCategory.Defensive, SkillBehavior.ProvokeBuff, 36, false, false, true,
            ThresholdKind.Seconds, 3, 0, 20, "Help.ProvokeBuff", STATUS_LOST_INCENSE),
        new(96, 23919, LostActionCategory.Defensive, SkillBehavior.SelfCombatBuff, 39, true, false, true,
            ThresholdKind.Percent, 0, 0, 50, "Help.SelfCombatBuff", STATUS_LOST_EXCELLENCE, STATUS_MEMORY_OF_THE_HERO),
        new(98, 23921, LostActionCategory.Defensive, SkillBehavior.SelfCombatBuff, 41, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.SelfCombatBuff", STATUS_LOST_BLOOD_RAGE, STATUS_BLOOD_RUSH),

        // 治疗系技能 (Category 3)
        new(24, 20724, LostActionCategory.Restorative, SkillBehavior.BannerMeditation, 43, true, true, false,
            ThresholdKind.Percent, 10, 0, 50, "Help.BannerMeditation", STATUS_BANNER_SOLEMN_CLARITY, STATUS_BANNER_SELFLESS),
        new(26, 20726, LostActionCategory.Restorative, SkillBehavior.TargetHeal, 14, false, true, true,
            ThresholdKind.Percent, 70, 1, 99, "Help.SingleHeal"),
        new(27, 20727, LostActionCategory.Restorative, SkillBehavior.TargetHeal, 12, true, false, true,
            ThresholdKind.Percent, 60, 1, 99, "Help.SingleHeal"),
        new(28, 20728, LostActionCategory.Restorative, SkillBehavior.TargetHeal, 15, true, true, true,
            ThresholdKind.Percent, 75, 1, 99, "Help.AreaHeal"),
        new(29, 20729, LostActionCategory.Restorative, SkillBehavior.TargetHeal, 13, true, false, true,
            ThresholdKind.Percent, 70, 1, 99, "Help.AreaHeal"),
        new(30, 20730, LostActionCategory.Restorative, SkillBehavior.Raise, 20, true, true, true,
            ThresholdKind.Seconds, 1, 0, 10, "Help.Raise", STATUS_RAISE),
        new(72, 22345, LostActionCategory.Restorative, SkillBehavior.SacrificeRaise, 21, true, true, false,
            ThresholdKind.Seconds, 1, 0, 10, "Help.Sacrifice", STATUS_RAISE, STATUS_SACRIFICE),
        new(89, 23912, LostActionCategory.Restorative, SkillBehavior.SelfBuffAnytime, 25, true, true, true,
            ThresholdKind.Seconds, 60, 0, 300, "Help.SelfBuff", STATUS_RERAISE),
        new(97, 23920, LostActionCategory.Restorative, SkillBehavior.FullCure, 10, true, false, true,
            ThresholdKind.Percent, 50, 1, 99, "Help.AreaHeal"),

        // 增强系技能 (Category 4)
        new(6, 20706, LostActionCategory.Beneficial, SkillBehavior.AversionBuff, 34, false, true, true,
            ThresholdKind.Seconds, 15, 0, 60, "Help.AversionBuff", STATUS_LOST_SPELLFORGE, STATUS_LOST_STEELSTING, STATUS_MAGICAL_AVERSION),
        new(7, 20707, LostActionCategory.Beneficial, SkillBehavior.AversionBuff, 34, false, true, true,
            ThresholdKind.Seconds, 15, 0, 60, "Help.AversionBuff", STATUS_LOST_STEELSTING, STATUS_LOST_SPELLFORGE, STATUS_PHYSICAL_AVERSION),
        new(9, 20709, LostActionCategory.Beneficial, SkillBehavior.PartyBuffAnytime, 28, false, true, true,
            ThresholdKind.Seconds, 60, 0, 300, "Help.PartyBuff", STATUS_LOST_PROTECT, STATUS_LOST_PROTECT_II),
        new(10, 20710, LostActionCategory.Beneficial, SkillBehavior.PartyBuffAnytime, 28, false, true, true,
            ThresholdKind.Seconds, 60, 0, 300, "Help.PartyBuff", STATUS_LOST_SHELL, STATUS_LOST_SHELL_II),
        new(11, 20711, LostActionCategory.Beneficial, SkillBehavior.SelfBuffAnytime, 30, true, false, true,
            ThresholdKind.Seconds, 2, 0, 10, "Help.SelfBuff", STATUS_REFLECT),
        new(12, 20712, LostActionCategory.Beneficial, SkillBehavior.SelfBuffAnytime, 30, true, true, true,
            ThresholdKind.Seconds, 5, 0, 30, "Help.SelfBuff", STATUS_STONESKIN),
        new(13, 20713, LostActionCategory.Beneficial, SkillBehavior.PartyBuffAnytime, 29, true, true, true,
            ThresholdKind.Seconds, 30, 0, 180, "Help.PartyBuff", STATUS_LOST_BRAVERY),
        new(82, 22355, LostActionCategory.Beneficial, SkillBehavior.EmergencyDefense, 6, true, false, true,
            ThresholdKind.Percent, 70, 1, 99, "Help.EmergencyDefense", STATUS_LOST_AETHERSHIELD),
        new(83, 22356, LostActionCategory.Beneficial, SkillBehavior.SelfCombatBuff, 38, true, false, true,
            ThresholdKind.Percent, 10, 0, 50, "Help.SelfCombatBuff", STATUS_LOST_DERVISH),
        new(85, 23908, LostActionCategory.Beneficial, SkillBehavior.SelfBuffAnytime, 30, true, true, true,
            ThresholdKind.Seconds, 5, 0, 30, "Help.SelfBuff", STATUS_STONESKIN),
        new(92, 23915, LostActionCategory.Beneficial, SkillBehavior.PartyBuffAnytime, 27, false, true, true,
            ThresholdKind.Seconds, 60, 0, 300, "Help.PartyBuff", STATUS_LOST_PROTECT_II),
        new(93, 23916, LostActionCategory.Beneficial, SkillBehavior.PartyBuffAnytime, 27, false, true, true,
            ThresholdKind.Seconds, 60, 0, 300, "Help.PartyBuff", STATUS_LOST_SHELL_II),
        new(94, 23917, LostActionCategory.Beneficial, SkillBehavior.PartyBuffAnytime, 29, true, true, true,
            ThresholdKind.Seconds, 30, 0, 180, "Help.PartyBuff", STATUS_LOST_BUBBLE),

        // 侦察系技能 (Category 5)
        new(5, 20705, LostActionCategory.Tactical, SkillBehavior.Stealth, 32, true, false, false,
            ThresholdKind.None, 0, 0, 0, "Help.Stealth", STATUS_LOST_STEALTH),
        new(8, 20708, LostActionCategory.Tactical, SkillBehavior.MovementBuff, 31, true, false, true,
            ThresholdKind.None, 0, 0, 0, "Help.Swift", STATUS_LOST_SWIFT),
        new(16, 20716, LostActionCategory.Tactical, SkillBehavior.SelfCombatBuff, 44, true, false, false,
            ThresholdKind.Percent, 10, 0, 50, "Help.FontOfSkill"),
        new(71, 22344, LostActionCategory.Tactical, SkillBehavior.Perception, 31, true, false, true,
            ThresholdKind.None, 0, 0, 0, "Help.Perception"),
        new(95, 23918, LostActionCategory.Tactical, SkillBehavior.MovementBuff, 32, true, false, false,
            ThresholdKind.None, 0, 0, 0, "Help.Impetus", STATUS_LOST_SWIFT),

        // 削弱系技能 (Category 6)
        new(1, 20701, LostActionCategory.Detrimental, SkillBehavior.HostileDebuff, 51, true, true, true,
            ThresholdKind.Percent, 5, 0, 50, "Help.HostileDebuff", STATUS_PARALYSIS),
        new(2, 20702, LostActionCategory.Detrimental, SkillBehavior.HostileCooldown, 54, true, true, true,
            ThresholdKind.Percent, 0, 0, 50, "Help.HostileCooldown"),
        new(4, 20704, LostActionCategory.Detrimental, SkillBehavior.Dispel, 33, true, true, true,
            ThresholdKind.None, 0, 0, 0, "Help.Dispel"),
        new(80, 22353, LostActionCategory.Detrimental, SkillBehavior.HostileDebuff, 47, true, false, true,
            ThresholdKind.Percent, 5, 0, 50, "Help.HostileDebuff", STATUS_LOST_REND_ARMOR),
        new(81, 22354, LostActionCategory.Detrimental, SkillBehavior.SeraphStrike, 46, false, false, true,
            ThresholdKind.Percent, 5, 0, 50, "Help.SelfCombatBuff", STATUS_CLERIC_STANCE),
        new(86, 23909, LostActionCategory.Detrimental, SkillBehavior.AversionAoe, 35, true, false, true,
            ThresholdKind.Count, 2, 0, 5, "Help.AversionAoe", STATUS_LOST_BURST, 0, STATUS_MAGICAL_AVERSION),
        new(87, 23910, LostActionCategory.Detrimental, SkillBehavior.AversionAoe, 35, true, false, true,
            ThresholdKind.Count, 2, 0, 5, "Help.AversionAoe", STATUS_LOST_RAMPAGE, 0, STATUS_PHYSICAL_AVERSION)
    ];

    internal static readonly Dictionary<uint, LostActionDef> CatalogByActionID = BuildCatalogLookup();

    private static Dictionary<uint, LostActionDef> BuildCatalogLookup()
    {
        var map = new Dictionary<uint, LostActionDef>(Catalog.Length);
        foreach (var def in Catalog)
        {
            map[def.ActionID] = def;
        }

        return map;
    }
}
