namespace OmniToolbox.TreePublic;

public sealed partial class HighResolutionUI
{
    public sealed class Settings
    {
        // 与 SelectedFontPackID 同步持久化，兼容旧配置中关闭自定义字体开关但保留选中项的迁移。
        public bool   EnableCustomFont;
        public string SelectedFontPackID = string.Empty;
        public uint?  SavedUIAssetType;

        internal void ResetToDefaults()
        {
            EnableCustomFont   = false;
            SelectedFontPackID = string.Empty;
        }
    }
}
