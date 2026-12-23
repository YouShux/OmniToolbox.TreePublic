using Newtonsoft.Json;

namespace OmniToolbox.TreePublic;

public sealed class AetheryteModelReplacementRule
{
    public AetheryteModelReplacementRule()
    {
    }

    public AetheryteModelReplacementRule
    (
        string sourceSharedGroupPath,
        string targetSharedGroupPath
    )
    {
        SourceSharedGroupPath = sourceSharedGroupPath;
        TargetSharedGroupPath = targetSharedGroupPath;
    }

    public uint SourceTerritoryID { get; set; }

    public uint SourceAetheryteRowID { get; set; }

    public bool Enabled { get; set; } = true;

    public string SourceSharedGroupPath { get; set; } = string.Empty;

    public string TargetSharedGroupPath { get; set; } = string.Empty;
}

public sealed record AetherytePreset
(
    uint   RowID,
    uint   TerritoryID,
    string Name,
    string TerritoryName,
    string SharedGroupPath
)
{
    [JsonIgnore]
    public string DisplayName => $"{Name} ({TerritoryName})";
}

public sealed record PresetScanResult
(
    IReadOnlyList<AetherytePreset> Presets,
    int                            AetheryteRows,
    int                            Territories,
    int                            BgFiles,
    int                            EventFiles,
    int                            AetheryteInstances,
    int                            SharedGroups,
    int                            PathMatches,
    int                            BoundMatches,
    int                            ScannedTerritories
)
{
    [JsonIgnore]
    public bool IsComplete => ScannedTerritories >= Territories;
}
