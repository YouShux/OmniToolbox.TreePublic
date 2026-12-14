using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Timelines;
using Lumina.Text.ReadOnly;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmenTools.Interop.Game.Models;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.NativeUI;
using UIContentsFinder = FFXIVClientStructs.FFXIV.Client.Game.UI.ContentsFinder;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class ContentsFinderQuickSettings : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface,
        PreviewImageURL =
            "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Interface/ContentsFinderQuickSettings-1.png"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "ContentsFinderQuickSettingsTitle",
            ["Description"] = "ContentsFinderQuickSettingsDescription"
        });

    private static readonly CompSig ApplySettingsSig =
        new("4C 8B DC 55 57 41 56 49 8D 6B ?? 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 ?? 80 79");
    private delegate void                  ApplySettingsDelegate(byte* data, UIModule* module);
    private          ApplySettingsDelegate? applySettings;

    private AddonEventRegistry?   addonEvents;
    private FlexLayoutNode?       settingsBar;
    private ButtonNode[]?         settingButtons;
    private ImageNode[]?          settingIcons;
    private ReadOnlySeString[]?   settingTooltips;
    private nint                  attachedAddon;

    protected override void OnStart(FeatureLifetime activation)
    {
        applySettings = ApplySettingsSig.ScanText() != nint.Zero
            ? ApplySettingsSig.GetDelegate<ApplySettingsDelegate>()
            : null;
        if (applySettings is null)
            return;

        addonEvents = new(DalamudServices.AddonLifecycle);
        activation.OnStopping(addonEvents.Dispose);
        addonEvents.Register(AddonEvent.PostSetup,   CONTENTS_FINDER_ADDON_NAME, OnAddon);
        addonEvents.Register(AddonEvent.PostRefresh, CONTENTS_FINDER_ADDON_NAME, OnAddon);
        addonEvents.Register(AddonEvent.PostShow,    CONTENTS_FINDER_ADDON_NAME, OnAddon);
        addonEvents.Register(AddonEvent.PreFinalize, CONTENTS_FINDER_ADDON_NAME, OnAddon);

        var addon = GetContentsFinderAddon();
        if (addon != null)
            SetupFinder(addon);
    }

    protected override void OnStop()
    {
        addonEvents   = null;
        applySettings = null;
        CleanupFinder(GetContentsFinderAddon());
    }

    private void OnAddon
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        var addon = args.Addon.ToStruct();
        switch (type)
        {
            case AddonEvent.PreFinalize:
                CleanupFinder(addon);
                break;

            case AddonEvent.PostSetup:
                SetupFinder(addon);
                break;

            case AddonEvent.PostShow:
            case AddonEvent.PostRefresh:
                if (settingsBar is null || attachedAddon != (nint)addon)
                    SetupFinder(addon);
                else
                    RefreshSettings(addon);
                break;
        }
    }

    private void SetupFinder(AtkUnitBase* addon)
    {
        if (addon == null || !addon->IsFullyLoaded() || applySettings is null)
            return;

        if (settingsBar is not null && attachedAddon == (nint)addon)
        {
            RefreshSettings(addon);
            return;
        }

        if (settingsBar is not null)
        {
            // 旧窗口实例未经过 PreFinalize 即被替换时，直接放弃旧节点引用。
            settingsBar     = null;
            settingButtons  = null;
            settingIcons    = null;
            settingTooltips = null;
            attachedAddon   = nint.Zero;
        }

        var settingsContainer = addon->GetNodeById(SETTINGS_CONTAINER_NODE_ID);
        if (settingsContainer == null || addon->GetNodeById(SETTINGS_PARENT_NODE_ID) == null)
            return;

        var bar = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            Size        = new(settingsContainer->Width, settingsContainer->Height),
            Position    = new(settingsContainer->X - 5, settingsContainer->Y - 5),
            IsVisible   = true,
            ItemSpacing = 0
        };

        var buttons  = new ButtonNode[SETTINGS.Length];
        var icons    = new ImageNode[SETTINGS.Length];
        var tooltips = new ReadOnlySeString[SETTINGS.Length];

        for (var index = 0; index < SETTINGS.Length; index++)
        {
            var buttonIndex = index;
            var setting     = SETTINGS[index];
            var button = new ButtonNode
            {
                ButtonStyle    = ButtonStyle.IconFrame,
                ShowBackground = false,
                Size           = new(32),
                IsVisible      = true
            };
            button.OnClick = () =>
            {
                ToggleSetting(setting);
                if (setting == LOOT_RULE_SETTING_INDEX && settingTooltips is not null)
                {
                    button.HideTooltip();
                    button.ShowAnchoredTextTooltip(settingTooltips[buttonIndex]);
                }
            };

            var icon = CreateButtonIcon(button, 24);
            bar.AddNode(button);
            buttons[index] = button;
            icons[index]   = icon;
        }

        bar.AttachNode(settingsContainer, NodePosition.AfterTarget);
        settingsContainer->ToggleVisibility(false);
        NativeNodeDetach.UpdateNodeLists(addon);

        settingsBar     = bar;
        settingButtons  = buttons;
        settingIcons    = icons;
        settingTooltips = tooltips;
        attachedAddon   = (nint)addon;

        RefreshSettings(addon);
    }

    private void RefreshSettings(AtkUnitBase* addon)
    {
        if (addon == null ||
            settingsBar is null ||
            settingButtons is null ||
            settingIcons is null ||
            settingTooltips is null ||
            attachedAddon != (nint)addon)
        {
            return;
        }

        var settingsContainer = addon->GetNodeById(SETTINGS_CONTAINER_NODE_ID);
        if (settingsContainer != null)
            settingsContainer->ToggleVisibility(false);

        Span<byte> settings = stackalloc byte[12];
        settings.Clear();
        if (!TryLoadSettings(settings))
            return;

        for (var index = 0; index < SETTINGS.Length; index++)
        {
            var setting = SETTINGS[index];
            var tooltip = SETTING_TOOLTIPS[index];
            var button  = settingButtons[index];
            var icon    = settingIcons[index];

            icon.IconID = setting == LOOT_RULE_SETTING_INDEX
                ? settings[LOOT_RULE_SETTING_INDEX] == 2 ? LOOT_MASTER_ICON_ID : LOOT_NORMAL_ICON_ID
                : SETTING_ICONS[index];

            if (setting == LOOT_RULE_SETTING_INDEX)
                tooltip += settings[LOOT_RULE_SETTING_INDEX];

            var tooltipText = LuminaWrapper.GetAddonTextSeString(tooltip);
            settingTooltips[index] = tooltipText;
            button.SetTextTooltip(tooltipText);
            icon.Alpha = settings[setting] == 0 ? 0.5f : 1f;
        }
    }

    private void CleanupFinder(AtkUnitBase* addon)
    {
        if (settingsBar is not null)
        {
            NativeNodeDetach.DetachAndDestroy(settingsBar);
            settingsBar = null;
        }

        settingButtons  = null;
        settingIcons    = null;
        settingTooltips = null;
        attachedAddon   = nint.Zero;

        if (addon != null && addon->IsFullyLoaded())
        {
            var settingsContainer = addon->GetNodeById(SETTINGS_CONTAINER_NODE_ID);
            if (settingsContainer != null)
                settingsContainer->ToggleVisibility(true);

            NativeNodeDetach.UpdateNodeLists(addon);
        }
    }

    private void ToggleSetting(int setting)
    {
        if (applySettings is null)
            return;

        var uiModule = UIModule.Instance();
        if (uiModule == null)
            return;

        Span<byte> settings = stackalloc byte[27];
        settings.Clear();
        if (!TryLoadSettings(settings))
            return;

        settings[..12].CopyTo(settings[12..]);
        settings[setting] = setting == LOOT_RULE_SETTING_INDEX
            ? (byte)((settings[setting] + 1) % 3)
            : (byte)(1 - settings[setting]);
        settings[26] = 1;

        fixed (byte* data = settings)
            applySettings(data, uiModule);

        var addon = GetContentsFinderAddon();
        if (addon != null)
            RefreshSettings(addon);
    }

    private static bool TryLoadSettings(Span<byte> settings)
    {
        var state = UIContentsFinder.Instance();
        if (state == null)
            return false;

        // 国际服 ApplySettings 会一并回写前 4 个匹配语言位，必须保留当前配置避免清空。
        if (GameState.IsGL)
        {
            for (var index = 0; index < LANGUAGE_CONFIGS.Length; index++)
                settings[index] = (byte)DalamudServices.GameConfig.UiConfig.GetUInt(LANGUAGE_CONFIGS[index]);
        }

        settings[4]  = (byte)state->LootRules;
        settings[5]  = (byte)DalamudServices.GameConfig.UiConfig.GetUInt("ContentsFinderSupplyEnable");
        settings[6]  = Convert.ToByte(state->IsUnrestrictedParty);
        settings[7]  = Convert.ToByte(state->IsLevelSync);
        settings[8]  = Convert.ToByte(state->IsMinimalIL);
        settings[9]  = Convert.ToByte(state->IsSilenceEcho);
        settings[10] = Convert.ToByte(state->IsExplorerMode);
        settings[11] = Convert.ToByte(state->IsLimitedLevelingRoulette);
        return true;
    }

    private static ImageNode CreateButtonIcon
    (
        ButtonNode parent,
        float      size
    )
    {
        parent.BackgroundNode.IsVisible = false;
        parent.ImageNode.IsVisible      = false;

        var position = (parent.Size - new Vector2(size)) / 2;
        var icon = new ImageNode
        {
            Size       = new(size),
            Position   = position,
            FitTexture = true
        };

        icon.AddTimeline(
            new TimelineBuilder()
                .AddFrameSetWithFrame(1, 10, 1, position, addColor: Vector3.Zero)
                .BeginFrameSet(11, 17)
                .AddFrame(11, position, addColor: Vector3.Zero)
                .AddFrame(13, position, addColor: new Vector3(16))
                .EndFrameSet()
                .AddFrameSetWithFrame(18, 26, 18, position + new Vector2(0, 1), addColor: new Vector3(16))
                .AddFrameSetWithFrame(27, 36, 27, position, addColor: Vector3.Zero)
                .AddFrameSetWithFrame(37, 46, 37, position, addColor: new Vector3(16))
                .BeginFrameSet(47, 53)
                .AddFrame(47, position, addColor: new Vector3(16))
                .AddFrame(53, position, addColor: Vector3.Zero)
                .EndFrameSet()
                .Build());

        icon.AttachNode(parent);
        return icon;
    }

    private static AtkUnitBase* GetContentsFinderAddon()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        return unitManager == null ? null : unitManager->GetAddonByName(CONTENTS_FINDER_ADDON_NAME);
    }

    #region 常量

    private const string CONTENTS_FINDER_ADDON_NAME = "ContentsFinder";
    private const uint   SETTINGS_PARENT_NODE_ID    = 4;
    private const uint   SETTINGS_CONTAINER_NODE_ID = 6;
    private const int    LOOT_RULE_SETTING_INDEX    = 4;
    private const uint   LOOT_NORMAL_ICON_ID        = 60645;
    private const uint   LOOT_MASTER_ICON_ID        = 60646;

    private static readonly int[]  SETTINGS         = [5, 6, 7, 8, 9, 10, 11, 4];
    private static readonly uint[] SETTING_ICONS    = [60644, 60641, 60649, 60642, 60647, 60648, 60640, 60645];
    private static readonly uint[] SETTING_TOOLTIPS = [2519, 10008, 12696, 10010, 12691, 13038, 13030, 10022];

    private static readonly string[] LANGUAGE_CONFIGS =
    [
        "ContentsFinderUseLangTypeJA",
        "ContentsFinderUseLangTypeEN",
        "ContentsFinderUseLangTypeDE",
        "ContentsFinderUseLangTypeFR"
    ];

    #endregion
}
