using System.Drawing;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.MapOverlay;
using AddonToolkit.Nodes;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.NativeUI;
using TreeTools.Threading;
using BattleNpcSubKind = Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind;
using ObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;

namespace OmniToolbox.TreePublic;

public sealed partial class MoreMinimapInformation
{
    private static readonly Vector3 FriendMarkerColor  = KnownColor.Orange.ToVector4().ToVector3();
    private static readonly Vector3 PlayerMarkerColor  = KnownColor.Gray.ToVector4().ToVector3();
    private static readonly Vector3 DefaultMarkerColor = KnownColor.White.ToVector4().ToVector3();

    private long nextObjectScanTick;
    private uint lastObjectScanMapID;
    private bool lastObjectScanCanShow;
    private bool lastAetherMarkersVisible;

    private unsafe void UpdateMarkers(IFramework framework)
    {
        mapController?.Update();
        var canShow = DalamudServices.ClientState.IsLoggedIn && !DalamudServices.ClientState.IsPvP &&
                      !DalamudServices.Condition[ConditionFlag.BetweenAreas] && !DalamudServices.Condition[ConditionFlag.BetweenAreas51];
        var agentMap = AgentMap.Instance();
        var currentMapID = canShow && agentMap is not null ? agentMap->CurrentMapId : 0;
        var selectedMapID = canShow && agentMap is not null ? agentMap->SelectedMapId : 0;
        UpdateAetherCurrentMarkers(currentMapID, selectedMapID);
        var showAether = canShow && config.AetherCurrents;
        if (showAether != lastAetherMarkersVisible)
        {
            lastAetherMarkersVisible = showAether;
            foreach (var marker in aetherCurrentMarkers)
                marker.IsVisible = showAether;
        }

        var now = Environment.TickCount64;
        var stateChanged = canShow != lastObjectScanCanShow || currentMapID != lastObjectScanMapID;
        if (!stateChanged && now < nextObjectScanTick)
            return;

        nextObjectScanTick    = now + 250;
        lastObjectScanCanShow = canShow;
        lastObjectScanMapID   = currentMapID;

        foreach (var marker in objectMarkers.Values)
            marker.IsVisible = false;

        var manager = GameObjectManager.Instance();
        if (!canShow || manager is null || agentMap is null || mapController is null ||
            !config.Players && !config.Friends && !config.Enemies && !config.GatheringPoints && !config.TreasureChests)
            return;

        var objects = manager->Objects.IndexSorted;
        var localPlayer = objects[0].Value;
        if (localPlayer is null)
            return;

        enemyHaters.Clear();
        var uiState = UIState.Instance();
        if (config.Enemies && uiState is not null)
        {
            ref var hater = ref uiState->Hater;
            for (var index = 0; index < Math.Clamp(hater.HaterCount, 0, hater.Haters.Length); index++)
                enemyHaters.Add(hater.Haters[index].EntityId);
        }

        for (var index = 1; index < objects.Length; index++)
        {
            var obj = objects[index].Value;
            if (obj is null)
                continue;

            var enabled = obj->ObjectKind switch
            {
                ObjectKind.Pc => config.Players || config.Friends,
                ObjectKind.BattleNpc => config.Enemies && obj->SubKind == (byte)BattleNpcSubKind.Combatant,
                ObjectKind.GatheringPoint => config.GatheringPoints,
                ObjectKind.Treasure => config.TreasureChests,
                _ => false
            };
            if (!enabled || !obj->GetIsTargetable())
                continue;

            if (!TryGetAppearance(obj, out var iconID, out var markerColor, out var markerAlpha, out var size, out var layer))
                continue;

            var isPlayer = obj->ObjectKind == ObjectKind.Pc;
            objectMarkers.TryGetValue(index, out var marker);
            if (marker is not null && marker.IsPlayer != isPlayer)
            {
                NativeNodeDetach.DetachAndDispose(marker.MinimapIcon);
                marker.MinimapIcon = null;
                mapController.RemoveMarker(marker);
                objectMarkers.Remove(index);
                marker = null;
            }
            if (marker is null)
            {
                marker = new Marker(this)
                {
                    IsPlayer = isPlayer,
                    Layer    = layer
                };
                objectMarkers.Add(index, marker);
                mapController.AddMarker(marker);
                if (isPlayer && playerMarkerTexture is not null)
                    marker.Texture = playerMarkerTexture.CreateWrapSharingLowLevelResource();
            }

            var objectID = obj->GetGameObjectId();
            if (marker.ObjectID != objectID || marker.MapID != currentMapID)
            {
                marker.ObjectID    = objectID;
                marker.TextTooltip = obj->NameString;
            }

            marker.MapID    = currentMapID;
            marker.Position = new Vector2(obj->Position.X, obj->Position.Z);
            marker.Size     = new Vector2(size);
            marker.Layer    = layer;
            if (!isPlayer && marker.IconID != iconID)
                marker.IconID = iconID;
            if (marker.MultiplyColor != markerColor)
                marker.MultiplyColor = markerColor;
            var alphaByte = (byte)MathF.Round(Math.Clamp(markerAlpha, 0f, 1f) * 255f);
            if (marker.ResNode is not null && marker.ResNode->Color.A != alphaByte)
                marker.ResNode->SetAlpha(alphaByte);
            marker.IsVisible     = true;
        }
    }

    private unsafe bool TryGetAppearance
    (
        GameObject*     obj,
        out uint        iconID,
        out Vector3     color,
        out float       alpha,
        out float       size,
        out MarkerLayer layer
    )
    {
        iconID = 0;
        color  = DefaultMarkerColor;
        alpha  = 1f;
        size   = PLAYER_BASE_SIZE;
        layer  = MarkerLayer.Other;
        switch (obj->ObjectKind)
        {
            case ObjectKind.Pc:
                var player = (Character*)obj;
                if (player->IsPartyMember || player->IsAllianceMember)
                    return false;
                if (player->IsFriend)
                {
                    color = FriendMarkerColor;
                    size  = PLAYER_BASE_SIZE * SanitizeScale(config.FriendsScale);
                    layer = MarkerLayer.Friend;
                    return config.Friends;
                }
                color = PlayerMarkerColor;
                alpha = SanitizeOpacity(config.PlayersOpacity);
                size  = PLAYER_BASE_SIZE * SanitizeScale(config.PlayersScale, DEFAULT_PLAYERS_SCALE);
                layer = MarkerLayer.Player;
                return config.Players;

            case ObjectKind.BattleNpc when config.Enemies && obj->SubKind == (byte)BattleNpcSubKind.Combatant:
                iconID = enemyHaters.Contains(obj->EntityId) ? ENEMY_ICON_ID : 60403;
                size   = ENEMY_BASE_SIZE * SanitizeScale(config.EnemiesScale);
                return !obj->IsDead();

            case ObjectKind.GatheringPoint when config.GatheringPoints:
                if (!gatheringIcons.TryGetValue(obj->BaseId, out iconID))
                {
                    iconID = 0;
                    if (LuminaGetter.TryGetRow<GatheringPoint>(obj->BaseId, out var point) &&
                        point.GatheringPointBase.IsValid && point.GatheringPointBase.Value.GatheringType.IsValid)
                        iconID = (uint)point.GatheringPointBase.Value.GatheringType.Value.IconMain;
                    gatheringIcons.Add(obj->BaseId, iconID);
                }
                size = WORLD_MARKER_BASE_SIZE * SanitizeScale(config.GatheringPointsScale);
                return iconID != 0;

            case ObjectKind.Treasure when config.TreasureChests:
                iconID = 60003;
                size   = WORLD_MARKER_BASE_SIZE * SanitizeScale(config.TreasureChestsScale);
                return true;

            default:
                return false;
        }
    }

    private Task LoadAetherCurrentsAsync(FeatureLifetime activation) => DalamudServices.Framework.Run(async () =>
    {
        var cancellationToken = activation.CancellationToken;
        if (mapController is null || !config.AetherCurrents)
            return;

        var dataManager = DalamudServices.DataManager;
        var dataVersion = string.Join('|', dataManager.GameData.Repositories
            .OrderBy(static repository => repository.Key, StringComparer.Ordinal)
            .Select(static repository => $"{repository.Key}:{repository.Value.Version}"));
        if (aetherCurrentLocations is null || !string.Equals(aetherCurrentDataVersion, dataVersion, StringComparison.Ordinal))
        {
            var currents = new HashSet<uint>();
            var currentSets = LuminaGetter.Get<AetherCurrentCompFlgSet>();
            await FrameworkWorkScheduler.RunAsync(Enumerable.Range(0, currentSets.Count).ToArray(), index =>
            {
                foreach (var current in currentSets.GetRowAt(index).AetherCurrents)
                    if (current.IsValid && !current.Value.Quest.IsValid)
                        currents.Add(current.RowId);
            }, cancellationToken);

            var objects = new Dictionary<uint, uint>();
            var objectSheet = LuminaGetter.Get<EObj>();
            await FrameworkWorkScheduler.RunAsync(Enumerable.Range(0, objectSheet.Count).ToArray(), index =>
            {
                var obj = objectSheet.GetRowAt(index);
                if (currents.Contains(obj.Data.RowId))
                    objects.Add(obj.RowId, obj.Data.RowId);
            }, cancellationToken);

            var locations = new List<AetherCurrentLocation>();
            var added = new HashSet<(uint CurrentID, uint MapID)>();
            var levels = LuminaGetter.Get<Level>();
            await FrameworkWorkScheduler.RunAsync(Enumerable.Range(0, levels.Count).ToArray(), index =>
            {
                var level = levels.GetRowAt(index);
                if (level.Map.IsValid && objects.TryGetValue(level.Object.RowId, out var currentID) &&
                    added.Add((currentID, level.Map.RowId)))
                    locations.Add(new(level.Map.RowId, new(level.X, level.Z)));
            }, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            UpdateAetherCurrentMarkers(0, 0);
            aetherCurrentLocations   = locations;
            aetherCurrentDataVersion = dataVersion;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!config.AetherCurrents)
            return;

        UpdateMarkers(DalamudServices.Framework);
    }, activation.CancellationToken);

    private void UpdateAetherCurrentMarkers(uint currentMapID, uint selectedMapID)
    {
        if (mapController is null || aetherCurrentLocations is null)
            return;
        if (!config.AetherCurrents)
            currentMapID = selectedMapID = 0;
        if (aetherCurrentMapID == currentMapID && aetherSelectedMapID == selectedMapID)
            return;

        for (var index = aetherCurrentMarkers.Count - 1; index >= 0; index--)
        {
            var marker = aetherCurrentMarkers[index];
            if (marker.MapID == currentMapID || marker.MapID == selectedMapID)
                continue;
            NativeNodeDetach.DetachAndDispose(marker.MinimapIcon);
            marker.MinimapIcon = null;
            mapController.RemoveMarker(marker);
            aetherCurrentMarkers.RemoveAt(index);
        }

        var tooltip = OmniLoc.Get(this, "Feature.MoreMinimapInformation.AetherCurrents");
        var markerSize = new Vector2(WORLD_MARKER_BASE_SIZE * SanitizeScale(config.AetherCurrentsScale));
        foreach (var location in aetherCurrentLocations)
        {
            if (location.MapID != currentMapID && location.MapID != selectedMapID ||
                location.MapID == aetherCurrentMapID || location.MapID == aetherSelectedMapID)
                continue;
            var marker = new Marker(this)
            {
                MapID = location.MapID,
                Position = location.Position,
                IconID = 60653,
                Size = markerSize,
                TextTooltip = tooltip,
                IsVisible = false
            };
            aetherCurrentMarkers.Add(marker);
            mapController.AddMarker(marker);
        }
        aetherCurrentMapID       = currentMapID;
        aetherSelectedMapID      = selectedMapID;
        lastAetherMarkersVisible = false;
    }

    private void UpdateAetherCurrentSizes()
    {
        var markerSize = new Vector2(WORLD_MARKER_BASE_SIZE * SanitizeScale(config.AetherCurrentsScale));
        foreach (var marker in aetherCurrentMarkers)
            marker.Size = markerSize;
    }

    // 仅在父容器内调整兄弟链表顺序，避免修改 Priority 越过地图框体或旗标层。
    private static unsafe bool MoveNodeToBottom(AtkResNode* node)
    {
        var parent = node->ParentNode;
        if (parent is null || parent->GetNodeType() == NodeType.Component ||
            parent->ChildNode is null || parent->ChildNode == node ||
            node->NextSiblingNode is null)
            return false;

        var prev = node->PrevSiblingNode;
        var next = node->NextSiblingNode;
        if (prev is not null)
            prev->NextSiblingNode = next;
        next->PrevSiblingNode = prev;

        var oldHead = parent->ChildNode;
        node->NextSiblingNode    = null;
        node->PrevSiblingNode    = oldHead;
        oldHead->NextSiblingNode = node;
        parent->ChildNode        = node;
        return true;
    }

    private static unsafe bool MoveNodeToTop(AtkResNode* node)
    {
        var parent = node->ParentNode;
        if (parent is null || parent->GetNodeType() == NodeType.Component ||
            parent->ChildNode is null || node->PrevSiblingNode is null)
            return false;

        var tail = node->PrevSiblingNode;
        var guard = 0;
        while (tail->PrevSiblingNode is not null && ++guard < 4096)
            tail = tail->PrevSiblingNode;
        if (tail->PrevSiblingNode is not null)
            return false;

        var prev = node->PrevSiblingNode;
        var next = node->NextSiblingNode;
        if (parent->ChildNode == node)
            parent->ChildNode = prev;
        prev->NextSiblingNode = next;
        if (next is not null)
            next->PrevSiblingNode = prev;

        node->PrevSiblingNode = null;
        node->NextSiblingNode = tail;
        tail->PrevSiblingNode = node;
        return true;
    }

    private static IDalamudTextureWrap CreatePlayerMarkerTexture()
    {
        const int TEXTURE_SIZE = 64;
        var pixels = new byte[TEXTURE_SIZE * TEXTURE_SIZE * 4];
        for (var y = 0; y < TEXTURE_SIZE; y++)
        {
            for (var x = 0; x < TEXTURE_SIZE; x++)
            {
                var distance = new Vector2(x + 0.5f - TEXTURE_SIZE / 2f, y + 0.5f - TEXTURE_SIZE / 2f).Length() / 4f;
                var fill = Math.Clamp((5f - distance) * 4f + 0.5f, 0f, 1f);
                var shade = (byte)MathF.Round(255f * (0.7f + 0.3f * fill));
                var offset = (y * TEXTURE_SIZE + x) * 4;
                pixels[offset]     = shade;
                pixels[offset + 1] = shade;
                pixels[offset + 2] = shade;
                pixels[offset + 3] = (byte)MathF.Round(255f * Math.Clamp((7f - distance) * 4f + 0.5f, 0f, 1f));
            }
        }
        return DalamudServices.TextureProvider.CreateFromRaw(RawImageSpecification.Rgba32(TEXTURE_SIZE, TEXTURE_SIZE), pixels,
            "MoreMinimapInformation.PlayerCircle");
    }

    private readonly record struct AetherCurrentLocation(uint MapID, Vector2 Position);

    private enum MarkerLayer : byte
    {
        Player = 0,
        Other  = 1,
        Friend = 2
    }

    private sealed unsafe class Marker(MoreMinimapInformation owner) : MapMarkerNode
    {
        public bool         IsPlayer;
        public MarkerLayer  Layer = MarkerLayer.Other;
        public MarkerLayer  MinimapLayer;
        public nint         LastOrderedParent;
        public MarkerLayer  LastOrderedLayer = MarkerLayer.Other;
        public GameObjectId ObjectID;
        public ImageNode?   MinimapIcon;

        protected override void OnUpdate()
        {
            if (ResNode is null)
                return;

            var parent = ResNode->ParentNode;
            if (parent is null)
            {
                LastOrderedParent = 0;
                return;
            }

            if (LastOrderedParent == (nint)parent && LastOrderedLayer == Layer)
                return;

            var moved = Layer switch
            {
                MarkerLayer.Player => MoveNodeToBottom(ResNode),
                MarkerLayer.Friend => MoveNodeToTop(ResNode),
                _                  => false
            };

            LastOrderedParent = (nint)parent;
            LastOrderedLayer  = Layer;

            if (moved)
                owner.areaMapOrderDirty = true;
        }
    }
}
