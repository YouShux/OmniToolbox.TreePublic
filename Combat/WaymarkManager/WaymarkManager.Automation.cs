using System.Text.RegularExpressions;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.DutyState;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using OmenTools.OmenService;
using OmniToolbox.Commands;
using OmniToolbox.Notifications;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager
{
    private readonly Dictionary<string, Regex?> compiledPatternCache = new(StringComparer.Ordinal);
    private TaskHelper?                         automationTasks;
    private long                                lastSelfPlaceTick;
    private ulong                               lastObservedSignature;
    private ulong                               lastRecordedSignature;
    private long                                signatureStableSinceTick;
    private uint                                lastObservedTerritoryID;
    private bool                                dutyStartAutoTriggered;

    private void StartAutomation(FeatureLifetime activation)
    {
        ResetAutomationTracking();
        automationTasks = new() { RetryIntervalMS = 100, TimeoutMS = 15_000 };
        activation.Add(automationTasks);

        var clientState = DalamudServices.ClientState;
        activation.OnStopping(() => clientState.TerritoryChanged -= OnTerritoryChanged);
        clientState.TerritoryChanged += OnTerritoryChanged;

        var dutyState = DalamudServices.DutyState;
        activation.OnStopping(() => dutyState.DutyStarted -= OnDutyStarted);
        dutyState.DutyStarted += OnDutyStarted;

        activation.OnStopping(() => DalamudServices.ChatGUI.ChatMessage -= OnChatMessage);
        DalamudServices.ChatGUI.ChatMessage += OnChatMessage;

        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnAutomationTick));
        if (!FrameworkManager.Instance().Reg(OnAutomationTick, AUTOMATION_TICK_MS))
            throw new InvalidOperationException("Waymark manager update registration failed.");

        if (config.AutoPlaceEnabled && dutyState.IsDutyStarted)
            TryQueueDutyStartPreset(GameState.TerritoryType, (ushort)GameState.ContentFinderCondition);
    }

    private void StopAutomation()
    {
        ResetAutomationTracking();
        compiledPatternCache.Clear();
        automationTasks = null;
    }

    private void ResetAutomationTracking()
    {
        lastObservedSignature    = 0;
        lastRecordedSignature    = 0;
        signatureStableSinceTick = 0;
        lastObservedTerritoryID  = GameState.TerritoryType;
        dutyStartAutoTriggered   = false;
    }

    private void MarkSelfPlaced() => lastSelfPlaceTick = Environment.TickCount64;

    private void OnTerritoryChanged(uint territoryID)
    {
        automationTasks?.Abort();
        ResetAutomationTracking();
        lastObservedTerritoryID = territoryID;
    }

    private void OnDutyStarted(IDutyStateEventArgs args)
    {
        if (!config.AutoPlaceEnabled || Activation.IsStopping)
            return;

        TryQueueDutyStartPreset(args.TerritoryType.RowId, (ushort)args.ContentFinderCondition.RowId);
    }

    private void OnChatMessage(IHandleableChatMessage message)
    {
        if (!config.AutoPlaceEnabled || Activation.IsStopping || message.IsHandled)
            return;

        EnsureStorageLoaded();
        var zone = zoneCatalog.GetCurrentZone();
        if (zone.ContentFinderConditionID == 0 && zone.TerritoryTypeID == 0)
            return;

        string? text = null;
        for (var index = 0; index < libraryPresets.Count; index++)
        {
            var preset = libraryPresets[index];
            var trigger = preset.Trigger;
            if (!trigger.Enabled || trigger.Kind != WaymarkTriggerKind.OnChatRegex || trigger.ChatPattern.Length == 0)
                continue;
            if (!MatchesZone(preset, zone.ContentFinderConditionID, zone.TerritoryTypeID))
                continue;

            text ??= SeString.Parse(message.OriginalMessage.Data.Span).TextValue;
            if (text.Length == 0)
                return;

            if (!MatchesChatPattern(trigger.ChatPattern, text))
                continue;

            QueueAutoPlacement(preset, trigger.DelayMilliseconds, config.SkipWhenMarkersExist && trigger.SkipWhenMarkersExist);
            return;
        }
    }

    private void OnAutomationTick(IFramework _)
    {
        if (Activation.IsStopping)
            return;

        var currentTerritory = GameState.TerritoryType;
        if (currentTerritory != lastObservedTerritoryID)
        {
            lastObservedTerritoryID  = currentTerritory;
            lastObservedSignature    = 0;
            lastRecordedSignature    = 0;
            signatureStableSinceTick = 0;
            dutyStartAutoTriggered   = false;
        }

        if (config.AutoPlaceEnabled && !dutyStartAutoTriggered && DalamudServices.DutyState.IsDutyStarted)
            TryQueueDutyStartPreset(currentTerritory, (ushort)GameState.ContentFinderCondition);

        if (!config.AutoCaptureSeen || DalamudServices.ObjectTable.LocalPlayer is null || !IsCurrentZoneSupportingNativePresets())
            return;

        if (!TryReadCurrentFieldMarkers(out var points, out var activeCount) || activeCount < MIN_SEEN_ACTIVE_MARKERS)
        {
            lastObservedSignature    = 0;
            signatureStableSinceTick = 0;
            return;
        }

        var now = Environment.TickCount64;
        if (now - lastSelfPlaceTick < SELF_PLACE_CAPTURE_SUPPRESS_MS)
            return;

        var signature = ComputePointsSignature(points);
        if (signature != lastObservedSignature)
        {
            lastObservedSignature    = signature;
            signatureStableSinceTick = now;
            return;
        }

        if (signature == lastRecordedSignature || now - signatureStableSinceTick < SEEN_STABILITY_MS)
            return;

        lastRecordedSignature = signature;
        var zone = zoneCatalog.GetCurrentZone();
        if (TryRecordSeenPreset(points, zone))
            SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.SeenCaptured"), zone.DutyName), StatusSeverity.Info);
    }

    private void TryQueueDutyStartPreset(uint territoryID, ushort conditionID)
    {
        if (dutyStartAutoTriggered || (territoryID == 0 && conditionID == 0))
            return;
        if (!IsCurrentZoneSupportingNativePresets())
            return;

        EnsureStorageLoaded();
        dutyStartAutoTriggered = true;

        var selected = ResolveEffectiveDutyStartPreset(
            conditionID,
            territoryID,
            out var disabledByUser,
            out var usedImplicitFallback,
            out var candidateCount);

        if (disabledByUser)
            return;

        if (selected is null)
        {
            if (!HasAnyPresetForZone(conditionID, territoryID) && config.NotifyWhenNoPreset)
            {
                var zone = zoneCatalog.GetCurrentZone();
                var zoneName = zone.DutyName.Length > 0
                    ? zone.DutyName
                    : OmniLoc.Get(this, "Feature.WaymarkManager.UnknownZone");
                OmniNotifier.Chat(string.Format(
                    OmniLoc.Get(this, "Feature.WaymarkManager.Hint.NoPreset"),
                    zoneName,
                    OmniCommandCatalog.Format("waymark")));
            }

            return;
        }

        QueueAutoPlacement(selected, selected.Trigger.DelayMilliseconds, config.SkipWhenMarkersExist && selected.Trigger.SkipWhenMarkersExist);
        if (usedImplicitFallback && candidateCount > 1)
        {
            OmniNotifier.Chat(string.Format(
                OmniLoc.Get(this, "Feature.WaymarkManager.Hint.MultiplePresets"),
                candidateCount,
                selected.Name,
                OmniCommandCatalog.Format("waymark")));
        }
    }

    private void QueueAutoPlacement(WaymarkPresetEntry preset, int delayMilliseconds, bool respectSkipExisting)
    {
        if (automationTasks is null || Activation.IsStopping)
            return;

        var snapshot = preset.Clone();
        var targetTick = Environment.TickCount64 + Math.Clamp(delayMilliseconds, 0, MAX_TRIGGER_DELAY_MS);
        automationTasks.Abort();
        automationTasks.Enqueue(() =>
        {
            if (Activation.IsStopping || !config.AutoPlaceEnabled)
                return true;
            if (Environment.TickCount64 < targetTick)
                return false;
            if (DalamudServices.ObjectTable.LocalPlayer is null || IsPlayerOccupiedForWaymark())
                return false;
            if (DalamudServices.Condition[ConditionFlag.InCombat])
            {
                SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.BlockedInCombat"), StatusSeverity.Warning);
                return true;
            }

            var result = PlacePreset(snapshot, forceLocalPreview: false, respectSkipExisting: respectSkipExisting);
            ReportPlaceResult(snapshot.Name, result);
            return true;
        }, name: "AutoPlaceWaymark", timeoutMS: 15_000);
    }

    private bool MatchesChatPattern(string pattern, string text)
    {
        if (!compiledPatternCache.TryGetValue(pattern, out var regex))
        {
            if (compiledPatternCache.Count >= 128)
                compiledPatternCache.Clear();

            try
            {
                regex = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException)
            {
                regex = null;
            }

            compiledPatternCache[pattern] = regex;
        }

        if (regex is null)
            return text.Contains(pattern, StringComparison.OrdinalIgnoreCase);

        try
        {
            return regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static ulong ComputePointsSignature(WaymarkPoint[] points)
    {
        var hash = 14695981039346656037UL;
        for (var index = 0; index < WAYMARK_COUNT && index < points.Length; index++)
        {
            var pt = points[index];
            hash = (hash ^ (pt.Active ? 1UL : 0UL)) * 1099511628211UL;
            if (!pt.Active)
                continue;

            var qx = (ulong)(long)MathF.Round(pt.X * 20f);
            var qy = (ulong)(long)MathF.Round(pt.Y * 20f);
            var qz = (ulong)(long)MathF.Round(pt.Z * 20f);
            hash = (hash ^ qx) * 1099511628211UL;
            hash = (hash ^ qy) * 1099511628211UL;
            hash = (hash ^ qz) * 1099511628211UL;
        }

        return hash;
    }
}
