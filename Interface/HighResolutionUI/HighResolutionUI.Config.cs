namespace OmniToolbox.TreePublic;

public sealed partial class HighResolutionUI
{
    public sealed class Settings
    {
        public bool   ExcludeNamePlate;
        public bool   EnableCustomFont;
        public string SelectedFontPackID = string.Empty;
        public uint?  SavedUIAssetType;

        internal void ResetToDefaults()
        {
            ExcludeNamePlate   = false;
            EnableCustomFont   = false;
            SelectedFontPackID = string.Empty;
        }
    }
}
