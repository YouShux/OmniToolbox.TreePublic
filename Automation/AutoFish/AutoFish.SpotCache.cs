using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Common.Fishing;
using TreeTools.Dalamud;

namespace OmniToolbox.TreePublic;

public sealed class CachedFishingPosition
{
    public uint  TerritoryID  { get; set; }
    public float X            { get; set; }
    public float Y            { get; set; }
    public float Z            { get; set; }
    public float Rotation     { get; set; }
    public long  UpdatedAtUTC { get; set; }

    public Vector3 ToVector3() => new(X, Y, Z);
}

public readonly record struct FishShoreCandidate
(
    Vector3 Position,
    float?  PreferredRotation,
    bool    FromCache,
    bool    IsShoreEdge  = false,
    bool    CastVerified = false
);

/// <summary>
///     纯函数岸边规划器：从水域中心沿朝向玩家的近侧扇区外扩探测水陆交界，并按「已缓存 &gt; 近侧水边 &gt; 距玩家最近」排序，
///     避免抵达钓场边缘后被多余拉向水域中心或对岸。
/// </summary>
internal static class AutoFishShorePlanner
{
    private const float DEDUP_DISTANCE_SQ = 2.5f * 2.5f;
    private const float PLAYER_BUCKET_M   = 6.0f;

    internal static ReadOnlySpan<float> NearSideAngleOffsets =>
        [0f, 0.35f, -0.35f, 0.72f, -0.72f, 1.12f, -1.12f, 1.57f, -1.57f, 2.09f, -2.09f, 2.62f, -2.62f, MathF.PI];

    internal static float ComputeApproachAngle(Vector3 waterCenter, Vector3 playerPos)
    {
        var dx = playerPos.X - waterCenter.X;
        var dz = playerPos.Z - waterCenter.Z;
        return (dx * dx + dz * dz) > 0.25f ? MathF.Atan2(dz, dx) : 0f;
    }

    internal static List<float> BuildRadialSteps(float spotRadius)
    {
        ReadOnlySpan<float> template = [10f, 18f, 28f, 40f, 56f, 76f, 100f, 128f, 160f, 196f, 236f, 280f, 330f, 390f, 460f, 540f, 600f];
        var maxRadius = Math.Clamp(spotRadius * 1.15f, 36f, 600f);
        var steps = new List<float>(template.Length + 1);
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] <= maxRadius)
                steps.Add(template[i]);
        }

        if (steps.Count == 0 || maxRadius - steps[^1] >= 14f)
            steps.Add(maxRadius);

        return steps;
    }

    internal static List<FishShoreCandidate> RankShoreCandidates
    (
        IReadOnlyList<FishShoreCandidate> candidates,
        Vector3                           playerPos,
        Vector3                           waterCenter,
        int                               maxCount = 10
    )
    {
        if (candidates.Count == 0 || maxCount <= 0)
            return [];

        var scored = new List<(FishShoreCandidate Candidate, float PlayerDist, float WaterDistSq)>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            var pdx = c.Position.X - playerPos.X;
            var pdz = c.Position.Z - playerPos.Z;
            var wdx = c.Position.X - waterCenter.X;
            var wdz = c.Position.Z - waterCenter.Z;
            scored.Add((c, MathF.Sqrt(pdx * pdx + pdz * pdz), wdx * wdx + wdz * wdz));
        }

        scored.Sort(static (a, b) =>
        {
            if (a.Candidate.FromCache != b.Candidate.FromCache)
                return a.Candidate.FromCache ? -1 : 1;

            if (a.Candidate.CastVerified != b.Candidate.CastVerified)
                return a.Candidate.CastVerified ? -1 : 1;

            if (a.Candidate.IsShoreEdge != b.Candidate.IsShoreEdge)
                return a.Candidate.IsShoreEdge ? -1 : 1;

            // 玩家距离相近（6m 桶内）时优先取更贴近水面的岸边点，否则严格按距玩家最近升序，避免绕向钓场中央或对岸。
            var bucketA = MathF.Floor(a.PlayerDist / PLAYER_BUCKET_M);
            var bucketB = MathF.Floor(b.PlayerDist / PLAYER_BUCKET_M);
            var bucketCmp = bucketA.CompareTo(bucketB);
            if (bucketCmp != 0)
                return bucketCmp;

            var waterCmp = a.WaterDistSq.CompareTo(b.WaterDistSq);
            return waterCmp != 0 ? waterCmp : a.PlayerDist.CompareTo(b.PlayerDist);
        });

        var result = new List<FishShoreCandidate>(Math.Min(maxCount, scored.Count));
        for (var i = 0; i < scored.Count && result.Count < maxCount; i++)
        {
            var pos = scored[i].Candidate.Position;
            var duplicate = false;
            for (var j = 0; j < result.Count; j++)
            {
                if (Vector3.DistanceSquared(result[j].Position, pos) < DEDUP_DISTANCE_SQ)
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
                result.Add(scored[i].Candidate);
        }

        return result;
    }
}

public sealed partial class AutoFish
{
    private const int   MAX_CACHED_SPOTS        = 512;
    private const ulong WATER_MATERIAL_BIT      = 0x8000;
    private const ulong CAST_BLOCK_MATERIAL_BIT = 0x4000;
    private const ulong NON_WALKABLE_MATERIAL   = 0x200000;
    private const float MAX_WALKABLE_SLOPE_COS  = 0.57357645f; // cos(55°)
    private const float CAST_RAY_DISTANCE       = 89.44272f;   // sqrt(40^2 + 80^2)

    private static readonly RaycastHelper.RaycastOptions WalkableGroundOptions = new()
    {
        LayerMask = 1
    };

    private static readonly RaycastHelper.RaycastOptions WaterSurfaceOptions = new()
    {
        LayerMask     = 1,
        MaterialMask  = WATER_MATERIAL_BIT,
        MaterialValue = WATER_MATERIAL_BIT
    };

    private static readonly RaycastHelper.RaycastOptions CastBlockerOptions = new()
    {
        MaterialMask  = CAST_BLOCK_MATERIAL_BIT,
        MaterialValue = CAST_BLOCK_MATERIAL_BIT
    };

    /// <summary>
    ///     首次在某钓场成功进入钓鱼状态后记录实际可抛竿的地面坐标与朝向，后续优先复用。
    /// </summary>
    private void RecordSuccessfulSpotPosition(uint spotID, uint territoryID, Vector3 position, float rotation)
    {
        if (spotID == 0 || territoryID == 0 ||
            !float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            return;

        if (config.CachedSpots.TryGetValue(spotID, out var existing) &&
            existing.TerritoryID == territoryID &&
            Vector3.DistanceSquared(existing.ToVector3(), position) <= 0.25f * 0.25f &&
            MathF.Abs(existing.Rotation - rotation) <= 0.08f)
        {
            return;
        }

        if (config.CachedSpots.Count >= MAX_CACHED_SPOTS && !config.CachedSpots.ContainsKey(spotID))
        {
            uint oldestKey = 0;
            var oldestTime = long.MaxValue;
            foreach (var (k, v) in config.CachedSpots)
            {
                if (v.UpdatedAtUTC < oldestTime)
                {
                    oldestTime = v.UpdatedAtUTC;
                    oldestKey  = k;
                }
            }

            if (oldestKey != 0)
                config.CachedSpots.Remove(oldestKey);
        }

        config.CachedSpots[spotID] = new CachedFishingPosition
        {
            TerritoryID  = territoryID,
            X            = position.X,
            Y            = position.Y,
            Z            = position.Z,
            Rotation     = rotation,
            UpdatedAtUTC = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };
        saveConfig();
    }

    private void EvictCachedSpot(uint spotID)
    {
        if (spotID != 0 && config.CachedSpots.Remove(spotID))
            saveConfig();
    }

    internal static Vector3 ResolveSpotTeleportReference
    (
        uint                                           spotID,
        uint                                           territoryID,
        Vector3                                        waterCenter,
        IReadOnlyDictionary<uint, CachedFishingPosition> cachedSpots
    )
    {
        if (spotID != 0 &&
            cachedSpots.TryGetValue(spotID, out var cached) &&
            cached.TerritoryID == territoryID)
            return cached.ToVector3();

        if (spotID != 0 &&
            OmniFishCatalog.TryGetSpotShoreAnchors(spotID, out var anchors) &&
            anchors.Length > 0)
            return anchors[0].Position;

        return waterCenter;
    }

    /// <summary>
    ///     远距接近点解析（仅依赖全图 NavMesh 与已验证岸点，不依赖局部碰撞网格）：
    ///     优先复用已缓存成功钓位与离线实测岸点锚点；无锚点钓场在受控 IPC 预算内沿近侧射线搜索干燥水陆交界点。
    /// </summary>
    private Vector3 ResolveSpotApproachPoint(uint spotID, uint territoryID, Vector3 waterCenter, float spotRadius, Vector3 playerPos)
    {
        if (spotID != 0 &&
            config.CachedSpots.TryGetValue(spotID, out var cached) &&
            cached.TerritoryID == territoryID)
            return cached.ToVector3();

        var navReady = NavexIPC.IsPluginEnabled() && NavexIPC.IsGroundReady;

        if (spotID != 0 &&
            OmniFishCatalog.TryGetSpotShoreAnchors(spotID, out var anchors) &&
            anchors.Length > 0)
        {
            var bestAnchor = anchors[0].Position;
            var bestDistSq = float.MaxValue;
            for (var i = 0; i < anchors.Length; i++)
            {
                var pos = anchors[i].Position;
                var dx = pos.X - playerPos.X;
                var dz = pos.Z - playerPos.Z;
                var dSq = dx * dx + dz * dz;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestAnchor = pos;
                }
            }

            if (navReady &&
                TryQueryNearestFloorWithin(bestAnchor, 6f, maxVerticalDelta: 8.5f) is { } snappedAnchor &&
                !NavexIPC.QueryIsUnderwater(snappedAnchor))
            {
                return snappedAnchor;
            }

            return bestAnchor;
        }

        if (navReady)
        {
            var approachAngle = AutoFishShorePlanner.ComputeApproachAngle(waterCenter, playerPos);
            var radialSteps = AutoFishShorePlanner.BuildRadialSteps(spotRadius);
            var angleOffsets = AutoFishShorePlanner.NearSideAngleOffsets;

            var centerIsOnDryLand = NavexIPC.QueryGroundContains(waterCenter, 64f) &&
                                    !NavexIPC.QueryIsUnderwater(waterCenter);

            Vector3? bestEdge = null;
            var bestEdgeDistSq = float.MaxValue;
            Vector3? bestDry = null;
            var bestDryDistSq = float.MaxValue;
            var edgeHits = 0;
            var ipcProbes = 0;
            const int MAX_APPROACH_IPC_PROBES = 32;
            var baseProbeY = MathF.Abs(waterCenter.Y) > 0.01f ? waterCenter.Y : playerPos.Y;

            var testedFloors = new List<Vector3>(32);

            for (var aIdx = 0; aIdx < angleOffsets.Length && edgeHits < 2 && ipcProbes < MAX_APPROACH_IPC_PROBES; aIdx++)
            {
                var angle = approachAngle + angleOffsets[aIdx];
                var (sin, cos) = MathF.SinCos(angle);

                for (var rIdx = 0; rIdx < radialSteps.Count && ipcProbes < MAX_APPROACH_IPC_PROBES; rIdx++)
                {
                    ipcProbes++;
                    var r = radialSteps[rIdx];
                    var probe = new Vector3(waterCenter.X + cos * r, baseProbeY, waterCenter.Z + sin * r);
                    if (TryQueryNearestFloorWithin(probe, 8f, maxVerticalDelta: 48f) is not { } floor ||
                        NavexIPC.QueryIsUnderwater(floor))
                        continue;

                    var duplicateFloor = false;
                    for (var i = 0; i < testedFloors.Count; i++)
                    {
                        if (Vector3.DistanceSquared(testedFloors[i], floor) < 3.0f * 3.0f)
                        {
                            duplicateFloor = true;
                            break;
                        }
                    }

                    if (duplicateFloor)
                    {
                        if (!centerIsOnDryLand)
                            break;
                        continue;
                    }

                    testedFloors.Add(floor);

                    var pdx = floor.X - playerPos.X;
                    var pdz = floor.Z - playerPos.Z;
                    var pDistSq = pdx * pdx + pdz * pdz;

                    if (IsNearWaterOrMeshBoundary(floor, waterCenter))
                    {
                        edgeHits++;
                        if (pDistSq < bestEdgeDistSq)
                        {
                            bestEdgeDistSq = pDistSq;
                            bestEdge       = floor;
                        }

                        break;
                    }

                    if (pDistSq < bestDryDistSq)
                    {
                        bestDryDistSq = pDistSq;
                        bestDry       = floor;
                    }

                    if (!centerIsOnDryLand)
                        break;
                }
            }

            if (bestEdge is { } edgePoint)
                return edgePoint;

            if (bestDry is { } dryPoint)
                return dryPoint;

            var searchExtent = Math.Clamp(spotRadius * 1.4f, 65f, 620f);
            if (NavexNavigation.QueryNearestPointOnMesh(waterCenter, searchExtent, 64f) is { } nearMesh &&
                !NavexIPC.QueryIsUnderwater(nearMesh))
                return nearMesh;

            if (NavexIPC.QueryResolveWorldXZ(new(waterCenter.X, waterCenter.Z)) is { } resolved)
                return resolved;
        }

        var safeY = MathF.Abs(waterCenter.Y) > 0.01f ? waterCenter.Y : playerPos.Y;
        return new Vector3(waterCenter.X, safeY, waterCenter.Z);
    }

    /// <summary>
    ///     在玩家抵达钓场附近且局部碰撞网格已加载后，构建安全干燥岸点列表：
    ///     1. 优先复用已缓存钓位；
    ///     2. 直接通过 BGCollision 钓鱼水面材质 (0x8000) 探测河道/湖面并吸附至紧邻水面的可走河岸，
    ///        再以客户端同款抛竿射线验证可入水与正对水域朝向；
    ///     3. 若为沙海/云海/熔岩等无 0x8000 材质钓场，回退近侧水陆边界扫描并保留林荫/栈桥下地面点。
    /// </summary>
    private List<FishShoreCandidate> BuildShoreCandidates
    (
        uint       spotID,
        uint       territoryID,
        Vector3    waterCenter,
        float      spotRadius,
        Vector3    approachPos,
        Vector3    playerPos,
        out string diagnosticSummary
    )
    {
        var cachedCandidates = new List<FishShoreCandidate>(1);
        var castVerifiedSamples = new List<FishShoreCandidate>(8);
        var primarySamples = new List<FishShoreCandidate>(10);
        var groundOnlySamples = new List<FishShoreCandidate>(8);
        var testedPoints = new List<Vector3>(48);
        var rejectCounts = new Dictionary<string, int>(8);
        var navHits = 0;
        var underwaterSkips = 0;
        var waterSurfaceHits = 0;

        void RecordReject(string reason)
        {
            if (string.IsNullOrEmpty(reason))
                return;
            rejectCounts[reason] = rejectCounts.GetValueOrDefault(reason) + 1;
        }

        static bool IsDuplicate(List<FishShoreCandidate> target, Vector3 pt)
        {
            for (var i = 0; i < target.Count; i++)
            {
                if (Vector3.DistanceSquared(target[i].Position, pt) < 3.0f * 3.0f)
                    return true;
            }
            return false;
        }

        var navReady = NavexIPC.IsPluginEnabled() && NavexIPC.IsGroundReady;
        var ipcCalls = 0;
        const int MAX_SHORE_IPC_CALLS = 44;

        bool TryAcceptCastVerifiedBank(Vector3 probe, float startYOffset = 1.5f, float? preferredRotHint = null)
        {
            for (var i = 0; i < testedPoints.Count; i++)
            {
                if (Vector3.DistanceSquared(testedPoints[i], probe) < 2.5f * 2.5f)
                    return false;
            }
            testedPoints.Add(probe);

            // 先执行微秒级原生碰撞与抛竿入水射线，仅在均通过后才做跨插件 NavMesh IPC 校验，避免单帧数百次 IPC 卡顿。
            if (!TryFindWalkableGround(probe, probe.Y + startYOffset, out var bankGround, out var submerged))
            {
                RecordReject("walkable");
                return false;
            }

            if (submerged)
            {
                underwaterSkips++;
                return false;
            }

            float exactRot;
            if (preferredRotHint.HasValue && CanCastIntoWater(bankGround, preferredRotHint.Value))
            {
                exactRot = preferredRotHint.Value;
            }
            else
            {
                if (!TryFindBestCastWaterRotation(bankGround, rayCount: 8, out _, out var hits) || hits <= 0)
                    return false;

                TryFindBestCastWaterRotation(bankGround, rayCount: 16, out exactRot, out _);
            }

            if (NavexIPC.IsPluginEnabled() && ipcCalls < MAX_SHORE_IPC_CALLS)
            {
                navHits++;
                ipcCalls++;
                if (NavexIPC.QueryIsUnderwater(bankGround))
                {
                    underwaterSkips++;
                    return false;
                }

                if (navReady)
                {
                    ipcCalls++;
                    if (!NavexIPC.QueryGroundContains(bankGround, 2.5f))
                    {
                        RecordReject("mesh_contains");
                        return false;
                    }
                }
            }

            if (!IsDuplicate(castVerifiedSamples, bankGround))
                castVerifiedSamples.Add(new FishShoreCandidate(bankGround, PreferredRotation: exactRot, FromCache: false, IsShoreEdge: true, CastVerified: true));
            return true;
        }

        bool HasEnoughCastVerifiedDiversity()
        {
            if (castVerifiedSamples.Count < 4)
                return false;

            // 确保至少保留 2 个相距 >= 11m 的可抛岸点，供警戒换位使用
            var first = castVerifiedSamples[0].Position;
            for (var i = 1; i < castVerifiedSamples.Count; i++)
            {
                if (Vector3.DistanceSquared(first, castVerifiedSamples[i].Position) >= 11f * 11f)
                    return castVerifiedSamples.Count >= 6;
            }
            return false;
        }

        bool TryAcceptCandidate(Vector3 candidate, out bool acceptedAsShoreEdge, float? fallbackRotation = null)
        {
            acceptedAsShoreEdge = false;
            for (var i = 0; i < testedPoints.Count; i++)
            {
                if (Vector3.DistanceSquared(testedPoints[i], candidate) < 2.5f * 2.5f)
                    return false;
            }
            testedPoints.Add(candidate);

            if (ipcCalls >= MAX_SHORE_IPC_CALLS)
                return false;

            navHits++;
            ipcCalls++;
            if (NavexIPC.IsPluginEnabled() && NavexIPC.QueryIsUnderwater(candidate))
            {
                underwaterSkips++;
                return false;
            }

            if (IsValidDryGroundCandidate(candidate, inFlightCheck: true, out var verifiedFlight, out var flightReject))
            {
                var castOk = TryFindBestCastWaterRotation(verifiedFlight, rayCount: 16, out var castRot, out _);
                acceptedAsShoreEdge = castOk || fallbackRotation.HasValue || (ipcCalls < MAX_SHORE_IPC_CALLS && IsNearWaterOrMeshBoundary(verifiedFlight, waterCenter));
                if (!castOk && !fallbackRotation.HasValue)
                    ipcCalls += 4;
                var entry = new FishShoreCandidate(
                    verifiedFlight,
                    PreferredRotation: castOk ? castRot : fallbackRotation,
                    FromCache: false,
                    IsShoreEdge: acceptedAsShoreEdge,
                    CastVerified: castOk);
                if (castOk)
                {
                    if (!IsDuplicate(castVerifiedSamples, verifiedFlight))
                        castVerifiedSamples.Add(entry);
                }
                else if (!IsDuplicate(primarySamples, verifiedFlight))
                {
                    primarySamples.Add(entry);
                }
                return true;
            }

            RecordReject(flightReject);

            // 树冠/栈桥/洞穴顶棚下飞行足迹可能被遮挡，保留通过地面级/可走地面校验的岸点。
            Vector3 verifiedGround;
            var hasGround = IsValidDryGroundCandidate(candidate, inFlightCheck: false, out verifiedGround, out _);
            if (!hasGround &&
                TryFindWalkableGround(candidate, candidate.Y + 1.5f, out verifiedGround, out var submerged) &&
                !submerged &&
                (!navReady || (++ipcCalls <= MAX_SHORE_IPC_CALLS && NavexIPC.QueryGroundContains(verifiedGround, 2.5f))))
            {
                hasGround = true;
            }

            if (hasGround)
            {
                var castOk = TryFindBestCastWaterRotation(verifiedGround, rayCount: 16, out var castRot, out _);
                acceptedAsShoreEdge = castOk || fallbackRotation.HasValue || (ipcCalls < MAX_SHORE_IPC_CALLS && IsNearWaterOrMeshBoundary(verifiedGround, waterCenter));
                if (!castOk && !fallbackRotation.HasValue)
                    ipcCalls += 4;
                var entry = new FishShoreCandidate(
                    verifiedGround,
                    PreferredRotation: castOk ? castRot : fallbackRotation,
                    FromCache: false,
                    IsShoreEdge: acceptedAsShoreEdge,
                    CastVerified: castOk);
                if (castOk)
                {
                    if (!IsDuplicate(castVerifiedSamples, verifiedGround))
                        castVerifiedSamples.Add(entry);
                }
                else if (groundOnlySamples.Count < 6 && !IsDuplicate(groundOnlySamples, verifiedGround))
                {
                    groundOnlySamples.Add(entry);
                }
                return true;
            }

            return false;
        }

        if (spotID != 0 &&
            config.CachedSpots.TryGetValue(spotID, out var cached) &&
            cached.TerritoryID == territoryID)
        {
            var cachedPos = cached.ToVector3();
            if (IsValidDryGroundCandidate(cachedPos, inFlightCheck: true, out var verifiedCached, out _) ||
                IsValidDryGroundCandidate(cachedPos, inFlightCheck: false, out verifiedCached, out _) ||
                (TryFindWalkableGround(cachedPos, cachedPos.Y + 1.5f, out verifiedCached, out var sub) && !sub))
            {
                cachedCandidates.Add(new FishShoreCandidate(verifiedCached, cached.Rotation, FromCache: true, IsShoreEdge: true, CastVerified: true));
            }
            else if (!navReady)
            {
                cachedCandidates.Add(new FishShoreCandidate(cachedPos, cached.Rotation, FromCache: true, IsShoreEdge: true, CastVerified: true));
            }
        }

        if (spotID != 0 && OmniFishCatalog.TryGetSpotShoreAnchors(spotID, out var catalogAnchors))
        {
            for (var i = 0; i < catalogAnchors.Length; i++)
            {
                var anchor = catalogAnchors[i];
                if (!TryAcceptCastVerifiedBank(anchor.Position, startYOffset: 2.0f, preferredRotHint: anchor.Rotation))
                    TryAcceptCandidate(anchor.Position, out _, fallbackRotation: anchor.Rotation);
            }
        }

        var baseRadius = Math.Clamp(spotRadius, 20f, 560f);
        var maxSpotDist = MathF.Max(baseRadius * 1.45f, 120f);
        var maxSpotDistSq = maxSpotDist * maxSpotDist;

        // 1. 先测玩家当前立足点与接近点：若已处于可抛竿水边，直接原地起竿。
        var playerDistToWater = Vector2.Distance(new(playerPos.X, playerPos.Z), new(waterCenter.X, waterCenter.Z));
        if (playerDistToWater <= maxSpotDist)
            TryAcceptCastVerifiedBank(playerPos);

        if (approachPos != Vector3.Zero)
            TryAcceptCastVerifiedBank(approachPos);

        // 2. 以 0x8000 钓鱼水面材质过滤射线穿透树冠直接探测周边河道/湖面，再向近岸吸附并验证可抛竿。
        var discoveredWater = new List<(Vector3 Point, float PlayerDistSq)>(16);
        var minDiscoveredWaterY = float.PositiveInfinity;
        if (!HasEnoughCastVerifiedDiversity())
        {
            ReadOnlySpan<float> waterProbeRadii = [8f, 18f, 32f, 48f, 68f, 92f];
            const int WATER_PROBE_ANGLES = 12;
            var hasKnownCenterY = MathF.Abs(waterCenter.Y) > 0.01f;
            var lowProbeTopY = hasKnownCenterY ? waterCenter.Y + 14f : float.NaN;
            var highProbeTopY = MathF.Max(playerPos.Y, hasKnownCenterY ? waterCenter.Y : playerPos.Y) + 55f;

            for (var rIdx = 0; rIdx < waterProbeRadii.Length; rIdx++)
            {
                var r = waterProbeRadii[rIdx];
                for (var aIdx = 0; aIdx < WATER_PROBE_ANGLES; aIdx++)
                {
                    var ang = aIdx * (MathF.Tau / WATER_PROBE_ANGLES);
                    var (sin, cos) = MathF.SinCos(ang);
                    var wx = playerPos.X + cos * r;
                    var wz = playerPos.Z + sin * r;

                    var wdx = wx - waterCenter.X;
                    var wdz = wz - waterCenter.Z;
                    if (wdx * wdx + wdz * wdz > maxSpotDistSq)
                        continue;

                    RaycastHit wHit;
                    var hitWater = false;
                    if (!float.IsNaN(lowProbeTopY) && highProbeTopY > lowProbeTopY + 10f)
                        hitWater = RaycastHelper.TryRaycast(new Vector3(wx, lowProbeTopY, wz), -Vector3.UnitY, out wHit, 60f, WaterSurfaceOptions);
                    else
                        wHit = default;

                    if (!hitWater && !RaycastHelper.TryRaycast(new Vector3(wx, highProbeTopY, wz), -Vector3.UnitY, out wHit, 180f, WaterSurfaceOptions))
                        continue;

                    waterSurfaceHits++;
                    if (wHit.Point.Y < minDiscoveredWaterY)
                        minDiscoveredWaterY = wHit.Point.Y;

                    var dupWater = false;
                    for (var i = 0; i < discoveredWater.Count; i++)
                    {
                        if (Vector3.DistanceSquared(discoveredWater[i].Point, wHit.Point) < 10f * 10f)
                        {
                            dupWater = true;
                            break;
                        }
                    }

                    if (!dupWater)
                    {
                        var pdx = wHit.Point.X - playerPos.X;
                        var pdz = wHit.Point.Z - playerPos.Z;
                        discoveredWater.Add((wHit.Point, pdx * pdx + pdz * pdz));
                    }
                }
            }
        }

        if (discoveredWater.Count > 0)
        {
            discoveredWater.Sort(static (a, b) => a.PlayerDistSq.CompareTo(b.PlayerDistSq));
            waterCenter = waterCenter with { Y = discoveredWater[0].Point.Y };

            var waterBudget = Math.Min(8, discoveredWater.Count);
            ReadOnlySpan<float> bankAngles = [0f, 0.95f, -0.95f];
            ReadOnlySpan<float> bankDists = [4.0f, 8.5f];

            for (var wIdx = 0; wIdx < waterBudget && !HasEnoughCastVerifiedDiversity(); wIdx++)
            {
                var wPt = discoveredWater[wIdx].Point;

                if (navReady && ipcCalls < MAX_SHORE_IPC_CALLS &&
                    TryQueryNearestFloorWithin(wPt, 18f, maxVerticalDelta: 8.5f) is { } nearBank)
                {
                    ipcCalls++;
                    TryAcceptCastVerifiedBank(nearBank);
                }

                var toPlayerX = playerPos.X - wPt.X;
                var toPlayerZ = playerPos.Z - wPt.Z;
                var baseAng = toPlayerX * toPlayerX + toPlayerZ * toPlayerZ > 0.25f
                    ? MathF.Atan2(toPlayerZ, toPlayerX)
                    : 0f;

                for (var bAng = 0; bAng < bankAngles.Length && !HasEnoughCastVerifiedDiversity(); bAng++)
                {
                    var (bsin, bcos) = MathF.SinCos(baseAng + bankAngles[bAng]);
                    for (var bDist = 0; bDist < bankDists.Length && !HasEnoughCastVerifiedDiversity(); bDist++)
                    {
                        var probe = new Vector3(wPt.X + bcos * bankDists[bDist], wPt.Y + 1.8f, wPt.Z + bsin * bankDists[bDist]);
                        TryAcceptCastVerifiedBank(probe, startYOffset: 2.2f);
                    }
                }
            }

            // 洞穴/峡谷水面（如圣洁池 #112）朝向玩家一侧可能为岩壁，全向 360° 贴水面高度扫描洞内平缓岸边，严禁穿透洞顶吸附至山顶。
            if (castVerifiedSamples.Count < 2)
            {
                const int FULL_BANK_ANGLES = 12;
                ReadOnlySpan<float> fullBankDists = [3.5f, 7.5f, 12.5f, 18.5f];
                var fullWaterBudget = Math.Min(6, discoveredWater.Count);
                for (var wIdx = 0; wIdx < fullWaterBudget && !HasEnoughCastVerifiedDiversity(); wIdx++)
                {
                    var wPt = discoveredWater[wIdx].Point;
                    for (var aIdx = 0; aIdx < FULL_BANK_ANGLES && !HasEnoughCastVerifiedDiversity(); aIdx++)
                    {
                        var (bsin, bcos) = MathF.SinCos(aIdx * (MathF.Tau / FULL_BANK_ANGLES));
                        for (var dIdx = 0; dIdx < fullBankDists.Length && !HasEnoughCastVerifiedDiversity(); dIdx++)
                        {
                            var probe = new Vector3(wPt.X + bcos * fullBankDists[dIdx], wPt.Y + 1.8f, wPt.Z + bsin * fullBankDists[dIdx]);
                            TryAcceptCastVerifiedBank(probe, startYOffset: 2.5f);
                        }
                    }
                }
            }
        }

        // 3. 非 0x8000 材质钓场（沙海/云海/熔岩/宇宙）或水面尚超出 92m 时的补充扫描
        if (castVerifiedSamples.Count < 2 && ipcCalls < MAX_SHORE_IPC_CALLS)
        {
            var maxAllowedDryY = waterSurfaceHits > 0 && float.IsFinite(minDiscoveredWaterY)
                ? minDiscoveredWaterY + 12f
                : float.PositiveInfinity;

            if (playerDistToWater <= maxSpotDist && playerPos.Y <= maxAllowedDryY)
                TryAcceptCandidate(playerPos, out _);

            if (approachPos != Vector3.Zero && approachPos.Y <= maxAllowedDryY)
                TryAcceptCandidate(approachPos, out _);

            var approachAngle = AutoFishShorePlanner.ComputeApproachAngle(waterCenter, playerPos);
            var radialSteps = AutoFishShorePlanner.BuildRadialSteps(baseRadius);
            var angleOffsets = AutoFishShorePlanner.NearSideAngleOffsets;
            var maxFloorDeltaY = waterSurfaceHits > 0 ? 10f : 36f;

            for (var aIdx = 0; aIdx < angleOffsets.Length && primarySamples.Count + castVerifiedSamples.Count < 8 && ipcCalls < MAX_SHORE_IPC_CALLS; aIdx++)
            {
                var angle = approachAngle + angleOffsets[aIdx];
                var (sin, cos) = MathF.SinCos(angle);
                var dryHitsOnRay = 0;

                for (var rIdx = 0; rIdx < radialSteps.Count && primarySamples.Count + castVerifiedSamples.Count < 8 && ipcCalls < MAX_SHORE_IPC_CALLS; rIdx++)
                {
                    var r = radialSteps[rIdx];
                    var baseY = MathF.Abs(waterCenter.Y) > 0.01f ? waterCenter.Y : playerPos.Y;
                    var probeXZ = new Vector3(waterCenter.X + cos * r, baseY + 4f, waterCenter.Z + sin * r);

                    Vector3? resolved = null;
                    if (navReady)
                    {
                        ipcCalls++;
                        resolved = TryQueryNearestFloorWithin(probeXZ, 8f, maxFloorDeltaY);
                    }
                    else if (BGCollisionModule.RaycastMaterialFilter(probeXZ + new Vector3(0f, 20f, 0f), -Vector3.UnitY, out var hit, 120f))
                    {
                        resolved = hit.Point;
                    }

                    if (resolved is not { } candidate || candidate.Y > maxAllowedDryY)
                        continue;

                    if (TryAcceptCandidate(candidate, out var isEdge))
                    {
                        dryHitsOnRay++;
                        if (isEdge || dryHitsOnRay >= 2)
                            break;
                    }
                }
            }

            if (castVerifiedSamples.Count == 0 && primarySamples.Count == 0 && groundOnlySamples.Count == 0 && navReady && waterSurfaceHits == 0)
            {
                var fallbackExtent = Math.Clamp(baseRadius * 1.5f, 80f, 620f);
                if (NavexNavigation.QueryNearestPointOnMesh(waterCenter, fallbackExtent, 64f) is { } nearWater)
                    TryAcceptCandidate(nearWater, out _);
            }
        }

        if (waterSurfaceHits > 0 && float.IsFinite(minDiscoveredWaterY))
        {
            var roofCutoffY = minDiscoveredWaterY + 12f;
            primarySamples.RemoveAll(c => !c.CastVerified && c.Position.Y > roofCutoffY);
            groundOnlySamples.RemoveAll(c => !c.CastVerified && c.Position.Y > roofCutoffY);
        }

        var pool = new List<FishShoreCandidate>(cachedCandidates.Count + castVerifiedSamples.Count + primarySamples.Count + groundOnlySamples.Count);
        pool.AddRange(cachedCandidates);
        pool.AddRange(castVerifiedSamples);
        // 保留树荫/栈桥下地面点与开阔点同池按水边优先级排序，避免开阔内陆点挤掉树荫河岸。
        if (castVerifiedSamples.Count < 4)
        {
            pool.AddRange(primarySamples);
            pool.AddRange(groundOnlySamples);
        }

        var ranked = AutoFishShorePlanner.RankShoreCandidates(pool, playerPos, waterCenter, maxCount: 10);

        var topReject = "none";
        var topRejectCount = 0;
        foreach (var (k, v) in rejectCounts)
        {
            if (v > topRejectCount)
            {
                topReject      = k;
                topRejectCount = v;
            }
        }

        var edgeCount = 0;
        var castOkCount = 0;
        for (var i = 0; i < ranked.Count; i++)
        {
            if (ranked[i].IsShoreEdge)
                edgeCount++;
            if (ranked[i].CastVerified)
                castOkCount++;
        }

        diagnosticSummary =
            $"center=({waterCenter.X:F1},{waterCenter.Y:F1},{waterCenter.Z:F1}) r={baseRadius:F1} " +
            $"playerDistXZ={playerDistToWater:F1} waterHits={waterSurfaceHits} castOk={castOkCount} " +
            $"navHits={navHits} uw={underwaterSkips} primary={primarySamples.Count} ground={groundOnlySamples.Count} " +
            $"edge={edgeCount} topReject={topReject}({topRejectCount})";

        return ranked;
    }

    private static bool IsWaterMaterial(ulong material) =>
        (material & WATER_MATERIAL_BIT) != 0;

    private static bool IsWalkableTerrainHit(in RaycastHit hit)
    {
        if ((hit.Material & 0x1F) == 17 || (hit.Material & NON_WALKABLE_MATERIAL) != 0)
            return false;

        return AutoMount.TryResolveHitNormal(in hit, out var normal) && normal.Y >= MAX_WALKABLE_SLOPE_COS;
    }

    internal static bool TryFindWalkableGround(Vector3 position, float startY, out Vector3 groundPos, out bool submergedInWater)
    {
        groundPos        = default;
        submergedInWater = false;
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            return false;

        var origin = new Vector3(position.X, MathF.Max(position.Y, startY) + 2f, position.Z);
        var highestWaterY = float.NegativeInfinity;

        for (var step = 0; step < 6; step++)
        {
            if (!RaycastHelper.TryRaycast(origin, -Vector3.UnitY, out var hit, 256f, WalkableGroundOptions))
                return false;

            if (IsWaterMaterial(hit.Material))
            {
                if (hit.Point.Y > highestWaterY)
                    highestWaterY = hit.Point.Y;
                origin = hit.Point + new Vector3(0f, -0.05f, 0f);
                continue;
            }

            if (!IsWalkableTerrainHit(in hit))
            {
                origin = hit.Point + new Vector3(0f, -0.05f, 0f);
                continue;
            }

            submergedInWater = highestWaterY > hit.Point.Y + 0.35f;
            groundPos        = hit.Point + new Vector3(0f, 0.05f, 0f);
            return true;
        }

        return false;
    }

    /// <summary>
    ///     使用 FFXIV 客户端抛竿几何（眼高 0.87m -> 竿尖前 2m 高 2m 避障 + 前 40m 下 80m 射线命中 0x8000 水面材质）
    ///     校验某站立坐标与朝向能否直接入水抛竿。
    /// </summary>
    internal static bool CanCastIntoWater(Vector3 standPos, float rotation)
    {
        var (sin, cos) = MathF.SinCos(rotation);
        var forward = new Vector3(sin, 0f, cos);
        var eyeOrigin = standPos + new Vector3(0f, 0.87f, 0f);
        var castOrigin = standPos + new Vector3(0f, 2.0f, 0f) + forward * 2.0f;

        if (RaycastHelper.TryRaycastBetween(eyeOrigin, castOrigin, out _, CastBlockerOptions))
            return false;

        var castDir = Vector3.Normalize(forward * 40f - Vector3.UnitY * 80f);
        return RaycastHelper.TryRaycast(castOrigin, castDir, out var hit, CAST_RAY_DISTANCE) &&
               IsWaterMaterial(hit.Material);
    }

    internal static bool TryFindBestCastWaterRotation(Vector3 standPos, int rayCount, out float bestRotation, out int hitCount)
    {
        bestRotation = 0f;
        hitCount     = 0;
        if (rayCount <= 0 || rayCount > 32)
            return false;

        Span<bool> hits = stackalloc bool[rayCount];
        var step = MathF.Tau / rayCount;
        for (var i = 0; i < rayCount; i++)
        {
            if (CanCastIntoWater(standPos, i * step))
            {
                hits[i] = true;
                hitCount++;
            }
        }

        if (hitCount == 0)
            return false;

        var bestStart = 0;
        var bestLen = 0;
        if (hitCount == rayCount)
        {
            bestLen = rayCount;
        }
        else
        {
            for (var i = 0; i < rayCount; i++)
            {
                if (!hits[i] || hits[(i + rayCount - 1) % rayCount])
                    continue;

                var len = 0;
                while (len < rayCount && hits[(i + len) % rayCount])
                    len++;

                if (len > bestLen)
                {
                    bestLen   = len;
                    bestStart = i;
                }
            }
        }

        var centerIdx = bestStart + (bestLen - 1) * 0.5f;
        var rot = (centerIdx * step) % MathF.Tau;
        if (rot > MathF.PI)
            rot -= MathF.Tau;
        bestRotation = rot;
        return true;
    }

    /// <summary>
    ///     判断干燥点是否贴近钓场水陆交界：沿朝向水域中心及正交四方向前探 4.5m/9.5m，
    ///     命中水体或离开可行走地面网格即视为水边（兼顾蜿蜒河道）。
    /// </summary>
    private static bool IsNearWaterOrMeshBoundary(Vector3 dryPoint, Vector3 waterCenter)
    {
        if (!NavexIPC.IsPluginEnabled() || !NavexIPC.IsGroundReady)
            return false;

        var dx = waterCenter.X - dryPoint.X;
        var dz = waterCenter.Z - dryPoint.Z;
        var distSq = dx * dx + dz * dz;
        var dirX = distSq > 0.25f ? dx / MathF.Sqrt(distSq) : 1f;
        var dirZ = distSq > 0.25f ? dz / MathF.Sqrt(distSq) : 0f;

        Span<Vector2> dirs =
        [
            new(dirX, dirZ),
            new(-dirZ, dirX),
            new(dirZ, -dirX),
            new(-dirX, -dirZ)
        ];
        ReadOnlySpan<float> stepDistances = [4.5f, 9.5f];

        for (var dIdx = 0; dIdx < dirs.Length; dIdx++)
        {
            for (var sIdx = 0; sIdx < stepDistances.Length; sIdx++)
            {
                var d = stepDistances[sIdx];
                var probe = new Vector3(dryPoint.X + dirs[dIdx].X * d, dryPoint.Y, dryPoint.Z + dirs[dIdx].Y * d);
                if (NavexIPC.QueryIsUnderwater(probe) || !NavexIPC.QueryGroundContains(probe, 8f))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     优先使用 FFXIV 抛竿水面射线 (0x8000) 求取开阔水面正中朝向；
    ///     若为沙海/云海/熔岩等无 0x8000 材质钓场，回退 16 方位 NavMesh 边界与下坡探测。
    /// </summary>
    private static float ResolveBestWaterFacingRotation(Vector3 standPos, Vector3 waterCenter)
    {
        if (TryFindBestCastWaterRotation(standPos, rayCount: 16, out var exactWaterRot, out _))
            return exactWaterRot;

        var wdx = waterCenter.X - standPos.X;
        var wdz = waterCenter.Z - standPos.Z;
        var waterLenSq = wdx * wdx + wdz * wdz;
        var fallbackRot = waterLenSq > 0.01f ? MathF.Atan2(wdx, wdz) : 0f;
        var toWaterX = waterLenSq > 0.01f ? wdx / MathF.Sqrt(waterLenSq) : 0f;
        var toWaterZ = waterLenSq > 0.01f ? wdz / MathF.Sqrt(waterLenSq) : 1f;

        const int RAY_COUNT = 16;
        Span<float> scores = stackalloc float[RAY_COUNT];
        ReadOnlySpan<float> radii = [4.5f, 9.5f, 15.5f];
        ReadOnlySpan<float> uwWeights = [4.0f, 3.0f, 2.0f];
        ReadOnlySpan<float> offMeshWeights = [2.8f, 2.0f, 1.2f];
        var navReady = NavexIPC.IsPluginEnabled() && NavexIPC.IsGroundReady;

        for (var i = 0; i < RAY_COUNT; i++)
        {
            var rot = i * (MathF.Tau / RAY_COUNT);
            var (sin, cos) = MathF.SinCos(rot);
            var score = (sin * toWaterX + cos * toWaterZ) * 0.35f;

            for (var rIdx = 0; rIdx < radii.Length; rIdx++)
            {
                var d = radii[rIdx];
                var probe = new Vector3(standPos.X + sin * d, standPos.Y, standPos.Z + cos * d);

                if (navReady)
                {
                    if (NavexIPC.QueryIsUnderwater(probe))
                    {
                        score += uwWeights[rIdx];
                    }
                    else if (!NavexIPC.QueryGroundContains(probe, 5.5f))
                    {
                        score += offMeshWeights[rIdx];
                    }
                    else if (TryQueryNearestFloorWithin(probe, 2.5f) is { } floor)
                    {
                        var drop = standPos.Y - floor.Y;
                        if (drop >= 1.2f)
                            score += Math.Clamp(drop * 0.45f, 0f, 2.0f);
                        else if (drop <= -1.5f)
                            score -= 1.5f;
                    }
                }
                else
                {
                    var rayOrigin = new Vector3(probe.X, standPos.Y + 2.0f, probe.Z);
                    if (!BGCollisionModule.RaycastMaterialFilter(rayOrigin, -Vector3.UnitY, out var hit, 25f))
                    {
                        score += offMeshWeights[rIdx];
                    }
                    else
                    {
                        var drop = standPos.Y - hit.Point.Y;
                        if (drop >= 1.2f)
                            score += Math.Clamp(drop * 0.45f, 0f, 2.0f);
                        else if (drop <= -1.5f)
                            score -= 1.5f;
                    }
                }
            }

            scores[i] = score;
        }

        var bestIdx = -1;
        var bestSmoothed = 0.6f;
        for (var i = 0; i < RAY_COUNT; i++)
        {
            var prev = scores[(i + RAY_COUNT - 1) % RAY_COUNT];
            var next = scores[(i + 1) % RAY_COUNT];
            var smoothed = scores[i] + (prev + next) * 0.5f;
            if (smoothed > bestSmoothed)
            {
                bestSmoothed = smoothed;
                bestIdx      = i;
            }
        }

        if (bestIdx < 0)
            return fallbackRot;

        var bestRot = bestIdx * (MathF.Tau / RAY_COUNT);
        return bestRot > MathF.PI ? bestRot - MathF.Tau : bestRot;
    }

    internal static bool IsFloorWithinBounds(Vector3 probe, Vector3 floor, float halfExtentXZ, float maxVerticalDelta)
    {
        var dx = floor.X - probe.X;
        var dz = floor.Z - probe.Z;
        return dx * dx + dz * dz <= halfExtentXZ * halfExtentXZ &&
               MathF.Abs(floor.Y - probe.Y) <= maxVerticalDelta;
    }

    private static Vector3? TryQueryNearestFloorWithin(Vector3 probe, float halfExtentXZ, float maxVerticalDelta = 24f)
    {
        if (NavexIPC.QueryGroundNearestPoint(probe, halfExtentXZ, maxVerticalDelta) is not { } floor)
            return null;

        return IsFloorWithinBounds(probe, floor, halfExtentXZ, maxVerticalDelta) ? floor : null;
    }

    private static bool IsValidDryGroundCandidate
    (
        Vector3     point,
        bool        inFlightCheck,
        out Vector3 verifiedGround,
        out string  rejectReason
    )
    {
        verifiedGround = point;
        rejectReason   = string.Empty;
        if (NavexIPC.IsPluginEnabled() && NavexIPC.QueryIsUnderwater(point))
        {
            rejectReason = "underwater";
            return false;
        }

        // 飞行校验从地面上方 1.5m 下探，地面校验从 0.6m 下探，避免树冠/码头雨棚遮挡触发误拒。
        var probe = point + new Vector3(0f, inFlightCheck ? 1.5f : 0.6f, 0f);
        if (AutoMount.TryGetNormalDismountGround(probe, inFlight: inFlightCheck, out var ground, out rejectReason))
        {
            verifiedGround = ground;
            return true;
        }

        return false;
    }

    private static bool TryResolveFishingSpotCenter(uint spotID, out uint territoryID, out Vector3 worldCenter, out float spotRadius)
    {
        territoryID = 0;
        worldCenter = Vector3.Zero;
        spotRadius  = 24f;

        if (spotID == 0 || !LuminaGetter.TryGetRow<FishingSpot>(spotID, out var spot) || spot.TerritoryType.RowId <= 1)
            return false;

        territoryID = spot.TerritoryType.RowId;

        if (!LuminaGetter.TryGetRow<TerritoryType>(territoryID, out var terr) || !terr.Map.IsValid)
            return false;

        var map = terr.Map.Value;
        spotRadius = OmniFishCatalog.ComputeSpotWorldRadius(spot.Radius, map.SizeFactor);

        var world2D = PositionHelper.TextureToWorld(new(spot.X, spot.Z), map);
        var worldX = world2D.X;
        var worldZ = world2D.Y;
        var worldY = 0f;

        if (OmniFishCatalog.TryGetSpotShoreAnchors(spotID, out var anchors) && anchors.Length > 0)
        {
            worldCenter = new Vector3(worldX, anchors[0].Position.Y, worldZ);
            return true;
        }

        if (DalamudServices.ClientState.TerritoryType == territoryID)
        {
            if (NavexIPC.IsPluginEnabled() &&
                NavexIPC.QueryResolveWorldXZ(new(worldX, worldZ)) is { } resolved)
            {
                worldCenter = resolved;
                return true;
            }

            var top = new Vector3(worldX, 300f, worldZ);
            if (RaycastHelper.TryGetGroundHeight(top, out var groundY, 600f))
                worldY = groundY;
        }

        worldCenter = new Vector3(worldX, worldY, worldZ);
        return true;
    }

    private readonly record struct TerritorySpotEntry(uint SpotID, string Name, Vector2 WorldXZ);

    private static readonly Dictionary<uint, TerritorySpotEntry[]> TerritorySpotsCache = [];

    private static bool TryResolveNearestFishingSpot
    (
        uint       territoryID,
        Vector3    playerPos,
        out uint   spotID,
        out string spotName
    )
    {
        spotID   = 0;
        spotName = string.Empty;
        if (territoryID <= 1)
            return false;

        if (!TerritorySpotsCache.TryGetValue(territoryID, out var entries))
        {
            entries = BuildTerritorySpots(territoryID);
            TerritorySpotsCache[territoryID] = entries;
        }

        if (entries.Length == 0)
            return false;

        var playerXZ = new Vector2(playerPos.X, playerPos.Z);
        var bestDistSq = float.PositiveInfinity;
        var bestIdx = -1;
        for (var i = 0; i < entries.Length; i++)
        {
            var distSq = Vector2.DistanceSquared(entries[i].WorldXZ, playerXZ);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestIdx    = i;
            }
        }

        if (bestIdx < 0)
            return false;

        spotID   = entries[bestIdx].SpotID;
        spotName = entries[bestIdx].Name;
        return true;
    }

    private static TerritorySpotEntry[] BuildTerritorySpots(uint territoryID)
    {
        if (!LuminaGetter.TryGetRow<TerritoryType>(territoryID, out var terr) || !terr.Map.IsValid)
            return [];

        var map = terr.Map.Value;
        var list = new List<TerritorySpotEntry>(8);
        foreach (var spot in LuminaGetter.Get<FishingSpot>())
        {
            if (spot.RowId == 0 || spot.TerritoryType.RowId != territoryID)
                continue;

            var name = spot.PlaceName.IsValid ? spot.PlaceName.Value.Name.ToString() : string.Empty;
            var worldXZ = PositionHelper.TextureToWorld(new(spot.X, spot.Z), map);
            list.Add(new TerritorySpotEntry(spot.RowId, name, worldXZ));
        }

        return list.ToArray();
    }
}
