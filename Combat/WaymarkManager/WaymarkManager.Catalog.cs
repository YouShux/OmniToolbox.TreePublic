using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using TreeTools.Text;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager
{
    internal sealed class ZoneCatalog
    {
        private readonly List<ZoneOption>                options          = [];
        private readonly Dictionary<ushort, ZoneOption>  byConditionID    = [];
        private readonly Dictionary<uint, ZoneOption>    byTerritoryID    = [];
        private readonly Dictionary<string, ZoneOption>  byNormalizedName = new(StringComparer.OrdinalIgnoreCase);
        private long                                     loadedRevision   = -1;

        public IReadOnlyList<ZoneOption> Options
        {
            get
            {
                EnsureLoaded();
                return options;
            }
        }

        public ZoneOption GetCurrentZone()
        {
            EnsureLoaded();
            var territoryID = GameState.TerritoryType;
            var conditionID = (ushort)GameState.ContentFinderCondition;

            if (conditionID != 0 && byConditionID.TryGetValue(conditionID, out var byCondition))
                return byCondition;
            if (territoryID != 0 && byTerritoryID.TryGetValue(territoryID, out var byTerritory))
                return byTerritory;
            if (territoryID != 0 && LuminaGetter.TryGetRow<TerritoryType>(territoryID, out var territory))
            {
                var placeName = territory.PlaceName.ValueNullable?.Name.ToString().Trim();
                if (string.IsNullOrEmpty(placeName))
                    placeName = territory.Name.ToString().Trim();
                var supportsPresets = territory.TerritoryIntendedUse.ValueNullable?.EnableFieldMarkerPresets ?? false;
                return new(
                    conditionID,
                    territoryID,
                    string.IsNullOrEmpty(placeName) ? $"Territory {territoryID}" : placeName,
                    WaymarkCategory.Other,
                    supportsPresets,
                    string.Empty,
                    string.Empty,
                    (byte)territory.ExVersion.RowId);
            }

            return ZoneOption.Unknown;
        }

        public bool SupportsPresets(uint territoryTypeID)
        {
            EnsureLoaded();
            if (territoryTypeID == 0)
                return false;
            if (byTerritoryID.TryGetValue(territoryTypeID, out var zone))
                return zone.SupportsPresets;

            return LuminaGetter.TryGetRow<TerritoryType>(territoryTypeID, out var territory) &&
                   (territory.TerritoryIntendedUse.ValueNullable?.EnableFieldMarkerPresets ?? false);
        }

        public ZoneOption Resolve(ushort contentFinderConditionID, uint territoryTypeID)
        {
            EnsureLoaded();
            if (contentFinderConditionID != 0 && byConditionID.TryGetValue(contentFinderConditionID, out var byCondition))
                return byCondition;
            if (territoryTypeID != 0 && byTerritoryID.TryGetValue(territoryTypeID, out var byTerritory))
                return byTerritory;
            return ZoneOption.Unknown;
        }

        public bool TryResolveByConditionID(ushort contentFinderConditionID, out ZoneOption zone)
        {
            EnsureLoaded();
            if (contentFinderConditionID != 0 && byConditionID.TryGetValue(contentFinderConditionID, out zone))
                return true;
            zone = ZoneOption.Unknown;
            return false;
        }

        public bool TryResolveByTerritoryID(uint territoryTypeID, out ZoneOption zone)
        {
            EnsureLoaded();
            if (territoryTypeID != 0 && byTerritoryID.TryGetValue(territoryTypeID, out zone))
                return true;
            zone = ZoneOption.Unknown;
            return false;
        }

        public bool TryResolveByName(string? rawName, out ZoneOption zone)
        {
            EnsureLoaded();
            zone = ZoneOption.Unknown;
            if (string.IsNullOrWhiteSpace(rawName))
                return false;

            if (rawName.Contains('|', StringComparison.Ordinal))
            {
                var branches = rawName.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                for (var index = 0; index < branches.Length; index++)
                {
                    if (TryResolveSingleName(branches[index], out zone))
                        return true;
                }

                return false;
            }

            return TryResolveSingleName(rawName, out zone);
        }

        private bool TryResolveSingleName(string rawName, out ZoneOption zone)
        {
            zone = ZoneOption.Unknown;
            var normalized = NormalizeDutyQuery(rawName);
            if (normalized.Length == 0)
                return false;

            if (byNormalizedName.TryGetValue(normalized, out zone))
                return true;

            if (normalized.Length < 4)
                return false;

            ZoneOption? bestMatch = null;
            var bestScore = int.MaxValue;
            for (var index = 0; index < options.Count; index++)
            {
                var candidate = options[index];
                var candidateName = candidate.NormalizedDutyName;
                if (candidateName.Length < 4)
                    continue;

                if (candidateName.Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
                    normalized.Contains(candidateName, StringComparison.OrdinalIgnoreCase))
                {
                    var shorter = Math.Min(candidateName.Length, normalized.Length);
                    var longer = Math.Max(candidateName.Length, normalized.Length);
                    if (shorter * 2 < longer)
                        continue;

                    var delta = longer - shorter;
                    if (delta < bestScore)
                    {
                        bestScore = delta;
                        bestMatch = candidate;
                    }
                }
            }

            if (bestMatch is { } matched)
            {
                zone = matched;
                return true;
            }

            return false;
        }

        public void Clear()
        {
            options.Clear();
            byConditionID.Clear();
            byTerritoryID.Clear();
            byNormalizedName.Clear();
            loadedRevision = -1;
        }

        private void EnsureLoaded()
        {
            var revision = OmniLoc.Revision;
            if (loadedRevision == revision && options.Count > 0)
                return;

            options.Clear();
            byConditionID.Clear();
            byTerritoryID.Clear();
            byNormalizedName.Clear();
            loadedRevision = revision;

            if (LuminaGetter.Get<ContentFinderCondition>() is not { } conditionSheet ||
                LuminaGetter.Get<TerritoryType>() is not { } territorySheet)
                return;

            foreach (var territory in territorySheet)
            {
                if (territory.RowId == 0)
                    continue;

                var supportsPresets = territory.TerritoryIntendedUse.ValueNullable?.EnableFieldMarkerPresets ?? false;
                var conditionRowID = territory.ContentFinderCondition.RowId;
                if (!supportsPresets || conditionRowID == 0 || conditionRowID > ushort.MaxValue)
                    continue;

                if (!conditionSheet.TryGetRow(conditionRowID, out var condition))
                    continue;

                var conditionID = (ushort)conditionRowID;
                var dutyName = condition.Name.ToString().Trim();
                if (dutyName.Length == 0)
                    dutyName = territory.PlaceName.ValueNullable?.Name.ToString().Trim() ?? string.Empty;
                if (dutyName.Length == 0)
                    continue;

                var category = ResolveCategory(condition, dutyName);
                var normalizedDuty = NormalizeDutyQuery(dutyName);
                var placeName = territory.PlaceName.ValueNullable?.Name.ToString().Trim() ?? string.Empty;
                var exVersion = (byte)Math.Max(condition.RequiredExVersion.RowId, territory.ExVersion.RowId);
                var option = new ZoneOption(
                    conditionID,
                    territory.RowId,
                    dutyName,
                    category,
                    true,
                    SearchText.Build(
                        conditionID.ToString(CultureInfo.InvariantCulture),
                        territory.RowId.ToString(CultureInfo.InvariantCulture),
                        dutyName,
                        placeName),
                    normalizedDuty,
                    exVersion);

                if (byConditionID.TryAdd(conditionID, option))
                {
                    options.Add(option);
                    if (normalizedDuty.Length > 0)
                        byNormalizedName.TryAdd(normalizedDuty, option);
                    var normalizedPlace = NormalizeDutyQuery(placeName);
                    if (normalizedPlace.Length > 0)
                        byNormalizedName.TryAdd(normalizedPlace, option);
                }

                byTerritoryID.TryAdd(territory.RowId, byConditionID[conditionID]);
            }

            options.Sort(static (left, right) =>
            {
                var cmp = right.ExVersion.CompareTo(left.ExVersion);
                if (cmp != 0)
                    return cmp;
                cmp = right.TerritoryTypeID.CompareTo(left.TerritoryTypeID);
                if (cmp != 0)
                    return cmp;
                return right.ContentFinderConditionID.CompareTo(left.ContentFinderConditionID);
            });
        }

        private static WaymarkCategory ResolveCategory(ContentFinderCondition condition, string dutyName)
        {
            var contentTypeID = condition.ContentType.RowId;
            if (contentTypeID == 28)
                return WaymarkCategory.Ultimate;
            if (contentTypeID == 30)
                return WaymarkCategory.Criterion;
            if (contentTypeID == 4)
                return WaymarkCategory.Extreme;
            if (contentTypeID == 5)
            {
                return condition.HighEndDuty ||
                       dutyName.Contains("零式", StringComparison.Ordinal) ||
                       dutyName.Contains("Savage", StringComparison.OrdinalIgnoreCase)
                    ? WaymarkCategory.Savage
                    : WaymarkCategory.Raid;
            }

            if (dutyName.Contains("绝境战", StringComparison.Ordinal) ||
                dutyName.Contains("絕境戰", StringComparison.Ordinal) ||
                dutyName.Contains("Ultimate", StringComparison.OrdinalIgnoreCase))
                return WaymarkCategory.Ultimate;
            if (dutyName.Contains("异闻", StringComparison.Ordinal) ||
                dutyName.Contains("異聞", StringComparison.Ordinal))
                return WaymarkCategory.Criterion;
            if (dutyName.Contains("零式", StringComparison.Ordinal) ||
                dutyName.Contains("Savage", StringComparison.OrdinalIgnoreCase))
                return WaymarkCategory.Savage;
            if (dutyName.Contains("歼殛战", StringComparison.Ordinal) ||
                dutyName.Contains("殲殛戰", StringComparison.Ordinal) ||
                dutyName.Contains("幻巧战", StringComparison.Ordinal) ||
                dutyName.Contains("Extreme", StringComparison.OrdinalIgnoreCase))
                return WaymarkCategory.Extreme;

            return WaymarkCategory.Other;
        }

        public static string NormalizeDutyQuery(string raw)
        {
            var text = raw.Trim();
            if (text.Length == 0)
                return string.Empty;

            text = VersionPrefixPattern.Replace(text, string.Empty);
            text = RegexEscapePattern.Replace(text, "$1");
            text = text.Trim('^', '$', ' ');

            var builder = new StringBuilder(text.Length);
            for (var index = 0; index < text.Length; index++)
            {
                var ch = text[index];
                if (char.IsWhiteSpace(ch) || ch is '（' or '）' or '(' or ')' or '·' or '・' or '-' or '_' or ':' or '：' or '“' or '”' or '"')
                    continue;

                // 兼容常见社区触发器中的异体/误写字（如“无暇灵君”与游戏内“无瑕灵君”）。
                if (ch == '暇')
                    ch = '瑕';
                else if (ch == '娅')
                    ch = '雅';

                builder.Append(char.ToLowerInvariant(ch));
            }

            return builder.ToString();
        }

        private static readonly Regex VersionPrefixPattern = new(@"^\[[^\]]+\]\s*", RegexOptions.CultureInvariant);
        private static readonly Regex RegexEscapePattern   = new(@"\\([()\[\].+*?^$\\\s])", RegexOptions.CultureInvariant);
    }

    internal readonly record struct ZoneOption
    (
        ushort          ContentFinderConditionID,
        uint            TerritoryTypeID,
        string          DutyName,
        WaymarkCategory Category,
        bool            SupportsPresets,
        string          SearchText,
        string          NormalizedDutyName = "",
        byte            ExVersion          = 0
    )
    {
        public static readonly ZoneOption Unknown = new(0, 0, string.Empty, WaymarkCategory.Other, false, string.Empty, string.Empty, 0);
    }
}
