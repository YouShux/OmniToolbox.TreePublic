using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Primitives;
using KamiToolKit.UI;
using KamiToolKit.UI.Nodes;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes.Components;
using KamiToolKit.UI.Nodes.Simplified;
using KamiToolKit.UI.Overlays.UiOverlay;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Items;
using TreeToolKit;
using ContentFinderConditionSheet = Lumina.Excel.Sheets.ContentFinderCondition;
using InstanceContentSheet = Lumina.Excel.Sheets.InstanceContent;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class DutyLootPreview : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        PreviewImageURL =
            "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Combat/DutyLootPreview-1.png"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "DutyLootPreviewTitle",
            ["Description"] = "DutyLootPreviewDescription",
            ["Feature.DutyLootPreview.Boss"] = "Feature.DutyLootPreview.Boss",
            ["Feature.DutyLootPreview.Button"] = "Feature.DutyLootPreview.Button",
            ["Feature.DutyLootPreview.ButtonTooltip"] = "Feature.DutyLootPreview.ButtonTooltip",
            ["Feature.DutyLootPreview.Chest"] = "Feature.DutyLootPreview.Chest",
            ["Feature.DutyLootPreview.Empty"] = "Feature.DutyLootPreview.Empty",
            ["Feature.DutyLootPreview.Exchange"] = "Feature.DutyLootPreview.Exchange",
            ["Feature.DutyLootPreview.Favorite"] = "Feature.DutyLootPreview.Favorite",
            ["Feature.DutyLootPreview.Link"] = "Feature.DutyLootPreview.Link",
            ["Feature.DutyLootPreview.Recipes"] = "Feature.DutyLootPreview.Recipes",
            ["Feature.DutyLootPreview.Search"] = "Feature.DutyLootPreview.Search",
            ["Feature.DutyLootPreview.TryOn"] = "Feature.DutyLootPreview.TryOn",
            ["Feature.DutyLootPreview.Unfavorite"] = "Feature.DutyLootPreview.Unfavorite"
        });

    private readonly Config             config;
    private readonly System.Action      saveConfig;
    private readonly ItemPreviewService itemPreviewService;
    private LootWindow?                 window;
    private NativeOverlayController?    overlayController;
    private DutyLootTodoOverlayNode?    todoOverlayNode;
    private DutyLootOverlayNode?        overlayNode;
    private uint                        activeDutyID;
    private bool                        exchangeDataPending;
    private long                        nextExchangeRetryAt;

    public DutyLootPreview
    (
        Config             config,
        System.Action      saveConfig,
        ItemPreviewService itemPreviewService
    )
    {
        this.config             = config;
        this.saveConfig         = saveConfig;
        this.itemPreviewService = itemPreviewService;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        var lifetime = Activation;
        lifetime.Add(() =>
        {
            activeDutyID        = 0;
            exchangeDataPending = false;
            nextExchangeRetryAt = 0;
            dropsLoadStep       = -1;
            dropsByDuty.Clear();
            bossRows.Clear();
            bossSources.Clear();
            chestRows.Clear();
            pendingChestItems     = null;
            pendingChestItemIndex = 0;
        });
        BeginLoadDrops();
        window = new(this);
        lifetime.Add(() =>
        {
            window?.Dispose();
            window = null;
        });

        overlayController = new();
        todoOverlayNode   = new(this);
        overlayController.AddNode(todoOverlayNode);
        overlayNode = new DutyLootOverlayNode(this);
        overlayController.AddNode(overlayNode);
        lifetime.Add(() =>
        {
            todoOverlayNode?.HideButtonNow();
            todoOverlayNode = null;
            overlayNode?.HideButtonsNow();
            overlayNode = null;
            overlayController?.Dispose();
            overlayController = null;
        });

        if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate))
        {
            throw new InvalidOperationException("Duty loot preview update registration failed.");
        }

        lifetime.OnStopping(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));
        RefreshDuty();
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (dropsLoadStep >= 0 && StepLoadDrops())
        {
            activeDutyID = 0;
        }

        if (DalamudServices.Condition.IsBetweenAreas || !UIModule.IsScreenReady())
        {
            activeDutyID = 0;
            window?.Close();
            return;
        }

        RefreshDuty();
    }

    private void RefreshDuty()
    {
        if (DalamudServices.Condition.IsBetweenAreas || !UIModule.IsScreenReady())
        {
            activeDutyID = 0;
            window?.Close();
            return;
        }

        var dutyID = GetActiveDutyID();
        if (activeDutyID == dutyID &&
            (!exchangeDataPending || Environment.TickCount64 < nextExchangeRetryAt))
        {
            return;
        }

        activeDutyID = dutyID;
        if (dutyID == 0)
        {
            window?.Close();
        }

        window?.SetItems(BuildItems(dutyID));
    }

    private static uint GetActiveDutyID()
    {
        if (!DalamudServices.ClientState.IsLoggedIn || GameState.IsInPVPArea)
        {
            return 0;
        }

        var raidAgent = AgentRaidFinder.Instance();
        if (raidAgent != null && raidAgent->IsAddonShown())
        {
            var selectedDutyID = raidAgent->InterfaceSub.SelectedDutyId;
            if (selectedDutyID > 0)
            {
                return ToContentFinderConditionID((uint)selectedDutyID);
            }
        }

        var agent = AgentContentsFinder.Instance();
        if (agent != null && agent->IsAddonShown() && agent->SelectedDuty.ContentType == ContentsType.Regular &&
            agent->SelectedDuty.Id != 0)
        {
            return ToContentFinderConditionID(agent->SelectedDuty.Id);
        }

        var game = GameMain.Instance();
        return game != null ? ToContentFinderConditionID((uint)game->CurrentContentFinderConditionId) : 0;
    }

    private static uint ToContentFinderConditionID(uint dutyID)
    {
        if (dutyID == 0 || LuminaGetter.TryGetRow<ContentFinderConditionSheet>(dutyID, out _))
        {
            return dutyID;
        }

        return LuminaGetter.TryGetRow<InstanceContentSheet>(dutyID, out var instanceContent)
            ? instanceContent.ContentFinderCondition.RowId
            : dutyID;
    }

    private void ToggleWindow()
    {
        RefreshDuty();
        if (activeDutyID != 0)
        {
            window?.Toggle();
        }
    }

    // 按钮挂在自有悬浮层 Addon 上，不进入 _ToDoList / ContentsFinder / RaidFinder 的节点树；
    // 这些窗口刷新重建时会按自有结构遍历子节点，外来节点会让原生 RequestedUpdate 崩溃。
    private sealed class DutyLootTodoOverlayNode : OverlayNode
    {
        private readonly IconButtonNode     todoButton;
        private readonly BackgroundTextNode todoTooltip;

        public DutyLootTodoOverlayNode(DutyLootPreview module)
        {
            todoButton                          = new()
            {
                IconId = DUTY_LOOT_ICON_ID,
                Size = new(44f, 44f),
                OnClick = module.ToggleWindow,
                IsVisible = false
            };
            todoButton.BackgroundNode.IsVisible = false;
            todoButton.AttachNode(this);
            todoTooltip = CreateTooltip(this, todoButton);
        }

        public override OverlayLayer OverlayLayer => OverlayLayer.BehindUserInterface;

        public override bool HideWithNativeUi => false;

        public void HideButtonNow()
        {
            todoButton.IsVisible  = false;
            todoTooltip.IsVisible = false;
        }

        protected override void OnUpdate()
        {
            var hidden = IsOverlayHidden();
            IsVisible = !hidden;
            UpdateTodoButton(hidden);
        }

        private void UpdateTodoButton(bool hidden)
        {
            if (hidden || !AddonHelper.TryGetByName<AddonToDoList>("_ToDoList", out var addon) ||
                !((AtkUnitBase*)addon)->IsAddonAndNodesReady() ||
                addon->RootNode == null || !addon->RootNode->IsVisible() ||
                (((AtkUnitBase*)addon)->VisibilityFlags & 5) != 0)
            {
                todoButton.IsVisible  = false;
                todoTooltip.IsVisible = false;
                return;
            }

            var dutyNameNode = FindDutyNameNode((AddonToDoList*)addon);
            var nameNode = dutyNameNode != null
                ? dutyNameNode
                : ((AtkUnitBase*)addon)->GetNodeById(4);
            var game = GameMain.Instance();
            var dutyID = game != null ? game->CurrentContentFinderConditionId : 0;
            todoButton.IsVisible = DalamudServices.ClientState.IsLoggedIn &&
                                   dutyID != 0 &&
                                   ((AtkUnitBase*)addon)->IsVisible &&
                                   nameNode != null && nameNode->GetVisibility();
            if (!todoButton.IsVisible)
                todoTooltip.IsVisible = false;

            if (nameNode != null)
            {
                var scale = nameNode->GetScale();
                todoButton.Scale = scale;
                var nameSize = nameNode->GetSize();
                var nameHeight = nameSize.Y * scale.Y;
                todoButton.Position = new(
                    dutyNameNode != null
                        ? nameNode->ScreenX - (todoButton.Width + TODO_BUTTON_GAP) * scale.X
                        : nameNode->ScreenX + TODO_BUTTON_FALLBACK_X_OFFSET * scale.X,
                    nameNode->ScreenY +
                    (nameHeight - todoButton.Height * scale.Y) * 0.5f +
                    TODO_BUTTON_Y_OFFSET * scale.Y);
                if (GameWindowClip.IsCoveredByWindow(
                        (AtkUnitBase*)addon,
                        todoButton.Position,
                        todoButton.Position + todoButton.Size * todoButton.Scale))
                {
                    HideButtonNow();
                    return;
                }

                PositionTooltip(todoTooltip, todoButton);
            }
        }

        private static AtkResNode* FindDutyNameNode(AddonToDoList* addon)
        {
            var game = GameMain.Instance();
            if (addon == null || game == null ||
                !LuminaGetter.TryGetRow<ContentFinderConditionSheet>(
                    ToContentFinderConditionID((uint)game->CurrentContentFinderConditionId),
                    out var duty))
            {
                return null;
            }

            var dutyName = duty.Name.ToString();
            if (dutyName.Length == 0)
            {
                return null;
            }

            AtkResNode* result = null;
            foreach (var pointer in addon->DutyFinderTextNodes.AsSpan())
            {
                var node = pointer.Value;
                if (node != null && ((AtkResNode*)node)->IsVisible() &&
                    node->NodeText.ToString().Contains(dutyName, StringComparison.Ordinal))
                {
                    result = (AtkResNode*)node;
                }
            }

            return result;
        }

        #region 常量

        private const float TODO_BUTTON_GAP = 6f;

        private const float TODO_BUTTON_FALLBACK_X_OFFSET = 220f;

        private const float TODO_BUTTON_Y_OFFSET = -10f;

        #endregion
    }

    private sealed class DutyLootOverlayNode : OverlayNode
    {
        private readonly TextButtonNode     finderButton;
        private readonly TextButtonNode     raidFinderButton;
        private readonly BackgroundTextNode finderTooltip;
        private readonly BackgroundTextNode raidFinderTooltip;
        private int                         buttonTheme = -1;

        public DutyLootOverlayNode(DutyLootPreview module)
        {
            finderButton = CreateFinderButton(module);
            finderButton.AttachNode(this);
            finderTooltip = CreateTooltip(this, finderButton);

            raidFinderButton = CreateFinderButton(module);
            raidFinderButton.AttachNode(this);
            raidFinderTooltip = CreateTooltip(this, raidFinderButton);
        }

        public override OverlayLayer OverlayLayer => OverlayLayer.AboveUserInterface;

        public override bool HideWithNativeUi => false;

        public void HideButtonsNow()
        {
            finderButton.IsVisible      = false;
            finderTooltip.IsVisible     = false;
            raidFinderButton.IsVisible  = false;
            raidFinderTooltip.IsVisible = false;
        }

        protected override void OnUpdate()
        {
            var hidden = IsOverlayHidden();
            IsVisible = !hidden;
            UpdateFinderButtons(hidden);
        }

        private void UpdateFinderButtons(bool hidden)
        {
            if (!hidden && DalamudServices.ClientState.IsLoggedIn)
            {
                var theme = (int)AtkStage.Instance()->AtkUIColorHolder->ActiveColorThemeType;
                if (buttonTheme != theme)
                {
                    // 登录后的首次显示及主题切换时，重新解析按钮纹理和文字颜色。
                    foreach (var button in new[] { finderButton, raidFinderButton })
                    {
                        ((SimpleNineGridNode)button.BackgroundNode).TexturePath = "ui/uld/ButtonA.tex";
                        button.LabelNode.TextColor                              = ColorHelper.GetColor(50);
                        button.LabelNode.TextOutlineColor                       = ColorHelper.GetColor(7);
                        button.LabelNode.TextFlags                              = theme == 0
                            ? button.LabelNode.TextFlags | TextFlags.Emboss
                            : button.LabelNode.TextFlags & ~TextFlags.Emboss;
                    }

                    buttonTheme = theme;
                }
            }

            AtkUnitBase* contentsAddon = null;
            AtkComponentButton* contentsAnchor = null;
            if (!hidden &&
                AddonHelper.TryGetByName<AddonContentsFinder>("ContentsFinder", out var contentsFinder) &&
                ((AtkUnitBase*)contentsFinder)->IsAddonAndNodesReady())
            {
                contentsAddon  = (AtkUnitBase*)contentsFinder;
                contentsAnchor = contentsFinder->ClearSelectionButton;
            }

            var agent = AgentContentsFinder.Instance();
            UpdateFinderButton(
                contentsAddon,
                contentsAnchor,
                finderButton,
                agent != null && agent->IsAddonShown() && agent->SelectedDuty.ContentType == ContentsType.Regular &&
                agent->SelectedDuty.Id != 0);

            AtkUnitBase* raidAddon = null;
            AtkComponentButton* raidAnchor = null;
            if (!hidden &&
                AddonHelper.TryGetByName<AddonRaidFinder>("RaidFinder", out var raidFinder) &&
                ((AtkUnitBase*)raidFinder)->IsAddonAndNodesReady())
            {
                raidAddon  = (AtkUnitBase*)raidFinder;
                raidAnchor = raidFinder->UnselectButton;
            }

            var raidAgent = AgentRaidFinder.Instance();
            UpdateFinderButton(
                raidAddon,
                raidAnchor,
                raidFinderButton,
                raidAgent != null && raidAgent->IsAddonShown() && raidAgent->InterfaceSub.SelectedDutyId > 0);
        }

        private static TextButtonNode CreateFinderButton(DutyLootPreview module) => new()
        {
            String = OmniLoc.Get("Feature.DutyLootPreview.Button"),
            OnClick = module.ToggleWindow,
            IsVisible = false
        };

        private void UpdateFinderButton
        (
            AtkUnitBase*        addon,
            AtkComponentButton* anchorButton,
            TextButtonNode      button,
            bool                hasSelectedDuty
        )
        {
            var anchor = anchorButton != null ? anchorButton->OwnerNode : null;
            button.IsVisible = addon != null && addon->IsVisible && anchor != null && anchor->IsVisible();
            if (!button.IsVisible)
            {
                GetTooltip(button).IsVisible = false;
                return;
            }

            var anchorNode = (AtkResNode*)anchor;
            var anchorScale = anchorNode->GetScale();
            button.Size     = new(112f, anchor->Height);
            button.Scale    = anchorScale;
            button.Position = new(
                anchorNode->ScreenX - (button.Width + 6f) * anchorScale.X,
                anchorNode->ScreenY);
            if (GameWindowClip.IsCoveredByWindow(addon, button.Position, button.Position + button.Size * button.Scale))
            {
                button.IsVisible             = false;
                GetTooltip(button).IsVisible = false;
                return;
            }
            button.IsEnabled = DalamudServices.ClientState.IsLoggedIn && hasSelectedDuty;
            PositionTooltip(GetTooltip(button), button);
        }

        private BackgroundTextNode GetTooltip(NodeBase button) =>
            button == finderButton ? finderTooltip : raidFinderTooltip;
    }

    private static bool IsOverlayHidden()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        return DalamudServices.Condition.IsBetweenAreas || !UIModule.IsScreenReady() || GameState.IsInPVPArea ||
               (unitManager != null && unitManager->IsEditingHudLayout);
    }

    private static BackgroundTextNode CreateTooltip
    (
        NodeBase parent,
        NodeBase button
    )
    {
        var tooltip = new BackgroundTextNode
        {
            String = OmniLoc.Get("Feature.DutyLootPreview.ButtonTooltip"),
            IsVisible = false
        };
        tooltip.AlignmentType    = AlignmentType.Center;
        tooltip.TextColor        = ColorHelper.GetColor(50);
        tooltip.TextOutlineColor = ColorHelper.GetColor(7);
        tooltip.FontType         = FontType.Axis;
        tooltip.FontSize         = 18;
        tooltip.Size             = tooltip.TextNode.GetTextDrawSize(false) + new Vector2(24f, 8f);
        tooltip.AttachNode(parent);
        button.AddEvent(AtkEventType.MouseOver, () => tooltip.IsVisible = button.IsVisible);
        button.AddEvent(AtkEventType.MouseOut, () => tooltip.IsVisible = false);
        return tooltip;
    }

    private static void PositionTooltip
    (
        BackgroundTextNode tooltip,
        NodeBase           button
    )
    {
        tooltip.Scale    = Vector2.One;
        tooltip.Position = button.Position + new Vector2(
            (button.Width * button.Scale.X - tooltip.Width) * 0.5f,
            -tooltip.Height - 4f);
    }

    public sealed class Config
    {
        public HashSet<uint> FavoriteItems = [];
    }

    #region 常量

    private const uint DUTY_LOOT_ICON_ID = 65114;

    #endregion
}
