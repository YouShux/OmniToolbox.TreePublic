using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class WaymarkManager
(
    WaymarkManager.Settings config,
    Action                  saveConfig
) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat,
        Commands =
        [
            new ModuleCommand(
                "Feature.WaymarkManager.Command.Open",
                OmniCommandCatalog.Format("waymark"))
        ]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]                                              = "WaymarkManagerTitle",
            ["Description"]                                        = "WaymarkManagerDescription",
            ["Feature.WaymarkManager.Command.Open"]                = "Feature.WaymarkManager.Command.Open",
            ["Feature.WaymarkManager.OpenWindow"]                  = "Feature.WaymarkManager.OpenWindow",
            ["Feature.WaymarkManager.Setting.AutoPlace"]           = "Feature.WaymarkManager.Setting.AutoPlace",
            ["Feature.WaymarkManager.Setting.AutoPlace.Help"]      = "Feature.WaymarkManager.Setting.AutoPlace.Help",
            ["Feature.WaymarkManager.Setting.SkipExisting"]        = "Feature.WaymarkManager.Setting.SkipExisting",
            ["Feature.WaymarkManager.Setting.SkipExisting.Help"]   = "Feature.WaymarkManager.Setting.SkipExisting.Help",
            ["Feature.WaymarkManager.Setting.AutoCapture"]         = "Feature.WaymarkManager.Setting.AutoCapture",
            ["Feature.WaymarkManager.Setting.AutoCapture.Help"]    = "Feature.WaymarkManager.Setting.AutoCapture.Help",
            ["Feature.WaymarkManager.Setting.NotifyNoPreset"]      = "Feature.WaymarkManager.Setting.NotifyNoPreset",
            ["Feature.WaymarkManager.Setting.NotifyNoPreset.Help"] = "Feature.WaymarkManager.Setting.NotifyNoPreset.Help",
            ["Feature.WaymarkManager.Setting.SafetyChecks"]        = "Feature.WaymarkManager.Setting.SafetyChecks",
            ["Feature.WaymarkManager.Setting.SafetyChecks.Help"]   = "Feature.WaymarkManager.Setting.SafetyChecks.Help",
            ["Feature.WaymarkManager.Setting.Hotkey"]              = "Feature.WaymarkManager.Setting.Hotkey",
            ["Feature.WaymarkManager.Setting.Hotkey.Unbound"]      = "Feature.WaymarkManager.Setting.Hotkey.Unbound",
            ["Feature.WaymarkManager.Setting.Hotkey.Capturing"]    = "Feature.WaymarkManager.Setting.Hotkey.Capturing",
            ["Feature.WaymarkManager.Setting.Hotkey.Help"]         = "Feature.WaymarkManager.Setting.Hotkey.Help",
            ["Feature.WaymarkManager.Settings.GeneralTitle"]       = "Feature.WaymarkManager.Settings.GeneralTitle",
            ["Feature.WaymarkManager.Settings.BuiltinTitle"]       = "Feature.WaymarkManager.Settings.BuiltinTitle",
            ["Feature.WaymarkManager.Settings.BuiltinSummary"]     = "Feature.WaymarkManager.Settings.BuiltinSummary",
            ["Feature.WaymarkManager.Settings.RestoreBuiltin"]     = "Feature.WaymarkManager.Settings.RestoreBuiltin",
            ["Feature.WaymarkManager.Settings.RestoreBuiltin.Help"] = "Feature.WaymarkManager.Settings.RestoreBuiltin.Help",
            ["Feature.WaymarkManager.Settings.ResetDefaults"]      = "Feature.WaymarkManager.Settings.ResetDefaults",
            ["Feature.WaymarkManager.Tab.All"]                     = "Feature.WaymarkManager.Tab.All",
            ["Feature.WaymarkManager.Tab.Current"]                 = "Feature.WaymarkManager.Tab.Current",
            ["Feature.WaymarkManager.Tab.Seen"]                    = "Feature.WaymarkManager.Tab.Seen",
            ["Feature.WaymarkManager.Tab.Native"]                  = "Feature.WaymarkManager.Tab.Native",
            ["Feature.WaymarkManager.Tab.Settings"]                = "Feature.WaymarkManager.Tab.Settings",
            ["Feature.WaymarkManager.Action.NewPreset"]            = "Feature.WaymarkManager.Action.NewPreset",
            ["Feature.WaymarkManager.Action.CollectCurrent"]       = "Feature.WaymarkManager.Action.CollectCurrent",
            ["Feature.WaymarkManager.Action.Import"]               = "Feature.WaymarkManager.Action.Import",
            ["Feature.WaymarkManager.Action.Export"]               = "Feature.WaymarkManager.Action.Export",
            ["Feature.WaymarkManager.Action.ClearField"]           = "Feature.WaymarkManager.Action.ClearField",
            ["Feature.WaymarkManager.Action.Apply"]                = "Feature.WaymarkManager.Action.Apply",
            ["Feature.WaymarkManager.Action.LocalPreview"]         = "Feature.WaymarkManager.Action.LocalPreview",
            ["Feature.WaymarkManager.Action.CopyJSON"]             = "Feature.WaymarkManager.Action.CopyJSON",
            ["Feature.WaymarkManager.Action.WriteNative"]          = "Feature.WaymarkManager.Action.WriteNative",
            ["Feature.WaymarkManager.Action.Delete"]               = "Feature.WaymarkManager.Action.Delete",
            ["Feature.WaymarkManager.Action.ConfirmDelete"]        = "Feature.WaymarkManager.Action.ConfirmDelete",
            ["Feature.WaymarkManager.Action.Promote"]              = "Feature.WaymarkManager.Action.Promote",
            ["Feature.WaymarkManager.Action.PickPlayerPosition"]   = "Feature.WaymarkManager.Action.PickPlayerPosition",
            ["Feature.WaymarkManager.Toolbar.Help"]                = "Feature.WaymarkManager.Toolbar.Help",
            ["Feature.WaymarkManager.SearchHint"]                  = "Feature.WaymarkManager.SearchHint",
            ["Feature.WaymarkManager.ZoneSearchHint"]              = "Feature.WaymarkManager.ZoneSearchHint",
            ["Feature.WaymarkManager.PresetNameHint"]              = "Feature.WaymarkManager.PresetNameHint",
            ["Feature.WaymarkManager.TagsHint"]                    = "Feature.WaymarkManager.TagsHint",
            ["Feature.WaymarkManager.SeenHint"]                    = "Feature.WaymarkManager.SeenHint",
            ["Feature.WaymarkManager.EmptyList"]                   = "Feature.WaymarkManager.EmptyList",
            ["Feature.WaymarkManager.EmptyCurrentZone"]            = "Feature.WaymarkManager.EmptyCurrentZone",
            ["Feature.WaymarkManager.EmptySeen"]                   = "Feature.WaymarkManager.EmptySeen",
            ["Feature.WaymarkManager.SelectPrompt"]                = "Feature.WaymarkManager.SelectPrompt",
            ["Feature.WaymarkManager.CurrentBadge"]                = "Feature.WaymarkManager.CurrentBadge",
            ["Feature.WaymarkManager.UnknownZone"]                 = "Feature.WaymarkManager.UnknownZone",
            ["Feature.WaymarkManager.NonPresetZone"]               = "Feature.WaymarkManager.NonPresetZone",
            ["Feature.WaymarkManager.UnnamedPreset"]               = "Feature.WaymarkManager.UnnamedPreset",
            ["Feature.WaymarkManager.AutoScheme.Label"]            = "Feature.WaymarkManager.AutoScheme.Label",
            ["Feature.WaymarkManager.AutoScheme.None"]             = "Feature.WaymarkManager.AutoScheme.None",
            ["Feature.WaymarkManager.AutoScheme.CurrentActive"]    = "Feature.WaymarkManager.AutoScheme.CurrentActive",
            ["Feature.WaymarkManager.AutoScheme.SetAsActive"]      = "Feature.WaymarkManager.AutoScheme.SetAsActive",
            ["Feature.WaymarkManager.AutoScheme.DisableZone"]      = "Feature.WaymarkManager.AutoScheme.DisableZone",
            ["Feature.WaymarkManager.Badge.AutoSelected"]          = "Feature.WaymarkManager.Badge.AutoSelected",
            ["Feature.WaymarkManager.Badge.Chat"]                  = "Feature.WaymarkManager.Badge.Chat",
            ["Feature.WaymarkManager.Card.Coordinates"]            = "Feature.WaymarkManager.Card.Coordinates",
            ["Feature.WaymarkManager.Card.Arena"]                  = "Feature.WaymarkManager.Card.Arena",
            ["Feature.WaymarkManager.SwapHint"]                    = "Feature.WaymarkManager.SwapHint",
            ["Feature.WaymarkManager.SwapSelected"]                = "Feature.WaymarkManager.SwapSelected",
            ["Feature.WaymarkManager.Coordinates.Help"]            = "Feature.WaymarkManager.Coordinates.Help",
            ["Feature.WaymarkManager.ArenaHoverHint"]              = "Feature.WaymarkManager.ArenaHoverHint",
            ["Feature.WaymarkManager.ActiveCount"]                 = "Feature.WaymarkManager.ActiveCount",
            ["Feature.WaymarkManager.Column.Active"]               = "Feature.WaymarkManager.Column.Active",
            ["Feature.WaymarkManager.Column.Slot"]                 = "Feature.WaymarkManager.Column.Slot",
            ["Feature.WaymarkManager.Column.Pick"]                 = "Feature.WaymarkManager.Column.Pick",
            ["Feature.WaymarkManager.Rule.Enable"]                 = "Feature.WaymarkManager.Rule.Enable",
            ["Feature.WaymarkManager.Rule.Delay"]                  = "Feature.WaymarkManager.Rule.Delay",
            ["Feature.WaymarkManager.Rule.SkipExisting"]           = "Feature.WaymarkManager.Rule.SkipExisting",
            ["Feature.WaymarkManager.Rule.Help"]                   = "Feature.WaymarkManager.Rule.Help",
            ["Feature.WaymarkManager.Rule.ChatPattern"]            = "Feature.WaymarkManager.Rule.ChatPattern",
            ["Feature.WaymarkManager.Rule.ChatPatternHint"]        = "Feature.WaymarkManager.Rule.ChatPatternHint",
            ["Feature.WaymarkManager.Native.Title"]                = "Feature.WaymarkManager.Native.Title",
            ["Feature.WaymarkManager.Native.Help"]                 = "Feature.WaymarkManager.Native.Help",
            ["Feature.WaymarkManager.Native.EmptySlot"]            = "Feature.WaymarkManager.Native.EmptySlot",
            ["Feature.WaymarkManager.Native.ImportToLibrary"]      = "Feature.WaymarkManager.Native.ImportToLibrary",
            ["Feature.WaymarkManager.Native.WriteSelected"]        = "Feature.WaymarkManager.Native.WriteSelected",
            ["Feature.WaymarkManager.Native.ConfirmWrite"]         = "Feature.WaymarkManager.Native.ConfirmWrite",
            ["Feature.WaymarkManager.Native.PageSummary"]          = "Feature.WaymarkManager.Native.PageSummary",
            ["Feature.WaymarkManager.Native.PreviewTitle"]         = "Feature.WaymarkManager.Native.PreviewTitle",
            ["Feature.WaymarkManager.Native.EmptyPreview"]         = "Feature.WaymarkManager.Native.EmptyPreview",
            ["Feature.WaymarkManager.Import.Prompt"]               = "Feature.WaymarkManager.Import.Prompt",
            ["Feature.WaymarkManager.Import.EnableTriggers"]       = "Feature.WaymarkManager.Import.EnableTriggers",
            ["Feature.WaymarkManager.Import.EnableTriggers.Help"]  = "Feature.WaymarkManager.Import.EnableTriggers.Help",
            ["Feature.WaymarkManager.Import.FromFile"]             = "Feature.WaymarkManager.Import.FromFile",
            ["Feature.WaymarkManager.Import.FileDialogTitle"]      = "Feature.WaymarkManager.Import.FileDialogTitle",
            ["Feature.WaymarkManager.Import.Confirm"]              = "Feature.WaymarkManager.Import.Confirm",
            ["Feature.WaymarkManager.Import.Empty"]                = "Feature.WaymarkManager.Import.Empty",
            ["Feature.WaymarkManager.Import.NoValidEntries"]       = "Feature.WaymarkManager.Import.NoValidEntries",
            ["Feature.WaymarkManager.Import.FileNotFound"]         = "Feature.WaymarkManager.Import.FileNotFound",
            ["Feature.WaymarkManager.Import.FileTooLarge"]         = "Feature.WaymarkManager.Import.FileTooLarge",
            ["Feature.WaymarkManager.Category.All"]                = "Feature.WaymarkManager.Category.All",
            ["Feature.WaymarkManager.Category.Ultimate"]           = "Feature.WaymarkManager.Category.Ultimate",
            ["Feature.WaymarkManager.Category.Savage"]             = "Feature.WaymarkManager.Category.Savage",
            ["Feature.WaymarkManager.Category.Extreme"]            = "Feature.WaymarkManager.Category.Extreme",
            ["Feature.WaymarkManager.Category.Criterion"]          = "Feature.WaymarkManager.Category.Criterion",
            ["Feature.WaymarkManager.Category.Raid"]               = "Feature.WaymarkManager.Category.Raid",
            ["Feature.WaymarkManager.Category.Other"]              = "Feature.WaymarkManager.Category.Other",
            ["Feature.WaymarkManager.TriggerKind.DutyStart"]       = "Feature.WaymarkManager.TriggerKind.DutyStart",
            ["Feature.WaymarkManager.TriggerKind.ChatRegex"]       = "Feature.WaymarkManager.TriggerKind.ChatRegex",
            ["Feature.WaymarkManager.Source.Manual"]               = "Feature.WaymarkManager.Source.Manual",
            ["Feature.WaymarkManager.Source.AutoCaptured"]         = "Feature.WaymarkManager.Source.AutoCaptured",
            ["Feature.WaymarkManager.ZoneMode.Synced"]             = "Feature.WaymarkManager.ZoneMode.Synced",
            ["Feature.WaymarkManager.ZoneMode.LocalOnly"]          = "Feature.WaymarkManager.ZoneMode.LocalOnly",
            ["Feature.WaymarkManager.StatusBar.AutoOn"]            = "Feature.WaymarkManager.StatusBar.AutoOn",
            ["Feature.WaymarkManager.StatusBar.AutoOff"]           = "Feature.WaymarkManager.StatusBar.AutoOff",
            ["Feature.WaymarkManager.Hint.NoPreset"]               = "Feature.WaymarkManager.Hint.NoPreset",
            ["Feature.WaymarkManager.Hint.MultiplePresets"]        = "Feature.WaymarkManager.Hint.MultiplePresets",
            ["Feature.WaymarkManager.Status.CreatedPreset"]        = "Feature.WaymarkManager.Status.CreatedPreset",
            ["Feature.WaymarkManager.Status.Collected"]            = "Feature.WaymarkManager.Status.Collected",
            ["Feature.WaymarkManager.Status.SeenCaptured"]         = "Feature.WaymarkManager.Status.SeenCaptured",
            ["Feature.WaymarkManager.Status.Promoted"]             = "Feature.WaymarkManager.Status.Promoted",
            ["Feature.WaymarkManager.Status.CopiedJSON"]           = "Feature.WaymarkManager.Status.CopiedJSON",
            ["Feature.WaymarkManager.Status.Exported"]             = "Feature.WaymarkManager.Status.Exported",
            ["Feature.WaymarkManager.Status.Deleted"]              = "Feature.WaymarkManager.Status.Deleted",
            ["Feature.WaymarkManager.Status.Swapped"]              = "Feature.WaymarkManager.Status.Swapped",
            ["Feature.WaymarkManager.Status.PickedPos"]            = "Feature.WaymarkManager.Status.PickedPos",
            ["Feature.WaymarkManager.Status.Imported"]             = "Feature.WaymarkManager.Status.Imported",
            ["Feature.WaymarkManager.Status.ImportFailed"]         = "Feature.WaymarkManager.Status.ImportFailed",
            ["Feature.WaymarkManager.Status.ImportedNative"]       = "Feature.WaymarkManager.Status.ImportedNative",
            ["Feature.WaymarkManager.Status.WrittenNative"]        = "Feature.WaymarkManager.Status.WrittenNative",
            ["Feature.WaymarkManager.Status.WriteNativeFailed"]    = "Feature.WaymarkManager.Status.WriteNativeFailed",
            ["Feature.WaymarkManager.Status.SelectNativeSlot"]     = "Feature.WaymarkManager.Status.SelectNativeSlot",
            ["Feature.WaymarkManager.Status.AutoSchemeSelected"]   = "Feature.WaymarkManager.Status.AutoSchemeSelected",
            ["Feature.WaymarkManager.Status.AutoSchemeDisabled"]   = "Feature.WaymarkManager.Status.AutoSchemeDisabled",
            ["Feature.WaymarkManager.Status.RestoredBuiltin"]      = "Feature.WaymarkManager.Status.RestoredBuiltin",
            ["Feature.WaymarkManager.Status.BuiltinUpToDate"]      = "Feature.WaymarkManager.Status.BuiltinUpToDate",
            ["Feature.WaymarkManager.Status.SettingsReset"]        = "Feature.WaymarkManager.Status.SettingsReset",
            ["Feature.WaymarkManager.Status.PlacedSynced"]         = "Feature.WaymarkManager.Status.PlacedSynced",
            ["Feature.WaymarkManager.Status.PlacedLocal"]          = "Feature.WaymarkManager.Status.PlacedLocal",
            ["Feature.WaymarkManager.Status.SkippedExisting"]      = "Feature.WaymarkManager.Status.SkippedExisting",
            ["Feature.WaymarkManager.Status.BlockedInCombat"]      = "Feature.WaymarkManager.Status.BlockedInCombat",
            ["Feature.WaymarkManager.Status.BlockedCooldown"]      = "Feature.WaymarkManager.Status.BlockedCooldown",
            ["Feature.WaymarkManager.Status.BlockedOutOfRange"]    = "Feature.WaymarkManager.Status.BlockedOutOfRange",
            ["Feature.WaymarkManager.Status.BlockedInvalid"]       = "Feature.WaymarkManager.Status.BlockedInvalid",
            ["Feature.WaymarkManager.Status.BlockedEmpty"]         = "Feature.WaymarkManager.Status.BlockedEmpty",
            ["Feature.WaymarkManager.Status.BlockedOccupied"]      = "Feature.WaymarkManager.Status.BlockedOccupied",
            ["Feature.WaymarkManager.Status.NotLoggedIn"]          = "Feature.WaymarkManager.Status.NotLoggedIn",
            ["Feature.WaymarkManager.Status.NativeError"]          = "Feature.WaymarkManager.Status.NativeError"
        });

    private readonly Settings    config      = NormalizeSettings(config);
    private readonly Action      saveConfig  = saveConfig;
    private readonly ZoneCatalog zoneCatalog = new();
    private WaymarkHotkey?       hotkey;

    public override bool HasSettings => true;

    protected override void OnStart(FeatureLifetime activation)
    {
        config.Normalize();
        EnsureStorageLoaded();
        StartAutomation(activation);

        hotkey = new WaymarkHotkey(config, ToggleWindow);
        hotkey.Register(activation);

        DalamudServices.PluginInterface.UiBuilder.Draw += DrawOverlay;
        activation.OnStopping(() => DalamudServices.PluginInterface.UiBuilder.Draw -= DrawOverlay);
    }

    protected override void OnStop()
    {
        Close();
        StopAutomation();
        hotkey = null;
        zoneCatalog.Clear();
    }

    protected override bool OnInterruptAutomation()
    {
        if (automationTasks is not { IsBusy: true })
            return false;

        automationTasks.Abort();
        return true;
    }

    public override bool DrawSettings()
    {
        if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.WaymarkManager.OpenWindow"), false))
            OpenWindow();

        return false;
    }

    public override bool ResetSettings()
    {
        var defaults = new Settings();
        config.AutoPlaceEnabled           = defaults.AutoPlaceEnabled;
        config.SkipWhenMarkersExist       = defaults.SkipWhenMarkersExist;
        config.AutoCaptureSeen            = defaults.AutoCaptureSeen;
        config.NotifyWhenNoPreset         = defaults.NotifyWhenNoPreset;
        config.SafetyChecksEnabled        = defaults.SafetyChecksEnabled;
        config.ToggleWindowHotkey         = defaults.ToggleWindowHotkey;
        config.ToggleWindowHotkeyModifier = defaults.ToggleWindowHotkeyModifier;
        hotkey?.SyncRegistration();
        return true;
    }

    public override bool TryHandleCommand(string command, string arguments)
    {
        if (!string.Equals(command, "waymark", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(arguments))
            return false;

        OpenWindow();
        return true;
    }

    private static Settings NormalizeSettings(Settings settings)
    {
        settings.Normalize();
        return settings;
    }

    #region 常量

    private const int    WAYMARK_COUNT                  = 8;
    private const int    NATIVE_PRESET_SLOT_COUNT       = 30;
    private const int    NATIVE_SLOTS_PER_PAGE          = 5;
    private const int    NATIVE_PAGE_COUNT              = 6;
    private const int    STORAGE_SCHEMA_VERSION         = 1;
    private const int    DEFAULT_TRIGGER_DELAY_MS       = 800;
    private const int    MAX_TRIGGER_DELAY_MS           = 10_000;
    private const int    AUTOMATION_TICK_MS             = 250;
    private const int    SEEN_STABILITY_MS              = 2_000;
    private const int    SELF_PLACE_CAPTURE_SUPPRESS_MS = 3_500;
    private const int    REAL_PLACE_COOLDOWN_MS         = 3_000;
    private const int    MIN_SEEN_ACTIVE_MARKERS        = 2;
    private const int    MAX_SEEN_PER_ZONE              = 5;
    private const int    MAX_SEEN_TOTAL                 = 200;
    private const int    MAX_IMPORT_FILE_BYTES          = 8 * 1024 * 1024;
    private const int    MAX_IMPORT_TEXT_LENGTH         = 512 * 1024;
    private const float  MAX_SAFE_PLACE_DISTANCE        = 200f;
    private const float  EQUIVALENT_COORD_TOLERANCE     = 0.05f;
    private const string BUILTIN_WAYMARKS_RESOURCE      = "OmniToolbox.WaymarkManager.BuiltinWaymarks.json.gz";
    private const string LIBRARY_FILE_NAME              = "library.json";
    private const string SEEN_FILE_NAME                 = "seen.json";
    private const string WINDOW_ID                      = "###OmniWaymarkManagerWindow";
    private const string IMPORT_POPUP_ID                = "OmniWaymarkImportModal";

    #endregion
}
