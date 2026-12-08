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
        public PowerSaveMode Mode                  = PowerSaveMode.Disable3DRender;
        public int           TargetFPS             = DEFAULT_TARGET_FPS;
        public bool          PauseDuringLoading    = true;
        public bool          ShowBlackScreenNotice = true;

        internal int ResolveTargetFPS() => ClampTargetFPS(TargetFPS);

        internal void ResetToDefaults()
        {
            Mode                  = PowerSaveMode.Disable3DRender;
            TargetFPS             = DEFAULT_TARGET_FPS;
            PauseDuringLoading    = true;
            ShowBlackScreenNotice = true;
        }
    }

    internal static int ClampTargetFPS(int fps) =>
        Math.Clamp(fps, MIN_TARGET_FPS, MAX_TARGET_FPS);

    #region 常量

    internal const int MIN_TARGET_FPS     = 15;
    internal const int MAX_TARGET_FPS     = 40;
    internal const int DEFAULT_TARGET_FPS = 30;

    #endregion
}
