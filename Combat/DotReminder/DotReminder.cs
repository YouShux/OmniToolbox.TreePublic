using System.Diagnostics;
using System.Globalization;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaStatus = Lumina.Excel.Sheets.Status;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class DotReminder
(
    DotReminder.Settings config,
    Action               saveConfig
) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "DotReminderTitle",
            ["Description"] = "DotReminderDescription",
            ["Feature.DotReminder.DefaultThreshold"] = "Feature.DotReminder.DefaultThreshold",
            ["Feature.DotReminder.DefaultThreshold.Help"] = "Feature.DotReminder.DefaultThreshold.Help",
            ["Feature.DotReminder.MinTargetHP"] = "Feature.DotReminder.MinTargetHP",
            ["Feature.DotReminder.MinTargetHP.Help"] = "Feature.DotReminder.MinTargetHP.Help",
            ["Feature.DotReminder.KeepHighlightAfterExpire"] = "Feature.DotReminder.KeepHighlightAfterExpire",
            ["Feature.DotReminder.KeepHighlightAfterExpire.Help"] = "Feature.DotReminder.KeepHighlightAfterExpire.Help",
            ["Feature.DotReminder.RemindWhenMissing"] = "Feature.DotReminder.RemindWhenMissing",
            ["Feature.DotReminder.RemindWhenMissing.Help"] = "Feature.DotReminder.RemindWhenMissing.Help",
            ["Feature.DotReminder.TrackFocusTarget"] = "Feature.DotReminder.TrackFocusTarget",
            ["Feature.DotReminder.TrackFocusTarget.Help"] = "Feature.DotReminder.TrackFocusTarget.Help",
            ["Feature.DotReminder.HighlightHotbarAction"] = "Feature.DotReminder.HighlightHotbarAction",
            ["Feature.DotReminder.HighlightHotbarAction.Help"] = "Feature.DotReminder.HighlightHotbarAction.Help",
            ["Feature.DotReminder.HighlightTargetStatus"] = "Feature.DotReminder.HighlightTargetStatus",
            ["Feature.DotReminder.HighlightTargetStatus.Help"] = "Feature.DotReminder.HighlightTargetStatus.Help",
            ["Feature.DotReminder.AlwaysMarkOwnDot"] = "Feature.DotReminder.AlwaysMarkOwnDot",
            ["Feature.DotReminder.AlwaysMarkOwnDot.Help"] = "Feature.DotReminder.AlwaysMarkOwnDot.Help",
            ["Feature.DotReminder.ShowFloatingAlert"] = "Feature.DotReminder.ShowFloatingAlert",
            ["Feature.DotReminder.ShowFloatingAlert.Help"] = "Feature.DotReminder.ShowFloatingAlert.Help",
            ["Feature.DotReminder.LockFloatingAlert"] = "Feature.DotReminder.LockFloatingAlert",
            ["Feature.DotReminder.LockFloatingAlert.Help"] = "Feature.DotReminder.LockFloatingAlert.Help",
            ["Feature.DotReminder.FloatingAlertScale"] = "Feature.DotReminder.FloatingAlertScale",
            ["Feature.DotReminder.ResetPosition"] = "Feature.DotReminder.ResetPosition",
            ["Feature.DotReminder.PlaySoundAlert"] = "Feature.DotReminder.PlaySoundAlert",
            ["Feature.DotReminder.TestSound"] = "Feature.DotReminder.TestSound",
            ["Feature.DotReminder.ShowGimmickBanner"] = "Feature.DotReminder.ShowGimmickBanner",
            ["Feature.DotReminder.ShowGimmickBanner.Help"] = "Feature.DotReminder.ShowGimmickBanner.Help",
            ["Feature.DotReminder.PresetsHeader"] = "Feature.DotReminder.PresetsHeader",
            ["Feature.DotReminder.CustomHeader"] = "Feature.DotReminder.CustomHeader",
            ["Feature.DotReminder.Column.Enable"] = "Feature.DotReminder.Column.Enable",
            ["Feature.DotReminder.Column.Job"] = "Feature.DotReminder.Column.Job",
            ["Feature.DotReminder.Column.Status"] = "Feature.DotReminder.Column.Status",
            ["Feature.DotReminder.Column.Action"] = "Feature.DotReminder.Column.Action",
            ["Feature.DotReminder.Column.Threshold"] = "Feature.DotReminder.Column.Threshold",
            ["Feature.DotReminder.Column.Operation"] = "Feature.DotReminder.Column.Operation",
            ["Feature.DotReminder.FollowGlobal"] = "Feature.DotReminder.FollowGlobal",
            ["Feature.DotReminder.AllJobs"] = "Feature.DotReminder.AllJobs",
            ["Feature.DotReminder.CustomStatusID"] = "Feature.DotReminder.CustomStatusID",
            ["Feature.DotReminder.CustomActionID"] = "Feature.DotReminder.CustomActionID",
            ["Feature.DotReminder.CustomJob"] = "Feature.DotReminder.CustomJob",
            ["Feature.DotReminder.AddRule"] = "Feature.DotReminder.AddRule",
            ["Feature.DotReminder.InvalidCustomRule"] = "Feature.DotReminder.InvalidCustomRule",
            ["Feature.DotReminder.DuplicateCustomRule"] = "Feature.DotReminder.DuplicateCustomRule",
            ["Feature.DotReminder.Status.Expired"] = "Feature.DotReminder.Status.Expired",
            ["Feature.DotReminder.Status.Missing"] = "Feature.DotReminder.Status.Missing",
            ["Feature.DotReminder.Badge.Focus"] = "Feature.DotReminder.Badge.Focus",
            ["Feature.DotReminder.Preview.DragHint"] = "Feature.DotReminder.Preview.DragHint",
            ["Feature.DotReminder.Banner.Expiring"] = "Feature.DotReminder.Banner.Expiring",
            ["Feature.DotReminder.Banner.Expired"] = "Feature.DotReminder.Banner.Expired",
            ["Feature.DotReminder.Banner.Missing"] = "Feature.DotReminder.Banner.Missing",
            ["Feature.DotReminder.Banner.FocusPrefix"] = "Feature.DotReminder.Banner.FocusPrefix"
        });

    private readonly HashSet<uint>                       highlightedActions    = [];
    private readonly Dictionary<uint, HashSet<string>>   appliedDotsByEntity   = [];
    private readonly HashSet<(uint EntityID, string Key)> notifiedCycles       = [];
    private readonly List<FloatingAlertItem>             activeAlerts          = [];
    private readonly List<TargetStatusHighlight>         primaryStatusMarks    = [];
    private readonly List<TargetStatusHighlight>         focusStatusMarks      = [];
    private readonly List<ActiveStatusSnapshot>          scratchStatuses       = [];
    private readonly Dictionary<uint, uint[]>            customComboCache      = [];
    private readonly Panel                               panel                 = new();
    private readonly Overlay                             overlay               = new();
    private Hook<ActionManager.Delegates.IsActionHighlighted>?         IsActionHighlightedHook;
    private Hook<RaptureHotbarModule.Delegates.PrepareSlotForRender>?  PrepareSlotForRenderHook;
    private Hook<RaptureMacroModule.Delegates.SetSavePendingFlag>?     MacroSavePendingHook;
    private long                                                       pulseStartTimestamp;
    private long                                         lastSoundTimestamp;
    private long                                         lastBannerTimestamp;
    private bool                                         wasInCombat;

    public override bool HasSettings => true;

    protected override void OnStart(FeatureLifetime activation)
    {
        config.Normalize();
        ClearRuntimeState();
        pulseStartTimestamp = Stopwatch.GetTimestamp();

        activation.OnStopping(() =>
        {
            FrameworkManager.Instance().Unreg(OnFrameworkUpdate);
            DalamudServices.PluginInterface.UiBuilder.Draw -= DrawOverlay;
            IsActionHighlightedHook?.Disable();
            PrepareSlotForRenderHook?.Disable();
            MacroSavePendingHook?.Disable();
        });
        activation.Add(() =>
        {
            IsActionHighlightedHook?.Dispose();
            IsActionHighlightedHook = null;
            PrepareSlotForRenderHook?.Dispose();
            PrepareSlotForRenderHook = null;
            MacroSavePendingHook?.Dispose();
            MacroSavePendingHook = null;
            ClearRuntimeState();
            ClearMacroCaches(releaseLookupTables: true);
            customComboCache.Clear();
        });

        IsActionHighlightedHook = DalamudServices.Hook.HookFromAddress<ActionManager.Delegates.IsActionHighlighted>(
            ActionManager.MemberFunctionPointers.IsActionHighlighted,
            OnIsActionHighlighted);
        PrepareSlotForRenderHook = DalamudServices.Hook.HookFromAddress<RaptureHotbarModule.Delegates.PrepareSlotForRender>(
            RaptureHotbarModule.MemberFunctionPointers.PrepareSlotForRender,
            OnPrepareSlotForRender);
        MacroSavePendingHook = DalamudServices.Hook.HookFromAddress<RaptureMacroModule.Delegates.SetSavePendingFlag>(
            RaptureMacroModule.MemberFunctionPointers.SetSavePendingFlag,
            OnMacroSavePending);

        if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, UPDATE_INTERVAL_MS))
        {
            throw new InvalidOperationException("DotReminder framework update registration failed.");
        }

        DalamudServices.PluginInterface.UiBuilder.Draw += DrawOverlay;
        IsActionHighlightedHook.Enable();
        PrepareSlotForRenderHook.Enable();
        MacroSavePendingHook.Enable();
    }

    public override bool DrawSettings()
    {
        var changed = panel.Draw(this, config, overlay.RequestPositionSync);
        if (changed)
        {
            config.Normalize();
            customComboCache.Clear();
        }

        return changed;
    }

    public override bool ResetSettings()
    {
        config.ResetToDefaults();
        overlay.RequestPositionSync();
        customComboCache.Clear();
        ClearRuntimeState();
        return true;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        try
        {
            EvaluateCombatState();
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Debug(ex, "DotReminder update failed.");
        }
    }

    private void DrawOverlay()
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        try
        {
            var elapsed = Stopwatch.GetElapsedTime(pulseStartTimestamp).TotalSeconds;
            if (overlay.Draw(
                    this,
                    config,
                    primaryStatusMarks,
                    focusStatusMarks,
                    activeAlerts,
                    elapsed))
            {
                saveConfig();
            }
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Debug(ex, "DotReminder overlay draw failed.");
        }
    }

    private bool OnIsActionHighlighted
    (
        ActionManager* thisPtr,
        ActionType     actionType,
        uint           actionID
    )
    {
        try
        {
            if (config.HighlightHotbarAction &&
                actionType == ActionType.Action &&
                highlightedActions.Count > 0 &&
                highlightedActions.Contains(actionID))
            {
                return true;
            }
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Error(ex, "DotReminder IsActionHighlighted failed.");
        }

        return IsActionHighlightedHook!.Original(thisPtr, actionType, actionID);
    }

    private void EvaluateCombatState()
    {
        highlightedActions.Clear();
        activeAlerts.Clear();
        primaryStatusMarks.Clear();
        focusStatusMarks.Clear();

        if (!DalamudServices.ClientState.IsLoggedIn ||
            DalamudServices.Condition.IsBetweenAreas ||
            GameState.IsInPVPArea)
        {
            if (wasInCombat)
            {
                ClearCombatTracking();
            }

            return;
        }

        var inCombat = DalamudServices.Condition[ConditionFlag.InCombat];
        if (!inCombat)
        {
            if (wasInCombat)
            {
                ClearCombatTracking();
            }

            return;
        }

        wasInCombat = true;

        var localPlayer = Control.GetLocalPlayer();
        var actionManager = ActionManager.Instance();
        var targetSystem = TargetSystem.Instance();
        if (localPlayer == null || actionManager == null || targetSystem == null)
        {
            return;
        }

        var localCharacter = &localPlayer->Character;
        var localEntityID = localCharacter->GameObject.EntityId;
        var classJobID = (uint)localCharacter->CharacterData.ClassJob;
        var playerLevel = localCharacter->CharacterData.Level;
        if (localEntityID == 0 || classJobID == 0)
        {
            return;
        }

        var hasEukrasia = HasLocalStatus(localCharacter, STATUS_EUKRASIA);

        var primaryTarget = GetPrimaryTarget(targetSystem);
        uint primaryEntityID = 0;
        if (TryGetValidEnemyTarget(primaryTarget, out var primaryCharacter))
        {
            primaryEntityID = primaryCharacter->GameObject.EntityId;
            EvaluateTarget(
                primaryCharacter,
                actionManager,
                localEntityID,
                classJobID,
                playerLevel,
                hasEukrasia,
                isFocusTarget: false,
                primaryStatusMarks);
        }

        if (config.TrackFocusTarget)
        {
            var focusTarget = targetSystem->FocusTarget;
            if (TryGetValidEnemyTarget(focusTarget, out var focusCharacter) &&
                focusCharacter->GameObject.EntityId != primaryEntityID)
            {
                EvaluateTarget(
                    focusCharacter,
                    actionManager,
                    localEntityID,
                    classJobID,
                    playerLevel,
                    hasEukrasia,
                    isFocusTarget: true,
                    focusStatusMarks);
            }
        }
    }

    private void EvaluateTarget
    (
        Character*                  target,
        ActionManager*              actionManager,
        uint                        localEntityID,
        uint                        classJobID,
        byte                        playerLevel,
        bool                        hasEukrasia,
        bool                        isFocusTarget,
        List<TargetStatusHighlight> statusMarks
    )
    {
        var entityID = target->GameObject.EntityId;
        var statusManager = target->GetStatusManager();
        if (entityID == 0 || statusManager == null)
        {
            return;
        }

        scratchStatuses.Clear();
        var statuses = statusManager->Status;
        for (var index = 0; index < statuses.Length; index++)
        {
            var status = statuses[index];
            if (status.StatusId == 0 ||
                status.SourceObject.ObjectId != localEntityID ||
                !float.IsFinite(status.RemainingTime) ||
                status.RemainingTime <= 0f)
            {
                continue;
            }

            scratchStatuses.Add(new(status.StatusId, status.Param, status.RemainingTime));
        }

        var meetsHPThreshold = MeetsMinTargetHP(target);

        for (var index = 0; index < BuiltinPresets.Length; index++)
        {
            var preset = BuiltinPresets[index];
            if (!preset.MatchesJob(classJobID) ||
                playerLevel < preset.UnlockLevel ||
                !config.IsPresetEnabled(preset.ID))
            {
                continue;
            }

            var hasStatus = TryFindMatchingPresetStatus(preset, scratchStatuses, out var activeStatus);
            if (hasStatus)
            {
                MarkDotApplied(entityID, preset.ID);
            }

            if (!meetsHPThreshold)
            {
                continue;
            }

            var threshold = preset.ResolveThreshold(config);
            var wasApplied = WasDotApplied(entityID, preset.ID);
            var state = EvaluateDotState(
                hasStatus,
                activeStatus.RemainingSeconds,
                threshold,
                wasApplied,
                config.KeepHighlightAfterExpire,
                config.RemindWhenMissing);

            if (state == RuleAlertKind.ActiveHealthy)
            {
                notifiedCycles.Remove((entityID, preset.ID));
                if (config.HighlightTargetStatus && config.AlwaysMarkOwnDotOnTarget)
                {
                    AddTargetStatusMark(statusMarks, activeStatus, isUrgent: false);
                }

                continue;
            }

            if (state == RuleAlertKind.None)
            {
                continue;
            }

            var probeActionID = preset.Behavior == PresetBehavior.Eukrasia
                ? ACTION_EUKRASIAN_DOSIS
                : preset.ActionIDs[0];
            if (!hasStatus && !CanTargetAcceptOffensiveAction(probeActionID, &target->GameObject))
            {
                continue;
            }

            if (state == RuleAlertKind.Expiring && config.HighlightTargetStatus)
            {
                AddTargetStatusMark(statusMarks, activeStatus, isUrgent: true);
            }

            var displayActionID = ResolvePresetHighlightAndDisplayAction(
                preset,
                actionManager,
                playerLevel,
                hasEukrasia,
                state,
                !isFocusTarget);

            var statusIDForLabel = hasStatus ? activeStatus.StatusID : preset.DisplayStatusID;
            AddOrMergeAlert(new(
                displayActionID,
                statusIDForLabel,
                state,
                hasStatus ? activeStatus.RemainingSeconds : 0f,
                isFocusTarget));

            TryFireOneShotNotifications(entityID, preset.ID, statusIDForLabel, displayActionID, state, activeStatus.RemainingSeconds, isFocusTarget);
        }

        for (var index = 0; index < config.CustomRules.Count; index++)
        {
            var rule = config.CustomRules[index];
            if (!rule.Enabled ||
                rule.StatusID == 0 ||
                rule.ActionID == 0 ||
                (rule.ClassJobID != 0 && rule.ClassJobID != classJobID))
            {
                continue;
            }

            var ruleKey = $"custom:{rule.StatusID}:{rule.ActionID}";
            var hasStatus = TryFindExactStatus(rule.StatusID, scratchStatuses, out var activeStatus);
            if (hasStatus)
            {
                MarkDotApplied(entityID, ruleKey);
            }

            if (!meetsHPThreshold)
            {
                continue;
            }

            var state = EvaluateDotState(
                hasStatus,
                activeStatus.RemainingSeconds,
                rule.ThresholdSeconds,
                WasDotApplied(entityID, ruleKey),
                config.KeepHighlightAfterExpire,
                config.RemindWhenMissing);

            if (state == RuleAlertKind.ActiveHealthy)
            {
                notifiedCycles.Remove((entityID, ruleKey));
                if (config.HighlightTargetStatus && config.AlwaysMarkOwnDotOnTarget)
                {
                    AddTargetStatusMark(statusMarks, activeStatus, isUrgent: false);
                }

                continue;
            }

            if (state == RuleAlertKind.None)
            {
                continue;
            }

            var resolvedAction = actionManager->GetAdjustedActionId(rule.ActionID);
            if (resolvedAction == 0)
            {
                resolvedAction = rule.ActionID;
            }

            if (!hasStatus && !CanTargetAcceptOffensiveAction(resolvedAction, &target->GameObject))
            {
                continue;
            }

            if (state == RuleAlertKind.Expiring && config.HighlightTargetStatus)
            {
                AddTargetStatusMark(statusMarks, activeStatus, isUrgent: true);
            }

            if (!isFocusTarget && config.HighlightHotbarAction)
            {
                HighlightCustomRuleAction(actionManager, rule.ActionID, resolvedAction);
            }

            AddOrMergeAlert(new(
                resolvedAction,
                rule.StatusID,
                state,
                hasStatus ? activeStatus.RemainingSeconds : 0f,
                isFocusTarget));

            TryFireOneShotNotifications(entityID, ruleKey, rule.StatusID, resolvedAction, state, activeStatus.RemainingSeconds, isFocusTarget);
        }
    }

    private uint ResolvePresetHighlightAndDisplayAction
    (
        PresetDefinition preset,
        ActionManager*   actionManager,
        byte             playerLevel,
        bool             hasEukrasia,
        RuleAlertKind    state,
        bool             applyHotbarHighlight
    )
    {
        switch (preset.Behavior)
        {
            case PresetBehavior.Eukrasia:
                if (!hasEukrasia)
                {
                    if (applyHotbarHighlight && config.HighlightHotbarAction)
                    {
                        highlightedActions.Add(ACTION_EUKRASIA);
                    }

                    return ACTION_EUKRASIA;
                }

                if (applyHotbarHighlight && config.HighlightHotbarAction)
                {
                    for (var index = 0; index < EukrasiaFollowUpIDs.Length; index++)
                    {
                        highlightedActions.Add(EukrasiaFollowUpIDs[index]);
                    }
                }

                return ResolveDisplayActionID(actionManager, EukrasiaFollowUpIDs[..3], playerLevel);

            case PresetBehavior.BardIronJaws:
                if (state == RuleAlertKind.Expiring &&
                    preset.RefreshActionID != 0 &&
                    playerLevel >= preset.RefreshUnlockLevel)
                {
                    if (applyHotbarHighlight && config.HighlightHotbarAction)
                    {
                        highlightedActions.Add(preset.RefreshActionID);
                    }

                    return preset.RefreshActionID;
                }

                if (applyHotbarHighlight && config.HighlightHotbarAction)
                {
                    AddHighlightCandidates(actionManager, preset.ActionIDs);
                }

                return ResolveDisplayActionID(actionManager, preset.ActionIDs, playerLevel);

            case PresetBehavior.DragoonCombo:
                if (applyHotbarHighlight && config.HighlightHotbarAction && !IsMidDragoonCombo(actionManager))
                {
                    AddHighlightCandidates(actionManager, DragoonComboStarters);
                }

                return ResolveDisplayActionID(actionManager, preset.ActionIDs, playerLevel);

            default:
                if (applyHotbarHighlight && config.HighlightHotbarAction)
                {
                    AddHighlightCandidates(actionManager, preset.ActionIDs);
                }

                return ResolveDisplayActionID(actionManager, preset.ActionIDs, playerLevel);
        }
    }

    private void HighlightCustomRuleAction
    (
        ActionManager* actionManager,
        uint           rawActionID,
        uint           resolvedActionID
    )
    {
        var chain = GetOrBuildComboChain(resolvedActionID);
        if (chain.Length > 1)
        {
            for (var index = 1; index < chain.Length; index++)
            {
                if (IsActionHighlightedHook!.Original(actionManager, ActionType.Action, chain[index]))
                {
                    return;
                }
            }

            highlightedActions.Add(chain[0]);
            var adjustedStarter = actionManager->GetAdjustedActionId(chain[0]);
            if (adjustedStarter != 0)
            {
                highlightedActions.Add(adjustedStarter);
            }

            return;
        }

        highlightedActions.Add(rawActionID);
        highlightedActions.Add(resolvedActionID);
    }

    private void AddHighlightCandidates
    (
        ActionManager*     actionManager,
        ReadOnlySpan<uint> actionIDs
    )
    {
        for (var index = 0; index < actionIDs.Length; index++)
        {
            var id = actionIDs[index];
            highlightedActions.Add(id);
            var adjusted = actionManager->GetAdjustedActionId(id);
            if (adjusted != 0)
            {
                highlightedActions.Add(adjusted);
            }
        }
    }

    private bool IsMidDragoonCombo(ActionManager* actionManager)
    {
        for (var index = 0; index < DragoonComboMiddle.Length; index++)
        {
            if (IsActionHighlightedHook!.Original(actionManager, ActionType.Action, DragoonComboMiddle[index]))
            {
                return true;
            }
        }

        for (var index = 0; index < DragoonComboFinishers.Length; index++)
        {
            if (IsActionHighlightedHook!.Original(actionManager, ActionType.Action, DragoonComboFinishers[index]))
            {
                return true;
            }
        }

        return false;
    }

    private uint[] GetOrBuildComboChain(uint actionID)
    {
        if (customComboCache.TryGetValue(actionID, out var cached))
        {
            return cached;
        }

        var chain = new List<uint>(4);
        var current = actionID;
        for (var depth = 0; depth < 6 && current != 0; depth++)
        {
            if (chain.Contains(current) || !LuminaGetter.TryGetRow<LuminaAction>(current, out var row))
            {
                break;
            }

            chain.Add(current);
            current = row.ActionCombo.RowId;
        }

        chain.Reverse();
        var result = chain.ToArray();
        customComboCache[actionID] = result;
        return result;
    }

    private void TryFireOneShotNotifications
    (
        uint          entityID,
        string        ruleKey,
        uint          statusID,
        uint          actionID,
        RuleAlertKind state,
        float         remainingSeconds,
        bool          isFocusTarget
    )
    {
        if (!config.PlaySoundAlert && !config.ShowGimmickBanner)
        {
            return;
        }

        if (!notifiedCycles.Add((entityID, ruleKey)))
        {
            return;
        }

        var nowTicks = Environment.TickCount64;
        if (config.PlaySoundAlert && nowTicks - lastSoundTimestamp >= NOTIFICATION_DEBOUNCE_MS)
        {
            lastSoundTimestamp = nowTicks;
            PlayConfiguredSound(config.SoundEffectID);
        }

        if (config.ShowGimmickBanner && nowTicks - lastBannerTimestamp >= NOTIFICATION_DEBOUNCE_MS)
        {
            lastBannerTimestamp = nowTicks;
            var name = ResolveAlertObjectName(actionID, statusID);
            var prefix = isFocusTarget ? OmniLoc.Get(this, "Feature.DotReminder.Banner.FocusPrefix") : string.Empty;
            var body = state switch
            {
                RuleAlertKind.Expiring => string.Format(
                    CultureInfo.CurrentCulture,
                    OmniLoc.Get(this, "Feature.DotReminder.Banner.Expiring"),
                    name,
                    OmniNumberFormatter.FormatSeconds(remainingSeconds, "F1")),
                RuleAlertKind.Expired => string.Format(
                    CultureInfo.CurrentCulture,
                    OmniLoc.Get(this, "Feature.DotReminder.Banner.Expired"),
                    name),
                _ => string.Format(
                    CultureInfo.CurrentCulture,
                    OmniLoc.Get(this, "Feature.DotReminder.Banner.Missing"),
                    name)
            };

            NotifyHelper.Instance().ContentHintRed(prefix + body, TimeSpan.FromSeconds(2.5));
        }
    }

    internal static void PlayConfiguredSound(int soundEffectID)
    {
        var clamped = (uint)Math.Clamp(soundEffectID, MIN_SOUND_EFFECT_ID, MAX_SOUND_EFFECT_ID);
        UIGlobals.PlayChatSoundEffect(clamped);
    }

    private void AddOrMergeAlert(FloatingAlertItem incoming)
    {
        for (var index = 0; index < activeAlerts.Count; index++)
        {
            var existing = activeAlerts[index];
            if (existing.ActionID != incoming.ActionID || existing.IsFocusTarget != incoming.IsFocusTarget)
            {
                continue;
            }

            if (ShouldReplaceAlert(existing, incoming))
            {
                activeAlerts[index] = incoming;
            }

            return;
        }

        activeAlerts.Add(incoming);
    }

    private static bool ShouldReplaceAlert
    (
        FloatingAlertItem existing,
        FloatingAlertItem incoming
    ) =>
        incoming.AlertKind == RuleAlertKind.Expiring && existing.AlertKind == RuleAlertKind.Expiring
            ? incoming.RemainingSeconds < existing.RemainingSeconds
            : incoming.AlertKind is RuleAlertKind.Expired or RuleAlertKind.Missing &&
              existing.AlertKind == RuleAlertKind.Expiring;

    private bool MeetsMinTargetHP(Character* target)
    {
        var minPercent = Math.Clamp(config.MinTargetHPPercent, MIN_TARGET_HP_PERCENT, MAX_TARGET_HP_PERCENT);
        if (minPercent <= 0)
        {
            return true;
        }

        var maxHealth = target->CharacterData.MaxHealth;
        if (maxHealth == 0)
        {
            return true;
        }

        return (long)target->CharacterData.Health * 100L >= (long)maxHealth * minPercent;
    }

    private void MarkDotApplied
    (
        uint   entityID,
        string ruleKey
    )
    {
        if (!appliedDotsByEntity.TryGetValue(entityID, out var set))
        {
            if (appliedDotsByEntity.Count >= MAX_TRACKED_ENTITIES)
            {
                appliedDotsByEntity.Clear();
            }

            set                           = new HashSet<string>(StringComparer.Ordinal);
            appliedDotsByEntity[entityID] = set;
        }

        set.Add(ruleKey);
    }

    private bool WasDotApplied
    (
        uint   entityID,
        string ruleKey
    ) =>
        appliedDotsByEntity.TryGetValue(entityID, out var set) && set.Contains(ruleKey);

    private void ClearCombatTracking()
    {
        wasInCombat         = false;
        lastSoundTimestamp  = 0;
        lastBannerTimestamp = 0;
        appliedDotsByEntity.Clear();
        notifiedCycles.Clear();
        ClearMacroCaches(releaseLookupTables: false);
    }

    private void ClearRuntimeState()
    {
        highlightedActions.Clear();
        activeAlerts.Clear();
        primaryStatusMarks.Clear();
        focusStatusMarks.Clear();
        scratchStatuses.Clear();
        ClearCombatTracking();
    }

    private static GameObject* GetPrimaryTarget(TargetSystem* targets) =>
        targets->Target != null ? targets->Target : targets->SoftTarget;

    private static bool TryGetValidEnemyTarget
    (
        GameObject*    obj,
        out Character* character
    )
    {
        character = null;
        if (obj == null ||
            obj->ObjectKind != ObjectKind.BattleNpc ||
            obj->SubKind != BATTLE_NPC_SUBKIND_ENEMY ||
            !obj->IsCharacter() ||
            !obj->GetIsTargetable())
        {
            return false;
        }

        var candidate = (Character*)obj;
        if (candidate->VirtualTable == null ||
            candidate->IsDead() ||
            candidate->CharacterData.Health == 0)
        {
            return false;
        }

        character = candidate;
        return true;
    }

    private static bool CanTargetAcceptOffensiveAction
    (
        uint        actionID,
        GameObject* target
    ) =>
        actionID == ACTION_EUKRASIA ||
        actionID == 0 ||
        !LuminaGetter.TryGetRow<LuminaAction>(actionID, out var row) ||
        !row.CanTargetHostile ||
        ActionManager.CanUseActionOnTarget(actionID, target);

    private static bool HasLocalStatus
    (
        Character* localPlayer,
        uint       statusID
    )
    {
        var manager = localPlayer->GetStatusManager();
        if (manager == null)
        {
            return false;
        }

        var statuses = manager->Status;
        for (var index = 0; index < statuses.Length; index++)
        {
            if (statuses[index].StatusId == statusID)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindMatchingPresetStatus
    (
        PresetDefinition                 preset,
        List<ActiveStatusSnapshot>       statuses,
        out ActiveStatusSnapshot         matched
    )
    {
        matched = default;
        var found = false;
        for (var index = 0; index < statuses.Count; index++)
        {
            var entry = statuses[index];
            if (!preset.MatchesStatus(entry.StatusID))
            {
                continue;
            }

            if (!found || entry.RemainingSeconds < matched.RemainingSeconds)
            {
                matched = entry;
                found   = true;
            }
        }

        return found;
    }

    private static bool TryFindExactStatus
    (
        uint                       statusID,
        List<ActiveStatusSnapshot> statuses,
        out ActiveStatusSnapshot   matched
    )
    {
        matched = default;
        var found = false;
        for (var index = 0; index < statuses.Count; index++)
        {
            var entry = statuses[index];
            if (entry.StatusID != statusID)
            {
                continue;
            }

            if (!found || entry.RemainingSeconds < matched.RemainingSeconds)
            {
                matched = entry;
                found   = true;
            }
        }

        return found;
    }

    private static void AddTargetStatusMark
    (
        List<TargetStatusHighlight> targetList,
        ActiveStatusSnapshot        status,
        bool                        isUrgent
    )
    {
        if (!LuminaGetter.TryGetRow<LuminaStatus>(status.StatusID, out var row) || row.Icon == 0)
        {
            return;
        }

        var iconID = StatusOrder.ResolveStatusIconID(row.Icon, row.MaxStacks, status.Param);
        targetList.Add(new(iconID, row.Icon, Math.Max(1u, row.MaxStacks), status.RemainingSeconds, isUrgent));
    }

    private static string ResolveAlertObjectName
    (
        uint actionID,
        uint statusID
    )
    {
        if (statusID != 0 && LuminaGetter.TryGetRow<LuminaStatus>(statusID, out var statusRow) && !statusRow.Name.IsEmpty)
        {
            return statusRow.Name.ToString();
        }

        if (actionID != 0 && LuminaGetter.TryGetRow<LuminaAction>(actionID, out var actionRow) && !actionRow.Name.IsEmpty)
        {
            return actionRow.Name.ToString();
        }

        return $"#{statusID}";
    }

    private readonly record struct ActiveStatusSnapshot
    (
        ushort StatusID,
        ushort Param,
        float  RemainingSeconds
    );

    internal readonly record struct TargetStatusHighlight
    (
        uint  IconID,
        uint  BaseIconID,
        uint  IconSpan,
        float RemainingSeconds,
        bool  IsUrgent
    );

    internal readonly record struct FloatingAlertItem
    (
        uint          ActionID,
        uint          StatusID,
        RuleAlertKind AlertKind,
        float         RemainingSeconds,
        bool          IsFocusTarget
    );

    #region 常量

    private const int  UPDATE_INTERVAL_MS       = 50;
    private const long NOTIFICATION_DEBOUNCE_MS = 1000;
    private const byte BATTLE_NPC_SUBKIND_ENEMY = 5;
    private const int  MAX_TRACKED_ENTITIES     = 128;

    #endregion
}
