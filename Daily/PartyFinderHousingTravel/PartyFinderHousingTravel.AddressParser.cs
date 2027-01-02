using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using HouseTerritory = OmenTools.Interop.Game.ExecuteCommand.Implementations.HousingCommand.HouseTerritory;
using OmenWorlds = OmenTools.Info.Game.Data.Worlds;
using TreeTools.Data;

namespace OmniToolbox.TreePublic;

public sealed partial class PartyFinderHousingTravel
{
    internal static class PartyFinderHousingAddressParser
    {
        internal static IReadOnlyList<Address> Parse
        (
            string text,
            uint   fallbackWorldID
        )
        {
            if (string.IsNullOrWhiteSpace(text))
                return [];

            var normalized = NormalizeText(text);
            if (CNWorldSheets.Worlds.ContainsKey(fallbackWorldID) || (fallbackWorldID == 0 && GameState.IsCN))
                return ParseChinese(normalized, fallbackWorldID);

            return ParseGlobal(normalized, fallbackWorldID);
        }

        private static string NormalizeText(string text)
        {
            var normalized = new StringBuilder(text.Length);
            foreach (var character in text.Normalize(NormalizationForm.FormKC))
            {
                normalized.Append(char.GetUnicodeCategory(character) == UnicodeCategory.DashPunctuation ||
                                  character is '−' or '~' ? '-' : character);
            }

            return normalized.ToString();
        }

        private static IReadOnlyList<Address> ParseChinese
        (
            string normalized,
            uint   fallbackWorldID
        )
        {
            var addresses = new List<Address>();
            var worldID = fallbackWorldID;
            foreach (Match match in CNTokenPattern.Matches(normalized))
            {
                if (match.Groups["reset"].Success)
                {
                    worldID = fallbackWorldID;
                    continue;
                }

                if (match.Groups["world"].Success)
                {
                    worldID = CNWorldAliases[match.Value];
                    continue;
                }

                var ward = int.Parse(match.Groups["ward"].Value, CultureInfo.InvariantCulture);
                var plot = int.Parse(match.Groups["plot"].Value, CultureInfo.InvariantCulture);
                if (ward is < 1 or > 30 || plot is < 1 or > 60 || !CNWorldSheets.Worlds.ContainsKey(worldID))
                    continue;

                var address = new Address(worldID, (uint)CNTerritories[match.Groups["territory"].Value], ward, plot);
                if (!addresses.Contains(address))
                    addresses.Add(address);
            }

            return addresses;
        }

        private static IReadOnlyList<Address> ParseGlobal
        (
            string normalized,
            uint   fallbackWorldID
        )
        {
            if (fallbackWorldID == 0 || !OmenWorlds.TryGetPlayableWorld(fallbackWorldID, out var fallbackWorld))
                return [];

            var matcher = GlobalMatchersByDC.GetOrAdd(fallbackWorld.DataCenter.RowId, BuildGlobalMatcher);
            var territories = GlobalTerritories.Value;
            var addresses = new List<Address>();
            var pendingStart = 0;
            var worldID = fallbackWorldID;
            var hasExplicitWorld = false;

            foreach (Match match in matcher.Pattern.Matches(normalized))
            {
                if (match.Groups["reset"].Success)
                {
                    worldID          = fallbackWorldID;
                    hasExplicitWorld = false;
                    pendingStart     = addresses.Count;
                    continue;
                }

                if (match.Groups["world"].Success)
                {
                    if (!matcher.WorldAliases.TryGetValue(match.Value, out var matchedWorldID))
                        continue;

                    // 支持“Mist W12 P34 @Tonberry”这类服务器名紧跟在地址之后的写法；后缀命中后允许后续条目继续绑定各自的后缀服务器。
                    if (!hasExplicitWorld && pendingStart < addresses.Count)
                    {
                        for (var index = pendingStart; index < addresses.Count; index++)
                            addresses[index] = addresses[index] with { WorldID = matchedWorldID };
                        worldID      = matchedWorldID;
                        pendingStart = addresses.Count;
                        continue;
                    }

                    worldID          = matchedWorldID;
                    hasExplicitWorld = true;
                    pendingStart     = addresses.Count;
                    continue;
                }

                if (!TryExtractGlobalAddress(match, territories, out var territory, out var ward, out var plot))
                    continue;
                if (ward is < 1 or > 30 || plot is < 1 or > 60)
                    continue;

                addresses.Add(new(worldID, (uint)territory, ward, plot));
            }

            if (addresses.Count <= 1)
                return addresses;

            var distinct = new List<Address>(addresses.Count);
            foreach (var address in addresses)
            {
                if (!distinct.Contains(address))
                    distinct.Add(address);
            }

            return distinct;
        }

        private static bool TryExtractGlobalAddress
        (
            Match                                        match,
            FrozenDictionary<string, HouseTerritory>     territories,
            out HouseTerritory                           territory,
            out int                                      ward,
            out int                                      plot
        )
        {
            territory = default;
            ward      = 0;
            plot      = 0;

            var territoryText = FirstGroupValue(match, "t1", "t2", "t3", "t4", "t5", "t5b", "t6");
            var wardText = FirstGroupValue(match, "w1", "w1b", "w2", "w3", "w4", "w4b", "w5", "w5b", "w5c", "w6", "w6b");
            var plotText = FirstGroupValue(match, "p1", "p2", "p3", "p4", "p5", "p5b", "p6");
            return territoryText is not null &&
                   wardText is not null &&
                   plotText is not null &&
                   territories.TryGetValue(territoryText, out territory) &&
                   int.TryParse(wardText, NumberStyles.None, CultureInfo.InvariantCulture, out ward) &&
                   int.TryParse(plotText, NumberStyles.None, CultureInfo.InvariantCulture, out plot);
        }

        private static string? FirstGroupValue
        (
            Match           match,
            params string[] names
        )
        {
            foreach (var name in names)
            {
                var group = match.Groups[name];
                if (group.Success)
                    return group.Value;
            }

            return null;
        }

        private static GlobalDataCenterMatcher BuildGlobalMatcher(uint dataCenterID)
        {
            var worldMap = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            foreach (var world in OmenWorlds.GetPlayableWorlds())
            {
                if (world.Name.IsEmpty || (dataCenterID != 0 && world.DataCenter.RowId != dataCenterID))
                    continue;
                worldMap.TryAdd(world.Name.ToString(), world.RowId);
            }

            var territoryAlt = BuildBoundedAlternation(GlobalTerritories.Value.Keys);
            // 排除“LB”进入无标签简写分支，避免高难招募“LB 1-2 / LB 1/2”（极限技）误判为薰衣草苗圃。
            var compactTerritoryAlt = BuildBoundedAlternation(
                GlobalTerritories.Value.Keys.Where(static name => !string.Equals(name, "LB", StringComparison.OrdinalIgnoreCase)));
            var worldAlt = worldMap.Count > 0 ? BuildBoundedAlternation(worldMap.Keys) : string.Empty;
            const string wardLabel = @"(?:wards?|w|bezirk|bez\.?|secteur|sec\.?)";
            const string plotLabel = @"(?:plots?|p|grundst[uü]ck|gr\.?|parcelle|parc\.?)";
            const string guardAfter = @"(?![0-9]|\s*[-/.]\s*[0-9]|\s*(?:[kKmMbB](?![A-Za-z])|gil\b|万|千|元|金币|ギル|길))";

            var branches = new List<string>(8)
            {
                // 1. District + explicit Ward & Plot: Mist W12 P34 / Shiro W5P12 / Mist Ward 12, Plot 34 / Mist 12th Ward, Plot 34 / LB W12-34
                $@"(?<t1>{territoryAlt})[\s,:/|-]*(?<![A-Za-z0-9])(?:{wardLabel}\s*#?\s*(?<w1>[0-9]{{1,2}})(?:st|nd|rd|th)?|(?<w1b>[0-9]{{1,2}})(?:st|nd|rd|th)\s*ward)(?:[\s,:/|-]*(?:{plotLabel}\s*#?\s*|#)|[\s,/-]+)(?<p1>[0-9]{{1,2}})(?![A-Za-z0-9]){guardAfter}",
                // 2. District + Plot before Ward: Mist P34 W12 / Mist Plot 34, 12th Ward
                $@"(?<t4>{territoryAlt})[\s,:/|-]*(?<![A-Za-z0-9]){plotLabel}\s*#?\s*(?<p4>[0-9]{{1,2}})[\s,:/|-]*(?:{wardLabel}\s*#?\s*(?<w4>[0-9]{{1,2}})|(?<w4b>[0-9]{{1,2}})(?:st|nd|rd|th)\s*ward)(?![A-Za-z0-9]){guardAfter}",
                // 3. District + CJK/JP/KR Ward/Plot: ミスト 12区 34番 / シロガネ第12区34番地 / 안개빛 12구 34번지
                $@"(?<t3>{territoryAlt})\s*(?:第\s*)?(?<w3>[0-9]{{1,2}})\s*(?:区|區|구)\s*(?:第\s*)?(?<p3>[0-9]{{1,2}})\s*(?:番地?|号|號|번지?|(?=[\s\p{{P}}]|$)){guardAfter}",
                // 4. District + compact Ward-Plot: Mist 12-34 / Shiro 5/12 / ラベ12-34
                $@"(?<t2>{compactTerritoryAlt})\s*#?\s*(?<w2>[0-9]{{1,2}})\s*[-/#]\s*(?<p2>[0-9]{{1,2}})(?![A-Za-z0-9]){guardAfter}",
                // 5. Explicit Plot + Ward + District (native game format): Plot 34, 12th Ward, Shirogane / P34 W12 Mist
                $@"(?<![A-Za-z0-9]){plotLabel}\s*#?\s*(?<p6>[0-9]{{1,2}})[\s,:/|-]*(?:{wardLabel}\s*#?\s*(?<w6>[0-9]{{1,2}})|(?<w6b>[0-9]{{1,2}})(?:st|nd|rd|th)\s*ward)[\s,:/|-]+(?<t6>{territoryAlt})",
                // 6. Explicit Ward + Plot + District: W12 P34 Mist / Ward 12 Plot 34 Empyreum / 12th Ward, Plot 34, Mist
                $@"(?<![A-Za-z0-9])(?:{wardLabel}\s*#?\s*(?<w5>[0-9]{{1,2}})(?:st|nd|rd|th)?|(?<w5c>[0-9]{{1,2}})(?:st|nd|rd|th)\s*ward)(?:[\s,:/|-]*(?:{plotLabel}\s*#?\s*|#)|[\s,/-]+)(?<p5>[0-9]{{1,2}})[\s,:/|-]+(?<t5>{territoryAlt})",
                // 7. CJK/JP/KR Ward/Plot + District: 12区34番 シロガネ / 12구 34번지 안개빛
                $@"(?:第\s*)?(?<w5b>[0-9]{{1,2}})\s*(?:区|區|구)\s*(?:第\s*)?(?<p5b>[0-9]{{1,2}})\s*(?:番地?|号|號|번지?)\s*[,@\-/]?\s*(?<t5b>{territoryAlt})"
            };

            if (worldAlt.Length > 0)
                branches.Add($@"(?<world>{worldAlt})");
            branches.Add(@"(?<reset>[;\r\n。])");

            var pattern = new Regex(
                string.Join('|', branches),
                RegexOptions.Compiled | RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase);
            return new(worldMap.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), pattern);
        }

        private static string BuildBoundedAlternation(IEnumerable<string> tokens) =>
            string.Join('|', tokens
                .OrderByDescending(static name => name.Length)
                .Select(static name =>
                {
                    var escaped = Regex.Escape(name);
                    var startBounded = char.IsAsciiLetterOrDigit(name[0]) ? @"(?<![A-Za-z0-9])" : string.Empty;
                    var endBounded = char.IsAsciiLetterOrDigit(name[^1]) ? @"(?![A-Za-z0-9])" : string.Empty;
                    return $"{startBounded}{escaped}{endBounded}";
                }));

        private static FrozenDictionary<string, HouseTerritory> BuildGlobalTerritories()
        {
            var map = new Dictionary<string, HouseTerritory>(StringComparer.OrdinalIgnoreCase)
            {
                ["The Mist"] = HouseTerritory.Mist,
                ["Mist"] = HouseTerritory.Mist,
                ["Mists"] = HouseTerritory.Mist,
                ["ミスト・ヴィレッジ"] = HouseTerritory.Mist,
                ["ミストヴィレッジ"] = HouseTerritory.Mist,
                ["ミスト"] = HouseTerritory.Mist,
                ["リムサ"] = HouseTerritory.Mist,
                ["Dorf des Nebels"] = HouseTerritory.Mist,
                ["Nebel"] = HouseTerritory.Mist,
                ["Brumée"] = HouseTerritory.Mist,
                ["Brumee"] = HouseTerritory.Mist,
                ["海雾村"] = HouseTerritory.Mist,
                ["海雾"] = HouseTerritory.Mist,
                ["海霧村"] = HouseTerritory.Mist,
                ["海霧"] = HouseTerritory.Mist,
                ["안개빛 마을"] = HouseTerritory.Mist,
                ["안개빛"] = HouseTerritory.Mist,

                ["The Lavender Beds"] = HouseTerritory.LavenderBeds,
                ["Lavender Beds"] = HouseTerritory.LavenderBeds,
                ["Lav Beds"] = HouseTerritory.LavenderBeds,
                ["LavBeds"] = HouseTerritory.LavenderBeds,
                ["Lavender"] = HouseTerritory.LavenderBeds,
                ["LB"] = HouseTerritory.LavenderBeds,
                ["ラベンダーベッド"] = HouseTerritory.LavenderBeds,
                ["ラベンダー"] = HouseTerritory.LavenderBeds,
                ["ラベ"] = HouseTerritory.LavenderBeds,
                ["グリダニア"] = HouseTerritory.LavenderBeds,
                ["Lavendelbeete"] = HouseTerritory.LavenderBeds,
                ["Lavandière"] = HouseTerritory.LavenderBeds,
                ["Lavandiere"] = HouseTerritory.LavenderBeds,
                ["薰衣草苗圃"] = HouseTerritory.LavenderBeds,
                ["薰衣草"] = HouseTerritory.LavenderBeds,
                ["苗圃"] = HouseTerritory.LavenderBeds,
                ["라벤더 안식처"] = HouseTerritory.LavenderBeds,
                ["라벤더"] = HouseTerritory.LavenderBeds,

                ["The Goblet"] = HouseTerritory.Goblet,
                ["Goblet"] = HouseTerritory.Goblet,
                ["Gob"] = HouseTerritory.Goblet,
                ["ゴブレットビュート"] = HouseTerritory.Goblet,
                ["ゴブレット"] = HouseTerritory.Goblet,
                ["ゴブ"] = HouseTerritory.Goblet,
                ["ウルダハ"] = HouseTerritory.Goblet,
                ["Kelchkuppe"] = HouseTerritory.Goblet,
                ["La Coupe"] = HouseTerritory.Goblet,
                ["Coupe"] = HouseTerritory.Goblet,
                ["高脚孤丘"] = HouseTerritory.Goblet,
                ["孤丘"] = HouseTerritory.Goblet,
                ["하늘잔 마루"] = HouseTerritory.Goblet,
                ["하늘잔"] = HouseTerritory.Goblet,

                ["Shirogane"] = HouseTerritory.Shirogane,
                ["Shiro"] = HouseTerritory.Shirogane,
                ["シロガネ"] = HouseTerritory.Shirogane,
                ["白銀郷"] = HouseTerritory.Shirogane,
                ["白银乡"] = HouseTerritory.Shirogane,
                ["白银"] = HouseTerritory.Shirogane,
                ["白銀"] = HouseTerritory.Shirogane,
                ["시로가네"] = HouseTerritory.Shirogane,

                ["Empyreum"] = HouseTerritory.Empyreum,
                ["Emp"] = HouseTerritory.Empyreum,
                ["Ishgard"] = HouseTerritory.Empyreum,
                ["エンピレアム"] = HouseTerritory.Empyreum,
                ["エンピ"] = HouseTerritory.Empyreum,
                ["イシュガルド"] = HouseTerritory.Empyreum,
                ["Empyrée"] = HouseTerritory.Empyreum,
                ["Empyree"] = HouseTerritory.Empyreum,
                ["穹顶皓天"] = HouseTerritory.Empyreum,
                ["穹頂皓天"] = HouseTerritory.Empyreum,
                ["天穹街"] = HouseTerritory.Empyreum,
                ["이슈가르드"] = HouseTerritory.Empyreum,
                ["엠피리엄"] = HouseTerritory.Empyreum
            };

            HouseTerritory[] residentialTerritories =
            [
                HouseTerritory.Mist,
                HouseTerritory.LavenderBeds,
                HouseTerritory.Goblet,
                HouseTerritory.Shirogane,
                HouseTerritory.Empyreum
            ];
            foreach (var territory in residentialTerritories)
            {
                if (LuminaGetter.TryGetRow<TerritoryType>((uint)territory, out var row))
                {
                    var name = row.PlaceName.ValueNullable?.Name.ToString();
                    if (!string.IsNullOrWhiteSpace(name))
                        map.TryAdd(NormalizeText(name), territory);
                }
            }

            return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        }

        internal readonly record struct Address
        (
            uint WorldID,
            uint TerritoryID,
            int  Ward,
            int  Plot
        );

        private sealed record GlobalDataCenterMatcher
        (
            FrozenDictionary<string, uint> WorldAliases,
            Regex                          Pattern
        );

        private static readonly ConcurrentDictionary<uint, GlobalDataCenterMatcher> GlobalMatchersByDC = new();

        private static readonly Lazy<FrozenDictionary<string, HouseTerritory>> GlobalTerritories = new(BuildGlobalTerritories);

        private static readonly FrozenDictionary<string, HouseTerritory> CNTerritories = new Dictionary<string, HouseTerritory>(StringComparer.Ordinal)
        {
            ["海雾村"] = HouseTerritory.Mist,
            ["海雾"] = HouseTerritory.Mist,
            ["海都"] = HouseTerritory.Mist,
            ["海"] = HouseTerritory.Mist,
            ["薰衣草苗圃"] = HouseTerritory.LavenderBeds,
            ["薰衣草"] = HouseTerritory.LavenderBeds,
            ["苗圃"] = HouseTerritory.LavenderBeds,
            ["森都"] = HouseTerritory.LavenderBeds,
            ["森"] = HouseTerritory.LavenderBeds,
            ["高脚孤丘"] = HouseTerritory.Goblet,
            ["孤丘"] = HouseTerritory.Goblet,
            ["沙都"] = HouseTerritory.Goblet,
            ["沙"] = HouseTerritory.Goblet,
            ["白银乡"] = HouseTerritory.Shirogane,
            ["白银"] = HouseTerritory.Shirogane,
            ["白"] = HouseTerritory.Shirogane,
            ["穹顶皓天"] = HouseTerritory.Empyreum,
            ["天穹街"] = HouseTerritory.Empyreum,
            ["天穹"] = HouseTerritory.Empyreum,
            ["雪都"] = HouseTerritory.Empyreum,
            ["雪"] = HouseTerritory.Empyreum
        }.ToFrozenDictionary(StringComparer.Ordinal);

        private static readonly FrozenDictionary<string, uint> CNWorldAliases = CNWorldSheets.Worlds.Values
            .SelectMany(world => new[] { world.Name.ToString(), world.Name.ToString()[..2] }
                .Distinct()
                .Select(name => (Name: name, ID: world.RowId)))
            .GroupBy(world => world.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToFrozenDictionary(group => group.Key, group => group.First().ID, StringComparer.Ordinal);

        private static readonly Regex CNTokenPattern = new(
            $@"(?<territory>{string.Join('|', CNTerritories.Keys.OrderByDescending(name => name.Length).Select(Regex.Escape))})" +
            @"\s*(?:第\s*)?(?<ward>[0-9]{1,2})\s*(?:区\s*(?:第\s*)?(?<plot>[0-9]{1,2})\s*(?:号|(?=[\s\p{P}]|$))|[-#]\s*(?<plot>[0-9]{1,2})(?:\s*号)?)" +
            @"(?![0-9]|\s*[-/.]\s*[0-9]|\s*(?:[wWkK]|万|千|元|金币))" +
            $@"|(?<world>{string.Join('|', CNWorldAliases.Keys.OrderByDescending(name => name.Length).Select(Regex.Escape))})" +
            @"|(?<reset>[;\r\n。])",
            RegexOptions.Compiled | RegexOptions.ExplicitCapture);
    }
}
