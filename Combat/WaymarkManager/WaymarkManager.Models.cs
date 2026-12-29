namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager
{
    public sealed class Settings
    {
        public bool AutoPlaceEnabled { get; set; } = true;

        public bool SkipWhenMarkersExist { get; set; } = true;

        public bool AutoCaptureSeen { get; set; } = true;

        public bool NotifyWhenNoPreset { get; set; } = true;

        public bool SafetyChecksEnabled { get; set; } = true;

        public int ToggleWindowHotkey { get; set; }

        public HotkeyModifier ToggleWindowHotkeyModifier { get; set; } = HotkeyModifier.None;

        public Vector2 WindowSize { get; set; }

        public void Normalize()
        {
            if (!Enum.IsDefined(ToggleWindowHotkeyModifier))
                ToggleWindowHotkeyModifier = HotkeyModifier.None;
            if (ToggleWindowHotkey < 0 || ToggleWindowHotkey > 0xFF)
                ToggleWindowHotkey = 0;
            if (!float.IsFinite(WindowSize.X) || !float.IsFinite(WindowSize.Y) || WindowSize.X < 0f || WindowSize.Y < 0f)
                WindowSize = Vector2.Zero;
        }
    }

    public enum HotkeyModifier
    {
        None,
        Control,
        Shift,
        Alt
    }

    public enum WaymarkCategory
    {
        Ultimate  = 0,
        Extreme   = 2,
        Criterion = 3,
        Raid      = 4,
        Other     = 5
    }

    public enum WaymarkTriggerKind
    {
        OnDutyStart,
        OnChatRegex
    }

    public enum WaymarkSourceKind
    {
        BuiltIn,
        Manual,
        AutoCaptured,
        ImportedXML,
        ImportedJSON,
        NativeSlot
    }

    public enum WaymarkPlaceStatus
    {
        SuccessSynced,
        SuccessLocalPreview,
        SkippedExistingMarkers,
        BlockedNotLoggedIn,
        BlockedInCombat,
        BlockedOccupied,
        BlockedCooldown,
        BlockedInvalidCoordinates,
        BlockedOutOfRange,
        BlockedEmptyPreset,
        FailedNativeError
    }

    public sealed class WaymarkPoint
    {
        public float X { get; set; }

        public float Y { get; set; }

        public float Z { get; set; }

        public bool Active { get; set; }

        public WaymarkPoint Clone() => new()
        {
            X      = X,
            Y      = Y,
            Z      = Z,
            Active = Active
        };

        public bool IsFinite() => float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z);
    }

    public sealed class WaymarkTriggerRule
    {
        public bool Enabled { get; set; }

        public WaymarkTriggerKind Kind { get; set; } = WaymarkTriggerKind.OnDutyStart;

        public string ChatPattern { get; set; } = string.Empty;

        public int DelayMilliseconds { get; set; } = DEFAULT_TRIGGER_DELAY_MS;

        public bool SkipWhenMarkersExist { get; set; } = true;

        public WaymarkTriggerRule Clone() => new()
        {
            Enabled              = Enabled,
            Kind                 = Kind,
            ChatPattern          = ChatPattern,
            DelayMilliseconds    = DelayMilliseconds,
            SkipWhenMarkersExist = SkipWhenMarkersExist
        };

        public void Normalize()
        {
            if (!Enum.IsDefined(Kind))
                Kind = WaymarkTriggerKind.OnDutyStart;
            ChatPattern       = (ChatPattern ?? string.Empty).Trim();
            DelayMilliseconds = Math.Clamp(DelayMilliseconds, 0, MAX_TRIGGER_DELAY_MS);
        }
    }

    public sealed class WaymarkPresetEntry
    {
        public Guid ID { get; set; } = Guid.NewGuid();

        public string BuiltinKey { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public ushort ContentFinderConditionID { get; set; }

        public uint TerritoryTypeID { get; set; }

        public WaymarkCategory Category { get; set; } = WaymarkCategory.Other;

        public List<string> Tags { get; set; } = [];

        public WaymarkPoint[] Points { get; set; } = CreateEmptyPoints();

        public WaymarkSourceKind Source { get; set; } = WaymarkSourceKind.Manual;

        public DateTimeOffset UpdatedAtUTC { get; set; } = DateTimeOffset.UtcNow;

        public WaymarkTriggerRule Trigger { get; set; } = new();

        public int ActiveCount
        {
            get
            {
                var count = 0;
                for (var index = 0; index < Points.Length && index < WAYMARK_COUNT; index++)
                {
                    if (Points[index] is { Active: true })
                        count++;
                }

                return count;
            }
        }

        public WaymarkPresetEntry Clone()
        {
            var points = CreateEmptyPoints();
            for (var index = 0; index < WAYMARK_COUNT; index++)
                points[index] = index < Points.Length && Points[index] is not null ? Points[index].Clone() : new();

            return new()
            {
                ID                       = ID,
                BuiltinKey               = BuiltinKey,
                Name                     = Name,
                ContentFinderConditionID = ContentFinderConditionID,
                TerritoryTypeID          = TerritoryTypeID,
                Category                 = Category,
                Tags                     = [.. Tags],
                Points                   = points,
                Source                   = Source,
                UpdatedAtUTC             = UpdatedAtUTC,
                Trigger                  = Trigger.Clone()
            };
        }

        public void Normalize()
        {
            if (ID == Guid.Empty)
                ID = Guid.NewGuid();
            BuiltinKey = (BuiltinKey ?? string.Empty).Trim();
            Name       = (Name ?? string.Empty).Trim();
            if ((int)Category == 1)
                Category = WaymarkCategory.Raid;
            if (!Enum.IsDefined(Category))
                Category = WaymarkCategory.Other;
            if (!Enum.IsDefined(Source))
                Source = WaymarkSourceKind.Manual;

            Tags ??= [];
            var normalizedTags = new List<string>(Tags.Count);
            var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawTag in Tags)
            {
                var trimmed = (rawTag ?? string.Empty).Trim();
                if (trimmed.Length > 0 && seenTags.Add(trimmed))
                    normalizedTags.Add(trimmed);
            }

            Tags = normalizedTags;

            var normalizedPoints = CreateEmptyPoints();
            if (Points is not null)
            {
                for (var index = 0; index < WAYMARK_COUNT && index < Points.Length; index++)
                {
                    var point = Points[index];
                    if (point is null || !point.IsFinite())
                        continue;

                    normalizedPoints[index] = point.Active
                        ? new() { X = point.X, Y = point.Y, Z = point.Z, Active = true }
                        : new();
                }
            }

            Points = normalizedPoints;
            Trigger ??= new();
            Trigger.Normalize();
        }
    }

    internal sealed class WaymarkLibraryFile
    {
        public int SchemaVersion { get; set; } = STORAGE_SCHEMA_VERSION;

        public int BuiltinPackVersion { get; set; }

        public List<string> DismissedBuiltinKeys { get; set; } = [];

        public Dictionary<uint, Guid> SelectedAutoPresetByZone { get; set; } = [];

        public List<WaymarkPresetEntry> Presets { get; set; } = [];
    }

    internal sealed class BuiltinWaymarkPack
    {
        public int SchemaVersion { get; set; } = STORAGE_SCHEMA_VERSION;

        public int PackVersion { get; set; }

        public string Source { get; set; } = string.Empty;

        public List<WaymarkPresetEntry> Presets { get; set; } = [];
    }

    internal sealed class WaymarkSeenFile
    {
        public int SchemaVersion { get; set; } = STORAGE_SCHEMA_VERSION;

        public List<WaymarkPresetEntry> SeenPresets { get; set; } = [];
    }

    internal readonly record struct WaymarkPlaceResult
    (
        WaymarkPlaceStatus Status,
        byte               NativeCode = 0
    )
    {
        public bool Succeeded => Status is WaymarkPlaceStatus.SuccessSynced or WaymarkPlaceStatus.SuccessLocalPreview;
    }

    internal readonly record struct NativeSlotSnapshot
    (
        int            SlotIndex,
        bool           IsEmpty,
        ushort         ContentFinderConditionID,
        uint           TerritoryTypeID,
        string         ZoneName,
        WaymarkPoint[] Points
    );

    internal readonly record struct ImportResult
    (
        int    ImportedCount,
        int    SkippedCount,
        string ErrorMessage
    );

    private static WaymarkPoint[] CreateEmptyPoints()
    {
        var points = new WaymarkPoint[WAYMARK_COUNT];
        for (var index = 0; index < WAYMARK_COUNT; index++)
            points[index] = new();
        return points;
    }
}
