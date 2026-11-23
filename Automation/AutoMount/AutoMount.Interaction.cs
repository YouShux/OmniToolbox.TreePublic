using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Models;
using GameControl = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class AutoMount
{
    private Hook<ActionManager.Delegates.UseAction> UseInteractionActionHook = null!;
    private Hook<ActionManager.Delegates.UseActionLocation> UseInteractionLocationHook = null!;
    private Hook<AgentInventoryContext.Delegates.UseItem> UseInteractionItemHook = null!;
    private Hook<TargetSystem.Delegates.InteractWithObject> InteractWithObjectHook = null!;
    private Hook<TargetSystem.Delegates.OpenObjectInteraction> OpenObjectInteractionHook = null!;
    private InteractionRequest? pendingInteraction;
    private MovementInputController? interactionLandingController;
    private bool observingInteraction;
    private bool replayingInteraction;

    private void InitializeInteractionHooks(FeatureLifetime activation)
    {
        var hooks = DService.Instance().Hook;
        UseInteractionActionHook = hooks.HookFromMemberFunction(
            typeof(ActionManager.MemberFunctionPointers), nameof(ActionManager.MemberFunctionPointers.UseAction),
            (ActionManager.Delegates.UseAction)UseInteractionActionDetour);
        activation.Add(UseInteractionActionHook);
        activation.OnStopping(UseInteractionActionHook.Disable);
        UseInteractionLocationHook = hooks.HookFromMemberFunction(
            typeof(ActionManager.MemberFunctionPointers), nameof(ActionManager.MemberFunctionPointers.UseActionLocation),
            (ActionManager.Delegates.UseActionLocation)UseInteractionLocationDetour);
        activation.Add(UseInteractionLocationHook);
        activation.OnStopping(UseInteractionLocationHook.Disable);
        UseInteractionItemHook = hooks.HookFromMemberFunction(
            typeof(AgentInventoryContext.MemberFunctionPointers), nameof(AgentInventoryContext.MemberFunctionPointers.UseItem),
            (AgentInventoryContext.Delegates.UseItem)UseInteractionItemDetour);
        activation.Add(UseInteractionItemHook);
        activation.OnStopping(UseInteractionItemHook.Disable);
        InteractWithObjectHook = hooks.HookFromMemberFunction(
            typeof(TargetSystem.MemberFunctionPointers), nameof(TargetSystem.MemberFunctionPointers.InteractWithObject),
            (TargetSystem.Delegates.InteractWithObject)InteractWithObjectDetour);
        activation.Add(InteractWithObjectHook);
        activation.OnStopping(InteractWithObjectHook.Disable);
        OpenObjectInteractionHook = hooks.HookFromMemberFunction(
            typeof(TargetSystem.MemberFunctionPointers), nameof(TargetSystem.MemberFunctionPointers.OpenObjectInteraction),
            (TargetSystem.Delegates.OpenObjectInteraction)OpenObjectInteractionDetour);
        activation.Add(OpenObjectInteractionHook);
        activation.OnStopping(OpenObjectInteractionHook.Disable);
        activation.OnStopping(CancelDismount);

        SetInteractionHooksEnabled(DService.Instance().Condition[ConditionFlag.Mounted]);
    }

    private void SetInteractionHooksEnabled(bool enabled)
    {
        if (UseInteractionItemHook is null || UseInteractionItemHook.IsDisposed)
            return;
        enabled = enabled && config.DismountOnInteraction && DService.Instance().Condition[ConditionFlag.Mounted];
        UseInteractionActionHook.Toggle(enabled);
        UseInteractionLocationHook.Toggle(enabled);
        UseInteractionItemHook.Toggle(enabled);
        InteractWithObjectHook.Toggle(enabled);
        OpenObjectInteractionHook.Toggle(enabled);
    }

    private bool UseInteractionActionDetour
    (
        ActionManager*              manager,
        ActionType                  type,
        uint                        actionID,
        ulong                       targetID,
        uint                        extraParam,
        ActionManager.UseActionMode queueState,
        uint                        comboRouteID,
        bool*                       outAreaTargeted
    )
    {
        if (type is not (ActionType.Item or ActionType.EventItem) || !PrepareInteractionObservation())
            return UseInteractionActionHook.Original(manager, type, actionID, targetID, extraParam,
                queueState, comboRouteID, outAreaTargeted);

        var request = CaptureInteractionInventory(new InteractionRequest(InteractionKind.Action)
        {
            ActionType = type, ActionID = actionID, TargetID = targetID, ExtraParam = extraParam,
            QueueState = queueState, ComboRouteID = comboRouteID
        });
        if (request is null)
            return UseInteractionActionHook.Original(manager, type, actionID, targetID, extraParam,
                queueState, comboRouteID, outAreaTargeted);
        return ObserveInteraction(request, () => UseInteractionActionHook.Original(manager, type, actionID,
            targetID, extraParam, queueState, comboRouteID, outAreaTargeted));
    }

    private bool UseInteractionLocationDetour
    (
        ActionManager* manager,
        ActionType     type,
        uint           actionID,
        ulong          targetID,
        Vector3*       location,
        uint           extraParam,
        byte           locationParam
    )
    {
        if (type is not (ActionType.Item or ActionType.EventItem) || location == null ||
            !PrepareInteractionObservation())
            return UseInteractionLocationHook.Original(manager, type, actionID, targetID, location, extraParam, locationParam);

        var request = CaptureInteractionInventory(new InteractionRequest(InteractionKind.Location)
        {
            ActionType = type, ActionID = actionID, TargetID = targetID, Location = *location,
            ExtraParam = extraParam, LocationParam = locationParam
        });
        if (request is null)
            return UseInteractionLocationHook.Original(manager, type, actionID, targetID, location, extraParam, locationParam);
        return ObserveInteraction(request, () => UseInteractionLocationHook.Original(manager, type, actionID,
            targetID, location, extraParam, locationParam));
    }

    private long UseInteractionItemDetour
    (
        AgentInventoryContext* context,
        uint                   itemID,
        InventoryType          inventoryType,
        uint                   slot,
        short                  inventoryParam
    )
    {
        if (!PrepareInteractionObservation())
            return UseInteractionItemHook.Original(context, itemID, inventoryType, slot, inventoryParam);

        var request = CaptureInteractionInventory(new InteractionRequest(InteractionKind.Inventory)
        {
            ActionType = ActionType.Item, ActionID = itemID, InventoryType = inventoryType,
            Slot = slot, InventoryParam = inventoryParam
        });
        if (request is null)
            return UseInteractionItemHook.Original(context, itemID, inventoryType, slot, inventoryParam);
        return ObserveInteraction(request, () => UseInteractionItemHook.Original(context, itemID, inventoryType, slot, inventoryParam));
    }

    private ulong InteractWithObjectDetour(TargetSystem* system, GameObject* target, bool checkLineOfSight)
    {
        if (target == null || !PrepareInteractionObservation())
            return InteractWithObjectHook.Original(system, target, checkLineOfSight);

        var request = new InteractionRequest(InteractionKind.Object)
        {
            TargetID = target->GetGameObjectId(), TargetBaseID = target->BaseId,
            TargetEventID = target->EventId.Id, CheckLineOfSight = checkLineOfSight
        };
        return ObserveInteraction(request, () => InteractWithObjectHook.Original(system, target, checkLineOfSight));
    }

    private void OpenObjectInteractionDetour(TargetSystem* system, GameObject* target)
    {
        if (target == null || !PrepareInteractionObservation())
        {
            OpenObjectInteractionHook.Original(system, target);
            return;
        }
        var request = new InteractionRequest(InteractionKind.OpenObject)
        {
            TargetID = target->GetGameObjectId(), TargetBaseID = target->BaseId,
            TargetEventID = target->EventId.Id
        };
        ObserveInteraction(request, () =>
        {
            OpenObjectInteractionHook.Original(system, target);
            return 0;
        });
    }

    private bool PrepareInteractionObservation()
    {
        if (observingInteraction || replayingInteraction || issuingAutomaticAction)
            return false;
        var services = DService.Instance();
        var sceneBlock = GetInteractionSceneBlockReason();
        var sceneReady = sceneBlock is null;
        var canObserve = config.DismountOnInteraction && dismountTasks is { IsDisposed: false } &&
            services.Framework.IsInFrameworkUpdateThread && sceneReady &&
            services.Condition[ConditionFlag.Mounted] &&
            (!services.Condition[ConditionFlag.Jumping] || services.Condition[ConditionFlag.InFlight]) &&
            !services.Condition[ConditionFlag.Mounting] && !services.Condition[ConditionFlag.Mounting71];
        if (canObserve)
            return true;
        if (pendingInteraction is not null)
            CancelDismount();
        return false;
    }

    private string? GetInteractionSceneBlockReason()
    {
        var services = DService.Instance();
        var condition = services.Condition;
        return Activation.IsStopping ? "stopping" :
            IsAutomaticActionSuppressed?.Invoke() == true ? "automation-suppressed" :
            !services.ClientState.IsLoggedIn ? "logged-out" :
            services.ClientState.IsPvP ? "pvp" :
            services.ObjectTable.LocalPlayer is null ? "player-unavailable" :
            condition.IsBetweenAreas ? "between-areas" :
            condition.IsOccupiedInEvent ? "occupied" :
            condition.IsCasting ? "casting" :
            condition[ConditionFlag.Diving] ? "diving" :
            condition[ConditionFlag.RidingPillion] ? "pillion-passenger" :
            condition[ConditionFlag.Unconscious] ? "unconscious" :
            IsInteractionMountShared() ? "shared-mount" : null;
    }

    private static bool IsInteractionMountShared()
    {
        var player = GameControl.GetLocalPlayer();
        if (player == null || player->Mount.MountObject == null ||
            !LuminaGetter.TryGetRow<Mount>(player->Mount.MountId, out var mount) || mount.ExtraSeats == 0)
            return false;

        var characterManager = CharacterManager.Instance();
        if (characterManager == null)
            return false;

        // 共乘须有真实乘客关联到同一个坐骑对象，不能仅凭容器中的非空值判断。
        foreach (var characterPointer in characterManager->BattleCharas)
        {
            var passenger = characterPointer.Value;
            if (passenger != null && passenger != player &&
                passenger->Mode == CharacterModes.RidingPillion &&
                passenger->ChildObject == player->Mount.MountObject)
                return true;
        }
        return false;
    }

    private T ObserveInteraction<T>(InteractionRequest request, Func<T> original)
    {
        var log = RaptureLogModule.Instance();
        var firstNewMessage = log == null ? 0 : log->LogMessageQueue.Count;
        var manager = ActionManager.Instance();
        var itemStatus = request.ActionType is ActionType.Item or ActionType.EventItem && manager != null
            ? manager->GetActionStatus(request.ActionType,
                request.InventoryItemID != 0 ? request.InventoryItemID : request.ActionID, request.TargetID)
            : 0;
        T result;
        observingInteraction = true;
        try
        {
            result = original();
        }
        finally
        {
            observingInteraction = false;
        }
        var current = IsInteractionCurrent(request);
        if ((result is bool succeeded && succeeded) || !current)
            return result;

        var rejectedWhileMounted = IsMountedInteractionRejection(request, itemStatus);
        // 物品入口可能直接返回拒绝状态；其余交互只关联本次调用中新追加的日志。
        for (var index = firstNewMessage; !rejectedWhileMounted && log != null && index < log->LogMessageQueue.Count; index++)
        {
            // LogMessage：骑乘状态下无法进行该操作。
            rejectedWhileMounted = IsMountedInteractionRejection(request, log->LogMessageQueue[index].LogMessageId);
        }
        if (rejectedWhileMounted)
        {
            try
            {
                QueueInteractionDismount(request);
            }
            catch (Exception exception)
            {
                CancelDismount();
                DalamudServices.PluginLog.Error(exception,
                    "[AutoMount] 交互下坐骑请求排队失败：{Kind}，动作 {ActionID}，目标 {TargetID}",
                    request.Kind, request.ActionID, request.TargetID);
            }
        }
        return result;
    }

    private static bool IsMountedInteractionRejection(InteractionRequest request, uint messageID)
    {
        if (messageID is 7704 or 7710 or 7764)
            return true;
        if (messageID == 7777)
            return DService.Instance().Condition[ConditionFlag.InFlight];

        // 579 是通用状态拒绝，物品还须明确禁止骑乘使用。
        if (messageID != 579 || request.ActionType != ActionType.Item ||
            !LuminaGetter.TryGetRow<Item>(request.ActionID % 1_000_000, out var item) ||
            !item.ItemAction.IsValid || !item.ItemAction.Value.Action.IsValid)
            return false;

        return DService.Instance().Condition[ConditionFlag.InFlight] ||
               !item.ItemAction.Value.Action.Value.CanUseWhileMounted;
    }

    private void QueueInteractionDismount(InteractionRequest request)
    {
        var tasks = dismountTasks;
        if (tasks is null || tasks.IsDisposed || !IsInteractionCurrent(request) ||
            !DService.Instance().Condition[ConditionFlag.Mounted] ||
            pendingInteraction == request && tasks.IsBusy)
        {
            return;
        }

        var inFlight = DService.Instance().Condition[ConditionFlag.InFlight];
        var landingPosition = Vector3.Zero;
        if (inFlight && (DService.Instance().ObjectTable.LocalPlayer is not { } player ||
                         !RaycastHelper.TryGetGroundPosition(player.Position, out landingPosition)))
        {
            return;
        }

        mountTasks?.Abort();
        CancelDismount();
        pendingInteraction = request;
        if (inFlight)
        {
            if (interactionLandingController is null)
            {
                var controller = new MovementInputController();
                Activation.Add(controller);
                interactionLandingController = controller;
            }
            var landingController = interactionLandingController;
            landingController.DesiredPosition = landingPosition - Vector3.UnitY;
            landingController.Enabled = true;
            tasks.Enqueue(() =>
            {
                if (!ReferenceEquals(pendingInteraction, request))
                    return true;
                if (!IsInteractionCurrent(request))
                {
                    CancelDismount();
                    return true;
                }
                var condition = DService.Instance().Condition;
                if (condition[ConditionFlag.InFlight] || condition[ConditionFlag.Jumping])
                    return false;
                landingController.Enabled = false;
                return true;
            }, "Land before interaction", 60_000,
                timeoutAction: () => CompleteInteraction(request),
                exceptionAction: () => CompleteInteraction(request));
        }
        tasks.Enqueue(() =>
        {
            if (!ReferenceEquals(pendingInteraction, request))
                return;
            if (!IsInteractionCurrent(request) ||
                DService.Instance().Condition[ConditionFlag.InFlight] ||
                DService.Instance().Condition[ConditionFlag.Jumping])
            {
                CancelDismount();
                return;
            }
            if (!DService.Instance().Condition[ConditionFlag.Mounted])
                return;
            issuingAutomaticAction = true;
            try
            {
                MountCommand.Dismount();
            }
            finally
            {
                issuingAutomaticAction = false;
            }
        }, "Dismount before interaction", 1500,
            timeoutAction: () => CompleteInteraction(request),
            exceptionAction: () => CompleteInteraction(request));
        tasks.Enqueue(() =>
        {
            if (!ReferenceEquals(pendingInteraction, request))
                return true;
            if (!IsInteractionCurrent(request))
            {
                pendingInteraction = null;
                return true;
            }
            var condition = DService.Instance().Condition;
            var manager = ActionManager.Instance();
            if (condition.IsOnMount || condition[ConditionFlag.InFlight] ||
                condition[ConditionFlag.Jumping] || condition[ConditionFlag.Mounting] ||
                condition[ConditionFlag.Mounting71] || manager != null && manager->AnimationLock > 0f)
                return false;

            var rejection = GetInteractionReplayRejection(request);
            if (rejection is not null)
            {
                pendingInteraction = null;
                return true;
            }
            replayingInteraction = true;
            try
            {
                ReplayInteraction(request);
            }
            finally
            {
                replayingInteraction = false;
                pendingInteraction = null;
            }
            return true;
        }, "Replay interaction after dismounting", 1500,
            timeoutAction: () => CompleteInteraction(request),
            exceptionAction: () => CompleteInteraction(request));
    }

    private bool IsInteractionCurrent(InteractionRequest request) =>
        config.DismountOnInteraction && GetInteractionSceneBlockReason() is null && request.ContentID != 0 &&
        request.ContentID == DalamudServices.PlayerState.ContentId &&
        request.TerritoryID == DService.Instance().ClientState.TerritoryType &&
        request.ClassJob == LocalPlayerState.ClassJob;

    private static InteractionRequest? CaptureInteractionInventory(InteractionRequest request)
    {
        if (request.Kind is InteractionKind.Action or InteractionKind.Location &&
            request.ActionType == ActionType.Item && request.ExtraParam != 0xFFFF)
        {
            // UseAction 的物品参数：高字节为背包、低字节为槽位，0xFFFF 表示未指定。
            if (request.ExtraParam > ushort.MaxValue)
                return null;
            request = request with
            {
                InventoryType = (InventoryType)(request.ExtraParam >> 8),
                Slot = request.ExtraParam & 0xFF
            };
        }
        if (request.InventoryType == InventoryType.Invalid)
            return request;
        var inventory = InventoryManager.Instance();
        var item = inventory == null || request.Slot > int.MaxValue
            ? null : inventory->GetInventorySlot(request.InventoryType, (int)request.Slot);
        if (item != null && item->GetItemId() % 1_000_000 == request.ActionID % 1_000_000 && item->Quantity > 0)
            return request with { InventoryItemID = item->GetItemId(), Quantity = item->Quantity };
        return null;
    }

    private static string? GetInteractionReplayRejection(InteractionRequest request)
    {
        var isObjectInteraction = request.Kind is InteractionKind.Object or InteractionKind.OpenObject;
        if (!isObjectInteraction && (request.TargetID is 0 or 0xE0000000) &&
            request.SelectedTargetID != GetInteractionTargetID())
            return "selected-target-changed";
        if (request.TargetID is not (0 or 0xE0000000))
        {
            var objects = GameObjectManager.Instance();
            var target = objects == null ? null : objects->Objects.GetObjectByGameObjectId(request.TargetID);
            if (target == null || !target->GetIsTargetable())
                return "target-unavailable";
            if (isObjectInteraction &&
                (target->BaseId != request.TargetBaseID || target->EventId.Id != request.TargetEventID))
                return "target-identity-changed";
        }
        if (isObjectInteraction)
            return null;
        if (request.InventoryType != InventoryType.Invalid)
        {
            if (request.Kind == InteractionKind.Inventory &&
                ((uint)request.InventoryType > byte.MaxValue || request.Slot > byte.MaxValue))
                return "inventory-slot-not-encodable";
            var inventory = InventoryManager.Instance();
            var item = inventory == null ? null : inventory->GetInventorySlot(request.InventoryType, (int)request.Slot);
            if (item == null || item->GetItemId() != request.InventoryItemID || item->Quantity != request.Quantity)
                return "inventory-item-changed";
        }
        // 仅校验重试对象仍有效；冷却、区域等使用限制由原操作重试后提示。
        return ActionManager.Instance() == null ? "action-manager-unavailable" : null;
    }

    private static void ReplayInteraction(InteractionRequest request)
    {
        switch (request.Kind)
        {
            case InteractionKind.Action:
                ActionManager.Instance()->UseAction(request.ActionType, request.ActionID, request.TargetID,
                    request.ExtraParam, request.QueueState, request.ComboRouteID);
                break;
            case InteractionKind.Location:
                var location = request.Location;
                ActionManager.Instance()->UseActionLocation(request.ActionType, request.ActionID, request.TargetID,
                    &location, request.ExtraParam, request.LocationParam);
                break;
            case InteractionKind.Inventory:
                var extraParam = request.InventoryType == InventoryType.Invalid
                    ? 0xFFFFu : ((uint)request.InventoryType << 8) | request.Slot;
                var itemID = request.InventoryItemID != 0 ? request.InventoryItemID : request.ActionID;
                UseActionManager.Instance().UseAction(
                    ActionType.Item, itemID, request.TargetID, extraParam);
                break;
            case InteractionKind.Object:
            case InteractionKind.OpenObject:
                var objects = GameObjectManager.Instance();
                var target = objects == null ? null : objects->Objects.GetObjectByGameObjectId(request.TargetID);
                var system = TargetSystem.Instance();
                if (system != null && target != null)
                {
                    if (request.Kind == InteractionKind.Object)
                        system->InteractWithObject(target, request.CheckLineOfSight);
                    else
                        system->OpenObjectInteraction(target);
                }
                break;
        }
    }

    private void CompleteInteraction(InteractionRequest request)
    {
        if (ReferenceEquals(pendingInteraction, request))
            CancelDismount();
    }

    private void CancelDismount()
    {
        if (interactionLandingController is { } landingController)
            landingController.Enabled = false;
        pendingInteraction = null;
        dismountTasks?.Abort();
    }

    private static ulong GetInteractionTargetID()
    {
        var system = TargetSystem.Instance();
        var target = system == null ? null : system->Target;
        return target == null ? 0 : target->GetGameObjectId();
    }

    private enum InteractionKind
    {
        Action,
        Location,
        Inventory,
        Object,
        OpenObject
    }

    private sealed record InteractionRequest(InteractionKind Kind)
    {
        public ulong ContentID { get; } = DalamudServices.PlayerState.ContentId;
        public uint TerritoryID { get; } = DService.Instance().ClientState.TerritoryType;
        public uint ClassJob { get; } = LocalPlayerState.ClassJob;
        public ulong SelectedTargetID { get; } = GetInteractionTargetID();
        public ActionType ActionType { get; init; }
        public uint ActionID { get; init; }
        public ulong TargetID { get; init; } = 0xE0000000;
        public uint ExtraParam { get; init; }
        public ActionManager.UseActionMode QueueState { get; init; }
        public uint ComboRouteID { get; init; }
        public Vector3 Location { get; init; }
        public byte LocationParam { get; init; }
        public InventoryType InventoryType { get; init; } = InventoryType.Invalid;
        public uint InventoryItemID { get; init; }
        public uint Slot { get; init; }
        public short InventoryParam { get; init; }
        public int Quantity { get; init; }
        public uint TargetBaseID { get; init; }
        public uint TargetEventID { get; init; }
        public bool CheckLineOfSight { get; init; }
    }
}
