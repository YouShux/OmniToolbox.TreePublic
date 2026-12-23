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
        StandbyPriority0List = 1 << 4
    }

    internal const CleanupRegion PROCESS_DEFAULT_REGIONS =
        CleanupRegion.ManagedHeapGC | CleanupRegion.ProcessWorkingSet;

    internal const CleanupRegion DISRUPTIVE_FOREGROUND_REGIONS =
        CleanupRegion.ProcessWorkingSet |
        CleanupRegion.SystemWorkingSets |
        CleanupRegion.SystemFileCache;

    internal const CleanupRegion SYSTEM_SAFE_REGIONS =
        CleanupRegion.SystemFileCache |
        CleanupRegion.StandbyPriority0List;

    internal const CleanupRegion SYSTEM_ALL_REGIONS =
        CleanupRegion.SystemWorkingSets |
        CleanupRegion.SystemFileCache |
        CleanupRegion.StandbyPriority0List;

    internal const CleanupRegion VALID_REGIONS =
        PROCESS_DEFAULT_REGIONS | SYSTEM_ALL_REGIONS;

    internal readonly record struct EffectivePolicy
    (
        bool          CleanOnThreshold,
        int           MemoryThresholdPercent,
        bool          CleanOnProcessLimit,
        int           ProcessWorkingSetLimitMB,
        bool          CleanOnInterval,
        int           IntervalMinutes,
        bool          CleanOnTerritoryChange,
        bool          SkipInCombat,
        bool          SkipInDuty,
        bool          SkipInCutscene,
        CleanupRegion Regions
    );

    public sealed class Settings
    {
        public CleanupPreset Preset                   = CleanupPreset.Balanced;
        public bool          NotifyOnCleanup;
        public bool          CleanOnThreshold         = true;
        public int           MemoryThresholdPercent   = 85;
        public bool          CleanOnProcessLimit      = true;
        public int           ProcessWorkingSetLimitMB = 6144;
        public bool          CleanOnInterval          = true;
        public int           IntervalMinutes          = 30;
        public bool          CleanOnTerritoryChange   = true;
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
                ProcessWorkingSetLimitMB: 6144,
                CleanOnInterval: true,
                IntervalMinutes: 30,
                CleanOnTerritoryChange: true,
                SkipInCombat: true,
                SkipInDuty: false,
                SkipInCutscene: true,
                Regions: CleanupRegion.ManagedHeapGC),
            CleanupPreset.Balanced => new(
                CleanOnThreshold: true,
                MemoryThresholdPercent: 85,
                CleanOnProcessLimit: true,
                ProcessWorkingSetLimitMB: 6144,
                CleanOnInterval: true,
                IntervalMinutes: 30,
                CleanOnTerritoryChange: true,
                SkipInCombat: true,
                SkipInDuty: false,
                SkipInCutscene: true,
                Regions: PROCESS_DEFAULT_REGIONS),
            CleanupPreset.SystemDeep => new(
                CleanOnThreshold: true,
                MemoryThresholdPercent: 85,
                CleanOnProcessLimit: true,
                ProcessWorkingSetLimitMB: 6144,
                CleanOnInterval: true,
                IntervalMinutes: 30,
                CleanOnTerritoryChange: true,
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
                SkipInCombat: SkipInCombat,
                SkipInDuty: SkipInDuty,
                SkipInCutscene: SkipInCutscene,
                Regions: CustomRegions & VALID_REGIONS)
        };

        internal void CopyFromPolicy(EffectivePolicy policy)
        {
            CleanOnThreshold         = policy.CleanOnThreshold;
            MemoryThresholdPercent   = policy.MemoryThresholdPercent;
            CleanOnProcessLimit      = policy.CleanOnProcessLimit;
            ProcessWorkingSetLimitMB = policy.ProcessWorkingSetLimitMB;
            CleanOnInterval          = policy.CleanOnInterval;
            IntervalMinutes          = policy.IntervalMinutes;
            CleanOnTerritoryChange   = policy.CleanOnTerritoryChange;
            SkipInCombat             = policy.SkipInCombat;
            SkipInDuty               = policy.SkipInDuty;
            SkipInCutscene           = policy.SkipInCutscene;
            CustomRegions            = policy.Regions;
        }

        internal void ResetToDefaults()
        {
            Preset                   = CleanupPreset.Balanced;
            NotifyOnCleanup          = false;
            CleanOnThreshold         = true;
            MemoryThresholdPercent   = 85;
            CleanOnProcessLimit      = true;
            ProcessWorkingSetLimitMB = 6144;
            CleanOnInterval          = true;
            IntervalMinutes          = 30;
            CleanOnTerritoryChange   = true;
            SkipInCombat             = true;
            SkipInDuty               = false;
            SkipInCutscene           = true;
            CustomRegions            = PROCESS_DEFAULT_REGIONS;
        }
    }
}
