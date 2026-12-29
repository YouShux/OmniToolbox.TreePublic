namespace OmniToolbox.TreePublic;

public sealed partial class DotReminder
{
    public enum AlertLayoutStyle : byte
    {
        Detailed = 0,
        Compact  = 1
    }

    public sealed class Settings
    {
        public int MinTargetHPPercent { get; set; } = DEFAULT_MIN_TARGET_HP_PERCENT;

        public bool TrackOffTargetEnemies { get; set; } = true;

        public bool KeepHighlightAfterExpire { get; set; } = true;

        public bool RemindWhenMissing { get; set; }

        public bool HighlightHotbarAction { get; set; } = true;

        public bool ShowFloatingAlert { get; set; } = true;

        public AlertLayoutStyle LayoutStyle { get; set; } = AlertLayoutStyle.Detailed;

        public bool CompactVertical { get; set; }

        public bool AlwaysShowTimelineInCombat { get; set; } = true;

        public bool LockFloatingAlert { get; set; } = true;

        public Vector2 FloatingAlertOffset { get; set; } = DefaultFloatingAlertOffset;

        public float FloatingAlertScale { get; set; } = DEFAULT_FLOATING_ALERT_SCALE;

        public bool PlaySoundAlert { get; set; }

        public int SoundEffectID { get; set; } = DEFAULT_SOUND_EFFECT_ID;

        public bool MonitorPartyDots { get; set; }

        public bool PartyAlwaysShow { get; set; }

        public Dictionary<string, PresetRuleOverride> PresetOverrides { get; set; } = [];

        public List<CustomRule> CustomRules { get; set; } = [];

        public void Normalize()
        {
            MinTargetHPPercent = Math.Clamp(MinTargetHPPercent, MIN_TARGET_HP_PERCENT, MAX_TARGET_HP_PERCENT);
            FloatingAlertScale = Math.Clamp(FloatingAlertScale, MIN_FLOATING_ALERT_SCALE, MAX_FLOATING_ALERT_SCALE);
            SoundEffectID      = Math.Clamp(SoundEffectID, MIN_SOUND_EFFECT_ID, MAX_SOUND_EFFECT_ID);
            if (!Enum.IsDefined(LayoutStyle))
            {
                LayoutStyle = AlertLayoutStyle.Detailed;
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
            MinTargetHPPercent         = DEFAULT_MIN_TARGET_HP_PERCENT;
            TrackOffTargetEnemies      = true;
            KeepHighlightAfterExpire   = true;
            RemindWhenMissing          = false;
            HighlightHotbarAction      = true;
            ShowFloatingAlert          = true;
            LayoutStyle                = AlertLayoutStyle.Detailed;
            CompactVertical            = false;
            AlwaysShowTimelineInCombat = true;
            LockFloatingAlert          = true;
            FloatingAlertOffset        = DefaultFloatingAlertOffset;
            FloatingAlertScale         = DEFAULT_FLOATING_ALERT_SCALE;
            PlaySoundAlert             = false;
            SoundEffectID              = DEFAULT_SOUND_EFFECT_ID;
            MonitorPartyDots           = false;
            PartyAlwaysShow            = false;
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
        float.IsFinite(value)
            ? Math.Clamp(value, MIN_THRESHOLD_SECONDS, MAX_THRESHOLD_SECONDS)
            : DEFAULT_THRESHOLD_SECONDS;

    #region 常量

    internal const float MIN_THRESHOLD_SECONDS         = 0.5f;
    internal const float MAX_THRESHOLD_SECONDS         = 15.0f;
    internal const float DEFAULT_THRESHOLD_SECONDS     = 3.0f;
    internal const int   MIN_TARGET_HP_PERCENT         = 0;
    internal const int   MAX_TARGET_HP_PERCENT         = 50;
    internal const int   DEFAULT_MIN_TARGET_HP_PERCENT = 3;
    internal const float MIN_FLOATING_ALERT_SCALE      = 0.6f;
    internal const float MAX_FLOATING_ALERT_SCALE      = 2.2f;
    internal const float DEFAULT_FLOATING_ALERT_SCALE  = 1.0f;
    internal const int   MIN_SOUND_EFFECT_ID           = 1;
    internal const int   MAX_SOUND_EFFECT_ID           = 16;
    internal const int   DEFAULT_SOUND_EFFECT_ID       = 6;

    internal static readonly Vector2 DefaultFloatingAlertOffset = new(0f, 140f);

    #endregion
}
