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
    bool    IsShoreEdge = false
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
        ReadOnlySpan<float> template = [10f, 18f, 28f, 40f, 56f, 76f, 100f, 128f, 160f, 196f, 236f, 280f];
        var maxRadius = Math.Clamp(spotRadius * 1.15f, 36f, 300f);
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
    private const int MAX_CACHED_SPOTS = 512;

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

    /// <summary>
    ///     远距接近点解析（仅依赖全图 NavMesh，不依赖局部碰撞网格）：
    ///     优先复用已缓存成功钓位；否则沿水域中心朝向玩家的近侧射线外扩搜索首个干燥水陆交界点，
    ///     保证首次赴钓场直接飞向最近岸边而非水域中央。
    /// </summary>
    private Vector3 ResolveSpotApproachPoint(uint spotID, uint territoryID, Vector3 waterCenter, float spotRadius, Vector3 playerPos)
    {
        if (spotID != 0 &&
            config.CachedSpots.TryGetValue(spotID, out var cached) &&
            cached.TerritoryID == territoryID)
            return cached.ToVector3();

        if (NavexIPC.IsPluginEnabled() && NavexIPC.IsGroundReady)
        {
            var approachAngle = AutoFishShorePlanner.ComputeApproachAngle(waterCenter, playerPos);
            var radialSteps = AutoFishShorePlanner.BuildRadialSteps(spotRadius);
            var angleOffsets = AutoFishShorePlanner.NearSideAngleOffsets;

            Vector3? bestEdge = null;
            var bestEdgeDistSq = float.MaxValue;
            Vector3? bestDry = null;
            var bestDryDistSq = float.MaxValue;
            var edgeHits = 0;

            var testedFloors = new List<Vector3>(32);

            for (var aIdx = 0; aIdx < angleOffsets.Length && edgeHits < 4; aIdx++)
            {
                var angle = approachAngle + angleOffsets[aIdx];
                var (sin, cos) = MathF.SinCos(angle);

                for (var rIdx = 0; rIdx < radialSteps.Count; rIdx++)
                {
                    var r = radialSteps[rIdx];
                    var probe = new Vector3(waterCenter.X + cos * r, playerPos.Y, waterCenter.Z + sin * r);
                    if (TryQueryNearestFloorWithin(probe, 8f) is not { } floor ||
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
                        break;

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
                    }
                    else if (pDistSq < bestDryDistSq)
                    {
                        bestDryDistSq = pDistSq;
                        bestDry       = floor;
                    }

                    // 每条射线在命中首个干燥地面后即停止继续向内陆延伸，只锁定水陆边缘带。
                    break;
                }
            }

            if (bestEdge is { } edgePoint)
                return edgePoint;

            if (bestDry is { } dryPoint)
                return dryPoint;

            var searchExtent = Math.Clamp(spotRadius * 1.4f, 65f, 360f);
            if (NavexNavigation.QueryNearestPointOnMesh(waterCenter, searchExtent, 1024f) is { } nearMesh &&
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
    ///     优先纳入已缓存钓位、玩家当前立足近岸、接近点与近侧水陆边界点，并严格按近侧岸边优先排序。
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
        var primarySamples = new List<FishShoreCandidate>(10);
        var groundOnlySamples = new List<FishShoreCandidate>(8);
        var testedPoints = new List<Vector3>(32);
        var rejectCounts = new Dictionary<string, int>(8);
        var navHits = 0;
        var underwaterSkips = 0;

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

        bool TryAcceptCandidate(Vector3 candidate, out bool acceptedAsShoreEdge)
        {
            acceptedAsShoreEdge = false;
            for (var i = 0; i < testedPoints.Count; i++)
            {
                if (Vector3.DistanceSquared(testedPoints[i], candidate) < 2.5f * 2.5f)
                    return false;
            }
            testedPoints.Add(candidate);

            navHits++;
            if (NavexIPC.IsPluginEnabled() && NavexIPC.QueryIsUnderwater(candidate))
            {
                underwaterSkips++;
                return false;
            }

            if (IsValidDryGroundCandidate(candidate, inFlightCheck: true, out var verifiedFlight, out var flightReject))
            {
                acceptedAsShoreEdge = IsNearWaterOrMeshBoundary(verifiedFlight, waterCenter);
                if (!IsDuplicate(primarySamples, verifiedFlight))
                    primarySamples.Add(new FishShoreCandidate(verifiedFlight, PreferredRotation: null, FromCache: false, IsShoreEdge: acceptedAsShoreEdge));
                return true;
            }

            RecordReject(flightReject);

            // 树冠/栈桥/屋檐下等位置飞行足迹或视线可能被顶棚遮挡，允许保留通过地面级干燥校验的走位点作为次选。
            if (groundOnlySamples.Count < 6 &&
                IsValidDryGroundCandidate(candidate, inFlightCheck: false, out var verifiedGround, out _))
            {
                acceptedAsShoreEdge = IsNearWaterOrMeshBoundary(verifiedGround, waterCenter);
                if (!IsDuplicate(groundOnlySamples, verifiedGround))
                    groundOnlySamples.Add(new FishShoreCandidate(verifiedGround, PreferredRotation: null, FromCache: false, IsShoreEdge: acceptedAsShoreEdge));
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
                IsValidDryGroundCandidate(cachedPos, inFlightCheck: false, out verifiedCached, out _))
            {
                cachedCandidates.Add(new FishShoreCandidate(verifiedCached, cached.Rotation, FromCache: true, IsShoreEdge: true));
            }
            else if (!NavexIPC.IsPluginEnabled() || !NavexIPC.IsGroundReady)
            {
                cachedCandidates.Add(new FishShoreCandidate(cachedPos, cached.Rotation, FromCache: true, IsShoreEdge: true));
            }
        }

        var navReady = NavexIPC.IsPluginEnabled() && NavexIPC.IsGroundReady;
        var baseRadius = Math.Clamp(spotRadius, 16f, 280f);

        // 先测玩家当前立足点与近岸接近点：若已在钓场有效水边，直接原地起竿而不多余奔跑。
        var playerDistToWater = Vector2.Distance(new(playerPos.X, playerPos.Z), new(waterCenter.X, waterCenter.Z));
        if (playerDistToWater <= MathF.Max(baseRadius * 1.25f, 45f))
            TryAcceptCandidate(playerPos, out _);

        if (approachPos != Vector3.Zero)
            TryAcceptCandidate(approachPos, out _);

        if (navReady)
        {
            if (playerDistToWater <= MathF.Max(baseRadius * 1.25f, 45f) &&
                NavexNavigation.QueryNearestPointOnMesh(playerPos, 18f, 48f) is { } nearPlayer)
                TryAcceptCandidate(nearPlayer, out _);

            if (approachPos != Vector3.Zero &&
                NavexNavigation.QueryNearestPointOnMesh(approachPos, 18f, 48f) is { } nearApproachMesh)
                TryAcceptCandidate(nearApproachMesh, out _);
        }

        // 沿水域中心朝向玩家的近侧扇区逐射线外扩扫描水陆交界，兼顾小池塘与 200m+ 宽海港/大湖。
        var approachAngle = AutoFishShorePlanner.ComputeApproachAngle(waterCenter, playerPos);
        var radialSteps = AutoFishShorePlanner.BuildRadialSteps(baseRadius);
        var angleOffsets = AutoFishShorePlanner.NearSideAngleOffsets;

        for (var aIdx = 0; aIdx < angleOffsets.Length && primarySamples.Count < 8; aIdx++)
        {
            var angle = approachAngle + angleOffsets[aIdx];
            var (sin, cos) = MathF.SinCos(angle);
            var dryHitsOnRay = 0;

            for (var rIdx = 0; rIdx < radialSteps.Count && primarySamples.Count < 8; rIdx++)
            {
                var r = radialSteps[rIdx];
                var probeY = MathF.Abs(waterCenter.Y) > 0.01f ? waterCenter.Y + 25f : playerPos.Y + 25f;
                var probeXZ = new Vector3(waterCenter.X + cos * r, probeY, waterCenter.Z + sin * r);

                Vector3? resolved = null;
                if (navReady)
                {
                    resolved = TryQueryNearestFloorWithin(probeXZ, 8f);
                }
                else if (BGCollisionModule.RaycastMaterialFilter(probeXZ, -Vector3.UnitY, out var hit, 120f))
                {
                    resolved = hit.Point;
                }

                if (resolved is not { } candidate)
                    continue;

                if (TryAcceptCandidate(candidate, out var isEdge))
                {
                    dryHitsOnRay++;
                    // 命中水边或本射线已采得 2 个有效干燥点时即停止向内陆深探
                    if (isEdge || dryHitsOnRay >= 2)
                        break;
                }
            }
        }

        if (primarySamples.Count == 0 && groundOnlySamples.Count == 0 && navReady)
        {
            var fallbackExtent = Math.Clamp(baseRadius * 1.5f, 80f, 360f);
            if (NavexNavigation.QueryNearestPointOnMesh(waterCenter, fallbackExtent, 1024f) is { } nearWater)
                TryAcceptCandidate(nearWater, out _);
        }

        var pool = new List<FishShoreCandidate>(cachedCandidates.Count + Math.Max(primarySamples.Count, groundOnlySamples.Count));
        pool.AddRange(cachedCandidates);
        pool.AddRange(primarySamples.Count > 0 ? primarySamples : groundOnlySamples);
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
        for (var i = 0; i < ranked.Count; i++)
        {
            if (ranked[i].IsShoreEdge)
                edgeCount++;
        }

        diagnosticSummary =
            $"center=({waterCenter.X:F1},{waterCenter.Y:F1},{waterCenter.Z:F1}) r={baseRadius:F1} " +
            $"playerDistXZ={playerDistToWater:F1} navHits={navHits} uw={underwaterSkips} " +
            $"primary={primarySamples.Count} ground={groundOnlySamples.Count} edge={edgeCount} " +
            $"topReject={topReject}({topRejectCount})";

        return ranked;
    }

    /// <summary>
    ///     判断干燥点是否贴近钓场水陆交界：向水域中心方向前探 4m/8m/12m，命中水体或离开可行走地面网格即视为水边。
    /// </summary>
    private static bool IsNearWaterOrMeshBoundary(Vector3 dryPoint, Vector3 waterCenter)
    {
        var dx = waterCenter.X - dryPoint.X;
        var dz = waterCenter.Z - dryPoint.Z;
        var distSq = dx * dx + dz * dz;
        if (distSq <= 16f * 16f)
            return true;

        if (!NavexIPC.IsPluginEnabled() || !NavexIPC.IsGroundReady)
            return false;

        var invDist = 1f / MathF.Sqrt(distSq);
        var dirX = dx * invDist;
        var dirZ = dz * invDist;
        ReadOnlySpan<float> stepDistances = [4f, 8f, 12f];
        for (var i = 0; i < stepDistances.Length; i++)
        {
            var d = stepDistances[i];
            var inward = new Vector3(dryPoint.X + dirX * d, dryPoint.Y, dryPoint.Z + dirZ * d);
            if (NavexIPC.QueryIsUnderwater(inward) || !NavexIPC.QueryGroundContains(inward, 8f))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     沿站立点周向 16 方位外探水体、离岸网格边界与下坡方向（兼顾水域、沙海、云海与河谷），
    ///     平滑求取开阔水域/河道正中朝向，避免径朝 FishingSpot 图标中心导致背水原地转圈。
    /// </summary>
    private static float ResolveBestWaterFacingRotation(Vector3 standPos, Vector3 waterCenter)
    {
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

    private static Vector3? TryQueryNearestFloorWithin(Vector3 probe, float halfExtentXZ)
    {
        if (NavexIPC.QueryGroundNearestPoint(probe, halfExtentXZ, 2048f) is not { } floor)
            return null;

        var dx = floor.X - probe.X;
        var dz = floor.Z - probe.Z;
        return dx * dx + dz * dz <= halfExtentXZ * halfExtentXZ ? floor : null;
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
