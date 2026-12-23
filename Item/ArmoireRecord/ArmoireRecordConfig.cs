using OmniToolbox.Items;

namespace OmniToolbox.TreePublic;

public sealed class ArmoireRecordConfig
{
    public bool CheckOnCabinetOpen { get; set; } = true;

    public bool ExcludeDyedItems { get; set; } = true;

    public bool ScanBackpack { get; set; } = true;

    public bool ScanArmory { get; set; } = true;

    public bool ScanSaddlebag { get; set; } = true;

    public bool ScanRetainers { get; set; } = true;

    public bool ScanFreeCompanyChest { get; set; } = true;

    public bool ScanGlamourDresser { get; set; } = true;

    public bool ScanGearsets { get; set; }

    public bool ScanDyedItems { get; set; } = true;

    public bool ExcludeGearsetItems { get; set; } = true;

    public ItemInventoryLocation ExcludedLocations { get; set; } = ItemInventoryLocation.Armory;
}
