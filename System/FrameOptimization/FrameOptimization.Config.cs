namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    public enum UpscaleBackend
    {
        NvidiaDLSS = 0,
        AmdFSR     = 1,
        IntelXeSS  = 2
    }

    public enum AmdFSREngine
    {
        NativeFSR31 = 0,
        DX12FSR4    = 1
    }

    public enum NvDLSSTransport
    {
        NativeDX11 = 0,
        DX12Bridge = 1
    }

    public enum DLSS5Placement
    {
        PreUpscale  = 0,
        PostUpscale = 1
    }

    public enum DLSS5Style
    {
        Standard = 0,
        Enhanced = 1,
        Soft     = 2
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
        Supersample125   = 10,
        Supersample150   = 11,
        Supersample175   = 12,
        Supersample200   = 13,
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
        AmdFSREngine       FSREngine,
        NvDLSSTransport    DLSSTransport,
        bool               EnableFrameGeneration,
        int                FrameGenMultiplier,
        bool               EnableDLSS5Neural,
        DLSS5Placement     DLSS5Stage,
        DLSS5Style         DLSS5Style,
        float              DLSS5Intensity,
        float              DLSS5LocalStructure,
        float              DLSS5LocalTone,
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

        public bool UsesD3D12DLSS =>
            Backend == UpscaleBackend.NvidiaDLSS && DLSSTransport == NvDLSSTransport.DX12Bridge;

        public bool UsesNativeDX11DLSSSupersample =>
            Backend == UpscaleBackend.NvidiaDLSS &&
            DLSSTransport == NvDLSSTransport.NativeDX11 &&
            IsSupersampleMode(Mode);

        public bool UsesTemporalShim =>
            Backend != UpscaleBackend.NvidiaDLSS || UsesD3D12DLSS || UsesNativeDX11DLSSSupersample;
    }

    internal static bool IsSupersampleMode(DLSSResolutionMode mode) =>
        mode is DLSSResolutionMode.Supersample125
            or DLSSResolutionMode.Supersample150
            or DLSSResolutionMode.Supersample175
            or DLSSResolutionMode.Supersample200;

    internal static int NormalizeFrameGenMultiplier(int multiplier) => multiplier switch
    {
        >= 6 => 6,
        >= 4 => 4,
        3    => 3,
        _    => 2
    };

    public sealed class Settings
    {
        internal const int CURRENT_DLSS5_TUNING_VERSION = 1;

        public UpscaleBackend?    Backend;
        public AmdFSREngine       FSREngine            = AmdFSREngine.NativeFSR31;
        public NvDLSSTransport    DLSSTransport        = NvDLSSTransport.NativeDX11;
        public bool               EnableFrameGeneration;
        public int                FrameGenMultiplier   = 2;
        public bool               EnableDLSS5Neural;
        public DLSS5Placement     DLSS5Stage           = DLSS5Placement.PostUpscale;
        public DLSS5Style         DLSS5Style           = DLSS5Style.Standard;
        public float              DLSS5Intensity       = 1.0f;
        public float              DLSS5LocalStructure  = 1.0f;
        public float              DLSS5LocalTone       = 1.0f;
        public int                DLSS5TuningVersion;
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
        public bool               EnableDebugLog;
        public Dictionary<string, uint> SavedGameSettings = new(StringComparer.Ordinal);

        internal EffectiveProfile ResolveProfile(UpscaleBackend backend)
        {
            var presetSharpness = backend == UpscaleBackend.AmdFSR ? 0.4f : 0f;
            var fgMultiplier = NormalizeFrameGenMultiplier(FrameGenMultiplier);
            var dlss5Enabled = backend == UpscaleBackend.NvidiaDLSS &&
                DLSSTransport == NvDLSSTransport.DX12Bridge &&
                EnableDLSS5Neural;
            var dlss5Style = Enum.IsDefined(DLSS5Style) ? DLSS5Style : DLSS5Style.Standard;
            var dlss5Intensity = Math.Clamp(DLSS5Intensity, 0f, 1f);
            var dlss5Structure = Math.Clamp(DLSS5LocalStructure, 0f, 2f);
            var dlss5Tone = Math.Clamp(DLSS5LocalTone, 0f, 2f);

            return Preset switch
            {
                OptimizationPreset.UltraQuality => new(
                    Backend: backend,
                    FSREngine: FSREngine,
                    DLSSTransport: DLSSTransport,
                    EnableFrameGeneration: EnableFrameGeneration,
                    FrameGenMultiplier: fgMultiplier,
                    EnableDLSS5Neural: dlss5Enabled,
                    DLSS5Stage: DLSS5Placement.PostUpscale,
                    DLSS5Style: dlss5Style,
                    DLSS5Intensity: dlss5Intensity,
                    DLSS5LocalStructure: dlss5Structure,
                    DLSS5LocalTone: dlss5Tone,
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
                    FSREngine: FSREngine,
                    DLSSTransport: DLSSTransport,
                    EnableFrameGeneration: EnableFrameGeneration,
                    FrameGenMultiplier: fgMultiplier,
                    EnableDLSS5Neural: dlss5Enabled,
                    DLSS5Stage: DLSS5Placement.PostUpscale,
                    DLSS5Style: dlss5Style,
                    DLSS5Intensity: dlss5Intensity,
                    DLSS5LocalStructure: dlss5Structure,
                    DLSS5LocalTone: dlss5Tone,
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
                    FSREngine: FSREngine,
                    DLSSTransport: DLSSTransport,
                    EnableFrameGeneration: EnableFrameGeneration,
                    FrameGenMultiplier: fgMultiplier,
                    EnableDLSS5Neural: dlss5Enabled,
                    DLSS5Stage: DLSS5Placement.PostUpscale,
                    DLSS5Style: dlss5Style,
                    DLSS5Intensity: dlss5Intensity,
                    DLSS5LocalStructure: dlss5Structure,
                    DLSS5LocalTone: dlss5Tone,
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
                    FSREngine: FSREngine,
                    DLSSTransport: DLSSTransport,
                    EnableFrameGeneration: EnableFrameGeneration,
                    FrameGenMultiplier: fgMultiplier,
                    EnableDLSS5Neural: dlss5Enabled,
                    DLSS5Stage: DLSS5Placement.PostUpscale,
                    DLSS5Style: dlss5Style,
                    DLSS5Intensity: dlss5Intensity,
                    DLSS5LocalStructure: dlss5Structure,
                    DLSS5LocalTone: dlss5Tone,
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
                    FSREngine: FSREngine,
                    DLSSTransport: DLSSTransport,
                    EnableFrameGeneration: EnableFrameGeneration,
                    FrameGenMultiplier: fgMultiplier,
                    EnableDLSS5Neural: dlss5Enabled,
                    DLSS5Stage: DLSS5Placement.PostUpscale,
                    DLSS5Style: dlss5Style,
                    DLSS5Intensity: dlss5Intensity,
                    DLSS5LocalStructure: dlss5Structure,
                    DLSS5LocalTone: dlss5Tone,
                    Mode: Mode,
                    CustomScalePercent: Math.Clamp(CustomScalePercent, 33f, 100f),
                    LockResolution: Mode != DLSSResolutionMode.GameDefault,
                    ModelPreset: ModelPreset,
                    Sharpness: Math.Clamp(Sharpness, 0f, 1f),
                    EffectResponsiveness: Math.Clamp(EffectResponsiveness, 0f, 10f),
                    Reflex: Reflex,
                    AntiLag2: true,
                    FrameCapAuto: FrameCapAuto,
                    FrameCapFPS: FrameCapFPS > 0f ? Math.Clamp(FrameCapFPS, 20f, 1000f) : 0f,
                    RefreshLock: true,
                    AutoGameSettings: true,
                    ManageUpscaling: true,
                    ManageFrameLimit: true,
                    ManageRadialBlur: true)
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

        internal bool MigrateDLSS5TuningIfNeeded()
        {
            if (DLSS5TuningVersion >= CURRENT_DLSS5_TUNING_VERSION)
            {
                return false;
            }

            // 旧版将 DLSSNR.LocalToneStrength 误按 [-1, 1] 偏移默认置 0，仅一次性迁移旧默认区间至原生 1.0 权重。
            if (DLSS5LocalTone <= 0.001f)
            {
                DLSS5LocalTone = 1.0f;
            }

            if (MathF.Abs(DLSS5Intensity - 0.65f) < 0.06f)
            {
                DLSS5Intensity = 1.0f;
            }

            if (MathF.Abs(DLSS5LocalStructure - 0.80f) < 0.01f)
            {
                DLSS5LocalStructure = 1.0f;
            }

            DLSS5TuningVersion = CURRENT_DLSS5_TUNING_VERSION;
            return true;
        }

        internal void ResetToDefaults()
        {
            Backend              = null;
            FSREngine            = AmdFSREngine.NativeFSR31;
            DLSSTransport         = NvDLSSTransport.NativeDX11;
            EnableFrameGeneration = false;
            FrameGenMultiplier    = 2;
            EnableDLSS5Neural     = false;
            DLSS5Stage           = DLSS5Placement.PostUpscale;
            DLSS5Style           = DLSS5Style.Standard;
            DLSS5Intensity       = 1.0f;
            DLSS5LocalStructure  = 1.0f;
            DLSS5LocalTone       = 1.0f;
            DLSS5TuningVersion   = CURRENT_DLSS5_TUNING_VERSION;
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
            EnableDebugLog       = false;
        }
    }
}
