using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OmniToolbox.IO;
using TreeTools.IO;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager
{
    private static readonly string[] JSONSlotKeys = ["A", "B", "C", "D", "One", "Two", "Three", "Four"];

    private static readonly Regex TriggerChatLogPattern = new(
        @"ChatLog\s+00:[0-9A-Fa-f]{3,4}::(?<text>.+)$",
        RegexOptions.CultureInvariant);

    private static readonly Regex DutyStartTextPattern = new(
        @"任务开始|任務開始|has begun",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal ImportResult ImportFromText(string rawText, bool enableImportedTriggers)
    {
        EnsureStorageLoaded();
        var trimmed = (rawText ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return new(0, 0, OmniLoc.Get(this, "Feature.WaymarkManager.Import.Empty"));

        try
        {
            List<WaymarkPresetEntry> parsed = trimmed[0] == '<'
                ? ParseTriggernometryXML(trimmed, enableImportedTriggers)
                : ParseOmniJSON(trimmed, enableImportedTriggers);

            if (parsed.Count == 0)
                return new(0, 0, OmniLoc.Get(this, "Feature.WaymarkManager.Import.NoValidEntries"));

            var importedCount = 0;
            var skippedCount = 0;
            foreach (var entry in parsed)
            {
                entry.Normalize();
                if (entry.ActiveCount == 0)
                {
                    skippedCount++;
                    continue;
                }

                if (ContainsEquivalentPreset(libraryPresets, entry.ContentFinderConditionID, entry.TerritoryTypeID, entry.Points) &&
                    libraryPresets.Any(existing =>
                        MatchesZone(existing, entry.ContentFinderConditionID, entry.TerritoryTypeID) &&
                        string.Equals(existing.Name, entry.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    skippedCount++;
                    continue;
                }

                libraryPresets.Insert(0, entry);
                importedCount++;
            }

            if (importedCount > 0)
                SaveLibrary();

            return new(importedCount, skippedCount, string.Empty);
        }
        catch (Exception ex) when (ex is XmlException or JsonException or InvalidDataException)
        {
            return new(0, 0, ex.Message);
        }
    }

    internal ImportResult ImportFromFile(string path, bool enableImportedTriggers)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new(0, 0, OmniLoc.Get(this, "Feature.WaymarkManager.Import.FileNotFound"));

        try
        {
            var info = new FileInfo(path);
            if (info.Length > MAX_IMPORT_FILE_BYTES)
                return new(0, 0, OmniLoc.Get(this, "Feature.WaymarkManager.Import.FileTooLarge"));

            var content = File.ReadAllText(path, Utf8NoBom);
            return ImportFromText(content, enableImportedTriggers);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(0, 0, ex.Message);
        }
    }

    internal string ExportSinglePresetJSON(WaymarkPresetEntry preset)
    {
        var root = new JObject
        {
            ["Name"]                     = preset.Name,
            ["MapID"]                    = preset.ContentFinderConditionID,
            ["ContentFinderConditionID"] = preset.ContentFinderConditionID,
            ["TerritoryTypeID"]          = preset.TerritoryTypeID,
            ["Category"]                 = preset.Category.ToString()
        };

        if (preset.Tags.Count > 0)
            root["Tags"] = new JArray(preset.Tags);

        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var point = index < preset.Points.Length ? preset.Points[index] : new();
            root[JSONSlotKeys[index]] = new JObject
            {
                ["X"]      = MathF.Round(point.X, 4),
                ["Y"]      = MathF.Round(point.Y, 4),
                ["Z"]      = MathF.Round(point.Z, 4),
                ["ID"]     = index,
                ["Active"] = point.Active
            };
        }

        if (preset.Trigger.Enabled || preset.Trigger.ChatPattern.Length > 0)
            root["Trigger"] = JObject.FromObject(preset.Trigger, JsonSerializer.Create(OmniJson.SerializerSettings));

        return root.ToString(Newtonsoft.Json.Formatting.None);
    }

    internal bool TryExportLibraryToFile(out string outputPath)
    {
        EnsureStorageLoaded();
        outputPath = string.Empty;
        try
        {
            Directory.CreateDirectory(ExportsDirectory);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var fileName = PathHelper.SanitizeFileName($"OmniWaymarks-{stamp}.json", "OmniWaymarks.json", trim: false);
            outputPath = Path.Combine(ExportsDirectory, fileName);
            var payload = new WaymarkLibraryFile
            {
                SchemaVersion = STORAGE_SCHEMA_VERSION,
                Presets       = libraryPresets
            };
            var json = JsonConvert.SerializeObject(payload, OmniJson.SerializerSettings);
            AtomicFile.WriteAllBytes(outputPath, Utf8NoBom.GetBytes(json));
            return true;
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Warning(ex, "[WaymarkManager] 导出预设库失败。");
            return false;
        }
    }

    private List<WaymarkPresetEntry> ParseOmniJSON(string json, bool enableImportedTriggers)
    {
        var results = new List<WaymarkPresetEntry>();
        var token = JToken.Parse(json);

        if (token is JObject rootObj && rootObj["Presets"] is JArray presetsArray)
        {
            foreach (var item in presetsArray)
            {
                if (item is JObject presetObj &&
                    TryParsePresetObject(presetObj, WaymarkSourceKind.ImportedJSON, enableImportedTriggers, allowNameZoneFallback: true, out var entry))
                    results.Add(entry);
            }

            return results;
        }

        if (token is JArray array)
        {
            foreach (var item in array)
            {
                if (item is JObject presetObj &&
                    TryParsePresetObject(presetObj, WaymarkSourceKind.ImportedJSON, enableImportedTriggers, allowNameZoneFallback: true, out var entry))
                    results.Add(entry);
            }

            return results;
        }

        if (token is JObject singleObj &&
            TryParsePresetObject(singleObj, WaymarkSourceKind.ImportedJSON, enableImportedTriggers, allowNameZoneFallback: true, out var single))
            results.Add(single);

        return results;
    }

    private List<WaymarkPresetEntry> ParseTriggernometryXML(string xmlText, bool enableImportedTriggers)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver   = null
        };
        using var stringReader = new StringReader(xmlText);
        using var xmlReader = XmlReader.Create(stringReader, settings);
        var document = XDocument.Load(xmlReader);

        var results = new List<WaymarkPresetEntry>();
        var root = document.Root;
        if (root is null)
            return results;

        foreach (var exportedFolder in root.Elements("ExportedFolder"))
            WalkTriggernometryFolder(exportedFolder, null, null, null, enableImportedTriggers, results);

        foreach (var folder in root.Elements("Folder"))
            WalkTriggernometryFolder(folder, null, null, null, enableImportedTriggers, results);

        return results;
    }

    private void WalkTriggernometryFolder
    (
        XElement                 folder,
        WaymarkCategory?         inheritedCategory,
        string?                  inheritedZoneFilter,
        string?                  inheritedFolderName,
        bool                     enableImportedTriggers,
        List<WaymarkPresetEntry> results
    )
    {
        var folderName = (string?)folder.Attribute("Name") ?? inheritedFolderName;
        var zoneFilter = (string?)folder.Attribute("ZoneFilterRegularExpression");
        if (string.IsNullOrWhiteSpace(zoneFilter))
            zoneFilter = inheritedZoneFilter;

        var category = InferCategoryFromFolderName(folderName) ?? inheritedCategory;

        var triggersElement = folder.Element("Triggers");
        if (triggersElement is not null)
        {
            foreach (var trigger in triggersElement.Elements("Trigger"))
            {
                var triggerName = (string?)trigger.Attribute("Name") ?? string.Empty;
                var triggerRegex = (string?)trigger.Attribute("RegularExpression") ?? string.Empty;
                var actionsElement = trigger.Element("Actions");
                if (actionsElement is null)
                    continue;

                foreach (var action in actionsElement.Elements("Action"))
                {
                    var callbackName = (string?)action.Attribute("NamedCallbackName");
                    if (!string.Equals(callbackName, "place", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var paramJSON = (string?)action.Attribute("NamedCallbackParam");
                    if (string.IsNullOrWhiteSpace(paramJSON))
                        continue;

                    JObject payload;
                    try
                    {
                        payload = JObject.Parse(paramJSON);
                    }
                    catch (JsonException)
                    {
                        continue;
                    }

                    if (!TryParsePresetObject(payload, WaymarkSourceKind.ImportedXML, enableImportedTriggers, allowNameZoneFallback: false, out var entry))
                        continue;

                    ApplyXMLContextMetadata(entry, category, zoneFilter, folderName, triggerName, triggerRegex, enableImportedTriggers);
                    results.Add(entry);
                }
            }
        }

        var foldersElement = folder.Element("Folders");
        if (foldersElement is not null)
        {
            foreach (var child in foldersElement.Elements("Folder"))
                WalkTriggernometryFolder(child, category, zoneFilter, folderName, enableImportedTriggers, results);
        }
    }

    private void ApplyXMLContextMetadata
    (
        WaymarkPresetEntry entry,
        WaymarkCategory?   folderCategory,
        string?            zoneFilter,
        string?            folderName,
        string             triggerName,
        string             triggerRegex,
        bool               enableImportedTriggers
    )
    {
        if (entry.ContentFinderConditionID == 0)
        {
            var resolvedByContext = zoneCatalog.TryResolveByName(zoneFilter, out var matched) ||
                                    zoneCatalog.TryResolveByName(folderName, out matched);
            if (resolvedByContext || zoneCatalog.TryResolveByName(entry.Name, out matched))
            {
                entry.ContentFinderConditionID = matched.ContentFinderConditionID;
                entry.TerritoryTypeID          = matched.TerritoryTypeID;
                if (matched.Category != WaymarkCategory.Other)
                    entry.Category = matched.Category;

                // 若 XML 中预设名称误填为其他副本名，改用目录/区域筛选对应的准确副本名。
                if (resolvedByContext &&
                    zoneCatalog.TryResolveByName(entry.Name, out var nameZone) &&
                    nameZone.ContentFinderConditionID != matched.ContentFinderConditionID)
                    entry.Name = matched.DutyName;
            }
        }

        if (entry.Category == WaymarkCategory.Other && folderCategory is { } category)
            entry.Category = category;

        if (!string.IsNullOrWhiteSpace(triggerName) &&
            !triggerName.Equals("设置场地标点", StringComparison.Ordinal) &&
            !entry.Name.Contains(triggerName, StringComparison.OrdinalIgnoreCase))
        {
            entry.Name = $"{entry.Name} ({triggerName})";
        }

        var rule = ParseXMLTriggerRule(triggerRegex, enableImportedTriggers);
        entry.Trigger = rule;
    }

    private static WaymarkTriggerRule ParseXMLTriggerRule(string triggerRegex, bool enabled)
    {
        var trimmed = triggerRegex.Trim();
        if (trimmed.Length == 0 || DutyStartTextPattern.IsMatch(trimmed))
        {
            return new()
            {
                Enabled              = enabled,
                Kind                 = WaymarkTriggerKind.OnDutyStart,
                DelayMilliseconds    = DEFAULT_TRIGGER_DELAY_MS,
                SkipWhenMarkersExist = true
            };
        }

        var match = TriggerChatLogPattern.Match(trimmed);
        var chatPattern = match.Success
            ? match.Groups["text"].Value.TrimEnd('$').Trim()
            : trimmed.Trim('^', '$').Trim();

        return new()
        {
            Enabled              = enabled,
            Kind                 = WaymarkTriggerKind.OnChatRegex,
            ChatPattern          = chatPattern,
            DelayMilliseconds    = 500,
            SkipWhenMarkersExist = false
        };
    }

    private bool TryParsePresetObject
    (
        JObject                obj,
        WaymarkSourceKind      sourceKind,
        bool                   enableImportedTriggers,
        bool                   allowNameZoneFallback,
        out WaymarkPresetEntry entry
    )
    {
        entry = new();
        var points = CreateEmptyPoints();
        var activeCount = 0;

        if (obj["Points"] is JArray pointsArray && pointsArray.Count > 0)
        {
            for (var index = 0; index < WAYMARK_COUNT && index < pointsArray.Count; index++)
            {
                if (pointsArray[index] is JObject ptObj && TryReadPoint(ptObj, out var pt))
                {
                    points[index] = pt;
                    if (pt.Active)
                        activeCount++;
                }
            }
        }
        else
        {
            // 按键名（A..Four）绑定槽位，忽略异常或全 0 的外部 ID 字段。
            for (var index = 0; index < WAYMARK_COUNT; index++)
            {
                if (obj[JSONSlotKeys[index]] is JObject ptObj && TryReadPoint(ptObj, out var pt))
                {
                    points[index] = pt;
                    if (pt.Active)
                        activeCount++;
                }
            }
        }

        if (activeCount == 0)
            return false;

        var name = obj["Name"]?.Value<string>()?.Trim() ?? string.Empty;
        var conditionID = ReadUShort(obj["ContentFinderConditionID"]) is > 0 and var cfc
            ? cfc
            : ReadUShort(obj["MapID"]);
        var territoryID = ReadUInt(obj["TerritoryTypeID"]);
        var category = WaymarkCategory.Other;

        if (obj["Category"]?.Value<string>() is { Length: > 0 } catText)
        {
            if (catText.Equals("Savage", StringComparison.OrdinalIgnoreCase))
                category = WaymarkCategory.Raid;
            else if (Enum.TryParse<WaymarkCategory>(catText, true, out var parsedCategory) && Enum.IsDefined(parsedCategory))
                category = parsedCategory;
        }

        if (conditionID != 0 && zoneCatalog.TryResolveByConditionID(conditionID, out var byCondition))
        {
            if (territoryID == 0)
                territoryID = byCondition.TerritoryTypeID;
            if (category == WaymarkCategory.Other)
                category = byCondition.Category;
        }
        else if (territoryID != 0 && zoneCatalog.TryResolveByTerritoryID(territoryID, out var byTerritory))
        {
            if (conditionID == 0)
                conditionID = byTerritory.ContentFinderConditionID;
            if (category == WaymarkCategory.Other)
                category = byTerritory.Category;
        }
        else if (allowNameZoneFallback && conditionID == 0 && name.Length > 0 && zoneCatalog.TryResolveByName(name, out var byName))
        {
            conditionID = byName.ContentFinderConditionID;
            territoryID = byName.TerritoryTypeID;
            if (category == WaymarkCategory.Other)
                category = byName.Category;
        }

        var tags = new List<string>();
        if (obj["Tags"] is JArray tagArray)
        {
            foreach (var tagToken in tagArray)
            {
                var tag = tagToken.Value<string>()?.Trim();
                if (!string.IsNullOrEmpty(tag))
                    tags.Add(tag);
            }
        }

        var trigger = new WaymarkTriggerRule();
        if (obj["Trigger"] is JObject triggerObj)
        {
            trigger = triggerObj.ToObject<WaymarkTriggerRule>(JsonSerializer.Create(OmniJson.SerializerSettings)) ?? new();
            trigger.Normalize();
            if (!enableImportedTriggers)
                trigger.Enabled = false;
        }

        entry = new WaymarkPresetEntry
        {
            ID                       = Guid.NewGuid(),
            Name                     = name.Length > 0 ? name : OmniLoc.Get(this, "Feature.WaymarkManager.UnnamedPreset"),
            ContentFinderConditionID = conditionID,
            TerritoryTypeID          = territoryID,
            Category                 = category,
            Tags                     = tags,
            Points                   = points,
            Source                   = sourceKind,
            UpdatedAtUTC             = DateTimeOffset.UtcNow,
            Trigger                  = trigger
        };
        entry.Normalize();
        return true;
    }

    private static bool TryReadPoint(JObject obj, out WaymarkPoint point)
    {
        point = new();
        var active = ReadBool(obj["Active"]);
        if (!active)
            return true;

        if (!TryReadFloat(obj["X"], out var x) ||
            !TryReadFloat(obj["Y"], out var y) ||
            !TryReadFloat(obj["Z"], out var z))
            return false;

        point = new()
        {
            X      = x,
            Y      = y,
            Z      = z,
            Active = true
        };
        return true;
    }

    private static bool TryReadFloat(JToken? token, out float value)
    {
        value = 0f;
        if (token is null || token.Type == JTokenType.Null)
            return false;

        if (token.Type is JTokenType.Float or JTokenType.Integer)
        {
            value = token.Value<float>();
            return float.IsFinite(value);
        }

        // 兼容部分自动标点 XML 中以字符串保存的浮点坐标（如 "5.35"）。
        if (token.Type == JTokenType.String &&
            float.TryParse(token.Value<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            float.IsFinite(value))
            return true;

        return false;
    }

    private static bool ReadBool(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null)
            return false;
        if (token.Type == JTokenType.Boolean)
            return token.Value<bool>();
        if (token.Type == JTokenType.Integer)
            return token.Value<int>() != 0;
        if (token.Type == JTokenType.String)
            return bool.TryParse(token.Value<string>(), out var parsed) && parsed;
        return false;
    }

    private static ushort ReadUShort(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null)
            return 0;
        if (token.Type == JTokenType.Integer)
        {
            var raw = token.Value<long>();
            return raw is > 0 and <= ushort.MaxValue ? (ushort)raw : (ushort)0;
        }

        return token.Type == JTokenType.String &&
               ushort.TryParse(token.Value<string>(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : (ushort)0;
    }

    private static uint ReadUInt(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null)
            return 0;
        if (token.Type == JTokenType.Integer)
        {
            var raw = token.Value<long>();
            return raw is > 0 and <= uint.MaxValue ? (uint)raw : 0u;
        }

        return token.Type == JTokenType.String &&
               uint.TryParse(token.Value<string>(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0u;
    }

    private static WaymarkCategory? InferCategoryFromFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        if (name.Contains("绝境", StringComparison.Ordinal) || name.Contains("絕境", StringComparison.Ordinal))
            return WaymarkCategory.Ultimate;
        if (name.Contains("异闻", StringComparison.Ordinal) || name.Contains("異聞", StringComparison.Ordinal) ||
            name.Contains("特殊迷宫", StringComparison.Ordinal))
            return WaymarkCategory.Criterion;
        if (name.Contains("零式", StringComparison.Ordinal) ||
            name.Contains("大型副本", StringComparison.Ordinal) ||
            name.Contains("大型任务", StringComparison.Ordinal))
            return WaymarkCategory.Raid;
        if (name.Contains("讨伐", StringComparison.Ordinal) || name.Contains("歼殛", StringComparison.Ordinal) ||
            name.Contains("幻巧", StringComparison.Ordinal))
            return WaymarkCategory.Extreme;

        return null;
    }
}
