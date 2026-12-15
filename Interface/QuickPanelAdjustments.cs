using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Interop.Game.Helpers;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.NativeUI;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class QuickPanelAdjustments(QuickPanelAdjustments.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface,
        PreviewImageURL =
            "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Interface/QuickPanelAdjustments-1.png"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "QuickPanelAdjustmentsTitle",
            ["Description"] = "QuickPanelAdjustmentsDescription",
            ["Feature.QuickPanelAdjustments.HideHighlighting"] = "Feature.QuickPanelAdjustments.HideHighlighting",
            ["Feature.QuickPanelAdjustments.HideFocusBorder"] = "Feature.QuickPanelAdjustments.HideFocusBorder",
            ["Feature.QuickPanelAdjustments.HidePanelBackground"] = "Feature.QuickPanelAdjustments.HidePanelBackground",
            ["Feature.QuickPanelAdjustments.HideEmptySlots"] = "Feature.QuickPanelAdjustments.HideEmptySlots",
            ["Feature.QuickPanelAdjustments.MoveButtons"] = "Feature.QuickPanelAdjustments.MoveButtons",
            ["Feature.QuickPanelAdjustments.AutoCloseInCombat"] = "Feature.QuickPanelAdjustments.AutoCloseInCombat",
            ["Feature.QuickPanelAdjustments.BackgroundClickThrough"] = "Feature.QuickPanelAdjustments.BackgroundClickThrough",
            ["Feature.QuickPanelAdjustments.BackgroundClickThrough.Help"] = "Feature.QuickPanelAdjustments.BackgroundClickThrough.Help"
        });

    private AddonController? panelController;
    private PanelSnapshot?   snapshot;
    private nint             snapshotAddonAddress;

    protected override void OnStart(FeatureLifetime activation)
    {
        ResetSnapshot();
        panelController = new AddonController
        {
            AddonName             = QUICK_PANEL_ADDON,
            OnPostSetup           = OnQuickPanelSync,
            OnPostRefresh         = OnQuickPanelSync,
            OnPostRequestedUpdate = OnQuickPanelSync,
            OnPreDraw             = OnQuickPanelSync,
            OnFinalize            = OnQuickPanelFinalize
        };

        activation.OnStopping(() =>
        {
            DalamudServices.Condition.ConditionChange -= OnConditionChanged;
            panelController?.Disable();
        });
        activation.Add(() =>
        {
            panelController?.Dispose();
            panelController = null;
            ResetSnapshot();
        });

        DalamudServices.Condition.ConditionChange += OnConditionChanged;
        panelController.Enable();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = false;
        var hideHighlightLabel = OmniLoc.Get(this, "Feature.QuickPanelAdjustments.HideHighlighting");
        var hideFocusLabel = OmniLoc.Get(this, "Feature.QuickPanelAdjustments.HideFocusBorder");
        var hideBgLabel = OmniLoc.Get(this, "Feature.QuickPanelAdjustments.HidePanelBackground");
        var hideEmptyLabel = OmniLoc.Get(this, "Feature.QuickPanelAdjustments.HideEmptySlots");
        var moveButtonsLabel = OmniLoc.Get(this, "Feature.QuickPanelAdjustments.MoveButtons");
        var combatCloseLabel = OmniLoc.Get(this, "Feature.QuickPanelAdjustments.AutoCloseInCombat");
        var clickThroughLabel = OmniLoc.Get(this, "Feature.QuickPanelAdjustments.BackgroundClickThrough");

        using var table = OmniControls.SettingsTable(
            "##quickPanelAdjustmentsSettings",
            [
                OmniControls.MeasureCheckbox(hideHighlightLabel),
                OmniControls.MeasureCheckbox(hideFocusLabel),
                OmniControls.MeasureCheckbox(hideBgLabel),
                OmniControls.MeasureCheckbox(hideEmptyLabel),
                OmniControls.MeasureCheckbox(moveButtonsLabel),
                OmniControls.MeasureCheckbox(combatCloseLabel),
                OmniControls.MeasureGroup(
                    [OmniControls.MeasureCheckbox(clickThroughLabel), OmniControls.HelpIconSize()])
            ],
            ["##qpCol1", "##qpCol2", "##qpCol3", "##qpCol4"],
            columnsPerRow: 4,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
        if (!table)
            return false;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{hideHighlightLabel}##qpHideHighlight", ref config.HideHighlighting);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{hideFocusLabel}##qpHideFocusBorder", ref config.HideFocusBorder);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{hideBgLabel}##qpHideBg", ref config.HidePanelBackground);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{hideEmptyLabel}##qpHideEmpty", ref config.HideEmptySlots);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{moveButtonsLabel}##qpMoveBtns", ref config.MoveButtons);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{combatCloseLabel}##qpCombatClose", ref config.AutoCloseInCombat);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{clickThroughLabel}##qpClickThrough", ref config.BackgroundClickThrough);
        OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.QuickPanelAdjustments.BackgroundClickThrough.Help"), referenceText: clickThroughLabel);

        if (changed && IsEnabled)
            RefreshOpenQuickPanel();

        return changed;
    }

    public override bool ResetSettings()
    {
        var defaults = new Settings();
        if (config.HideHighlighting == defaults.HideHighlighting &&
            config.HideFocusBorder == defaults.HideFocusBorder &&
            config.HidePanelBackground == defaults.HidePanelBackground &&
            config.HideEmptySlots == defaults.HideEmptySlots &&
            config.MoveButtons == defaults.MoveButtons &&
            config.AutoCloseInCombat == defaults.AutoCloseInCombat &&
            config.BackgroundClickThrough == defaults.BackgroundClickThrough)
            return false;

        config.HideHighlighting       = defaults.HideHighlighting;
        config.HideFocusBorder        = defaults.HideFocusBorder;
        config.HidePanelBackground    = defaults.HidePanelBackground;
        config.HideEmptySlots         = defaults.HideEmptySlots;
        config.MoveButtons            = defaults.MoveButtons;
        config.AutoCloseInCombat      = defaults.AutoCloseInCombat;
        config.BackgroundClickThrough = defaults.BackgroundClickThrough;
        if (IsEnabled)
            RefreshOpenQuickPanel();
        return true;
    }

    private void OnConditionChanged
    (
        ConditionFlag flag,
        bool          value
    )
    {
        if (flag != ConditionFlag.InCombat || !value || !config.AutoCloseInCombat)
            return;

        if (AddonHelper.TryGetByName(QUICK_PANEL_ADDON, out AtkUnitBase* addon) && addon->IsVisible)
            addon->Close(true);
    }

    private void OnQuickPanelSync(AtkUnitBase* addon) => ApplyAdjustments(addon);

    private void OnQuickPanelFinalize(AtkUnitBase* addon)
    {
        RestoreAdjustments(addon);
        ResetSnapshot();
    }

    private void RefreshOpenQuickPanel()
    {
        if (AddonHelper.TryGetByName(QUICK_PANEL_ADDON, out AtkUnitBase* addon) && addon->IsReady)
            ApplyAdjustments(addon);
    }

    private void ApplyAdjustments(AtkUnitBase* addon)
    {
        if (addon == null || addon->RootNode == null)
            return;

        var windowComponent = GetWindowComponent(addon);
        if (windowComponent == null)
            return;

        EnsureSnapshot(addon, windowComponent);
        if (snapshot is not { } original)
            return;

        var highlightNode = windowComponent->GetNodeById(WINDOW_HIGHLIGHT_NODE_ID);
        if (highlightNode != null)
            highlightNode->ToggleVisibility(!config.HideHighlighting && original.HighlightVisible);

        var focusBorderNode = windowComponent->GetNodeById(WINDOW_FOCUS_BORDER_NODE_ID);
        if (focusBorderNode != null)
            focusBorderNode->ToggleVisibility(IsAddonFocused(addon) && !config.HideFocusBorder);

        var backgroundNode = windowComponent->GetNodeById(WINDOW_BACKGROUND_NODE_ID);
        if (backgroundNode != null)
            backgroundNode->ToggleVisibility(!config.HidePanelBackground && original.BackgroundVisible);

        var panelBackgroundNode = addon->GetNodeById(PANEL_BACKGROUND_NODE_ID);
        if (panelBackgroundNode != null)
            panelBackgroundNode->ToggleVisibility(!config.HidePanelBackground && original.PanelBackgroundVisible);

        // Flags1A3 bit 6 (0x40) 允许包围盒内未命中子碰撞节点时继续穿透至下层 UI；
        // 同步剥离 WindowCollisionNode / TitleBarCollisionNode 碰撞标志，保留 Visible 与全部槽位/按钮交互不变。
        var passThrough = config.BackgroundClickThrough;
        var targetFlags1A3 = passThrough
            ? (byte)(original.Flags1A3 | WINDOW_CLICK_THROUGH_FLAG)
            : original.Flags1A3;
        if (addon->Flags1A3 != targetFlags1A3)
            addon->Flags1A3 = targetFlags1A3;

        var collisionChanged = false;
        var windowCollision = GetWindowCollisionNode(addon, windowComponent);
        if (windowCollision != null && original.WindowCollisionCaptured)
            collisionChanged |= ApplyCollisionPassThrough(windowCollision, original.WindowCollisionFlags, passThrough);

        var titleBarCollision = GetTitleBarCollisionNode(addon, windowComponent);
        if (titleBarCollision != null && original.TitleBarCollisionCaptured)
            collisionChanged |= ApplyCollisionPassThrough(titleBarCollision, original.TitleBarCollisionFlags, passThrough);

        if (collisionChanged)
            addon->UpdateCollisionNodeList(false);

        for (var i = 0; i < SLOT_COUNT; i++)
        {
            var component = addon->GetComponentByNodeId(FIRST_SLOT_NODE_ID + (uint)i);
            if (component == null)
                continue;

            var iconNode = component->GetNodeById(SLOT_ICON_NODE_ID);
            var frameNode = component->GetNodeById(SLOT_FRAME_NODE_ID);
            if (iconNode == null || frameNode == null)
                continue;

            frameNode->ToggleVisibility(!config.HideEmptySlots && !iconNode->IsVisible());
        }

        var closeButtonNode = windowComponent->GetNodeById(WINDOW_CLOSE_BUTTON_NODE_ID);
        var settingsButtonNode = addon->GetNodeById(SETTINGS_BUTTON_NODE_ID);
        if (closeButtonNode != null && settingsButtonNode != null)
        {
            var closePos = config.MoveButtons ? MovedCloseButtonPosition : original.CloseButtonPosition;
            var settingsPos = config.MoveButtons ? MovedSettingsButtonPosition : original.SettingsButtonPosition;
            closeButtonNode->SetPositionFloat(closePos.X, closePos.Y);
            settingsButtonNode->SetPositionFloat(settingsPos.X, settingsPos.Y);
        }
    }

    private void RestoreAdjustments(AtkUnitBase* addon)
    {
        if (addon == null || snapshot is not { } original || snapshotAddonAddress != (nint)addon)
            return;

        if (addon->Flags1A3 != original.Flags1A3)
            addon->Flags1A3 = original.Flags1A3;

        var collisionChanged = false;
        var windowComponent = GetWindowComponent(addon);
        if (windowComponent != null)
        {
            var highlightNode = windowComponent->GetNodeById(WINDOW_HIGHLIGHT_NODE_ID);
            if (highlightNode != null)
                highlightNode->ToggleVisibility(original.HighlightVisible);

            var focusBorderNode = windowComponent->GetNodeById(WINDOW_FOCUS_BORDER_NODE_ID);
            if (focusBorderNode != null)
                focusBorderNode->ToggleVisibility(IsAddonFocused(addon));

            var backgroundNode = windowComponent->GetNodeById(WINDOW_BACKGROUND_NODE_ID);
            if (backgroundNode != null)
                backgroundNode->ToggleVisibility(original.BackgroundVisible);

            var closeButtonNode = windowComponent->GetNodeById(WINDOW_CLOSE_BUTTON_NODE_ID);
            if (closeButtonNode != null)
                closeButtonNode->SetPositionFloat(original.CloseButtonPosition.X, original.CloseButtonPosition.Y);

            var windowCollision = GetWindowCollisionNode(addon, windowComponent);
            if (windowCollision != null && original.WindowCollisionCaptured)
                collisionChanged |= ApplyCollisionPassThrough(windowCollision, original.WindowCollisionFlags, false);

            var titleBarCollision = GetTitleBarCollisionNode(addon, windowComponent);
            if (titleBarCollision != null && original.TitleBarCollisionCaptured)
                collisionChanged |= ApplyCollisionPassThrough(titleBarCollision, original.TitleBarCollisionFlags, false);
        }

        if (collisionChanged)
            addon->UpdateCollisionNodeList(false);

        var panelBackgroundNode = addon->GetNodeById(PANEL_BACKGROUND_NODE_ID);
        if (panelBackgroundNode != null)
            panelBackgroundNode->ToggleVisibility(original.PanelBackgroundVisible);

        var settingsButtonNode = addon->GetNodeById(SETTINGS_BUTTON_NODE_ID);
        if (settingsButtonNode != null)
            settingsButtonNode->SetPositionFloat(original.SettingsButtonPosition.X, original.SettingsButtonPosition.Y);

        for (var i = 0; i < SLOT_COUNT; i++)
        {
            var component = addon->GetComponentByNodeId(FIRST_SLOT_NODE_ID + (uint)i);
            if (component == null)
                continue;

            var iconNode = component->GetNodeById(SLOT_ICON_NODE_ID);
            var frameNode = component->GetNodeById(SLOT_FRAME_NODE_ID);
            if (iconNode != null && frameNode != null)
                frameNode->ToggleVisibility(!iconNode->IsVisible());
        }
    }

    private void EnsureSnapshot
    (
        AtkUnitBase*        addon,
        AtkComponentWindow* windowComponent
    )
    {
        var address = (nint)addon;
        if (snapshot is not null && snapshotAddonAddress == address)
            return;

        var highlightNode = windowComponent->GetNodeById(WINDOW_HIGHLIGHT_NODE_ID);
        var backgroundNode = windowComponent->GetNodeById(WINDOW_BACKGROUND_NODE_ID);
        var panelBackgroundNode = addon->GetNodeById(PANEL_BACKGROUND_NODE_ID);
        var closeButtonNode = windowComponent->GetNodeById(WINDOW_CLOSE_BUTTON_NODE_ID);
        var settingsButtonNode = addon->GetNodeById(SETTINGS_BUTTON_NODE_ID);
        var windowCollision = GetWindowCollisionNode(addon, windowComponent);
        var titleBarCollision = GetTitleBarCollisionNode(addon, windowComponent);

        snapshotAddonAddress = address;
        snapshot = new PanelSnapshot(
            addon->Flags1A3,
            highlightNode == null || highlightNode->IsVisible(),
            backgroundNode == null || backgroundNode->IsVisible(),
            panelBackgroundNode == null || panelBackgroundNode->IsVisible(),
            closeButtonNode != null ? new Vector2(closeButtonNode->X, closeButtonNode->Y) : DefaultCloseButtonPosition,
            settingsButtonNode != null ? new Vector2(settingsButtonNode->X, settingsButtonNode->Y) : DefaultSettingsButtonPosition,
            windowCollision != null ? windowCollision->NodeFlags : default,
            windowCollision != null,
            titleBarCollision != null ? titleBarCollision->NodeFlags : default,
            titleBarCollision != null);
    }

    private void ResetSnapshot()
    {
        snapshot             = null;
        snapshotAddonAddress = nint.Zero;
    }

    private static bool ApplyCollisionPassThrough
    (
        AtkResNode* node,
        NodeFlags   originalFlags,
        bool        passThrough
    )
    {
        var desiredFlags = passThrough ? originalFlags & ~COLLISION_INTERACTIVE_FLAGS : originalFlags;
        if (node->NodeFlags == desiredFlags)
            return false;

        node->NodeFlags = desiredFlags;
        return true;
    }

    private static AtkResNode* GetWindowCollisionNode
    (
        AtkUnitBase*        addon,
        AtkComponentWindow* windowComponent
    )
    {
        if (windowComponent->WindowCollisionNode != null)
            return &windowComponent->WindowCollisionNode->AtkResNode;
        if (addon->WindowCollisionNode != null)
            return &addon->WindowCollisionNode->AtkResNode;
        return windowComponent->GetNodeById(WINDOW_COLLISION_NODE_ID);
    }

    private static AtkResNode* GetTitleBarCollisionNode
    (
        AtkUnitBase*        addon,
        AtkComponentWindow* windowComponent
    )
    {
        if (windowComponent->TitleBarCollisionNode != null)
            return &windowComponent->TitleBarCollisionNode->AtkResNode;
        if (addon->WindowHeaderCollisionNode != null)
            return &addon->WindowHeaderCollisionNode->AtkResNode;
        return windowComponent->GetNodeById(WINDOW_TITLEBAR_COLLISION_NODE_ID);
    }

    private static AtkComponentWindow* GetWindowComponent(AtkUnitBase* addon)
    {
        var component = addon->GetComponentByNodeId(WINDOW_COMPONENT_NODE_ID);
        return component != null && component->GetComponentType() == ComponentType.Window
            ? (AtkComponentWindow*)component
            : null;
    }

    private static bool IsAddonFocused(AtkUnitBase* addon)
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
            return false;

        foreach (var entry in manager->FocusedUnitsList.Entries)
        {
            if (entry.Value == addon)
                return true;
        }

        return false;
    }

    public sealed class Settings
    {
        public bool HideHighlighting = true;

        public bool HideFocusBorder = true;

        public bool HidePanelBackground = true;

        public bool HideEmptySlots;

        public bool MoveButtons = true;

        public bool AutoCloseInCombat;

        public bool BackgroundClickThrough;
    }

    private readonly record struct PanelSnapshot
    (
        byte      Flags1A3,
        bool      HighlightVisible,
        bool      BackgroundVisible,
        bool      PanelBackgroundVisible,
        Vector2   CloseButtonPosition,
        Vector2   SettingsButtonPosition,
        NodeFlags WindowCollisionFlags,
        bool      WindowCollisionCaptured,
        NodeFlags TitleBarCollisionFlags,
        bool      TitleBarCollisionCaptured
    );

    #region 常量

    private const string    QUICK_PANEL_ADDON                 = "QuickPanel";
    private const byte      WINDOW_CLICK_THROUGH_FLAG         = 0x40;
    private const uint      SETTINGS_BUTTON_NODE_ID           = 2;
    private const uint      FIRST_SLOT_NODE_ID                = 19;
    private const int       SLOT_COUNT                        = 25;
    private const uint      PANEL_BACKGROUND_NODE_ID          = 44;
    private const uint      WINDOW_COMPONENT_NODE_ID          = 45;
    private const uint      WINDOW_CLOSE_BUTTON_NODE_ID       = 6;
    private const uint      WINDOW_FOCUS_BORDER_NODE_ID       = 8;
    private const uint      WINDOW_BACKGROUND_NODE_ID         = 9;
    private const uint      WINDOW_HIGHLIGHT_NODE_ID          = 10;
    private const uint      WINDOW_TITLEBAR_COLLISION_NODE_ID = 11;
    private const uint      WINDOW_COLLISION_NODE_ID          = 12;
    private const uint      SLOT_ICON_NODE_ID                 = 2;
    private const uint      SLOT_FRAME_NODE_ID                = 3;
    private const NodeFlags COLLISION_INTERACTIVE_FLAGS       =
        NodeFlags.HasCollision | NodeFlags.RespondToMouse | NodeFlags.EmitsEvents;

    private static readonly Vector2 DefaultCloseButtonPosition    = new(258f, 10f);
    private static readonly Vector2 DefaultSettingsButtonPosition = new(232f, 6f);
    private static readonly Vector2 MovedCloseButtonPosition      = new(234f, 37f);
    private static readonly Vector2 MovedSettingsButtonPosition   = new(206f, 32f);

    #endregion
}
