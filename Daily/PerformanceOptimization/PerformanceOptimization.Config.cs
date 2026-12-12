namespace OmniToolbox.TreePublic;

public sealed partial class PerformanceOptimization
{
    public sealed class Settings
    {
#if DEBUG
        public bool DebugLogging;
#endif

        internal void ResetToDefaults()
        {
#if DEBUG
            DebugLogging = false;
#endif
        }
    }
}
