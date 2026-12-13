using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.ImGuiNotification;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Services.Controllers;
using KamiToolKit.UI;
using KamiToolKit.UI.Nodes.Components;
using KamiToolKit.UI.Nodes.Simplified;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Notifications;
using TreeToolKit;
using TreeTools.Threading;
using ByteColorExtensions = KamiToolKit.Core.Extensions.ByteColorExtensions;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class AutoSortItems
{
    private static readonly InventoryType[] AllSaddlebagContainers =
    [
        InventoryType.SaddleBag1,
        InventoryType.SaddleBag2,
        InventoryType.PremiumSaddleBag1,
        InventoryType.PremiumSaddleBag2
    ];

    private void InitializeSaddlebagMerge(FeatureLifetime activation)
    {
        RegisterSaddlebagMergeButton(activation, "InventoryBuddy");
        RegisterSaddlebagMergeButton(activation, "InventoryBuddy2");
    }

    private void RegisterSaddlebagMergeButton
    (
        FeatureLifetime activation,
        string          addonName
    )
    {
        TextButtonNode? button = null;
        var attachedAddonAddress = nint.Zero;
        var appliedTheme = -1;
        var appliedTextureResource = nint.Zero;
        var displayedLocRevision = -1L;
        var minimumTextWidth = 0f;

        var controller = new AddonController
        {
            AddonName             = addonName,
            OnPostSetup           = SyncButton,
            OnPostRefresh         = SyncButton,
            OnPostRequestedUpdate = SyncButton,
            OnPostUpdate          = SyncButton,
            OnPreDraw             = _ =>
            {
                if (button is { IsVisible: true })
                    button.IsEnabled = CanStartSaddlebagMerge();
            },
            OnFinalize = FinalizeButton
        };
        activation.Add(controller.Dispose);
        activation.OnStopping(controller.Disable);
        controller.Enable();

        void SyncButton(AtkUnitBase* addon)
        {
            if (addon is null || !addon->IsAddonAndNodesReady() || addon->RootNode is null)
                return;

            if (attachedAddonAddress != nint.Zero && attachedAddonAddress != (nint)addon)
            {
                // 旧窗口实例若未走常规 PreFinalize 即被替换，直接放弃旧指针引用，避免解引用已释放内存。
                button                 = null;
                attachedAddonAddress   = nint.Zero;
                appliedTheme           = -1;
                appliedTextureResource = nint.Zero;
                displayedLocRevision   = -1;
                minimumTextWidth       = 0f;
            }

            if (!config.ShowSaddlebagMergeButton || !addon->IsVisible || IsSaddlebagOverlayHidden())
            {
                if (button is not null)
                {
                    button.HideTooltip();
                    button.IsVisible = false;
                }
                return;
            }

            if (button is null)
            {
                button = new()
                {
                    IsVisible = false,
                    IsEnabled = false,
                    OnClick   = RequestSaddlebagMerge
                };
                button.AttachNode(addon);
                NativeNodeDetach.UpdateNodeLists(addon);
                attachedAddonAddress   = (nint)addon;
                appliedTheme           = -1;
                appliedTextureResource = nint.Zero;
                displayedLocRevision   = -1;
            }

            var stage = AtkStage.Instance();
            var theme = stage is not null && stage->AtkUIColorHolder is not null
                ? (int)stage->AtkUIColorHolder->ActiveColorThemeType
                : 0;
            var nativeButton = addon->GetComponentButtonById(SADDLEBAG_NATIVE_BUTTON_NODE_ID);
            var nativeTextureResource = GetButtonTextureResource(nativeButton);
            if (appliedTheme != theme || appliedTextureResource != nativeTextureResource)
            {
                ApplySaddlebagButtonStyle(button, addon, nativeButton, theme);
                appliedTheme           = theme;
                appliedTextureResource = nativeTextureResource;
                displayedLocRevision   = -1;
            }

            var revision = OmniLoc.Revision;
            if (displayedLocRevision != revision)
            {
                button.String = OmniLoc.Get(this, "Feature.AutoSortItems.AutoMerge");
                button.SetTextTooltip(OmniLoc.Get(this, "Feature.AutoSortItems.SaddlebagMergeTooltip"));
                minimumTextWidth     = MathF.Ceiling(button.LabelNode.GetTextDrawSize(considerScale: false).X);
                displayedLocRevision = revision;
            }

            var leftGrid = addon->GetNodeById(SADDLEBAG_LEFT_GRID_NODE_ID);
            var counterNode = addon->GetNodeById(SADDLEBAG_COUNTER_NODE_ID);
            var nativeButtonContainer = addon->GetNodeById(SADDLEBAG_NATIVE_BUTTON_CONTAINER_NODE_ID);
            var windowNode = addon->WindowNode is not null
                ? (AtkResNode*)addon->WindowNode
                : addon->GetNodeById(SADDLEBAG_WINDOW_NODE_ID);

            var buttonHeight = nativeButton is not null && nativeButton->OwnerNode is not null &&
                               ((AtkResNode*)nativeButton->OwnerNode)->Height > 0
                ? (float)((AtkResNode*)nativeButton->OwnerNode)->Height
                : SADDLEBAG_BUTTON_DEFAULT_HEIGHT;
            var x = leftGrid is not null ? leftGrid->X : SADDLEBAG_BUTTON_DEFAULT_X;
            var y = nativeButtonContainer is not null
                ? nativeButtonContainer->Y
                : counterNode is not null
                    ? counterNode->Y
                    : leftGrid is not null
                        ? leftGrid->Y + leftGrid->Height + 4f
                        : SADDLEBAG_BUTTON_DEFAULT_Y;
            if (windowNode is not null)
            {
                var maxY = windowNode->Y + windowNode->Height - buttonHeight - SADDLEBAG_BUTTON_BOTTOM_MARGIN;
                if (y > maxY)
                    y = maxY;
            }

            var rightLimit = (windowNode is not null ? windowNode->X + windowNode->Width : addon->RootNode->Width) -
                             SADDLEBAG_BUTTON_RIGHT_MARGIN;
            if (nativeButtonContainer is not null && nativeButtonContainer->IsVisible() &&
                y < nativeButtonContainer->Y + nativeButtonContainer->Height &&
                y + buttonHeight > nativeButtonContainer->Y)
            {
                rightLimit = MathF.Min(rightLimit, nativeButtonContainer->X - SADDLEBAG_BUTTON_GAP);
            }
            if (counterNode is not null && counterNode->IsVisible() &&
                y < counterNode->Y + counterNode->Height &&
                y + buttonHeight > counterNode->Y)
            {
                rightLimit = MathF.Min(rightLimit, counterNode->X - SADDLEBAG_BUTTON_GAP);
            }

            var preferredWidth = MathF.Max(SADDLEBAG_BUTTON_MIN_WIDTH, minimumTextWidth + SADDLEBAG_BUTTON_HORIZONTAL_PADDING);
            var width = MathF.Floor(MathF.Min(preferredWidth, rightLimit - x));
            if (width < minimumTextWidth + SADDLEBAG_BUTTON_COMPACT_PADDING)
            {
                button.HideTooltip();
                button.IsVisible = false;
                return;
            }

            var position = new Vector2(x, y);
            if (Vector2.DistanceSquared(button.Position, position) > SADDLEBAG_POSITION_EPSILON_SQUARED)
                button.Position = position;

            var size = new Vector2(width, buttonHeight);
            if (button.Size != size)
            {
                button.Size = size;
                if (width < minimumTextWidth + SADDLEBAG_BUTTON_HORIZONTAL_PADDING)
                {
                    button.LabelNode.X     = 4f;
                    button.LabelNode.Width = width - 8f;
                }
                else
                {
                    button.LabelNode.X     = 16f;
                    button.LabelNode.Width = width - 32f;
                }
            }

            button.IsVisible = true;
            button.IsEnabled = CanStartSaddlebagMerge();
        }

        void FinalizeButton(AtkUnitBase* addon)
        {
            if (button is not null)
            {
                button.HideTooltip();
                NativeNodeDetach.DetachAndDestroyComponent(button);
                button = null;
            }

            if (addon is not null && addon->IsFullyLoaded() && addon->RootNode is not null)
                NativeNodeDetach.UpdateNodeLists(addon);

            attachedAddonAddress   = nint.Zero;
            appliedTheme           = -1;
            appliedTextureResource = nint.Zero;
            displayedLocRevision   = -1;
            minimumTextWidth       = 0f;
        }
    }

    private void RequestSaddlebagMerge()
    {
        if (!CanStartSaddlebagMerge())
            return;

        var contentID = DalamudServices.PlayerState.ContentId;
        if (contentID == 0)
            return;

        EnsureRules(config);
        EnsureTaskHelper();
        taskHelper!.Abort();
        queuedCategories.Clear();
        pendingMergeCompletion = null;
        saddlebagMergeActive   = true;

        var targetContainers = GetUnlockedSaddlebagContainers();
        Dictionary<SaddlebagItemKey, bool>? stackableTargets = null;
        Dictionary<SaddlebagItemKey, bool>? unstackableTargets = null;
        var rejectedContainers = new HashSet<(SaddlebagItemKey Key, InventoryType Container)>();
        var moveStartedAt = 0L;
        var movedAny = false;
        var hadBlockedItems = false;
        var unstackablePhase = false;

        taskHelper.Enqueue(
            TickSaddlebagMerge,
            "Merge inventory duplicates to saddlebag",
            timeoutMS: SADDLEBAG_MERGE_TIMEOUT_MS,
            timeoutBehaviour: TaskAbortBehaviour.AbortAll,
            exceptionBehaviour: TaskAbortBehaviour.AbortAll,
            timeoutAction: () => FinishSaddlebagMerge(
                "Feature.AutoSortItems.SaddlebagMergeUnconfirmed",
                NotificationType.Warning,
                sortAfterMerge: false),
            exceptionAction: () => FinishSaddlebagMerge(
                "Feature.AutoSortItems.SaddlebagMergeUnconfirmed",
                NotificationType.Warning,
                sortAfterMerge: false));

        bool TickSaddlebagMerge()
        {
            if (!IsEnabled || Activation.IsStopping || !saddlebagMergeActive ||
                DalamudServices.PlayerState.ContentId != contentID ||
                !IsSaddlebagTransferContextValid())
            {
                FinishSaddlebagMerge(sortAfterMerge: false);
                return true;
            }

            if (IsInventoryUpdatePending())
            {
                if (moveStartedAt != 0 && Environment.TickCount64 - moveStartedAt >= SADDLEBAG_MOVE_CONFIRM_TIMEOUT_MS)
                {
                    FinishSaddlebagMerge(
                        "Feature.AutoSortItems.SaddlebagMergeUnconfirmed",
                        NotificationType.Warning,
                        sortAfterMerge: movedAny);
                    return true;
                }
                return false;
            }

            moveStartedAt = 0;
            var manager = InventoryManager.Instance();
            var itemOrderModule = ItemOrderModule.Instance();
            if (manager is null || itemOrderModule is null)
                return false;

            if (!AreContainersLoaded(manager, InventoryContainers) ||
                !AreContainersLoaded(manager, targetContainers) ||
                IsBusy(itemOrderModule->InventorySorter) ||
                IsBusy(itemOrderModule->SaddleBagSorter) ||
                (targetContainers.Length > SaddlebagContainers.Length && IsBusy(itemOrderModule->PremiumSaddleBagSorter)))
            {
                return false;
            }

            if (stackableTargets is null || unstackableTargets is null)
            {
                CollectSaddlebagTargets(manager, targetContainers, out stackableTargets, out unstackableTargets);
            }

            if (!unstackablePhase)
            {
                if (TryMoveNextSaddlebagItem(
                        manager,
                        targetContainers,
                        stackableTargets,
                        rejectedContainers,
                        stackablePass: true,
                        ref hadBlockedItems,
                        out var moved))
                {
                    moveStartedAt = Environment.TickCount64;
                    movedAny |= moved;
                    return false;
                }

                unstackablePhase = true;
            }

            if (unstackableTargets.Count > 0 &&
                TryMoveNextSaddlebagItem(
                    manager,
                    targetContainers,
                    unstackableTargets,
                    rejectedContainers,
                    stackablePass: false,
                    ref hadBlockedItems,
                    out var unstackableMoved))
            {
                moveStartedAt = Environment.TickCount64;
                movedAny |= unstackableMoved;
                return false;
            }

            if (movedAny)
            {
                FinishSaddlebagMerge(
                    hadBlockedItems
                        ? "Feature.AutoSortItems.SaddlebagMergePartial"
                        : "Feature.AutoSortItems.SaddlebagMergeCompleted",
                    hadBlockedItems ? NotificationType.Warning : NotificationType.Success,
                    sortAfterMerge: true);
            }
            else
            {
                FinishSaddlebagMerge(
                    hadBlockedItems
                        ? "Feature.AutoSortItems.SaddlebagMergePartial"
                        : "Feature.AutoSortItems.SaddlebagMergeNoMatches",
                    hadBlockedItems ? NotificationType.Warning : NotificationType.Info,
                    sortAfterMerge: false);
            }

            return true;
        }
    }

    private void FinishSaddlebagMerge
    (
        string?          messageKey = null,
        NotificationType notificationType = NotificationType.Info,
        bool             sortAfterMerge = false
    )
    {
        saddlebagMergeActive   = false;
        pendingMergeCompletion = null;

        if (messageKey is not null)
            OmniNotifier.Popup(Title, OmniLoc.Get(this, messageKey), notificationType);

        if (!sortAfterMerge || !IsEnabled || Activation.IsStopping)
            return;

        sortFailed = false;
        QueueCategory("inventory", manual: true, executeWhenNoRules: true);
        QueueSaddlebags(manual: true, executeWhenNoRules: true);
    }

    private void StopSaddlebagMerge()
    {
        saddlebagMergeActive   = false;
        pendingMergeCompletion = null;
        taskHelper?.Abort();
        queuedCategories.Clear();
    }

    private bool TryMoveNextSaddlebagItem
    (
        InventoryManager*                                 manager,
        InventoryType[]                                   targetContainers,
        Dictionary<SaddlebagItemKey, bool>                targets,
        HashSet<(SaddlebagItemKey Key, InventoryType)>    rejectedContainers,
        bool                                              stackablePass,
        ref bool                                          hadBlockedItems,
        out bool                                          moved
    )
    {
        moved = false;
        if (targets.Count == 0)
            return false;

        foreach (var sourceType in InventoryContainers)
        {
            var sourceContainer = manager->GetInventoryContainer(sourceType);
            if (sourceContainer is null || !sourceContainer->IsLoaded)
                continue;

            for (var index = 0; index < sourceContainer->Size; index++)
            {
                var source = sourceContainer->GetInventorySlot(index);
                if (source is null || source->ItemId == 0 || source->Quantity <= 0)
                    continue;

                var key = new SaddlebagItemKey(source->GetBaseItemId(), source->IsHighQuality(), source->IsCollectable());
                if (!targets.TryGetValue(key, out var prefersPremium) ||
                    !LuminaGetter.TryGetRow<Item>(key.BaseItemID, out var itemRow) ||
                    itemRow.IsUnique)
                {
                    continue;
                }

                var isStackable = itemRow.StackSize > 1 && !key.IsCollectable;
                if (isStackable != stackablePass)
                    continue;

                while (TryFindSaddlebagTargetSlot(
                           manager,
                           targetContainers,
                           source,
                           key,
                           itemRow.StackSize,
                           prefersPremium,
                           isStackable,
                           rejectedContainers,
                           out var targetType,
                           out var targetSlot))
                {
                    var targetContainer = manager->GetInventoryContainer(targetType);
                    var targetItem = targetContainer is null || !targetContainer->IsLoaded
                        ? null
                        : targetContainer->GetInventorySlot(targetSlot);
                    if (targetItem is null)
                    {
                        rejectedContainers.Add((key, targetType));
                        hadBlockedItems = true;
                        continue;
                    }

                    var sourceState = SlotState.Capture(sourceType, source);
                    var targetState = SlotState.Capture(targetType, targetItem);
                    var result = manager->MoveItemSlot(
                        sourceType,
                        (ushort)source->Slot,
                        targetType,
                        targetSlot,
                        true);
                    if (result == 0)
                    {
                        pendingMergeCompletion = () => sourceState.HasChanged() && targetState.HasChanged();
                        moved                  = true;
                        return true;
                    }

                    rejectedContainers.Add((key, targetType));
                    hadBlockedItems = true;
                }

                hadBlockedItems = true;
                targets.Remove(key);
            }
        }

        return false;
    }

    private static void CollectSaddlebagTargets
    (
        InventoryManager*                      manager,
        InventoryType[]                        targetContainers,
        out Dictionary<SaddlebagItemKey, bool> stackableTargets,
        out Dictionary<SaddlebagItemKey, bool> unstackableTargets
    )
    {
        stackableTargets   = [];
        unstackableTargets = [];
        foreach (var type in targetContainers)
        {
            var container = manager->GetInventoryContainer(type);
            if (container is null || !container->IsLoaded)
                continue;

            var isPremium = type is InventoryType.PremiumSaddleBag1 or InventoryType.PremiumSaddleBag2;
            for (var index = 0; index < container->Size; index++)
            {
                var item = container->GetInventorySlot(index);
                if (item is null || item->ItemId == 0 || item->Quantity <= 0)
                    continue;

                var baseItemID = item->GetBaseItemId();
                if (!LuminaGetter.TryGetRow<Item>(baseItemID, out var itemRow) || itemRow.IsUnique)
                    continue;

                var key = new SaddlebagItemKey(baseItemID, item->IsHighQuality(), item->IsCollectable());
                var map = itemRow.StackSize > 1 && !key.IsCollectable ? stackableTargets : unstackableTargets;
                if (map.TryGetValue(key, out var existingPrefersPremium))
                {
                    if (existingPrefersPremium && !isPremium)
                        map[key] = false;
                }
                else
                {
                    map[key] = isPremium;
                }
            }
        }
    }

    private static bool TryFindSaddlebagTargetSlot
    (
        InventoryManager*                              manager,
        InventoryType[]                                targetContainers,
        InventoryItem*                                 source,
        SaddlebagItemKey                               key,
        uint                                           stackSize,
        bool                                           prefersPremium,
        bool                                           isStackable,
        HashSet<(SaddlebagItemKey Key, InventoryType)> rejectedContainers,
        out InventoryType                              targetType,
        out ushort                                     targetSlot
    )
    {
        targetType = InventoryType.Invalid;
        targetSlot = 0;

        if (isStackable)
        {
            for (var groupPass = 0; groupPass < 2; groupPass++)
            {
                var matchPremium = groupPass == 0 ? prefersPremium : !prefersPremium;
                foreach (var type in targetContainers)
                {
                    var isPremium = type is InventoryType.PremiumSaddleBag1 or InventoryType.PremiumSaddleBag2;
                    if (isPremium != matchPremium || rejectedContainers.Contains((key, type)))
                        continue;

                    var container = manager->GetInventoryContainer(type);
                    if (container is null || !container->IsLoaded)
                        continue;

                    for (var index = 0; index < container->Size; index++)
                    {
                        var slot = container->GetInventorySlot(index);
                        if (slot is null || slot->ItemId == 0 || slot->Quantity >= stackSize ||
                            !IsSameItem(source, slot))
                        {
                            continue;
                        }

                        targetType = type;
                        targetSlot = (ushort)slot->Slot;
                        return true;
                    }
                }
            }
        }

        for (var groupPass = 0; groupPass < 2; groupPass++)
        {
            var matchPremium = groupPass == 0 ? prefersPremium : !prefersPremium;
            foreach (var type in targetContainers)
            {
                var isPremium = type is InventoryType.PremiumSaddleBag1 or InventoryType.PremiumSaddleBag2;
                if (isPremium != matchPremium || rejectedContainers.Contains((key, type)))
                    continue;

                var container = manager->GetInventoryContainer(type);
                if (container is null || !container->IsLoaded)
                    continue;

                for (var index = 0; index < container->Size; index++)
                {
                    var slot = container->GetInventorySlot(index);
                    if (slot is not null && slot->ItemId == 0)
                    {
                        targetType = type;
                        targetSlot = (ushort)slot->Slot;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private bool CanStartSaddlebagMerge() =>
        IsEnabled &&
        !Activation.IsStopping &&
        config.ShowSaddlebagMergeButton &&
        !saddlebagMergeActive &&
        !retainerTransferActive &&
        IsSaddlebagTransferContextValid();

    private static bool IsSaddlebagTransferContextValid() =>
        GameState.IsLoggedIn &&
        DalamudServices.ClientState.IsLoggedIn &&
        DalamudServices.ObjectTable.LocalPlayer is not null &&
        UIModule.IsScreenReady() &&
        IsCategoryVisible("saddlebag") &&
        !DalamudServices.Condition.IsBetweenAreas &&
        !DalamudServices.Condition[ConditionFlag.InCombat] &&
        !DalamudServices.Condition.IsCasting &&
        !GameState.IsInPVPArea &&
        GameState.ContentFinderCondition == 0 &&
        !IsAddonVisible("SelectYesno") &&
        !IsAddonVisible("ContextMenu") &&
        !IsAddonVisible("InputNumeric");

    private static bool IsSaddlebagOverlayHidden()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        return DalamudServices.Condition.IsBetweenAreas ||
               !UIModule.IsScreenReady() ||
               (unitManager is not null && unitManager->IsEditingHudLayout);
    }

    private static InventoryType[] GetUnlockedSaddlebagContainers()
    {
        var playerState = PlayerState.Instance();
        return playerState is not null && playerState->HasPremiumSaddlebag
            ? AllSaddlebagContainers
            : SaddlebagContainers;
    }

    private static bool AreContainersLoaded
    (
        InventoryManager* manager,
        InventoryType[]   containers
    )
    {
        for (var index = 0; index < containers.Length; index++)
        {
            var container = manager->GetInventoryContainer(containers[index]);
            if (container is null || !container->IsLoaded || container->Items is null)
                return false;
        }

        return true;
    }

    private static bool IsSameItem
    (
        InventoryItem* left,
        InventoryItem* right
    ) =>
        left->GetBaseItemId() == right->GetBaseItemId() &&
        left->IsHighQuality() == right->IsHighQuality() &&
        left->IsCollectable() == right->IsCollectable();

    private static void ApplySaddlebagButtonStyle
    (
        TextButtonNode      button,
        AtkUnitBase*        addon,
        AtkComponentButton* nativeButton,
        int                 theme
    )
    {
        var nativeContainer = addon->GetNodeById(SADDLEBAG_NATIVE_BUTTON_CONTAINER_NODE_ID);
        var tintSource = nativeButton is not null && nativeButton->OwnerNode is not null
            ? (AtkResNode*)nativeButton->OwnerNode
            : nativeContainer;

        var addRed = 0;
        var addGreen = 0;
        var addBlue = 0;
        var multiplyRed = 100;
        var multiplyGreen = 100;
        var multiplyBlue = 100;
        if (tintSource is not null)
        {
            // BuddyInventory.uld 将鞍囊按钮的蓝灰色偏放在父容器节点 83，按钮组件 84 本身为 (0, 0, 0)，需要向上累加到根节点前。
            for (var current = tintSource; current is not null && current != addon->RootNode; current = current->ParentNode)
            {
                addRed        += current->AddRed;
                addGreen      += current->AddGreen;
                addBlue       += current->AddBlue;
                multiplyRed   =  multiplyRed * current->MultiplyRed / 100;
                multiplyGreen =  multiplyGreen * current->MultiplyGreen / 100;
                multiplyBlue  =  multiplyBlue * current->MultiplyBlue / 100;
            }
        }
        else
        {
            addRed   = SADDLEBAG_BUTTON_DEFAULT_ADD_RED;
            addGreen = SADDLEBAG_BUTTON_DEFAULT_ADD_GREEN;
            addBlue  = SADDLEBAG_BUTTON_DEFAULT_ADD_BLUE;
        }

        var targetNode = (AtkResNode*)button;
        targetNode->AddRed        = (short)Math.Clamp(addRed, -255, 255);
        targetNode->AddGreen      = (short)Math.Clamp(addGreen, -255, 255);
        targetNode->AddBlue       = (short)Math.Clamp(addBlue, -255, 255);
        targetNode->MultiplyRed   = (byte)Math.Clamp(multiplyRed, 0, 255);
        targetNode->MultiplyGreen = (byte)Math.Clamp(multiplyGreen, 0, 255);
        targetNode->MultiplyBlue  = (byte)Math.Clamp(multiplyBlue, 0, 255);

        var label = GetButtonTextNode(nativeButton);
        if (label is not null)
        {
            button.LabelNode.FontType         = label->FontType;
            button.LabelNode.FontSize         = label->FontSize;
            button.LabelNode.AlignmentType    = label->AlignmentType;
            button.LabelNode.TextFlags        = label->TextFlags;
            button.LabelNode.TextColor        = ByteColorExtensions.ToVector4(label->TextColor);
            button.LabelNode.TextOutlineColor = ByteColorExtensions.ToVector4(label->EdgeColor);
        }
        else
        {
            button.LabelNode.TextColor        = ColorHelper.GetColor(50);
            button.LabelNode.TextOutlineColor = ColorHelper.GetColor(7);
            button.LabelNode.TextFlags        = theme == 0
                ? button.LabelNode.TextFlags | TextFlags.Emboss
                : button.LabelNode.TextFlags & ~TextFlags.Emboss;
        }

        if (button.BackgroundNode is SimpleNineGridNode texture)
        {
            var background = GetButtonBackgroundNode(nativeButton);
            var grid = background is null ? null : background->GetAsAtkNineGridNode();
            if (grid is not null &&
                grid->PartsList is not null &&
                grid->PartsList->Parts is not null &&
                grid->PartId < grid->PartsList->PartCount)
            {
                ref var part = ref grid->PartsList->Parts[grid->PartId];
                var path = part.LoadedPath;
                if (path.Length > 0)
                {
                    texture.PartsList[0]->LoadTexture(path, resolveTheme: false);
                    texture.TextureCoordinates = new(part.U, part.V);
                    texture.TextureSize        = new(part.Width, part.Height);
                    texture.Offsets            = new(grid->TopOffset, grid->BottomOffset, grid->LeftOffset, grid->RightOffset);
                    texture.BlendMode          = grid->BlendMode;
                    texture.PartsRenderType    = grid->PartsTypeRenderType;
                    texture.Color              = ByteColorExtensions.ToVector4(background->Color);
                    return;
                }
            }

            texture.TexturePath = "ui/uld/ButtonA.tex";
        }
    }

    private static AtkTextNode* GetButtonTextNode(AtkComponentButton* button)
    {
        if (button is null)
            return null;

        if (button->ButtonTextNode is not null)
            return button->ButtonTextNode;

        var textNode = button->UldManager.SearchNodeById(BUTTON_TEXT_CHILD_NODE_ID);
        return textNode is not null && textNode->GetNodeType() == NodeType.Text
            ? (AtkTextNode*)textNode
            : null;
    }

    private static AtkResNode* GetButtonBackgroundNode(AtkComponentButton* button) =>
        button is null
            ? null
            : button->ButtonBGNode is not null
                ? button->ButtonBGNode
                : button->UldManager.SearchNodeById(BUTTON_BACKGROUND_CHILD_NODE_ID);

    private static nint GetButtonTextureResource(AtkComponentButton* button)
    {
        var background = GetButtonBackgroundNode(button);
        var grid = background is null ? null : background->GetAsAtkNineGridNode();
        if (grid is null ||
            grid->PartsList is null ||
            grid->PartsList->Parts is null ||
            grid->PartId >= grid->PartsList->PartCount)
        {
            return nint.Zero;
        }

        ref var part = ref grid->PartsList->Parts[grid->PartId];
        return part.UldAsset is null ? nint.Zero : (nint)part.UldAsset->AtkTexture.Resource;
    }

    private readonly record struct SaddlebagItemKey
    (
        uint BaseItemID,
        bool IsHQ,
        bool IsCollectable
    );

    #region 常量

    private const uint  SADDLEBAG_LEFT_GRID_NODE_ID               = 9;
    private const uint  SADDLEBAG_COUNTER_NODE_ID                 = 82;
    private const uint  SADDLEBAG_NATIVE_BUTTON_CONTAINER_NODE_ID = 83;
    private const uint  SADDLEBAG_NATIVE_BUTTON_NODE_ID           = 84;
    private const uint  SADDLEBAG_WINDOW_NODE_ID                  = 86;
    private const uint  BUTTON_TEXT_CHILD_NODE_ID                 = 2;
    private const uint  BUTTON_BACKGROUND_CHILD_NODE_ID           = 3;

    private const float SADDLEBAG_BUTTON_DEFAULT_X          = 19f;
    private const float SADDLEBAG_BUTTON_DEFAULT_Y          = 412f;
    private const float SADDLEBAG_BUTTON_DEFAULT_HEIGHT     = 28f;
    private const float SADDLEBAG_BUTTON_MIN_WIDTH          = 100f;
    private const float SADDLEBAG_BUTTON_HORIZONTAL_PADDING = 32f;
    private const float SADDLEBAG_BUTTON_COMPACT_PADDING    = 8f;
    private const float SADDLEBAG_BUTTON_GAP                = 6f;
    private const float SADDLEBAG_BUTTON_BOTTOM_MARGIN      = 16f;
    private const float SADDLEBAG_BUTTON_RIGHT_MARGIN       = 19f;
    private const float SADDLEBAG_POSITION_EPSILON_SQUARED  = 0.25f;

    private const int SADDLEBAG_BUTTON_DEFAULT_ADD_RED   = -8;
    private const int SADDLEBAG_BUTTON_DEFAULT_ADD_GREEN = -2;
    private const int SADDLEBAG_BUTTON_DEFAULT_ADD_BLUE  = 4;

    private const int SADDLEBAG_MOVE_CONFIRM_TIMEOUT_MS = 10_000;
    private const int SADDLEBAG_MERGE_TIMEOUT_MS        = 180_000;

    #endregion
}
