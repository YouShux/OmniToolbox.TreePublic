using System.Text;
using System.Threading;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Items;
using OmniToolbox.NativeUI;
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

    private readonly HashSet<uint>      favoriteItems;
    private readonly Action      saveMainConfig;
    private readonly ItemPreviewService itemPreviewService;
    private LootWindow?                 window;
    private HostAttachedOverlayAddon?   todoHostOverlay;
    private DutyLootTodoOverlayNode?    todoOverlayNode;
    private uint                        activeDutyID;
    private bool                        exchangeDataPending;
    private long                        nextExchangeRetryAt;
    private static ulong                cachedDutyConditionPair;

    public DutyLootPreview
    (
        HashSet<uint>      favoriteItems,
        Action      saveMainConfig,
        ItemPreviewService itemPreviewService
    )
    {
        this.favoriteItems      = favoriteItems;
        this.saveMainConfig     = saveMainConfig;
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

        todoOverlayNode = new(this);
        todoHostOverlay = new("_ToDoList", "OmniDutyLootTodoOverlay", todoOverlayNode);
        var todoEvents = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        lifetime.OnStopping(todoEvents.Dispose);
        todoEvents.Register(AddonEvent.PostUpdate, "_ToDoList", OnTodoListUpdate);
        todoEvents.Register(AddonEvent.PreHide, "_ToDoList", OnTodoListHide);
        todoEvents.Register(AddonEvent.PreFinalize, "_ToDoList", OnTodoListFinalize);
        lifetime.Add(() =>
        {
            todoOverlayNode?.HideButtonNow();
            todoHostOverlay?.Dispose();
            todoHostOverlay = null;
            todoOverlayNode = null;
        });

        if (AddonHelper.TryGetByName<AddonToDoList>("_ToDoList", out var todoAddon) &&
            ((AtkUnitBase*)todoAddon)->IsAddonAndNodesReady())
            UpdateTodoOverlay((AtkUnitBase*)todoAddon);

        InitializeFinderButtons(lifetime);

        lifetime.OnStopping(() => DalamudServices.ClientState.TerritoryChanged -= OnTerritoryChanged);
        DalamudServices.ClientState.TerritoryChanged += OnTerritoryChanged;
        lifetime.OnStopping(() => FrameworkManager.Instance().Unreg(OnDropsLoadUpdate));
        lifetime.OnStopping(() => FrameworkManager.Instance().Unreg(OnDutyPollUpdate));
        if (dropsLoadStep >= 0)
        {
            if (!FrameworkManager.Instance().Reg(OnDropsLoadUpdate))
                throw new InvalidOperationException("Duty loot preview drops load registration failed.");
        }
        if (!FrameworkManager.Instance().Reg(OnDutyPollUpdate, 250))
        {
            throw new InvalidOperationException("Duty loot preview update registration failed.");
        }

        RefreshDuty();
    }

    private void OnTerritoryChanged(uint _) => RefreshDuty();

    private void OnDropsLoadUpdate(IFramework _)
    {
        if (dropsLoadStep < 0)
        {
            FrameworkManager.Instance().Unreg(OnDropsLoadUpdate);
            return;
        }

        if (StepLoadDrops())
        {
            activeDutyID = 0;
            if (dropsLoadStep < 0)
                FrameworkManager.Instance().Unreg(OnDropsLoadUpdate);
            RefreshDuty();
        }
    }

    private void OnDutyPollUpdate(IFramework _)
    {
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
        return game != null ? ToContentFinderConditionID(game->CurrentContentFinderConditionId) : 0;
    }

    private static uint ToContentFinderConditionID(uint dutyID)
    {
        if (dutyID == 0)
        {
            return 0;
        }

        var cached = Volatile.Read(ref cachedDutyConditionPair);
        if ((uint)(cached >> 32) == dutyID)
        {
            return (uint)cached;
        }

        var resolved = LuminaGetter.TryGetRow<ContentFinderConditionSheet>(dutyID, out _)
            ? dutyID
            : LuminaGetter.TryGetRow<InstanceContentSheet>(dutyID, out var instanceContent)
                ? instanceContent.ContentFinderCondition.RowId
                : dutyID;
        Volatile.Write(ref cachedDutyConditionPair, ((ulong)dutyID << 32) | resolved);
        return resolved;
    }

    private void ToggleWindow()
    {
        RefreshDuty();
        if (activeDutyID != 0)
        {
            window?.Toggle();
        }
    }

    private void OnTodoListUpdate(AddonEvent eventType, AddonArgs args) =>
        UpdateTodoOverlay((AtkUnitBase*)args.Addon.Address);

    private void OnTodoListHide(AddonEvent eventType, AddonArgs args)
    {
        todoOverlayNode?.HideButtonNow();
        todoHostOverlay?.HideOverlay();
    }

    private void OnTodoListFinalize(AddonEvent eventType, AddonArgs args)
    {
        todoOverlayNode?.HideButtonNow();
        todoHostOverlay?.HideOverlay();
    }

    private void UpdateTodoOverlay(AtkUnitBase* addon)
    {
        if (todoOverlayNode is null || todoHostOverlay is null)
            return;

        if (IsOverlayHidden())
        {
            todoOverlayNode.HideButtonNow();
            todoHostOverlay.HideOverlay();
            return;
        }

        if (!todoHostOverlay.SyncWithHost(addon))
        {
            todoOverlayNode.HideButtonNow();
            return;
        }

        todoOverlayNode.UpdateTodoButton((AddonToDoList*)addon);
    }

    // _ToDoList 在刷新任务/副本列表时会批量销毁并复制子节点，按钮挂在与 _ToDoList 同步深度与绘制顺序的独立浮层上，
    // 不进入 _ToDoList 节点树；遮挡与层级顺序由游戏原生与宿主窗口一致处理。
    private sealed class DutyLootTodoOverlayNode : ResNode
    {
        private readonly ButtonNode todoButton;
        private uint                cachedDutyConditionID;
        private byte[]              cachedDutyNameUTF8 = [];

        public DutyLootTodoOverlayNode(DutyLootPreview module)
        {
            todoButton = new()
            {
                ButtonStyle = ButtonStyle.IconFrame,
                ShowBackground = false,
                IconID = DUTY_LOOT_ICON_ID,
                Size = new(44f, 44f),
                OnClick = module.ToggleWindow,
                IsVisible = false
            };
            todoButton.TextTooltip = OmniLoc.Get("Feature.DutyLootPreview.ButtonTooltip");
            todoButton.AttachNode(this);
        }

        public void HideButtonNow()
        {
            todoButton.HideTooltip();
            todoButton.IsVisible = false;
        }

        public void UpdateTodoButton(AddonToDoList* addon)
        {
            if (((AtkResNode*)this)->ParentNode == null ||
                addon == null ||
                !((AtkUnitBase*)addon)->IsAddonAndNodesReady() ||
                addon->RootNode == null || !addon->RootNode->IsVisible() ||
                (((AtkUnitBase*)addon)->VisibilityFlags & 5) != 0)
            {
                HideButtonNow();
                return;
            }

            var dutyNameNode = FindDutyNameNode(addon);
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
            {
                todoButton.HideTooltip();
                return;
            }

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
            }
        }

        private AtkResNode* FindDutyNameNode(AddonToDoList* addon)
        {
            var game = GameMain.Instance();
            if (addon == null || game == null)
            {
                return null;
            }

            var conditionID = ToContentFinderConditionID(game->CurrentContentFinderConditionId);
            if (conditionID == 0)
            {
                return null;
            }

            if (conditionID != cachedDutyConditionID)
            {
                cachedDutyConditionID = conditionID;
                cachedDutyNameUTF8    = LuminaGetter.TryGetRow<ContentFinderConditionSheet>(conditionID, out var duty)
                    ? Encoding.UTF8.GetBytes(duty.Name.ToString())
                    : [];
            }

            if (cachedDutyNameUTF8.Length == 0)
            {
                return null;
            }

            AtkResNode* result = null;
            foreach (var pointer in addon->DutyFinderTextNodes.AsSpan())
            {
                var node = pointer.Value;
                if (node != null && ((AtkResNode*)node)->IsVisible() &&
                    node->NodeText.AsSpan().IndexOf(cachedDutyNameUTF8) >= 0)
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

    private void InitializeFinderButtons(FeatureLifetime lifetime)
    {
        AddFinderButton(
            lifetime,
            "ContentsFinder",
            static addon => (nint)((AddonContentsFinder*)addon)->ClearSelectionButton,
            static () =>
            {
                var agent = AgentContentsFinder.Instance();
                return agent != null && agent->IsAddonShown() &&
                       agent->SelectedDuty.ContentType == ContentsType.Regular &&
                       agent->SelectedDuty.Id != 0;
            });
        AddFinderButton(
            lifetime,
            "RaidFinder",
            static addon => (nint)((AddonRaidFinder*)addon)->UnselectButton,
            static () =>
            {
                var raidAgent = AgentRaidFinder.Instance();
                return raidAgent != null && raidAgent->IsAddonShown() &&
                       raidAgent->InterfaceSub.SelectedDutyId > 0;
            });
    }

    private void AddFinderButton
    (
        FeatureLifetime                    lifetime,
        string                             addonName,
        Func<nint, nint>                   getAnchorButton,
        Func<bool>                         hasSelectedDuty
    )
    {
        ButtonNode? button = null;
        var buttonTheme = -1;
        var controller = new AddonController
        {
            AddonName = addonName,
            OnPostUpdate = addon =>
            {
                if (!addon->IsAddonAndNodesReady() || addon->RootNode == null)
                    return;

                var anchorButton = (AtkComponentButton*)getAnchorButton((nint)addon);
                var anchor = anchorButton != null ? anchorButton->OwnerNode : null;
                if (anchor == null)
                {
                    if (button is not null)
                        button.IsVisible = false;
                    return;
                }

                if (button is null)
                {
                    button = new()
                    {
                        String = OmniLoc.Get("Feature.DutyLootPreview.Button"),
                        OnClick = ToggleWindow,
                        IsVisible = false
                    };
                    button.TextTooltip = OmniLoc.Get("Feature.DutyLootPreview.ButtonTooltip");
                    button.AttachNode(addon);
                    NativeNodeDetach.UpdateNodeLists(addon);
                    buttonTheme = -1;
                }

                var hidden = IsOverlayHidden();
                var anchorNode = (AtkResNode*)anchor;
                if (hidden || !addon->IsVisible || !anchorNode->IsVisible() ||
                    !TryGetPositionInRoot(addon, anchorNode, out var anchorPosition, out var anchorScale))
                {
                    button.HideTooltip();
                    button.IsVisible = false;
                    return;
                }

                if (DalamudServices.ClientState.IsLoggedIn)
                {
                    var theme = (int)AtkStage.Instance()->AtkUIColorHolder->ActiveColorThemeType;
                    if (buttonTheme != theme)
                    {
                        button.BackgroundNode.TexturePath       = "ui/uld/ButtonA.tex";
                        button.LabelNode.TextColorID            = 50;
                        button.LabelNode.TextOutlineColorID     = 7;
                        button.LabelNode.TextFlags                              = theme == 0
                            ? button.LabelNode.TextFlags | TextFlags.Emboss
                            : button.LabelNode.TextFlags & ~TextFlags.Emboss;
                        buttonTheme = theme;
                    }
                }

                var size = new Vector2(112f, anchorNode->Height);
                if (button.Size != size)
                    button.Size = size;
                if (button.Scale != anchorScale)
                    button.Scale = anchorScale;
                var position = new Vector2(
                    anchorPosition.X - (button.Width + 6f) * anchorScale.X,
                    anchorPosition.Y);
                if (button.Position != position)
                    button.Position = position;
                button.IsVisible = true;
                button.IsEnabled = DalamudServices.ClientState.IsLoggedIn && hasSelectedDuty();
            },
            OnFinalize = addon =>
            {
                if (button is null)
                    return;

                NativeNodeDetach.DetachAndDestroyComponent(button);
                NativeNodeDetach.UpdateNodeLists(addon);
                button      = null;
                buttonTheme = -1;
            }
        };
        lifetime.Add(controller.Dispose);
        lifetime.OnStopping(controller.Disable);
        controller.Enable();
    }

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
            pos *= new Vector2(parent->ScaleX, parent->ScaleY);
            pos += new Vector2(parent->X, parent->Y);
            pos -= new Vector2(parent->OriginX * (parent->ScaleX - 1f), parent->OriginY * (parent->ScaleY - 1f));
            localScale *= new Vector2(parent->ScaleX, parent->ScaleY);
            parent = parent->ParentNode;
        }

        if (parent != root)
            return false;

        position = pos;
        scale    = localScale;
        return true;
    }

    private static bool IsOverlayHidden()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        return DalamudServices.Condition.IsBetweenAreas || !UIModule.IsScreenReady() || GameState.IsInPVPArea ||
               (unitManager != null && unitManager->IsEditingHudLayout);
    }

    public sealed class Config
    {
        // 旧版持久化字段，启动时迁入物品查询共享收藏。
        public HashSet<uint> FavoriteItems = [];
    }

    #region 常量

    private const uint DUTY_LOOT_ICON_ID = 65114;

    #endregion
}
