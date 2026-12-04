namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    public enum OptimizationPreset
    {
        UltraQuality,
        Quality,
        Balanced,
        Performance,
        UltraPerformance,
        SmoothnessOnly,
        Custom
    }

    public enum DLSSResolutionMode
    {
        GameDefault      = 0,
        DLAA             = 1,
        Quality          = 3,
        Balanced         = 4,
        Performance      = 5,
        UltraPerformance = 6,
        Custom           = 100
    }

    public enum DLSSModelPreset
    {
        Game          = -1,
        NvidiaDefault = 0,
        F             = 6,
        J             = 10,
        K             = 11,
        L             = 12,
        M             = 13
    }

    public enum ReflexMode
    {
        Off,
        On,
        Boost
    }

    internal readonly record struct EffectiveProfile
    (
        DLSSResolutionMode Mode,
        float              CustomScalePercent,
        bool               LockResolution,
        DLSSModelPreset    ModelPreset,
        float              Sharpness,
        ReflexMode         Reflex,
        bool               FrameCapAuto,
        float              FrameCapFPS,
        bool               RefreshLock,
        bool               FixRefreshRate,
        bool               AutoGameSettings,
        bool               ManageUpscaling,
        bool               ManageFrameLimit,
        bool               ManageRadialBlur
    )
    {
        public float CustomScale => Math.Clamp(CustomScalePercent, 33f, 100f) / 100f;
    }

    public sealed class Settings
    {
        public OptimizationPreset Preset             = OptimizationPreset.Quality;
        public DLSSResolutionMode Mode               = DLSSResolutionMode.Quality;
        public float              CustomScalePercent = 66.7f;
        public bool               LockResolution     = true;
        public DLSSModelPreset    ModelPreset        = DLSSModelPreset.NvidiaDefault;
        public float              Sharpness          = 0.35f;
        public ReflexMode         Reflex             = ReflexMode.On;
        public bool               FrameCapAuto       = true;
        public float              FrameCapFPS;
        public bool               RefreshLock        = true;
        public bool               FixRefreshRate     = true;
        public bool               AutoGameSettings   = true;
        public bool               ManageUpscaling    = true;
        public bool               ManageFrameLimit   = true;
        public bool               ManageRadialBlur   = true;
        public Dictionary<string, uint> SavedGameSettings = new(StringComparer.Ordinal);

        internal EffectiveProfile ResolveProfile() => Preset switch
        {
            OptimizationPreset.UltraQuality => new(
                Mode: DLSSResolutionMode.DLAA,
                CustomScalePercent: 100f,
                LockResolution: true,
                ModelPreset: DLSSModelPreset.NvidiaDefault,
                Sharpness: 0.25f,
                Reflex: ReflexMode.On,
                FrameCapAuto: true,
                FrameCapFPS: 0f,
                RefreshLock: true,
                FixRefreshRate: true,
                AutoGameSettings: true,
                ManageUpscaling: true,
                ManageFrameLimit: true,
                ManageRadialBlur: true),
            OptimizationPreset.Quality => new(
                Mode: DLSSResolutionMode.Quality,
                CustomScalePercent: 66.7f,
                LockResolution: true,
                ModelPreset: DLSSModelPreset.NvidiaDefault,
                Sharpness: 0.35f,
                Reflex: ReflexMode.On,
                FrameCapAuto: true,
                FrameCapFPS: 0f,
                RefreshLock: true,
                FixRefreshRate: true,
                AutoGameSettings: true,
                ManageUpscaling: true,
                ManageFrameLimit: true,
                ManageRadialBlur: true),
            OptimizationPreset.Balanced => new(
                Mode: DLSSResolutionMode.Balanced,
                CustomScalePercent: 58f,
                LockResolution: true,
                ModelPreset: DLSSModelPreset.NvidiaDefault,
                Sharpness: 0.35f,
                Reflex: ReflexMode.On,
                FrameCapAuto: true,
                FrameCapFPS: 0f,
                RefreshLock: true,
                FixRefreshRate: true,
                AutoGameSettings: true,
                ManageUpscaling: true,
                ManageFrameLimit: true,
                ManageRadialBlur: true),
            OptimizationPreset.Performance => new(
                Mode: DLSSResolutionMode.Performance,
                CustomScalePercent: 50f,
                LockResolution: true,
                ModelPreset: DLSSModelPreset.NvidiaDefault,
                Sharpness: 0.40f,
                Reflex: ReflexMode.Boost,
                FrameCapAuto: true,
                FrameCapFPS: 0f,
                RefreshLock: true,
                FixRefreshRate: true,
                AutoGameSettings: true,
                ManageUpscaling: true,
                ManageFrameLimit: true,
                ManageRadialBlur: true),
            OptimizationPreset.UltraPerformance => new(
                Mode: DLSSResolutionMode.UltraPerformance,
                CustomScalePercent: 33.3f,
                LockResolution: true,
                ModelPreset: DLSSModelPreset.NvidiaDefault,
                Sharpness: 0.45f,
                Reflex: ReflexMode.Boost,
                FrameCapAuto: true,
                FrameCapFPS: 0f,
                RefreshLock: true,
                FixRefreshRate: true,
                AutoGameSettings: true,
                ManageUpscaling: true,
                ManageFrameLimit: true,
                ManageRadialBlur: true),
            OptimizationPreset.SmoothnessOnly => new(
                Mode: DLSSResolutionMode.GameDefault,
                CustomScalePercent: 66.7f,
                LockResolution: false,
                ModelPreset: DLSSModelPreset.Game,
                Sharpness: 0f,
                Reflex: ReflexMode.On,
                FrameCapAuto: true,
                FrameCapFPS: 0f,
                RefreshLock: true,
                FixRefreshRate: true,
                AutoGameSettings: true,
                ManageUpscaling: false,
                ManageFrameLimit: true,
                ManageRadialBlur: false),
            _ => new(
                Mode: Mode,
                CustomScalePercent: Math.Clamp(CustomScalePercent, 33f, 100f),
                LockResolution: LockResolution,
                ModelPreset: ModelPreset,
                Sharpness: Math.Clamp(Sharpness, 0f, 1f),
                Reflex: Reflex,
                FrameCapAuto: FrameCapAuto,
                FrameCapFPS: FrameCapFPS > 0f ? Math.Clamp(FrameCapFPS, 20f, 1000f) : 0f,
                RefreshLock: RefreshLock,
                FixRefreshRate: FixRefreshRate,
                AutoGameSettings: AutoGameSettings,
                ManageUpscaling: ManageUpscaling,
                ManageFrameLimit: ManageFrameLimit,
                ManageRadialBlur: ManageRadialBlur)
        };

        internal void ResetToDefaults()
        {
            Preset             = OptimizationPreset.Quality;
            Mode               = DLSSResolutionMode.Quality;
            CustomScalePercent = 66.7f;
            LockResolution     = true;
            ModelPreset        = DLSSModelPreset.NvidiaDefault;
            Sharpness          = 0.35f;
            Reflex             = ReflexMode.On;
            FrameCapAuto       = true;
            FrameCapFPS        = 0f;
            RefreshLock        = true;
            FixRefreshRate     = true;
            AutoGameSettings   = true;
            ManageUpscaling    = true;
            ManageFrameLimit   = true;
            ManageRadialBlur   = true;
        }
    }
}
