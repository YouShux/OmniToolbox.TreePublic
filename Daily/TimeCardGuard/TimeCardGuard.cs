using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class TimeCardGuard
(
    TimeCardGuard.Settings config,
    Action                 saveConfig,
    AutoLogin?             autoLogin = null
) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Daily
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "Feature.TimeCardGuard.Title",
            ["Description"] = "Feature.TimeCardGuard.Description",
            ["Feature.TimeCardGuard.Action"] = "Feature.TimeCardGuard.Action",
            ["Feature.TimeCardGuard.Action.ReturnToTitle"] = "Feature.TimeCardGuard.Action.ReturnToTitle",
            ["Feature.TimeCardGuard.Action.ExitGame"] = "Feature.TimeCardGuard.Action.ExitGame",
            ["Feature.TimeCardGuard.Action.ShutdownComputer"] = "Feature.TimeCardGuard.Action.ShutdownComputer",
            ["Feature.TimeCardGuard.ActionPrompt.ShutdownComputer"] = "Feature.TimeCardGuard.ActionPrompt.ShutdownComputer",
            ["Feature.TimeCardGuard.IdleMinutes"] = "Feature.TimeCardGuard.IdleMinutes",
            ["Feature.TimeCardGuard.IdleMinutes.Help"] = "Feature.TimeCardGuard.IdleMinutes.Help",
            ["Feature.TimeCardGuard.ConfirmSeconds"] = "Feature.TimeCardGuard.ConfirmSeconds",
            ["Feature.TimeCardGuard.ConfirmSeconds.Help"] = "Feature.TimeCardGuard.ConfirmSeconds.Help",
            ["Feature.TimeCardGuard.Preview"] = "Feature.TimeCardGuard.Preview",
            ["Feature.TimeCardGuard.StatusLabel"] = "Feature.TimeCardGuard.StatusLabel",
            ["Feature.TimeCardGuard.Status.PointCard"] = "Feature.TimeCardGuard.Status.PointCard",
            ["Feature.TimeCardGuard.Status.MonthlyCard"] = "Feature.TimeCardGuard.Status.MonthlyCard",
            ["Feature.TimeCardGuard.Status.NoPaidTime"] = "Feature.TimeCardGuard.Status.NoPaidTime",
            ["Feature.TimeCardGuard.Status.Unknown"] = "Feature.TimeCardGuard.Status.Unknown",
            ["Feature.TimeCardGuard.IdleProgress"] = "Feature.TimeCardGuard.IdleProgress",
            ["Feature.TimeCardGuard.Suppressed"] = "Feature.TimeCardGuard.Suppressed",
            ["Feature.TimeCardGuard.WindowTitle"] = "Feature.TimeCardGuard.WindowTitle",
            ["Feature.TimeCardGuard.PromptMessage"] = "Feature.TimeCardGuard.PromptMessage",
            ["Feature.TimeCardGuard.PromptNote.ReturnToTitle"] = "Feature.TimeCardGuard.PromptNote.ReturnToTitle",
            ["Feature.TimeCardGuard.PromptNote.ShutdownComputer"] = "Feature.TimeCardGuard.PromptNote.ShutdownComputer",
            ["Feature.TimeCardGuard.StayOnline"] = "Feature.TimeCardGuard.StayOnline",
            ["Feature.TimeCardGuard.ExecuteNow"] = "Feature.TimeCardGuard.ExecuteNow",
            ["Feature.TimeCardGuard.Executing"] = "Feature.TimeCardGuard.Executing"
        });

    private TaskHelper?         tasks;
    private AddonEventRegistry? addonEvents;
    private ConfirmationWindow? confirmationWindow;

    private long            lastActivityTickMS;
    private long            lastCaptureTickMS;
    private long            confirmStartTickMS;
    private long            confirmDeadlineTickMS;
    private float           lastNativeInputTimer;
    private Vector3         lastPlayerPosition;
    private uint            lastTerritoryType;
    private bool            hasPlayerPosition;
    private bool            isConfirmationOpen;
    private bool            isPreviewConfirmation;
    private IdleExitAction? pendingExitAction;
    private bool            sawExitDialog;
    private bool            systemShutdownScheduled;

    protected override void OnStart(FeatureLifetime activation)
    {
        NormalizeConfig();

        var taskHelper = new TaskHelper
        {
            RetryIntervalMS = 100,
            TimeoutMS = 30_000
        };
        tasks = taskHelper;
        activation.Add(taskHelper);
        activation.OnStopping(taskHelper.Abort);
        activation.Add(() => tasks = null);

        var window = new ConfirmationWindow(this);
        confirmationWindow = window;
        activation.Add(() => confirmationWindow = null);
        activation.OnStopping(window.Close);
        activation.OnStopping(() => DalamudServices.PluginInterface.UiBuilder.Draw -= window.Draw);
        DalamudServices.PluginInterface.UiBuilder.Draw += window.Draw;

        var events = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        addonEvents = events;
        activation.OnStopping(events.Dispose);
        activation.Add(() => addonEvents = null);
        events.Register(AddonEvent.PostSetup, "CharaSelect", OnLobbyAddon);
        events.Register(AddonEvent.PostRequestedUpdate, "CharaSelect", OnLobbyAddon);
        events.Register(AddonEvent.PostDraw, "CharaSelect", OnLobbyAddon);
        events.Register(AddonEvent.PostSetup, "_CharaSelectRemain", OnLobbyAddon);
        events.Register(AddonEvent.PostRequestedUpdate, "_CharaSelectRemain", OnLobbyAddon);
        events.Register(AddonEvent.PostDraw, "_CharaSelectRemain", OnLobbyAddon);
        events.Register(AddonEvent.PostSetup, "_CharaSelectListMenu", OnLobbyAddon);

        activation.OnStopping(() => DalamudServices.ClientState.Login -= OnLogin);
        activation.OnStopping(() => DalamudServices.ClientState.Logout -= OnLogout);
        DalamudServices.ClientState.Login  += OnLogin;
        DalamudServices.ClientState.Logout += OnLogout;

        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));
        if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate))
        {
            throw new InvalidOperationException("Time card guard update registration failed.");
        }

        isConfirmationOpen      = false;
        isPreviewConfirmation   = false;
        pendingExitAction       = null;
        sawExitDialog           = false;
        systemShutdownScheduled = false;
        lastCaptureTickMS       = 0;
        syncedIdentityAccountID = 0;
        syncedIdentityContentID = 0;

        TryCaptureSubscriptionInfo(force: true);
        SyncIdentitySubscriptionRecords(force: true);
        ResetIdleTracking();
    }

    protected override void OnStop()
    {
        if (pendingExitAction is not null && !DalamudServices.IsUnloading && DalamudServices.ClientState.IsLoggedIn)
        {
            AbortPendingExit(cancelExternalEffects: true);
        }

        isConfirmationOpen    = false;
        isPreviewConfirmation = false;
        pendingExitAction     = null;
        sawExitDialog         = false;
        hasPlayerPosition     = false;
        lastNativeInputTimer  = 0f;
    }

    protected override bool OnInterruptAutomation()
    {
        var interrupted = false;
        if (isConfirmationOpen)
        {
            CancelConfirmation();
            interrupted = true;
        }

        if (pendingExitAction is not null || tasks is { IsBusy: true })
        {
            AbortPendingExit(cancelExternalEffects: true);
            interrupted = true;
        }

        return interrupted;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings() => Panel.Draw(config, this);

    public override bool ResetSettings()
    {
        if (config.IdleMinutes == DEFAULT_IDLE_MINUTES &&
            config.ConfirmSeconds == DEFAULT_CONFIRM_SECONDS &&
            config.TimeoutAction == IdleExitAction.ReturnToTitle)
        {
            return false;
        }

        config.IdleMinutes    = DEFAULT_IDLE_MINUTES;
        config.ConfirmSeconds = DEFAULT_CONFIRM_SECONDS;
        config.TimeoutAction  = IdleExitAction.ReturnToTitle;
        return true;
    }

    internal bool IsExecutingExit => pendingExitAction is not null;

    internal bool IsConfirmationOpen => isConfirmationOpen;

    internal bool IsPreviewConfirmation => isPreviewConfirmation;

    internal IdleExitAction ActiveAction => pendingExitAction ?? config.TimeoutAction;

    internal int ConfiguredIdleMinutes => NormalizeIdleMinutes(config.IdleMinutes);

    internal TimeSpan GetCurrentIdleElapsed()
    {
        if (!IsEnabled || !DalamudServices.ClientState.IsLoggedIn || IsProtectionSuppressed())
        {
            return TimeSpan.Zero;
        }

        var elapsedMS = Math.Max(0L, Environment.TickCount64 - lastActivityTickMS);
        return TimeSpan.FromMilliseconds(elapsedMS);
    }

    internal (double RemainingSeconds, float Progress) GetConfirmationCountdown()
    {
        if (!isConfirmationOpen)
        {
            return (0d, 0f);
        }

        var now = Environment.TickCount64;
        var totalMS = Math.Max(1L, confirmDeadlineTickMS - confirmStartTickMS);
        var remainingMS = Math.Max(0L, confirmDeadlineTickMS - now);
        return (remainingMS / 1000d, Math.Clamp((float)remainingMS / totalMS, 0f, 1f));
    }

    internal void OpenPreviewConfirmation() => OpenConfirmation(isPreview: true);

    internal void CancelConfirmation()
    {
        isConfirmationOpen    = false;
        isPreviewConfirmation = false;
        confirmationWindow?.Close();
        ResetIdleTracking();
    }

    internal void ExecuteConfirmationNow()
    {
        var wasPreview = isPreviewConfirmation;
        isConfirmationOpen    = false;
        isPreviewConfirmation = false;
        confirmationWindow?.Close();

        if (wasPreview)
        {
            return;
        }

        StartExitAction(config.TimeoutAction);
    }

    internal BillingSnapshot GetBillingSnapshot()
    {
        var nowUTC = DateTime.UtcNow;
        if (TryReadLiveSubscriptionInfo(out var liveMonth, out var livePoint))
        {
            return EvaluateBilling(nowUTC, liveMonth, livePoint, nowUTC);
        }

        var record = FindBestSubscriptionRecord();
        if (record is null || AsUTC(record.RecordedAtUTC) == DateTime.MinValue)
        {
            return new(BillingState.Unknown, TimeSpan.Zero);
        }

        return EvaluateBilling(AsUTC(record.RecordedAtUTC), record.MonthSeconds, record.PointSeconds, nowUTC);
    }

    internal bool ShouldProtectCurrentSession() =>
        GetBillingSnapshot().State == BillingState.PointCard;

    internal bool IsProtectionSuppressed()
    {
        if (!DalamudServices.ClientState.IsLoggedIn)
        {
            return true;
        }

        var condition = DalamudServices.Condition;
        return condition[ConditionFlag.InCombat] ||
               condition[ConditionFlag.BoundByDuty] ||
               condition[ConditionFlag.BoundByDuty56] ||
               condition[ConditionFlag.BoundByDuty95] ||
               condition[ConditionFlag.BetweenAreas] ||
               condition[ConditionFlag.BetweenAreas51] ||
               DalamudServices.DutyState.IsDutyStarted;
    }

    internal string FormatActionLabel(IdleExitAction action) => OmniLoc.Get(
        this,
        action switch
        {
            IdleExitAction.ExitGame => "Feature.TimeCardGuard.Action.ExitGame",
            IdleExitAction.ShutdownComputer => "Feature.TimeCardGuard.ActionPrompt.ShutdownComputer",
            _ => "Feature.TimeCardGuard.Action.ReturnToTitle"
        });

    internal string FormatDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return OmniNumberFormatter.FormatMinutes(0);
        }

        if (duration.TotalDays >= 1d)
        {
            return OmniNumberFormatter.FormatDaysHours((long)duration.TotalDays, duration.Hours);
        }

        if (duration.TotalHours >= 1d)
        {
            return OmniNumberFormatter.FormatHoursMinutes((long)duration.TotalHours, duration.Minutes);
        }

        var minutes = Math.Max(1, (int)Math.Ceiling(duration.TotalMinutes));
        return OmniNumberFormatter.FormatMinutes(minutes);
    }

    private void OnLogin()
    {
        if (Activation.IsStopping)
        {
            return;
        }

        TryCaptureSubscriptionInfo(force: true);
        SyncIdentitySubscriptionRecords(force: true);
        ResetIdleTracking();
    }

    private void OnLogout(int type, int code)
    {
        if (!isPreviewConfirmation)
        {
            CancelConfirmation();
        }

        if (pendingExitAction == IdleExitAction.ReturnToTitle)
        {
            autoLogin?.SuspendUntilNextLogin();
        }

        CompletePendingExit();
    }

    private void OnLobbyAddon(AddonEvent type, AddonArgs _)
    {
        if (Activation.IsStopping)
        {
            return;
        }

        TryCaptureSubscriptionInfo(force: type != AddonEvent.PostDraw);
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (Activation.IsStopping)
        {
            return;
        }

        if (pendingExitAction is not null)
        {
            if (!DalamudServices.ClientState.IsLoggedIn)
            {
                CompletePendingExit();
            }
            else if (IsProtectionSuppressed())
            {
                AbortPendingExit(cancelExternalEffects: true);
            }

            return;
        }

        if (isConfirmationOpen)
        {
            UpdateConfirmationState();
            return;
        }

        if (!DalamudServices.ClientState.IsLoggedIn)
        {
            TryCaptureSubscriptionInfo(force: false);
            ResetIdleTracking();
            return;
        }

        SyncIdentitySubscriptionRecords();

        if (IsProtectionSuppressed())
        {
            ResetIdleTracking();
            return;
        }

        if (DetectUserActivity(out var _))
        {
            lastActivityTickMS = Environment.TickCount64;
            return;
        }

        if (!ShouldProtectCurrentSession())
        {
            lastActivityTickMS = Environment.TickCount64;
            return;
        }

        var thresholdMS = NormalizeIdleMinutes(config.IdleMinutes) * 60_000L;
        if (Environment.TickCount64 - lastActivityTickMS >= thresholdMS)
        {
            OpenConfirmation(isPreview: false);
        }
    }

    private void UpdateConfirmationState()
    {
        if (!isPreviewConfirmation)
        {
            if (!DalamudServices.ClientState.IsLoggedIn || IsProtectionSuppressed() || !ShouldProtectCurrentSession())
            {
                CancelConfirmation();
                return;
            }

            if (DetectUserActivity(out var explicitInput) && explicitInput)
            {
                CancelConfirmation();
                return;
            }
        }

        if (Environment.TickCount64 < confirmDeadlineTickMS)
        {
            return;
        }

        if (isPreviewConfirmation)
        {
            CancelConfirmation();
            return;
        }

        ExecuteConfirmationNow();
    }

    private void OpenConfirmation(bool isPreview)
    {
        var now = Environment.TickCount64;
        var confirmSeconds = NormalizeConfirmSeconds(config.ConfirmSeconds);
        isConfirmationOpen    = true;
        isPreviewConfirmation = isPreview;
        confirmStartTickMS    = now;
        confirmDeadlineTickMS = now + (confirmSeconds * 1_000L);
        confirmationWindow?.Open();

        if (!isPreview && !GameState.IsForeground)
        {
            FlashTaskbar();
        }
    }

    private void StartExitAction(IdleExitAction action)
    {
        if (Activation.IsStopping || tasks is null || tasks.IsDisposed ||
            !DalamudServices.ClientState.IsLoggedIn || IsProtectionSuppressed())
        {
            ResetIdleTracking();
            return;
        }

        pendingExitAction = action;
        sawExitDialog     = false;
        tasks.Abort();

        if (action == IdleExitAction.ReturnToTitle)
        {
            autoLogin?.SuppressNextLogoutAutoLogin();
        }
        else if (action == IdleExitAction.ShutdownComputer)
        {
            TryScheduleSystemShutdown();
        }

        var command = ExitsGame(action) ? "/shutdown" : "/logout";
        var prompts = GetExpectedExitPrompts(action);
        var waitStartedAtMS = 0L;
        var fallbackTriggered = false;

        tasks.Enqueue(() =>
        {
            if (Activation.IsStopping || !DalamudServices.ClientState.IsLoggedIn)
            {
                CompletePendingExit();
                return true;
            }

            if (IsProtectionSuppressed())
            {
                AbortPendingExit(cancelExternalEffects: true);
                return true;
            }

            ChatManager.Instance().SendMessage(command);
            return true;
        }, "Send exit command");

        tasks.Enqueue(
            () => TryConfirmExitDialog(prompts),
            "Confirm exit dialog",
            timeoutMS: EXIT_CONFIRM_TIMEOUT_MS,
            timeoutBehaviour: TaskAbortBehaviour.AbortCurrent);

        tasks.Enqueue(
            () =>
            {
                if (Activation.IsStopping || !DalamudServices.ClientState.IsLoggedIn)
                {
                    CompletePendingExit();
                    return true;
                }

                if (IsProtectionSuppressed())
                {
                    AbortPendingExit(cancelExternalEffects: true);
                    return true;
                }

                if (waitStartedAtMS == 0)
                {
                    waitStartedAtMS = Environment.TickCount64;
                }

                if (!sawExitDialog)
                {
                    TryConfirmExitDialog(prompts);
                }

                var maxWaitMS = sawExitDialog ? EXIT_COUNTDOWN_WAIT_TIMEOUT_MS : EXIT_FALLBACK_WAIT_TIMEOUT_MS;
                if (Environment.TickCount64 - waitStartedAtMS >= maxWaitMS)
                {
                    fallbackTriggered = ExecuteFallbackLogout(action);
                    return true;
                }

                return false;
            },
            "Wait for logout completion",
            timeoutMS: EXIT_COUNTDOWN_WAIT_TIMEOUT_MS + 2_000,
            timeoutBehaviour: TaskAbortBehaviour.AbortCurrent,
            timeoutAction: () => fallbackTriggered = ExecuteFallbackLogout(action));

        tasks.Enqueue(() =>
        {
            if (!DalamudServices.ClientState.IsLoggedIn)
            {
                CompletePendingExit();
            }
            else if (fallbackTriggered)
            {
                pendingExitAction = null;
                sawExitDialog     = false;
                ResetIdleTracking();
            }
            else
            {
                AbortPendingExit(cancelExternalEffects: true);
            }

            return true;
        }, "Finish exit action");
    }

    private bool TryConfirmExitDialog(string[] expectedPrompts)
    {
        if (Activation.IsStopping || !DalamudServices.ClientState.IsLoggedIn)
        {
            return true;
        }

        if (IsProtectionSuppressed())
        {
            AbortPendingExit(cancelExternalEffects: true);
            return true;
        }

        if (!AddonHelper.TryGetByName(SELECT_YESNO_ADDON, out var unit) || !unit->IsAddonAndNodesReady())
        {
            return false;
        }

        var addon = (AddonSelectYesno*)unit;
        if (addon->AtkValuesCount == 0 ||
            addon->AtkValues[0].Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) ||
            !addon->AtkValues[0].String.HasValue)
        {
            return false;
        }

        var prompt = NormalizePrompt(new ReadOnlySeStringSpan(addon->AtkValues[0].String.AsSpan()).ExtractText());
        if (prompt.Length == 0 || !MatchesAnyPrompt(prompt, expectedPrompts))
        {
            return false;
        }

        sawExitDialog = true;

        var checkbox = addon->ConfirmCheckBox;
        if (checkbox != null && checkbox->OwnerNode != null && checkbox->OwnerNode->AtkResNode.IsVisible())
        {
            return false;
        }

        var yesButton = addon->YesButton;
        if (yesButton == null || yesButton->OwnerNode == null ||
            !yesButton->OwnerNode->AtkResNode.IsVisible() || !yesButton->IsEnabled)
        {
            return false;
        }

        unit->Callback(0);
        return true;
    }

    private bool ExecuteFallbackLogout(IdleExitAction action)
    {
        if (Activation.IsStopping || !DalamudServices.ClientState.IsLoggedIn)
        {
            CompletePendingExit();
            return false;
        }

        if (IsProtectionSuppressed())
        {
            AbortPendingExit(cancelExternalEffects: true);
            return false;
        }

        var agent = AgentLobby.Instance();
        if (agent != null)
        {
            agent->HandleLogout(ExitsGame(action), 1);
            return true;
        }

        return false;
    }

    private void CompletePendingExit()
    {
        pendingExitAction = null;
        sawExitDialog     = false;
        tasks?.Abort();
        ResetIdleTracking();
    }

    private void AbortPendingExit(bool cancelExternalEffects)
    {
        var abortedAction = pendingExitAction;
        pendingExitAction = null;
        sawExitDialog     = false;
        tasks?.Abort();

        if (cancelExternalEffects)
        {
            if (abortedAction == IdleExitAction.ReturnToTitle)
            {
                autoLogin?.ClearNextLogoutAutoLoginSuppression();
            }

            if (systemShutdownScheduled)
            {
                TryCancelSystemShutdown();
            }
        }

        ResetIdleTracking();
    }

    private void TryScheduleSystemShutdown()
    {
        try
        {
            var shutdownEXE = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName        = shutdownEXE,
                UseShellExecute = false,
                CreateNoWindow  = true,
                WindowStyle     = ProcessWindowStyle.Hidden
            };
            startInfo.ArgumentList.Add("/s");
            startInfo.ArgumentList.Add("/t");
            startInfo.ArgumentList.Add(SYSTEM_SHUTDOWN_DELAY_SECONDS.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add("OmniToolbox TimeCardGuard");

            using var process = Process.Start(startInfo);
            if (process is not null)
            {
                systemShutdownScheduled = true;
            }
            else
            {
                DalamudServices.PluginLog.Warning("[TimeCardGuard] Failed to start shutdown.exe.");
            }
        }
        catch (Exception exception)
        {
            DalamudServices.PluginLog.Error(exception, "[TimeCardGuard] Failed to schedule Windows shutdown.");
        }
    }

    private void TryCancelSystemShutdown()
    {
        systemShutdownScheduled = false;
        try
        {
            var shutdownEXE = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName        = shutdownEXE,
                UseShellExecute = false,
                CreateNoWindow  = true,
                WindowStyle     = ProcessWindowStyle.Hidden
            };
            startInfo.ArgumentList.Add("/a");

            using var process = Process.Start(startInfo);
        }
        catch (Exception exception)
        {
            DalamudServices.PluginLog.Warning(exception, "[TimeCardGuard] Failed to cancel scheduled Windows shutdown.");
        }
    }

    private bool DetectUserActivity(out bool explicitInput)
    {
        explicitInput = false;
        var anyActivity = false;

        var input = UIInputData.Instance();
        if (input != null)
        {
            if (input->KeyboardInputsChanged ||
                input->GamepadInputsButtonsChanged ||
                input->GamepadInputs2ButtonsChanged ||
                input->GamepadInputs.Buttons != 0 ||
                input->GamepadInputs.ButtonsPressed != 0 ||
                input->GamepadInputs.ButtonsReleased != 0 ||
                input->GamepadInputs2.Buttons != 0 ||
                input->GamepadInputs2.ButtonsPressed != 0 ||
                input->GamepadInputs2.ButtonsReleased != 0 ||
                HasStickMovement(input->GamepadInputs.LeftStickX, input->GamepadInputs.LeftStickY,
                    input->GamepadInputs.RightStickX, input->GamepadInputs.RightStickY) ||
                HasStickMovement(input->GamepadInputs2.LeftStickX, input->GamepadInputs2.LeftStickY,
                    input->GamepadInputs2.RightStickX, input->GamepadInputs2.RightStickY))
            {
                anyActivity   = true;
                explicitInput = true;
            }

            ref var cursor = ref input->CursorInputs;
            if (cursor.MouseButtonHeldFlags != 0 ||
                cursor.MouseButtonPressedFlags != 0 ||
                cursor.MouseButtonReleasedFlags != 0 ||
                cursor.MouseWheel != 0)
            {
                anyActivity = true;
            }

            if (cursor.IsGameWindowFocused &&
                (Math.Abs(cursor.DeltaX) >= CURSOR_DELTA_THRESHOLD || Math.Abs(cursor.DeltaY) >= CURSOR_DELTA_THRESHOLD))
            {
                anyActivity = true;
            }
        }

        var inputTimer = InputTimerModule.Instance();
        if (inputTimer != null)
        {
            var currentTimer = inputTimer->InputTimer;
            if (float.IsFinite(currentTimer))
            {
                if (lastNativeInputTimer >= 1f && currentTimer < lastNativeInputTimer - 0.5f)
                {
                    anyActivity = true;
                }

                lastNativeInputTimer = currentTimer;
            }
        }

        if (GameState.IsForeground &&
            !isConfirmationOpen &&
            (ImGui.IsAnyMouseDown() || ImGui.IsAnyItemActive() || ImGui.GetIO().WantTextInput))
        {
            anyActivity = true;
        }

        if (DalamudServices.ObjectTable.LocalPlayer is { } localPlayer)
        {
            var territory = DalamudServices.ClientState.TerritoryType;
            var position = localPlayer.Position;
            if (localPlayer.IsCasting)
            {
                anyActivity   = true;
                explicitInput = true;
            }

            if (hasPlayerPosition && territory == lastTerritoryType)
            {
                var movedSq = Vector3.DistanceSquared(position, lastPlayerPosition);
                if (movedSq > MOVEMENT_THRESHOLD_SQ)
                {
                    anyActivity   = true;
                    explicitInput = true;
                }
            }

            lastPlayerPosition = position;
            lastTerritoryType  = territory;
            hasPlayerPosition  = true;
        }
        else
        {
            hasPlayerPosition = false;
        }

        return anyActivity;
    }

    private void ResetIdleTracking()
    {
        lastActivityTickMS = Environment.TickCount64;
        var inputTimer = InputTimerModule.Instance();
        lastNativeInputTimer = inputTimer != null && float.IsFinite(inputTimer->InputTimer)
            ? inputTimer->InputTimer
            : 0f;

        if (DalamudServices.ObjectTable.LocalPlayer is { } localPlayer)
        {
            lastPlayerPosition = localPlayer.Position;
            lastTerritoryType  = DalamudServices.ClientState.TerritoryType;
            hasPlayerPosition  = true;
        }
        else
        {
            hasPlayerPosition = false;
        }
    }

    private void TryCaptureSubscriptionInfo(bool force)
    {
        var nowTick = Environment.TickCount64;
        if (!force && nowTick - lastCaptureTickMS < CAPTURE_THROTTLE_MS)
        {
            return;
        }

        if (!TryReadLiveSubscriptionInfo(out var monthSeconds, out var pointSeconds))
        {
            return;
        }

        lastCaptureTickMS = nowTick;

        var keys = CollectCurrentIdentityKeys();
        if (keys.Count == 0)
        {
            return;
        }

        var nowUTC = DateTime.UtcNow;
        var changed = false;
        foreach (var key in keys)
        {
            if (config.SubscriptionRecords.TryGetValue(key, out var existing) &&
                existing.MonthSeconds == monthSeconds &&
                existing.PointSeconds == pointSeconds &&
                AsUTC(existing.RecordedAtUTC) != DateTime.MinValue)
            {
                continue;
            }

            config.SubscriptionRecords[key] = new()
            {
                RecordedAtUTC = nowUTC,
                MonthSeconds  = monthSeconds,
                PointSeconds  = pointSeconds
            };
            changed = true;
        }

        if (changed)
        {
            syncedIdentityAccountID = 0;
            syncedIdentityContentID = 0;
            saveConfig();
        }
    }

    private ulong   cachedAccountID;
    private string? cachedAccountKey;
    private ulong   cachedContentID;
    private string? cachedCharacterKey;
    private ulong   syncedIdentityAccountID;
    private ulong   syncedIdentityContentID;

    private string GetAccountKey(ulong accountID)
    {
        if (accountID == cachedAccountID && cachedAccountKey is not null)
        {
            return cachedAccountKey;
        }

        cachedAccountID  = accountID;
        cachedAccountKey = FormatAccountKey(accountID);
        return cachedAccountKey;
    }

    private string GetCharacterKey(ulong contentID)
    {
        if (contentID == cachedContentID && cachedCharacterKey is not null)
        {
            return cachedCharacterKey;
        }

        cachedContentID    = contentID;
        cachedCharacterKey = FormatCharacterKey(contentID);
        return cachedCharacterKey;
    }

    private void SyncIdentitySubscriptionRecords(bool force = false)
    {
        var accountID = GetCurrentAccountID();
        var contentID = GetCurrentContentID();
        if (accountID == 0 || contentID == 0)
        {
            return;
        }

        if (!force && accountID == syncedIdentityAccountID && contentID == syncedIdentityContentID)
        {
            return;
        }

        syncedIdentityAccountID = accountID;
        syncedIdentityContentID = contentID;

        var accountKey = GetAccountKey(accountID);
        var characterKey = GetCharacterKey(contentID);
        var hasAccount = config.SubscriptionRecords.TryGetValue(accountKey, out var accountRecord);
        var hasCharacter = config.SubscriptionRecords.TryGetValue(characterKey, out var characterRecord);
        if (!hasAccount && !hasCharacter)
        {
            return;
        }

        var accountTime = hasAccount && accountRecord is not null ? AsUTC(accountRecord.RecordedAtUTC) : DateTime.MinValue;
        var characterTime = hasCharacter && characterRecord is not null ? AsUTC(characterRecord.RecordedAtUTC) : DateTime.MinValue;

        if (accountTime > characterTime && accountRecord is not null)
        {
            config.SubscriptionRecords[characterKey] = CloneRecord(accountRecord);
            saveConfig();
        }
        else if (characterTime > accountTime && characterRecord is not null)
        {
            config.SubscriptionRecords[accountKey] = CloneRecord(characterRecord);
            saveConfig();
        }
    }

    private SubscriptionRecord? FindBestSubscriptionRecord()
    {
        SubscriptionRecord? best = null;
        var bestTime = DateTime.MinValue;

        var accountID = GetCurrentAccountID();
        if (accountID != 0 &&
            config.SubscriptionRecords.TryGetValue(GetAccountKey(accountID), out var accountRecord))
        {
            var recorded = AsUTC(accountRecord.RecordedAtUTC);
            if (recorded > bestTime)
            {
                best     = accountRecord;
                bestTime = recorded;
            }
        }

        var contentID = GetCurrentContentID();
        if (contentID != 0 &&
            config.SubscriptionRecords.TryGetValue(GetCharacterKey(contentID), out var characterRecord))
        {
            var recorded = AsUTC(characterRecord.RecordedAtUTC);
            if (recorded > bestTime)
            {
                best = characterRecord;
            }
        }

        return best;
    }

    private HashSet<string> CollectCurrentIdentityKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);

        var accountID = GetCurrentAccountID();
        if (accountID != 0)
        {
            keys.Add(FormatAccountKey(accountID));
        }

        var contentID = GetCurrentContentID();
        if (contentID != 0)
        {
            keys.Add(FormatCharacterKey(contentID));
        }

        var agent = AgentLobby.Instance();
        if (agent == null)
        {
            return keys;
        }

        if (agent->HoveredCharacterContentId != 0)
        {
            keys.Add(FormatCharacterKey(agent->HoveredCharacterContentId));
        }

        if (agent->SelectedCharacterContentId != 0)
        {
            keys.Add(FormatCharacterKey(agent->SelectedCharacterContentId));
        }

        var characters = agent->LobbyData.LobbyUIClient.CurrentDataCenterCharacters;
        var count = Math.Min(characters.Count, MAX_LOBBY_CHARACTER_SCAN);
        for (var index = 0; index < count; index++)
        {
            ref var entry = ref characters[index];
            if (entry.ContentId != 0 && entry.DeletedFlag == 0)
            {
                keys.Add(FormatCharacterKey(entry.ContentId));
            }
        }

        return keys;
    }

    private void NormalizeConfig()
    {
        config.IdleMinutes         = NormalizeIdleMinutes(config.IdleMinutes);
        config.ConfirmSeconds      = NormalizeConfirmSeconds(config.ConfirmSeconds);
        config.SubscriptionRecords ??= new(StringComparer.Ordinal);
        if (!Enum.IsDefined(config.TimeoutAction))
        {
            config.TimeoutAction = IdleExitAction.ReturnToTitle;
        }
    }

    // 国服客户端（Region == 4）在 LobbySubscriptionInfo 偏移 +0x10 / +0x18 分别保存月卡/点卡剩余秒数；
    // 进入区服后 LobbyUIClient.SubscriptionInfo 会被客户端清零，因此必须在选角界面读取并持久化。
    private static bool TryReadLiveSubscriptionInfo
    (
        out long monthSeconds,
        out long pointSeconds
    )
    {
        monthSeconds = 0;
        pointSeconds = 0;

        var agent = AgentLobby.Instance();
        if (agent == null || agent->WorldIndex == -1)
        {
            return false;
        }

        var info = agent->LobbyData.LobbyUIClient.SubscriptionInfo;
        if (info == null)
        {
            return false;
        }

        var rawMonth = *(long*)((byte*)info + MONTH_CARD_SECONDS_OFFSET);
        var rawPoint = *(long*)((byte*)info + POINT_CARD_SECONDS_OFFSET);
        if (rawMonth is < 0 or > MAX_SANE_SUBSCRIPTION_SECONDS ||
            rawPoint is < 0 or > MAX_SANE_SUBSCRIPTION_SECONDS)
        {
            return false;
        }

        monthSeconds = rawMonth;
        pointSeconds = rawPoint;
        return true;
    }

    internal static BillingSnapshot EvaluateBilling
    (
        DateTime recordedAtUTC,
        long     monthSeconds,
        long     pointSeconds,
        DateTime nowUTC
    )
    {
        if (monthSeconds > 0)
        {
            var monthExpireUTC = recordedAtUTC.AddSeconds(monthSeconds);
            if (nowUTC < monthExpireUTC)
            {
                return new(BillingState.MonthlyCard, monthExpireUTC - nowUTC);
            }
        }

        if (pointSeconds > 0)
        {
            return new(BillingState.PointCard, TimeSpan.FromSeconds(pointSeconds));
        }

        return new(BillingState.NoPaidTime, TimeSpan.Zero);
    }

    internal static int NormalizeIdleMinutes(int minutes) =>
        Math.Clamp(minutes <= 0 ? DEFAULT_IDLE_MINUTES : minutes, MIN_IDLE_MINUTES, MAX_IDLE_MINUTES);

    internal static int NormalizeConfirmSeconds(int seconds) =>
        Math.Clamp(seconds <= 0 ? DEFAULT_CONFIRM_SECONDS : seconds, MIN_CONFIRM_SECONDS, MAX_CONFIRM_SECONDS);

    private static ulong GetCurrentAccountID()
    {
        var accountInfo = AccountInfo.Instance();
        if (accountInfo != null && accountInfo->AccountID != 0)
        {
            return accountInfo->AccountID;
        }

        return LocalPlayerState.AccountID;
    }

    private static ulong GetCurrentContentID()
    {
        var contentID = LocalPlayerState.ContentID;
        if (contentID != 0)
        {
            return contentID;
        }

        return DalamudServices.PlayerState.IsLoaded ? DalamudServices.PlayerState.ContentId : 0;
    }

    private static bool ExitsGame(IdleExitAction action) =>
        action is IdleExitAction.ExitGame or IdleExitAction.ShutdownComputer;

    private static string[] GetExpectedExitPrompts(IdleExitAction action)
    {
        var exitsGame = ExitsGame(action);
        var primaryRow = exitsGame ? ADDON_SHUTDOWN_PROMPT : ADDON_LOGOUT_PROMPT;
        var queuedRow = exitsGame ? ADDON_QUEUED_SHUTDOWN_PROMPT : ADDON_QUEUED_LOGOUT_PROMPT;
        return
        [
            NormalizePrompt(LuminaWrapper.GetAddonText(primaryRow)),
            NormalizePrompt(LuminaWrapper.GetAddonText(queuedRow))
        ];
    }

    private static bool MatchesAnyPrompt
    (
        string   prompt,
        string[] expectedPrompts
    )
    {
        foreach (var expected in expectedPrompts)
        {
            if (expected.Length > 0 && string.Equals(prompt, expected, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizePrompt(string text) =>
        text.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();

    private static bool HasStickMovement
    (
        int leftX,
        int leftY,
        int rightX,
        int rightY
    ) =>
        Math.Abs(leftX) > STICK_DEADZONE ||
        Math.Abs(leftY) > STICK_DEADZONE ||
        Math.Abs(rightX) > STICK_DEADZONE ||
        Math.Abs(rightY) > STICK_DEADZONE;

    private static string FormatAccountKey(ulong accountID) =>
        $"account:{accountID.ToString(CultureInfo.InvariantCulture)}";

    private static string FormatCharacterKey(ulong contentID) =>
        $"character:{contentID.ToString(CultureInfo.InvariantCulture)}";

    private static SubscriptionRecord CloneRecord(SubscriptionRecord source) => new()
    {
        RecordedAtUTC = AsUTC(source.RecordedAtUTC),
        MonthSeconds  = source.MonthSeconds,
        PointSeconds  = source.PointSeconds
    };

    private static DateTime AsUTC(DateTime value) =>
        value == DateTime.MinValue
            ? DateTime.MinValue
            : value.Kind == DateTimeKind.Utc
                ? value
                : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static void FlashTaskbar()
    {
        using var process = Process.GetCurrentProcess();
        var window = process.MainWindowHandle;
        if (window == nint.Zero)
        {
            return;
        }

        var info = new FlashWindowInfo
        {
            Size = (uint)Marshal.SizeOf<FlashWindowInfo>(),
            Window = window,
            Flags = FLASH_ALL | FLASH_TIMER_NO_FOREGROUND,
            Count = 5
        };
        FlashWindowEx(ref info);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashWindowInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashWindowInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    public enum IdleExitAction
    {
        ReturnToTitle,
        ExitGame,
        ShutdownComputer
    }

    internal enum BillingState
    {
        Unknown,
        MonthlyCard,
        PointCard,
        NoPaidTime
    }

    internal readonly record struct BillingSnapshot
    (
        BillingState State,
        TimeSpan     Remaining
    );

    public sealed class SubscriptionRecord
    {
        public DateTime RecordedAtUTC { get; set; } = DateTime.MinValue;

        public long MonthSeconds { get; set; }

        public long PointSeconds { get; set; }
    }

    public sealed class Settings
    {
        public int IdleMinutes { get; set; } = DEFAULT_IDLE_MINUTES;

        public int ConfirmSeconds { get; set; } = DEFAULT_CONFIRM_SECONDS;

        public IdleExitAction TimeoutAction { get; set; } = IdleExitAction.ReturnToTitle;

        public Dictionary<string, SubscriptionRecord> SubscriptionRecords { get; set; } = new(StringComparer.Ordinal);
    }

    #region 常量

    internal const int DEFAULT_IDLE_MINUTES = 10;
    internal const int MIN_IDLE_MINUTES = 5;
    internal const int MAX_IDLE_MINUTES = 30;

    internal const int DEFAULT_CONFIRM_SECONDS = 30;
    internal const int MIN_CONFIRM_SECONDS = 5;
    internal const int MAX_CONFIRM_SECONDS = 120;

    private const int MONTH_CARD_SECONDS_OFFSET = 0x10;
    private const int POINT_CARD_SECONDS_OFFSET = 0x18;
    private const long MAX_SANE_SUBSCRIPTION_SECONDS = 400L * 24 * 60 * 60;
    private const int MAX_LOBBY_CHARACTER_SCAN = 64;

    private const long CAPTURE_THROTTLE_MS = 1_000;
    private const int CURSOR_DELTA_THRESHOLD = 3;
    private const int STICK_DEADZONE = 15;
    private const float MOVEMENT_THRESHOLD_SQ = 0.25f;

    private const int EXIT_CONFIRM_TIMEOUT_MS = 3_000;
    private const int EXIT_FALLBACK_WAIT_TIMEOUT_MS = 6_000;
    private const int EXIT_COUNTDOWN_WAIT_TIMEOUT_MS = 25_000;
    internal const int SYSTEM_SHUTDOWN_DELAY_SECONDS = 30;

    private const uint ADDON_LOGOUT_PROMPT = 115;
    private const uint ADDON_SHUTDOWN_PROMPT = 116;
    private const uint ADDON_QUEUED_LOGOUT_PROMPT = 17531;
    private const uint ADDON_QUEUED_SHUTDOWN_PROMPT = 17532;
    private const string SELECT_YESNO_ADDON = "SelectYesno";

    private const uint FLASH_ALL = 3;
    private const uint FLASH_TIMER_NO_FOREGROUND = 12;

    #endregion
}
