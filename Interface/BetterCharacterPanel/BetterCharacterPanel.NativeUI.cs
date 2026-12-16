using Dalamud.Game;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Enums;
using AddonToolkit.NativeList;
using AddonToolkit.Nodes;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.OmenService;

namespace OmniToolbox.TreePublic;

public sealed partial class BetterCharacterPanel
{
    internal sealed unsafe partial class BetterCharacterPanelNativeUI : IDisposable
    {
        private readonly BetterCharacterPanelConfig                              config;
        private readonly AddonEventRegistry                                      addonEvents;
        private readonly FeatureLifetime                                         lifetime              = new();
        private readonly BetterCharacterPanelStatusUI                            statusUI;
        private readonly NativeListController<AddonGearSetList, GearSetListItemData, GearSetReorderButtons> gearSetListController;
        private readonly Dictionary<nint, EquipmentLayoutSnapshot>                                          equipmentLayouts    = [];
        private readonly Dictionary<nint, short>                                                            childAddonPositions = [];

        private AddonCharacter*     reversedCharacterAddon;
        private float               originalCharacterNodeX;
        private AtkUnitBase*        adjustedGearSetList;
        private GearSetListSnapshot gearSetListSnapshot;
        private bool                gearSetListAdjusted;

        public BetterCharacterPanelNativeUI(BetterCharacterPanelConfig config)
        {
            this.config           = config;
            statusUI              = new(config);
            addonEvents           = new(DalamudServices.AddonLifecycle);
            gearSetListController = new()
            {
                AddonName   = GEAR_SET_LIST_ADDON_NAME,
                ListNodeID  = 7,
                OnResolve   = ResolveGearSetListItem,
                OnCreateRow = CreateGearSetReorderButtons,
                OnBind      = BindGearSetReorderButtons,
                OnReset     = ResetGearSetReorderButtons
            };

            lifetime.Add(RestoreAll);
            lifetime.Add(gearSetListController.Dispose);
            try
            {
                if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, 100))
                {
                    throw new InvalidOperationException("Better character panel update registration failed.");
                }

                lifetime.Add(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));
                lifetime.Add(addonEvents.Dispose);
                RegisterAddonEvents();
                BootstrapOpenAddons();
                gearSetListController.Enable();
            }
            catch
            {
                lifetime.Dispose();
                throw;
            }
        }

        public void RefreshSettings()
        {
            if (config.ShowUsefulStats
                && AddonHelper.TryGetByName(CHARACTER_STATUS_ADDON_NAME, out var characterStatus)
                && characterStatus->IsAddonAndNodesReady())
            {
                statusUI.Setup(characterStatus);
                statusUI.Refresh(force: true);
            }
            else if (!config.ShowUsefulStats)
            {
                statusUI.Restore();
            }

            if (AddonHelper.TryGetByName<AddonCharacter>(CHARACTER_ADDON_NAME, out var character)
                && character->AtkUnitBase.IsAddonAndNodesReady())
            {
                if (config.ReverseCharacterPanel)
                {
                    ApplyReverseCharacterPanel(character);
                    UpdateReverseCharacterPanel(character);
                }
                else
                {
                    RestoreReverseCharacterPanel(character);
                }
            }

            RestoreAllEquipmentLayouts();
            if (config.AdjustEquipmentPositions || config.SoulstoneAboveOffhand)
            {
                ApplyOpenEquipmentLayouts();
            }

            UpdateInspectItemLevel(AddonHelper.GetByName(CHARACTER_INSPECT_ADDON_NAME));

            if (AddonHelper.TryGetByName(GEAR_SET_LIST_ADDON_NAME, out var gearSetList)
                && gearSetList->IsAddonAndNodesReady())
            {
                if (config.ShowGearSetReorderButtons)
                {
                    SetupGearSetList(gearSetList);
                    gearSetListController.Refresh();
                    var list = gearSetList->GetComponentListById(7);
                    if (list != null)
                    {
                        list->IsUpdatePending = true;
                    }
                }
                else
                {
                    RestoreGearSetList(gearSetList);
                }
            }
            else if (!config.ShowGearSetReorderButtons)
            {
                gearSetListController.Refresh();
            }
        }

        public void Dispose() => lifetime.Dispose();

        private void RegisterAddonEvents()
        {
            addonEvents.Register(AddonEvent.PostSetup, CHARACTER_STATUS_ADDON_NAME, OnCharacterStatusAddon);
            addonEvents.Register(AddonEvent.PreRequestedUpdate, CHARACTER_STATUS_ADDON_NAME, OnCharacterStatusAddon);
            addonEvents.Register(AddonEvent.PreFinalize, CHARACTER_STATUS_ADDON_NAME, OnCharacterStatusAddon);
            addonEvents.Register(AddonEvent.PostSetup, CHARACTER_ADDON_NAME, OnCharacterAddon);
            addonEvents.Register(AddonEvent.PreRequestedUpdate, CHARACTER_ADDON_NAME, OnCharacterAddon);
            addonEvents.Register(AddonEvent.PreFinalize, CHARACTER_ADDON_NAME, OnCharacterAddon);
            addonEvents.Register(AddonEvent.PostSetup, CHARACTER_INSPECT_ADDON_NAME, OnCharacterInspectAddon);
            addonEvents.Register(AddonEvent.PreDraw, CHARACTER_INSPECT_ADDON_NAME, OnCharacterInspectAddon);
            addonEvents.Register(AddonEvent.PreFinalize, CHARACTER_INSPECT_ADDON_NAME, OnCharacterInspectAddon);
            addonEvents.Register(AddonEvent.PostSetup, GEAR_SET_LIST_ADDON_NAME, OnGearSetListAddon);
            addonEvents.Register(AddonEvent.PreRequestedUpdate, GEAR_SET_LIST_ADDON_NAME, OnGearSetListAddon);
            addonEvents.Register(AddonEvent.PreFinalize, GEAR_SET_LIST_ADDON_NAME, OnGearSetListAddon);
        }

        private void BootstrapOpenAddons()
        {
            if (AddonHelper.TryGetByName(CHARACTER_STATUS_ADDON_NAME, out var characterStatus)
                && characterStatus->IsAddonAndNodesReady())
            {
                statusUI.Setup(characterStatus);
            }

            if (AddonHelper.TryGetByName<AddonCharacter>(CHARACTER_ADDON_NAME, out var character)
                && character->AtkUnitBase.IsAddonAndNodesReady())
            {
                ApplyCharacterEquipmentPositions((AtkUnitBase*)character);
                ApplyReverseCharacterPanel(character);
                UpdateReverseCharacterPanel(character);
            }

            if (AddonHelper.TryGetByName(CHARACTER_INSPECT_ADDON_NAME, out var inspect)
                && inspect->IsAddonAndNodesReady())
            {
                ApplyInspectEquipmentPositions(inspect);
                UpdateInspectItemLevel(inspect);
            }

            if (AddonHelper.TryGetByName(GEAR_SET_LIST_ADDON_NAME, out var gearSetList)
                && gearSetList->IsAddonAndNodesReady())
            {
                SetupGearSetList(gearSetList);
            }
        }

        private void OnCharacterStatusAddon
        (
            AddonEvent eventType,
            AddonArgs  args
        )
        {
            if (eventType == AddonEvent.PreFinalize)
            {
                statusUI.Restore();
                return;
            }

            var characterStatus = (AtkUnitBase*)args.Addon.Address;
            if (eventType == AddonEvent.PostSetup)
            {
                statusUI.Setup(characterStatus);
            }

            statusUI.Refresh();
        }

        private void OnCharacterAddon
        (
            AddonEvent eventType,
            AddonArgs  args
        )
        {
            var character = (AddonCharacter*)args.Addon.Address;
            switch (eventType)
            {
                case AddonEvent.PostSetup:
                    ApplyCharacterEquipmentPositions((AtkUnitBase*)character);
                    ApplyReverseCharacterPanel(character);
                    break;
                case AddonEvent.PreRequestedUpdate:
                    UpdateReverseCharacterPanel(character);
                    break;
                case AddonEvent.PreFinalize:
                    RestoreEquipmentLayout((AtkUnitBase*)character);
                    RestoreReverseCharacterPanel(character);
                    break;
            }
        }

        private void OnCharacterInspectAddon
        (
            AddonEvent eventType,
            AddonArgs  args
        )
        {
            var inspect = (AtkUnitBase*)args.Addon.Address;
            if (eventType == AddonEvent.PreFinalize)
            {
                RestoreEquipmentLayout(inspect);
                inspectItemLevelDisplay   = null;
                inspectItemLevelText      = null;
                displayedInspectItemLevel = -1;
                return;
            }

            if (eventType == AddonEvent.PostSetup)
                ApplyInspectEquipmentPositions(inspect);

            UpdateInspectItemLevel(inspect);
        }

        private void OnGearSetListAddon
        (
            AddonEvent eventType,
            AddonArgs  args
        )
        {
            var gearSetList = (AtkUnitBase*)args.Addon.Address;
            switch (eventType)
            {
                case AddonEvent.PostSetup:
                    SetupGearSetList(gearSetList);
                    break;
                case AddonEvent.PreRequestedUpdate:
                    UpdateGearSetList(gearSetList);
                    break;
                case AddonEvent.PreFinalize:
                    RestoreGearSetList(gearSetList);
                    break;
            }
        }

        private void OnFrameworkUpdate(IFramework _)
        {
            statusUI.Refresh();
            if (reversedCharacterAddon != null)
            {
                UpdateReverseCharacterPanel(reversedCharacterAddon);
            }
        }

        private void ApplyReverseCharacterPanel(AddonCharacter* character)
        {
            if (character == null || !config.ReverseCharacterPanel)
            {
                RestoreReverseCharacterPanel(character);
                return;
            }

            if (reversedCharacterAddon == character)
            {
                return;
            }

            RestoreReverseCharacterPanel(reversedCharacterAddon);
            var characterNode = character->GetNodeById(10);
            if (characterNode == null)
            {
                return;
            }

            originalCharacterNodeX = characterNode->X;
            characterNode->SetPositionFloat(originalCharacterNodeX - 380f, characterNode->Y);
            reversedCharacterAddon = character;
        }

        private void UpdateReverseCharacterPanel(AddonCharacter* character)
        {
            if (character == null || !config.ReverseCharacterPanel)
            {
                RestoreReverseCharacterPanel(character);
                return;
            }

            if (reversedCharacterAddon != character)
            {
                ApplyReverseCharacterPanel(character);
            }

            if (reversedCharacterAddon != character || character->AtkUnitBase.RootNode == null)
            {
                return;
            }

            foreach (var child in character->AddonControl.ChildAddons)
            {
                var childInfo = child.Value;
                if (childInfo == null)
                {
                    continue;
                }

                childAddonPositions.TryAdd((nint)childInfo, childInfo->PositionX);
                childInfo->PositionX = (short)(character->AtkUnitBase.RootNode->Width - 386f);
            }
        }

        private void RestoreReverseCharacterPanel(AddonCharacter* character)
        {
            if (character == null || reversedCharacterAddon != character)
            {
                return;
            }

            var characterNode = character->GetNodeById(10);
            if (characterNode != null)
            {
                characterNode->SetPositionFloat(originalCharacterNodeX, characterNode->Y);
            }

            foreach (var child in character->AddonControl.ChildAddons)
            {
                var childInfo = child.Value;
                if (childInfo != null && childAddonPositions.TryGetValue((nint)childInfo, out var originalX))
                {
                    childInfo->PositionX = originalX;
                }
            }

            childAddonPositions.Clear();
            reversedCharacterAddon = null;
            originalCharacterNodeX = 0f;
        }

        private void ApplyOpenEquipmentLayouts()
        {
            if (AddonHelper.TryGetByName(CHARACTER_ADDON_NAME, out var character)
                && character->IsAddonAndNodesReady())
            {
                ApplyCharacterEquipmentPositions(character);
            }

            if (AddonHelper.TryGetByName(CHARACTER_INSPECT_ADDON_NAME, out var inspect)
                && inspect->IsAddonAndNodesReady())
            {
                ApplyInspectEquipmentPositions(inspect);
            }
        }

        private void ApplyCharacterEquipmentPositions(AtkUnitBase* character)
        {
            if ((!config.AdjustEquipmentPositions && !config.SoulstoneAboveOffhand) ||
                character == null || equipmentLayouts.ContainsKey((nint)character))
            {
                return;
            }

            var snapshot = new EquipmentLayoutSnapshot(character);
            equipmentLayouts[(nint)character] = snapshot;
            var applied = config.SoulstoneAboveOffhand
                ? MoveNode(snapshot, 61, 262f, -1f)
                  && MoveNode(snapshot, 46, 262f, 0f)
                  && MoveNode(snapshot, 32, 280f, 25f)
                : ShiftUp(snapshot, 50, 262f, -1f, [56, 57, 58, 59, 60, 61])
                  && ShiftUp(snapshot, 35, 262f, 0f, [41, 42, 43, 44, 45, 46])
                  && ShiftUp(snapshot, 21, 280f, 25f, [27, 28, 29, 30, 31, 32]);
            if (!applied)
            {
                RestoreEquipmentLayout(character);
            }
        }

        private void ApplyInspectEquipmentPositions(AtkUnitBase* inspect)
        {
            if ((!config.AdjustEquipmentPositions && !config.SoulstoneAboveOffhand) ||
                inspect == null || equipmentLayouts.ContainsKey((nint)inspect))
            {
                return;
            }

            var snapshot = new EquipmentLayoutSnapshot(inspect);
            equipmentLayouts[(nint)inspect] = snapshot;
            var applied = config.SoulstoneAboveOffhand
                ? MoveNode(snapshot, 54, 262f, -119f)
                  && MoveNode(snapshot, 68, 262f, -119f)
                : ShiftUp(snapshot, 43, 262f, -119f, [49, 50, 51, 52, 53, 54])
                  && ShiftUp(snapshot, 57, 262f, -119f, [63, 64, 65, 66, 67, 68]);
            if (!applied)
            {
                RestoreEquipmentLayout(inspect);
            }
        }

        private static bool MoveNode
        (
            EquipmentLayoutSnapshot snapshot,
            uint                    nodeID,
            float                   x,
            float                   y
        )
        {
            var node = snapshot.Addon->GetNodeById(nodeID);
            if (node == null)
            {
                return false;
            }

            snapshot.Capture(node);
            node->SetPositionFloat(x, y);
            return true;
        }

        private static bool ShiftUp
        (
            EquipmentLayoutSnapshot snapshot,
            uint                    firstNodeID,
            float                   firstNodeX,
            float                   firstNodeY,
            ReadOnlySpan<uint>      moveNodeIds
        )
        {
            var firstNode = snapshot.Addon->GetNodeById(firstNodeID);
            if (firstNode == null)
            {
                return false;
            }

            Span<nint> nodes = stackalloc nint[moveNodeIds.Length];
            for (var index = 0; index < moveNodeIds.Length; index++)
            {
                nodes[index] = (nint)snapshot.Addon->GetNodeById(moveNodeIds[index]);
                if (nodes[index] == nint.Zero)
                {
                    return false;
                }
            }

            snapshot.Capture(firstNode);
            var previousX = firstNode->X;
            var previousY = firstNode->Y;
            firstNode->SetPositionFloat(firstNodeX, firstNodeY);
            for (var index = 0; index < nodes.Length; index++)
            {
                var node = (AtkResNode*)nodes[index];
                snapshot.Capture(node);
                var nextX = node->X;
                var nextY = node->Y;
                node->SetPositionFloat(previousX, previousY);
                previousX = nextX;
                previousY = nextY;
            }

            return true;
        }

        private void RestoreEquipmentLayout(AtkUnitBase* targetAddon)
        {
            if (targetAddon == null || !equipmentLayouts.Remove((nint)targetAddon, out var snapshot))
            {
                return;
            }

            snapshot.Restore();
        }

        private void RestoreAllEquipmentLayouts()
        {
            while (equipmentLayouts.Count > 0)
            {
                using var enumerator = equipmentLayouts.GetEnumerator();
                enumerator.MoveNext();
                RestoreEquipmentLayout((AtkUnitBase*)enumerator.Current.Key);
            }
        }

        private void SetupGearSetList(AtkUnitBase* gearSetList)
        {
            if (gearSetList == null || !config.ShowGearSetReorderButtons)
            {
                RestoreGearSetList(gearSetList);
                return;
            }

            if (gearSetListAdjusted && adjustedGearSetList == gearSetList)
            {
                return;
            }

            RestoreGearSetList(adjustedGearSetList);
            var helpButton = gearSetList->GetNodeById(2);
            var countText = gearSetList->GetNodeById(10);
            var listNode = gearSetList->GetNodeById(7);
            if (listNode == null || gearSetList->WindowNode == null)
            {
                return;
            }

            ushort width;
            ushort height;
            gearSetList->GetSize(&width, &height, false);
            gearSetListSnapshot = new(
                width,
                height,
                (nint)helpButton,
                helpButton == null ? 0f : helpButton->X,
                (nint)countText,
                countText == null ? 0f : countText->X,
                (nint)listNode,
                listNode->Width);
            if (helpButton != null)
            {
                helpButton->SetPositionFloat(helpButton->X + GEAR_SET_REORDER_EXTRA_WIDTH, helpButton->Y);
            }

            if (countText != null)
            {
                countText->SetPositionFloat(countText->X + GEAR_SET_REORDER_EXTRA_WIDTH, countText->Y);
            }

            listNode->SetWidth((ushort)(listNode->Width + GEAR_SET_REORDER_EXTRA_WIDTH));
            ResizeGearSetList(gearSetList, (ushort)(width + GEAR_SET_REORDER_EXTRA_WIDTH), height);
            adjustedGearSetList = gearSetList;
            gearSetListAdjusted = true;
        }

        private void UpdateGearSetList(AtkUnitBase* gearSetList)
        {
            if (!config.ShowGearSetReorderButtons)
            {
                RestoreGearSetList(gearSetList);
            }
            else if (!gearSetListAdjusted || adjustedGearSetList != gearSetList)
            {
                SetupGearSetList(gearSetList);
            }
        }

        private void RestoreGearSetList(AtkUnitBase* gearSetList)
        {
            gearSetListController.Refresh();
            if (gearSetList == null || !gearSetListAdjusted || adjustedGearSetList != gearSetList)
            {
                return;
            }

            var listNode = (AtkResNode*)gearSetListSnapshot.ListNode;
            if (listNode != null)
            {
                listNode->SetWidth(gearSetListSnapshot.ListWidth);
            }

            ResizeGearSetList(gearSetList, gearSetListSnapshot.Width, gearSetListSnapshot.Height);
            var helpButton = (AtkResNode*)gearSetListSnapshot.HelpButton;
            if (helpButton != null)
            {
                helpButton->SetPositionFloat(gearSetListSnapshot.HelpButtonX, helpButton->Y);
            }

            var countText = (AtkResNode*)gearSetListSnapshot.CountText;
            if (countText != null)
            {
                countText->SetPositionFloat(gearSetListSnapshot.CountTextX, countText->Y);
            }

            adjustedGearSetList = null;
            gearSetListSnapshot = default;
            gearSetListAdjusted = false;
        }

        private static void ResizeGearSetList
        (
            AtkUnitBase* gearSetList,
            ushort       width,
            ushort       height
        )
        {
            var windowNode = gearSetList->WindowNode;
            if (windowNode == null)
            {
                return;
            }

            // 原生 AtkUnitBase::SetSize 递归子组件时按组件节点当前宽高与 UldManager.RootNodeWidth/Height 之差缩放内部节点，
            // 须先更新 WindowNode 宽高再调用 SetSize，窗口背景九宫格与关闭按钮才会同步适配。
            windowNode->SetWidth(width);
            windowNode->SetHeight(height);
            gearSetList->SetSize(width, height);

            if (gearSetList->WindowHeaderCollisionNode != null && width > 14)
            {
                gearSetList->WindowHeaderCollisionNode->SetWidth((ushort)(width - 14));
            }

            if (windowNode->Component != null)
            {
                windowNode->Component->UldManager.UpdateDrawNodeList();
            }

            gearSetList->UpdateCollisionNodeList(false);
        }

        private bool ResolveGearSetListItem
        (
            in  NativeListItemContext<AddonGearSetList> context,
            out GearSetListItemData                     data
        )
        {
            data = default;
            var renderer = context.Renderer;
            if (!config.ShowGearSetReorderButtons
                || context.Addon == null
                || renderer == null
                || renderer->OwnerNode == null)
            {
                return false;
            }

            var collisionNode = renderer->GetCollisionNodeById(16);
            var indexNode = context.GetTemplateNode<AtkTextNode>(1);
            if (collisionNode == null || indexNode == null)
            {
                return false;
            }

            var gearSetID = int.TryParse(indexNode->NodeText.ToString(), out var id)
                ? Math.Max(0, id - 1)
                : 0;
            data = new(gearSetID, context.ItemIndex, renderer->IsChecked, collisionNode->AtkResNode.Width);
            return true;
        }

        private GearSetReorderButtons CreateGearSetReorderButtons
        (
            in NativeListItemContext<AddonGearSetList> context,
            NativeListSlot                             slot
        )
        {
            if (!gearSetListAdjusted || adjustedGearSetList != (AtkUnitBase*)context.Addon)
            {
                SetupGearSetList((AtkUnitBase*)context.Addon);
            }

            var ownerNode = context.Renderer->OwnerNode;
            var collisionNode = context.Renderer->GetCollisionNodeById(16);
            var buttonX = collisionNode->AtkResNode.Width - GEAR_SET_REORDER_EXTRA_WIDTH - 6f;
            var buttons = new GearSetReorderButtons(ownerNode, buttonX);
            buttons.Attach(slot, context.Renderer);
            return buttons;
        }

        private void BindGearSetReorderButtons
        (
            in NativeListItemContext<AddonGearSetList> context,
            NativeListSlot                             slot,
            GearSetReorderButtons                      row,
            in GearSetListItemData                     data
        )
        {
            if (!gearSetListAdjusted || adjustedGearSetList != (AtkUnitBase*)context.Addon)
            {
                SetupGearSetList((AtkUnitBase*)context.Addon);
            }

            row.ApplyWidthReduction();
            row.Update(data.GearSetID, data.ItemIndex, data.IsChecked);
        }

        private static void ResetGearSetReorderButtons
        (
            AddonGearSetList*             addon,
            AtkComponentListItemRenderer* renderer,
            GearSetReorderButtons         row
        ) =>
            row.RestoreWidth();

        private void RestoreAll()
        {
            ClearInspectItemLevel();
            statusUI.Restore();
            RestoreReverseCharacterPanel(reversedCharacterAddon);
            RestoreGearSetList(adjustedGearSetList);
            RestoreAllEquipmentLayouts();
        }

        private readonly record struct GearSetListItemData
        (
            int    GearSetID,
            int    ItemIndex,
            bool   IsChecked,
            ushort CollisionWidth
        );

        private sealed unsafe class GearSetReorderButtons
        {
            private readonly AtkComponentNode*   ownerNode;
            private readonly ushort              originalWidth;
            private readonly CustomComponentNode container;
            private readonly ButtonNode          upButton;
            private readonly ButtonNode          downButton;
            private int                          gearSetID;
            private bool                         widthReduced;

            public GearSetReorderButtons
            (
                AtkComponentNode* ownerNode,
                float             x
            )
            {
                this.ownerNode = ownerNode;
                originalWidth  = ownerNode->AtkResNode.Width;
                container      = new()
                {
                    Size = new(GEAR_SET_REORDER_EXTRA_WIDTH - 4f, 28f),
                    Position = new(x, 0f)
                };
                upButton       = new()
                {
                    CircleIcon = CircleButtonIcon.UpArrow,
                    Size = new(GEAR_SET_REORDER_BUTTON_SIZE, GEAR_SET_REORDER_BUTTON_SIZE),
                    OnClick = MoveUp,
                    IsEnabled = false
                };
                downButton     = new()
                {
                    CircleIcon = CircleButtonIcon.DownArrow,
                    Size = new(GEAR_SET_REORDER_BUTTON_SIZE, GEAR_SET_REORDER_BUTTON_SIZE),
                    Position = new(28f, 0f),
                    OnClick = MoveDown,
                    IsEnabled = false
                };
                upButton.TextTooltip = OmniLoc.Get("Feature.BetterCharacterPanel.GearSet.MoveUp");
                downButton.TextTooltip = OmniLoc.Get("Feature.BetterCharacterPanel.GearSet.MoveDown");
                upButton.AttachNode(container);
                downButton.AttachNode(container);
            }

            public void Attach
            (
                NativeListSlot                slot,
                AtkComponentListItemRenderer* renderer
            ) =>
                slot.AttachNode(container, renderer, NodePosition.AsLastChild);

            public void Update
            (
                int  id,
                int  itemIndex,
                bool selected
            )
            {
                gearSetID          = id;
                upButton.IsEnabled = itemIndex > 0;
                var gearsetModule = RaptureGearsetModule.Instance();
                downButton.IsEnabled = gearsetModule != null && itemIndex < gearsetModule->NumGearsets - 1;
                container.IsVisible  = selected;
            }

            public void ApplyWidthReduction()
            {
                if (!widthReduced && ownerNode != null)
                {
                    ownerNode->AtkResNode.SetWidth((ushort)Math.Max(0, originalWidth - 60));
                    widthReduced = true;
                }
            }

            public void RestoreWidth()
            {
                if (widthReduced && ownerNode != null)
                {
                    ownerNode->AtkResNode.SetWidth(originalWidth);
                    widthReduced = false;
                }
            }

            private void MoveUp()
            {
                var agent = AgentGearSet.Instance();
                if (agent != null)
                {
                    agent->MoveSetUp(gearSetID);
                }
            }

            private void MoveDown()
            {
                var agent = AgentGearSet.Instance();
                if (agent != null)
                {
                    agent->MoveSetDown(gearSetID);
                }
            }
        }

        private sealed unsafe class EquipmentLayoutSnapshot(AtkUnitBase* addon)
        {
            private readonly List<NodePositionSnapshot> positions = [];

            public AtkUnitBase* Addon { get; } = addon;

            public void Capture(AtkResNode* node) => positions.Add(new((nint)node, node->X, node->Y));

            public void Restore()
            {
                for (var index = positions.Count - 1; index >= 0; index--)
                {
                    var position = positions[index];
                    ((AtkResNode*)position.Address)->SetPositionFloat(position.X, position.Y);
                }
            }
        }

        private readonly record struct NodePositionSnapshot
        (
            nint  Address,
            float X,
            float Y
        );

        private readonly record struct GearSetListSnapshot
        (
            ushort Width,
            ushort Height,
            nint   HelpButton,
            float  HelpButtonX,
            nint   CountText,
            float  CountTextX,
            nint   ListNode,
            ushort ListWidth
        );

        #region 常量

        private const string CHARACTER_STATUS_ADDON_NAME = "CharacterStatus";

        private const string CHARACTER_ADDON_NAME = "Character";

        private const string CHARACTER_INSPECT_ADDON_NAME = "CharacterInspect";

        private const string GEAR_SET_LIST_ADDON_NAME = "GearSetList";

        private const ushort GEAR_SET_REORDER_EXTRA_WIDTH = 56;

        private const float GEAR_SET_REORDER_BUTTON_SIZE = 32f;

        #endregion
    }

}
