using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using OmniToolbox.IO;
using TreeTools.IO;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private readonly List<WaymarkPresetEntry> libraryPresets           = [];
    private readonly List<WaymarkPresetEntry> seenPresets              = [];
    private readonly Dictionary<uint, Guid>   selectedAutoPresetByZone = [];
    private readonly HashSet<string>          dismissedBuiltinKeys     = new(StringComparer.Ordinal);
    private bool                              storageLoaded;
    private int                               seededBuiltinPackVersion;
    private int                               builtinPackCount;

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
        selectedAutoPresetByZone.Clear();
        dismissedBuiltinKeys.Clear();
        seededBuiltinPackVersion = 0;

        var libraryFileExisted = LoadLibraryFile(out var migratedLibrary);
        LoadFileInto(SeenFilePath, static text =>
            JsonConvert.DeserializeObject<WaymarkSeenFile>(text, OmniJson.SerializerSettings)?.SeenPresets, seenPresets);

        _ = MergeBuiltinPresets(forceRestoreDismissed: false, out var mutatedByBuiltinPack);
        if ((mutatedByBuiltinPack || migratedLibrary) && libraryFileExisted)
            SaveLibrary();
    }

    internal int RestoreBuiltinPresets()
    {
        EnsureStorageLoaded();
        dismissedBuiltinKeys.Clear();
        var restored = MergeBuiltinPresets(forceRestoreDismissed: true, out var mutated);
        if (restored > 0 || mutated || !File.Exists(LibraryFilePath))
            SaveLibrary();
        return restored;
    }

    internal void SaveLibrary()
    {
        try
        {
            Directory.CreateDirectory(ModuleDirectory);
            var payload = new WaymarkLibraryFile
            {
                SchemaVersion            = STORAGE_SCHEMA_VERSION,
                BuiltinPackVersion       = seededBuiltinPackVersion,
                DismissedBuiltinKeys     = [.. dismissedBuiltinKeys],
                SelectedAutoPresetByZone = new(selectedAutoPresetByZone),
                Presets                  = libraryPresets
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
        var index = list.FindIndex(entry => entry.ID == presetID);
        if (index < 0)
            return false;

        var removedEntry = list[index];
        list.RemoveAt(index);

        if (fromSeen)
        {
            SaveSeen();
            return true;
        }

        if (removedEntry.BuiltinKey.Length > 0)
            dismissedBuiltinKeys.Add(removedEntry.BuiltinKey);

        foreach (var pair in selectedAutoPresetByZone.Where(pair => pair.Value == presetID).ToList())
            selectedAutoPresetByZone.Remove(pair.Key);

        SaveLibrary();
        return true;
    }

    internal WaymarkPresetEntry CreateBlankPresetForZone(ZoneOption zone)
    {
        EnsureStorageLoaded();
        var baseName = zone.DutyName.Length > 0
            ? zone.DutyName
            : OmniLoc.Get(this, "Feature.WaymarkManager.UnnamedPreset");
        var entry = new WaymarkPresetEntry
        {
            Name                     = baseName,
            ContentFinderConditionID = zone.ContentFinderConditionID,
            TerritoryTypeID          = zone.TerritoryTypeID,
            Category                 = zone.Category,
            Source                   = WaymarkSourceKind.Manual,
            UpdatedAtUTC             = DateTimeOffset.UtcNow,
            Trigger                  = new()
            {
                Enabled              = true,
                Kind                 = WaymarkTriggerKind.OnDutyStart,
                DelayMilliseconds    = DEFAULT_TRIGGER_DELAY_MS,
                SkipWhenMarkersExist = true
            }
        };
        return AddPreset(entry, insertFirst: true);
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

    internal static uint GetZoneKey(ushort conditionID, uint territoryID) =>
        conditionID != 0
            ? conditionID
            : territoryID != 0
                ? territoryID | 0x8000_0000u
                : 0u;

    internal bool HasAnyPresetForZone(ushort conditionID, uint territoryID)
    {
        EnsureStorageLoaded();
        if (conditionID == 0 && territoryID == 0)
            return false;

        for (var index = 0; index < libraryPresets.Count; index++)
        {
            if (MatchesZone(libraryPresets[index], conditionID, territoryID))
                return true;
        }

        return false;
    }

    internal List<WaymarkPresetEntry> GetDutyStartCandidates(ushort conditionID, uint territoryID)
    {
        EnsureStorageLoaded();
        var candidates = new List<WaymarkPresetEntry>();
        if (conditionID == 0 && territoryID == 0)
            return candidates;

        for (var index = 0; index < libraryPresets.Count; index++)
        {
            var preset = libraryPresets[index];
            if (preset.Trigger.Kind == WaymarkTriggerKind.OnDutyStart &&
                MatchesZone(preset, conditionID, territoryID))
                candidates.Add(preset);
        }

        return candidates;
    }

    internal Guid? GetSavedAutoPresetChoice(ushort conditionID, uint territoryID)
    {
        EnsureStorageLoaded();
        var key = GetZoneKey(conditionID, territoryID);
        return key != 0 && selectedAutoPresetByZone.TryGetValue(key, out var chosen) ? chosen : null;
    }

    internal WaymarkPresetEntry? ResolveEffectiveDutyStartPreset
    (
        ushort   conditionID,
        uint     territoryID,
        out bool disabledByUser,
        out bool usedImplicitFallback,
        out int  candidateCount
    )
    {
        disabledByUser       = false;
        usedImplicitFallback = false;

        var candidates = GetDutyStartCandidates(conditionID, territoryID);
        candidateCount = candidates.Count;
        if (candidateCount == 0)
            return null;

        var saved = GetSavedAutoPresetChoice(conditionID, territoryID);
        if (saved is { } chosenID)
        {
            if (chosenID == Guid.Empty)
            {
                disabledByUser = true;
                return null;
            }

            for (var index = 0; index < candidates.Count; index++)
            {
                if (candidates[index].ID == chosenID)
                    return candidates[index];
            }
        }

        usedImplicitFallback = candidateCount > 1;
        return candidates[0];
    }

    internal bool IsEffectiveDutyStartPreset(WaymarkPresetEntry preset)
    {
        if (preset.Trigger.Kind != WaymarkTriggerKind.OnDutyStart)
            return false;
        if (preset.ContentFinderConditionID == 0 && preset.TerritoryTypeID == 0)
            return false;

        var effective = ResolveEffectiveDutyStartPreset(
            preset.ContentFinderConditionID,
            preset.TerritoryTypeID,
            out _,
            out _,
            out _);
        return effective is not null && effective.ID == preset.ID;
    }

    internal void SetZoneAutoPreset(ushort conditionID, uint territoryID, Guid presetID)
    {
        EnsureStorageLoaded();
        var key = GetZoneKey(conditionID, territoryID);
        if (key == 0)
            return;

        selectedAutoPresetByZone[key] = presetID;
        if (presetID != Guid.Empty)
        {
            var preset = libraryPresets.Find(entry => entry.ID == presetID);
            if (preset is not null)
            {
                preset.Trigger.Kind    = WaymarkTriggerKind.OnDutyStart;
                preset.Trigger.Enabled = true;
            }
        }

        SaveLibrary();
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

    private bool LoadLibraryFile(out bool migrated)
    {
        migrated = false;
        if (!File.Exists(LibraryFilePath))
            return false;

        try
        {
            var text = File.ReadAllText(LibraryFilePath, Utf8NoBom);
            var loaded = JsonConvert.DeserializeObject<WaymarkLibraryFile>(text, OmniJson.SerializerSettings);
            if (loaded is null)
                return true;

            seededBuiltinPackVersion = loaded.BuiltinPackVersion;
            if (loaded.DismissedBuiltinKeys is not null)
            {
                foreach (var key in loaded.DismissedBuiltinKeys)
                {
                    if (!string.IsNullOrWhiteSpace(key))
                        dismissedBuiltinKeys.Add(key.Trim());
                }
            }

            if (loaded.SelectedAutoPresetByZone is not null)
            {
                foreach (var pair in loaded.SelectedAutoPresetByZone)
                {
                    if (pair.Key != 0)
                        selectedAutoPresetByZone[pair.Key] = pair.Value;
                }
            }

            if (loaded.Presets is not null)
            {
                foreach (var entry in loaded.Presets)
                {
                    if (entry is null)
                        continue;

                    if ((int)entry.Category == 1)
                        migrated = true;
                    entry.Normalize();
                    BackfillZoneMetadata(entry);
                    libraryPresets.Add(entry);
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Warning(ex, "[WaymarkManager] 读取标点预设库失败：{Path}", LibraryFilePath);
            return true;
        }
    }

    private int MergeBuiltinPresets(bool forceRestoreDismissed, out bool mutated)
    {
        mutated = false;
        var pack = LoadBuiltinWaymarkPack();
        if (pack is null || pack.Presets.Count == 0)
            return 0;

        builtinPackCount = pack.Presets.Count;
        var isPackUpgrade = seededBuiltinPackVersion < pack.PackVersion;
        if (!forceRestoreDismissed && !isPackUpgrade && libraryPresets.Count > 0)
            return 0;

        var packByKey = new Dictionary<string, WaymarkPresetEntry>(pack.Presets.Count, StringComparer.Ordinal);
        for (var index = 0; index < pack.Presets.Count; index++)
        {
            var entry = pack.Presets[index];
            if (entry is null)
                continue;

            entry.Normalize();
            if (entry.ActiveCount > 0 && entry.BuiltinKey.Length > 0)
                packByKey.TryAdd(entry.BuiltinKey, entry);
        }

        if (isPackUpgrade || forceRestoreDismissed)
        {
            for (var index = libraryPresets.Count - 1; index >= 0; index--)
            {
                var existing = libraryPresets[index];
                if (existing.BuiltinKey.Length == 0)
                    continue;

                if (packByKey.TryGetValue(existing.BuiltinKey, out var latest))
                {
                    if (SyncBuiltinMetadata(existing, latest))
                        mutated = true;
                    continue;
                }

                if (existing.Source == WaymarkSourceKind.BuiltIn)
                {
                    var removedID = existing.ID;
                    libraryPresets.RemoveAt(index);
                    foreach (var pair in selectedAutoPresetByZone.Where(pair => pair.Value == removedID).ToList())
                        selectedAutoPresetByZone.Remove(pair.Key);
                    mutated = true;
                }
            }
        }

        var existingKeys = new HashSet<string>(StringComparer.Ordinal);
        var existingIDs = new HashSet<Guid>();
        for (var index = 0; index < libraryPresets.Count; index++)
        {
            var existing = libraryPresets[index];
            existingIDs.Add(existing.ID);
            if (existing.BuiltinKey.Length > 0)
                existingKeys.Add(existing.BuiltinKey);
        }

        var added = 0;
        for (var index = 0; index < pack.Presets.Count; index++)
        {
            var entry = pack.Presets[index];
            if (entry is null || entry.ActiveCount == 0)
                continue;
            if (!forceRestoreDismissed && entry.BuiltinKey.Length > 0 && dismissedBuiltinKeys.Contains(entry.BuiltinKey))
                continue;
            if (existingIDs.Contains(entry.ID) || (entry.BuiltinKey.Length > 0 && existingKeys.Contains(entry.BuiltinKey)))
                continue;

            BackfillZoneMetadata(entry);
            libraryPresets.Add(entry);
            existingIDs.Add(entry.ID);
            if (entry.BuiltinKey.Length > 0)
                existingKeys.Add(entry.BuiltinKey);
            added++;
            mutated = true;
        }

        if (pack.PackVersion > seededBuiltinPackVersion)
        {
            seededBuiltinPackVersion = pack.PackVersion;
            mutated                  = true;
        }

        return added;
    }

    private static bool SyncBuiltinMetadata(WaymarkPresetEntry target, WaymarkPresetEntry source)
    {
        var changed = false;
        if (!string.Equals(target.Name, source.Name, StringComparison.Ordinal))
        {
            target.Name = source.Name;
            changed     = true;
        }

        if (target.Category != source.Category)
        {
            target.Category = source.Category;
            changed         = true;
        }

        if (target.ContentFinderConditionID != source.ContentFinderConditionID)
        {
            target.ContentFinderConditionID = source.ContentFinderConditionID;
            changed                         = true;
        }

        if (target.TerritoryTypeID != source.TerritoryTypeID)
        {
            target.TerritoryTypeID = source.TerritoryTypeID;
            changed                = true;
        }

        if (!target.Tags.SequenceEqual(source.Tags, StringComparer.Ordinal))
        {
            target.Tags = [.. source.Tags];
            changed     = true;
        }

        return changed;
    }

    private static BuiltinWaymarkPack? LoadBuiltinWaymarkPack()
    {
        try
        {
            using var stream = typeof(WaymarkManager).Assembly.GetManifestResourceStream(BUILTIN_WAYMARKS_RESOURCE);
            if (stream is null)
                return null;

            using var gzip = new GZipStream(stream, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Utf8NoBom);
            return JsonConvert.DeserializeObject<BuiltinWaymarkPack>(reader.ReadToEnd(), OmniJson.SerializerSettings);
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Warning(ex, "[WaymarkManager] 加载内置场景标记预设失败。");
            return null;
        }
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
