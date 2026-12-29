namespace OmniToolbox.TreePublic;

public sealed partial class DotReminder
{
    public enum OverlayDisplayStyle : byte
    {
        Detailed          = 0,
        CompactHorizontal = 1,
        CompactVertical   = 2,
        Disabled          = 3
    }

    public sealed class Settings
    {
        public int MinTargetHPPercent { get; set; } = DEFAULT_MIN_TARGET_HP_PERCENT;

        public bool RemindWhenMissing { get; set; }

        public bool HighlightHotbarAction { get; set; } = true;

        public OverlayDisplayStyle OverlayStyle { get; set; } = OverlayDisplayStyle.Detailed;

        public bool OnlyShowUrgent { get; set; }

        public Vector2 FloatingAlertOffset { get; set; } = DefaultFloatingAlertOffset;

        public float DetailedCardWidth { get; set; } = DEFAULT_DETAILED_CARD_WIDTH;

        public float DetailedRowHeight { get; set; } = DEFAULT_DETAILED_ROW_HEIGHT;

        public float CompactIconSize { get; set; } = DEFAULT_COMPACT_ICON_SIZE;

        public bool MonitorPartyDots { get; set; }

        public Dictionary<string, PresetRuleOverride> PresetOverrides { get; set; } = [];

        public List<CustomRule> CustomRules { get; set; } = [];

        internal bool IsOverlayEnabled() =>
            OverlayStyle != OverlayDisplayStyle.Disabled;

        internal bool IsCompactVertical() =>
            OverlayStyle == OverlayDisplayStyle.CompactVertical;

        public void Normalize()
        {
            MinTargetHPPercent = Math.Clamp(MinTargetHPPercent, MIN_TARGET_HP_PERCENT, MAX_TARGET_HP_PERCENT);
            DetailedCardWidth  = ClampFinite(DetailedCardWidth, MIN_DETAILED_CARD_WIDTH, MAX_DETAILED_CARD_WIDTH, DEFAULT_DETAILED_CARD_WIDTH);
            DetailedRowHeight  = ClampFinite(DetailedRowHeight, MIN_DETAILED_ROW_HEIGHT, MAX_DETAILED_ROW_HEIGHT, DEFAULT_DETAILED_ROW_HEIGHT);
            CompactIconSize    = ClampFinite(CompactIconSize, MIN_COMPACT_ICON_SIZE, MAX_COMPACT_ICON_SIZE, DEFAULT_COMPACT_ICON_SIZE);
            if (!Enum.IsDefined(OverlayStyle))
            {
                OverlayStyle = OverlayDisplayStyle.Detailed;
            }

            if (!float.IsFinite(FloatingAlertOffset.X) || !float.IsFinite(FloatingAlertOffset.Y))
            {
                FloatingAlertOffset = DefaultFloatingAlertOffset;
            }

            PresetOverrides ??= [];
            CustomRules     ??= [];

            foreach (var entry in PresetOverrides.Values)
            {
                if (entry.ThresholdSeconds.HasValue)
                {
                    entry.ThresholdSeconds = ClampThreshold(entry.ThresholdSeconds.Value);
                }
            }

            for (var index = CustomRules.Count - 1; index >= 0; index--)
            {
                var rule = CustomRules[index];
                if (rule.StatusID == 0 || rule.ActionID == 0)
                {
                    CustomRules.RemoveAt(index);
                    continue;
                }

                rule.ThresholdSeconds = ClampThreshold(rule.ThresholdSeconds);
            }
        }

        public bool IsPresetEnabled(string presetID) =>
            !PresetOverrides.TryGetValue(presetID, out var entry) || entry.Enabled;

        public float? GetPresetThresholdOverride(string presetID) =>
            PresetOverrides.TryGetValue(presetID, out var entry) ? entry.ThresholdSeconds : null;

        public PresetRuleOverride GetOrCreatePresetOverride(string presetID)
        {
            if (!PresetOverrides.TryGetValue(presetID, out var entry))
            {
                entry                     = new PresetRuleOverride();
                PresetOverrides[presetID] = entry;
            }

            return entry;
        }

        public void ResetToDefaults()
        {
            MinTargetHPPercent    = DEFAULT_MIN_TARGET_HP_PERCENT;
            RemindWhenMissing     = false;
            HighlightHotbarAction = true;
            OverlayStyle          = OverlayDisplayStyle.Detailed;
            OnlyShowUrgent        = false;
            FloatingAlertOffset   = DefaultFloatingAlertOffset;
            DetailedCardWidth     = DEFAULT_DETAILED_CARD_WIDTH;
            DetailedRowHeight     = DEFAULT_DETAILED_ROW_HEIGHT;
            CompactIconSize       = DEFAULT_COMPACT_ICON_SIZE;
            MonitorPartyDots      = false;
            PresetOverrides.Clear();
            CustomRules.Clear();
        }
    }

    public sealed class PresetRuleOverride
    {
        public bool   Enabled          { get; set; } = true;
        public float? ThresholdSeconds { get; set; }
    }

    public sealed class CustomRule
    {
        public uint  StatusID         { get; set; }
        public uint  ActionID         { get; set; }
        public uint  ClassJobID       { get; set; }
        public float ThresholdSeconds { get; set; } = DEFAULT_THRESHOLD_SECONDS;
        public bool  Enabled          { get; set; } = true;
    }

    internal static float ClampThreshold(float value) =>
        ClampFinite(value, MIN_THRESHOLD_SECONDS, MAX_THRESHOLD_SECONDS, DEFAULT_THRESHOLD_SECONDS);

    private static float ClampFinite
    (
        float value,
        float min,
        float max,
        float fallback
    ) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    #region 常量

    internal const float MIN_THRESHOLD_SECONDS         = 0.5f;
    internal const float MAX_THRESHOLD_SECONDS         = 15.0f;
    internal const float DEFAULT_THRESHOLD_SECONDS     = 3.0f;
    internal const int   MIN_TARGET_HP_PERCENT         = 0;
    internal const int   MAX_TARGET_HP_PERCENT         = 50;
    internal const int   DEFAULT_MIN_TARGET_HP_PERCENT = 3;
    internal const float MIN_DETAILED_CARD_WIDTH       = 190f;
    internal const float MAX_DETAILED_CARD_WIDTH       = 680f;
    internal const float DEFAULT_DETAILED_CARD_WIDTH   = 300f;
    internal const float MIN_DETAILED_ROW_HEIGHT       = 38f;
    internal const float MAX_DETAILED_ROW_HEIGHT       = 112f;
    internal const float DEFAULT_DETAILED_ROW_HEIGHT   = 58f;
    internal const float MIN_COMPACT_ICON_SIZE         = 40f;
    internal const float MAX_COMPACT_ICON_SIZE         = 128f;
    internal const float DEFAULT_COMPACT_ICON_SIZE     = 64f;

    internal static readonly Vector2 DefaultFloatingAlertOffset = new(0f, 140f);

    #endregion
}
