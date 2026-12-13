using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Services.Controllers;
using KamiToolKit.UI;
using KamiToolKit.UI.Nodes.Components;
using KamiToolKit.UI.Nodes.Simplified;
using Lumina.Text;
using Lumina.Text.ReadOnly;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.OmenService;
using TreeToolKit;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class CrossWorldPartySwitch
{
    private AddonController? addonController;
    private TextButtonNode?  switchButton;
    private nint             attachedAddonAddress;
    private nint             layoutAddonAddress;
    private bool             hasLayoutSnapshot;
    private bool             layoutApplied;
    private int              buttonTheme          = -1;
    private long             displayedLocRevision = -1;
    private RowLayoutSnapshot layoutSnapshot;

    private void InitializeNativeUI(FeatureLifetime activation)
    {
        addonController = new()
        {
            AddonName             = PARTY_MEMBER_LIST_ADDON_NAME,
            OnPostSetup           = OnPartyMemberListSync,
            OnPostRefresh         = OnPartyMemberListSync,
            OnPostRequestedUpdate = OnPartyMemberListSync,
            OnPostUpdate          = OnPartyMemberListSync,
            OnFinalize            = OnPartyMemberListFinalize
        };
        activation.Add(() =>
        {
            addonController?.Dispose();
            addonController = null;
        });
        activation.OnStopping(() => addonController?.Disable());
        addonController.Enable();
    }

    private void OnPartyMemberListSync(AtkUnitBase* addon)
    {
        if (addon == null || !addon->IsFullyLoaded() || addon->RootNode == null)
            return;

        if (attachedAddonAddress != nint.Zero && attachedAddonAddress != (nint)addon)
        {
            // 旧窗口实例若未走常规 PreFinalize 即被替换，直接放弃旧指针引用，避免解引用已释放内存。
            switchButton         = null;
            attachedAddonAddress = nint.Zero;
            layoutAddonAddress   = nint.Zero;
            hasLayoutSnapshot    = false;
            layoutApplied        = false;
            buttonTheme          = -1;
            displayedLocRevision = -1;
        }

        if (IsNativeOverlayHidden() || !addon->IsVisible)
        {
            HideSwitchButton();
            return;
        }

        var container = addon->GetNodeById(BUTTON_CONTAINER_NODE_ID);
        var sortButton = addon->GetComponentButtonById(SORT_BUTTON_NODE_ID);
        var leaveButton = addon->GetComponentButtonById(LEAVE_BUTTON_NODE_ID);
        var disbandButton = addon->GetComponentButtonById(DISBAND_BUTTON_NODE_ID);
        var worldPartyButton = addon->GetComponentButtonById(WORLD_PARTY_BUTTON_NODE_ID);
        var settingsButton = addon->GetComponentButtonById(SETTINGS_BUTTON_NODE_ID);
        var chatSettingsButton = addon->GetComponentButtonById(CHAT_SETTINGS_BUTTON_NODE_ID);

        var isNormalFieldRow =
            container != null && container->IsVisible() &&
            IsButtonReady(sortButton) &&
            IsButtonReady(leaveButton) &&
            IsButtonReady(disbandButton) &&
            IsButtonReady(worldPartyButton) &&
            ((AtkResNode*)worldPartyButton->OwnerNode)->IsVisible() &&
            settingsButton != null && settingsButton->OwnerNode != null &&
            chatSettingsButton != null && chatSettingsButton->OwnerNode != null;

        if (!isNormalFieldRow)
        {
            HideSwitchButton();
            RestoreNativeRowLayout(addon);
            return;
        }

        EnsureLayoutSnapshot(addon, container, sortButton, leaveButton, disbandButton, worldPartyButton, settingsButton, chatSettingsButton);
        ApplyCompactRowLayout(addon, container, sortButton, leaveButton, disbandButton, worldPartyButton, settingsButton, chatSettingsButton);

        if (!TryGetPositionInRoot(addon, container, out var containerPos, out var containerScale))
        {
            HideSwitchButton();
            return;
        }

        EnsureSwitchButton(addon, worldPartyButton);
        if (switchButton is null)
            return;

        SyncSwitchButtonTheme();
        SyncSwitchButtonText();

        var targetSize = new Vector2(WIDE_BUTTON_WIDTH, ((AtkResNode*)worldPartyButton->OwnerNode)->Height);
        if (switchButton.Size != targetSize)
            switchButton.Size = targetSize;
        if (switchButton.Scale != containerScale)
            switchButton.Scale = containerScale;

        var targetPosition = new Vector2(
            containerPos.X + CROSS_WORLD_BUTTON_X * containerScale.X,
            containerPos.Y + ((AtkResNode*)worldPartyButton->OwnerNode)->Y * containerScale.Y);
        if (Vector2.DistanceSquared(switchButton.Position, targetPosition) > POSITION_EPSILON_SQUARED)
            switchButton.Position = targetPosition;

        switchButton.IsVisible = true;
        switchButton.IsEnabled = CanConvertToCrossWorldParty();
    }

    private void OnPartyMemberListFinalize(AtkUnitBase* addon)
    {
        if (switchButton is not null)
        {
            switchButton.HideTooltip();
            NativeNodeDetach.DetachAndDestroyComponent(switchButton);
            switchButton = null;
        }

        RestoreNativeRowLayout(addon);

        if (addon != null && addon->IsFullyLoaded() && addon->RootNode != null)
            NativeNodeDetach.UpdateNodeLists(addon);

        attachedAddonAddress = nint.Zero;
        layoutAddonAddress   = nint.Zero;
        hasLayoutSnapshot    = false;
        layoutApplied        = false;
        buttonTheme          = -1;
        displayedLocRevision = -1;
    }

    private void EnsureSwitchButton
    (
        AtkUnitBase*        addon,
        AtkComponentButton* referenceButton
    )
    {
        if (switchButton is not null)
            return;

        switchButton = new()
        {
            Size      = new(WIDE_BUTTON_WIDTH, ((AtkResNode*)referenceButton->OwnerNode)->Height),
            IsVisible = false,
            IsEnabled = false,
            OnClick   = StartConversion
        };

        var referenceTextNode = GetButtonTextNode(referenceButton);
        if (referenceTextNode != null && referenceTextNode->FontSize > 0)
            switchButton.LabelNode.FontSize = referenceTextNode->FontSize;

        // 挂在 Addon 根节点而非受时间轴 TL 80 驱动的容器节点 27 内，避免原生动画遍历子节点冲突。
        switchButton.AttachNode(addon);
        NativeNodeDetach.UpdateNodeLists(addon);

        attachedAddonAddress = (nint)addon;
        buttonTheme          = -1;
        displayedLocRevision = -1;
    }

    private void SyncSwitchButtonTheme()
    {
        if (switchButton is null || !DalamudServices.ClientState.IsLoggedIn)
            return;

        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkUIColorHolder == null)
            return;

        var theme = (int)stage->AtkUIColorHolder->ActiveColorThemeType;
        if (buttonTheme == theme)
            return;

        ((SimpleNineGridNode)switchButton.BackgroundNode).TexturePath = "ui/uld/ButtonA.tex";
        switchButton.LabelNode.TextColor                              = ColorHelper.GetColor(50);
        switchButton.LabelNode.TextOutlineColor                       = ColorHelper.GetColor(7);
        switchButton.LabelNode.TextFlags                              = theme == 0
            ? switchButton.LabelNode.TextFlags | TextFlags.Emboss
            : switchButton.LabelNode.TextFlags & ~TextFlags.Emboss;
        buttonTheme = theme;
    }

    private void SyncSwitchButtonText()
    {
        if (switchButton is null)
            return;

        var revision = OmniLoc.Revision;
        if (displayedLocRevision == revision)
            return;

        switchButton.String = OmniLoc.Get(this, "Feature.CrossWorldPartySwitch.Button");
        switchButton.SetTextTooltip(BuildMultilineSeString(OmniLoc.Get(this, "Feature.CrossWorldPartySwitch.ButtonTooltip")));
        displayedLocRevision = revision;
    }

    private void HideSwitchButton()
    {
        if (switchButton is null)
            return;

        switchButton.HideTooltip();
        switchButton.IsVisible = false;
    }

    private void EnsureLayoutSnapshot
    (
        AtkUnitBase*        addon,
        AtkResNode*         container,
        AtkComponentButton* sortButton,
        AtkComponentButton* leaveButton,
        AtkComponentButton* disbandButton,
        AtkComponentButton* worldPartyButton,
        AtkComponentButton* settingsButton,
        AtkComponentButton* chatSettingsButton
    )
    {
        if (hasLayoutSnapshot && layoutAddonAddress == (nint)addon)
            return;

        layoutSnapshot = new(
            container->Width,
            CaptureButtonLayout(sortButton),
            CaptureButtonLayout(leaveButton),
            CaptureButtonLayout(disbandButton),
            CaptureButtonLayout(worldPartyButton),
            ((AtkResNode*)settingsButton->OwnerNode)->X,
            ((AtkResNode*)settingsButton->OwnerNode)->Y,
            ((AtkResNode*)chatSettingsButton->OwnerNode)->X,
            ((AtkResNode*)chatSettingsButton->OwnerNode)->Y);
        layoutAddonAddress = (nint)addon;
        hasLayoutSnapshot  = true;
    }

    private void ApplyCompactRowLayout
    (
        AtkUnitBase*        addon,
        AtkResNode*         container,
        AtkComponentButton* sortButton,
        AtkComponentButton* leaveButton,
        AtkComponentButton* disbandButton,
        AtkComponentButton* worldPartyButton,
        AtkComponentButton* settingsButton,
        AtkComponentButton* chatSettingsButton
    )
    {
        if (!hasLayoutSnapshot || layoutAddonAddress != (nint)addon)
            return;

        var changed = false;
        if (container->Width != COMPACT_CONTAINER_WIDTH)
        {
            container->SetWidth(COMPACT_CONTAINER_WIDTH);
            changed = true;
        }

        changed |= ApplyButtonLayout(sortButton, layoutSnapshot.Sort, SORT_BUTTON_X, SHORT_BUTTON_WIDTH);
        changed |= ApplyButtonLayout(leaveButton, layoutSnapshot.Leave, LEAVE_BUTTON_X, SHORT_BUTTON_WIDTH);
        changed |= ApplyButtonLayout(disbandButton, layoutSnapshot.Disband, DISBAND_BUTTON_X, SHORT_BUTTON_WIDTH);
        changed |= ApplyButtonLayout(worldPartyButton, layoutSnapshot.WorldParty, WORLD_PARTY_BUTTON_X, WIDE_BUTTON_WIDTH);

        var settingsNode = (AtkResNode*)settingsButton->OwnerNode;
        if (MathF.Abs(settingsNode->X - SETTINGS_BUTTON_X) > POSITION_EPSILON)
        {
            settingsNode->SetPositionFloat(SETTINGS_BUTTON_X, layoutSnapshot.SettingsY);
            changed = true;
        }

        var chatSettingsNode = (AtkResNode*)chatSettingsButton->OwnerNode;
        if (MathF.Abs(chatSettingsNode->X - CHAT_SETTINGS_BUTTON_X) > POSITION_EPSILON)
        {
            chatSettingsNode->SetPositionFloat(CHAT_SETTINGS_BUTTON_X, layoutSnapshot.ChatSettingsY);
            changed = true;
        }

        if (changed)
            NativeNodeDetach.UpdateNodeLists(addon);

        layoutApplied = true;
    }

    private void RestoreNativeRowLayout(AtkUnitBase* addon)
    {
        if (!layoutApplied || !hasLayoutSnapshot || addon == null ||
            layoutAddonAddress != (nint)addon || !addon->IsFullyLoaded() || addon->RootNode == null)
        {
            layoutApplied = false;
            return;
        }

        var container = addon->GetNodeById(BUTTON_CONTAINER_NODE_ID);
        if (container != null)
            container->SetWidth(layoutSnapshot.ContainerWidth);

        RestoreButtonLayout(addon->GetComponentButtonById(SORT_BUTTON_NODE_ID), layoutSnapshot.Sort);
        RestoreButtonLayout(addon->GetComponentButtonById(LEAVE_BUTTON_NODE_ID), layoutSnapshot.Leave);
        RestoreButtonLayout(addon->GetComponentButtonById(DISBAND_BUTTON_NODE_ID), layoutSnapshot.Disband);
        RestoreButtonLayout(addon->GetComponentButtonById(WORLD_PARTY_BUTTON_NODE_ID), layoutSnapshot.WorldParty);

        var settingsButton = addon->GetComponentButtonById(SETTINGS_BUTTON_NODE_ID);
        if (settingsButton != null && settingsButton->OwnerNode != null)
        {
            var settingsNode = (AtkResNode*)settingsButton->OwnerNode;
            if (MathF.Abs(settingsNode->X - SETTINGS_BUTTON_X) <= POSITION_EPSILON)
                settingsNode->SetPositionFloat(layoutSnapshot.SettingsX, layoutSnapshot.SettingsY);
        }

        var chatSettingsButton = addon->GetComponentButtonById(CHAT_SETTINGS_BUTTON_NODE_ID);
        if (chatSettingsButton != null && chatSettingsButton->OwnerNode != null)
        {
            var chatSettingsNode = (AtkResNode*)chatSettingsButton->OwnerNode;
            if (MathF.Abs(chatSettingsNode->X - CHAT_SETTINGS_BUTTON_X) <= POSITION_EPSILON)
                chatSettingsNode->SetPositionFloat(layoutSnapshot.ChatSettingsX, layoutSnapshot.ChatSettingsY);
        }

        layoutApplied = false;
        NativeNodeDetach.UpdateNodeLists(addon);
    }

    // PartyMemberList.uld 的底部按钮组件数据中 Nodes[0] 为 0，原生不填充 ButtonTextNode，需要按子节点 ID 2 兜底。
    private static AtkTextNode* GetButtonTextNode(AtkComponentButton* button)
    {
        if (button == null)
            return null;

        if (button->ButtonTextNode != null)
            return button->ButtonTextNode;

        var textNode = button->UldManager.SearchNodeById(BUTTON_TEXT_CHILD_NODE_ID);
        return textNode != null && textNode->GetNodeType() == NodeType.Text
            ? (AtkTextNode*)textNode
            : null;
    }

    private static AtkResNode* GetButtonBackgroundNode(AtkComponentButton* button)
    {
        if (button == null)
            return null;

        return button->ButtonBGNode != null
            ? button->ButtonBGNode
            : button->UldManager.SearchNodeById(BUTTON_BACKGROUND_CHILD_NODE_ID);
    }

    private static bool IsButtonReady(AtkComponentButton* button) =>
        button != null &&
        button->OwnerNode != null &&
        GetButtonTextNode(button) != null &&
        GetButtonBackgroundNode(button) != null &&
        button->UldManager.SearchNodeById(BUTTON_COLLISION_CHILD_NODE_ID) != null;

    private static ButtonLayoutSnapshot CaptureButtonLayout(AtkComponentButton* button)
    {
        var ownerNode = (AtkResNode*)button->OwnerNode;
        var textNode = GetButtonTextNode(button);
        var backgroundNode = GetButtonBackgroundNode(button);
        var collisionNode = button->UldManager.SearchNodeById(BUTTON_COLLISION_CHILD_NODE_ID);
        return new(
            ownerNode->X,
            ownerNode->Y,
            ownerNode->Width,
            textNode != null ? textNode->Width : ownerNode->Width,
            backgroundNode != null ? backgroundNode->Width : ownerNode->Width,
            collisionNode != null ? collisionNode->Width : ownerNode->Width);
    }

    private static bool ApplyButtonLayout
    (
        AtkComponentButton*     button,
        in ButtonLayoutSnapshot original,
        float                   targetX,
        ushort                  targetWidth
    )
    {
        var changed = false;
        var ownerNode = (AtkResNode*)button->OwnerNode;
        if (MathF.Abs(ownerNode->X - targetX) > POSITION_EPSILON)
        {
            ownerNode->SetPositionFloat(targetX, original.Y);
            changed = true;
        }

        if (ownerNode->Width == targetWidth)
            return changed;

        var delta = targetWidth - original.Width;
        ownerNode->SetWidth(targetWidth);

        var textNode = GetButtonTextNode(button);
        if (textNode != null)
            textNode->SetWidth(ClampWidth(original.LabelWidth + delta));

        var backgroundNode = GetButtonBackgroundNode(button);
        if (backgroundNode != null)
            backgroundNode->SetWidth(ClampWidth(original.BackgroundWidth + delta));

        var collisionNode = button->UldManager.SearchNodeById(BUTTON_COLLISION_CHILD_NODE_ID);
        if (collisionNode != null)
            collisionNode->SetWidth(ClampWidth(original.CollisionWidth + delta));

        return true;
    }

    private static void RestoreButtonLayout
    (
        AtkComponentButton*     button,
        in ButtonLayoutSnapshot original
    )
    {
        if (button == null || button->OwnerNode == null)
            return;

        var ownerNode = (AtkResNode*)button->OwnerNode;
        ownerNode->SetPositionFloat(original.X, original.Y);
        ownerNode->SetWidth(original.Width);

        var textNode = GetButtonTextNode(button);
        if (textNode != null)
            textNode->SetWidth(original.LabelWidth);

        var backgroundNode = GetButtonBackgroundNode(button);
        if (backgroundNode != null)
            backgroundNode->SetWidth(original.BackgroundWidth);

        var collisionNode = button->UldManager.SearchNodeById(BUTTON_COLLISION_CHILD_NODE_ID);
        if (collisionNode != null)
            collisionNode->SetWidth(original.CollisionWidth);
    }

    private static ushort ClampWidth(int width) =>
        (ushort)Math.Clamp(width, 1, ushort.MaxValue);

    private static bool TryGetPositionInRoot
    (
        AtkUnitBase* addon,
        AtkResNode*  node,
        out Vector2  position,
        out Vector2  scale
    )
    {
        position = Vector2.Zero;
        scale    = Vector2.One;
        if (addon == null || addon->RootNode == null || node == null)
            return false;

        var root = addon->RootNode;
        var pos = new Vector2(node->X, node->Y);
        pos -= new Vector2(node->OriginX * (node->ScaleX - 1f), node->OriginY * (node->ScaleY - 1f));
        var localScale = new Vector2(node->ScaleX, node->ScaleY);
        var parent = node->ParentNode;
        while (parent != null && parent != root)
        {
            pos        *= new Vector2(parent->ScaleX, parent->ScaleY);
            pos        += new Vector2(parent->X, parent->Y);
            pos        -= new Vector2(parent->OriginX * (parent->ScaleX - 1f), parent->OriginY * (parent->ScaleY - 1f));
            localScale *= new Vector2(parent->ScaleX, parent->ScaleY);
            parent     =  parent->ParentNode;
        }

        if (parent != root)
            return false;

        position = pos;
        scale    = localScale;
        return true;
    }

    private static bool IsNativeOverlayHidden()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        return DalamudServices.Condition.IsBetweenAreas ||
               !UIModule.IsScreenReady() ||
               GameState.IsInPVPArea ||
               (unitManager != null && unitManager->IsEditingHudLayout);
    }

    private static ReadOnlySeString BuildMultilineSeString(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var builder = new SeStringBuilder();
        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0)
                builder.AppendNewLine();

            builder.Append(lines[index]);
        }

        return builder.ToReadOnlySeString();
    }

    private readonly record struct ButtonLayoutSnapshot
    (
        float  X,
        float  Y,
        ushort Width,
        ushort LabelWidth,
        ushort BackgroundWidth,
        ushort CollisionWidth
    );

    private readonly record struct RowLayoutSnapshot
    (
        ushort               ContainerWidth,
        ButtonLayoutSnapshot Sort,
        ButtonLayoutSnapshot Leave,
        ButtonLayoutSnapshot Disband,
        ButtonLayoutSnapshot WorldParty,
        float                SettingsX,
        float                SettingsY,
        float                ChatSettingsX,
        float                ChatSettingsY
    );

    #region 常量

    private const string PARTY_MEMBER_LIST_ADDON_NAME    = "PartyMemberList";
    private const uint   BUTTON_CONTAINER_NODE_ID        = 27;
    private const uint   SORT_BUTTON_NODE_ID             = 28;
    private const uint   LEAVE_BUTTON_NODE_ID            = 29;
    private const uint   DISBAND_BUTTON_NODE_ID          = 30;
    private const uint   WORLD_PARTY_BUTTON_NODE_ID      = 31;
    private const uint   SETTINGS_BUTTON_NODE_ID         = 33;
    private const uint   CHAT_SETTINGS_BUTTON_NODE_ID    = 34;
    private const uint   BUTTON_TEXT_CHILD_NODE_ID       = 2;
    private const uint   BUTTON_BACKGROUND_CHILD_NODE_ID = 3;
    private const uint   BUTTON_COLLISION_CHILD_NODE_ID  = 4;

    private const ushort COMPACT_CONTAINER_WIDTH  = 510;
    private const ushort SHORT_BUTTON_WIDTH       = 84;
    private const ushort WIDE_BUTTON_WIDTH        = 100;
    private const float  SORT_BUTTON_X            = 0f;
    private const float  LEAVE_BUTTON_X           = 84f;
    private const float  DISBAND_BUTTON_X         = 168f;
    private const float  WORLD_PARTY_BUTTON_X     = 252f;
    private const float  CROSS_WORLD_BUTTON_X     = 352f;
    private const float  SETTINGS_BUTTON_X        = 454f;
    private const float  CHAT_SETTINGS_BUTTON_X   = 482f;
    private const float  POSITION_EPSILON         = 0.5f;
    private const float  POSITION_EPSILON_SQUARED = 0.25f;

    #endregion
}
