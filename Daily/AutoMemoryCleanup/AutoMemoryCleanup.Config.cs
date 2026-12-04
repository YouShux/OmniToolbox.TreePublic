namespace OmniToolbox.TreePublic;

public sealed partial class AutoMemoryCleanup
{
    public enum CleanupPreset
    {
        SafeLight,
        Balanced,
        SystemDeep,
        Custom
    }

    [Flags]
    public enum CleanupRegion
    {
        None                 = 0,
        ManagedHeapGC        = 1 << 0,
        ProcessWorkingSet    = 1 << 1,
        SystemWorkingSets    = 1 << 2,
        SystemFileCache      = 1 << 3,
        StandbyPriority0List = 1 << 4,
        StandbyList          = 1 << 5,
        ModifiedList         = 1 << 6,
        RegistryCache        = 1 << 7,
        CombineMemoryLists   = 1 << 8
    }

    internal const CleanupRegion PROCESS_DEFAULT_REGIONS =
        CleanupRegion.ManagedHeapGC | CleanupRegion.ProcessWorkingSet;

    internal const CleanupRegion SYSTEM_SAFE_REGIONS =
        CleanupRegion.SystemFileCache |
        CleanupRegion.StandbyPriority0List |
        CleanupRegion.RegistryCache |
        CleanupRegion.CombineMemoryLists;

    internal const CleanupRegion SYSTEM_ALL_REGIONS =
        CleanupRegion.SystemWorkingSets |
        CleanupRegion.SystemFileCache |
        CleanupRegion.StandbyPriority0List |
        CleanupRegion.StandbyList |
        CleanupRegion.ModifiedList |
        CleanupRegion.RegistryCache |
        CleanupRegion.CombineMemoryLists;

    internal const CleanupRegion FREEZE_RISK_REGIONS =
        CleanupRegion.StandbyList | CleanupRegion.ModifiedList;

    internal readonly record struct EffectivePolicy
    (
        bool          CleanOnThreshold,
        int           MemoryThresholdPercent,
        bool          CleanOnProcessLimit,
        int           ProcessWorkingSetLimitMB,
        bool          CleanOnInterval,
        int           IntervalMinutes,
        bool          CleanOnTerritoryChange,
        bool          CleanOnBackground,
        int           CooldownSeconds,
        bool          SkipInCombat,
        bool          SkipInDuty,
        bool          SkipInCutscene,
        CleanupRegion Regions
    );

    public sealed class Settings
    {
        public CleanupPreset Preset                   = CleanupPreset.SafeLight;
        public bool          NotifyOnCleanup;
        public bool          CleanOnThreshold         = true;
        public int           MemoryThresholdPercent   = 85;
        public bool          CleanOnProcessLimit      = true;
        public int           ProcessWorkingSetLimitMB = 4096;
        public bool          CleanOnInterval          = true;
        public int           IntervalMinutes          = 30;
        public bool          CleanOnTerritoryChange   = true;
        public bool          CleanOnBackground        = true;
        public int           CooldownSeconds          = 60;
        public bool          SkipInCombat             = true;
        public bool          SkipInDuty;
        public bool          SkipInCutscene           = true;
        public CleanupRegion CustomRegions            = PROCESS_DEFAULT_REGIONS;

        internal EffectivePolicy ResolvePolicy() => Preset switch
        {
            CleanupPreset.SafeLight => new(
                CleanOnThreshold: false,
                MemoryThresholdPercent: 85,
                CleanOnProcessLimit: false,
                ProcessWorkingSetLimitMB: 4096,
                CleanOnInterval: false,
                IntervalMinutes: 30,
                CleanOnTerritoryChange: true,
                CleanOnBackground: true,
                CooldownSeconds: 300,
                SkipInCombat: true,
                SkipInDuty: false,
                SkipInCutscene: true,
                Regions: PROCESS_DEFAULT_REGIONS),
            CleanupPreset.Balanced => new(
                CleanOnThreshold: true,
                MemoryThresholdPercent: 85,
                CleanOnProcessLimit: true,
                ProcessWorkingSetLimitMB: 4096,
                CleanOnInterval: true,
                IntervalMinutes: 30,
                CleanOnTerritoryChange: true,
                CleanOnBackground: false,
                CooldownSeconds: 60,
                SkipInCombat: true,
                SkipInDuty: false,
                SkipInCutscene: true,
                Regions: PROCESS_DEFAULT_REGIONS),
            CleanupPreset.SystemDeep => new(
                CleanOnThreshold: true,
                MemoryThresholdPercent: 85,
                CleanOnProcessLimit: true,
                ProcessWorkingSetLimitMB: 4096,
                CleanOnInterval: true,
                IntervalMinutes: 30,
                CleanOnTerritoryChange: true,
                CleanOnBackground: false,
                CooldownSeconds: 60,
                SkipInCombat: true,
                SkipInDuty: false,
                SkipInCutscene: true,
                Regions: PROCESS_DEFAULT_REGIONS | SYSTEM_SAFE_REGIONS),
            _ => new(
                CleanOnThreshold: CleanOnThreshold,
                MemoryThresholdPercent: Math.Clamp(MemoryThresholdPercent, 50, 98),
                CleanOnProcessLimit: CleanOnProcessLimit,
                ProcessWorkingSetLimitMB: Math.Clamp(ProcessWorkingSetLimitMB, 512, 32768),
                CleanOnInterval: CleanOnInterval,
                IntervalMinutes: Math.Clamp(IntervalMinutes, 1, 1440),
                CleanOnTerritoryChange: CleanOnTerritoryChange,
                CleanOnBackground: CleanOnBackground,
                CooldownSeconds: Math.Clamp(CooldownSeconds, 30, 3600),
                SkipInCombat: SkipInCombat,
                SkipInDuty: SkipInDuty,
                SkipInCutscene: SkipInCutscene,
                Regions: CustomRegions)
        };

        internal void ResetToDefaults()
        {
            Preset                   = CleanupPreset.SafeLight;
            NotifyOnCleanup          = false;
            CleanOnThreshold         = true;
            MemoryThresholdPercent   = 85;
            CleanOnProcessLimit      = true;
            ProcessWorkingSetLimitMB = 4096;
            CleanOnInterval          = true;
            IntervalMinutes          = 30;
            CleanOnTerritoryChange   = true;
            CleanOnBackground        = true;
            CooldownSeconds          = 60;
            SkipInCombat             = true;
            SkipInDuty               = false;
            SkipInCutscene           = true;
            CustomRegions            = PROCESS_DEFAULT_REGIONS;
        }
    }
}
