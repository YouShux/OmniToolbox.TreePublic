namespace OmniToolbox.TreePublic;

public sealed partial class CursorHighlight
{
    public enum HighlightStyle
    {
        Glow      = 0,
        Ring      = 1,
        Reticle   = 2,
        Crosshair = 3,
        Dot       = 4
    }

    public enum CameraDragMode
    {
        Hide      = 0,
        AnchorDot = 1,
        Keep      = 2
    }

    public enum HighlightPreset
    {
        SoftGlow   = 0,
        CleanRing  = 1,
        Crosshair  = 2,
        MinimalDot = 3
    }

    internal readonly record struct PresetDefinition
    (
        HighlightPreset Preset,
        string          LocalizationKey,
        HighlightStyle  Style,
        Vector4         Color,
        float           Radius,
        float           Thickness,
        float           GlowSoftness,
        bool            ShowOutline,
        bool            ShowCenterDot,
        bool            FullScreenCrosshair
    );

    internal static readonly PresetDefinition[] Presets =
    [
        new(
            HighlightPreset.SoftGlow,
            "Preset.SoftGlow",
            Style: HighlightStyle.Glow,
            Color: new Vector4(0.55f, 0.85f, 1.00f, 0.88f),
            Radius: 36f,
            Thickness: 2.5f,
            GlowSoftness: 0.65f,
            ShowOutline: true,
            ShowCenterDot: false,
            FullScreenCrosshair: false),
        new(
            HighlightPreset.CleanRing,
            "Preset.CleanRing",
            Style: HighlightStyle.Ring,
            Color: new Vector4(1.00f, 1.00f, 1.00f, 0.90f),
            Radius: 18f,
            Thickness: 2.5f,
            GlowSoftness: 0.65f,
            ShowOutline: true,
            ShowCenterDot: false,
            FullScreenCrosshair: false),
        new(
            HighlightPreset.Crosshair,
            "Preset.Crosshair",
            Style: HighlightStyle.Crosshair,
            Color: new Vector4(0.30f, 0.85f, 1.00f, 0.90f),
            Radius: 22f,
            Thickness: 2.0f,
            GlowSoftness: 0.65f,
            ShowOutline: true,
            ShowCenterDot: false,
            FullScreenCrosshair: false),
        new(
            HighlightPreset.MinimalDot,
            "Preset.MinimalDot",
            Style: HighlightStyle.Dot,
            Color: new Vector4(0.28f, 0.90f, 0.62f, 0.95f),
            Radius: 6f,
            Thickness: 2.0f,
            GlowSoftness: 0.65f,
            ShowOutline: true,
            ShowCenterDot: false,
            FullScreenCrosshair: false)
    ];

    private static readonly HighlightStyle[] SupportedStyles =
    [
        HighlightStyle.Glow,
        HighlightStyle.Ring,
        HighlightStyle.Reticle,
        HighlightStyle.Crosshair,
        HighlightStyle.Dot
    ];

    private static readonly CameraDragMode[] SupportedCameraDragModes =
    [
        CameraDragMode.Hide,
        CameraDragMode.AnchorDot,
        CameraDragMode.Keep
    ];

    public sealed class Settings
    {
        public HighlightStyle Style               = HighlightStyle.Glow;
        public Vector4        Color               = new(0.55f, 0.85f, 1.00f, 0.88f);
        public float          Radius              = 36f;
        public float          Thickness           = 2.5f;
        public float          GlowSoftness        = 0.65f;
        public bool           ShowOutline         = true;
        public bool           ShowCenterDot;
        public bool           FullScreenCrosshair;
        public CameraDragMode CameraDragBehavior  = CameraDragMode.Hide;
        public bool           OnlyInCombat;
        public bool           OnlyInDuty;
        public bool           HideWhenUIHidden    = true;
        public bool           ShakeToReveal;

        public void Normalize()
        {
            if (!Enum.IsDefined(Style))
            {
                Style = HighlightStyle.Glow;
            }

            if (!Enum.IsDefined(CameraDragBehavior))
            {
                CameraDragBehavior = CameraDragMode.Hide;
            }

            Color        = NormalizeColor(Color, new(0.55f, 0.85f, 1.00f, 0.88f));
            Radius       = ClampFinite(Radius, 4f, 96f, 36f);
            Thickness    = ClampFinite(Thickness, 1f, 8f, 2.5f);
            GlowSoftness = ClampFinite(GlowSoftness, 0.20f, 1.00f, 0.65f);
        }

        internal bool ApplyPreset(PresetDefinition preset)
        {
            if (MatchesPreset(preset))
            {
                return false;
            }

            Style               = preset.Style;
            Color               = preset.Color;
            Radius              = preset.Radius;
            Thickness           = preset.Thickness;
            GlowSoftness        = preset.GlowSoftness;
            ShowOutline         = preset.ShowOutline;
            ShowCenterDot       = preset.ShowCenterDot;
            FullScreenCrosshair = preset.FullScreenCrosshair;
            Normalize();
            return true;
        }

        internal bool MatchesPreset(PresetDefinition preset) =>
            Style == preset.Style &&
            ColorsEqual(Color, preset.Color) &&
            (Style == HighlightStyle.Glow || ShowOutline == preset.ShowOutline) &&
            (Style == HighlightStyle.Crosshair && FullScreenCrosshair || NearlyEqual(Radius, preset.Radius)) &&
            (Style == HighlightStyle.Glow
                ? NearlyEqual(GlowSoftness, preset.GlowSoftness) && ShowCenterDot == preset.ShowCenterDot
                : Style == HighlightStyle.Dot ||
                  NearlyEqual(Thickness, preset.Thickness) && ShowCenterDot == preset.ShowCenterDot) &&
            (Style != HighlightStyle.Crosshair || FullScreenCrosshair == preset.FullScreenCrosshair);

        internal bool ResetToDefaults()
        {
            var defaults = new Settings();
            if (EqualsSettings(defaults))
            {
                return false;
            }

            Style               = defaults.Style;
            Color               = defaults.Color;
            Radius              = defaults.Radius;
            Thickness           = defaults.Thickness;
            GlowSoftness        = defaults.GlowSoftness;
            ShowOutline         = defaults.ShowOutline;
            ShowCenterDot       = defaults.ShowCenterDot;
            FullScreenCrosshair = defaults.FullScreenCrosshair;
            CameraDragBehavior  = defaults.CameraDragBehavior;
            OnlyInCombat        = defaults.OnlyInCombat;
            OnlyInDuty          = defaults.OnlyInDuty;
            HideWhenUIHidden    = defaults.HideWhenUIHidden;
            ShakeToReveal       = defaults.ShakeToReveal;
            return true;
        }

        private bool EqualsSettings(Settings other) =>
            Style == other.Style &&
            ColorsEqual(Color, other.Color) &&
            NearlyEqual(Radius, other.Radius) &&
            NearlyEqual(Thickness, other.Thickness) &&
            NearlyEqual(GlowSoftness, other.GlowSoftness) &&
            ShowOutline == other.ShowOutline &&
            ShowCenterDot == other.ShowCenterDot &&
            FullScreenCrosshair == other.FullScreenCrosshair &&
            CameraDragBehavior == other.CameraDragBehavior &&
            OnlyInCombat == other.OnlyInCombat &&
            OnlyInDuty == other.OnlyInDuty &&
            HideWhenUIHidden == other.HideWhenUIHidden &&
            ShakeToReveal == other.ShakeToReveal;

        private static float ClampFinite
        (
            float value,
            float min,
            float max,
            float fallback
        ) =>
            float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

        private static Vector4 NormalizeColor
        (
            Vector4 color,
            Vector4 fallback
        ) =>
            new(
                ClampFinite(color.X, 0f, 1f, fallback.X),
                ClampFinite(color.Y, 0f, 1f, fallback.Y),
                ClampFinite(color.Z, 0f, 1f, fallback.Z),
                ClampFinite(color.W, 0.05f, 1f, fallback.W));

        private static bool NearlyEqual(float left, float right) => MathF.Abs(left - right) < 0.001f;

        private static bool ColorsEqual(Vector4 left, Vector4 right) =>
            NearlyEqual(left.X, right.X) &&
            NearlyEqual(left.Y, right.Y) &&
            NearlyEqual(left.Z, right.Z) &&
            NearlyEqual(left.W, right.W);
    }
}
