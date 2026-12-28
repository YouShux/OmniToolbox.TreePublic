using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using OmniToolbox.IO;
using TreeTools.IO;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private readonly List<WaymarkPresetEntry> libraryPresets = [];
    private readonly List<WaymarkPresetEntry> seenPresets    = [];
    private bool                              storageLoaded;

    private string ModuleDirectory => OmniStoragePaths.GetTreeHouseModuleDirectory(
        DalamudServices.PluginInterface.GetPluginConfigDirectory(),
        nameof(WaymarkManager));

    private string ExportsDirectory => OmniStoragePaths.GetTreeHouseModuleExportsDirectory(
        DalamudServices.PluginInterface.GetPluginConfigDirectory(),
        nameof(WaymarkManager));

    private string LibraryFilePath => Path.Combine(ModuleDirectory, LIBRARY_FILE_NAME);

    private string SeenFilePath => Path.Combine(ModuleDirectory, SEEN_FILE_NAME);

    internal void EnsureStorageLoaded()
    {
        if (storageLoaded)
            return;

        storageLoaded = true;
        libraryPresets.Clear();
        seenPresets.Clear();

        LoadFileInto(LibraryFilePath, static text =>
            JsonConvert.DeserializeObject<WaymarkLibraryFile>(text, OmniJson.SerializerSettings)?.Presets, libraryPresets);
        LoadFileInto(SeenFilePath, static text =>
            JsonConvert.DeserializeObject<WaymarkSeenFile>(text, OmniJson.SerializerSettings)?.SeenPresets, seenPresets);
    }

    internal void SaveLibrary()
    {
        try
        {
            Directory.CreateDirectory(ModuleDirectory);
            var payload = new WaymarkLibraryFile
            {
                SchemaVersion = STORAGE_SCHEMA_VERSION,
                Presets       = libraryPresets
            };
            var json = JsonConvert.SerializeObject(payload, OmniJson.SerializerSettings);
            AtomicFile.WriteAllBytes(LibraryFilePath, Utf8NoBom.GetBytes(json));
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Warning(ex, "[WaymarkManager] 保存预设库失败：{Path}", LibraryFilePath);
        }
    }

    internal void SaveSeen()
    {
        try
        {
            Directory.CreateDirectory(ModuleDirectory);
            var payload = new WaymarkSeenFile
            {
                SchemaVersion = STORAGE_SCHEMA_VERSION,
                SeenPresets   = seenPresets
            };
            var json = JsonConvert.SerializeObject(payload, OmniJson.SerializerSettings);
            AtomicFile.WriteAllBytes(SeenFilePath, Utf8NoBom.GetBytes(json));
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Warning(ex, "[WaymarkManager] 保存最近见过标点失败：{Path}", SeenFilePath);
        }
    }

    internal WaymarkPresetEntry AddPreset(WaymarkPresetEntry entry, bool insertFirst = true)
    {
        EnsureStorageLoaded();
        entry.Normalize();
        if (entry.Name.Length == 0)
            entry.Name = OmniLoc.Get(this, "Feature.WaymarkManager.UnnamedPreset");

        entry.UpdatedAtUTC = DateTimeOffset.UtcNow;
        if (insertFirst)
            libraryPresets.Insert(0, entry);
        else
            libraryPresets.Add(entry);

        SaveLibrary();
        return entry;
    }

    internal bool RemovePreset(Guid presetID, bool fromSeen)
    {
        EnsureStorageLoaded();
        var list = fromSeen ? seenPresets : libraryPresets;
        var removed = list.RemoveAll(entry => entry.ID == presetID) > 0;
        if (!removed)
            return false;

        if (fromSeen)
            SaveSeen();
        else
            SaveLibrary();
        return true;
    }

    internal WaymarkPresetEntry? PromoteSeenPreset(Guid seenID)
    {
        EnsureStorageLoaded();
        var index = seenPresets.FindIndex(entry => entry.ID == seenID);
        if (index < 0)
            return null;

        var promoted = seenPresets[index].Clone();
        promoted.ID           = Guid.NewGuid();
        promoted.Source       = WaymarkSourceKind.Manual;
        promoted.UpdatedAtUTC = DateTimeOffset.UtcNow;
        seenPresets.RemoveAt(index);

        libraryPresets.Insert(0, promoted);
        SaveSeen();
        SaveLibrary();
        return promoted;
    }

    internal bool TryCaptureCurrentToLibrary(string? customName, out WaymarkPresetEntry? captured)
    {
        captured = null;
        EnsureStorageLoaded();
        if (!TryReadCurrentFieldMarkers(out var points, out var activeCount) || activeCount == 0)
            return false;

        var zone = zoneCatalog.GetCurrentZone();
        var name = string.IsNullOrWhiteSpace(customName)
            ? BuildCapturePresetName(zone.DutyName, OmniLoc.Get(this, "Feature.WaymarkManager.Source.Manual"))
            : customName.Trim();

        var entry = new WaymarkPresetEntry
        {
            Name                     = name,
            ContentFinderConditionID = zone.ContentFinderConditionID,
            TerritoryTypeID          = zone.TerritoryTypeID,
            Category                 = zone.Category,
            Points                   = points,
            Source                   = WaymarkSourceKind.Manual,
            UpdatedAtUTC             = DateTimeOffset.UtcNow
        };
        captured = AddPreset(entry, insertFirst: true);
        return true;
    }

    internal bool TryRecordSeenPreset(WaymarkPoint[] points, ZoneOption zone)
    {
        EnsureStorageLoaded();
        if (zone.ContentFinderConditionID == 0 && zone.TerritoryTypeID == 0)
            return false;

        if (ContainsEquivalentPreset(libraryPresets, zone.ContentFinderConditionID, zone.TerritoryTypeID, points))
            return false;

        // 同一副本内若已存在等价标点，更新时间戳并移至顶部，不重复堆积。
        seenPresets.RemoveAll(existing =>
            MatchesZone(existing, zone.ContentFinderConditionID, zone.TerritoryTypeID) &&
            ArePointsEquivalent(existing.Points, points));

        var entry = new WaymarkPresetEntry
        {
            Name                     = BuildCapturePresetName(zone.DutyName, OmniLoc.Get(this, "Feature.WaymarkManager.Source.AutoCaptured")),
            ContentFinderConditionID = zone.ContentFinderConditionID,
            TerritoryTypeID          = zone.TerritoryTypeID,
            Category                 = zone.Category,
            Points                   = ClonePoints(points),
            Source                   = WaymarkSourceKind.AutoCaptured,
            UpdatedAtUTC             = DateTimeOffset.UtcNow
        };
        entry.Normalize();
        seenPresets.Insert(0, entry);

        EnforceSeenLimits(zone.ContentFinderConditionID, zone.TerritoryTypeID);
        SaveSeen();
        return true;
    }

    internal WaymarkPresetEntry? FindPresetByName(string query, ushort preferredConditionID, uint preferredTerritoryID)
    {
        EnsureStorageLoaded();
        var trimmed = query.Trim();
        if (trimmed.Length == 0)
            return null;

        WaymarkPresetEntry? fallback = null;
        for (var index = 0; index < libraryPresets.Count; index++)
        {
            var preset = libraryPresets[index];
            if (!string.Equals(preset.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                continue;

            if (MatchesZone(preset, preferredConditionID, preferredTerritoryID))
                return preset;
            fallback ??= preset;
        }

        if (fallback is not null)
            return fallback;

        for (var index = 0; index < libraryPresets.Count; index++)
        {
            var preset = libraryPresets[index];
            if (!preset.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                continue;

            if (MatchesZone(preset, preferredConditionID, preferredTerritoryID))
                return preset;
            fallback ??= preset;
        }

        return fallback;
    }

    internal static bool MatchesZone
    (
        WaymarkPresetEntry preset,
        ushort             conditionID,
        uint               territoryID
    )
    {
        if (conditionID != 0 && preset.ContentFinderConditionID != 0)
            return preset.ContentFinderConditionID == conditionID;
        if (territoryID != 0 && preset.TerritoryTypeID != 0)
            return preset.TerritoryTypeID == territoryID;
        return conditionID == 0 && territoryID == 0 &&
               preset.ContentFinderConditionID == 0 && preset.TerritoryTypeID == 0;
    }

    internal static bool ArePointsEquivalent(WaymarkPoint[] left, WaymarkPoint[] right)
    {
        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var a = index < left.Length ? left[index] : null;
            var b = index < right.Length ? right[index] : null;
            var aActive = a is { Active: true };
            var bActive = b is { Active: true };
            if (aActive != bActive)
                return false;
            if (!aActive)
                continue;

            if (MathF.Abs(a!.X - b!.X) > EQUIVALENT_COORD_TOLERANCE ||
                MathF.Abs(a.Y - b.Y) > EQUIVALENT_COORD_TOLERANCE ||
                MathF.Abs(a.Z - b.Z) > EQUIVALENT_COORD_TOLERANCE)
                return false;
        }

        return true;
    }

    private void LoadFileInto
    (
        string                                    path,
        Func<string, List<WaymarkPresetEntry>?>   deserialize,
        List<WaymarkPresetEntry>                  destination
    )
    {
        if (!File.Exists(path))
            return;

        try
        {
            var text = File.ReadAllText(path, Utf8NoBom);
            var loaded = deserialize(text);
            if (loaded is null)
                return;

            foreach (var entry in loaded)
            {
                if (entry is null)
                    continue;

                entry.Normalize();
                BackfillZoneMetadata(entry);
                destination.Add(entry);
            }
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Warning(ex, "[WaymarkManager] 读取标点数据失败：{Path}", path);
        }
    }

    private void BackfillZoneMetadata(WaymarkPresetEntry entry)
    {
        if (entry.ContentFinderConditionID != 0 && zoneCatalog.TryResolveByConditionID(entry.ContentFinderConditionID, out var byCondition))
        {
            if (entry.TerritoryTypeID == 0)
                entry.TerritoryTypeID = byCondition.TerritoryTypeID;
            if (entry.Category == WaymarkCategory.Other && byCondition.Category != WaymarkCategory.Other)
                entry.Category = byCondition.Category;
            return;
        }

        if (entry.TerritoryTypeID != 0 && zoneCatalog.TryResolveByTerritoryID(entry.TerritoryTypeID, out var byTerritory))
        {
            if (entry.ContentFinderConditionID == 0)
                entry.ContentFinderConditionID = byTerritory.ContentFinderConditionID;
            if (entry.Category == WaymarkCategory.Other && byTerritory.Category != WaymarkCategory.Other)
                entry.Category = byTerritory.Category;
        }
    }

    private void EnforceSeenLimits(ushort conditionID, uint territoryID)
    {
        var countForZone = 0;
        for (var index = 0; index < seenPresets.Count; index++)
        {
            if (!MatchesZone(seenPresets[index], conditionID, territoryID))
                continue;

            countForZone++;
            if (countForZone > MAX_SEEN_PER_ZONE)
            {
                seenPresets.RemoveAt(index);
                index--;
            }
        }

        if (seenPresets.Count > MAX_SEEN_TOTAL)
            seenPresets.RemoveRange(MAX_SEEN_TOTAL, seenPresets.Count - MAX_SEEN_TOTAL);
    }

    private static bool ContainsEquivalentPreset
    (
        List<WaymarkPresetEntry> presets,
        ushort                   conditionID,
        uint                     territoryID,
        WaymarkPoint[]           points
    )
    {
        for (var index = 0; index < presets.Count; index++)
        {
            var preset = presets[index];
            if (MatchesZone(preset, conditionID, territoryID) && ArePointsEquivalent(preset.Points, points))
                return true;
        }

        return false;
    }

    private static WaymarkPoint[] ClonePoints(WaymarkPoint[] source)
    {
        var clone = CreateEmptyPoints();
        for (var index = 0; index < WAYMARK_COUNT && index < source.Length; index++)
            clone[index] = source[index].Clone();
        return clone;
    }

    private static string BuildCapturePresetName(string zoneName, string suffix)
    {
        var stamp = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(zoneName)
            ? $"{suffix} {stamp}"
            : $"{zoneName} · {suffix} {stamp}";
    }
}
