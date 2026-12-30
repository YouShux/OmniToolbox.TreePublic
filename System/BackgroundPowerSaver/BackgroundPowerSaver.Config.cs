namespace OmniToolbox.TreePublic;

public sealed partial class BackgroundPowerSaver
{
    public enum PowerSaveMode
    {
        Disable3DRender = 0,
        FrameLimitOnly  = 1
    }

    public sealed class Settings
    {
        public PowerSaveMode Mode                   = PowerSaveMode.Disable3DRender;
        public int           TargetFPS              = DEFAULT_TARGET_FPS;
        public int           ForegroundTargetFPS    = DEFAULT_FOREGROUND_TARGET_FPS;
        public int           BackgroundDelaySeconds      = DEFAULT_BACKGROUND_DELAY_SECONDS;
        public bool          PauseDuringLoading          = true;
        public bool          ClearExpiredEffectsOnResume = true;
        public bool          ShowBlackScreenNotice       = true;
        public bool          ShowDtrBar             = true;
        public bool          ShowMicroHud;
        public bool          LockMicroHud;
        public Vector2       MicroHudPosition       = new(-1f, -1f);

        internal int ResolveTargetFPS() => ClampTargetFPS(TargetFPS);

        internal int ResolveBackgroundDelaySeconds() => ClampBackgroundDelaySeconds(BackgroundDelaySeconds);

        internal int ResolveForegroundSliderValue(int maxRefreshHz)
        {
            var clampedMax = ClampMonitorRefreshHz(maxRefreshHz);
            if (ForegroundTargetFPS <= 0)
            {
                return 0;
            }

            return ForegroundTargetFPS >= clampedMax
                ? clampedMax
                : ForegroundTargetFPS;
        }

        internal int ResolveEffectiveForegroundFPS(int maxRefreshHz)
        {
            var clampedMax = ClampMonitorRefreshHz(maxRefreshHz);
            return ForegroundTargetFPS > 0 && ForegroundTargetFPS < clampedMax
                ? ForegroundTargetFPS
                : 0;
        }

        internal void ResetToDefaults()
        {
            Mode                   = PowerSaveMode.Disable3DRender;
            TargetFPS              = DEFAULT_TARGET_FPS;
            ForegroundTargetFPS    = DEFAULT_FOREGROUND_TARGET_FPS;
            BackgroundDelaySeconds      = DEFAULT_BACKGROUND_DELAY_SECONDS;
            PauseDuringLoading          = true;
            ClearExpiredEffectsOnResume = true;
            ShowBlackScreenNotice       = true;
            ShowDtrBar             = true;
            ShowMicroHud           = false;
            LockMicroHud           = false;
            MicroHudPosition       = new(-1f, -1f);
        }
    }

    internal static int ClampTargetFPS(int fps) =>
        Math.Clamp(fps, MIN_TARGET_FPS, MAX_TARGET_FPS);

    internal static int ClampBackgroundDelaySeconds(int seconds) =>
        Math.Clamp(seconds, MIN_BACKGROUND_DELAY_SECONDS, MAX_BACKGROUND_DELAY_SECONDS);

    internal static int ClampMonitorRefreshHz(int refreshHz) =>
        Math.Clamp(refreshHz, MIN_MONITOR_REFRESH_HZ, MAX_MONITOR_REFRESH_HZ);

    internal static int NormalizeForegroundSetting
    (
        int sliderValue,
        int maxRefreshHz
    )
    {
        var clampedMax = ClampMonitorRefreshHz(maxRefreshHz);
        if (sliderValue <= 0)
        {
            return 0;
        }

        // 右端“无限制”持久化为哨兵值，避免更换更高刷新率显示器后意外按旧上限限帧。
        return sliderValue >= clampedMax
            ? UNLIMITED_FOREGROUND_MAX_SENTINEL
            : sliderValue;
    }

    #region 常量

    internal const int MIN_TARGET_FPS                   = 15;
    internal const int MAX_TARGET_FPS                   = 40;
    internal const int DEFAULT_TARGET_FPS               = 30;
    internal const int MIN_BACKGROUND_DELAY_SECONDS     = 0;
    internal const int MAX_BACKGROUND_DELAY_SECONDS     = 60;
    internal const int DEFAULT_BACKGROUND_DELAY_SECONDS = 15;
    internal const int DEFAULT_FOREGROUND_TARGET_FPS    = 0;
    internal const int UNLIMITED_FOREGROUND_MAX_SENTINEL = int.MaxValue;
    internal const int DEFAULT_MONITOR_REFRESH_HZ       = 60;
    internal const int MIN_MONITOR_REFRESH_HZ           = 30;
    internal const int MAX_MONITOR_REFRESH_HZ           = 1000;

    #endregion
}
