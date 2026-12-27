using System.Diagnostics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.TreeHouse;
using OmniToolbox.UI.Theme;
using CSCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using LuminaStatus = Lumina.Excel.Sheets.Status;

namespace OmniToolbox.TreePublic;

internal sealed partial class FloatingInfoOverlay
{
    private sealed unsafe class FloatingInfoOverlayState : IDisposable
    {
        private readonly FloatingInfoOverlayConfig             config;
        private readonly NonEntityTargetVisibility             targetVisibility;
        private readonly List<FloatingInfoObject>              objects                  = [];
        private readonly List<FloatingInfoObject>              objectPool               = [];
        private int                                            objectPoolIndex;
        private readonly Dictionary<uint, Vector2>             screenPositions          = [];
        private readonly Dictionary<uint, FloatingInfoGroup>   groups                   = [];
        private readonly List<FloatingInfoGroup>               groupBuffer              = [];
        private readonly Dictionary<uint, Vector2>             smoothedPositions        = [];
        private readonly Dictionary<uint, Vector2>             stablePixelPositions     = [];
        private readonly Dictionary<uint, int>                 lastSeenFrames           = [];
        private readonly Dictionary<uint, NonEntityTargetInfo> nonEntityTargets         = [];
        private readonly Dictionary<uint, string>              statusNameCache          = [];
        private readonly HashSet<uint>                         seenEntityIds            = [];
        private readonly List<uint>                            removeBuffer             = [];
        private int                                            updateFrame;
        private long                                           nextScanTick;
        private bool                                           lastShowNonEntityTargets;
        private bool                                           disposed;

        public FloatingInfoOverlayState
        (
            FloatingInfoOverlayConfig config,
            NonEntityTargetVisibility targetVisibility
        )
        {
            this.config           = config;
            this.targetVisibility = targetVisibility;
            targetVisibility.NonEntityTargetDetected += OnNonEntityTargetDetected;
        }

        public IReadOnlyDictionary<uint, FloatingInfoGroup> Groups => groups;

        public bool IsActive { get; private set; }

        public void Update(IFramework _)
        {
            targetVisibility.SetOverlayPolicy(true, config.ShowNonEntityTargets);
            if (config.ShowNonEntityTargets != lastShowNonEntityTargets)
            {
                lastShowNonEntityTargets = config.ShowNonEntityTargets;
                if (!lastShowNonEntityTargets)
                {
                    ClearNonEntityTargets();
                }
            }

            IsActive = DalamudServices.ClientState.IsLoggedIn &&
                       !DalamudServices.Condition.IsBetweenAreas &&
                       DalamudServices.ObjectTable.LocalPlayer is not null;
            if (!IsActive)
            {
                ClearObjects();
                ClearNonEntityTargets();
                nextScanTick = 0;
                return;
            }

            var currentTick = Stopwatch.GetTimestamp();
            if (currentTick >= nextScanTick)
            {
                nextScanTick = currentTick + 100 * Stopwatch.Frequency / 1000;
                ScanObjects(DalamudServices.ObjectTable.LocalPlayer!);
                return;
            }

            RefreshScreenPositions();
        }

        private void RefreshScreenPositions()
        {
            if (!IsActive || objects.Count == 0)
            {
                return;
            }

            screenPositions.Clear();
            for (var index = 0; index < objects.Count; index++)
            {
                var item = objects[index];
                if (DalamudServices.GameGUI.WorldToScreen(item.Position, out var screenPosition))
                {
                    screenPositions[item.EntityID] = screenPosition;
                }
            }

            GroupObjects();
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            targetVisibility.NonEntityTargetDetected -= OnNonEntityTargetDetected;
            targetVisibility.SetOverlayPolicy(false, false);
            ClearObjects();
            objectPool.Clear();
            objectPoolIndex = 0;
            ClearNonEntityTargets();
            statusNameCache.Clear();
            lastSeenFrames.Clear();
            smoothedPositions.Clear();
            stablePixelPositions.Clear();
        }

        private void ScanObjects(IGameObject localPlayer)
        {
            objects.Clear();
            objectPoolIndex = 0;
            screenPositions.Clear();
            ClearGroups();
            seenEntityIds.Clear();

            var objectTable = DalamudServices.ObjectTable;
            var localPosition = localPlayer.Position;
            var range = Math.Clamp(config.Range, 5f, 200f);
            var maxObjects = Math.Clamp(config.MaxObjects, 1, 100);

            for (var index = 0; index < objectTable.Length; index++)
            {
                var gameObject = objectTable[index];
                if (gameObject is null || !gameObject.IsValid())
                {
                    continue;
                }

                if (config.ShowNonEntityTargets)
                {
                    TryAddOrUpdateNonEntityTarget(gameObject.ToStruct(), localPosition, range);
                }

                if (objects.Count >= maxObjects ||
                    gameObject.EntityID == 0 ||
                    !ShouldShowObject(gameObject, localPlayer) ||
                    !PassesDataIDFilter(gameObject.DataID))
                {
                    continue;
                }

                var distance = Vector3.Distance(localPosition, gameObject.Position);
                if (distance > range ||
                    config.OnlyCasting && gameObject is not IBattleChara { IsCasting: true } ||
                    !DalamudServices.GameGUI.WorldToScreen(gameObject.Position, out var screenPosition))
                {
                    continue;
                }

                objects.Add(CreateObjectInfo(gameObject, distance));
                screenPositions[gameObject.EntityID] = screenPosition;
                seenEntityIds.Add(gameObject.EntityID);
                if (objects.Count >= maxObjects && !config.ShowNonEntityTargets)
                {
                    break;
                }
            }

            if (config.ShowNonEntityTargets)
            {
                RefreshNonEntityTargets(localPosition, range);
                foreach (var target in nonEntityTargets.Values)
                {
                    if (objects.Count >= maxObjects)
                    {
                        break;
                    }

                    if (seenEntityIds.Contains(target.EntityID) || !PassesDataIDFilter(target.DataID))
                    {
                        continue;
                    }

                    objects.Add(CreateNonEntityObjectInfo(target));
                    screenPositions[target.EntityID] = target.ScreenPosition;
                    seenEntityIds.Add(target.EntityID);
                }
            }
            else
            {
                ClearNonEntityTargets();
            }

            GroupObjects();
        }

        private void GroupObjects()
        {
            ClearGroups();
            updateFrame++;
            var smoothingAlpha = GetSmoothingAlpha();
            var mergeDistance = Math.Clamp(config.MergeDistance, 0f, 50f);
            var mergeDistanceSquared = mergeDistance * mergeDistance;

            for (var index = 0; index < objects.Count; index++)
            {
                var item = objects[index];
                if (!screenPositions.TryGetValue(item.EntityID, out var rawPosition))
                {
                    continue;
                }

                var anchorPosition = GetStablePixelPosition(
                    item.EntityID,
                    UpdateSmoothedPosition(item.EntityID, rawPosition, smoothingAlpha));
                uint nearestGroupID = 0;
                var nearestDistanceSquared = float.MaxValue;
                foreach (var pair in groups)
                {
                    var distanceSquared = Vector3.DistanceSquared(item.Position, pair.Value.Objects[0].Position);
                    if (distanceSquared < mergeDistanceSquared && distanceSquared < nearestDistanceSquared)
                    {
                        nearestGroupID         = pair.Key;
                        nearestDistanceSquared = distanceSquared;
                    }
                }

                if (nearestGroupID != 0)
                {
                    groups[nearestGroupID].Objects.Add(item);
                }
                else
                {
                    FloatingInfoGroup group;
                    if (groups.Count < groupBuffer.Count)
                    {
                        group = groupBuffer[groups.Count];
                        group.Reset(anchorPosition, item);
                    }
                    else
                    {
                        group = new(anchorPosition, item);
                        groupBuffer.Add(group);
                    }

                    groups[item.EntityID] = group;
                }
            }

            PruneStalePositions();
        }

        private bool ShouldShowObject
        (
            IGameObject gameObject,
            IGameObject localPlayer
        ) =>
            gameObject.ObjectKind switch
            {
                ObjectKind.Pc when gameObject.EntityID == localPlayer.EntityID => config.ShowLocalPlayer,
                ObjectKind.Pc => config.ShowPlayers,
                ObjectKind.BattleNpc => config.ShowBattleNpcs,
                ObjectKind.EventNpc => config.ShowEventNpcs,
                ObjectKind.EventObj => config.ShowEventObjects,
                ObjectKind.Companion => config.ShowCompanions,
                _ => false
            };

        private bool PassesDataIDFilter(uint dataID)
        {
            if (!config.EnableDataIDFilter || config.FilterDataIds.Count == 0)
            {
                return true;
            }

            var contains = config.FilterDataIds.Contains(dataID);
            return config.UseDataIDWhitelist ? contains : !contains;
        }

        private FloatingInfoObject AcquirePooledObject()
        {
            FloatingInfoObject item;
            if (objectPoolIndex < objectPool.Count)
            {
                item = objectPool[objectPoolIndex++];
                item.CurrentHp       = 0;
                item.MaxHp           = 0;
                item.CurrentMp       = 0;
                item.MaxMp           = 0;
                item.Rotation        = 0f;
                item.HitboxRadius    = 0f;
                item.Marker          = FloatingInfoMarker.None;
                item.IsCasting       = false;
                item.CastActionID    = 0;
                item.CurrentCastTime = 0f;
                item.TotalCastTime   = 0f;
                item.CastRotation    = null;
                item.IsNonEntity     = false;
                item.Statuses.Clear();
                return item;
            }

            item = new FloatingInfoObject();
            objectPool.Add(item);
            objectPoolIndex++;
            return item;
        }

        private FloatingInfoObject CreateObjectInfo
        (
            IGameObject gameObject,
            float       distance
        )
        {
            var item = AcquirePooledObject();
            item.EntityID     = gameObject.EntityID;
            item.DataID       = gameObject.DataID;
            item.Name         = gameObject.Name;
            item.ObjectKind   = gameObject.ObjectKind;
            item.Position     = gameObject.Position;
            item.Rotation     = gameObject.Rotation;
            item.Distance     = distance;
            item.Marker       = config.ShowMarker ? GetObjectMarker(gameObject) : FloatingInfoMarker.None;
            item.HitboxRadius = gameObject.HitboxRadius;

            if (gameObject is not IBattleChara battleChara)
            {
                return item;
            }

            if (config.ShowHealth)
            {
                item.CurrentHp = battleChara.CurrentHp;
                item.MaxHp     = battleChara.MaxHp;
            }

            if (config.ShowMana)
            {
                item.CurrentMp = battleChara.CurrentMp;
                item.MaxMp     = battleChara.MaxMp;
            }

            if (config.ShowCastInfo || config.OnlyCasting)
            {
                item.IsCasting       = battleChara.IsCasting;
                item.CastActionID    = battleChara.CastActionID;
                item.CurrentCastTime = battleChara.CurrentCastTime;
                item.TotalCastTime   = battleChara.TotalCastTime;
            }

            if (config.ShowCastInfo && battleChara.IsCasting && battleChara.Address != nint.Zero)
            {
                item.CastRotation = ((CSCharacter*)battleChara.Address)->CastRotation;
            }

            if (config.ShowStatusList)
            {
                FillStatuses(battleChara, item.Statuses);
            }

            return item;
        }

        private FloatingInfoObject CreateNonEntityObjectInfo(NonEntityTargetInfo target)
        {
            var item = AcquirePooledObject();
            item.EntityID    = target.EntityID;
            item.DataID      = target.DataID;
            item.Name        = OmniLoc.Get("Feature.FloatingInfoOverlay.NonEntityTarget");
            item.ObjectKind  = ObjectKind.BattleNpc;
            item.Position    = target.Position;
            item.Distance    = target.Distance;
            item.IsNonEntity = true;

            if (target.Address == nint.Zero)
            {
                return item;
            }

            var castInfo = ((CSCharacter*)target.Address)->GetCastInfo();
            if (castInfo != null && castInfo->IsCasting && castInfo->ActionId != 0)
            {
                item.IsCasting       = true;
                item.CastActionID    = castInfo->ActionId;
                item.CurrentCastTime = castInfo->CurrentCastTime;
                item.TotalCastTime   = castInfo->TotalCastTime;
            }

            return item;
        }

        private void FillStatuses
        (
            IBattleChara             battleChara,
            List<FloatingInfoStatus> statuses
        )
        {
            statuses.Clear();
            foreach (var status in battleChara.StatusList)
            {
                if (status.StatusID == 0 || status.RemainingTime <= 0f)
                {
                    continue;
                }

                statuses.Add(new(
                    status.StatusID,
                    GetStatusName(status.StatusID),
                    status.RemainingTime,
                    status.Param));
            }

            statuses.Sort(static (left, right) => right.RemainingTime.CompareTo(left.RemainingTime));
            if (statuses.Count > MAX_STATUS_COUNT)
            {
                statuses.RemoveRange(MAX_STATUS_COUNT, statuses.Count - MAX_STATUS_COUNT);
            }
        }

        private string GetStatusName(uint statusID)
        {
            if (statusNameCache.TryGetValue(statusID, out var name))
            {
                return name;
            }

            name                      = LuminaGetter.TryGetRow<LuminaStatus>(statusID, out var status)
                ? status.Name.ToString()
                : string.Empty;
            statusNameCache[statusID] = name;
            return name;
        }

        private void OnNonEntityTargetDetected(nint address)
        {
            if (!IsActive || !config.ShowNonEntityTargets || address == nint.Zero ||
                DalamudServices.ObjectTable.LocalPlayer is not { } localPlayer)
            {
                return;
            }

            TryAddOrUpdateNonEntityTarget(
                (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address,
                localPlayer.Position,
                Math.Clamp(config.Range, 5f, 200f));
        }

        private bool TryAddOrUpdateNonEntityTarget
        (
            FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* gameObject,
            Vector3                                                 localPosition,
            float                                                   range
        )
        {
            var character = (CSCharacter*)gameObject;
            if (!NonEntityTargetVisibility.IsNonEntityTreasureTarget(character) || character->EntityId == 0)
            {
                return false;
            }

            var distance = Vector3.Distance(localPosition, character->Position);
            if (distance > range || !DalamudServices.GameGUI.WorldToScreen(character->Position, out var screenPosition))
            {
                return false;
            }

            nonEntityTargets[character->EntityId] = new(
                character->EntityId,
                character->BaseId,
                character->Position,
                screenPosition,
                distance,
                (nint)character);
            return true;
        }

        private void RefreshNonEntityTargets
        (
            Vector3 localPosition,
            float   range
        )
        {
            removeBuffer.Clear();
            foreach (var entityId in nonEntityTargets.Keys)
            {
                removeBuffer.Add(entityId);
            }

            for (var index = 0; index < removeBuffer.Count; index++)
            {
                var entityID = removeBuffer[index];
                var target = nonEntityTargets[entityID];
                if (target.Address == nint.Zero)
                {
                    nonEntityTargets.Remove(entityID);
                    continue;
                }

                var character = (CSCharacter*)target.Address;
                var distance = Vector3.Distance(localPosition, character->Position);
                if (!NonEntityTargetVisibility.IsNonEntityTreasureTarget(character) ||
                    distance > range ||
                    !DalamudServices.GameGUI.WorldToScreen(character->Position, out var screenPosition))
                {
                    nonEntityTargets.Remove(entityID);
                    continue;
                }

                nonEntityTargets[entityID] = target with
                {
                    DataID = character->BaseId,
                    Position = character->Position,
                    ScreenPosition = screenPosition,
                    Distance = distance
                };
            }

            removeBuffer.Clear();
        }

        private Vector2 UpdateSmoothedPosition
        (
            uint    entityID,
            Vector2 rawPosition,
            float   alpha
        )
        {
            if (!smoothedPositions.TryGetValue(entityID, out var previous))
            {
                smoothedPositions[entityID] = rawPosition;
                lastSeenFrames[entityID]    = updateFrame;
                return rawPosition;
            }

            var distance = Vector2.Distance(previous, rawPosition);
            var smoothed = distance > OmniTheme.Scale(180f)
                ? rawPosition
                : Vector2.Lerp(previous, rawPosition, alpha);
            smoothedPositions[entityID] = smoothed;
            lastSeenFrames[entityID]    = updateFrame;
            return smoothed;
        }

        private Vector2 GetStablePixelPosition
        (
            uint    entityID,
            Vector2 smoothedPosition
        )
        {
            if (!stablePixelPositions.TryGetValue(entityID, out var previous))
            {
                var initial = new Vector2(MathF.Round(smoothedPosition.X), MathF.Round(smoothedPosition.Y));
                stablePixelPositions[entityID] = initial;
                return initial;
            }

            var next = new Vector2(
                StableSnap(smoothedPosition.X, previous.X),
                StableSnap(smoothedPosition.Y, previous.Y));
            stablePixelPositions[entityID] = next;
            return next;
        }

        private void PruneStalePositions()
        {
            var minimumFrame = updateFrame - 180;
            removeBuffer.Clear();
            foreach (var pair in lastSeenFrames)
            {
                if (pair.Value < minimumFrame)
                {
                    removeBuffer.Add(pair.Key);
                }
            }

            for (var index = 0; index < removeBuffer.Count; index++)
            {
                var entityID = removeBuffer[index];
                lastSeenFrames.Remove(entityID);
                smoothedPositions.Remove(entityID);
                stablePixelPositions.Remove(entityID);
            }

            removeBuffer.Clear();
        }

        private void ClearObjects()
        {
            objects.Clear();
            screenPositions.Clear();
            ClearGroups();
        }

        private void ClearGroups()
        {
            foreach (var group in groups.Values)
            {
                group.Objects.Clear();
            }

            groups.Clear();
        }

        private void ClearNonEntityTargets()
        {
            nonEntityTargets.Clear();
            removeBuffer.Clear();
        }

        private static float GetSmoothingAlpha()
        {
            var deltaTime = ImGui.GetIO().DeltaTime;
            if (deltaTime <= 0f)
            {
                deltaTime = 1f / 60f;
            }

            return Math.Clamp(1f - MathF.Exp(-deltaTime / 0.04f), 0.05f, 1f);
        }

        private static float StableSnap
        (
            float value,
            float previousPixel
        )
        {
            var delta = value - previousPixel;
            if (MathF.Abs(delta) >= 3f)
            {
                return MathF.Round(value);
            }

            if (delta > 0.8f)
            {
                return previousPixel + 1f;
            }

            return delta < -0.8f ? previousPixel - 1f : previousPixel;
        }

        private static FloatingInfoMarker GetObjectMarker(IGameObject gameObject)
        {
            if (!gameObject.IsValid() || gameObject.ObjectKind != ObjectKind.Pc)
            {
                return FloatingInfoMarker.None;
            }

            var markingController = MarkingController.Instance();
            if (markingController == null)
            {
                return FloatingInfoMarker.None;
            }

            for (var index = 0; index < 17; index++)
            {
                if (markingController->Markers[index] == gameObject.GameObjectID)
                {
                    return (FloatingInfoMarker)index;
                }
            }

            return FloatingInfoMarker.None;
        }

        private readonly record struct NonEntityTargetInfo
        (
            uint    EntityID,
            uint    DataID,
            Vector3 Position,
            Vector2 ScreenPosition,
            float   Distance,
            nint    Address
        );

        #region 常量

        private const int MAX_STATUS_COUNT = 8;

        #endregion
    }

}
