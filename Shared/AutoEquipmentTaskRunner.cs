using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using OmenTools.Extensions;
using OmenTools.OmenService;
using OmniToolbox.Operations;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

internal enum AutoDispatchAction
{
    Skip,
    Cooldown,
    Dispatch
}

internal sealed unsafe class AutoEquipmentTaskRunner
(
    EquipmentOperation       operation,
    int                      autoPriority,
    uint                     pollIntervalMS,
    int                      taskTimeoutMS,
    string                   registrationFailureMessage,
    Func<bool>               isEnabled,
    Func<bool>               isStopping,
    Func<bool>               isAutomationRunning,
    Action                   onTaskTimeout,
    Action                   onTaskException,
    Action                   onStoppingCancel,
    Action                   onInterruptCancel,
    Func<bool>               hasPendingWork,
    Func<AutoDispatchAction> evaluateAutoDispatch,
    Func<bool>               tryStartAuto,
    Func<bool>?              canAccumulateIdle = null,
    Action<long>?            beforeAutoPoll    = null
)
{
    private const long AUTO_IDLE_DELAY_MS       = 2_500;
    private const long AUTO_RETRY_COOLDOWN_MS   = 15_000;
    private const long AUTO_FAILURE_COOLDOWN_MS = 60_000;

    private bool autoTriggered;
    private bool wasInDuty;
    private long idleSinceTick;
    private long autoCooldownUntilTick;

    internal TaskHelper? Tasks { get; private set; }

    internal void Start(FeatureLifetime activation)
    {
        var helper = new TaskHelper { RetryIntervalMS = 100, TimeoutMS = taskTimeoutMS };
        Tasks = helper;
        activation.Add(helper);
        helper.TaskTimeout += _ => onTaskTimeout();
        helper.TaskGetException += _ => onTaskException();
        activation.OnStopping(onStoppingCancel);
        wasInDuty = EquipmentOperation.IsInDuty();
        idleSinceTick = 0;
        autoCooldownUntilTick = 0;
        operation.RegisterAutoParticipant(autoPriority, HasPendingAutoWork);
        activation.OnStopping(() =>
        {
            operation.UnregisterAutoParticipant();
            FrameworkManager.Instance().Unreg(OnAutoUpdate);
        });
        if (!FrameworkManager.Instance().Reg(OnAutoUpdate, pollIntervalMS))
        {
            operation.UnregisterAutoParticipant();
            throw new InvalidOperationException(registrationFailureMessage);
        }
    }

    internal void Stop()
    {
        operation.UnregisterAutoParticipant();
        Tasks = null;
        wasInDuty = false;
        idleSinceTick = 0;
        autoCooldownUntilTick = 0;
        autoTriggered = false;
    }

    internal bool InterruptAutomation()
    {
        if (!operation.IsBusy)
            return false;
        onInterruptCancel();
        return true;
    }

    internal void MarkAutoTriggered(bool isAuto) => autoTriggered = isAuto;

    internal void CompleteAutoAttempt(OperationState state)
    {
        var wasAuto = autoTriggered;
        autoTriggered = false;
        if (!wasAuto)
            return;
        idleSinceTick = 0;
        if (state != OperationState.Succeeded)
            autoCooldownUntilTick = Environment.TickCount64 + AUTO_FAILURE_COOLDOWN_MS;
    }

    internal void ResetCooldown() => autoCooldownUntilTick = 0;

    internal static bool IsPlayerSettled(bool allowMounted = false)
    {
        if (!UIModule.IsScreenReady() || GameState.IsInPVPInstance)
            return false;

        var condition = DalamudServices.Condition;
        if ((!allowMounted && condition[ConditionFlag.Mounted]) || condition[ConditionFlag.RidingPillion] ||
            condition[ConditionFlag.Gathering] || condition[ConditionFlag.Crafting] ||
            condition[ConditionFlag.Occupied39] || condition[ConditionFlag.Occupied] ||
            condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.OccupiedInQuestEvent] ||
            condition[ConditionFlag.MeldingMateria] || condition.IsCasting)
            return false;

        if (DalamudServices.ObjectTable.LocalPlayer is not { IsDead: false, IsCasting: false })
            return false;

        var actionManager = ActionManager.Instance();
        return actionManager != null && actionManager->AnimationLock <= 0;
    }

    private void OnAutoUpdate(IFramework framework)
    {
        if (isStopping() || DalamudServices.IsUnloading)
        {
            idleSinceTick = 0;
            return;
        }

        var now = Environment.TickCount64;
        beforeAutoPoll?.Invoke(now);

        if (Tasks is not { IsDisposed: false, IsBusy: false })
        {
            idleSinceTick = 0;
            return;
        }

        var inDuty = EquipmentOperation.IsInDuty();
        if (inDuty)
        {
            wasInDuty = true;
            idleSinceTick = 0;
            return;
        }

        if (wasInDuty)
        {
            wasInDuty = false;
            autoCooldownUntilTick = 0;
            idleSinceTick = 0;
        }

        if (operation.IsBusy || operation.IsCoordinatorBusy || operation.IsAutoCoolingDown ||
            operation.HasHigherPriorityAutoPending(autoPriority) ||
            isAutomationRunning() ||
            !EquipmentOperation.IsIdleForAutomation() ||
            EquipmentOperationCoordinator.IsNativeMaintenanceOpen() ||
            (canAccumulateIdle is not null && !canAccumulateIdle()))
        {
            idleSinceTick = 0;
            return;
        }

        if (idleSinceTick == 0)
        {
            idleSinceTick = now;
            return;
        }

        if (now - idleSinceTick < AUTO_IDLE_DELAY_MS || now < autoCooldownUntilTick)
            return;

        switch (evaluateAutoDispatch())
        {
            case AutoDispatchAction.Skip:
                return;
            case AutoDispatchAction.Cooldown:
                autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
                return;
            case AutoDispatchAction.Dispatch:
                idleSinceTick = 0;
                if (!tryStartAuto())
                    autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
                break;
        }
    }

    private bool HasPendingAutoWork()
    {
        if (!isEnabled() || isStopping() || DalamudServices.IsUnloading ||
            Tasks is not { IsDisposed: false, IsBusy: false })
            return false;
        if (EquipmentOperation.IsInDuty() || Environment.TickCount64 < autoCooldownUntilTick)
            return false;
        if (EquipmentOperationCoordinator.IsNativeMaintenanceOpen())
            return false;
        return hasPendingWork();
    }
}
