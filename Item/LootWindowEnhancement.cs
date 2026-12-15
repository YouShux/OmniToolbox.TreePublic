using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Textures;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.Exd;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Helpers;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Items;
using OmniToolbox.NativeUI;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class LootWindowEnhancement
(
    LootWindowEnhancement.Settings config,
    IInventorySnapshotReader       inventoryService
) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        PreviewImageURL =
            "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Item/LootWindowEnhancement-1.png"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "LootWindowEnhancementTitle",
            ["Description"] = "LootWindowEnhancementDescription",
            ["Feature.LootWindowEnhancement.Marker.Unobtainable"] = "Feature.LootWindowEnhancement.Marker.Unobtainable",
            ["Feature.LootWindowEnhancement.Marker.Unobtainable.Help"] = "Feature.LootWindowEnhancement.Marker.Unobtainable.Help",
            ["Feature.LootWindowEnhancement.Marker.Collected"] = "Feature.LootWindowEnhancement.Marker.Collected",
            ["Feature.LootWindowEnhancement.Marker.Collected.Help"] = "Feature.LootWindowEnhancement.Marker.Collected.Help",
            ["Feature.LootWindowEnhancement.Marker.Uncollected"] = "Feature.LootWindowEnhancement.Marker.Uncollected",
            ["Feature.LootWindowEnhancement.Marker.Uncollected.Help"] = "Feature.LootWindowEnhancement.Marker.Uncollected.Help",
            ["Feature.LootWindowEnhancement.Marker.OwnedInStorage"] = "Feature.LootWindowEnhancement.Marker.OwnedInStorage",
            ["Feature.LootWindowEnhancement.Marker.OwnedInStorage.Help"] = "Feature.LootWindowEnhancement.Marker.OwnedInStorage.Help",
            ["Feature.LootWindowEnhancement.AutoSelectNextItem"] = "Feature.LootWindowEnhancement.AutoSelectNextItem",
            ["Feature.LootWindowEnhancement.FadeLootNotification"] = "Feature.LootWindowEnhancement.FadeLootNotification",
            ["Feature.LootWindowEnhancement.NotificationFadePercent"] = "Feature.LootWindowEnhancement.NotificationFadePercent",
            ["Feature.LootWindowEnhancement.AutoOpenLootWindow"] = "Feature.LootWindowEnhancement.AutoOpenLootWindow"
        });

    private readonly Dictionary<nint, SlotOverlay> rendererOverlays = [];
    private readonly HashSet<nint>               seenRenderers    = [];
    private readonly HashSet<uint>               storedItemIDs    = [];
    private readonly HashSet<LootSlotKey>        seenUnrolledLoot = [];
    private AddonController<AddonNeedGreed>?     needGreedController;
    private AddonController?                     notificationController;
    private ISharedImmediateTexture?             recipeBookTexture;
    private ISharedImmediateTexture?             readyCheckTexture;
    private nint                                 attachedNeedGreedAddress;
    private long                                 cachedInventoryRevision = -1;
    private bool                                 pendingAutoOpen;

    protected override void OnStart(FeatureLifetime activation)
    {
        AbandonOverlayState();
        seenUnrolledLoot.Clear();
        pendingAutoOpen = false;

        var events = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        needGreedController = new AddonController<AddonNeedGreed>
        {
            AddonName             = NEED_GREED_ADDON,
            OnPostSetup           = OnNeedGreedSetup,
            OnPostRefresh         = OnNeedGreedRefresh,
            OnPostRequestedUpdate = OnNeedGreedRefresh,
            OnPreDraw             = OnNeedGreedRefresh,
            OnFinalize            = OnNeedGreedFinalize
        };
        notificationController = new AddonController
        {
            AddonName  = NOTIFICATION_LOOT_ADDON,
            OnPreDraw  = OnNotificationLootPreDraw,
            OnFinalize = OnNotificationLootFinalize
        };

        activation.OnStopping(() =>
        {
            events.Dispose();
            notificationController?.Disable();
            needGreedController?.Disable();
        });
        activation.Add(() =>
        {
            notificationController?.Dispose();
            notificationController = null;
            needGreedController?.Dispose();
            needGreedController = null;
            DisposeSlotOverlays(null);
            seenUnrolledLoot.Clear();
            pendingAutoOpen = false;
        });

        events.Register(AddonEvent.PostReceiveEvent, NEED_GREED_ADDON, OnNeedGreedReceiveEvent);
        needGreedController.Enable();
        notificationController.Enable();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        recipeBookTexture ??= DalamudServices.TextureProvider.GetFromGame(RECIPE_BOOK_HR_TEXTURE_PATH);
        readyCheckTexture ??= DalamudServices.TextureProvider.GetFromGame(READY_CHECK_HR_TEXTURE_PATH);
        var recipeHandle = recipeBookTexture.GetWrapOrDefault()?.Handle ?? default;
        var readyHandle = readyCheckTexture.GetWrapOrDefault()?.Handle ?? default;

        var changed = false;
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var itemGap = OmniTheme.Scale(6f);
        var helpGap = OmniTheme.Scale(4f);
        var sliderWidth = OmniTheme.Scale(110f);
        var frameHeight = ImGui.GetFrameHeight();
        var iconHeight = OmniTheme.Scale(17f);

        var autoOpenLabel = OmniLoc.Get(this, "Feature.LootWindowEnhancement.AutoOpenLootWindow");
        var autoSelectLabel = OmniLoc.Get(this, "Feature.LootWindowEnhancement.AutoSelectNextItem");
        var fadeNotifyLabel = OmniLoc.Get(this, "Feature.LootWindowEnhancement.FadeLootNotification");
        var fadePercentLabel = OmniLoc.Get(this, "Feature.LootWindowEnhancement.NotificationFadePercent");

        var unobtainableLabel = OmniLoc.Get(this, "Feature.LootWindowEnhancement.Marker.Unobtainable");
        var collectedLabel = OmniLoc.Get(this, "Feature.LootWindowEnhancement.Marker.Collected");
        var uncollectedLabel = OmniLoc.Get(this, "Feature.LootWindowEnhancement.Marker.Uncollected");
        var storageLabel = OmniLoc.Get(this, "Feature.LootWindowEnhancement.Marker.OwnedInStorage");

        using var table = OmniControls.SettingsTable(
            "##lootWindowEnhancementSettings",
            [
                OmniControls.MeasureCheckbox(autoOpenLabel),
                OmniControls.MeasureCheckbox(autoSelectLabel),
                OmniControls.MeasureCheckbox(fadeNotifyLabel),
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(fadePercentLabel), new Vector2(sliderWidth, frameHeight)], spacing),
                MeasureMarkerOption(unobtainableLabel, MarkerSpecs[0], iconHeight, itemGap, helpGap),
                MeasureMarkerOption(collectedLabel, MarkerSpecs[1], iconHeight, itemGap, helpGap),
                MeasureMarkerOption(uncollectedLabel, MarkerSpecs[2], iconHeight, itemGap, helpGap),
                MeasureMarkerOption(storageLabel, MarkerSpecs[3], iconHeight, itemGap, helpGap)
            ],
            ["##lootCol1", "##lootCol2", "##lootCol3", "##lootCol4"],
            columnsPerRow: 4,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
        if (!table)
            return false;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{autoOpenLabel}##lootAutoOpen", ref config.AutoOpenLootWindow);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{autoSelectLabel}##lootSelectNext", ref config.AutoSelectNextItem);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{fadeNotifyLabel}##lootFadeNotify", ref config.FadeLootNotification);

        ImGui.TableNextColumn();
        using (ImRaii.Disabled(!config.FadeLootNotification))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(fadePercentLabel);
            OmniControls.SameLineOrWrap(sliderWidth, spacing);
            var fadePercent = (int)MathF.Round(ClampFadePercent(config.NotificationFadePercent) * 100f);
            if (OmniControls.SliderInt("##lootFadePercent", ref fadePercent, 0, MAX_FADE_PERCENT_INT, "%d%%", sliderWidth))
                config.NotificationFadePercent = ClampFadePercent(fadePercent / 100f);
            changed |= ImGui.IsItemDeactivatedAfterEdit();
        }

        changed |= DrawMarkerOption(
            "lootMarkUnobtainable",
            unobtainableLabel,
            OmniLoc.Get(this, "Feature.LootWindowEnhancement.Marker.Unobtainable.Help"),
            MarkerSpecs[0],
            recipeHandle,
            readyHandle,
            iconHeight,
            itemGap,
            helpGap,
            ref config.MarkUnobtainable);
        changed |= DrawMarkerOption(
            "lootMarkCollected",
            collectedLabel,
            OmniLoc.Get(this, "Feature.LootWindowEnhancement.Marker.Collected.Help"),
            MarkerSpecs[1],
            recipeHandle,
            readyHandle,
            iconHeight,
            itemGap,
            helpGap,
            ref config.MarkCollected);
        changed |= DrawMarkerOption(
            "lootMarkUncollected",
            uncollectedLabel,
            OmniLoc.Get(this, "Feature.LootWindowEnhancement.Marker.Uncollected.Help"),
            MarkerSpecs[2],
            recipeHandle,
            readyHandle,
            iconHeight,
            itemGap,
            helpGap,
            ref config.MarkUncollected);
        changed |= DrawMarkerOption(
            "lootMarkStorage",
            storageLabel,
            OmniLoc.Get(this, "Feature.LootWindowEnhancement.Marker.OwnedInStorage.Help"),
            MarkerSpecs[3],
            recipeHandle,
            readyHandle,
            iconHeight,
            itemGap,
            helpGap,
            ref config.MarkOwnedInStorage);

        if (changed && IsEnabled)
        {
            if (AddonHelper.TryGetByName(NEED_GREED_ADDON, out AddonNeedGreed* needGreed) && needGreed->IsReady)
                UpdateNeedGreedOverlays(needGreed);
            if (AddonHelper.TryGetByName(NOTIFICATION_LOOT_ADDON, out AtkUnitBase* notify) && notify->IsReady)
                UpdateNotificationLoot(notify);
        }

        return changed;
    }

    public override bool ResetSettings()
    {
        var defaults = new Settings();
        if (config.MarkUnobtainable == defaults.MarkUnobtainable &&
            config.MarkCollected == defaults.MarkCollected &&
            config.MarkUncollected == defaults.MarkUncollected &&
            config.MarkOwnedInStorage == defaults.MarkOwnedInStorage &&
            config.AutoSelectNextItem == defaults.AutoSelectNextItem &&
            config.FadeLootNotification == defaults.FadeLootNotification &&
            MathF.Abs(config.NotificationFadePercent - defaults.NotificationFadePercent) < 0.001f &&
            config.AutoOpenLootWindow == defaults.AutoOpenLootWindow)
            return false;

        config.MarkUnobtainable        = defaults.MarkUnobtainable;
        config.MarkCollected           = defaults.MarkCollected;
        config.MarkUncollected         = defaults.MarkUncollected;
        config.MarkOwnedInStorage      = defaults.MarkOwnedInStorage;
        config.AutoSelectNextItem      = defaults.AutoSelectNextItem;
        config.FadeLootNotification    = defaults.FadeLootNotification;
        config.NotificationFadePercent = defaults.NotificationFadePercent;
        config.AutoOpenLootWindow      = defaults.AutoOpenLootWindow;
        if (IsEnabled)
        {
            if (AddonHelper.TryGetByName(NEED_GREED_ADDON, out AddonNeedGreed* needGreed) && needGreed->IsReady)
                UpdateNeedGreedOverlays(needGreed);
            if (AddonHelper.TryGetByName(NOTIFICATION_LOOT_ADDON, out AtkUnitBase* notify) && notify->IsReady)
                UpdateNotificationLoot(notify);
        }
        return true;
    }

    private static Vector2 MeasureMarkerOption
    (
        string           label,
        MarkerVisualSpec spec,
        float            iconHeight,
        float            itemGap,
        float            helpGap
    )
    {
        var checkboxSize = OmniControls.MeasureCheckbox(label);
        var iconWidth = MathF.Round(iconHeight * spec.TextureSize.X / spec.TextureSize.Y);
        var helpSize = OmniControls.HelpIconSize();
        return new(
            checkboxSize.X + itemGap + iconWidth + helpGap + helpSize.X,
            MathF.Max(checkboxSize.Y, MathF.Max(iconHeight, helpSize.Y)));
    }

    private static bool DrawMarkerOption
    (
        string           id,
        string           label,
        string           tooltip,
        MarkerVisualSpec spec,
        ImTextureID      recipeHandle,
        ImTextureID      readyHandle,
        float            iconHeight,
        float            itemGap,
        float            helpGap,
        ref bool         value
    )
    {
        ImGui.TableNextColumn();
        var changed = OmniControls.Checkbox($"{label}##{id}", ref value);
        var handle = spec.UsesReadyCheck ? readyHandle : recipeHandle;
        var iconWidth = MathF.Round(iconHeight * spec.TextureSize.X / spec.TextureSize.Y);
        var frameHeight = ImGui.GetFrameHeight();
        var helpWidth = OmniControls.HelpIconSize().X;
        var trailingWidth = (handle != nint.Zero ? iconWidth + helpGap : 0f) + helpWidth;

        OmniControls.SameLineOrWrap(trailingWidth, itemGap);
        if (handle != nint.Zero)
        {
            var origin = ImGui.GetCursorScreenPos();
            var iconMin = new Vector2(MathF.Floor(origin.X), MathF.Floor(origin.Y + (frameHeight - iconHeight) * 0.5f));
            ImGui.GetWindowDrawList().AddImage(handle, iconMin, iconMin + new Vector2(iconWidth, iconHeight), spec.Uv0, spec.Uv1);
            ImGui.Dummy(new Vector2(iconWidth, frameHeight));
            OmniControls.HelpTooltip(tooltip);
            ImGui.SameLine(0f, helpGap);
        }

        OmniControls.HelpIcon(tooltip, referenceText: label);
        return changed;
    }

    private void OnNeedGreedSetup(AddonNeedGreed* addon)
    {
        UpdateNeedGreedOverlays(addon);
        if (config.AutoSelectNextItem)
            SelectFirstUnrolledItem(addon);
    }

    private void OnNeedGreedRefresh(AddonNeedGreed* addon) => UpdateNeedGreedOverlays(addon);

    private void OnNeedGreedFinalize(AddonNeedGreed* addon)
    {
        if (attachedNeedGreedAddress == (nint)addon)
            DisposeSlotOverlays(addon);
    }

    private void OnNeedGreedReceiveEvent
    (
        AddonEvent _,
        AddonArgs  args
    )
    {
        if (!config.AutoSelectNextItem || args is not AddonReceiveEventArgs eventArgs)
            return;

        if ((AtkEventType)eventArgs.AtkEventType != AtkEventType.ButtonClick)
            return;

        var addon = (AddonNeedGreed*)eventArgs.Addon.Address;
        if (addon == null || addon->NumItems <= 1)
            return;

        var button = (LootButtonType)eventArgs.EventParam;
        var selected = addon->SelectedItemIndex;
        if (selected < 0 || selected >= addon->Items.Length)
            return;

        var shouldAdvance = button switch
        {
            LootButtonType.Need or LootButtonType.Greed => true,
            LootButtonType.Pass                         => addon->Items[selected] is { Roll: 0, ItemId: not 0 },
            _                                           => false
        };

        if (!shouldAdvance)
            return;

        var count = Math.Min(addon->NumItems, addon->Items.Length);
        for (var offset = 1; offset < count; offset++)
        {
            var candidate = (selected + offset) % count;
            if (addon->Items[candidate] is { Roll: 0, ItemId: not 0 })
            {
                SelectLootItem(addon, candidate);
                break;
            }
        }
    }

    private void OnNotificationLootPreDraw(AtkUnitBase* addon)
    {
        UpdateNotificationLoot(addon);
        if (config.AutoOpenLootWindow)
            TryAutoOpenLootWindow();
    }

    private void OnNotificationLootFinalize(AtkUnitBase* addon)
    {
        if (addon != null && addon->RootNode != null)
            addon->RootNode->SetAlpha(byte.MaxValue);
        seenUnrolledLoot.Clear();
        pendingAutoOpen = false;
    }

    private void UpdateNeedGreedOverlays(AddonNeedGreed* addon)
    {
        if (addon == null)
            return;

        var address = (nint)addon;
        if (attachedNeedGreedAddress != nint.Zero && attachedNeedGreedAddress != address)
            AbandonOverlayState();
        attachedNeedGreedAddress = address;

        var listComponent = addon->GetComponentListById(LOOT_LIST_NODE_ID);
        if (listComponent == null)
            return;

        if (config.MarkOwnedInStorage)
            EnsureStoredItemsCache();

        var itemSheet = DalamudServices.DataManager.GetExcelSheet<Item>();
        var slotCount = Math.Min(addon->Items.Length, MAX_LOOT_SLOTS);
        seenRenderers.Clear();

        for (var index = 0; index < slotCount; index++)
        {
            var renderer = listComponent->GetItemRenderer(index);
            if (renderer == null)
                continue;

            var rendererAddress = (nint)renderer;
            seenRenderers.Add(rendererAddress);

            var anchorNode = renderer->UldManager.SearchNodeById(SLOT_ANCHOR_NODE_ID);
            if (anchorNode == null)
                continue;

            ref var itemInfo = ref addon->Items[index];
            var marker = itemInfo.ItemId != 0 && itemSheet != null
                ? EvaluateItemMarker(itemInfo.ItemId, itemSheet)
                : LootMarkerKind.None;

            UpdateSlotOverlay(renderer, anchorNode, marker);
        }

        foreach (var (rendererAddress, slot) in rendererOverlays)
        {
            if (seenRenderers.Contains(rendererAddress))
                continue;

            if (slot.AppliedKind != LootMarkerKind.None)
            {
                SetNodeVisible(slot.BadgeNode, false);
                slot.AppliedKind = LootMarkerKind.None;
            }
        }
    }

    private LootMarkerKind EvaluateItemMarker
    (
        uint                          rawItemID,
        Lumina.Excel.ExcelSheet<Item> itemSheet
    )
    {
        var baseID = ItemUtil.GetBaseId(rawItemID).ItemId;
        var itemData = itemSheet.GetRowOrDefault(baseID);
        if (itemData is not { } item)
            return LootMarkerKind.None;

        var isUnlockable = TryGetCollectibleUnlockState(baseID, item, out var isUnlocked);
        var isInStandardInventory = PlayerHasInStandardInventory(baseID);
        var isUnobtainable =
            (item.IsUnique && isInStandardInventory) ||
            (item.ItemUICategory.RowId == MINION_UI_CATEGORY && isUnlocked) ||
            (item.ItemUICategory.RowId == MOUNT_UI_CATEGORY && item.ItemSortCategory.RowId == MOUNT_SORT_CATEGORY && isUnlocked);

        if (isUnobtainable && config.MarkUnobtainable)
            return LootMarkerKind.Unobtainable;

        if (isUnlockable)
        {
            if (isUnlocked && config.MarkCollected)
                return LootMarkerKind.Collected;

            if (!isUnlocked && config.MarkUncollected)
                return LootMarkerKind.Uncollected;
        }

        if (config.MarkOwnedInStorage && (isInStandardInventory || storedItemIDs.Contains(baseID)))
            return LootMarkerKind.OwnedInStorage;

        return LootMarkerKind.None;
    }

    private void UpdateSlotOverlay
    (
        AtkComponentListItemRenderer* renderer,
        AtkResNode*                   anchorNode,
        LootMarkerKind                marker
    )
    {
        var rendererAddress = (nint)renderer;
        if (!rendererOverlays.TryGetValue(rendererAddress, out var slot))
        {
            if (marker == LootMarkerKind.None)
                return;

            slot = new SlotOverlay();
            rendererOverlays.Add(rendererAddress, slot);
        }
        else if (slot.AnchorAddress != nint.Zero && slot.AnchorAddress != (nint)anchorNode)
        {
            NativeNodeDetach.DetachAndDispose(slot.BadgeNode);
            renderer->UldManager.UpdateDrawNodeList();
            slot.AnchorAddress = nint.Zero;
            slot.BadgeNode     = null;
            slot.AppliedKind   = LootMarkerKind.None;
        }

        if (slot.AppliedKind == marker &&
            (marker == LootMarkerKind.None || (slot.AnchorAddress == (nint)anchorNode && slot.BadgeNode is not null)))
            return;

        if (marker == LootMarkerKind.None)
        {
            SetNodeVisible(slot.BadgeNode, false);
            slot.AppliedKind = LootMarkerKind.None;
            return;
        }

        slot.AnchorAddress = (nint)anchorNode;
        if (slot.BadgeNode is null)
        {
            slot.BadgeNode = CreateBadgeNode();
            slot.BadgeNode.AttachNode(anchorNode, NodePosition.AfterTarget);
            // ListItemRenderer 内部节点树根节点的 ParentNode 为空，须显式重建其 UldManager 绘制列表。
            renderer->UldManager.UpdateDrawNodeList();
        }

        var spec = MarkerSpecs[(int)marker - 1];
        var badge = slot.BadgeNode;
        badge.PartID    = spec.PartID;
        badge.Size      = spec.DisplaySize;
        badge.Position  = spec.DisplayPosition;
        badge.IsVisible = true;
        badge.Node->AtkResNode.DrawFlags |= 1;

        slot.AppliedKind = marker;
    }

    private void UpdateNotificationLoot(AtkUnitBase* addon)
    {
        if (addon == null || addon->RootNode == null)
            return;

        if (!config.FadeLootNotification)
        {
            if (addon->RootNode->Color.A != byte.MaxValue)
                addon->RootNode->SetAlpha(byte.MaxValue);
            return;
        }

        var alpha = AreAllLootItemsRolled()
            ? (byte)Math.Clamp((int)MathF.Round(byte.MaxValue * (1f - ClampFadePercent(config.NotificationFadePercent))), 16, byte.MaxValue)
            : byte.MaxValue;
        if (addon->RootNode->Color.A != alpha)
            addon->RootNode->SetAlpha(alpha);
    }

    private void TryAutoOpenLootWindow()
    {
        var loot = Loot.Instance();
        if (loot == null)
            return;

        var hasNewUnrolled = false;
        foreach (ref var item in loot->Items)
        {
            if (item.ItemId == 0 || item.RollState is not (RollState.UpToNeed or RollState.UpToGreed or RollState.UpToPass))
                continue;

            var key = new LootSlotKey(item.ChestObjectId, item.ChestItemIndex, item.ItemId);
            if (seenUnrolledLoot.Add(key))
                hasNewUnrolled = true;
        }

        if (hasNewUnrolled)
            pendingAutoOpen = true;

        if (!pendingAutoOpen || IsCutsceneActive())
            return;

        pendingAutoOpen = false;
        if (AddonHelper.TryGetByName(NEED_GREED_ADDON, out AtkUnitBase* existing) && existing->IsVisible)
            return;

        if (!AddonHelper.TryGetByName(NOTIFICATION_ADDON, out AtkUnitBase* notification) || !notification->IsReady)
            return;

        var values = stackalloc AtkValue[2];
        values[0].SetInt(0);
        values[1].SetInt(2);
        notification->FireCallback(2, values, false);
    }

    private void EnsureStoredItemsCache()
    {
        var revision = inventoryService.GetSnapshotRevision();
        if (revision == cachedInventoryRevision)
            return;

        cachedInventoryRevision = revision;
        storedItemIDs.Clear();
        foreach (var entry in inventoryService.GetItemsSnapshot())
        {
            if ((entry.Location & StoredLocationsMask) != 0)
                storedItemIDs.Add(ItemUtil.GetBaseId(entry.ItemID).ItemId);
        }
    }

    private void DisposeSlotOverlays(AddonNeedGreed* liveAddon)
    {
        foreach (var (rendererAddress, slot) in rendererOverlays)
        {
            NativeNodeDetach.DetachAndDispose(slot.BadgeNode);
            if (liveAddon != null && rendererAddress != nint.Zero)
                ((AtkComponentListItemRenderer*)rendererAddress)->UldManager.UpdateDrawNodeList();
        }

        rendererOverlays.Clear();
        seenRenderers.Clear();
        attachedNeedGreedAddress = nint.Zero;
    }

    private void AbandonOverlayState()
    {
        rendererOverlays.Clear();
        seenRenderers.Clear();
        attachedNeedGreedAddress = nint.Zero;
    }

    private static void SetNodeVisible
    (
        ImageNode? node,
        bool       visible
    )
    {
        if (node is null || node.IsVisible == visible)
            return;

        node.IsVisible = visible;
        node.Node->AtkResNode.DrawFlags |= 1;
    }

    private static ImageNode CreateBadgeNode()
    {
        var node = new ImageNode
        {
            WrapMode  = WrapMode.Stretch,
            IsVisible = false
        };
        for (var index = 0; index < MarkerSpecs.Length; index++)
        {
            var spec = MarkerSpecs[index];
            node.AddPart(new Part
            {
                ID                 = spec.PartID,
                TexturePath        = spec.UsesReadyCheck ? READY_CHECK_TEXTURE_PATH : RECIPE_BOOK_TEXTURE_PATH,
                TextureCoordinates = spec.TextureCoordinates,
                Size               = spec.TextureSize
            });
        }

        node.RemoveNodeFlags(NodeFlags.RespondToMouse, NodeFlags.EmitsEvents, NodeFlags.HasCollision);
        return node;
    }

    private static void SelectFirstUnrolledItem(AddonNeedGreed* addon)
    {
        var count = Math.Min(addon->NumItems, addon->Items.Length);
        for (var index = 0; index < count; index++)
        {
            if (addon->Items[index] is { Roll: 0, ItemId: not 0 })
            {
                SelectLootItem(addon, index);
                break;
            }
        }
    }

    private static void SelectLootItem
    (
        AddonNeedGreed* addon,
        int             index
    )
    {
        var eventData = new AtkEventData();
        eventData.ListItemData.SelectedIndex = index;
        addon->ReceiveEvent(AtkEventType.ListItemClick, 0, null, &eventData);
    }

    private static bool AreAllLootItemsRolled()
    {
        var loot = Loot.Instance();
        if (loot == null)
            return false;

        foreach (ref var item in loot->Items)
        {
            if (item.ItemId != 0 && item.RollState != RollState.Rolled)
                return false;
        }

        return true;
    }

    private static bool PlayerHasInStandardInventory(uint baseItemID)
    {
        var manager = InventoryManager.Instance();
        return manager != null &&
               (manager->GetInventoryItemCount(baseItemID, false, true, true) > 0 ||
                manager->GetInventoryItemCount(baseItemID, true, true, true) > 0);
    }

    private static bool TryGetCollectibleUnlockState
    (
        uint     baseItemID,
        Item     item,
        out bool isUnlocked
    )
    {
        isUnlocked = false;
        if (!CollectibleItemActions.IsItemUnlockable(item))
            return false;

        if (DalamudServices.UnlockState.IsItemUnlockable(item))
        {
            isUnlocked = DalamudServices.UnlockState.IsItemUnlocked(item);
            return true;
        }

        var uiState = UIState.Instance();
        var exdItem = ExdModule.GetItemRowById(baseItemID);
        if (uiState == null || exdItem == null)
            return false;

        var nativeState = uiState->IsItemActionUnlocked(exdItem);
        if (nativeState is not (1 or 2))
            return false;

        isUnlocked = nativeState == 1;
        return true;
    }

    private static bool IsCutsceneActive()
        => DalamudServices.Condition[ConditionFlag.WatchingCutscene] ||
           DalamudServices.Condition[ConditionFlag.WatchingCutscene78] ||
           DalamudServices.Condition[ConditionFlag.OccupiedInCutSceneEvent];

    private static float ClampFadePercent(float value)
        => float.IsFinite(value) ? Math.Clamp(value, 0f, MAX_FADE_PERCENT) : 0.5f;

    public sealed class Settings
    {
        public bool MarkUnobtainable = true;

        public bool MarkCollected = true;

        public bool MarkUncollected = true;

        public bool MarkOwnedInStorage = true;

        public bool AutoSelectNextItem = true;

        public bool FadeLootNotification = true;

        public float NotificationFadePercent = 0.5f;

        public bool AutoOpenLootWindow;
    }

    private enum LootMarkerKind
    {
        None           = 0,
        Unobtainable   = 1,
        Collected      = 2,
        Uncollected    = 3,
        OwnedInStorage = 4
    }

    private enum LootButtonType : uint
    {
        Need  = 0,
        Greed = 1,
        Pass  = 2
    }

    private readonly record struct MarkerVisualSpec
    (
        uint    PartID,
        bool    UsesReadyCheck,
        Vector2 TextureCoordinates,
        Vector2 TextureSize,
        Vector2 DisplaySize,
        Vector2 DisplayPosition,
        Vector2 Uv0,
        Vector2 Uv1
    );

    private sealed class SlotOverlay
    {
        public nint           AnchorAddress;
        public ImageNode?     BadgeNode;
        public LootMarkerKind AppliedKind;
    }

    private readonly record struct LootSlotKey
    (
        uint ChestObjectID,
        uint ChestItemIndex,
        uint ItemID
    );

    #region 常量

    private const string NEED_GREED_ADDON            = "NeedGreed";
    private const string NOTIFICATION_ADDON          = "_Notification";
    private const string NOTIFICATION_LOOT_ADDON     = "_NotificationLoot";
    private const string RECIPE_BOOK_TEXTURE_PATH    = "ui/uld/RecipeNoteBook.tex";
    private const string RECIPE_BOOK_HR_TEXTURE_PATH = "ui/uld/RecipeNoteBook_hr1.tex";
    private const string READY_CHECK_TEXTURE_PATH    = "ui/uld/ReadyCheck.tex";
    private const string READY_CHECK_HR_TEXTURE_PATH = "ui/uld/ReadyCheck_hr1.tex";
    private const uint   LOOT_LIST_NODE_ID           = 6;
    private const uint   SLOT_ANCHOR_NODE_ID         = 12;
    private const uint   MINION_UI_CATEGORY          = 81;
    private const uint   MOUNT_UI_CATEGORY           = 63;
    private const uint   MOUNT_SORT_CATEGORY         = 175;
    private const int    MAX_LOOT_SLOTS              = 16;
    private const int    MAX_FADE_PERCENT_INT        = 90;
    private const float  MAX_FADE_PERCENT            = 0.9f;
    private const float  RECIPE_BOOK_SD_WIDTH        = 88f;
    private const float  RECIPE_BOOK_SD_HEIGHT       = 132f;

    // 对应 NeedGreed.uld 组件 1008 节点 13（40x40 物品图标，位于节点 10 内 (12, 13)）右下角偏移。
    private static readonly MarkerVisualSpec[] MarkerSpecs =
    [
        new(
            0,
            false,
            new(24f, 112f),
            new(18f, 18f),
            new(18f, 18f),
            new(37f, 38f),
            new(24f / RECIPE_BOOK_SD_WIDTH, 112f / RECIPE_BOOK_SD_HEIGHT),
            new(42f / RECIPE_BOOK_SD_WIDTH, 130f / RECIPE_BOOK_SD_HEIGHT)),
        new(
            1,
            true,
            new(0f, 0f),
            new(24f, 24f),
            new(20f, 20f),
            new(36f, 37f),
            new(0f, 0f),
            new(0.5f, 1f)),
        new(
            2,
            true,
            new(24f, 0f),
            new(24f, 24f),
            new(19f, 19f),
            new(36.5f, 37.5f),
            new(0.5f, 0f),
            new(1f, 1f)),
        new(
            3,
            false,
            new(60f, 28f),
            new(28f, 24f),
            new(26f, 22f),
            new(32.5f, 36f),
            new(60f / RECIPE_BOOK_SD_WIDTH, 28f / RECIPE_BOOK_SD_HEIGHT),
            new(88f / RECIPE_BOOK_SD_WIDTH, 52f / RECIPE_BOOK_SD_HEIGHT))
    ];

    private const ItemInventoryLocation StoredLocationsMask =
        ItemInventoryLocation.GlamourDresser |
        ItemInventoryLocation.Armoire |
        ItemInventoryLocation.Retainer |
        ItemInventoryLocation.Saddlebag |
        ItemInventoryLocation.RetainerMarket |
        ItemInventoryLocation.FreeCompanyChest |
        ItemInventoryLocation.HousingStoreroom;

    #endregion
}
