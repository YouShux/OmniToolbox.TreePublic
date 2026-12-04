using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using OmenTools;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Notifications;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed partial class AutoMemoryCleanup : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Daily
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoMemoryCleanupTitle",
            ["Description"] = "AutoMemoryCleanupDescription",
            ["Feature.AutoMemoryCleanup.StatusProcess"] = "Feature.AutoMemoryCleanup.StatusProcess",
            ["Feature.AutoMemoryCleanup.StatusSystem"] = "Feature.AutoMemoryCleanup.StatusSystem",
            ["Feature.AutoMemoryCleanup.StatusLastResult"] = "Feature.AutoMemoryCleanup.StatusLastResult",
            ["Feature.AutoMemoryCleanup.StatusRunning"] = "Feature.AutoMemoryCleanup.StatusRunning",
            ["Feature.AutoMemoryCleanup.StatusAdminAvailable"] = "Feature.AutoMemoryCleanup.StatusAdminAvailable",
            ["Feature.AutoMemoryCleanup.StatusAdminUnavailable"] = "Feature.AutoMemoryCleanup.StatusAdminUnavailable",
            ["Feature.AutoMemoryCleanup.StatusAdminNotice"] = "Feature.AutoMemoryCleanup.StatusAdminNotice",
            ["Feature.AutoMemoryCleanup.StatusError"] = "Feature.AutoMemoryCleanup.StatusError",
            ["Feature.AutoMemoryCleanup.PresetSection"] = "Feature.AutoMemoryCleanup.PresetSection",
            ["Feature.AutoMemoryCleanup.Preset.SafeLight"] = "Feature.AutoMemoryCleanup.Preset.SafeLight",
            ["Feature.AutoMemoryCleanup.Preset.SafeLight.Help"] = "Feature.AutoMemoryCleanup.Preset.SafeLight.Help",
            ["Feature.AutoMemoryCleanup.Preset.Balanced"] = "Feature.AutoMemoryCleanup.Preset.Balanced",
            ["Feature.AutoMemoryCleanup.Preset.Balanced.Help"] = "Feature.AutoMemoryCleanup.Preset.Balanced.Help",
            ["Feature.AutoMemoryCleanup.Preset.SystemDeep"] = "Feature.AutoMemoryCleanup.Preset.SystemDeep",
            ["Feature.AutoMemoryCleanup.Preset.SystemDeep.Help"] = "Feature.AutoMemoryCleanup.Preset.SystemDeep.Help",
            ["Feature.AutoMemoryCleanup.Preset.Custom"] = "Feature.AutoMemoryCleanup.Preset.Custom",
            ["Feature.AutoMemoryCleanup.Preset.Custom.Help"] = "Feature.AutoMemoryCleanup.Preset.Custom.Help",
            ["Feature.AutoMemoryCleanup.CleanNow"] = "Feature.AutoMemoryCleanup.CleanNow",
            ["Feature.AutoMemoryCleanup.NotifyOnCleanup"] = "Feature.AutoMemoryCleanup.NotifyOnCleanup",
            ["Feature.AutoMemoryCleanup.NotifyOnCleanup.Help"] = "Feature.AutoMemoryCleanup.NotifyOnCleanup.Help",
            ["Feature.AutoMemoryCleanup.TriggerSection"] = "Feature.AutoMemoryCleanup.TriggerSection",
            ["Feature.AutoMemoryCleanup.CleanOnThreshold"] = "Feature.AutoMemoryCleanup.CleanOnThreshold",
            ["Feature.AutoMemoryCleanup.CleanOnThreshold.Help"] = "Feature.AutoMemoryCleanup.CleanOnThreshold.Help",
            ["Feature.AutoMemoryCleanup.CleanOnProcessLimit"] = "Feature.AutoMemoryCleanup.CleanOnProcessLimit",
            ["Feature.AutoMemoryCleanup.CleanOnProcessLimit.Help"] = "Feature.AutoMemoryCleanup.CleanOnProcessLimit.Help",
            ["Feature.AutoMemoryCleanup.CleanOnInterval"] = "Feature.AutoMemoryCleanup.CleanOnInterval",
            ["Feature.AutoMemoryCleanup.CleanOnInterval.Help"] = "Feature.AutoMemoryCleanup.CleanOnInterval.Help",
            ["Feature.AutoMemoryCleanup.IntervalUnit"] = "Feature.AutoMemoryCleanup.IntervalUnit",
            ["Feature.AutoMemoryCleanup.CleanOnTerritoryChange"] = "Feature.AutoMemoryCleanup.CleanOnTerritoryChange",
            ["Feature.AutoMemoryCleanup.CleanOnTerritoryChange.Help"] = "Feature.AutoMemoryCleanup.CleanOnTerritoryChange.Help",
            ["Feature.AutoMemoryCleanup.CleanOnBackground"] = "Feature.AutoMemoryCleanup.CleanOnBackground",
            ["Feature.AutoMemoryCleanup.CleanOnBackground.Help"] = "Feature.AutoMemoryCleanup.CleanOnBackground.Help",
            ["Feature.AutoMemoryCleanup.Cooldown"] = "Feature.AutoMemoryCleanup.Cooldown",
            ["Feature.AutoMemoryCleanup.Cooldown.Help"] = "Feature.AutoMemoryCleanup.Cooldown.Help",
            ["Feature.AutoMemoryCleanup.GuardSection"] = "Feature.AutoMemoryCleanup.GuardSection",
            ["Feature.AutoMemoryCleanup.SkipInCombat"] = "Feature.AutoMemoryCleanup.SkipInCombat",
            ["Feature.AutoMemoryCleanup.SkipInCombat.Help"] = "Feature.AutoMemoryCleanup.SkipInCombat.Help",
            ["Feature.AutoMemoryCleanup.SkipInDuty"] = "Feature.AutoMemoryCleanup.SkipInDuty",
            ["Feature.AutoMemoryCleanup.SkipInDuty.Help"] = "Feature.AutoMemoryCleanup.SkipInDuty.Help",
            ["Feature.AutoMemoryCleanup.SkipInCutscene"] = "Feature.AutoMemoryCleanup.SkipInCutscene",
            ["Feature.AutoMemoryCleanup.SkipInCutscene.Help"] = "Feature.AutoMemoryCleanup.SkipInCutscene.Help",
            ["Feature.AutoMemoryCleanup.RegionSection"] = "Feature.AutoMemoryCleanup.RegionSection",
            ["Feature.AutoMemoryCleanup.RegionSystemSection"] = "Feature.AutoMemoryCleanup.RegionSystemSection",
            ["Feature.AutoMemoryCleanup.Region.ManagedHeapGC"] = "Feature.AutoMemoryCleanup.Region.ManagedHeapGC",
            ["Feature.AutoMemoryCleanup.Region.ManagedHeapGC.Help"] = "Feature.AutoMemoryCleanup.Region.ManagedHeapGC.Help",
            ["Feature.AutoMemoryCleanup.Region.ProcessWorkingSet"] = "Feature.AutoMemoryCleanup.Region.ProcessWorkingSet",
            ["Feature.AutoMemoryCleanup.Region.ProcessWorkingSet.Help"] = "Feature.AutoMemoryCleanup.Region.ProcessWorkingSet.Help",
            ["Feature.AutoMemoryCleanup.Region.SystemWorkingSets"] = "Feature.AutoMemoryCleanup.Region.SystemWorkingSets",
            ["Feature.AutoMemoryCleanup.Region.SystemWorkingSets.Help"] = "Feature.AutoMemoryCleanup.Region.SystemWorkingSets.Help",
            ["Feature.AutoMemoryCleanup.Region.SystemFileCache"] = "Feature.AutoMemoryCleanup.Region.SystemFileCache",
            ["Feature.AutoMemoryCleanup.Region.SystemFileCache.Help"] = "Feature.AutoMemoryCleanup.Region.SystemFileCache.Help",
            ["Feature.AutoMemoryCleanup.Region.StandbyPriority0List"] = "Feature.AutoMemoryCleanup.Region.StandbyPriority0List",
            ["Feature.AutoMemoryCleanup.Region.StandbyPriority0List.Help"] = "Feature.AutoMemoryCleanup.Region.StandbyPriority0List.Help",
            ["Feature.AutoMemoryCleanup.Region.RegistryCache"] = "Feature.AutoMemoryCleanup.Region.RegistryCache",
            ["Feature.AutoMemoryCleanup.Region.RegistryCache.Help"] = "Feature.AutoMemoryCleanup.Region.RegistryCache.Help",
            ["Feature.AutoMemoryCleanup.Region.CombineMemoryLists"] = "Feature.AutoMemoryCleanup.Region.CombineMemoryLists",
            ["Feature.AutoMemoryCleanup.Region.CombineMemoryLists.Help"] = "Feature.AutoMemoryCleanup.Region.CombineMemoryLists.Help",
            ["Feature.AutoMemoryCleanup.Region.StandbyList"] = "Feature.AutoMemoryCleanup.Region.StandbyList",
            ["Feature.AutoMemoryCleanup.Region.StandbyList.Help"] = "Feature.AutoMemoryCleanup.Region.StandbyList.Help",
            ["Feature.AutoMemoryCleanup.Region.ModifiedList"] = "Feature.AutoMemoryCleanup.Region.ModifiedList",
            ["Feature.AutoMemoryCleanup.Region.ModifiedList.Help"] = "Feature.AutoMemoryCleanup.Region.ModifiedList.Help",
            ["Feature.AutoMemoryCleanup.NotifyResult"] = "Feature.AutoMemoryCleanup.NotifyResult",
            ["Feature.AutoMemoryCleanup.NotifyResultWithSystem"] = "Feature.AutoMemoryCleanup.NotifyResultWithSystem",
            ["Feature.AutoMemoryCleanup.NotifyNoRegion"] = "Feature.AutoMemoryCleanup.NotifyNoRegion"
        });

    private const int TERRITORY_SETTLE_SECONDS   = 2;
    private const int SNAPSHOT_INTERVAL_SECONDS  = 2;

    private readonly Settings            config;
    private readonly bool                isElevated;
    private Task<CleanupExecutionResult>? activeTask;
    private MemorySnapshot               latestSnapshot;
    private DateTime                     lastSnapshotUTC;
    private DateTime                     lastCleanupUTC;
    private DateTime                     startedUTC;
    private DateTime                     territoryChangedUTC;
    private bool                         pendingTerritoryCleanup;
    private bool                         wasForeground = true;
    private CleanupExecutionResult?      lastResult;
    private string?                      lastError;

    public AutoMemoryCleanup(Settings config)
    {
        this.config    = config;
        isElevated     = NativeMemoryCleaner.IsProcessElevated();
        latestSnapshot = NativeMemoryCleaner.QueryMemorySnapshot();
        lastSnapshotUTC = DateTime.UtcNow;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        startedUTC              = DateTime.UtcNow;
        wasForeground           = GameState.IsForeground;
        pendingTerritoryCleanup = false;
        RefreshSnapshot(force: true);

        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));
        activation.OnStopping(() => DalamudServices.ClientState.TerritoryChanged -= OnTerritoryChanged);
        DalamudServices.ClientState.TerritoryChanged += OnTerritoryChanged;
        if (!FrameworkManager.Instance().Reg(OnUpdate, 1000))
        {
            throw new InvalidOperationException("Auto memory cleanup update registration failed.");
        }
    }

    protected override void OnStop()
    {
        pendingTerritoryCleanup = false;
        CollectCompletedCleanup();
    }

    public override bool HasSettings => true;

    public override bool ResetSettings()
    {
        config.ResetToDefaults();
        return true;
    }

    private bool IsBusy => activeTask is not null;

    private void OnTerritoryChanged(uint _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        var policy = config.ResolvePolicy();
        if (!policy.CleanOnTerritoryChange)
        {
            return;
        }

        pendingTerritoryCleanup = true;
        territoryChangedUTC     = DateTime.UtcNow;
    }

    private void OnUpdate(IFramework _)
    {
        CollectCompletedCleanup();
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        var nowUTC = DateTime.UtcNow;
        RefreshSnapshot(force: false, nowUTC);

        var isForeground = GameState.IsForeground;
        var enteredBackground = wasForeground && !isForeground;
        wasForeground = isForeground;

        if (IsBusy)
        {
            return;
        }

        var policy = config.ResolvePolicy();
        if (policy.Regions == CleanupRegion.None)
        {
            return;
        }

        var territoryReady = false;
        if (pendingTerritoryCleanup &&
            !DalamudServices.Condition[ConditionFlag.BetweenAreas] &&
            !DalamudServices.Condition[ConditionFlag.BetweenAreas51] &&
            (nowUTC - territoryChangedUTC).TotalSeconds >= TERRITORY_SETTLE_SECONDS)
        {
            territoryReady = true;
        }

        if (IsBlockedByGameState(policy))
        {
            return;
        }

        var referenceUTC = lastCleanupUTC == default ? startedUTC : lastCleanupUTC;
        var trigger = EvaluateAutoTrigger(
            policy,
            latestSnapshot,
            nowUTC,
            lastCleanupUTC,
            referenceUTC,
            territoryReady,
            enteredBackground);

        if (trigger is null)
        {
            return;
        }

        if (trigger == CleanupTrigger.TerritoryChange)
        {
            pendingTerritoryCleanup = false;
        }

        BeginCleanup(trigger.Value, policy.Regions);
    }

    internal static CleanupTrigger? EvaluateAutoTrigger
    (
        EffectivePolicy policy,
        MemorySnapshot  snapshot,
        DateTime        nowUTC,
        DateTime        lastCleanupUTC,
        DateTime        intervalReferenceUTC,
        bool            territoryReady,
        bool            enteredBackground
    )
    {
        if (policy.Regions == CleanupRegion.None)
        {
            return null;
        }

        if (lastCleanupUTC != default && (nowUTC - lastCleanupUTC).TotalSeconds < policy.CooldownSeconds)
        {
            return null;
        }

        if (policy.CleanOnTerritoryChange && territoryReady)
        {
            return CleanupTrigger.TerritoryChange;
        }

        if (policy.CleanOnBackground && enteredBackground)
        {
            return CleanupTrigger.Background;
        }

        if (policy.CleanOnThreshold &&
            snapshot.TotalPhysicalBytes > 0UL &&
            snapshot.SystemLoadPercent >= (uint)policy.MemoryThresholdPercent)
        {
            return CleanupTrigger.MemoryThreshold;
        }

        if (policy.CleanOnProcessLimit &&
            snapshot.ProcessWorkingSetBytes >= (ulong)policy.ProcessWorkingSetLimitMB * 1024UL * 1024UL)
        {
            return CleanupTrigger.ProcessLimit;
        }

        if (policy.CleanOnInterval &&
            intervalReferenceUTC != default &&
            (nowUTC - intervalReferenceUTC).TotalMinutes >= policy.IntervalMinutes)
        {
            return CleanupTrigger.Interval;
        }

        return null;
    }

    private static bool IsBlockedByGameState(EffectivePolicy policy)
    {
        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
        {
            return true;
        }

        if (policy.SkipInCombat && condition[ConditionFlag.InCombat])
        {
            return true;
        }

        if (policy.SkipInDuty && condition[ConditionFlag.BoundByDuty])
        {
            return true;
        }

        if (policy.SkipInCutscene &&
            (condition[ConditionFlag.OccupiedInCutSceneEvent] ||
             condition[ConditionFlag.WatchingCutscene] ||
             condition[ConditionFlag.WatchingCutscene78]))
        {
            return true;
        }

        return false;
    }

    private void BeginCleanup
    (
        CleanupTrigger trigger,
        CleanupRegion  regions
    )
    {
        if (IsBusy)
        {
            return;
        }

        if (regions == CleanupRegion.None)
        {
            if (trigger == CleanupTrigger.Manual)
            {
                OmniNotifier.Popup(Title, Text("NotifyNoRegion"), NotificationType.Warning);
            }

            return;
        }

        lastError = null;
        var elevated = isElevated;
        var task = Task.Run(() => NativeMemoryCleaner.Execute(regions, trigger, elevated));
        activeTask = task;
        var lifetime = IsEnabled ? Activation : InstanceLifetime;
        lifetime.Track(task);
    }

    private void CollectCompletedCleanup()
    {
        if (activeTask is not { IsCompleted: true } completed)
        {
            return;
        }

        activeTask = null;
        try
        {
            var result = completed.Result;
            lastResult     = result;
            lastCleanupUTC = result.CompletedAtUTC;
            lastError      = null;
            RefreshSnapshot(force: true, result.CompletedAtUTC);

            if (result.Trigger == CleanupTrigger.Manual || config.NotifyOnCleanup)
            {
                var hasSystemExecution = (result.ExecutedRegions & SYSTEM_ALL_REGIONS) != 0;
                var message = hasSystemExecution
                    ? string.Format(
                        Text("NotifyResultWithSystem"),
                        FormatBytes(result.ProcessWorkingSetFreedBytes),
                        FormatBytes(result.SystemPhysicalFreedBytes),
                        OmniNumberFormatter.FormatMilliseconds(result.ElapsedMS, "0"))
                    : string.Format(
                        Text("NotifyResult"),
                        FormatBytes(result.ProcessWorkingSetFreedBytes),
                        FormatBytes(result.ManagedHeapFreedBytes),
                        OmniNumberFormatter.FormatMilliseconds(result.ElapsedMS, "0"));
                OmniNotifier.Popup(Title, message, NotificationType.Success);
            }
        }
        catch (Exception exception)
        {
            lastError = exception.GetBaseException().Message;
            if (config.NotifyOnCleanup)
            {
                OmniNotifier.Popup(Title, string.Format(Text("StatusError"), lastError), NotificationType.Error);
            }
        }
    }

    private void RefreshSnapshot
    (
        bool      force,
        DateTime? nowOverride = null
    )
    {
        var nowUTC = nowOverride ?? DateTime.UtcNow;
        if (!force && (nowUTC - lastSnapshotUTC).TotalSeconds < SNAPSHOT_INTERVAL_SECONDS)
        {
            return;
        }

        latestSnapshot  = NativeMemoryCleaner.QueryMemorySnapshot();
        lastSnapshotUTC = nowUTC;
    }

    private string Text(string suffix) => OmniLoc.Get(this, $"Feature.AutoMemoryCleanup.{suffix}");
}
