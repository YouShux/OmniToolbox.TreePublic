using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Notifications;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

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
                OmniCommandCatalog.Format("waymark")),
            new ModuleCommand(
                "Feature.WaymarkManager.Command.Place",
                OmniCommandCatalog.Format("waymark", "place <预设名>")),
            new ModuleCommand(
                "Feature.WaymarkManager.Command.Collect",
                OmniCommandCatalog.Format("waymark", "collect [预设名]")),
            new ModuleCommand(
                "Feature.WaymarkManager.Command.Clear",
                OmniCommandCatalog.Format("waymark", "clear")),
            new ModuleCommand(
                "Feature.WaymarkManager.Command.Auto",
                OmniCommandCatalog.Format("waymark", "auto [on|off|toggle]"))
        ]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]                                              = "WaymarkManagerTitle",
            ["Description"]                                        = "WaymarkManagerDescription",
            ["Feature.WaymarkManager.Command.Open"]                = "Feature.WaymarkManager.Command.Open",
            ["Feature.WaymarkManager.Command.Place"]               = "Feature.WaymarkManager.Command.Place",
            ["Feature.WaymarkManager.Command.Collect"]             = "Feature.WaymarkManager.Command.Collect",
            ["Feature.WaymarkManager.Command.Clear"]               = "Feature.WaymarkManager.Command.Clear",
            ["Feature.WaymarkManager.Command.Auto"]                = "Feature.WaymarkManager.Command.Auto",
            ["Feature.WaymarkManager.OpenWindow"]                  = "Feature.WaymarkManager.OpenWindow",
            ["Feature.WaymarkManager.Setting.AutoPlace"]           = "Feature.WaymarkManager.Setting.AutoPlace",
            ["Feature.WaymarkManager.Setting.AutoPlace.Help"]      = "Feature.WaymarkManager.Setting.AutoPlace.Help",
            ["Feature.WaymarkManager.Setting.SkipExisting"]        = "Feature.WaymarkManager.Setting.SkipExisting",
            ["Feature.WaymarkManager.Setting.SkipExisting.Help"]   = "Feature.WaymarkManager.Setting.SkipExisting.Help",
            ["Feature.WaymarkManager.Setting.AutoCapture"]         = "Feature.WaymarkManager.Setting.AutoCapture",
            ["Feature.WaymarkManager.Setting.AutoCapture.Help"]    = "Feature.WaymarkManager.Setting.AutoCapture.Help",
            ["Feature.WaymarkManager.Setting.SafetyChecks"]        = "Feature.WaymarkManager.Setting.SafetyChecks",
            ["Feature.WaymarkManager.Setting.SafetyChecks.Help"]   = "Feature.WaymarkManager.Setting.SafetyChecks.Help",
            ["Feature.WaymarkManager.Setting.Hotkey"]              = "Feature.WaymarkManager.Setting.Hotkey",
            ["Feature.WaymarkManager.Setting.Hotkey.Unbound"]      = "Feature.WaymarkManager.Setting.Hotkey.Unbound",
            ["Feature.WaymarkManager.Setting.Hotkey.Capturing"]    = "Feature.WaymarkManager.Setting.Hotkey.Capturing",
            ["Feature.WaymarkManager.Setting.Hotkey.Help"]         = "Feature.WaymarkManager.Setting.Hotkey.Help",
            ["Feature.WaymarkManager.Tab.All"]                     = "Feature.WaymarkManager.Tab.All",
            ["Feature.WaymarkManager.Tab.Current"]                 = "Feature.WaymarkManager.Tab.Current",
            ["Feature.WaymarkManager.Tab.Seen"]                    = "Feature.WaymarkManager.Tab.Seen",
            ["Feature.WaymarkManager.Tab.Native"]                  = "Feature.WaymarkManager.Tab.Native",
            ["Feature.WaymarkManager.Tab.Rules"]                   = "Feature.WaymarkManager.Tab.Rules",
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
            ["Feature.WaymarkManager.Action.Edit"]                 = "Feature.WaymarkManager.Action.Edit",
            ["Feature.WaymarkManager.Action.PickPlayerPosition"]   = "Feature.WaymarkManager.Action.PickPlayerPosition",
            ["Feature.WaymarkManager.Toolbar.Help"]                = "Feature.WaymarkManager.Toolbar.Help",
            ["Feature.WaymarkManager.SearchHint"]                  = "Feature.WaymarkManager.SearchHint",
            ["Feature.WaymarkManager.ZoneSearchHint"]              = "Feature.WaymarkManager.ZoneSearchHint",
            ["Feature.WaymarkManager.PresetNameHint"]              = "Feature.WaymarkManager.PresetNameHint",
            ["Feature.WaymarkManager.TagsHint"]                    = "Feature.WaymarkManager.TagsHint",
            ["Feature.WaymarkManager.Filter.OnlyCurrent"]          = "Feature.WaymarkManager.Filter.OnlyCurrent",
            ["Feature.WaymarkManager.AutoStatus.On"]               = "Feature.WaymarkManager.AutoStatus.On",
            ["Feature.WaymarkManager.AutoStatus.Off"]              = "Feature.WaymarkManager.AutoStatus.Off",
            ["Feature.WaymarkManager.SeenHint"]                    = "Feature.WaymarkManager.SeenHint",
            ["Feature.WaymarkManager.EmptyList"]                   = "Feature.WaymarkManager.EmptyList",
            ["Feature.WaymarkManager.EmptySeen"]                   = "Feature.WaymarkManager.EmptySeen",
            ["Feature.WaymarkManager.SelectPrompt"]                = "Feature.WaymarkManager.SelectPrompt",
            ["Feature.WaymarkManager.CurrentBadge"]                = "Feature.WaymarkManager.CurrentBadge",
            ["Feature.WaymarkManager.UnknownZone"]                 = "Feature.WaymarkManager.UnknownZone",
            ["Feature.WaymarkManager.NonPresetZone"]               = "Feature.WaymarkManager.NonPresetZone",
            ["Feature.WaymarkManager.UnnamedPreset"]               = "Feature.WaymarkManager.UnnamedPreset",
            ["Feature.WaymarkManager.Badge.Start"]                 = "Feature.WaymarkManager.Badge.Start",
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
            ["Feature.WaymarkManager.Column.Zone"]                 = "Feature.WaymarkManager.Column.Zone",
            ["Feature.WaymarkManager.Column.Preset"]               = "Feature.WaymarkManager.Column.Preset",
            ["Feature.WaymarkManager.Column.TriggerKind"]          = "Feature.WaymarkManager.Column.TriggerKind",
            ["Feature.WaymarkManager.Column.Condition"]            = "Feature.WaymarkManager.Column.Condition",
            ["Feature.WaymarkManager.Column.Delay"]                = "Feature.WaymarkManager.Column.Delay",
            ["Feature.WaymarkManager.Column.Operation"]            = "Feature.WaymarkManager.Column.Operation",
            ["Feature.WaymarkManager.Rule.Enable"]                 = "Feature.WaymarkManager.Rule.Enable",
            ["Feature.WaymarkManager.Rule.Delay"]                  = "Feature.WaymarkManager.Rule.Delay",
            ["Feature.WaymarkManager.Rule.SkipExisting"]           = "Feature.WaymarkManager.Rule.SkipExisting",
            ["Feature.WaymarkManager.Rule.Help"]                   = "Feature.WaymarkManager.Rule.Help",
            ["Feature.WaymarkManager.Rule.ChatPattern"]            = "Feature.WaymarkManager.Rule.ChatPattern",
            ["Feature.WaymarkManager.Rule.ChatPatternHint"]        = "Feature.WaymarkManager.Rule.ChatPatternHint",
            ["Feature.WaymarkManager.Rule.DutyStartCondition"]     = "Feature.WaymarkManager.Rule.DutyStartCondition",
            ["Feature.WaymarkManager.Rules.Title"]                 = "Feature.WaymarkManager.Rules.Title",
            ["Feature.WaymarkManager.Rules.Empty"]                 = "Feature.WaymarkManager.Rules.Empty",
            ["Feature.WaymarkManager.Native.Title"]                = "Feature.WaymarkManager.Native.Title",
            ["Feature.WaymarkManager.Native.Help"]                 = "Feature.WaymarkManager.Native.Help",
            ["Feature.WaymarkManager.Native.EmptySlot"]            = "Feature.WaymarkManager.Native.EmptySlot",
            ["Feature.WaymarkManager.Native.ImportToLibrary"]      = "Feature.WaymarkManager.Native.ImportToLibrary",
            ["Feature.WaymarkManager.Native.WriteSelected"]        = "Feature.WaymarkManager.Native.WriteSelected",
            ["Feature.WaymarkManager.Native.ConfirmWrite"]         = "Feature.WaymarkManager.Native.ConfirmWrite",
            ["Feature.WaymarkManager.Native.PageSummary"]          = "Feature.WaymarkManager.Native.PageSummary",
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
            ["Feature.WaymarkManager.Status.Collected"]            = "Feature.WaymarkManager.Status.Collected",
            ["Feature.WaymarkManager.Status.NoMarkersToCollect"]   = "Feature.WaymarkManager.Status.NoMarkersToCollect",
            ["Feature.WaymarkManager.Status.PresetNotFound"]       = "Feature.WaymarkManager.Status.PresetNotFound",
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
            ["Feature.WaymarkManager.Status.AutoEnabled"]          = "Feature.WaymarkManager.Status.AutoEnabled",
            ["Feature.WaymarkManager.Status.AutoDisabled"]         = "Feature.WaymarkManager.Status.AutoDisabled",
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

    private readonly Settings    config     = NormalizeSettings(config);
    private readonly Action      saveConfig = saveConfig;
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
        var changed = false;
        if (hotkey is { IsCapturing: true } && hotkey.TryCapture())
            changed = true;

        if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.WaymarkManager.OpenWindow"), false))
            OpenWindow();

        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        var autoPlaceLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.AutoPlace");
        var skipExistingLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.SkipExisting");
        var autoCaptureLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.AutoCapture");
        var safetyLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.SafetyChecks");
        var hotkeyLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey");
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var helpSize = OmniControls.HelpIconSize();

        using var table = OmniControls.SettingsTable(
            "##waymarkManagerSettings",
            [
                OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(autoPlaceLabel), helpSize], spacing),
                OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(skipExistingLabel), helpSize], spacing),
                OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(autoCaptureLabel), helpSize], spacing),
                OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(safetyLabel), helpSize], spacing),
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(hotkeyLabel), OmniControls.CompactButtonSize("Ctrl + Shift + W"), helpSize], spacing)
            ],
            ["##wmAuto", "##wmSkip", "##wmCapture"],
            columnsPerRow: 3,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
        if (!table)
            return changed;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var autoPlace = config.AutoPlaceEnabled;
        if (OmniControls.Checkbox(autoPlaceLabel, ref autoPlace))
        {
            config.AutoPlaceEnabled = autoPlace;
            changed                 = true;
        }
        OmniControls.SameLineOrWrap(helpSize.X, spacing);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.AutoPlace.Help"), referenceText: autoPlaceLabel);

        ImGui.TableNextColumn();
        var skipExisting = config.SkipWhenMarkersExist;
        if (OmniControls.Checkbox(skipExistingLabel, ref skipExisting))
        {
            config.SkipWhenMarkersExist = skipExisting;
            changed                     = true;
        }
        OmniControls.SameLineOrWrap(helpSize.X, spacing);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.SkipExisting.Help"), referenceText: skipExistingLabel);

        ImGui.TableNextColumn();
        var autoCapture = config.AutoCaptureSeen;
        if (OmniControls.Checkbox(autoCaptureLabel, ref autoCapture))
        {
            config.AutoCaptureSeen = autoCapture;
            changed                = true;
        }
        OmniControls.SameLineOrWrap(helpSize.X, spacing);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.AutoCapture.Help"), referenceText: autoCaptureLabel);

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var safetyChecks = config.SafetyChecksEnabled;
        if (OmniControls.Checkbox(safetyLabel, ref safetyChecks))
        {
            config.SafetyChecksEnabled = safetyChecks;
            changed                    = true;
        }
        OmniControls.SameLineOrWrap(helpSize.X, spacing);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.SafetyChecks.Help"), referenceText: safetyLabel);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(hotkeyLabel);
        ImGui.SameLine();
        var hotkeyText = hotkey is { IsCapturing: true }
            ? OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey.Capturing")
            : hotkey?.FormatDisplay(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey.Unbound"))
              ?? OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey.Unbound");
        if (OmniControls.SmallButton($"{hotkeyText}##wmHotkeyBtn", hotkey is { IsCapturing: true }))
            hotkey?.StartCapture();
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && config.ToggleWindowHotkey != 0)
        {
            hotkey?.Clear();
            changed = true;
        }
        OmniControls.SameLineOrWrap(helpSize.X, spacing);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey.Help"), referenceText: hotkeyLabel);

        return changed;
    }

    public override bool ResetSettings()
    {
        var defaults = new Settings();
        config.AutoPlaceEnabled           = defaults.AutoPlaceEnabled;
        config.SkipWhenMarkersExist       = defaults.SkipWhenMarkersExist;
        config.AutoCaptureSeen            = defaults.AutoCaptureSeen;
        config.SafetyChecksEnabled        = defaults.SafetyChecksEnabled;
        config.ToggleWindowHotkey         = defaults.ToggleWindowHotkey;
        config.ToggleWindowHotkeyModifier = defaults.ToggleWindowHotkeyModifier;
        hotkey?.SyncRegistration();
        return true;
    }

    public override bool TryHandleCommand(string command, string arguments)
    {
        if (!string.Equals(command, "waymark", StringComparison.OrdinalIgnoreCase))
            return false;

        var trimmed = arguments.Trim();
        if (trimmed.Length == 0)
        {
            OpenWindow();
            return true;
        }

        var (subcommand, rest) = OmniCommandCatalog.Split(trimmed);
        switch (subcommand.ToLowerInvariant())
        {
            case "place" or "apply" or "应用" or "應用":
                return HandlePlaceCommand(rest);
            case "collect" or "save" or "收集":
                return HandleCollectCommand(rest);
            case "clear" or "清空":
                return HandleClearCommand(rest);
            case "auto" or "自动" or "自動":
                return HandleAutoToggleCommand(rest);
            default:
                return false;
        }
    }

    private bool HandlePlaceCommand(string presetName)
    {
        var query = presetName.Trim().Trim('"');
        if (query.Length == 0)
            return false;

        var zone = zoneCatalog.GetCurrentZone();
        var preset = FindPresetByName(query, zone.ContentFinderConditionID, zone.TerritoryTypeID);
        if (preset is null)
        {
            OmniNotifier.ChatError(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.PresetNotFound"), query));
            return true;
        }

        var result = PlacePreset(preset, forceLocalPreview: false, respectSkipExisting: false);
        ReportPlaceResult(preset.Name, result);
        if (result.Succeeded)
            OmniNotifier.Chat(statusMessage);
        else
            OmniNotifier.ChatError(statusMessage);
        return true;
    }

    private bool HandleCollectCommand(string customName)
    {
        var name = customName.Trim().Trim('"');
        if (!TryCaptureCurrentToLibrary(name, out var captured) || captured is null)
        {
            OmniNotifier.ChatError(OmniLoc.Get(this, "Feature.WaymarkManager.Status.NoMarkersToCollect"));
            return true;
        }

        selectedPresetID   = captured.ID;
        syncedEditPresetID = Guid.Empty;
        var message = string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.Collected"), captured.Name);
        SetStatusMessage(message, StatusSeverity.Success);
        OmniNotifier.Chat(message);
        return true;
    }

    private bool HandleClearCommand(string rest)
    {
        if (rest.Length != 0)
            return false;

        var result = ClearCurrentFieldMarkers();
        ReportPlaceResult(OmniLoc.Get(this, "Feature.WaymarkManager.Action.ClearField"), result);
        if (result.Succeeded)
            OmniNotifier.Chat(statusMessage);
        else
            OmniNotifier.ChatError(statusMessage);
        return true;
    }

    private bool HandleAutoToggleCommand(string argument)
    {
        var lower = argument.Trim().ToLowerInvariant();
        var nextState = lower switch
        {
            "" or "toggle" or "切换" or "切換" => !config.AutoPlaceEnabled,
            "on" or "1" or "true" or "开启" or "開啟" => true,
            "off" or "0" or "false" or "关闭" or "關閉" => false,
            _ => (bool?)null
        };
        if (nextState is not { } enabled)
            return false;

        config.AutoPlaceEnabled = enabled;
        saveConfig();
        var message = OmniLoc.Get(this, enabled
            ? "Feature.WaymarkManager.Status.AutoEnabled"
            : "Feature.WaymarkManager.Status.AutoDisabled");
        SetStatusMessage(message, enabled ? StatusSeverity.Success : StatusSeverity.Warning);
        OmniNotifier.Chat(message);
        return true;
    }

    private static Settings NormalizeSettings(Settings settings)
    {
        settings.Normalize();
        return settings;
    }

    #region 常量

    private const int   WAYMARK_COUNT                   = 8;
    private const int   NATIVE_PRESET_SLOT_COUNT        = 30;
    private const int   NATIVE_SLOTS_PER_PAGE           = 5;
    private const int   NATIVE_PAGE_COUNT               = 6;
    private const int   STORAGE_SCHEMA_VERSION          = 1;
    private const int   DEFAULT_TRIGGER_DELAY_MS        = 800;
    private const int   MAX_TRIGGER_DELAY_MS            = 10_000;
    private const int   AUTOMATION_TICK_MS              = 250;
    private const int   SEEN_STABILITY_MS               = 2_000;
    private const int   SELF_PLACE_CAPTURE_SUPPRESS_MS  = 3_500;
    private const int   REAL_PLACE_COOLDOWN_MS          = 3_000;
    private const int   MIN_SEEN_ACTIVE_MARKERS         = 2;
    private const int   MAX_SEEN_PER_ZONE               = 5;
    private const int   MAX_SEEN_TOTAL                  = 200;
    private const int   MAX_IMPORT_FILE_BYTES           = 8 * 1024 * 1024;
    private const int   MAX_IMPORT_TEXT_LENGTH          = 512 * 1024;
    private const float MAX_SAFE_PLACE_DISTANCE         = 200f;
    private const float EQUIVALENT_COORD_TOLERANCE      = 0.05f;
    private const string LIBRARY_FILE_NAME              = "library.json";
    private const string SEEN_FILE_NAME                 = "seen.json";
    private const string WINDOW_ID                      = "###OmniWaymarkManagerWindow";
    private const string IMPORT_POPUP_ID                = "OmniWaymarkImportModal";

    #endregion
}
