using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Colors;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.UI.Theme;
using FFXIVDevice = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class MacroRedirection(
    MacroRedirection.Settings config,
    Action                    saveConfig
) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat,
        Commands =
        [
            new ModuleCommand(
                "Feature.MacroRedirection.CommandDescription",
                OmniCommandCatalog.Format("macroredirection"))
        ]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "MacroRedirectionTitle",
            ["Description"] = "MacroRedirectionDescription",
            ["Feature.MacroRedirection.CommandDescription"] = "Command.macroredirection.Description",
            ["Feature.MacroRedirection.Tab.Actions"] = "Feature.MacroRedirection.Tab.Actions",
            ["Feature.MacroRedirection.Tab.Settings"] = "Feature.MacroRedirection.Tab.Settings",
            ["Feature.MacroRedirection.IgnoreErrors"] = "Feature.MacroRedirection.IgnoreErrors",
            ["Feature.MacroRedirection.IgnoreErrors.Help"] = "Feature.MacroRedirection.IgnoreErrors.Help",
            ["Feature.MacroRedirection.RangeCheck"] = "Feature.MacroRedirection.RangeCheck",
            ["Feature.MacroRedirection.RangeCheck.Help"] = "Feature.MacroRedirection.RangeCheck.Help",
            ["Feature.MacroRedirection.DefaultCursorMouseover"] = "Feature.MacroRedirection.DefaultCursorMouseover",
            ["Feature.MacroRedirection.DefaultCursorMouseover.Help"] = "Feature.MacroRedirection.DefaultCursorMouseover.Help",
            ["Feature.MacroRedirection.EnableMacroQueueing"] = "Feature.MacroRedirection.EnableMacroQueueing",
            ["Feature.MacroRedirection.EnableMacroQueueing.Help"] = "Feature.MacroRedirection.EnableMacroQueueing.Help",
            ["Feature.MacroRedirection.Crosshair.Section"] = "Feature.MacroRedirection.Crosshair.Section",
            ["Feature.MacroRedirection.Crosshair.Draw"] = "Feature.MacroRedirection.Crosshair.Draw",
            ["Feature.MacroRedirection.Crosshair.Draw.Help"] = "Feature.MacroRedirection.Crosshair.Draw.Help",
            ["Feature.MacroRedirection.Crosshair.X"] = "Feature.MacroRedirection.Crosshair.X",
            ["Feature.MacroRedirection.Crosshair.Y"] = "Feature.MacroRedirection.Crosshair.Y",
            ["Feature.MacroRedirection.Crosshair.Size"] = "Feature.MacroRedirection.Crosshair.Size",
            ["Feature.MacroRedirection.Crosshair.Thickness"] = "Feature.MacroRedirection.Crosshair.Thickness",
            ["Feature.MacroRedirection.Crosshair.InvalidColor"] = "Feature.MacroRedirection.Crosshair.InvalidColor",
            ["Feature.MacroRedirection.Crosshair.ValidColor"] = "Feature.MacroRedirection.Crosshair.ValidColor",
            ["Feature.MacroRedirection.Crosshair.CastColor"] = "Feature.MacroRedirection.Crosshair.CastColor",
            ["Feature.MacroRedirection.Reset"] = "Feature.MacroRedirection.Reset",
            ["Feature.MacroRedirection.RoleActions"] = "Feature.MacroRedirection.RoleActions",
            ["Feature.MacroRedirection.SelectJobPrompt"] = "Feature.MacroRedirection.SelectJobPrompt",
            ["Feature.MacroRedirection.SearchHint"] = "Feature.MacroRedirection.SearchHint",
            ["Feature.MacroRedirection.Section.Configured"] = "Feature.MacroRedirection.Section.Configured",
            ["Feature.MacroRedirection.Section.Unconfigured"] = "Feature.MacroRedirection.Section.Unconfigured",
            ["Feature.MacroRedirection.StatsSummary"] = "Feature.MacroRedirection.StatsSummary",
            ["Feature.MacroRedirection.EmptyActions"] = "Feature.MacroRedirection.EmptyActions",
            ["Feature.MacroRedirection.CollapseCard"] = "Feature.MacroRedirection.CollapseCard",
            ["Feature.MacroRedirection.ExpandCard"] = "Feature.MacroRedirection.ExpandCard",
            ["Feature.MacroRedirection.ExportClipboard"] = "Feature.MacroRedirection.ExportClipboard",
            ["Feature.MacroRedirection.ImportClipboard"] = "Feature.MacroRedirection.ImportClipboard",
            ["Feature.MacroRedirection.ImportClipboard.Help"] = "Feature.MacroRedirection.ImportClipboard.Help",
            ["Feature.MacroRedirection.Reorder"] = "Feature.MacroRedirection.Reorder",
            ["Feature.MacroRedirection.ClearAll"] = "Feature.MacroRedirection.ClearAll",
            ["Feature.MacroRedirection.HoldCtrlShiftHint"] = "Feature.MacroRedirection.HoldCtrlShiftHint",
            ["Feature.MacroRedirection.TargetPriority"] = "Feature.MacroRedirection.TargetPriority",
            ["Feature.MacroRedirection.TargetType.Ally"] = "Feature.MacroRedirection.TargetType.Ally",
            ["Feature.MacroRedirection.TargetType.Any"] = "Feature.MacroRedirection.TargetType.Any",
            ["Feature.MacroRedirection.TargetType.Ground"] = "Feature.MacroRedirection.TargetType.Ground",
            ["Feature.MacroRedirection.TargetType.Hostile"] = "Feature.MacroRedirection.TargetType.Hostile",
            ["Feature.MacroRedirection.AddCompact"] = "Feature.MacroRedirection.AddCompact",
            ["Feature.MacroRedirection.AddTarget"] = "Feature.MacroRedirection.AddTarget",
            ["Feature.MacroRedirection.Delete"] = "Feature.MacroRedirection.Delete",
            ["Feature.MacroRedirection.ModifierLabel"] = "Feature.MacroRedirection.ModifierLabel",
            ["Feature.MacroRedirection.Modifier.None"] = "Feature.MacroRedirection.Modifier.None",
            ["Feature.MacroRedirection.Target.UIMouseover"] = "Feature.MacroRedirection.Target.UIMouseover",
            ["Feature.MacroRedirection.Target.FieldMouseover"] = "Feature.MacroRedirection.Target.FieldMouseover",
            ["Feature.MacroRedirection.Target.Crosshair"] = "Feature.MacroRedirection.Target.Crosshair",
            ["Feature.MacroRedirection.Target.MouseLocation"] = "Feature.MacroRedirection.Target.MouseLocation",
            ["Feature.MacroRedirection.Target.Target"] = "Feature.MacroRedirection.Target.Target",
            ["Feature.MacroRedirection.Target.FocusTarget"] = "Feature.MacroRedirection.Target.FocusTarget",
            ["Feature.MacroRedirection.Target.TargetOfTarget"] = "Feature.MacroRedirection.Target.TargetOfTarget",
            ["Feature.MacroRedirection.Target.Self"] = "Feature.MacroRedirection.Target.Self",
            ["Feature.MacroRedirection.Target.PartySlot"] = "Feature.MacroRedirection.Target.PartySlot",
            ["Feature.MacroRedirection.Preset.Description"] = "Feature.MacroRedirection.Preset.Description",
            ["Feature.MacroRedirection.Preset.Section"] = "Feature.MacroRedirection.Preset.Section",
            ["Feature.MacroRedirection.Preset.Movement"] = "Feature.MacroRedirection.Preset.Movement",
            ["Feature.MacroRedirection.Preset.Healer"] = "Feature.MacroRedirection.Preset.Healer",
            ["Feature.MacroRedirection.Preset.Imported"] = "Feature.MacroRedirection.Preset.Imported",
            ["Feature.MacroRedirection.Clipboard.Exported"] = "Feature.MacroRedirection.Clipboard.Exported",
            ["Feature.MacroRedirection.Clipboard.Imported"] = "Feature.MacroRedirection.Clipboard.Imported",
            ["Feature.MacroRedirection.Clipboard.Empty"] = "Feature.MacroRedirection.Clipboard.Empty",
            ["Feature.MacroRedirection.Clipboard.Cleared"] = "Feature.MacroRedirection.Clipboard.Cleared",
            ["Feature.MacroRedirection.Clipboard.NoEntries"] = "Feature.MacroRedirection.Clipboard.NoEntries",
            ["Feature.MacroRedirection.ImportFailed"] = "Feature.MacroRedirection.ImportFailed",
            ["Feature.MacroRedirection.ExportFailed"] = "Feature.MacroRedirection.ExportFailed",
            ["Feature.MacroRedirection.Error.OutOfLoS"] = "Feature.MacroRedirection.Error.OutOfLoS",
            ["Feature.MacroRedirection.Error.OutOfRange"] = "Feature.MacroRedirection.Error.OutOfRange",
            ["Feature.MacroRedirection.Error.InvalidTarget"] = "Feature.MacroRedirection.Error.InvalidTarget"
        });

    private readonly Settings config = NormalizeSettings(config);
    private readonly Action   saveConfig = saveConfig;

    protected override void OnStart(FeatureLifetime activation)
    {
        acrRedirectionDisabled = false;
        acrExecuting           = false;

        InstallActionHook(activation);
        RegisterIPC(activation);

        DalamudServices.PluginInterface.UiBuilder.Draw += DrawOverlay;
        activation.OnStopping(() => DalamudServices.PluginInterface.UiBuilder.Draw -= DrawOverlay);
    }

    protected override void OnStop()
    {
        windowOpen             = false;
        windowCollapsed        = false;
        windowFocusRequested   = false;
        acrRedirectionDisabled = false;
        acrExecuting           = false;
        selectedModifiers.Clear();
        collapsedConfiguredCards.Clear();
        configuredItems.Clear();
        unconfiguredItems.Clear();
        draggedSelectionKey = 0;
        draggedTargetIndex  = -1;
        ClearCatalog();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        if (OmniControls.SmallButton(Title, false))
        {
            OpenConfigWindow();
        }

        return false;
    }

    public override bool ResetSettings()
    {
        var defaults = new Settings();
        config.IgnoreErrors           = defaults.IgnoreErrors;
        config.RangeCheck             = defaults.RangeCheck;
        config.DefaultCursorMouseover = defaults.DefaultCursorMouseover;
        config.EnableMacroQueueing    = defaults.EnableMacroQueueing;
        config.CrosshairX             = defaults.CrosshairX;
        config.CrosshairY             = defaults.CrosshairY;
        config.DrawCrosshair          = defaults.DrawCrosshair;
        config.CrosshairSize          = defaults.CrosshairSize;
        config.CrosshairThickness     = defaults.CrosshairThickness;
        config.CrosshairInvalidColor  = defaults.CrosshairInvalidColor;
        config.CrosshairValidColor    = defaults.CrosshairValidColor;
        config.CrosshairCastColor     = defaults.CrosshairCastColor;
        config.Redirections.Clear();
        selectedModifiers.Clear();
        return true;
    }

    public override bool TryHandleCommand
    (
        string command,
        string arguments
    )
    {
        if (!string.Equals(command, "macroredirection", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(arguments))
        {
            return false;
        }

        OpenConfigWindow();
        return true;
    }

    private static Settings NormalizeSettings(Settings settings)
    {
        settings.Redirections ??= [];
        settings.CrosshairSize = Math.Clamp(settings.CrosshairSize <= 0f ? 15f : settings.CrosshairSize, 2f, 200f);
        settings.CrosshairThickness = Math.Clamp(settings.CrosshairThickness <= 0f ? 5f : settings.CrosshairThickness, 1f, 32f);

        if (settings.CrosshairX == 0 && settings.CrosshairY == 0)
        {
            var device = FFXIVDevice.Instance();
            if (device != null && device->Width > 0 && device->Height > 0)
            {
                settings.CrosshairX = (int)device->Width / 2;
                settings.CrosshairY = (int)device->Height / 2;
            }
            else
            {
                settings.CrosshairX = 960;
                settings.CrosshairY = 540;
            }
        }

        foreach (var entry in settings.Redirections)
        {
            entry.TargetPriority ??= [];
            entry.TargetPriority.RemoveAll(static target => !Enum.IsDefined(target));
            if (entry.TargetPriority.Count > MAX_REDIRECTS)
            {
                entry.TargetPriority.RemoveRange(MAX_REDIRECTS, entry.TargetPriority.Count - MAX_REDIRECTS);
            }
        }

        settings.Redirections.RemoveAll(static entry => entry is null || entry.ActionID == 0);
        return settings;
    }

    public sealed class Settings
    {
        public bool IgnoreErrors { get; set; } = true;

        public bool RangeCheck { get; set; } = true;

        public bool DefaultCursorMouseover { get; set; }

        public bool EnableMacroQueueing { get; set; } = true;

        public int CrosshairX { get; set; }

        public int CrosshairY { get; set; }

        public bool DrawCrosshair { get; set; }

        public float CrosshairSize { get; set; } = 15f;

        public float CrosshairThickness { get; set; } = 5f;

        public Vector4 CrosshairInvalidColor { get; set; } = ImGuiColors.DalamudRed;

        public Vector4 CrosshairValidColor { get; set; } = ImGuiColors.DalamudOrange;

        public Vector4 CrosshairCastColor { get; set; } = ImGuiColors.ParsedGreen;

        public Vector2 WindowSize { get; set; }

        public List<RedirectionEntry> Redirections { get; set; } = [];
    }

    public sealed class RedirectionEntry
    {
        public uint ActionID { get; set; }

        public List<RedirectionTarget> TargetPriority { get; set; } = [];

        public VirtualKey Modifier { get; set; } = VirtualKey.NO_KEY;

        public uint JobID { get; set; }

        public bool IsPVP { get; set; }
    }

    public enum RedirectionTarget
    {
        UIMouseover,
        FieldMouseover,
        Crosshair,
        MouseLocation,
        Target,
        FocusTarget,
        TargetOfTarget,
        Self,
        Party2,
        Party3,
        Party4,
        Party5,
        Party6,
        Party7,
        Party8
    }

    #region 常量

    private const int MAX_REDIRECTS = 12;
    private const uint DEFAULT_TARGET_ID = 0xE000_0000;
    private const uint ERROR_OUT_OF_RANGE = 562;
    private const uint ERROR_FACING = 565;
    private const uint ERROR_OUT_OF_LOS = 566;
    private const uint ACTION_STATUS_OK = 0;
    private const uint ACTION_STATUS_QUEUE_WINDOW = 0x244;
    private const string WINDOW_ID = "###OmniMacroRedirectionWindow";
    private const string TARGET_REORDER_PAYLOAD = "MacroRedirectionTargetReorder";
    private const float FIXED_ICON_SCALE = 1.35f;
    private const uint JOB_ICON_BASE = 62_000;
    private const uint ROLE_ACTIONS_ICON_ID = 62_147;

    #endregion
}
