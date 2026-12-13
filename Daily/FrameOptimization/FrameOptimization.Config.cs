namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    public enum UpscaleBackend
    {
        NvidiaDLSS = 0,
        AmdFSR     = 1,
        IntelXeSS  = 2
    }

    public enum OptimizationPreset
    {
        UltraQuality = 0,
        Quality      = 1,
        Balanced     = 2,
        Performance  = 3,
        Custom       = 4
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
        UpscaleBackend     Backend,
        DLSSResolutionMode Mode,
        float              CustomScalePercent,
        bool               LockResolution,
        DLSSModelPreset    ModelPreset,
        float              Sharpness,
        float              EffectResponsiveness,
        ReflexMode         Reflex,
        bool               AntiLag2,
        bool               FrameCapAuto,
        float              FrameCapFPS,
        bool               RefreshLock,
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
        public UpscaleBackend?    Backend;
        public OptimizationPreset Preset               = OptimizationPreset.Quality;
        public DLSSResolutionMode Mode                 = DLSSResolutionMode.Quality;
        public float              CustomScalePercent   = 66.7f;
        public bool               LockResolution       = true;
        public DLSSModelPreset    ModelPreset          = DLSSModelPreset.NvidiaDefault;
        public float              Sharpness;
        public float              EffectResponsiveness = 4.0f;
        public ReflexMode         Reflex               = ReflexMode.Boost;
        public bool               AntiLag2             = true;
        public bool               FrameCapAuto         = true;
        public float              FrameCapFPS;
        public bool               RefreshLock          = true;
        public bool               AutoGameSettings     = true;
        public bool               ManageUpscaling      = true;
        public bool               ManageFrameLimit     = true;
        public bool               ManageRadialBlur     = true;
        public Dictionary<string, uint> SavedGameSettings = new(StringComparer.Ordinal);

        internal EffectiveProfile ResolveProfile(UpscaleBackend backend)
        {
            var presetSharpness = backend == UpscaleBackend.AmdFSR ? 0.4f : 0f;
            return Preset switch
            {
                OptimizationPreset.UltraQuality => new(
                    Backend: backend,
                    Mode: DLSSResolutionMode.DLAA,
                    CustomScalePercent: 100f,
                    LockResolution: true,
                    ModelPreset: DLSSModelPreset.NvidiaDefault,
                    Sharpness: presetSharpness,
                    EffectResponsiveness: 4.0f,
                    Reflex: ReflexMode.On,
                    AntiLag2: true,
                    FrameCapAuto: true,
                    FrameCapFPS: 0f,
                    RefreshLock: true,
                    AutoGameSettings: true,
                    ManageUpscaling: true,
                    ManageFrameLimit: true,
                    ManageRadialBlur: true),
                OptimizationPreset.Quality => new(
                    Backend: backend,
                    Mode: DLSSResolutionMode.Quality,
                    CustomScalePercent: 66.7f,
                    LockResolution: true,
                    ModelPreset: DLSSModelPreset.NvidiaDefault,
                    Sharpness: presetSharpness,
                    EffectResponsiveness: 4.0f,
                    Reflex: ReflexMode.Boost,
                    AntiLag2: true,
                    FrameCapAuto: true,
                    FrameCapFPS: 0f,
                    RefreshLock: true,
                    AutoGameSettings: true,
                    ManageUpscaling: true,
                    ManageFrameLimit: true,
                    ManageRadialBlur: true),
                OptimizationPreset.Balanced => new(
                    Backend: backend,
                    Mode: DLSSResolutionMode.Balanced,
                    CustomScalePercent: 58f,
                    LockResolution: true,
                    ModelPreset: DLSSModelPreset.NvidiaDefault,
                    Sharpness: presetSharpness,
                    EffectResponsiveness: 4.0f,
                    Reflex: ReflexMode.Boost,
                    AntiLag2: true,
                    FrameCapAuto: true,
                    FrameCapFPS: 0f,
                    RefreshLock: true,
                    AutoGameSettings: true,
                    ManageUpscaling: true,
                    ManageFrameLimit: true,
                    ManageRadialBlur: true),
                OptimizationPreset.Performance => new(
                    Backend: backend,
                    Mode: DLSSResolutionMode.Performance,
                    CustomScalePercent: 50f,
                    LockResolution: true,
                    ModelPreset: DLSSModelPreset.NvidiaDefault,
                    Sharpness: presetSharpness,
                    EffectResponsiveness: 4.0f,
                    Reflex: ReflexMode.Boost,
                    AntiLag2: true,
                    FrameCapAuto: true,
                    FrameCapFPS: 0f,
                    RefreshLock: true,
                    AutoGameSettings: true,
                    ManageUpscaling: true,
                    ManageFrameLimit: true,
                    ManageRadialBlur: true),
                _ => new(
                    Backend: backend,
                    Mode: Mode,
                    CustomScalePercent: Math.Clamp(CustomScalePercent, 33f, 100f),
                    LockResolution: LockResolution,
                    ModelPreset: ModelPreset,
                    Sharpness: Math.Clamp(Sharpness, 0f, 1f),
                    EffectResponsiveness: Math.Clamp(EffectResponsiveness, 0f, 10f),
                    Reflex: Reflex,
                    AntiLag2: AntiLag2,
                    FrameCapAuto: FrameCapAuto,
                    FrameCapFPS: FrameCapFPS > 0f ? Math.Clamp(FrameCapFPS, 20f, 1000f) : 0f,
                    RefreshLock: RefreshLock,
                    AutoGameSettings: AutoGameSettings,
                    ManageUpscaling: ManageUpscaling,
                    ManageFrameLimit: ManageFrameLimit,
                    ManageRadialBlur: ManageRadialBlur)
            };
        }

        internal void CopyFromProfile(EffectiveProfile profile)
        {
            Mode                 = profile.Mode;
            CustomScalePercent   = profile.CustomScalePercent;
            LockResolution       = profile.LockResolution;
            ModelPreset          = profile.ModelPreset;
            Sharpness            = profile.Sharpness;
            EffectResponsiveness = profile.EffectResponsiveness;
            Reflex               = profile.Reflex;
            AntiLag2             = profile.AntiLag2;
            FrameCapAuto         = profile.FrameCapAuto;
            FrameCapFPS          = profile.FrameCapFPS;
            RefreshLock          = profile.RefreshLock;
            AutoGameSettings     = profile.AutoGameSettings;
            ManageUpscaling      = profile.ManageUpscaling;
            ManageFrameLimit     = profile.ManageFrameLimit;
            ManageRadialBlur     = profile.ManageRadialBlur;
        }

        internal void ResetToDefaults()
        {
            Backend              = null;
            Preset               = OptimizationPreset.Quality;
            Mode                 = DLSSResolutionMode.Quality;
            CustomScalePercent   = 66.7f;
            LockResolution       = true;
            ModelPreset          = DLSSModelPreset.NvidiaDefault;
            Sharpness            = 0f;
            EffectResponsiveness = 4.0f;
            Reflex               = ReflexMode.Boost;
            AntiLag2             = true;
            FrameCapAuto         = true;
            FrameCapFPS          = 0f;
            RefreshLock          = true;
            AutoGameSettings     = true;
            ManageUpscaling      = true;
            ManageFrameLimit     = true;
            ManageRadialBlur     = true;
        }
    }
}
