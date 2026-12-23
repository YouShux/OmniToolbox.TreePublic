using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;
using OmniToolbox.Items;
using OmniToolbox.NativeUI;

namespace OmniToolbox.TreePublic;

public sealed partial class RealItemIcon
{
    internal sealed unsafe class RealItemIconNativeUI : IDisposable
    {
        private static readonly AddonEvent[] ObservedEvents =
        [
            AddonEvent.PostSetup,
            AddonEvent.PostRequestedUpdate,
            AddonEvent.PostRefresh,
            AddonEvent.PostDraw,
            AddonEvent.PreFinalize
        ];

        private readonly RealItemIconConfig                                   config;
        private readonly RealItemIconReplacementResolver                      resolver     = new();
        private readonly RealItemIconShopHandler                              shopHandler;
        private readonly RealItemIconInterfaceHandler                         interfaceHandler;
        private readonly RealItemIconInventoryIndex                           inventoryIndex;
        private readonly InventoryGridAddonHelper.InventoryGridVisitor        inventoryGridVisitor;
        private readonly InventoryGridAddonHelper.InventorySlotVisitor        inventorySlotVisitor;
        private readonly InventoryGridAddonHelper.InventorySlotItemResolver   inventoryItemResolver;
        private readonly AddonEventRegistry                                   addonEvents;
        private readonly Dictionary<nint, ReplacementEntry>                   replacements = [];
        private readonly List<nint>                                           keysToRemove = [];
        private readonly Dictionary<nint, Dictionary<nint, CachedIconTarget>> targetCaches = [];
        private bool                                                          activeInventoryScopeEnabled;
        private bool                                                          disposed;

        public RealItemIconNativeUI
        (
            RealItemIconConfig       config,
            IInventorySnapshotReader inventoryService
        )
        {
            this.config           = config;
            shopHandler           = new(config, resolver);
            interfaceHandler      = new(config, resolver);
            inventoryIndex        = new(inventoryService);
            inventoryGridVisitor  = ApplyToInventoryGrid;
            inventorySlotVisitor  = ApplyToInventorySlot;
            inventoryItemResolver = inventoryIndex.TryGetItemID;
            addonEvents           = new(DalamudServices.AddonLifecycle);
            try
            {
                shopHandler.Register(addonEvents);
                interfaceHandler.Register(addonEvents);

                var inventoryAddons = InventoryGridAddonHelper.InventoryAddonNames;
                for (var eventIndex = 0; eventIndex < ObservedEvents.Length; eventIndex++)
                {
                    var eventType = ObservedEvents[eventIndex];
                    addonEvents.Register(eventType, GLASSES_ADDON_NAME, OnAddon);
                    addonEvents.Register(eventType, ITEM_DETAIL_ADDON_NAME, OnAddon);
                    addonEvents.Register(eventType, SALVAGE_ADDON_NAME, OnAddon);
                    addonEvents.Register(eventType, SALVAGE_DIALOG_ADDON_NAME, OnAddon);
                    addonEvents.Register(eventType, REPAIR_ADDON_NAME, OnAddon);
                    addonEvents.Register(eventType, GC_SUPPLY_ADDON_NAME, OnAddon);
                    for (var addonIndex = 0; addonIndex < inventoryAddons.Length; addonIndex++)
                    {
                        addonEvents.Register(
                            eventType,
                            inventoryAddons[addonIndex],
                            OnAddon);
                    }
                }

                interfaceHandler.SyncOpenNumberArrays(forceRestore: false);
            }
            catch
            {
                addonEvents.Dispose();
                throw;
            }
        }

        public void OnConfigurationChanged()
        {
            RestoreAll();
            interfaceHandler.SyncOpenNumberArrays(forceRestore: !HasAnyGenericOverride);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            try
            {
                addonEvents.Dispose();
            }
            finally
            {
                interfaceHandler.SyncOpenNumberArrays(forceRestore: true);
                RestoreAll();
                keysToRemove.Clear();
            }
        }

        private bool HasAnyGenericOverride =>
            config.FacewearGlasses || config.Hairstyles || config.MountWhistles || config.EmoteBooks;

        private bool IsInventoryScopeEnabled(string addonName) =>
            addonName switch
            {
                _ when InventoryGridAddonHelper.IsInventoryGridAddon(addonName) => config.Inventory,
                "InventoryBuddy" or "InventoryBuddy2" => config.Saddlebag,
                _ when InventoryGridAddonHelper.IsRetainerGridAddon(addonName) ||
                       InventoryGridAddonHelper.IsRetainerInventoryParent(addonName) => config.Retainer,
                _ => false,
            };

        private void OnAddon
        (
            AddonEvent eventType,
            AddonArgs  args
        )
        {
            var addonAddress = args.Addon.Address;
            if (addonAddress == nint.Zero)
            {
                return;
            }

            if (eventType != AddonEvent.PostDraw)
            {
                if (targetCaches.TryGetValue(addonAddress, out var targets))
                {
                    targets.Clear();
                }
            }

            if (eventType == AddonEvent.PreFinalize)
            {
                ForgetAddon(addonAddress);
                return;
            }

            switch (args.AddonName)
            {
                case GLASSES_ADDON_NAME:
                    if (!config.TryonGlasses || !config.FacewearGlasses)
                    {
                        RestoreAddon(addonAddress);
                        return;
                    }

                    ApplyToGlassesAddon((AtkUnitBase*)addonAddress);
                    return;
                case ITEM_DETAIL_ADDON_NAME:
                    if (!config.ItemTooltip || !HasAnyGenericOverride)
                    {
                        RestoreAddon(addonAddress);
                        return;
                    }

                    ApplyToItemDetailAddon((AtkUnitBase*)addonAddress);
                    return;
                case SALVAGE_ADDON_NAME:
                    if (!config.Desynthesis)
                    {
                        RestoreAddon(addonAddress);
                        return;
                    }

                    ApplyToSalvageAddon((AtkUnitBase*)addonAddress);
                    return;
                case SALVAGE_DIALOG_ADDON_NAME:
                    if (!config.Desynthesis)
                    {
                        RestoreAddon(addonAddress);
                        return;
                    }

                    ApplyToSalvageDialogAddon((AtkUnitBase*)addonAddress);
                    return;
                case REPAIR_ADDON_NAME:
                    if (!config.Repair)
                    {
                        RestoreAddon(addonAddress);
                        return;
                    }

                    ApplyToRepairAddon((AtkUnitBase*)addonAddress);
                    return;
                case GC_SUPPLY_ADDON_NAME:
                    if (!config.GrandCompanySupply)
                    {
                        RestoreAddon(addonAddress);
                        return;
                    }

                    ApplyToGrandCompanySupplyAddon((AtkUnitBase*)addonAddress);
                    return;
                default:
                    ApplyToInventoryAddon((AtkUnitBase*)addonAddress, args.AddonName);
                    return;
            }
        }

        private void ApplyToItemDetailAddon(AtkUnitBase* addon)
        {
            var agent = AgentItemDetail.Instance();
            if (addon == null ||
                agent == null ||
                !resolver.TryGetEnabledByItemID(agent->ItemId, config, out var replacement))
            {
                RestoreAddon((nint)addon);
                return;
            }

            var primaryTarget = CreateTarget(TryGetIconComponent(addon, ITEM_DETAIL_ICON_NODE_ID));
            if (!primaryTarget.IsEmpty)
            {
                if (ApplyReplacement((nint)addon, primaryTarget, replacement.IconID, replacement.VanillaIconID))
                {
                    return;
                }

                RestoreTarget((nint)addon, primaryTarget);
            }

            var fallbackTarget = ResolveIconTarget((nint)addon, &addon->UldManager);
            if (!fallbackTarget.IsEmpty &&
                fallbackTarget.Address != primaryTarget.Address)
            {
                ApplyReplacement((nint)addon, fallbackTarget, replacement.IconID, replacement.VanillaIconID);
            }
        }

        private void ApplyToSalvageAddon(AtkUnitBase* addon)
        {
            var list = TryGetListComponent(addon, SALVAGE_LIST_NODE_ID);
            if (list == null || list->ItemRendererList == null)
            {
                RestoreAddon((nint)addon);
                return;
            }

            var selector = (AddonSalvageItemSelector*)addon;
            var rendererCount = GetRendererCount(list);
            var listLength = Math.Max(0, list->ListLength);
            for (var visibleIndex = 0; visibleIndex < rendererCount; visibleIndex++)
            {
                var renderer = list->ItemRendererList[visibleIndex].AtkComponentListItemRenderer;
                if (renderer == null)
                {
                    continue;
                }

                var target = GetRendererImageTarget(renderer, SALVAGE_ROW_ICON_NODE_ID);
                if (target.IsEmpty)
                {
                    continue;
                }

                var dataIndex = renderer->ListItemIndex;
                if (dataIndex < 0 || dataIndex >= listLength ||
                    (uint)dataIndex >= selector->ItemCount ||
                    dataIndex >= selector->Items.Length)
                {
                    RestoreTarget((nint)addon, target);
                    continue;
                }

                ref readonly var entry = ref selector->Items[dataIndex];
                if (!TryGetInventoryItem(entry.Inventory, entry.Slot, out var inventoryItem) ||
                    !resolver.TryResolveDisplayIcon(
                        inventoryItem->ItemId,
                        config,
                        out var iconID,
                        out _))
                {
                    RestoreTarget((nint)addon, target);
                    continue;
                }

                if (!ApplyReplacement((nint)addon, target, iconID, entry.IconId))
                {
                    RestoreTarget((nint)addon, target);
                }
            }
        }

        private void ApplyToSalvageDialogAddon(AtkUnitBase* addon)
        {
            var agent = AgentSalvage.Instance();
            var icon = TryGetIconComponent(addon, SALVAGE_DIALOG_ICON_NODE_ID);
            if (icon == null || agent == null || agent->DesynthItemSlot.ItemId == 0)
            {
                RestoreAddon((nint)addon);
                return;
            }

            var target = CreateTarget(icon);
            if (target.IsEmpty ||
                !resolver.TryResolveDisplayIcon(
                    agent->DesynthItemSlot.ItemId,
                    config,
                    out var iconID,
                    out var vanillaIconID))
            {
                RestoreTarget((nint)addon, target);
                return;
            }

            if (!ApplyReplacement((nint)addon, target, iconID, vanillaIconID))
            {
                RestoreTarget((nint)addon, target);
            }
        }

        private void ApplyToRepairAddon(AtkUnitBase* addon)
        {
            var list = TryGetListComponent(addon, REPAIR_LIST_NODE_ID);
            var agent = AgentRepair.Instance();
            if (list == null || list->ItemRendererList == null || agent == null)
            {
                RestoreAddon((nint)addon);
                return;
            }

            var rendererCount = GetRendererCount(list);
            var listLength = Math.Max(0, list->ListLength);
            var entryCount = Math.Min(Math.Max(0, agent->ShownRepairEntryAmount), agent->FilterItemRefs.Length);
            for (var visibleIndex = 0; visibleIndex < rendererCount; visibleIndex++)
            {
                var renderer = list->ItemRendererList[visibleIndex].AtkComponentListItemRenderer;
                if (renderer == null)
                {
                    continue;
                }

                var target = GetRendererImageTarget(renderer, REPAIR_ROW_ICON_NODE_ID);
                if (target.IsEmpty)
                {
                    continue;
                }

                var dataIndex = renderer->ListItemIndex;
                if (dataIndex < 0 || dataIndex >= listLength || dataIndex >= entryCount)
                {
                    RestoreTarget((nint)addon, target);
                    continue;
                }

                ref readonly var itemRef = ref agent->FilterItemRefs[dataIndex];
                if (itemRef.ItemId == 0 ||
                    !TryGetInventoryItem(itemRef.Container, itemRef.Slot, out var inventoryItem) ||
                    ItemUtil.GetBaseId(inventoryItem->ItemId).ItemId != ItemUtil.GetBaseId(itemRef.ItemId).ItemId ||
                    !resolver.TryResolveDisplayIcon(
                        inventoryItem->ItemId,
                        config,
                        out var iconID,
                        out _))
                {
                    RestoreTarget((nint)addon, target);
                    continue;
                }

                if (!ApplyReplacement((nint)addon, target, iconID))
                {
                    RestoreTarget((nint)addon, target);
                }
            }
        }

        private void ApplyToGrandCompanySupplyAddon(AtkUnitBase* addon)
        {
            var supplyAddon = (AddonGrandCompanySupplyList*)addon;
            if (supplyAddon == null)
            {
                return;
            }

            if (supplyAddon->SelectedTab == GC_EXPERT_DELIVERY_TAB_INDEX)
            {
                RestoreAddon((nint)addon);
                return;
            }

            var agent = AgentGrandCompanySupply.Instance();
            var list = TryGetListComponent(addon, GC_SUPPLY_LIST_NODE_ID);
            if (list == null || list->ItemRendererList == null || agent == null || agent->SupplyProvisioningData == null)
            {
                RestoreAddon((nint)addon);
                return;
            }

            var rendererCount = GetRendererCount(list);
            var listLength = Math.Max(0, list->ListLength);
            var isProvisioning = supplyAddon->SelectedTab == GC_PROVISIONING_TAB_INDEX;
            for (var visibleIndex = 0; visibleIndex < rendererCount; visibleIndex++)
            {
                var renderer = list->ItemRendererList[visibleIndex].AtkComponentListItemRenderer;
                if (renderer == null)
                {
                    continue;
                }

                var target = GetRendererImageTarget(renderer, GC_SUPPLY_ROW_ICON_NODE_ID);
                if (target.IsEmpty)
                {
                    continue;
                }

                var dataIndex = renderer->ListItemIndex;
                if (dataIndex < 0 || dataIndex >= listLength)
                {
                    RestoreTarget((nint)addon, target);
                    continue;
                }

                uint itemID = 0;
                uint originalIconID = 0;
                if (isProvisioning)
                {
                    if (dataIndex < agent->SupplyProvisioningData->ProvisioningData.Length)
                    {
                        ref readonly var entry = ref agent->SupplyProvisioningData->ProvisioningData[dataIndex];
                        itemID         = entry.ItemId;
                        originalIconID = entry.ItemCategoryIconId;
                    }
                }
                else if (dataIndex < agent->SupplyProvisioningData->SupplyData.Length)
                {
                    ref readonly var entry = ref agent->SupplyProvisioningData->SupplyData[dataIndex];
                    itemID         = entry.ItemId;
                    originalIconID = entry.ItemCategoryIconId;
                }

                if (itemID == 0 ||
                    !resolver.TryResolveDisplayIcon(
                        itemID,
                        config,
                        out var iconID,
                        out _))
                {
                    RestoreTarget((nint)addon, target);
                    continue;
                }

                if (!ApplyReplacement((nint)addon, target, iconID, originalIconID))
                {
                    RestoreTarget((nint)addon, target);
                }
            }
        }

        private static IconTarget GetRendererImageTarget
        (
            AtkComponentListItemRenderer* renderer,
            uint                          nodeID
        )
        {
            var node = renderer == null ? null : renderer->UldManager.SearchNodeById(nodeID);
            return node != null && node->Type == NodeType.Image
                ? CreateTarget((AtkImageNode*)node)
                : default;
        }

        private static AtkComponentList* TryGetListComponent
        (
            AtkUnitBase* addon,
            uint         nodeID
        ) =>
            (AtkComponentList*)TryGetComponent(addon, nodeID, ComponentType.List);

        private static AtkComponentIcon* TryGetIconComponent
        (
            AtkUnitBase* addon,
            uint         nodeID
        ) =>
            (AtkComponentIcon*)TryGetComponent(addon, nodeID, ComponentType.Icon);

        private static AtkComponentBase* TryGetComponent
        (
            AtkUnitBase*  addon,
            uint          nodeID,
            ComponentType expectedType
        )
        {
            var node = addon == null ? null : addon->GetNodeById(nodeID);
            var componentNode = node == null ? null : node->GetAsAtkComponentNode();
            var component = componentNode == null ? null : componentNode->Component;
            return component != null &&
                   component->UldManager.Objects != null &&
                   component->GetComponentType() == expectedType
                ? component
                : null;
        }

        private static int GetRendererCount(AtkComponentList* list) =>
            list == null || list->ItemRendererList == null
                ? 0
                : Math.Max(0, list->AllocatedItemRendererListLength);

        private static bool TryGetInventoryItem
        (
            InventoryType      containerType,
            int                slot,
            out InventoryItem* inventoryItem
        )
        {
            inventoryItem = null;
            if (containerType == InventoryType.Invalid || slot < 0)
            {
                return false;
            }

            var manager = InventoryManager.Instance();
            var container = manager == null ? null : manager->GetInventoryContainer(containerType);
            if (container == null || !container->IsLoaded || slot >= container->Size)
            {
                return false;
            }

            var item = container->GetInventorySlot(slot);
            if (item == null || item->ItemId == 0)
            {
                return false;
            }

            inventoryItem = item;
            return true;
        }

        private void ApplyToGlassesAddon(AtkUnitBase* addon)
        {
            var list = addon == null ? null : InventoryGridAddonHelper.FindFirstListComponent(&addon->UldManager);
            var listLength = list == null ? 0 : Math.Max(0, list->ListLength);
            var rendererCount = GetRendererCount(list);
            if (list == null || listLength <= 0 || rendererCount <= 0)
            {
                RestoreAddon((nint)addon);
                return;
            }

            for (var visibleIndex = 0; visibleIndex < rendererCount; visibleIndex++)
            {
                var renderer = list->ItemRendererList[visibleIndex].AtkComponentListItemRenderer;
                if (renderer == null)
                {
                    continue;
                }

                var target = ResolveIconTarget((nint)addon, &renderer->UldManager, renderer);
                if (target.IsEmpty)
                {
                    continue;
                }

                if (renderer->ListItemIndex >= listLength)
                {
                    RestoreTarget((nint)addon, target);
                    continue;
                }

                var glassesID = ResolveGlassesID(renderer, visibleIndex);
                if (glassesID == 0 || !resolver.TryGetByGlassesID(glassesID, out var replacement))
                {
                    RestoreTarget((nint)addon, target);
                    continue;
                }

                if (!ApplyReplacement((nint)addon, target, replacement.IconID, replacement.VanillaIconID))
                {
                    RestoreTarget((nint)addon, target);
                }
            }
        }

        private uint ResolveGlassesID
        (
            AtkComponentListItemRenderer* renderer,
            int                           visibleIndex
        )
        {
            if (renderer->ListItemIndex >= 0 &&
                resolver.TryGetByGlassesID((uint)(renderer->ListItemIndex + 1), out var byItemIndex))
            {
                return byItemIndex.GlassesID;
            }

            if (resolver.TryGetByGlassesID((uint)(visibleIndex + 1), out var byVisibleIndex))
            {
                return byVisibleIndex.GlassesID;
            }

            return TryFindGlassesIDInTextNodes(&renderer->UldManager, 0, out var glassesID)
                ? glassesID
                : 0;
        }

        private bool TryFindGlassesIDInTextNodes
        (
            AtkUldManager* uld,
            int            depth,
            out uint       glassesID
        )
        {
            glassesID = 0;
            if (uld == null || depth > MAX_NODE_DEPTH || uld->NodeList == null)
            {
                return false;
            }

            for (var index = 0; index < uld->NodeListCount; index++)
            {
                var node = uld->NodeList[index];
                if (node == null)
                {
                    continue;
                }

                if (node->Type == NodeType.Text &&
                    TryParseDigits(((AtkTextNode*)node)->NodeText.ToString(), out var parsed) &&
                    resolver.TryGetByGlassesID(parsed, out _))
                {
                    glassesID = parsed;
                    return true;
                }

                if (node->Type != NodeType.Component)
                {
                    continue;
                }

                var component = node->GetAsAtkComponentNode()->Component;
                if (component != null &&
                    TryFindGlassesIDInTextNodes(&component->UldManager, depth + 1, out glassesID))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryParseDigits
        (
            string   text,
            out uint value
        )
        {
            value = 0;
            var digitCount = 0;
            for (var index = 0; index < text.Length; index++)
            {
                if (text[index] is < '0' or > '9')
                {
                    continue;
                }

                digitCount++;
                if (digitCount > 6)
                {
                    value = 0;
                    return false;
                }

                value = value * 10 + (uint)(text[index] - '0');
            }

            return digitCount > 0 && value > 0;
        }

        private void ApplyToInventoryAddon
        (
            AtkUnitBase* addon,
            string       addonName
        )
        {
            if (addon == null)
            {
                return;
            }

            if (!InventoryGridAddonHelper.TryGetInventorySorter(addon, addonName, out var sorter))
            {
                RestoreAddon((nint)addon);
                return;
            }

            inventoryIndex.Refresh();
            InventoryGridAddonHelper.ForEachInventoryGrid(addon, addonName, sorter, inventoryGridVisitor);
        }

        private void ApplyToInventoryGrid
        (
            AtkUnitBase*           addon,
            string                 addonName,
            ItemOrderModuleSorter* sorter,
            int                    parentTab
        )
        {
            activeInventoryScopeEnabled = HasAnyGenericOverride && IsInventoryScopeEnabled(addonName);
            InventoryGridAddonHelper.ForEachInventorySlot(addon, addonName, sorter, parentTab, inventorySlotVisitor);
        }

        private void ApplyToInventorySlot
        (
            AtkUnitBase*           addon,
            string                 addonName,
            ItemOrderModuleSorter* sorter,
            int                    visibleSlot,
            int                    parentTab,
            ulong                  holderID,
            AtkComponentDragDrop*  dragDrop
        )
        {
            var target = CreateTarget(dragDrop);
            if (!InventoryGridAddonHelper.TryGetInventoryItemID(
                    addonName,
                    sorter,
                    visibleSlot,
                    parentTab,
                    holderID,
                    inventoryItemResolver,
                    out var itemID))
            {
                RestoreTarget((nint)addon, target);
                return;
            }

            if (!activeInventoryScopeEnabled || !resolver.TryGetEnabledByItemID(itemID, config, out var replacement))
            {
                RestoreTarget((nint)addon, target);
                if (resolver.TryGetAnyByItemID(itemID, out var disabledReplacement) &&
                    disabledReplacement.VanillaIconID != 0 &&
                    resolver.IsReplacementIcon(disabledReplacement, GetCurrentIconID(target)))
                {
                    LoadIcon(target, disabledReplacement.VanillaIconID);
                }

                return;
            }

            if (!ApplyReplacement((nint)addon, target, replacement.IconID, replacement.VanillaIconID))
            {
                RestoreTarget((nint)addon, target);
            }
        }

        private static IconTarget FindBestRendererIconTarget(AtkComponentListItemRenderer* renderer)
        {
            var best = default(IconTarget);
            var bestScore = int.MinValue;
            var firstTextX = FindFirstTextX(&renderer->UldManager, 0);
            if (renderer->DragDropComponent != null)
            {
                ConsiderTarget(
                    CreateTarget(renderer->DragDropComponent),
                    TargetSearch.Renderer,
                    firstTextX,
                    ref best,
                    ref bestScore);
            }

            FindBestTarget(
                &renderer->UldManager,
                TargetSearch.Renderer,
                firstTextX,
                0,
                ref best,
                ref bestScore);
            return best;
        }

        private static IconTarget FindBestDetailIconTarget(AtkUldManager* uld)
        {
            var best = default(IconTarget);
            var bestScore = int.MinValue;
            FindBestTarget(
                uld,
                TargetSearch.Detail,
                float.PositiveInfinity,
                0,
                ref best,
                ref bestScore);
            return best;
        }

        private IconTarget ResolveIconTarget
        (
            nint                          addonAddress,
            AtkUldManager*                uld,
            AtkComponentListItemRenderer* renderer = null
        )
        {
            if (!targetCaches.TryGetValue(addonAddress, out var targets))
            {
                targetCaches.Add(addonAddress, targets = []);
            }

            if (!targets.TryGetValue((nint)uld, out var cached))
            {
                targets.Add((nint)uld, cached = new());
            }

            var dragDrop = renderer is null ? null : renderer->DragDropComponent;
            var rendererTarget = CreateTarget(dragDrop);
            var rendererState = rendererTarget.IsEmpty
                ? default
                : CreateIconNodeState(rendererTarget.Node, (AtkComponentBase*)dragDrop, ComponentType.DragDrop, rendererTarget);
            var changed = !cached.Parsed || cached.RendererState != rendererState;
            var count = 0;
            CaptureIconNodes(uld, 0, cached.Nodes, ref count, ref changed);
            if (count < cached.Nodes.Count)
            {
                cached.Nodes.RemoveRange(count, cached.Nodes.Count - count);
                changed = true;
            }

            if (changed)
            {
                cached.Target        = renderer is null ? FindBestDetailIconTarget(uld) : FindBestRendererIconTarget(renderer);
                cached.RendererState = rendererState;
                cached.Parsed        = true;
            }

            return cached.Target;
        }

        private static void CaptureIconNodes
        (
            AtkUldManager*      uld,
            int                 depth,
            List<IconNodeState> nodes,
            ref int             count,
            ref bool            changed
        )
        {
            if (uld is null || depth > MAX_NODE_DEPTH || uld->NodeList is null)
            {
                return;
            }

            for (var index = 0; index < uld->NodeListCount; index++)
            {
                var node = uld->NodeList[index];
                if (node is null)
                {
                    continue;
                }

                var component = node->Type == NodeType.Component ? node->GetAsAtkComponentNode()->Component : null;
                var info = component is null ? null : (AtkUldComponentInfo*)component->UldManager.Objects;
                var componentType = info is null ? default : info->ComponentType;
                var target = default(IconTarget);
                if (node->Type == NodeType.Image)
                {
                    target = CreateTarget((AtkImageNode*)node);
                }
                else if (component is not null && componentType == ComponentType.Icon)
                {
                    target = CreateTarget((AtkComponentIcon*)component);
                }
                else if (component is not null && componentType == ComponentType.DragDrop)
                {
                    target = CreateTarget((AtkComponentDragDrop*)component);
                }

                var state = CreateIconNodeState(node, component, componentType, target);
                if (count == nodes.Count)
                {
                    nodes.Add(state);
                    changed = true;
                }
                else if (nodes[count] != state)
                {
                    nodes[count] = state;
                    changed      = true;
                }

                count++;
                if (component is not null)
                {
                    CaptureIconNodes(&component->UldManager, depth + 1, nodes, ref count, ref changed);
                }
            }
        }

        private static IconNodeState CreateIconNodeState
        (
            AtkResNode*       node,
            AtkComponentBase* component,
            ComponentType     componentType,
            IconTarget        target
        )
        {
            var anchor = target.IsEmpty ? node : target.Node;
            var text = node->Type == NodeType.Text ? (AtkTextNode*)node : null;
            var visible = (!target.IsEmpty || text is not null) && anchor->IsVisible();
            var hasContent = false;
            var width = 0f;
            var height = 0f;
            var x = 0f;
            if (visible)
            {
                hasContent = !target.IsEmpty
                    ? GetCurrentIconID(target) != 0
                    : text->NodeText.StringPtr.HasValue && *text->NodeText.StringPtr.Value != 0;
                if (hasContent)
                {
                    x = anchor->GetXFloat();
                    if (!target.IsEmpty)
                    {
                        width  = anchor->GetWidth();
                        height = anchor->GetHeight();
                    }
                }
            }

            return new(
                (nint)node,
                (nint)component,
                (nint)target.Icon,
                (nint)target.Node,
                node->Type,
                componentType,
                width,
                height,
                x,
                visible,
                hasContent);
        }

        private static void FindBestTarget
        (
            AtkUldManager* uld,
            TargetSearch   search,
            float          firstTextX,
            int            depth,
            ref IconTarget best,
            ref int        bestScore
        )
        {
            if (uld == null || depth > MAX_NODE_DEPTH || uld->NodeList == null)
            {
                return;
            }

            for (var index = 0; index < uld->NodeListCount; index++)
            {
                var node = uld->NodeList[index];
                if (node == null)
                {
                    continue;
                }

                if (node->Type == NodeType.Image)
                {
                    ConsiderTarget(
                        CreateTarget((AtkImageNode*)node),
                        search,
                        firstTextX,
                        ref best,
                        ref bestScore);
                }

                if (node->Type != NodeType.Component)
                {
                    continue;
                }

                var component = node->GetAsAtkComponentNode()->Component;
                if (component == null)
                {
                    continue;
                }

                var info = (AtkUldComponentInfo*)component->UldManager.Objects;
                if (info != null)
                {
                    if (info->ComponentType == ComponentType.DragDrop)
                    {
                        ConsiderTarget(
                            CreateTarget((AtkComponentDragDrop*)component),
                            search,
                            firstTextX,
                            ref best,
                            ref bestScore);
                    }
                    else if (info->ComponentType == ComponentType.Icon)
                    {
                        ConsiderTarget(
                            CreateTarget((AtkComponentIcon*)component),
                            search,
                            firstTextX,
                            ref best,
                            ref bestScore);
                    }
                }

                FindBestTarget(
                    &component->UldManager,
                    search,
                    firstTextX,
                    depth + 1,
                    ref best,
                    ref bestScore);
            }
        }

        private static void ConsiderTarget
        (
            IconTarget     candidate,
            TargetSearch   search,
            float          firstTextX,
            ref IconTarget best,
            ref int        bestScore
        )
        {
            var node = candidate.Node;
            if (candidate.IsEmpty || node == null || !node->IsVisible() || GetCurrentIconID(candidate) == 0)
            {
                return;
            }

            var width = node->GetWidth();
            var height = node->GetHeight();
            if (search == TargetSearch.Renderer)
            {
                if (width < 24 || height < 24 || width > 64 || height > 64 ||
                    !float.IsPositiveInfinity(firstTextX) && node->GetXFloat() >= firstTextX - 2f)
                {
                    return;
                }
            }
            else if (width < 16 || height < 16 || width > 96 || height > 96)
            {
                return;
            }

            var area = width * height;
            var score = search == TargetSearch.Renderer
                ? 1_000 + (candidate.Kind switch
                {
                    TargetKind.Icon => 300,
                    TargetKind.DragDrop => 260,
                    TargetKind.Image => 80,
                    _ => 0,
                })
                : candidate.Kind switch
                {
                    TargetKind.Icon => 200_000 + area,
                    TargetKind.DragDrop => 180_000 + area,
                    TargetKind.Image => area,
                    _ => int.MinValue,
                };
            if (search == TargetSearch.Renderer)
            {
                score -= (int)(Math.Abs(width - height) * 6f);
                score -= (int)(Math.Abs(area - 1_600f) / 12f);
                if (!float.IsPositiveInfinity(firstTextX))
                {
                    score += (int)Math.Clamp(firstTextX - node->GetXFloat(), 0f, 160f);
                }
            }

            if (score > bestScore)
            {
                best      = candidate;
                bestScore = score;
            }
        }

        private static float FindFirstTextX
        (
            AtkUldManager* uld,
            int            depth
        )
        {
            if (uld == null || depth > MAX_NODE_DEPTH || uld->NodeList == null)
            {
                return float.PositiveInfinity;
            }

            var firstTextX = float.PositiveInfinity;
            for (var index = 0; index < uld->NodeListCount; index++)
            {
                var node = uld->NodeList[index];
                if (node == null)
                {
                    continue;
                }

                if (node->Type == NodeType.Text &&
                    node->IsVisible() &&
                    ((AtkTextNode*)node)->NodeText.StringPtr.HasValue &&
                    *(((AtkTextNode*)node)->NodeText.StringPtr.Value) != 0)
                {
                    firstTextX = Math.Min(firstTextX, node->GetXFloat());
                }

                if (node->Type != NodeType.Component)
                {
                    continue;
                }

                var component = node->GetAsAtkComponentNode()->Component;
                if (component != null)
                {
                    firstTextX = Math.Min(
                        firstTextX,
                        FindFirstTextX(&component->UldManager, depth + 1));
                }
            }

            return firstTextX;
        }

        private bool ApplyReplacement
        (
            nint       addonAddress,
            IconTarget target,
            uint       replacementIconID,
            uint       vanillaIconID = 0
        )
        {
            if (target.IsEmpty || replacementIconID == 0)
            {
                return false;
            }

            var current = GetCurrentIconID(target);
            if (current == 0)
            {
                return false;
            }

            var original = vanillaIconID != 0 ? vanillaIconID : current;
            if (replacements.TryGetValue(target.Address, out var existing))
            {
                if (existing.AddonAddress == addonAddress && current == existing.ReplacementIconID)
                {
                    if (current == replacementIconID)
                    {
                        if (vanillaIconID != 0 && existing.OriginalIconID != original)
                        {
                            replacements[target.Address] = existing with { OriginalIconID = original };
                        }

                        return true;
                    }

                    if (vanillaIconID == 0)
                    {
                        original = existing.OriginalIconID;
                    }
                }
                else
                {
                    replacements.Remove(target.Address);
                }
            }

            if (current != replacementIconID && !LoadIcon(target, replacementIconID))
            {
                return false;
            }

            if (original != 0 && original != replacementIconID)
            {
                replacements[target.Address] = new(
                    addonAddress,
                    target.Kind,
                    target.Address,
                    (nint)target.Node,
                    original,
                    replacementIconID);
            }

            return true;
        }

        private void RestoreTarget
        (
            nint       addonAddress,
            IconTarget target
        )
        {
            if (target.IsEmpty || !replacements.Remove(target.Address, out var entry))
            {
                return;
            }

            if (entry.AddonAddress == addonAddress)
            {
                RestoreEntry(entry);
            }
        }

        private void RestoreAddon(nint addonAddress)
        {
            if (addonAddress == nint.Zero)
            {
                return;
            }

            targetCaches.Remove(addonAddress);
            keysToRemove.Clear();
            foreach (var pair in replacements)
            {
                if (pair.Value.AddonAddress == addonAddress)
                {
                    RestoreEntry(pair.Value);
                    keysToRemove.Add(pair.Key);
                }
            }

            RemoveReplacementKeys();
        }

        private void ForgetAddon(nint addonAddress)
        {
            targetCaches.Remove(addonAddress);
            keysToRemove.Clear();
            foreach (var pair in replacements)
            {
                if (pair.Value.AddonAddress == addonAddress)
                {
                    keysToRemove.Add(pair.Key);
                }
            }

            RemoveReplacementKeys();
        }

        private void RemoveReplacementKeys()
        {
            for (var index = 0; index < keysToRemove.Count; index++)
            {
                replacements.Remove(keysToRemove[index]);
            }

            keysToRemove.Clear();
        }

        private void RestoreAll()
        {
            targetCaches.Clear();
            foreach (var entry in replacements.Values)
            {
                RestoreEntry(entry);
            }

            replacements.Clear();
        }

        private static void RestoreEntry(ReplacementEntry entry)
        {
            var unitManager = RaptureAtkUnitManager.Instance();
            if (entry.NodeAddress == nint.Zero ||
                unitManager == null ||
                unitManager->GetAddonByNode((AtkResNode*)entry.NodeAddress) != (AtkUnitBase*)entry.AddonAddress)
            {
                return;
            }

            var target = CreateTarget(entry);
            if (GetCurrentIconID(target) == entry.ReplacementIconID)
            {
                LoadIcon(target, entry.OriginalIconID);
            }
        }

        private static IconTarget CreateTarget(AtkComponentDragDrop* dragDrop) =>
            dragDrop == null
                ? default
                : new(
                    TargetKind.DragDrop,
                    (nint)dragDrop,
                    InventoryGridAddonHelper.GetDragDropOverlayTarget(dragDrop),
                    dragDrop,
                    dragDrop->AtkComponentIcon,
                    null);

        private static IconTarget CreateTarget(AtkComponentIcon* icon) =>
            icon == null
                ? default
                : new(
                    TargetKind.Icon,
                    (nint)icon,
                    InventoryGridAddonHelper.GetIconOverlayTarget(icon),
                    null,
                    icon,
                    null);

        private static IconTarget CreateTarget(AtkImageNode* image) =>
            image == null
                ? default
                : new(
                    TargetKind.Image,
                    (nint)image,
                    &image->AtkResNode,
                    null,
                    null,
                    image);

        private static IconTarget CreateTarget(ReplacementEntry entry) =>
            entry.Kind switch
            {
                TargetKind.DragDrop => CreateTarget((AtkComponentDragDrop*)entry.TargetAddress),
                TargetKind.Icon => CreateTarget((AtkComponentIcon*)entry.TargetAddress),
                TargetKind.Image => CreateTarget((AtkImageNode*)entry.TargetAddress),
                _ => default,
            };

        private static uint GetCurrentIconID(IconTarget target)
        {
            if (target.Kind == TargetKind.DragDrop && target.DragDrop != null)
            {
                if (target.Icon != null && target.Icon->IconId > 0)
                {
                    return target.Icon->IconId;
                }

                var iconID = target.DragDrop->GetIconId();
                return iconID > 0 ? (uint)iconID : 0;
            }

            return target.Kind switch
            {
                TargetKind.Icon when target.Icon != null => target.Icon->IconId,
                TargetKind.Image when target.Image != null => GetImageIconID(target.Image),
                _ => 0,
            };
        }

        private static uint GetImageIconID(AtkImageNode* image)
        {
            if (image == null ||
                image->PartsList == null ||
                image->PartsList->Parts == null ||
                image->PartId >= image->PartsList->PartCount)
            {
                return 0;
            }

            var asset = image->PartsList->Parts[image->PartId].UldAsset;
            return asset != null &&
                   asset->AtkTexture.TextureType == TextureType.Resource &&
                   asset->AtkTexture.Resource != null
                ? asset->AtkTexture.Resource->IconId
                : 0;
        }

        private static bool LoadIcon
        (
            IconTarget target,
            uint       iconID
        )
        {
            if (iconID == 0)
            {
                return false;
            }

            switch (target.Kind)
            {
                case TargetKind.DragDrop when target.DragDrop != null:
                    var loaded = target.DragDrop->LoadIcon(iconID);
                    if (target.Icon != null)
                    {
                        loaded = target.Icon->LoadIcon(iconID) || loaded;
                        MarkIconDirty(target.Icon);
                    }

                    MarkDragDropDirty(target.DragDrop);
                    return loaded;
                case TargetKind.Icon when target.Icon != null:
                    if (!target.Icon->LoadIcon(iconID))
                    {
                        return false;
                    }

                    MarkIconDirty(target.Icon);
                    return true;
                case TargetKind.Image when target.Image != null:
                    if (target.Image->PartsList == null ||
                        target.Image->PartsList->Parts == null ||
                        target.Image->PartId >= target.Image->PartsList->PartCount)
                    {
                        return false;
                    }

                    var part = &target.Image->PartsList->Parts[target.Image->PartId];
                    if (part->UldAsset == null)
                    {
                        return false;
                    }

                    part->LoadIcon(iconID);
                    MarkNodeDirty(&target.Image->AtkResNode);
                    return true;
                default:
                    return false;
            }
        }

        private static void MarkDragDropDirty(AtkComponentDragDrop* dragDrop)
        {
            if (dragDrop->OwnerNode != null)
            {
                MarkNodeDirty(&dragDrop->OwnerNode->AtkResNode);
            }

            MarkIconDirty(dragDrop->AtkComponentIcon);
        }

        private static void MarkIconDirty(AtkComponentIcon* icon)
        {
            if (icon == null)
            {
                return;
            }

            if (icon->AtkComponentBase.OwnerNode != null)
            {
                MarkNodeDirty(&icon->AtkComponentBase.OwnerNode->AtkResNode);
            }

            MarkNodeDirty(icon->OuterResNode);
            MarkNodeDirty(icon->FrameContainer);
            MarkNodeDirty(icon->ComboBorder);
            MarkNodeDirty(icon->Frame);
            if (icon->IconImage != null)
            {
                MarkNodeDirty(&icon->IconImage->AtkResNode);
            }

            if (icon->FrameIcon != null)
            {
                MarkNodeDirty(&icon->FrameIcon->AtkResNode);
            }

            if (icon->QuantityText != null)
            {
                MarkNodeDirty(&icon->QuantityText->AtkResNode);
            }
        }

        private static void MarkNodeDirty(AtkResNode* node)
        {
            if (node != null)
            {
                node->DrawFlags |= 0x1;
            }
        }

        private readonly struct IconTarget
        {
            public IconTarget
            (
                TargetKind            kind,
                nint                  address,
                AtkResNode*           node,
                AtkComponentDragDrop* dragDrop,
                AtkComponentIcon*     icon,
                AtkImageNode*         image
            )
            {
                Kind     = kind;
                Address  = address;
                Node     = node;
                DragDrop = dragDrop;
                Icon     = icon;
                Image    = image;
            }

            public TargetKind Kind { get; }

            public nint Address { get; }

            public AtkResNode* Node { get; }

            public AtkComponentDragDrop* DragDrop { get; }

            public AtkComponentIcon* Icon { get; }

            public AtkImageNode* Image { get; }

            public bool IsEmpty => Kind == TargetKind.None || Address == nint.Zero || Node == null;
        }

        private sealed class CachedIconTarget
        {
            public readonly List<IconNodeState> Nodes = [];
            public IconTarget                   Target;
            public IconNodeState                RendererState;
            public bool                         Parsed;
        }

        private readonly record struct IconNodeState
        (
            nint          Address,
            nint          Component,
            nint          Icon,
            nint          TargetNode,
            NodeType      Type,
            ComponentType ComponentType,
            float         Width,
            float         Height,
            float         X,
            bool          Visible,
            bool          HasContent
        );

        private readonly record struct ReplacementEntry
        (
            nint       AddonAddress,
            TargetKind Kind,
            nint       TargetAddress,
            nint       NodeAddress,
            uint       OriginalIconID,
            uint       ReplacementIconID
        );

        private enum TargetKind
        {
            None,
            DragDrop,
            Icon,
            Image
        }

        private enum TargetSearch
        {
            Renderer,
            Detail
        }

        #region 常量

        private const string GLASSES_ADDON_NAME        = "TryonGlassesSelect";
        private const string ITEM_DETAIL_ADDON_NAME    = "ItemDetail";
        private const string SALVAGE_ADDON_NAME           = "SalvageItemSelector";
        private const string SALVAGE_DIALOG_ADDON_NAME    = "SalvageDialog";
        private const string REPAIR_ADDON_NAME            = "Repair";
        private const string GC_SUPPLY_ADDON_NAME         = "GrandCompanySupplyList";
        // 以下列表与图标节点 ID 均核对自客户端 ItemDetail.uld / Salvage.uld / SalvageDialog.uld / Repair.uld / GrandCompanySupplyList.uld。
        private const uint   ITEM_DETAIL_ICON_NODE_ID     = 32;
        private const uint   SALVAGE_LIST_NODE_ID         = 12;
        private const uint   SALVAGE_ROW_ICON_NODE_ID     = 2;
        private const uint   SALVAGE_DIALOG_ICON_NODE_ID  = 6;
        private const uint   REPAIR_LIST_NODE_ID          = 25;
        private const uint   REPAIR_ROW_ICON_NODE_ID      = 6;
        private const uint   GC_SUPPLY_LIST_NODE_ID       = 23;
        private const uint   GC_SUPPLY_ROW_ICON_NODE_ID   = 4;
        private const int    MAX_NODE_DEPTH            = 12;
        private const int    GC_PROVISIONING_TAB_INDEX = 1;
        private const int    GC_EXPERT_DELIVERY_TAB_INDEX = 2;

        #endregion
    }
}
