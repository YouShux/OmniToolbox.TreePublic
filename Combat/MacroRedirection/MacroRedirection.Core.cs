using Dalamud.Game.ClientState.Keys;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using LuminaAction = Lumina.Excel.Sheets.Action;
using NativeGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class MacroRedirection
{
    private Hook<ActionManager.Delegates.UseAction>? useActionHook;
    private bool                                     hookErrorLogged;

    private void InstallActionHook(FeatureLifetime activation)
    {
        useActionHook = DalamudServices.Hook.HookFromAddress<ActionManager.Delegates.UseAction>(
            (nint)ActionManager.MemberFunctionPointers.UseAction,
            UseActionDetour);
        activation.Add(useActionHook);
        activation.OnStopping(useActionHook.Disable);
        useActionHook.Enable();
    }

    private bool UseActionDetour
    (
        ActionManager*              actionManager,
        ActionType                  actionType,
        uint                        actionID,
        ulong                       targetID,
        uint                        extraParam,
        ActionManager.UseActionMode mode,
        uint                        comboRouteID,
        bool*                       outOptAreaTargeted
    )
    {
        if (useActionHook is null)
        {
            return false;
        }

        try
        {
            return HandleUseAction(actionManager, actionType, actionID, targetID, extraParam, mode, comboRouteID, outOptAreaTargeted);
        }
        catch (Exception ex)
        {
            if (!hookErrorLogged)
            {
                hookErrorLogged = true;
                DalamudServices.PluginLog.Error(ex, "[MacroRedirection] UseAction hook failed; falling back to original call.");
            }

            return useActionHook.Original(actionManager, actionType, actionID, targetID, extraParam, mode, comboRouteID, outOptAreaTargeted);
        }
    }

    private bool HandleUseAction
    (
        ActionManager*              actionManager,
        ActionType                  actionType,
        uint                        actionID,
        ulong                       targetID,
        uint                        extraParam,
        ActionManager.UseActionMode mode,
        uint                        comboRouteID,
        bool*                       outOptAreaTargeted
    )
    {
        var hook = useActionHook!;
        if (Activation.IsStopping || actionType != ActionType.Action)
        {
            return hook.Original(actionManager, actionType, actionID, targetID, extraParam, mode, comboRouteID, outOptAreaTargeted);
        }

        if (acrRedirectionDisabled && acrExecuting)
        {
            return hook.Original(actionManager, actionType, actionID, targetID, extraParam, mode, comboRouteID, outOptAreaTargeted);
        }

        if (!LuminaGetter.TryGetRow<LuminaAction>(actionID, out var originalAction))
        {
            return hook.Original(actionManager, actionType, actionID, targetID, extraParam, mode, comboRouteID, outOptAreaTargeted);
        }

        if ((uint)mode == 2 && config.EnableMacroQueueing)
        {
            mode = ActionManager.UseActionMode.None;
        }

        var adjustedID = actionManager->GetAdjustedActionId(actionID);
        if (!LuminaGetter.TryGetRow<LuminaAction>(adjustedID, out var adjustedAction))
        {
            return hook.Original(actionManager, actionType, actionID, targetID, extraParam, mode, comboRouteID, outOptAreaTargeted);
        }

        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
        {
            return hook.Original(actionManager, actionType, actionID, targetID, extraParam, mode, comboRouteID, outOptAreaTargeted);
        }

        var matchingEntry = FindMatchingRedirection(actionManager, originalAction.RowId, adjustedID, player.ClassJob.RowId, adjustedAction.IsPvP);
        if (matchingEntry is not null)
        {
            foreach (var targetOption in matchingEntry.TargetPriority)
            {
                if (targetOption == RedirectionTarget.MouseLocation && adjustedAction.TargetArea)
                {
                    if (TryCastGroundAtCursor(actionManager, actionType, adjustedID, targetID, extraParam, mode, comboRouteID, out var result))
                    {
                        return result;
                    }

                    continue;
                }

                var target = ResolveTarget(targetOption);
                if (target is not null && ValidateTarget(player.Address, adjustedAction.RowId, target.Address))
                {
                    if (adjustedAction.TargetArea)
                    {
                        if (CanUseActionOnTarget(adjustedAction.RowId, target.Address) &&
                            CastGroundAtLocation(actionManager, actionType, adjustedID, target.GameObjectID, DEFAULT_TARGET_ID, extraParam, target.Position))
                        {
                            return true;
                        }
                    }
                    else if (CanUseActionOnTarget(adjustedAction.RowId, target.Address))
                    {
                        return hook.Original(actionManager, actionType, actionID, target.GameObjectID, extraParam, mode, comboRouteID, outOptAreaTargeted);
                    }
                }

                if (targetOption == RedirectionTarget.Target && adjustedAction.TargetArea)
                {
                    return CastGroundAtLocation(actionManager, actionType, adjustedID, DEFAULT_TARGET_ID, DEFAULT_TARGET_ID, extraParam, player.Position);
                }

                if (targetOption == RedirectionTarget.FieldMouseover)
                {
                    var fallbackTarget = ResolveTarget(RedirectionTarget.Target);
                    if (fallbackTarget is not null && ValidateTarget(player.Address, adjustedAction.RowId, fallbackTarget.Address))
                    {
                        if (adjustedAction.TargetArea)
                        {
                            if (CanUseActionOnTarget(adjustedAction.RowId, fallbackTarget.Address) &&
                                CastGroundAtLocation(actionManager, actionType, adjustedID, fallbackTarget.GameObjectID, DEFAULT_TARGET_ID, extraParam, fallbackTarget.Position))
                            {
                                return true;
                            }
                        }
                        else if (CanUseActionOnTarget(adjustedAction.RowId, fallbackTarget.Address))
                        {
                            return hook.Original(actionManager, actionType, actionID, fallbackTarget.GameObjectID, extraParam, mode, comboRouteID, outOptAreaTargeted);
                        }
                    }
                }
            }
        }

        if (adjustedAction.TargetArea && config.DefaultCursorMouseover &&
            TryCastGroundAtCursor(actionManager, actionType, adjustedID, targetID, extraParam, mode, comboRouteID, out var cursorResult))
        {
            return cursorResult;
        }

        return hook.Original(actionManager, actionType, actionID, targetID, extraParam, mode, comboRouteID, outOptAreaTargeted);
    }

    private RedirectionEntry? FindMatchingRedirection
    (
        ActionManager* actionManager,
        uint           originalID,
        uint           adjustedID,
        uint           jobID,
        bool           isPVP
    )
    {
        RedirectionEntry? defaultEntry = null;
        foreach (var entry in config.Redirections)
        {
            if (entry.JobID != 0 && entry.JobID != jobID)
            {
                continue;
            }

            if (entry.IsPVP != isPVP)
            {
                continue;
            }

            if (!MatchesAction(actionManager, entry.ActionID, originalID, adjustedID))
            {
                continue;
            }

            if (entry.Modifier == VirtualKey.NO_KEY)
            {
                defaultEntry = entry;
            }
            else if (DalamudServices.KeyState[entry.Modifier])
            {
                return entry;
            }
        }

        return defaultEntry;
    }

    private static bool MatchesAction
    (
        ActionManager* actionManager,
        uint           entryActionID,
        uint           originalID,
        uint           adjustedID
    )
    {
        if (entryActionID == originalID || entryActionID == adjustedID)
        {
            return true;
        }

        var adjustedEntryID = actionManager->GetAdjustedActionId(entryActionID);
        return adjustedEntryID == originalID || adjustedEntryID == adjustedID;
    }

    private IGameObject? ResolveTarget(RedirectionTarget targetType)
    {
        if (targetType == RedirectionTarget.FieldMouseover)
        {
            return TargetManager.MouseOverTarget;
        }

        if (targetType == RedirectionTarget.Crosshair)
        {
            return GetCrosshairTarget();
        }

        if (targetType == RedirectionTarget.MouseLocation)
        {
            return null;
        }

        var pronoun = PronounModule.Instance();
        if (pronoun == null)
        {
            return null;
        }

        var address = targetType switch
        {
            RedirectionTarget.UIMouseover => (nint)pronoun->UiMouseOverTarget,
            RedirectionTarget.Target => (nint)pronoun->ResolvePlaceholder("<t>", 1, 0),
            RedirectionTarget.FocusTarget => (nint)pronoun->ResolvePlaceholder("<f>", 1, 0),
            RedirectionTarget.TargetOfTarget => (nint)pronoun->ResolvePlaceholder("<tt>", 1, 0),
            RedirectionTarget.Self => (nint)pronoun->ResolvePlaceholder("<me>", 1, 0),
            RedirectionTarget.Party2 => (nint)pronoun->ResolvePlaceholder("<2>", 1, 0),
            RedirectionTarget.Party3 => (nint)pronoun->ResolvePlaceholder("<3>", 1, 0),
            RedirectionTarget.Party4 => (nint)pronoun->ResolvePlaceholder("<4>", 1, 0),
            RedirectionTarget.Party5 => (nint)pronoun->ResolvePlaceholder("<5>", 1, 0),
            RedirectionTarget.Party6 => (nint)pronoun->ResolvePlaceholder("<6>", 1, 0),
            RedirectionTarget.Party7 => (nint)pronoun->ResolvePlaceholder("<7>", 1, 0),
            RedirectionTarget.Party8 => (nint)pronoun->ResolvePlaceholder("<8>", 1, 0),
            _ => nint.Zero
        };

        return address == nint.Zero ? null : DalamudServices.ObjectTable.CreateObjectReference(address);
    }

    private IGameObject? GetCrosshairTarget()
    {
        var targetSystem = TargetSystem.Instance();
        if (targetSystem == null)
        {
            return null;
        }

        var address = (nint)targetSystem->GetMouseOverObject(config.CrosshairX, config.CrosshairY);
        return address == nint.Zero ? null : DalamudServices.ObjectTable.CreateObjectReference(address);
    }

    private bool ValidateTarget
    (
        nint playerAddress,
        uint actionID,
        nint targetAddress
    )
    {
        if (!config.RangeCheck)
        {
            return true;
        }

        var err = ActionManager.GetActionInRangeOrLoS(
            actionID,
            (NativeGameObject*)playerAddress,
            (NativeGameObject*)targetAddress);
        if (err is 0 or ERROR_FACING)
        {
            return true;
        }

        if (!config.IgnoreErrors)
        {
            var messageKey = err switch
            {
                ERROR_OUT_OF_LOS => "Feature.MacroRedirection.Error.OutOfLoS",
                ERROR_OUT_OF_RANGE => "Feature.MacroRedirection.Error.OutOfRange",
                _ => "Feature.MacroRedirection.Error.InvalidTarget"
            };
            NotifyHelper.ToastError(OmniLoc.Get(this, messageKey));
        }

        return false;
    }

    private static bool CanUseActionOnTarget
    (
        uint actionID,
        nint targetAddress
    ) => ActionManager.CanUseActionOnTarget(actionID, (NativeGameObject*)targetAddress);

    private bool TryCastGroundAtCursor
    (
        ActionManager*              actionManager,
        ActionType                  actionType,
        uint                        actionID,
        ulong                       targetID,
        uint                        extraParam,
        ActionManager.UseActionMode mode,
        uint                        comboRouteID,
        out bool                    result
    )
    {
        Vector3 location;
        if (!actionManager->GetGroundPositionForCursor(&location))
        {
            result = false;
            return false;
        }

        var status = actionManager->GetActionStatus(actionType, actionID, targetID, true, true, null);
        if (status is not (ACTION_STATUS_OK or ACTION_STATUS_QUEUE_WINDOW))
        {
            result = useActionHook!.Original(actionManager, actionType, actionID, targetID, extraParam, mode, comboRouteID, null);
            return true;
        }

        // 调用原生 UseActionLocation，使 DirectionalActionRelease 等 PreUseActionLocation 监听仍能生效。
        result = actionManager->UseActionLocation(actionType, actionID, targetID, &location, extraParam, 0);
        return true;
    }

    private static bool CastGroundAtLocation
    (
        ActionManager* actionManager,
        ActionType     actionType,
        uint           actionID,
        ulong          statusTargetID,
        ulong          useTargetID,
        uint           extraParam,
        Vector3        location
    )
    {
        var status = actionManager->GetActionStatus(actionType, actionID, statusTargetID, true, true, null);
        if (status is not (ACTION_STATUS_OK or ACTION_STATUS_QUEUE_WINDOW))
        {
            return false;
        }

        return actionManager->UseActionLocation(actionType, actionID, useTargetID, &location, extraParam, 0);
    }
}
