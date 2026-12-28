using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using OmenTools.Extensions;
using OmenTools.OmenService;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager
{
    private long lastRealPlaceTick;

    internal bool TryReadCurrentFieldMarkers(out WaymarkPoint[] points, out int activeCount)
    {
        points      = CreateEmptyPoints();
        activeCount = 0;

        var controller = MarkingController.Instance();
        if (controller == null)
            return false;

        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var marker = controller->FieldMarkers[index];
            if (!marker.Active)
                continue;

            var pos = marker.Position;
            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z))
                continue;

            points[index] = new()
            {
                X      = pos.X,
                Y      = pos.Y,
                Z      = pos.Z,
                Active = true
            };
            activeCount++;
        }

        return true;
    }

    internal bool HasActiveFieldMarkers()
    {
        var controller = MarkingController.Instance();
        if (controller == null)
            return false;

        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            if (controller->FieldMarkers[index].Active)
                return true;
        }

        return false;
    }

    internal bool IsCurrentZoneSupportingNativePresets()
    {
        var territoryID = GameState.TerritoryType;
        if (territoryID == 0 || !zoneCatalog.SupportsPresets(territoryID))
            return false;

        var contentType = (byte)EventFramework.GetCurrentContentType();
        return contentType is > 0 and < 4;
    }

    internal bool TryGetLocalPlayerPosition(out Vector3 position)
    {
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
        {
            position = Vector3.Zero;
            return false;
        }

        position = player.Position;
        return float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z);
    }

    internal WaymarkPlaceResult PlacePreset
    (
        WaymarkPresetEntry preset,
        bool               forceLocalPreview,
        bool               respectSkipExisting
    )
    {
        ArgumentNullException.ThrowIfNull(preset);

        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
            return new(WaymarkPlaceStatus.BlockedNotLoggedIn);

        var activeCount = 0;
        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var point = index < preset.Points.Length ? preset.Points[index] : null;
            if (point is not { Active: true })
                continue;

            if (!point.IsFinite())
                return new(WaymarkPlaceStatus.BlockedInvalidCoordinates);
            activeCount++;
        }

        if (activeCount == 0)
            return new(WaymarkPlaceStatus.BlockedEmptyPreset);

        if (respectSkipExisting && HasActiveFieldMarkers())
            return new(WaymarkPlaceStatus.SkippedExistingMarkers);

        // 非预设区（野外/金碟等）默认走仅本地预览，避免逐点发包。
        var useLocalPreview = forceLocalPreview || !IsCurrentZoneSupportingNativePresets();
        if (useLocalPreview)
        {
            ApplyMarkersLocally(preset.Points);
            MarkSelfPlaced();
            return new(WaymarkPlaceStatus.SuccessLocalPreview);
        }

        if (DalamudServices.Condition[ConditionFlag.InCombat])
            return new(WaymarkPlaceStatus.BlockedInCombat);
        if (IsPlayerOccupiedForWaymark())
            return new(WaymarkPlaceStatus.BlockedOccupied);

        var now = Environment.TickCount64;
        if (config.SafetyChecksEnabled)
        {
            if (now - lastRealPlaceTick < REAL_PLACE_COOLDOWN_MS)
                return new(WaymarkPlaceStatus.BlockedCooldown);

            var playerPos = player.Position;
            for (var index = 0; index < WAYMARK_COUNT; index++)
            {
                var point = preset.Points[index];
                if (!point.Active)
                    continue;

                var distSq = Vector3.DistanceSquared(playerPos, new Vector3(point.X, point.Y, point.Z));
                if (distSq > MAX_SAFE_PLACE_DISTANCE * MAX_SAFE_PLACE_DISTANCE)
                    return new(WaymarkPlaceStatus.BlockedOutOfRange);
            }
        }

        var controller = MarkingController.Instance();
        if (controller == null)
            return new(WaymarkPlaceStatus.FailedNativeError);

        var placement = new MarkerPresetPlacement();
        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var point = preset.Points[index];
            placement.Active[index] = point.Active;
            if (point.Active)
            {
                placement.X[index] = (int)MathF.Round(point.X * 1000f);
                placement.Y[index] = (int)MathF.Round(point.Y * 1000f);
                placement.Z[index] = (int)MathF.Round(point.Z * 1000f);
            }
        }

        var code = controller->PlacePreset(&placement);
        if (code == 0)
        {
            lastRealPlaceTick = now;
            MarkSelfPlaced();
            return new(WaymarkPlaceStatus.SuccessSynced);
        }

        return code switch
        {
            2 => new(WaymarkPlaceStatus.BlockedCooldown, code),
            4 => new(WaymarkPlaceStatus.BlockedInCombat, code),
            _ => new(WaymarkPlaceStatus.FailedNativeError, code)
        };
    }

    internal WaymarkPlaceResult ClearCurrentFieldMarkers(bool forceLocalOnly = false)
    {
        if (DalamudServices.ObjectTable.LocalPlayer is null)
            return new(WaymarkPlaceStatus.BlockedNotLoggedIn);

        var controller = MarkingController.Instance();
        if (controller == null)
            return new(WaymarkPlaceStatus.FailedNativeError);

        if (forceLocalOnly || !IsCurrentZoneSupportingNativePresets())
        {
            controller->ClearFieldMarkersLocal();
            MarkSelfPlaced();
            return new(WaymarkPlaceStatus.SuccessLocalPreview);
        }

        if (DalamudServices.Condition[ConditionFlag.InCombat])
            return new(WaymarkPlaceStatus.BlockedInCombat);

        var code = controller->ClearFieldMarkers();
        if (code == 0)
        {
            MarkSelfPlaced();
            return new(WaymarkPlaceStatus.SuccessSynced);
        }

        return code switch
        {
            2 => new(WaymarkPlaceStatus.BlockedCooldown, code),
            4 => new(WaymarkPlaceStatus.BlockedInCombat, code),
            _ => new(WaymarkPlaceStatus.FailedNativeError, code)
        };
    }

    internal NativeSlotSnapshot ReadNativeSlot(int slotIndex)
    {
        if ((uint)slotIndex >= NATIVE_PRESET_SLOT_COUNT)
            throw new ArgumentOutOfRangeException(nameof(slotIndex));

        var module = FieldMarkerModule.Instance();
        if (module == null)
            return new(slotIndex, true, 0, 0, string.Empty, CreateEmptyPoints());

        var gamePreset = module->Presets[slotIndex];
        var points = CreateEmptyPoints();
        var activeCount = 0;
        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            if (!gamePreset.IsMarkerActive(index))
                continue;

            var marker = gamePreset.Markers[index];
            points[index] = new()
            {
                X      = marker.X / 1000f,
                Y      = marker.Y / 1000f,
                Z      = marker.Z / 1000f,
                Active = true
            };
            activeCount++;
        }

        var isEmpty = activeCount == 0 && gamePreset.ContentFinderConditionId == 0;
        var zone = zoneCatalog.Resolve(gamePreset.ContentFinderConditionId, 0);
        var zoneName = zone.DutyName.Length > 0
            ? zone.DutyName
            : gamePreset.ContentFinderConditionId != 0
                ? $"CFC {gamePreset.ContentFinderConditionId}"
                : string.Empty;

        return new(
            slotIndex,
            isEmpty,
            gamePreset.ContentFinderConditionId,
            zone.TerritoryTypeID,
            zoneName,
            points);
    }

    internal bool TryWriteNativeSlot(int slotIndex, WaymarkPresetEntry preset)
    {
        if ((uint)slotIndex >= NATIVE_PRESET_SLOT_COUNT || preset is null || preset.ContentFinderConditionID == 0)
            return false;

        var module = FieldMarkerModule.Instance();
        if (module == null)
            return false;

        var gamePreset = new FieldMarkerPreset
        {
            ContentFinderConditionId = preset.ContentFinderConditionID,
            Timestamp                = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };

        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var point = index < preset.Points.Length ? preset.Points[index] : null;
            if (point is not { Active: true } || !point.IsFinite())
                continue;

            gamePreset.SetMarkerActive(index, true);
            gamePreset.Markers[index] = new GamePresetPoint
            {
                X = (int)MathF.Round(point.X * 1000f),
                Y = (int)MathF.Round(point.Y * 1000f),
                Z = (int)MathF.Round(point.Z * 1000f)
            };
        }

        module->Presets[slotIndex] = gamePreset;
        module->HasChanges         = true;
        module->SaveFile(false);
        return true;
    }

    private static void ApplyMarkersLocally(WaymarkPoint[] points)
    {
        var controller = MarkingController.Instance();
        if (controller == null)
            return;

        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var point = index < points.Length ? points[index] : null;
            var slot = (FieldMarkerPoint)index;
            if (point is { Active: true } && point.IsFinite())
                controller->SetFieldMarkerLocal(slot, new Vector3(point.X, point.Y, point.Z), true);
            else
                controller->SetFieldMarkerLocal(slot, Vector3.Zero, false);
        }
    }

    private static bool IsPlayerOccupiedForWaymark()
    {
        var condition = DalamudServices.Condition;
        return condition[ConditionFlag.BetweenAreas] ||
               condition[ConditionFlag.BetweenAreas51] ||
               condition[ConditionFlag.WatchingCutscene] ||
               condition[ConditionFlag.WatchingCutscene78] ||
               condition[ConditionFlag.OccupiedInCutSceneEvent] ||
               condition[ConditionFlag.DutyRecorderPlayback] ||
               condition[ConditionFlag.LoggingOut];
    }
}
