using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoGather
{
    private const uint   ALL_EORZEA_HOURS_MASK        = 0x00FFFFFFu;
    private const double REAL_SECONDS_PER_EORZEA_HOUR = 175.0; // 24 艾欧泽亚小时对应现实 70 分钟
    private const float  LARGE_EXPORTED_RADIUS        = 45f;
    private const string WORLD_LOCATIONS_RESOURCE     = "OmniToolbox.AutoGather.GatherWorldLocations.json.gz";

    internal readonly record struct GatherAnchor(uint PointID, uint BaseID, Vector3 Position, bool HasExactY);

    internal readonly record struct ResolvedGatherTarget
    (
        uint                ItemID,
        string              ItemName,
        uint                ClassJobID,
        uint                TerritoryID,
        string              PlaceName,
        uint                RequiredBookItemID,
        string              RequiredBookName,
        uint                RequiredQuestID,
        byte                RequiredLevel,
        byte                Stars,
        uint                ActiveHourMask,
        string              TimedWindowText,
        List<GatherAnchor>  Anchors
    );

    private static readonly object                       worldLocationsLock = new();
    private static Dictionary<uint, Vector3[]>?          worldLocationsByPointID;
    private static readonly object                       gatherIndexLock = new();
    private static CachedGatherIndex?                    cachedGatherIndex;
    private static long                                  cachedGatherIndexRevision = -1;

    private sealed class CachedGatherIndex
    {
        public required Dictionary<uint, GatherItemMeta>          MetaByItemID      { get; init; }
        public required Dictionary<uint, List<PointCandidateRaw>> PointsByItemID    { get; init; }
    }

    private readonly record struct GatherItemMeta(uint ClassJobID, byte Level, byte Stars, uint ReqQuest);

    private readonly record struct PointCandidateRaw
    (
        uint   PointID,
        uint   BaseID,
        uint   TerritoryID,
        string PlaceName,
        uint   BookItemID,
        string BookName,
        uint   BookQuestID,
        uint   HourMask,
        string WindowText,
        bool   HasExact,
        bool   HasExported
    );

    private static CachedGatherIndex GetGatherIndex()
    {
        var revision = OmniLoc.Revision;
        var current = Volatile.Read(ref cachedGatherIndex);
        if (current is not null && Volatile.Read(ref cachedGatherIndexRevision) == revision)
            return current;

        lock (gatherIndexLock)
        {
            if (cachedGatherIndex is not null && cachedGatherIndexRevision == revision)
                return cachedGatherIndex;

            var worldLocations = GetWorldLocations();
            var gatheringItemToItem = new Dictionary<uint, uint>(4096);
            var metaByItem = new Dictionary<uint, GatherItemMeta>(4096);
            var itemIDsByBaseID = new Dictionary<uint, List<uint>>(2048);
            var itemIDsByPointID = new Dictionary<uint, List<uint>>(2048);
            var pointBaseMeta = new Dictionary<uint, (uint ClassJobID, byte Level)>(2048);

            foreach (var gItem in LuminaGetter.Get<GatheringItem>())
            {
                if (gItem.RowId == 0 || gItem.Item.RowId == 0)
                    continue;

                var itemID = gItem.Item.RowId;
                var lvl = gItem.GatheringItemLevel.ValueNullable is { } levelRow ? (byte)levelRow.GatheringItemLevel : (byte)0;
                var st = gItem.GatheringItemLevel.ValueNullable is { } starRow ? starRow.Stars : (byte)0;
                var reqQ = gItem.Unknown0 >= 65536 && LuminaGetter.TryGetRow<Quest>(gItem.Unknown0, out var reqQuestRow) && !reqQuestRow.Name.IsEmpty
                    ? gItem.Unknown0
                    : 0u;
                gatheringItemToItem[gItem.RowId] = itemID;
                if (metaByItem.TryGetValue(itemID, out var existing))
                {
                    metaByItem[itemID] = new(
                        existing.ClassJobID,
                        existing.Level == 0 ? lvl : (lvl > 0 && lvl < existing.Level ? lvl : existing.Level),
                        Math.Max(existing.Stars, st),
                        existing.ReqQuest != 0 ? existing.ReqQuest : reqQ);
                }
                else
                {
                    metaByItem[itemID] = new(16u, lvl, st, reqQ);
                }
            }

            if (LuminaGetter.TryGetSub<GatheringItemPoint>(out var itemPointSheet))
            {
                foreach (var (gItemID, itemID) in gatheringItemToItem)
                {
                    if (!itemPointSheet.TryGetRow(gItemID, out var subrows))
                        continue;

                    foreach (var sub in subrows)
                    {
                        var pointID = sub.GatheringPoint.RowId;
                        if (pointID == 0)
                            continue;

                        if (!itemIDsByPointID.TryGetValue(pointID, out var list))
                            itemIDsByPointID[pointID] = list = [];
                        if (!list.Contains(itemID))
                            list.Add(itemID);
                    }
                }
            }

            foreach (var pointBase in LuminaGetter.Get<GatheringPointBase>())
            {
                if (pointBase.RowId == 0 || pointBase.GatheringType.RowId > 3)
                    continue;

                var jobID = pointBase.GatheringType.RowId <= 1 ? 16u : 17u;
                pointBaseMeta[pointBase.RowId] = (jobID, pointBase.GatheringLevel);
                foreach (var itemRef in pointBase.Item)
                {
                    if (itemRef.RowId == 0 || !gatheringItemToItem.TryGetValue(itemRef.RowId, out var itemID))
                        continue;

                    if (!itemIDsByBaseID.TryGetValue(pointBase.RowId, out var list))
                        itemIDsByBaseID[pointBase.RowId] = list = [];
                    if (!list.Contains(itemID))
                        list.Add(itemID);

                    var meta = metaByItem[itemID];
                    var effectiveLvl = meta.Level > 0 ? meta.Level : pointBase.GatheringLevel;
                    metaByItem[itemID] = meta with { ClassJobID = jobID, Level = effectiveLvl };
                }
            }

            var pointsByItem = new Dictionary<uint, List<PointCandidateRaw>>(4096);
            foreach (var point in LuminaGetter.Get<GatheringPoint>())
            {
                var baseID = point.GatheringPointBase.RowId;
                if (baseID == 0 || !pointBaseMeta.TryGetValue(baseID, out var pbMeta))
                    continue;

                var tid = point.TerritoryType.RowId;
                if (tid <= 1 || tid == 929)
                    continue;

                if (point.TerritoryType.ValueNullable is not { } territoryRow ||
                    territoryRow.Map.RowId == 0 ||
                    territoryRow.Name.IsEmpty)
                    continue;

                var hasBaseItems = itemIDsByBaseID.TryGetValue(baseID, out var baseItems);
                var hasPointItems = itemIDsByPointID.TryGetValue(point.RowId, out var pointItems);
                if (!hasBaseItems && !hasPointItems)
                    continue;

                var bookItemID = 0u;
                var bookName = string.Empty;
                var bookQuestID = 0u;
                if (point.GatheringSubCategory.ValueNullable is { RowId: > 0 } subCat)
                {
                    if (subCat.Quest.RowId >= 65536 && subCat.Quest.ValueNullable is { } subQuest && !subQuest.Name.IsEmpty)
                        bookQuestID = subCat.Quest.RowId;
                    if (subCat.Item.ValueNullable is { RowId: > 0 } folkloreItem)
                    {
                        bookItemID = folkloreItem.RowId;
                        bookName = folkloreItem.Name.ToString();
                    }
                    if (string.IsNullOrEmpty(bookName) && !subCat.FolkloreBook.IsEmpty)
                        bookName = subCat.FolkloreBook.ToString();
                }

                ExtractTimedWindow(point.RowId, out var hourMask, out var windowText);
                var placeName = point.PlaceName.ValueNullable is { } place && !place.Name.IsEmpty
                    ? place.Name.ToString()
                    : territoryRow.PlaceName.ValueNullable is { } tPlace
                        ? tPlace.Name.ToString()
                        : string.Empty;
                var hasExact = worldLocations.TryGetValue(point.RowId, out var exactPts) && exactPts.Length > 0;
                var hasExported = LuminaGetter.TryGetRow<ExportedGatheringPoint>(baseID, out var exported) &&
                                  (exported.X != 0f || exported.Y != 0f);
                var raw = new PointCandidateRaw(
                    point.RowId,
                    baseID,
                    tid,
                    placeName,
                    bookItemID,
                    bookName,
                    bookQuestID,
                    hourMask,
                    windowText,
                    hasExact,
                    hasExported);

                void RecordPoint(uint itemID)
                {
                    if (!pointsByItem.TryGetValue(itemID, out var list))
                        pointsByItem[itemID] = list = [];
                    list.Add(raw);

                    var meta = metaByItem[itemID];
                    if (meta.Level == 0 && pbMeta.Level > 0)
                        metaByItem[itemID] = meta with { Level = pbMeta.Level };
                }

                if (hasBaseItems)
                {
                    for (var i = 0; i < baseItems!.Count; i++)
                        RecordPoint(baseItems[i]);
                }

                if (hasPointItems)
                {
                    for (var i = 0; i < pointItems!.Count; i++)
                    {
                        var itemID = pointItems[i];
                        if (!hasBaseItems || !baseItems!.Contains(itemID))
                            RecordPoint(itemID);
                    }
                }
            }

            var built = new CachedGatherIndex
            {
                MetaByItemID   = metaByItem,
                PointsByItemID = pointsByItem
            };
            Volatile.Write(ref cachedGatherIndex, built);
            Volatile.Write(ref cachedGatherIndexRevision, revision);
            return built;
        }
    }

    private static Dictionary<uint, Vector3[]> GetWorldLocations()
    {
        if (worldLocationsByPointID is not null)
            return worldLocationsByPointID;

        lock (worldLocationsLock)
        {
            if (worldLocationsByPointID is not null)
                return worldLocationsByPointID;

            var loaded = new Dictionary<uint, Vector3[]>(4096);
            try
            {
                using var rawStream = typeof(AutoGather).Assembly.GetManifestResourceStream(WORLD_LOCATIONS_RESOURCE);
                if (rawStream is not null)
                {
                    using var gzip = new GZipStream(rawStream, CompressionMode.Decompress);
                    var rawDict = JsonSerializer.Deserialize<Dictionary<string, float[][]>>(gzip);
                    if (rawDict is not null)
                    {
                        foreach (var (key, coords) in rawDict)
                        {
                            if (!uint.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pointID) ||
                                coords is not { Length: > 0 })
                                continue;

                            var list = new List<Vector3>(coords.Length);
                            for (var i = 0; i < coords.Length; i++)
                            {
                                var c = coords[i];
                                if (c is { Length: >= 3 } &&
                                    float.IsFinite(c[0]) && float.IsFinite(c[1]) && float.IsFinite(c[2]))
                                {
                                    list.Add(new Vector3(c[0], c[1], c[2]));
                                }
                            }

                            if (list.Count > 0)
                                loaded[pointID] = list.ToArray();
                        }
                    }
                }
            }
            catch
            {
                // 资源加载失败时保留空字典，以便回退使用 ExportedGatheringPoint 坐标。
            }

            worldLocationsByPointID = loaded;
            return worldLocationsByPointID;
        }
    }

    internal static bool TryResolveGatherTarget(uint itemID, out ResolvedGatherTarget target)
    {
        target = default;
        if (itemID == 0)
            return false;

        var index = GetGatherIndex();
        if (!index.MetaByItemID.TryGetValue(itemID, out var meta) ||
            !index.PointsByItemID.TryGetValue(itemID, out var rawPoints) ||
            rawPoints.Count == 0)
        {
            return false;
        }

        var allowLegacyDiadem = itemID is 31767 or 31769;
        var worldLocations = GetWorldLocations();

        // 按地图严格分组候选点，避免跨图混用解锁条件与巡逻锚点。
        var byTerritory = new Dictionary<uint, TerritoryCandidateGroup>();
        for (var i = 0; i < rawPoints.Count; i++)
        {
            var raw = rawPoints[i];
            if (raw.TerritoryID == 901 && !allowLegacyDiadem)
                continue;

            if (!byTerritory.TryGetValue(raw.TerritoryID, out var group))
            {
                group = new TerritoryCandidateGroup(raw.TerritoryID);
                byTerritory[raw.TerritoryID] = group;
            }

            worldLocations.TryGetValue(raw.PointID, out var exactPts);
            group.Points.Add(new PointCandidate(
                raw.PointID,
                raw.BaseID,
                raw.PlaceName,
                raw.BookItemID,
                raw.BookName,
                raw.BookQuestID,
                raw.HourMask,
                raw.WindowText,
                raw.HasExact,
                exactPts,
                raw.HasExported));
        }

        if (byTerritory.Count == 0)
            return false;

        // 地图优先级：无限制常规点 > 精确世界坐标 > 导出粗略坐标 > 首个有效地图。
        TerritoryCandidateGroup? bestGroup = null;
        int bestScore = int.MinValue;
        foreach (var group in byTerritory.Values)
        {
            var hasUnrestricted = group.Points.Any(static p => p.BookItemID == 0 && p.HourMask == 0);
            var hasExact = group.Points.Any(static p => p.HasExact);
            var hasExported = group.Points.Any(static p => p.HasExported);
            var score = (hasUnrestricted ? 100 : 0) + (hasExact ? 20 : 0) + (hasExported ? 5 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                bestGroup = group;
            }
        }

        if (bestGroup is null)
            return false;

        var itemName = LuminaGetter.TryGetRow<Item>(itemID, out var itemRow)
            ? itemRow.Name.ToString()
            : $"#{itemID}";
        var classJobID = meta.ClassJobID;
        var requiredLevel = meta.Level;
        var stars = meta.Stars;
        var requiredQuestID = meta.ReqQuest;

        var useUnrestrictedOnly = bestGroup.Points.Any(static p => p.BookItemID == 0 && p.HourMask == 0);
        var chosenPoints = useUnrestrictedOnly
            ? bestGroup.Points.Where(static p => p.BookItemID == 0 && p.HourMask == 0).ToList()
            : bestGroup.Points;

        var first = chosenPoints[0];
        var activeHourMask = 0u;
        var timedWindowParts = new List<string>(chosenPoints.Count);
        for (var i = 0; i < chosenPoints.Count; i++)
        {
            var pt = chosenPoints[i];
            activeHourMask |= pt.HourMask;
            if (!string.IsNullOrEmpty(pt.WindowText) && !timedWindowParts.Contains(pt.WindowText))
                timedWindowParts.Add(pt.WindowText);
        }
        var timedWindowText = timedWindowParts.Count == 0
            ? string.Empty
            : timedWindowParts.Count == 1
                ? timedWindowParts[0]
                : string.Join(" / ", timedWindowParts);
        var requiredBookItemID = first.BookItemID;
        var requiredBookName = first.BookName;
        var finalPlaceName = first.PlaceName;
        if (requiredQuestID == 0)
            requiredQuestID = first.BookQuestID;

        var anchors = new List<GatherAnchor>();
        var usedExact = false;
        foreach (var p in chosenPoints)
        {
            if (p.ExactPoints is not { Length: > 0 })
                continue;

            usedExact = true;
            foreach (var pos in p.ExactPoints)
            {
                // 保留间距超过 4 米的独立刷新点，确保大范围采集簇与多点位行均被纳入巡逻。
                if (!anchors.Any(existing => existing.PointID == p.PointID && Vector3.DistanceSquared(existing.Position, pos) < 16f) &&
                    !anchors.Any(existing => Vector3.DistanceSquared(existing.Position, pos) < 64f))
                {
                    anchors.Add(new GatherAnchor(p.PointID, p.BaseID, pos, HasExactY: true));
                }
            }
        }

        if (!usedExact)
        {
            var seenBase = new HashSet<uint>();
            foreach (var p in chosenPoints)
            {
                if (!seenBase.Add(p.BaseID))
                    continue;

                if (!LuminaGetter.TryGetRow<ExportedGatheringPoint>(p.BaseID, out var exported) ||
                    (exported.X == 0f && exported.Y == 0f))
                    continue;

                var center = new Vector3(exported.X, 0f, exported.Y);
                if (exported.Radius > LARGE_EXPORTED_RADIUS)
                    anchors.AddRange(BuildRingAnchors(p.PointID, p.BaseID, center, exported.Radius));
                else
                    anchors.Add(new GatherAnchor(p.PointID, p.BaseID, center, HasExactY: false));
            }
        }

        target = new ResolvedGatherTarget(
            itemID,
            itemName,
            classJobID,
            bestGroup.TerritoryID,
            finalPlaceName,
            requiredBookItemID,
            requiredBookName,
            requiredQuestID,
            requiredLevel,
            stars,
            activeHourMask,
            timedWindowText,
            anchors);
        return true;
    }

    internal static void ExtractTimedWindow
    (
        uint       gatheringPointID,
        out uint   hourMask,
        out string windowText
    )
    {
        hourMask = 0;
        windowText = string.Empty;
        if (!LuminaGetter.TryGetRow<GatheringPointTransient>(gatheringPointID, out var transient))
            return;

        if (transient.GatheringRarePopTimeTable.ValueNullable is { RowId: > 0 } popTable)
        {
            var count = Math.Min(popTable.StartTime.Count, popTable.Duration.Count);
            Span<ushort> starts = stackalloc ushort[Math.Min(count, 8)];
            Span<ushort> durs = stackalloc ushort[Math.Min(count, 8)];
            for (var i = 0; i < starts.Length; i++)
            {
                starts[i] = popTable.StartTime[i];
                durs[i] = popTable.Duration[i];
            }

            TryNormalizeTimedWindow(starts, durs, ushort.MaxValue, ushort.MaxValue, out hourMask, out windowText);
        }
        else
        {
            TryNormalizeTimedWindow([], [], transient.EphemeralStartTime, transient.EphemeralEndTime, out hourMask, out windowText);
        }
    }

    internal static bool TryNormalizeTimedWindow
    (
        ReadOnlySpan<ushort> startTimes,
        ReadOnlySpan<ushort> durations,
        ushort               ephemeralStart,
        ushort               ephemeralEnd,
        out uint             hourMask,
        out string           windowText
    )
    {
        hourMask = 0;
        windowText = string.Empty;
        var parts = new List<string>(3);

        var count = Math.Min(startTimes.Length, durations.Length);
        if (count > 0)
        {
            for (var i = 0; i < count; i++)
            {
                var startRaw = startTimes[i];
                var durRaw = durations[i];
                if (startRaw == ushort.MaxValue || startRaw > 2400 || durRaw == 0)
                    continue;

                // 部分旧版未知采集点以 HHMM 格式将 2 小时持续时间编码为 160（1 小时 60 分）。
                var normalizedDur = durRaw == 160 ? 200 : durRaw;
                var startHour = (startRaw / 100) % 24;
                var durMinutes = (normalizedDur / 100) * 60 + (normalizedDur % 100);
                var durHours = Math.Clamp((durMinutes + 59) / 60, 1, 24);
                var endHour = (startHour + durHours) % 24;
                for (var h = 0; h < durHours; h++)
                    hourMask |= 1u << ((startHour + h) % 24);

                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{startHour:00}:00-{endHour:00}:00"));
            }
        }
        else if (ephemeralStart != ushort.MaxValue && ephemeralEnd != ushort.MaxValue &&
                 ephemeralStart <= 2400 && ephemeralEnd <= 2400 && ephemeralStart != ephemeralEnd)
        {
            var startHour = (ephemeralStart / 100) % 24;
            var endHour = (ephemeralEnd / 100) % 24;
            var span = (endHour - startHour + 24) % 24;
            if (span > 0)
            {
                for (var h = 0; h < span; h++)
                    hourMask |= 1u << ((startHour + h) % 24);
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{startHour:00}:00-{endHour:00}:00"));
            }
        }

        // 全天 24 小时均激活的掩码归零，视为常驻采集点而非限时点。
        if (hourMask == 0 || (hourMask & ALL_EORZEA_HOURS_MASK) == ALL_EORZEA_HOURS_MASK)
        {
            hourMask = 0;
            windowText = string.Empty;
            return false;
        }

        windowText = $"ET {string.Join(" / ", parts)}";
        return true;
    }

    internal static unsafe long GetCurrentEorzeaTimeSeconds()
    {
        var framework = Framework.Instance();
        return framework == null ? -1L : framework->ClientTime.EorzeaTime;
    }

    internal static bool IsEorzeaHourActive(uint hourMask, long eorzeaTimeSeconds, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (hourMask == 0 || eorzeaTimeSeconds < 0)
            return true;

        var sec = eorzeaTimeSeconds % 86400;
        if (sec < 0)
            sec += 86400;
        hour = (int)(sec / 3600);
        minute = (int)((sec % 3600) / 60);
        return (hourMask & (1u << hour)) != 0;
    }

    internal static int GetSecondsUntilNextWindow(uint hourMask, long eorzeaTimeSeconds, out int nextStartHour)
    {
        nextStartHour = 0;
        if (hourMask == 0 || (hourMask & ALL_EORZEA_HOURS_MASK) == ALL_EORZEA_HOURS_MASK || eorzeaTimeSeconds < 0)
            return 0;

        var secInDay = eorzeaTimeSeconds % 86400;
        if (secInDay < 0)
            secInDay += 86400;
        var currentHour = (int)(secInDay / 3600);
        if ((hourMask & (1u << currentHour)) != 0)
        {
            nextStartHour = currentHour;
            return 0;
        }

        for (var offset = 1; offset <= 24; offset++)
        {
            var candidateHour = (currentHour + offset) % 24;
            if ((hourMask & (1u << candidateHour)) != 0)
            {
                nextStartHour = candidateHour;
                var secToNextHour = offset * 3600.0 - (secInDay % 3600);
                var realSec = secToNextHour * (REAL_SECONDS_PER_EORZEA_HOUR / 3600.0);
                return Math.Max(1, (int)Math.Ceiling(realSec));
            }
        }

        return -1;
    }

    internal static long GetActiveWindowKey(uint hourMask, long eorzeaTimeSeconds)
    {
        if (hourMask == 0 || eorzeaTimeSeconds < 0)
            return -1;

        var totalHours = eorzeaTimeSeconds / 3600;
        var currentHour = (int)(((totalHours % 24) + 24) % 24);
        if ((hourMask & (1u << currentHour)) == 0)
            return -1;

        // 向前追溯连续激活窗口的起始小时，兼容跨午夜的限时窗口。
        var back = 0;
        while (back < 24)
        {
            var prevHour = (currentHour - back - 1 + 24) % 24;
            if ((hourMask & (1u << prevHour)) == 0)
                break;
            back++;
        }

        return totalHours - back;
    }

    internal static List<GatherAnchor> BuildRingAnchors(uint pointID, uint baseID, Vector3 center, float radius)
    {
        var patrolRadius = Math.Clamp(radius * 0.65f, 30f, 95f);
        const int SPOKE_COUNT = 6;
        var anchors = new List<GatherAnchor>(SPOKE_COUNT);
        for (var i = 0; i < SPOKE_COUNT; i++)
        {
            var angle = i * (MathF.PI * 2f / SPOKE_COUNT);
            var pos = new Vector3(
                center.X + MathF.Cos(angle) * patrolRadius,
                center.Y,
                center.Z + MathF.Sin(angle) * patrolRadius);
            anchors.Add(new GatherAnchor(pointID, baseID, pos, HasExactY: false));
        }

        return anchors;
    }

    internal static int SelectNextAnchorIndex
    (
        Vector3                     playerPos,
        IReadOnlyList<GatherAnchor> anchors,
        ISet<int>                   seenEmptyIndices,
        IReadOnlyList<uint>         visitedPointIDs
    )
    {
        if (anchors.Count == 0)
            return -1;

        var bestIndex = -1;
        var bestDistSq = float.MaxValue;
        var player2 = new Vector2(playerPos.X, playerPos.Z);

        // 首轮优先未巡检且近期未访问的采集点 ID，次轮回退至任意未巡检锚点。
        for (var pass = 0; pass < 2 && bestIndex < 0; pass++)
        {
            for (var i = 0; i < anchors.Count; i++)
            {
                if (seenEmptyIndices.Contains(i))
                    continue;

                var anchor = anchors[i];
                if (pass == 0 && anchor.PointID != 0 && visitedPointIDs.Contains(anchor.PointID))
                    continue;

                var distSq = Vector2.DistanceSquared(player2, new Vector2(anchor.Position.X, anchor.Position.Z));
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestIndex = i;
                }
            }
        }

        return bestIndex;
    }

    internal static string FormatWaitDuration(int realSeconds)
    {
        if (realSeconds <= 0)
            return "00:00";

        var mins = realSeconds / 60;
        var secs = realSeconds % 60;
        return mins >= 60
            ? string.Create(CultureInfo.InvariantCulture, $"{mins / 60}:{mins % 60:00}:{secs:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{mins:00}:{secs:00}");
    }

    private sealed class TerritoryCandidateGroup(uint territoryID)
    {
        public uint                 TerritoryID { get; } = territoryID;
        public List<PointCandidate> Points      { get; } = [];
    }

    private readonly record struct PointCandidate
    (
        uint       PointID,
        uint       BaseID,
        string     PlaceName,
        uint       BookItemID,
        string     BookName,
        uint       BookQuestID,
        uint       HourMask,
        string     WindowText,
        bool       HasExact,
        Vector3[]? ExactPoints,
        bool       HasExported
    );
}
