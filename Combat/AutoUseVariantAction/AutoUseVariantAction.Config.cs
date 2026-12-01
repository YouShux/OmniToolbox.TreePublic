namespace OmniToolbox.TreePublic;

public sealed partial class AutoUseVariantAction
{
    public override bool ResetSettings()
    {
        var changed = false;
        if (!config.EnableCure) { config.EnableCure = true; changed = true; }
        if (config.CureHpThreshold != DEFAULT_CURE_HP_THRESHOLD) { config.CureHpThreshold = DEFAULT_CURE_HP_THRESHOLD; changed = true; }
        if (!config.EnableSpiritDart) { config.EnableSpiritDart = true; changed = true; }
        if (config.SpiritDartMinTargetHpPercent != DEFAULT_SPIRIT_DART_MIN_HP_PERCENT) { config.SpiritDartMinTargetHpPercent = DEFAULT_SPIRIT_DART_MIN_HP_PERCENT; changed = true; }
        if (!config.EnableUltimatum) { config.EnableUltimatum = true; changed = true; }
        if (config.UltimatumRefreshSeconds != DEFAULT_ULTIMATUM_REFRESH_SECONDS) { config.UltimatumRefreshSeconds = DEFAULT_ULTIMATUM_REFRESH_SECONDS; changed = true; }
        if (!config.EnableRampart) { config.EnableRampart = true; changed = true; }
        if (config.RampartRefreshSeconds != DEFAULT_RAMPART_REFRESH_SECONDS) { config.RampartRefreshSeconds = DEFAULT_RAMPART_REFRESH_SECONDS; changed = true; }
        if (!config.EnableEagleEyeShot) { config.EnableEagleEyeShot = true; changed = true; }
        if (config.EagleEyeShotMinTargetHpPercent != DEFAULT_EAGLE_EYE_MIN_HP_PERCENT) { config.EagleEyeShotMinTargetHpPercent = DEFAULT_EAGLE_EYE_MIN_HP_PERCENT; changed = true; }
        if (!config.EnableRaise) { config.EnableRaise = true; changed = true; }
        if (config.RaiseDelaySeconds != DEFAULT_RAISE_DELAY_SECONDS) { config.RaiseDelaySeconds = DEFAULT_RAISE_DELAY_SECONDS; changed = true; }
        return changed;
    }

    internal static void NormalizeConfig(Settings settings)
    {
        settings.CureHpThreshold = Math.Clamp(settings.CureHpThreshold, MIN_CURE_HP_THRESHOLD, MAX_CURE_HP_THRESHOLD);
        settings.SpiritDartMinTargetHpPercent = Math.Clamp(settings.SpiritDartMinTargetHpPercent, 0, MAX_TARGET_HP_PERCENT);
        settings.UltimatumRefreshSeconds = Math.Clamp(settings.UltimatumRefreshSeconds, 0, MAX_BUFF_REFRESH_SECONDS);
        settings.RampartRefreshSeconds = Math.Clamp(settings.RampartRefreshSeconds, 0, MAX_BUFF_REFRESH_SECONDS);
        settings.EagleEyeShotMinTargetHpPercent = Math.Clamp(settings.EagleEyeShotMinTargetHpPercent, 0, MAX_TARGET_HP_PERCENT);
        settings.RaiseDelaySeconds = Math.Clamp(settings.RaiseDelaySeconds, 0, MAX_RAISE_DELAY_SECONDS);
    }

    public sealed class Settings
    {
        public bool EnableCure { get; set; } = true;

        public int CureHpThreshold { get; set; } = DEFAULT_CURE_HP_THRESHOLD;

        public bool EnableSpiritDart { get; set; } = true;

        public int SpiritDartMinTargetHpPercent { get; set; } = DEFAULT_SPIRIT_DART_MIN_HP_PERCENT;

        public bool EnableUltimatum { get; set; } = true;

        public int UltimatumRefreshSeconds { get; set; } = DEFAULT_ULTIMATUM_REFRESH_SECONDS;

        public bool EnableRampart { get; set; } = true;

        public int RampartRefreshSeconds { get; set; } = DEFAULT_RAMPART_REFRESH_SECONDS;

        public bool EnableEagleEyeShot { get; set; } = true;

        public int EagleEyeShotMinTargetHpPercent { get; set; } = DEFAULT_EAGLE_EYE_MIN_HP_PERCENT;

        public bool EnableRaise { get; set; } = true;

        public int RaiseDelaySeconds { get; set; } = DEFAULT_RAISE_DELAY_SECONDS;
    }

    #region 常量

    internal const int MIN_CURE_HP_THRESHOLD = 1;
    internal const int MAX_CURE_HP_THRESHOLD = 99;
    internal const int DEFAULT_CURE_HP_THRESHOLD = 70;

    internal const int MAX_TARGET_HP_PERCENT = 50;
    internal const int DEFAULT_SPIRIT_DART_MIN_HP_PERCENT = 3;
    internal const int DEFAULT_EAGLE_EYE_MIN_HP_PERCENT = 0;

    internal const int MAX_BUFF_REFRESH_SECONDS = 30;
    internal const int DEFAULT_ULTIMATUM_REFRESH_SECONDS = 3;
    internal const int DEFAULT_RAMPART_REFRESH_SECONDS = 5;

    internal const int MAX_RAISE_DELAY_SECONDS = 10;
    internal const int DEFAULT_RAISE_DELAY_SECONDS = 1;

    #endregion
}
