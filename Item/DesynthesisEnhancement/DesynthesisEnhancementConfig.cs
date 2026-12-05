namespace OmniToolbox.TreePublic;

public sealed class DesynthesisEnhancementConfig
{
    public bool SkipHQ { get; set; } = true;

    public bool ConfirmWhenManual { get; set; }

    public bool GuaranteeNQ { get; set; }

    public bool ShowTooltipText { get; set; } = true;

    public bool LockGearsetItems { get; set; } = true;

    public bool SkipExcludedItems { get; set; } = true;
}
