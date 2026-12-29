using System.Diagnostics;
using System.Text;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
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
            ["Feature.DotReminder.MinTargetHP"] = "Feature.DotReminder.MinTargetHP",
            ["Feature.DotReminder.MinTargetHP.Help"] = "Feature.DotReminder.MinTargetHP.Help",
            ["Feature.DotReminder.TrackOffTarget"] = "Feature.DotReminder.TrackOffTarget",
            ["Feature.DotReminder.TrackOffTarget.Help"] = "Feature.DotReminder.TrackOffTarget.Help",
            ["Feature.DotReminder.KeepHighlightAfterExpire"] = "Feature.DotReminder.KeepHighlightAfterExpire",
            ["Feature.DotReminder.KeepHighlightAfterExpire.Help"] = "Feature.DotReminder.KeepHighlightAfterExpire.Help",
            ["Feature.DotReminder.RemindWhenMissing"] = "Feature.DotReminder.RemindWhenMissing",
            ["Feature.DotReminder.RemindWhenMissing.Help"] = "Feature.DotReminder.RemindWhenMissing.Help",
            ["Feature.DotReminder.HighlightHotbarAction"] = "Feature.DotReminder.HighlightHotbarAction",
            ["Feature.DotReminder.HighlightHotbarAction.Help"] = "Feature.DotReminder.HighlightHotbarAction.Help",
            ["Feature.DotReminder.ShowFloatingAlert"] = "Feature.DotReminder.ShowFloatingAlert",
            ["Feature.DotReminder.ShowFloatingAlert.Help"] = "Feature.DotReminder.ShowFloatingAlert.Help",
            ["Feature.DotReminder.LayoutStyle"] = "Feature.DotReminder.LayoutStyle",
            ["Feature.DotReminder.Layout.Detailed"] = "Feature.DotReminder.Layout.Detailed",
            ["Feature.DotReminder.Layout.Compact"] = "Feature.DotReminder.Layout.Compact",
            ["Feature.DotReminder.CompactDirection"] = "Feature.DotReminder.CompactDirection",
            ["Feature.DotReminder.Direction.Horizontal"] = "Feature.DotReminder.Direction.Horizontal",
            ["Feature.DotReminder.Direction.Vertical"] = "Feature.DotReminder.Direction.Vertical",
            ["Feature.DotReminder.DisplayMode"] = "Feature.DotReminder.DisplayMode",
            ["Feature.DotReminder.DisplayMode.Always"] = "Feature.DotReminder.DisplayMode.Always",
            ["Feature.DotReminder.DisplayMode.UrgentOnly"] = "Feature.DotReminder.DisplayMode.UrgentOnly",
            ["Feature.DotReminder.PlayPreview"] = "Feature.DotReminder.PlayPreview",
            ["Feature.DotReminder.StopPreview"] = "Feature.DotReminder.StopPreview",
            ["Feature.DotReminder.LockFloatingAlert"] = "Feature.DotReminder.LockFloatingAlert",
            ["Feature.DotReminder.LockFloatingAlert.Help"] = "Feature.DotReminder.LockFloatingAlert.Help",
            ["Feature.DotReminder.FloatingAlertScale"] = "Feature.DotReminder.FloatingAlertScale",
            ["Feature.DotReminder.ResetPosition"] = "Feature.DotReminder.ResetPosition",
            ["Feature.DotReminder.PlaySoundAlert"] = "Feature.DotReminder.PlaySoundAlert",
            ["Feature.DotReminder.TestSound"] = "Feature.DotReminder.TestSound",
            ["Feature.DotReminder.MonitorPartyDots"] = "Feature.DotReminder.MonitorPartyDots",
            ["Feature.DotReminder.MonitorPartyDots.Help"] = "Feature.DotReminder.MonitorPartyDots.Help",
            ["Feature.DotReminder.PartyMode.UrgentOnly"] = "Feature.DotReminder.PartyMode.UrgentOnly",
            ["Feature.DotReminder.PartyMode.Always"] = "Feature.DotReminder.PartyMode.Always",
            ["Feature.DotReminder.PresetsHeader"] = "Feature.DotReminder.PresetsHeader",
            ["Feature.DotReminder.CustomHeader"] = "Feature.DotReminder.CustomHeader",
            ["Feature.DotReminder.Column.Enable"] = "Feature.DotReminder.Column.Enable",
            ["Feature.DotReminder.Column.Job"] = "Feature.DotReminder.Column.Job",
            ["Feature.DotReminder.Column.Status"] = "Feature.DotReminder.Column.Status",
            ["Feature.DotReminder.Column.Action"] = "Feature.DotReminder.Column.Action",
            ["Feature.DotReminder.Column.Threshold"] = "Feature.DotReminder.Column.Threshold",
            ["Feature.DotReminder.Column.Operation"] = "Feature.DotReminder.Column.Operation",
            ["Feature.DotReminder.ResetPresetThreshold"] = "Feature.DotReminder.ResetPresetThreshold",
            ["Feature.DotReminder.AllJobs"] = "Feature.DotReminder.AllJobs",
            ["Feature.DotReminder.CustomStatusID"] = "Feature.DotReminder.CustomStatusID",
            ["Feature.DotReminder.CustomActionID"] = "Feature.DotReminder.CustomActionID",
            ["Feature.DotReminder.CustomJob"] = "Feature.DotReminder.CustomJob",
            ["Feature.DotReminder.AddRule"] = "Feature.DotReminder.AddRule",
            ["Feature.DotReminder.InvalidCustomRule"] = "Feature.DotReminder.InvalidCustomRule",
            ["Feature.DotReminder.DuplicateCustomRule"] = "Feature.DotReminder.DuplicateCustomRule",
            ["Feature.DotReminder.Status.Expired"] = "Feature.DotReminder.Status.Expired",
            ["Feature.DotReminder.Status.Missing"] = "Feature.DotReminder.Status.Missing",
            ["Feature.DotReminder.Status.Refreshed"] = "Feature.DotReminder.Status.Refreshed",
            ["Feature.DotReminder.Status.OffTarget"] = "Feature.DotReminder.Status.OffTarget",
            ["Feature.DotReminder.Badge.Focus"] = "Feature.DotReminder.Badge.Focus",
            ["Feature.DotReminder.Preview.DragShort"] = "Feature.DotReminder.Preview.DragShort"
        });

    private readonly HashSet<uint>                                        highlightedActions     = [];
    private readonly Dictionary<uint, HashSet<string>>                    appliedDotsByEntity    = [];
    private readonly Dictionary<(uint EntityID, string Key), RuleTracker> ruleTrackers           = [];
    private readonly Dictionary<uint, PartyMemberTracker>                 partyTrackers          = [];
    private readonly HashSet<(uint EntityID, string Key)>                 notifiedCycles         = [];
    private readonly List<FloatingAlertItem>                              activeAlerts           = [];
    private readonly List<PartyDotItem>                                   activePartyDots        = [];
    private readonly List<ActiveStatusSnapshot>                           scratchLocalStatuses   = [];
    private readonly List<PartyStatusSnapshot>                            scratchPartyStatuses   = [];
    private readonly List<TrackedTarget>                                  trackedTargets         = new(MAX_TRACKED_TARGETS);
    private readonly HashSet<uint>                                        trackedTargetIDs       = [];
    private readonly HashSet<uint>                                        haterEntityIDs         = [];
    private readonly Dictionary<uint, nint>                               combatEnemiesByID      = [];
    private readonly Dictionary<uint, uint[]>                             customComboCache       = [];
    private readonly Panel                                                panel                  = new();
    private readonly Overlay                                              overlay                = new();
    private Hook<ActionManager.Delegates.IsActionHighlighted>?            IsActionHighlightedHook;
    private Hook<RaptureHotbarModule.Delegates.PrepareSlotForRender>?     PrepareSlotForRenderHook;
    private Hook<RaptureMacroModule.Delegates.SetSavePendingFlag>?        MacroSavePendingHook;
    private long                                                          lastSoundTimestamp;
    private bool                                                          wasInCombat;

    public override bool HasSettings => true;

    protected override void OnStart(FeatureLifetime activation)
    {
        config.Normalize();
        ClearRuntimeState();
        overlay.ResetVisualState();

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
            overlay.ResetVisualState();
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
        var changed = panel.Draw(this, config, overlay);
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
        overlay.SetInteractivePreview(false);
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
            if (overlay.Draw(this, config, activeAlerts, activePartyDots))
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
        activePartyDots.Clear();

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

        var nowTicks = Stopwatch.GetTimestamp();
        var hasEukrasia = HasLocalStatus(localCharacter, STATUS_EUKRASIA);

        CollectTrackedTargets(targetSystem, out var primaryEnemyID);
        if (trackedTargets.Count == 0)
        {
            return;
        }

        var showTargetName = trackedTargets.Count > 1 || primaryEnemyID == 0;
        var noEnemySelected = primaryEnemyID == 0;

        for (var index = 0; index < trackedTargets.Count; index++)
        {
            var entry = trackedTargets[index];
            var allowMissingOnTarget = entry.IsPrimary || (noEnemySelected && index == 0);
            var allowHotbarHighlight = entry.IsPrimary || (noEnemySelected && index == 0);

            EvaluateTarget(
                entry,
                actionManager,
                localEntityID,
                classJobID,
                playerLevel,
                hasEukrasia,
                nowTicks,
                allowMissingOnTarget,
                allowHotbarHighlight,
                showTargetName);
        }

        SortActiveAlerts();

        if (config.MonitorPartyDots)
        {
            EvaluatePartyDots(localEntityID, nowTicks);
        }
    }

    private void CollectTrackedTargets
    (
        TargetSystem* targetSystem,
        out uint      primaryEnemyID
    )
    {
        trackedTargets.Clear();
        trackedTargetIDs.Clear();
        primaryEnemyID = 0;

        var primaryObj = GetPrimaryTarget(targetSystem);
        var focusObj = targetSystem->FocusTarget;
        uint focusEnemyID = 0;

        if (TryGetValidEnemyTarget(focusObj, out var focusCharacter))
        {
            focusEnemyID = focusCharacter->GameObject.EntityId;
        }

        if (TryGetValidEnemyTarget(primaryObj, out var primaryCharacter))
        {
            primaryEnemyID = primaryCharacter->GameObject.EntityId;
            TryAddTrackedTarget(primaryCharacter, isPrimary: true, isFocus: primaryEnemyID == focusEnemyID);
        }
        else if (primaryObj != null && primaryObj->ObjectKind == ObjectKind.Pc && primaryObj->IsCharacter())
        {
            var friendlyTargetID = ((Character*)primaryObj)->TargetId;
            if (friendlyTargetID != 0)
            {
                var objManager = GameObjectManager.Instance();
                var tot = objManager == null ? null : objManager->Objects.GetObjectByGameObjectId(friendlyTargetID);
                if (TryGetValidEnemyTarget(tot, out var totCharacter))
                {
                    TryAddTrackedTarget(totCharacter, isPrimary: false, isFocus: totCharacter->GameObject.EntityId == focusEnemyID);
                }
            }
        }

        if (!config.TrackOffTargetEnemies)
        {
            return;
        }

        if (focusEnemyID != 0 && TryGetValidEnemyTarget(focusObj, out focusCharacter))
        {
            TryAddTrackedTarget(focusCharacter, isPrimary: false, isFocus: true);
        }

        haterEntityIDs.Clear();
        var uiState = UIState.Instance();
        if (uiState != null)
        {
            ref var hater = ref uiState->Hater;
            var count = Math.Clamp(hater.HaterCount, 0, hater.Haters.Length);
            for (var index = 0; index < count; index++)
            {
                var entityID = hater.Haters[index].EntityId;
                if (entityID != 0)
                {
                    haterEntityIDs.Add(entityID);
                }
            }
        }

        if (haterEntityIDs.Count == 0 && appliedDotsByEntity.Count == 0)
        {
            return;
        }

        combatEnemiesByID.Clear();
        var manager = GameObjectManager.Instance();
        if (manager == null)
        {
            return;
        }

        var objects = manager->Objects.IndexSorted;
        for (var index = 1; index < objects.Length; index++)
        {
            var obj = objects[index].Value;
            if (!TryGetValidEnemyTarget(obj, out var enemy))
            {
                continue;
            }

            var entityID = enemy->GameObject.EntityId;
            if (entityID != 0 && (haterEntityIDs.Contains(entityID) || appliedDotsByEntity.ContainsKey(entityID)))
            {
                combatEnemiesByID[entityID] = (nint)enemy;
            }
        }

        foreach (var entityID in haterEntityIDs)
        {
            if (trackedTargets.Count >= MAX_TRACKED_TARGETS)
            {
                break;
            }

            if (combatEnemiesByID.TryGetValue(entityID, out var ptr))
            {
                TryAddTrackedTarget((Character*)ptr, isPrimary: false, isFocus: entityID == focusEnemyID);
            }
        }

        foreach (var entityID in appliedDotsByEntity.Keys)
        {
            if (trackedTargets.Count >= MAX_TRACKED_TARGETS)
            {
                break;
            }

            if (combatEnemiesByID.TryGetValue(entityID, out var ptr))
            {
                TryAddTrackedTarget((Character*)ptr, isPrimary: false, isFocus: entityID == focusEnemyID);
            }
        }
    }

    private void TryAddTrackedTarget
    (
        Character* character,
        bool       isPrimary,
        bool       isFocus
    )
    {
        if (character == null || trackedTargets.Count >= MAX_TRACKED_TARGETS)
        {
            return;
        }

        var entityID = character->GameObject.EntityId;
        if (entityID == 0 || !trackedTargetIDs.Add(entityID))
        {
            return;
        }

        trackedTargets.Add(new(
            (nint)character,
            entityID,
            character->CharacterData.MaxHealth,
            isPrimary,
            isFocus,
            ReadCharacterShortName(character)));
    }

    private void EvaluateTarget
    (
        TrackedTarget  entry,
        ActionManager* actionManager,
        uint           localEntityID,
        uint           classJobID,
        byte           playerLevel,
        bool           hasEukrasia,
        long           nowTicks,
        bool           allowMissingOnTarget,
        bool           allowHotbarHighlight,
        bool           showTargetName
    )
    {
        var target = (Character*)entry.Address;
        var entityID = entry.EntityID;
        var statusManager = target->GetStatusManager();
        if (entityID == 0 || statusManager == null)
        {
            return;
        }

        scratchLocalStatuses.Clear();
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

            scratchLocalStatuses.Add(new(status.StatusId, status.RemainingTime));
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

            var hasStatus = TryFindMatchingPresetStatus(preset, scratchLocalStatuses, out var activeStatus);
            if (hasStatus)
            {
                MarkDotApplied(entityID, preset.ID);
            }

            var wasApplied = WasDotApplied(entityID, preset.ID);
            if (!hasStatus && !wasApplied && !allowMissingOnTarget && !entry.IsFocus)
            {
                continue;
            }

            if (!meetsHPThreshold)
            {
                continue;
            }

            var threshold = preset.ResolveThreshold(config);
            var rawState = EvaluateDotState(
                hasStatus,
                activeStatus.RemainingSeconds,
                threshold,
                wasApplied,
                config.KeepHighlightAfterExpire,
                allowMissingOnTarget && config.RemindWhenMissing);

            var displayState = UpdateRuleTracker(
                entityID,
                preset.ID,
                rawState,
                hasStatus ? activeStatus.RemainingSeconds : 0f,
                preset.ReferenceDurationSeconds,
                nowTicks,
                out var expiredElapsed,
                out var refreshProgress,
                out var maxDuration);

            if (displayState == RuleAlertKind.None)
            {
                continue;
            }

            if (displayState == RuleAlertKind.ActiveHealthy && !config.AlwaysShowTimelineInCombat)
            {
                continue;
            }

            var probeActionID = preset.Behavior == PresetBehavior.Eukrasia
                ? ACTION_EUKRASIAN_DOSIS
                : preset.ActionIDs[0];
            if (!hasStatus &&
                displayState is RuleAlertKind.Expired or RuleAlertKind.Missing &&
                !CanTargetAcceptOffensiveAction(probeActionID, &target->GameObject))
            {
                continue;
            }

            var needsHighlight = displayState is RuleAlertKind.Expiring or RuleAlertKind.Expired or RuleAlertKind.Missing;
            var displayActionID = ResolvePresetHighlightAndDisplayAction(
                preset,
                actionManager,
                playerLevel,
                hasEukrasia,
                displayState,
                allowHotbarHighlight && needsHighlight);

            var statusIDForLabel = hasStatus ? activeStatus.StatusID : preset.DisplayStatusID;
            var itemKey = $"{entityID}:{preset.ID}";
            AddOrMergeAlert(new(
                itemKey,
                displayActionID,
                statusIDForLabel,
                ResolveAlertObjectName(displayActionID, statusIDForLabel),
                showTargetName ? entry.ShortName : string.Empty,
                displayState,
                hasStatus ? activeStatus.RemainingSeconds : 0f,
                threshold,
                maxDuration,
                expiredElapsed,
                refreshProgress,
                entry.IsFocus));

            if (needsHighlight)
            {
                TryFireSoundNotification(entityID, preset.ID);
            }
            else if (displayState is RuleAlertKind.ActiveHealthy or RuleAlertKind.Refreshed)
            {
                notifiedCycles.Remove((entityID, preset.ID));
            }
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
            var hasStatus = TryFindExactStatus(rule.StatusID, scratchLocalStatuses, out var activeStatus);
            if (hasStatus)
            {
                MarkDotApplied(entityID, ruleKey);
            }

            var wasApplied = WasDotApplied(entityID, ruleKey);
            if (!hasStatus && !wasApplied && !allowMissingOnTarget && !entry.IsFocus)
            {
                continue;
            }

            if (!meetsHPThreshold)
            {
                continue;
            }

            var rawState = EvaluateDotState(
                hasStatus,
                activeStatus.RemainingSeconds,
                rule.ThresholdSeconds,
                wasApplied,
                config.KeepHighlightAfterExpire,
                allowMissingOnTarget && config.RemindWhenMissing);

            var displayState = UpdateRuleTracker(
                entityID,
                ruleKey,
                rawState,
                hasStatus ? activeStatus.RemainingSeconds : 0f,
                DEFAULT_CUSTOM_DURATION_SECONDS,
                nowTicks,
                out var expiredElapsed,
                out var refreshProgress,
                out var maxDuration);

            if (displayState == RuleAlertKind.None)
            {
                continue;
            }

            if (displayState == RuleAlertKind.ActiveHealthy && !config.AlwaysShowTimelineInCombat)
            {
                continue;
            }

            var resolvedAction = actionManager->GetAdjustedActionId(rule.ActionID);
            if (resolvedAction == 0)
            {
                resolvedAction = rule.ActionID;
            }

            if (!hasStatus &&
                displayState is RuleAlertKind.Expired or RuleAlertKind.Missing &&
                !CanTargetAcceptOffensiveAction(resolvedAction, &target->GameObject))
            {
                continue;
            }

            var needsHighlight = displayState is RuleAlertKind.Expiring or RuleAlertKind.Expired or RuleAlertKind.Missing;
            if (allowHotbarHighlight && needsHighlight && config.HighlightHotbarAction)
            {
                HighlightCustomRuleAction(actionManager, rule.ActionID, resolvedAction);
            }

            var itemKey = $"{entityID}:{ruleKey}";
            AddOrMergeAlert(new(
                itemKey,
                resolvedAction,
                rule.StatusID,
                ResolveAlertObjectName(resolvedAction, rule.StatusID),
                showTargetName ? entry.ShortName : string.Empty,
                displayState,
                hasStatus ? activeStatus.RemainingSeconds : 0f,
                rule.ThresholdSeconds,
                maxDuration,
                expiredElapsed,
                refreshProgress,
                entry.IsFocus));

            if (needsHighlight)
            {
                TryFireSoundNotification(entityID, ruleKey);
            }
            else if (displayState is RuleAlertKind.ActiveHealthy or RuleAlertKind.Refreshed)
            {
                notifiedCycles.Remove((entityID, ruleKey));
            }
        }
    }

    private RuleAlertKind UpdateRuleTracker
    (
        uint          entityID,
        string        ruleKey,
        RuleAlertKind rawState,
        float         remainingSeconds,
        float         baseDurationSeconds,
        long          nowTicks,
        out float     expiredElapsedSeconds,
        out float     refreshProgress,
        out float     maxDurationSeconds
    )
    {
        expiredElapsedSeconds = 0f;
        refreshProgress       = 0f;
        var key = (entityID, ruleKey);
        if (!ruleTrackers.TryGetValue(key, out var tracker))
        {
            if (ruleTrackers.Count >= MAX_RULE_TRACKERS)
            {
                ruleTrackers.Clear();
            }

            tracker = new RuleTracker
            {
                LastRawState = rawState,
                MaxDuration  = MathF.Max(baseDurationSeconds, remainingSeconds)
            };
        }

        if (remainingSeconds > tracker.MaxDuration)
        {
            tracker.MaxDuration = remainingSeconds;
        }
        else if (tracker.MaxDuration < baseDurationSeconds)
        {
            tracker.MaxDuration = baseDurationSeconds;
        }

        var refreshedNow =
            rawState == RuleAlertKind.ActiveHealthy &&
            (tracker.LastRawState is RuleAlertKind.Expiring or RuleAlertKind.Expired or RuleAlertKind.Missing ||
             (tracker.LastRawState == RuleAlertKind.ActiveHealthy && remainingSeconds - tracker.LastRemaining >= REFRESH_JUMP_SECONDS));

        if (refreshedNow)
        {
            tracker.RefreshedAtTicks  = nowTicks;
            tracker.ExpiredSinceTicks = 0;
        }
        else if (rawState == RuleAlertKind.Expired)
        {
            if (tracker.ExpiredSinceTicks == 0)
            {
                tracker.ExpiredSinceTicks = nowTicks;
            }
        }
        else if (rawState != RuleAlertKind.Expired)
        {
            tracker.ExpiredSinceTicks = 0;
        }

        tracker.LastRawState  = rawState;
        tracker.LastRemaining = remainingSeconds;
        ruleTrackers[key]     = tracker;
        maxDurationSeconds    = MathF.Max(1f, tracker.MaxDuration);

        if (rawState == RuleAlertKind.Expired && tracker.ExpiredSinceTicks != 0)
        {
            expiredElapsedSeconds = (float)Stopwatch.GetElapsedTime(tracker.ExpiredSinceTicks, nowTicks).TotalSeconds;
        }

        if (rawState == RuleAlertKind.ActiveHealthy && tracker.RefreshedAtTicks != 0)
        {
            var sinceRefresh = (float)Stopwatch.GetElapsedTime(tracker.RefreshedAtTicks, nowTicks).TotalSeconds;
            if (sinceRefresh < REFRESH_FEEDBACK_SECONDS)
            {
                refreshProgress = Math.Clamp(sinceRefresh / REFRESH_FEEDBACK_SECONDS, 0f, 1f);
                return RuleAlertKind.Refreshed;
            }
        }

        return rawState;
    }

    private void EvaluatePartyDots
    (
        uint localEntityID,
        long nowTicks
    )
    {
        var partyList = DalamudServices.PartyList;
        var partyCount = partyList.Length;
        if (partyCount <= 1 || partyCount > MAX_PARTY_MONITOR_SIZE)
        {
            return;
        }

        if (!TrySelectPartyMonitorTarget(out var bossEntry))
        {
            return;
        }

        var boss = (Character*)bossEntry.Address;
        if (!MeetsMinTargetHP(boss))
        {
            return;
        }

        var statusManager = boss->GetStatusManager();
        if (statusManager == null)
        {
            return;
        }

        scratchPartyStatuses.Clear();
        var totalValidStatuses = 0;
        var statuses = statusManager->Status;
        for (var index = 0; index < statuses.Length; index++)
        {
            var status = statuses[index];
            if (status.StatusId == 0)
            {
                continue;
            }

            totalValidStatuses++;
            var sourceID = status.SourceObject.ObjectId;
            if (sourceID == 0 ||
                sourceID == localEntityID ||
                !float.IsFinite(status.RemainingTime) ||
                status.RemainingTime <= 0f)
            {
                continue;
            }

            scratchPartyStatuses.Add(new(sourceID, status.StatusId, status.RemainingTime));
        }

        // 目标状态槽逼近引擎 60 上限时静默避让，防止 24 人/高状态密度误报断毒。
        var nearStatusCap = totalValidStatuses >= PARTY_STATUS_CAP_SUPPRESS_THRESHOLD;

        for (var memberIndex = 0; memberIndex < partyCount; memberIndex++)
        {
            var member = partyList[memberIndex];
            if (member == null || member.EntityId == 0 || member.EntityId == localEntityID)
            {
                continue;
            }

            var jobID = member.ClassJob.RowId;
            var level = member.Level;
            var memberObj = member.GameObject as IBattleChara;
            var isDead = memberObj == null || memberObj.IsDead || memberObj.CurrentHp == 0;

            if (!partyTrackers.TryGetValue(member.EntityId, out var tracker))
            {
                tracker = new PartyMemberTracker();
            }

            if (isDead)
            {
                tracker.WasDead           = true;
                tracker.ExpiredSinceTicks = 0;
                partyTrackers[member.EntityId] = tracker;
                continue;
            }

            if (tracker.WasDead)
            {
                tracker.WasDead               = false;
                tracker.ReviveGraceUntilTicks = nowTicks + (long)(PARTY_REVIVE_GRACE_SECONDS * Stopwatch.Frequency);
                tracker.ExpiredSinceTicks     = 0;
            }

            var hasPreset = TryFindBestPartyPresetForJob(jobID, level, out var bestPreset);
            if (!hasPreset || bestPreset is null)
            {
                partyTrackers[member.EntityId] = tracker;
                continue;
            }

            var hasStatus = TryFindPartyMemberStatus(member.EntityId, jobID, level, scratchPartyStatuses, out var matchedPreset, out var matchedRemaining);
            var activePreset = matchedPreset ?? bestPreset;
            if (hasStatus)
            {
                tracker.HasAppliedInCombat = true;
            }

            var inReviveGrace = tracker.ReviveGraceUntilTicks != 0 && nowTicks < tracker.ReviveGraceUntilTicks;
            var isOffTarget = IsPartyMemberTargetingOtherEnemy(memberObj, bossEntry.EntityID);

            RuleAlertKind state;
            var expiredElapsed = 0f;
            var refreshProgress = 0f;

            if (hasStatus)
            {
                var threshold = activePreset.DefaultThresholdSeconds;
                var wasUrgent = tracker.LastState is RuleAlertKind.Expiring or RuleAlertKind.Expired;
                state = matchedRemaining <= threshold ? RuleAlertKind.Expiring : RuleAlertKind.ActiveHealthy;
                if (state == RuleAlertKind.ActiveHealthy &&
                    (wasUrgent || matchedRemaining - tracker.LastRemaining >= REFRESH_JUMP_SECONDS))
                {
                    tracker.RefreshedAtTicks = nowTicks;
                }

                tracker.ExpiredSinceTicks = 0;
                if (state == RuleAlertKind.ActiveHealthy && tracker.RefreshedAtTicks != 0)
                {
                    var sinceRef = (float)Stopwatch.GetElapsedTime(tracker.RefreshedAtTicks, nowTicks).TotalSeconds;
                    if (sinceRef < REFRESH_FEEDBACK_SECONDS)
                    {
                        refreshProgress = Math.Clamp(sinceRef / REFRESH_FEEDBACK_SECONDS, 0f, 1f);
                        state           = RuleAlertKind.Refreshed;
                    }
                }
            }
            else if (nearStatusCap || inReviveGrace || isOffTarget || !tracker.HasAppliedInCombat)
            {
                tracker.ExpiredSinceTicks = 0;
                state                     = RuleAlertKind.None;
            }
            else
            {
                if (tracker.ExpiredSinceTicks == 0)
                {
                    tracker.ExpiredSinceTicks = nowTicks;
                }

                expiredElapsed = (float)Stopwatch.GetElapsedTime(tracker.ExpiredSinceTicks, nowTicks).TotalSeconds;
                state = expiredElapsed >= PARTY_EXPIRE_DEBOUNCE_SECONDS
                    ? RuleAlertKind.Expired
                    : RuleAlertKind.None;
            }

            tracker.LastState     = state;
            tracker.LastRemaining = hasStatus ? matchedRemaining : 0f;
            partyTrackers[member.EntityId] = tracker;

            if (state == RuleAlertKind.None)
            {
                if (config.PartyAlwaysShow && isOffTarget)
                {
                    activePartyDots.Add(new(
                        member.EntityId,
                        jobID,
                        activePreset.DisplayActionID,
                        CreateCompactPlayerName(member.Name.TextValue),
                        RuleAlertKind.None,
                        0f,
                        0f,
                        IsOffTarget: true));
                }

                continue;
            }

            if (!config.PartyAlwaysShow && state == RuleAlertKind.ActiveHealthy)
            {
                continue;
            }

            activePartyDots.Add(new(
                member.EntityId,
                jobID,
                activePreset.DisplayActionID,
                CreateCompactPlayerName(member.Name.TextValue),
                state,
                hasStatus ? matchedRemaining : 0f,
                expiredElapsed,
                IsOffTarget: false));
        }

        activePartyDots.Sort(ComparePartyDots);
    }

    private bool TrySelectPartyMonitorTarget(out TrackedTarget selected)
    {
        selected = default;
        if (trackedTargets.Count == 0)
        {
            return false;
        }

        // 优先当前选中的敌方目标，否则选仇恨列表中最大血量最高的首领。
        for (var index = 0; index < trackedTargets.Count; index++)
        {
            if (trackedTargets[index].IsPrimary)
            {
                selected = trackedTargets[index];
                return true;
            }
        }

        var bestIndex = 0;
        var bestMaxHP = trackedTargets[0].MaxHealth;
        for (var index = 1; index < trackedTargets.Count; index++)
        {
            if (trackedTargets[index].MaxHealth > bestMaxHP)
            {
                bestMaxHP = trackedTargets[index].MaxHealth;
                bestIndex = index;
            }
        }

        selected = trackedTargets[bestIndex];
        return true;
    }

    private static bool TryFindBestPartyPresetForJob
    (
        uint                  jobID,
        byte                  level,
        out PresetDefinition? preset
    )
    {
        preset = null;
        for (var index = 0; index < BuiltinPresets.Length; index++)
        {
            var candidate = BuiltinPresets[index];
            if (candidate.MatchesJob(jobID) && level >= candidate.UnlockLevel)
            {
                preset = candidate;
                return true;
            }
        }

        return false;
    }

    private static bool TryFindPartyMemberStatus
    (
        uint                      memberEntityID,
        uint                      jobID,
        byte                      level,
        List<PartyStatusSnapshot> statuses,
        out PresetDefinition?     matchedPreset,
        out float                 shortestRemaining
    )
    {
        matchedPreset     = null;
        shortestRemaining = float.PositiveInfinity;
        var found = false;

        for (var pIndex = 0; pIndex < BuiltinPresets.Length; pIndex++)
        {
            var preset = BuiltinPresets[pIndex];
            if (!preset.MatchesJob(jobID) || level < preset.UnlockLevel)
            {
                continue;
            }

            for (var sIndex = 0; sIndex < statuses.Count; sIndex++)
            {
                var status = statuses[sIndex];
                if (status.SourceEntityID != memberEntityID || !preset.MatchesStatus(status.StatusID))
                {
                    continue;
                }

                if (!found || status.RemainingSeconds < shortestRemaining)
                {
                    found             = true;
                    shortestRemaining = status.RemainingSeconds;
                    matchedPreset     = preset;
                }
            }
        }

        return found;
    }

    private static bool IsPartyMemberTargetingOtherEnemy
    (
        IBattleChara? member,
        uint          monitoredBossEntityID
    )
    {
        if (member == null || member.TargetObjectId == 0)
        {
            return false;
        }

        var targetEntityID = (uint)member.TargetObjectId;
        if (targetEntityID == 0 || targetEntityID == monitoredBossEntityID)
        {
            return false;
        }

        var objManager = GameObjectManager.Instance();
        var targetObj = objManager == null ? null : objManager->Objects.GetObjectByGameObjectId(member.TargetObjectId);
        return TryGetValidEnemyTarget(targetObj, out _);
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
                if (!hasEukrasia && state is RuleAlertKind.Expiring or RuleAlertKind.Expired or RuleAlertKind.Missing)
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

    private void TryFireSoundNotification
    (
        uint   entityID,
        string ruleKey
    )
    {
        if (!config.PlaySoundAlert || !notifiedCycles.Add((entityID, ruleKey)))
        {
            return;
        }

        var nowTicks = Environment.TickCount64;
        if (nowTicks - lastSoundTimestamp < NOTIFICATION_DEBOUNCE_MS)
        {
            return;
        }

        lastSoundTimestamp = nowTicks;
        PlayConfiguredSound(config.SoundEffectID);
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
            if (string.Equals(activeAlerts[index].Key, incoming.Key, StringComparison.Ordinal))
            {
                activeAlerts[index] = incoming;
                return;
            }
        }

        activeAlerts.Add(incoming);
    }

    private void SortActiveAlerts() =>
        activeAlerts.Sort(static (left, right) =>
        {
            var leftOrder = ComputeAlertSortKey(left);
            var rightOrder = ComputeAlertSortKey(right);
            var cmp = leftOrder.CompareTo(rightOrder);
            return cmp != 0 ? cmp : string.CompareOrdinal(left.Key, right.Key);
        });

    private static float ComputeAlertSortKey(FloatingAlertItem item) =>
        item.AlertKind switch
        {
            RuleAlertKind.Expired   => -1000f - item.ExpiredElapsedSeconds,
            RuleAlertKind.Missing   => -500f,
            RuleAlertKind.Expiring  => item.RemainingSeconds,
            RuleAlertKind.Refreshed => 1000f + item.RemainingSeconds,
            _                       => item.RemainingSeconds
        };

    private static int ComparePartyDots
    (
        PartyDotItem left,
        PartyDotItem right
    )
    {
        static float SortKey(PartyDotItem item) =>
            item.IsOffTarget ? 900f :
            item.AlertKind switch
            {
                RuleAlertKind.Expired   => -1000f - item.ExpiredElapsedSeconds,
                RuleAlertKind.Expiring  => item.RemainingSeconds,
                RuleAlertKind.Refreshed => 1000f + item.RemainingSeconds,
                _                       => item.RemainingSeconds
            };

        var cmp = SortKey(left).CompareTo(SortKey(right));
        return cmp != 0 ? cmp : left.EntityID.CompareTo(right.EntityID);
    }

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
        wasInCombat        = false;
        lastSoundTimestamp = 0;
        appliedDotsByEntity.Clear();
        ruleTrackers.Clear();
        partyTrackers.Clear();
        notifiedCycles.Clear();
        ClearMacroCaches(releaseLookupTables: false);
    }

    private void ClearRuntimeState()
    {
        highlightedActions.Clear();
        activeAlerts.Clear();
        activePartyDots.Clear();
        scratchLocalStatuses.Clear();
        scratchPartyStatuses.Clear();
        trackedTargets.Clear();
        trackedTargetIDs.Clear();
        haterEntityIDs.Clear();
        combatEnemiesByID.Clear();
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
        PresetDefinition           preset,
        List<ActiveStatusSnapshot> statuses,
        out ActiveStatusSnapshot   matched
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

    private static string ReadCharacterShortName(Character* character)
    {
        var raw = character->GameObject.Name;
        var nullIndex = raw.IndexOf((byte)0);
        var slice = nullIndex >= 0 ? raw[..nullIndex] : raw;
        if (slice.IsEmpty)
        {
            return string.Empty;
        }

        var full = Encoding.UTF8.GetString(slice).Trim();
        return full.Length <= 8 ? full : full[..8];
    }

    private static string CreateCompactPlayerName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "?";
        }

        var trimmed = name.Trim();
        var spaceIndex = trimmed.IndexOf(' ');
        if (spaceIndex > 0)
        {
            trimmed = trimmed[..spaceIndex];
        }

        return trimmed.Length <= 5 ? trimmed : trimmed[..5];
    }

    internal static string ResolveAlertObjectName
    (
        uint actionID,
        uint statusID
    )
    {
        if (actionID != 0 && LuminaGetter.TryGetRow<LuminaAction>(actionID, out var actionRow) && !actionRow.Name.IsEmpty)
        {
            return actionRow.Name.ToString();
        }

        if (statusID != 0 && LuminaGetter.TryGetRow<LuminaStatus>(statusID, out var statusRow) && !statusRow.Name.IsEmpty)
        {
            return statusRow.Name.ToString();
        }

        return $"#{statusID}";
    }

    private struct RuleTracker
    {
        public RuleAlertKind LastRawState;
        public float         LastRemaining;
        public float         MaxDuration;
        public long          ExpiredSinceTicks;
        public long          RefreshedAtTicks;
    }

    private struct PartyMemberTracker
    {
        public bool          HasAppliedInCombat;
        public bool          WasDead;
        public RuleAlertKind LastState;
        public float         LastRemaining;
        public long          ExpiredSinceTicks;
        public long          RefreshedAtTicks;
        public long          ReviveGraceUntilTicks;
    }

    private readonly record struct TrackedTarget
    (
        nint   Address,
        uint   EntityID,
        uint   MaxHealth,
        bool   IsPrimary,
        bool   IsFocus,
        string ShortName
    );

    private readonly record struct ActiveStatusSnapshot
    (
        ushort StatusID,
        float  RemainingSeconds
    );

    private readonly record struct PartyStatusSnapshot
    (
        uint   SourceEntityID,
        ushort StatusID,
        float  RemainingSeconds
    );

    internal readonly record struct FloatingAlertItem
    (
        string        Key,
        uint          ActionID,
        uint          StatusID,
        string        Label,
        string        TargetName,
        RuleAlertKind AlertKind,
        float         RemainingSeconds,
        float         ThresholdSeconds,
        float         MaxDurationSeconds,
        float         ExpiredElapsedSeconds,
        float         RefreshProgress,
        bool          IsFocusTarget
    );

    internal readonly record struct PartyDotItem
    (
        uint          EntityID,
        uint          ClassJobID,
        uint          ActionID,
        string        MemberName,
        RuleAlertKind AlertKind,
        float         RemainingSeconds,
        float         ExpiredElapsedSeconds,
        bool          IsOffTarget
    );

    #region 常量

    private const int   UPDATE_INTERVAL_MS                  = 50;
    private const long  NOTIFICATION_DEBOUNCE_MS            = 1000;
    private const byte  BATTLE_NPC_SUBKIND_ENEMY            = 5;
    private const int   MAX_TRACKED_ENTITIES                = 128;
    private const int   MAX_TRACKED_TARGETS                 = 12;
    private const int   MAX_RULE_TRACKERS                   = 256;
    private const float DEFAULT_CUSTOM_DURATION_SECONDS     = 30f;
    private const float REFRESH_FEEDBACK_SECONDS            = 0.52f;
    private const float REFRESH_JUMP_SECONDS                = 4.0f;
    private const int   MAX_PARTY_MONITOR_SIZE              = 8;
    private const int   PARTY_STATUS_CAP_SUPPRESS_THRESHOLD = 55;
    private const float PARTY_EXPIRE_DEBOUNCE_SECONDS       = 1.5f;
    private const float PARTY_REVIVE_GRACE_SECONDS          = 5.0f;

    #endregion
}
