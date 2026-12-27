using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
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
        Category = ModuleCategory.System
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoMemoryCleanupTitle",
            ["Description"] = "AutoMemoryCleanupDescription",
            ["Feature.AutoMemoryCleanup.StatusProcess"] = "Feature.AutoMemoryCleanup.StatusProcess",
            ["Feature.AutoMemoryCleanup.StatusSystem"] = "Feature.AutoMemoryCleanup.StatusSystem",
            ["Feature.AutoMemoryCleanup.StatusLastResult"] = "Feature.AutoMemoryCleanup.StatusLastResult",
            ["Feature.AutoMemoryCleanup.StatusLastResultProcess"] = "Feature.AutoMemoryCleanup.StatusLastResultProcess",
            ["Feature.AutoMemoryCleanup.StatusLastResultGC"] = "Feature.AutoMemoryCleanup.StatusLastResultGC",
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
            ["Feature.AutoMemoryCleanup.CleanOnTerritoryChange"] = "Feature.AutoMemoryCleanup.CleanOnTerritoryChange",
            ["Feature.AutoMemoryCleanup.CleanOnTerritoryChange.Help"] = "Feature.AutoMemoryCleanup.CleanOnTerritoryChange.Help",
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
            ["Feature.AutoMemoryCleanup.NotifyResult"] = "Feature.AutoMemoryCleanup.NotifyResult",
            ["Feature.AutoMemoryCleanup.NotifyResultGC"] = "Feature.AutoMemoryCleanup.NotifyResultGC",
            ["Feature.AutoMemoryCleanup.NotifyResultWithSystem"] = "Feature.AutoMemoryCleanup.NotifyResultWithSystem"
        });

    private const int TERRITORY_SETTLE_SECONDS        = 2;
    private const int SNAPSHOT_INTERVAL_SECONDS       = 2;
    private const int AUTO_COOLDOWN_SECONDS           = 60;
    private const int DISRUPTIVE_TRIM_COOLDOWN_SECONDS = 300;

    private sealed record SnapshotBox(MemorySnapshot Snapshot, DateTime SampledAtUTC);

    private readonly Settings            config;
    private bool?                        isElevatedCache;
    private Task<CleanupExecutionResult>? activeTask;
    private SnapshotBox?                 latestSnapshotBox;
    private int                          snapshotRefreshInFlight;
    private DateTime                     lastCleanupUTC;
    private DateTime                     lastDisruptiveTrimUTC;
    private DateTime                     startedUTC;
    private DateTime                     territoryChangedUTC;
    private bool                         pendingTerritoryCleanup;
    private CleanupExecutionResult?      lastResult;
    private string?                      lastError;

    public AutoMemoryCleanup(Settings config)
    {
        this.config = config;
    }

    private bool IsElevated => isElevatedCache ??= NativeMemoryCleaner.IsProcessElevated();

    private MemorySnapshot LatestSnapshot => Volatile.Read(ref latestSnapshotBox)?.Snapshot ?? default;

    protected override void OnStart(FeatureLifetime activation)
    {
        startedUTC              = DateTime.UtcNow;
        pendingTerritoryCleanup = false;
        RequestSnapshotRefresh(force: true);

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
        RequestSnapshotRefresh(force: false, nowUTC);

        if (IsBusy)
        {
            return;
        }

        if (Volatile.Read(ref latestSnapshotBox) is not { } snapshotBox)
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
            // 切图稳定窗口到达后即消费本次事件，避免因处于冷却/避让期而遗留到数分钟后突然触发。
            pendingTerritoryCleanup = false;
            territoryReady          = true;
        }

        if (IsBlockedByGameState(policy))
        {
            return;
        }

        var referenceUTC = lastCleanupUTC == default ? startedUTC : lastCleanupUTC;
        var trigger = EvaluateAutoTrigger(
            policy,
            snapshotBox.Snapshot,
            nowUTC,
            lastCleanupUTC,
            referenceUTC,
            territoryReady);

        if (trigger is null)
        {
            return;
        }

        var plan = ResolveExecutionPlan(
            policy.Regions,
            trigger.Value,
            GameState.IsForeground,
            nowUTC,
            lastDisruptiveTrimUTC);
        if (plan.Regions == CleanupRegion.None)
        {
            return;
        }

        BeginCleanup(trigger.Value, plan);
    }

    internal static CleanupExecutionPlan ResolveExecutionPlan
    (
        CleanupRegion  requestedRegions,
        CleanupTrigger trigger,
        bool           isForeground,
        DateTime       nowUTC,
        DateTime       lastDisruptiveTrimUTC
    )
    {
        if (requestedRegions == CleanupRegion.None)
        {
            return new(CleanupRegion.None, false);
        }

        if (trigger == CleanupTrigger.Manual || !isForeground)
        {
            return new(requestedRegions, false);
        }

        // 游戏位于前台时，切图和定时清理不主动逐出进程工作集与系统文件缓存，避免引发大量缺页卡顿；仅内存超限时受冷却保护执行。
        var isPressureTrigger = trigger is CleanupTrigger.MemoryThreshold or CleanupTrigger.ProcessLimit;
        var allowDisruptiveTrim = isPressureTrigger &&
            (lastDisruptiveTrimUTC == default ||
             (nowUTC - lastDisruptiveTrimUTC).TotalSeconds >= DISRUPTIVE_TRIM_COOLDOWN_SECONDS);
        var regions = allowDisruptiveTrim
            ? requestedRegions
            : requestedRegions & ~DISRUPTIVE_FOREGROUND_REGIONS;
        return new(regions, true);
    }

    internal static CleanupTrigger? EvaluateAutoTrigger
    (
        EffectivePolicy policy,
        MemorySnapshot  snapshot,
        DateTime        nowUTC,
        DateTime        lastCleanupUTC,
        DateTime        intervalReferenceUTC,
        bool            territoryReady
    )
    {
        if (policy.Regions == CleanupRegion.None)
        {
            return null;
        }

        if (lastCleanupUTC != default && (nowUTC - lastCleanupUTC).TotalSeconds < AUTO_COOLDOWN_SECONDS)
        {
            return null;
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

        if (policy.CleanOnTerritoryChange && territoryReady)
        {
            return CleanupTrigger.TerritoryChange;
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
        CleanupTrigger       trigger,
        CleanupExecutionPlan plan
    )
    {
        if (IsBusy || plan.Regions == CleanupRegion.None)
        {
            return;
        }

        lastError = null;
        var elevated = IsElevated;
        var lifetime = IsEnabled ? Activation : InstanceLifetime;
        var cancellationToken = lifetime.CancellationToken;
        var task = Task.Run(
            () => NativeMemoryCleaner.Execute(plan, trigger, elevated, cancellationToken),
            cancellationToken);
        activeTask = task;
        lifetime.Track(task);
    }

    private void CollectCompletedCleanup()
    {
        if (activeTask is not { IsCompleted: true } completed)
        {
            return;
        }

        activeTask = null;
        if (completed.IsCanceled)
        {
            return;
        }

        try
        {
            var result = completed.Result;
            if (result.ExecutedRegions == CleanupRegion.None)
            {
                return;
            }

            lastResult     = result;
            lastCleanupUTC = result.CompletedAtUTC;
            if ((result.ExecutedRegions & DISRUPTIVE_FOREGROUND_REGIONS) != 0)
            {
                lastDisruptiveTrimUTC = result.CompletedAtUTC;
            }
            lastError = null;
            Volatile.Write(ref latestSnapshotBox, new(result.AfterSnapshot, result.CompletedAtUTC));

            if (result.Trigger == CleanupTrigger.Manual || config.NotifyOnCleanup)
            {
                var elapsed = OmniNumberFormatter.FormatMilliseconds(result.ElapsedMS, "0");
                string message;
                if ((result.ExecutedRegions & SYSTEM_ALL_REGIONS) != 0)
                {
                    message = string.Format(
                        Text("NotifyResultWithSystem"),
                        FormatBytes(result.ProcessWorkingSetFreedBytes),
                        FormatBytes(result.SystemPhysicalFreedBytes),
                        elapsed);
                }
                else if ((result.ExecutedRegions & CleanupRegion.ProcessWorkingSet) != 0)
                {
                    message = string.Format(
                        Text("NotifyResult"),
                        FormatBytes(result.ProcessWorkingSetFreedBytes),
                        FormatBytes(result.ManagedHeapFreedBytes),
                        elapsed);
                }
                else
                {
                    message = string.Format(
                        Text("NotifyResultGC"),
                        FormatBytes(result.ManagedHeapFreedBytes),
                        elapsed);
                }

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

    private void RequestSnapshotRefresh
    (
        bool      force,
        DateTime? nowOverride = null
    )
    {
        var nowUTC = nowOverride ?? DateTime.UtcNow;
        var current = Volatile.Read(ref latestSnapshotBox);
        if (!force && current is not null && (nowUTC - current.SampledAtUTC).TotalSeconds < SNAPSHOT_INTERVAL_SECONDS)
        {
            return;
        }

        var lifetime = IsEnabled ? Activation : InstanceLifetime;
        var cancellationToken = lifetime.CancellationToken;
        if (cancellationToken.IsCancellationRequested ||
            Interlocked.CompareExchange(ref snapshotRefreshInFlight, 1, 0) != 0)
        {
            return;
        }

        var task = Task.Run(
            () =>
            {
                try
                {
                    var snapshot = NativeMemoryCleaner.QueryMemorySnapshot();
                    Volatile.Write(ref latestSnapshotBox, new(snapshot, DateTime.UtcNow));
                }
                finally
                {
                    Volatile.Write(ref snapshotRefreshInFlight, 0);
                }
            },
            cancellationToken);
        lifetime.Track(task);
    }

    private string Text(string suffix) => OmniLoc.Get(this, $"Feature.AutoMemoryCleanup.{suffix}");
}
