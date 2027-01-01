using System.Globalization;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.UI;
using OmniToolbox.UI.Controls;
using OmniToolbox.UI.Theme;
using TreeTools.Dalamud;
using TreeTools.Interop;
using Action = System.Action;
using NativeGatheringPoint = FFXIVClientStructs.FFXIV.Client.Game.Object.GatheringPointObject;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed partial class AutoGather : OmniModuleBase, IModuleAutomation
{
    private const long ACTION_COOLDOWN_MS             = 650;
    private const long TRAVEL_SETTLE_MS               = 1_200;
    private const long NODE_INTERACT_TIMEOUT_MS       = 12_000;
    private const long NODE_OBJECT_COOLDOWN_MS        = 20_000;
    private const long NODE_RESPAWN_TARGET_TIMEOUT_MS = 15_000;
    private const long ANCHOR_SCAN_WAIT_MS            = 2_500;
    private const long RESPAWN_WAIT_INTERVAL_MS       = 4_000;
    private const long RESPAWN_WAIT_TIMEOUT_MS        = 120_000;
    private const float NODE_VISIBILITY_DISTANCE      = 50f;
    private const uint ACTION_TRUTH_MOUNTAIN          = 238;
    private const uint STATUS_TRUTH_MOUNTAIN          = 222;
    private const uint ACTION_TRUTH_FORESTS           = 221;
    private const uint STATUS_TRUTH_FORESTS           = 221;

    public sealed class Settings
    {
        public int DefaultQuantity { get; set; } = 20;
    }

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Automation,
        Author   = "YouShu"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]                             = "AutoGatherTitle",
            ["Description"]                       = "AutoGatherDescription",
            ["Feature.AutoGather.StatusFormat"]   = "Feature.AutoGather.StatusFormat",
            ["Feature.AutoGather.Disabled"]       = "Feature.AutoGather.Disabled",
            ["Feature.AutoGather.JobMissing"]     = "Feature.AutoGather.JobMissing",
            ["Feature.AutoGather.NoLocation"]     = "Feature.AutoGather.NoLocation",
            ["Feature.AutoGather.TeleportFailed"] = "Feature.AutoGather.TeleportFailed",
            ["Feature.AutoGather.Completed"]      = "Feature.AutoGather.Completed",
            ["Feature.AutoGather.NoNodeFound"]    = "Feature.AutoGather.NoNodeFound",
            ["Feature.AutoGather.Gathering"]      = "Feature.AutoGather.Gathering",
            ["Feature.AutoGather.MovingToNode"]   = "Feature.AutoGather.MovingToNode",
            ["Feature.AutoGather.Teleporting"]    = "Feature.AutoGather.Teleporting",
            ["Feature.AutoGather.SwitchingJob"]   = "Feature.AutoGather.SwitchingJob",
            ["Feature.AutoGather.NavUnavailable"] = "Feature.AutoGather.NavUnavailable",
            ["Feature.AutoGather.FolkloreMissing"]= "Feature.AutoGather.FolkloreMissing",
            ["Feature.AutoGather.LevelRequired"]  = "Feature.AutoGather.LevelRequired",
            ["Feature.AutoGather.MountRequired"]  = "Feature.AutoGather.MountRequired",
            ["Feature.AutoGather.WaitingTimed"]          = "Feature.AutoGather.WaitingTimed",
            ["Feature.AutoGather.WaitingTimedCountdown"] = "Feature.AutoGather.WaitingTimedCountdown",
            ["Feature.AutoGather.WaitingRespawn"]        = "Feature.AutoGather.WaitingRespawn",
            ["Feature.AutoGather.RespawnTimeout"]        = "Feature.AutoGather.RespawnTimeout",
            ["Feature.AutoGather.Mounting"]              = "Feature.AutoGather.Mounting"
        });

    private readonly Settings                           config;
    private readonly Func<uint, Vector3, bool>          tryTeleportToNearest;
    private readonly Func<uint, bool>                   tryTeleportToTerritory;
    private readonly Func<bool>                         isTeleportBusy;
    private readonly Action                             cancelTeleport;
    private readonly AutoMount                        autoMount;
    private readonly List<GatherAnchor>               anchorPoints = [];
    private readonly List<uint>                       visitedPointIDs = [];
    private readonly HashSet<int>                     seenEmptyAnchors = [];
    private readonly Dictionary<ulong, long>          cooldownObjects = [];

    private readonly Queue<uint>                      plannedActions = [];
    private bool    isRunning;
    private bool    waitingForFinish;
    private bool    waitingForTimedWindow;
    private int     timedWindowWaitSeconds;
    private bool    luckUsedOnNode;
    private int     lastIntegrity;
    private int     lastCollectedCount;
    private uint    targetItemID;
    private string  targetItemName = string.Empty;
    private uint    targetClassJobID;
    private uint    targetTerritoryID;
    private uint    targetActiveHourMask;
    private string  targetTimedWindowText = string.Empty;
    private long    depletedWindowKey = -1;
    private int     baselineCount;
    private int     targetDeltaQuantity;
    private int     anchorIndex = -1;
    private ulong   activeNodeObjectID;
    private uint    activeNodeBaseID;
    private uint    uniquePointCount;
    private long    nextActionAt;
    private long    zoneEnteredAt;
    private long    lastProgressAt;
    private long    anchorArrivedAt;
    private long    nodeInteractStartedAt;
    private long    untargetableWaitStartedAt;
    private long    respawnWaitUntil;
    private long    teleportWaitStartedAt;
    private int     teleportAttempts;
    private int     mountAttempts;
    private int     takeoffAttempts;
    private int     navFailAttempts;
    private NavexReadyWaiter navWaiter;
    private bool    teleportDispatched;
    private string  statusText = string.Empty;

    public AutoGather
    (
        Settings                  config,
        Action                    saveConfig,
        Func<uint, Vector3, bool> tryTeleportToNearest,
        Func<uint, bool>          tryTeleportToTerritory,
        Func<bool>                isTeleportBusy,
        Action                    cancelTeleport,
        AutoMount                 autoMount
    )
    {
        this.config                 = config;
        this.tryTeleportToNearest   = tryTeleportToNearest;
        this.tryTeleportToTerritory = tryTeleportToTerritory;
        this.isTeleportBusy         = isTeleportBusy;
        this.cancelTeleport         = cancelTeleport;
        this.autoMount              = autoMount;
    }

    public bool IsRunning => isRunning;

    public bool IsWaitingForTimedWindow => isRunning && waitingForTimedWindow;

    public int TimedWindowWaitSeconds => timedWindowWaitSeconds;

    public string StatusText => statusText;

    public int CollectedCount => targetItemID == 0 ? 0 : Math.Max(0, GameUIHelper.GetOwnedItemCount(targetItemID) - baselineCount);

    public int TargetQuantity => targetDeltaQuantity;

    public IReadOnlyList<string> AutomationActions => ["start", "stop"];

    public bool IsAutomationBusy => isRunning;

    public string AutomationState => isRunning ? statusText : string.Empty;

    public override bool HasSettings => false;

    public bool TryRunAutomation(string action, string arguments, out string error)
    {
        error = string.Empty;
        if (string.Equals(action, "stop", StringComparison.OrdinalIgnoreCase))
        {
            Stop();
            return true;
        }

        if (string.Equals(action, "start", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(arguments.Trim(), out var parsedID) &&
            parsedID != 0)
        {
            if (TryStartByItemID(parsedID, Math.Clamp(config.DefaultQuantity, 1, 999), out error))
                return true;
            return false;
        }

        error = "invalid_arguments";
        return false;
    }

    public bool StopAutomation()
    {
        if (!isRunning)
            return false;

        Stop();
        return true;
    }

    public unsafe bool TryStartByItemID(uint itemID, int quantity, out string error)
    {
        error = string.Empty;
        if (!autoMount.IsEnabled)
        {
            error = OmniLoc.Get(this, "Feature.AutoGather.MountRequired");
            return false;
        }

        if (!TryResolveGatherTarget(itemID, out var resolved))
        {
            error = OmniLoc.Get(this, "Feature.AutoGather.NoLocation");
            return false;
        }

        if (resolved.RequiredBookItemID != 0 &&
            LuminaGetter.TryGetRow<Item>(resolved.RequiredBookItemID, out var bookItem) &&
            !DalamudServices.UnlockState.IsItemUnlocked(bookItem))
        {
            error = string.Format(OmniLoc.Get(this, "Feature.AutoGather.FolkloreMissing"), bookItem.Name.ToString());
            return false;
        }

        if (resolved.RequiredQuestID != 0 && !QuestManager.IsQuestComplete(resolved.RequiredQuestID))
        {
            var questName = LuminaGetter.TryGetRow<Quest>(resolved.RequiredQuestID, out var quest)
                ? quest.Name.ToString()
                : $"#{resolved.RequiredQuestID}";
            error = string.Format(OmniLoc.Get("ItemAtlas.Unlock.QuestMissing"), questName);
            return false;
        }

        var playerState = PlayerState.Instance();
        if (playerState != null && resolved.RequiredLevel > 0 &&
            LuminaGetter.TryGetRow<ClassJob>(resolved.ClassJobID, out var job) &&
            job.ExpArrayIndex >= 0 && job.ExpArrayIndex < playerState->ClassJobLevels.Length &&
            playerState->ClassJobLevels[job.ExpArrayIndex] < resolved.RequiredLevel)
        {
            error = string.Format(OmniLoc.Get(this, "Feature.AutoGather.LevelRequired"), job.Name.ToString(), resolved.RequiredLevel);
            return false;
        }

        StartTarget(
            itemID,
            resolved.ItemName,
            resolved.ClassJobID,
            resolved.TerritoryID,
            resolved.Anchors.Count > 0 ? resolved.Anchors[0].Position : Vector3.Zero,
            resolved.Anchors.Count > 0,
            quantity,
            resolved.Anchors.Count > 0 ? resolved.Anchors.Select(static a => a.Position).ToList() : null,
            resolved.ActiveHourMask,
            resolved.TimedWindowText,
            resolved.Anchors);
        return true;
    }

    public void StartTarget
    (
        uint                    itemID,
        string                  itemName,
        uint                    classJobID,
        uint                    territoryID,
        Vector3                 worldPos,
        bool                    hasWorldPos,
        int                     quantity,
        IReadOnlyList<Vector3>? extraAnchors    = null,
        uint                    activeHourMask  = 0,
        string                  timedWindowText = ""
    ) => StartTarget(itemID, itemName, classJobID, territoryID, worldPos, hasWorldPos, quantity, extraAnchors, activeHourMask, timedWindowText, null);

    internal void StartTarget
    (
        uint                         itemID,
        string                       itemName,
        uint                         classJobID,
        uint                         territoryID,
        Vector3                      worldPos,
        bool                         hasWorldPos,
        int                          quantity,
        IReadOnlyList<Vector3>?      extraAnchors,
        uint                         activeHourMask,
        string                       timedWindowText,
        IReadOnlyList<GatherAnchor>? resolvedAnchors
    )
    {
        Stop();
        if (itemID == 0 || quantity <= 0)
            return;

        anchorPoints.Clear();
        if (resolvedAnchors is { Count: > 0 })
        {
            anchorPoints.AddRange(resolvedAnchors);
        }
        else if (extraAnchors is { Count: > 0 })
        {
            for (var i = 0; i < extraAnchors.Count; i++)
                anchorPoints.Add(new GatherAnchor(0, 0, extraAnchors[i], HasExactY: extraAnchors[i].Y != 0f));
        }
        else if (TryResolveGatherTarget(itemID, out var resolved) &&
                 (territoryID == 0 || resolved.TerritoryID == territoryID))
        {
            anchorPoints.AddRange(resolved.Anchors);
            territoryID = resolved.TerritoryID;
            if (activeHourMask == 0 && resolved.ActiveHourMask != 0)
            {
                activeHourMask = resolved.ActiveHourMask;
                timedWindowText = resolved.TimedWindowText;
            }
        }
        else if (hasWorldPos)
        {
            anchorPoints.Add(new GatherAnchor(0, 0, worldPos, HasExactY: worldPos.Y != 0f));
        }

        targetItemID              = itemID;
        targetItemName            = string.IsNullOrEmpty(itemName) ? $"#{itemID}" : itemName;
        targetClassJobID          = classJobID is 16 or 17 ? classJobID : 16u;
        targetTerritoryID         = territoryID;
        targetActiveHourMask      = activeHourMask;
        targetTimedWindowText     = timedWindowText;
        depletedWindowKey         = -1;
        baselineCount             = GameUIHelper.GetOwnedItemCount(itemID);
        lastCollectedCount        = 0;
        targetDeltaQuantity       = Math.Clamp(quantity, 1, 999);
        anchorIndex               = -1;
        activeNodeObjectID        = 0;
        activeNodeBaseID          = 0;
        uniquePointCount          = (uint)anchorPoints.Where(static a => a.PointID != 0).Select(static a => a.PointID).Distinct().Count();
        visitedPointIDs.Clear();
        seenEmptyAnchors.Clear();
        cooldownObjects.Clear();
        waitingForTimedWindow     = false;
        timedWindowWaitSeconds    = 0;
        teleportDispatched        = false;
        waitingForFinish          = false;
        luckUsedOnNode            = false;
        lastIntegrity             = 0;
        plannedActions.Clear();
        nextActionAt              = 0;
        zoneEnteredAt             = Environment.TickCount64;
        lastProgressAt            = Environment.TickCount64;
        anchorArrivedAt           = 0;
        nodeInteractStartedAt     = 0;
        untargetableWaitStartedAt = 0;
        respawnWaitUntil          = 0;
        teleportWaitStartedAt     = 0;
        teleportAttempts          = 0;
        mountAttempts             = 0;
        takeoffAttempts           = 0;
        navFailAttempts           = 0;
        navWaiter.Reset();
        isRunning                 = true;
        statusText                = string.Format(OmniLoc.Get(this, "Feature.AutoGather.StatusFormat"), targetItemName, 0, targetDeltaQuantity);
    }

    public void Stop(string? reason = null)
    {
        if (isRunning)
        {
            NavexNavigation.StopPathfind();
            if (teleportDispatched && isTeleportBusy())
                cancelTeleport();
            CloseGatheringAddonIfOwned();
        }

        isRunning                 = false;
        waitingForFinish          = false;
        waitingForTimedWindow     = false;
        timedWindowWaitSeconds    = 0;
        luckUsedOnNode            = false;
        lastIntegrity             = 0;
        lastCollectedCount        = 0;
        depletedWindowKey         = -1;
        plannedActions.Clear();
        visitedPointIDs.Clear();
        seenEmptyAnchors.Clear();
        cooldownObjects.Clear();
        anchorIndex               = -1;
        activeNodeObjectID        = 0;
        activeNodeBaseID          = 0;
        uniquePointCount          = 0;
        anchorArrivedAt           = 0;
        nodeInteractStartedAt     = 0;
        untargetableWaitStartedAt = 0;
        respawnWaitUntil          = 0;
        teleportDispatched        = false;
        teleportWaitStartedAt     = 0;
        teleportAttempts          = 0;
        mountAttempts             = 0;
        takeoffAttempts           = 0;
        navFailAttempts           = 0;
        navWaiter.Reset();
        if (!string.IsNullOrEmpty(reason))
            statusText = reason;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        Activation.OnStopping(() => DalamudServices.Framework.Update -= OnFrameworkUpdate);
        DalamudServices.Framework.Update += OnFrameworkUpdate;
    }

    protected override void OnStop()
    {
        Stop(OmniLoc.Get(this, "Feature.AutoGather.Disabled"));
    }

    protected override bool OnInterruptAutomation()
    {
        if (!isRunning)
            return false;

        Stop();
        return true;
    }

    public override bool DrawSettings() => false;

    public void TickExternal()
    {
        if (isRunning && !IsEnabled)
            TickStateMachine();
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (isRunning)
            TickStateMachine();
    }

    private unsafe void TickStateMachine()
    {
        if (!DalamudServices.ClientState.IsLoggedIn || DalamudServices.ObjectTable.LocalPlayer is not { } player)
            return;

        var now = Environment.TickCount64;
        var collected = CollectedCount;
        if (collected > lastCollectedCount)
        {
            lastCollectedCount = collected;
            lastProgressAt = now;
            respawnWaitUntil = 0;
        }
        if (waitingForFinish || collected >= targetDeltaQuantity)
        {
            waitingForFinish = true;
            NavexNavigation.StopPathfind();
            if (DalamudServices.Condition[ConditionFlag.ExecutingGatheringAction])
                return;

            var openAddon = DalamudServices.GameGUI.GetAddonByName<AddonGathering>("Gathering");
            if (openAddon != null && openAddon->IsVisible)
            {
                if (now >= nextActionAt)
                {
                    openAddon->Close(true);
                    nextActionAt = now + 400;
                }
                return;
            }

            if (DalamudServices.Condition[ConditionFlag.Gathering] ||
                DalamudServices.Condition[ConditionFlag.OccupiedInEvent])
                return;

            isRunning          = false;
            waitingForFinish   = false;
            activeNodeObjectID = 0;
            plannedActions.Clear();
            statusText         = string.Format(OmniLoc.Get(this, "Feature.AutoGather.Completed"), targetItemName, collected);
            return;
        }

        if (DalamudServices.Condition[ConditionFlag.BetweenAreas] ||
            DalamudServices.Condition[ConditionFlag.BetweenAreas51] ||
            DalamudServices.Condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            zoneEnteredAt   = now;
            takeoffAttempts = 0;
            navFailAttempts = 0;
            navWaiter.Reset();
            return;
        }

        if (now < nextActionAt)
            return;

        // 限时采集点提前暴露等待状态，便于队列调度先执行其他已就绪条目而不阻塞在未开启的窗口期。
        if (targetActiveHourMask != 0 && !DalamudServices.Condition[ConditionFlag.Gathering])
        {
            var etNow = GetCurrentEorzeaTimeSeconds();
            var windowActive = IsEorzeaHourActive(targetActiveHourMask, etNow, out var etHour, out var etMin);
            var currentWindowKey = GetActiveWindowKey(targetActiveHourMask, etNow);
            if (!windowActive || (depletedWindowKey >= 0 && depletedWindowKey == currentWindowKey))
            {
                var waitSec = windowActive
                    ? GetNextDistinctWindowSeconds(targetActiveHourMask, etNow, currentWindowKey, out var nextHour)
                    : GetSecondsUntilNextWindow(targetActiveHourMask, etNow, out nextHour);
                waitingForTimedWindow = true;
                timedWindowWaitSeconds = waitSec;
                lastProgressAt = now;
                statusText = waitSec > 0
                    ? string.Format(
                        OmniLoc.Get(this, "Feature.AutoGather.WaitingTimedCountdown"),
                        targetItemName,
                        targetTimedWindowText,
                        $"{etHour:00}:{etMin:00}",
                        $"{nextHour:00}:00",
                        FormatWaitDuration(waitSec))
                    : string.Format(
                        OmniLoc.Get(this, "Feature.AutoGather.WaitingTimed"),
                        targetItemName,
                        targetTimedWindowText,
                        $"{etHour:00}:{etMin:00}");

                // 等待窗口开启期间若尚未进入目标地图或远离首个锚点，仍提前传送并飞往就位。
                if (DalamudServices.ClientState.TerritoryType == targetTerritoryID && anchorPoints.Count > 0)
                {
                    var preAnchor = anchorPoints[0].Position;
                    var preDist = Vector2.Distance(new Vector2(player.Position.X, player.Position.Z), new Vector2(preAnchor.X, preAnchor.Z));
                    if (preDist < 14f)
                    {
                        nextActionAt = now + 1_000;
                        return;
                    }
                }
                else
                {
                    nextActionAt = now + 1_000;
                    return;
                }
            }
            else
            {
                waitingForTimedWindow = false;
                timedWindowWaitSeconds = 0;
                if (depletedWindowKey >= 0 && depletedWindowKey != currentWindowKey)
                {
                    depletedWindowKey = -1;
                    seenEmptyAnchors.Clear();
                    visitedPointIDs.Clear();
                }
            }
        }
        else
        {
            waitingForTimedWindow = false;
            timedWindowWaitSeconds = 0;
        }

        // 1. 切换采矿/园艺职业套装
        if (player.ClassJob.RowId != targetClassJobID)
        {
            if (DalamudServices.Condition[ConditionFlag.InCombat] || DalamudServices.Condition[ConditionFlag.Gathering])
                return;

            if (!LocalPlayerState.TryFindClassJobGearset(targetClassJobID, out var gearset) ||
                !LocalPlayerState.SwitchGearset(gearset))
            {
                Stop(OmniLoc.Get(this, "Feature.AutoGather.JobMissing"));
                return;
            }

            nextActionAt = now + 900;
            statusText   = string.Format(OmniLoc.Get(this, "Feature.AutoGather.SwitchingJob"), targetItemName);
            return;
        }

        // 2. 传送至目标地图
        if (targetTerritoryID <= 1)
        {
            Stop(OmniLoc.Get(this, "Feature.AutoGather.NoLocation"));
            return;
        }

        if (DalamudServices.ClientState.TerritoryType != targetTerritoryID)
        {
            if (isTeleportBusy())
                return;

            // 切职业或动作僵直期间传送动作(Action 5)可能短暂不可用，先等就绪并有限重试，避免误报传送失败
            var actionMgr = ActionManager.Instance();
            var teleportActionReady = actionMgr != null &&
                                      actionMgr->GetActionStatus(ActionType.Action, 5) == 0 &&
                                      !DalamudServices.Condition[ConditionFlag.Casting];
            if (!teleportActionReady)
            {
                if (teleportWaitStartedAt == 0)
                    teleportWaitStartedAt = now;
                if (now - teleportWaitStartedAt < 5_000)
                {
                    nextActionAt = now + 250;
                    return;
                }
            }

            var ok = anchorPoints.Count > 0
                ? tryTeleportToNearest(targetTerritoryID, anchorPoints[0].Position)
                : tryTeleportToTerritory(targetTerritoryID);
            if (!ok)
            {
                teleportAttempts++;
                if (teleportAttempts < 3)
                {
                    nextActionAt = now + 900;
                    return;
                }

                Stop(string.Format(OmniLoc.Get(this, "Feature.AutoGather.TeleportFailed"), targetItemName));
                return;
            }

            teleportWaitStartedAt = 0;
            teleportAttempts      = 0;
            teleportDispatched    = true;
            nextActionAt          = now + 1_000;
            statusText            = string.Format(OmniLoc.Get(this, "Feature.AutoGather.Teleporting"), targetItemName);
            return;
        }

        teleportWaitStartedAt = 0;
        teleportAttempts      = 0;

        if (isTeleportBusy() || now - zoneEnteredAt < TRAVEL_SETTLE_MS)
            return;

        // 2.5 采矿/园艺自动开启「山岳之相 / 丛林之相」（限时未知/传说采集点必需）
        if (player.Level >= 46 && !DalamudServices.Condition[ConditionFlag.Gathering] && !DalamudServices.Condition[ConditionFlag.InCombat])
        {
            var truthStatus = targetClassJobID == 16 ? STATUS_TRUTH_MOUNTAIN : STATUS_TRUTH_FORESTS;
            var truthAction = targetClassJobID == 16 ? ACTION_TRUTH_MOUNTAIN : ACTION_TRUTH_FORESTS;
            if (!HasStatus(player, truthStatus))
            {
                var actionMgr = ActionManager.Instance();
                if (actionMgr != null && actionMgr->GetActionStatus(ActionType.Action, truthAction) == 0)
                {
                    actionMgr->UseAction(ActionType.Action, truthAction);
                    nextActionAt = now + 700;
                    return;
                }
            }
        }

        // 3. 若采集窗口已打开，按最优技能循环释放采集技能后挥镐采集目标物品
        var addon = DalamudServices.GameGUI.GetAddonByName<AddonGathering>("Gathering");
        if (addon != null && addon->IsVisible)
        {
            lastProgressAt = now;
            if (DalamudServices.Condition[ConditionFlag.ExecutingGatheringAction])
                return;

            var hasTargetSlot = TryReadGatherWindow(
                addon,
                targetItemID,
                out var targetSlot,
                out var integrityRemaining,
                out var integrityMax,
                out var hasUnhidden);

            if (lastIntegrity > 0 && integrityRemaining > lastIntegrity + 1)
                plannedActions.Clear();
            lastIntegrity = integrityRemaining;

            var actionMgr = ActionManager.Instance();
            if (!hasTargetSlot)
            {
                if (!luckUsedOnNode && !hasUnhidden && actionMgr != null &&
                    IsActionUnlocked(targetClassJobID, (uint)player.Level, ActLuck))
                {
                    var luckID = ActLuck.GetActionID(targetClassJobID);
                    if (actionMgr->GetActionStatus(ActionType.Action, luckID) == 0)
                    {
                        luckUsedOnNode = true;
                        actionMgr->UseAction(ActionType.Action, luckID);
                        nextActionAt = now + ACTION_COOLDOWN_MS;
                        statusText   = string.Format(OmniLoc.Get(this, "Feature.AutoGather.Gathering"), targetItemName, collected, targetDeltaQuantity);
                        return;
                    }
                }

                addon->Close(true);
                RecordVisitedNode(activeNodeBaseID, activeNodeObjectID, now);
                activeNodeObjectID = 0;
                activeNodeBaseID   = 0;
                luckUsedOnNode     = false;
                lastIntegrity      = 0;
                plannedActions.Clear();
                nextActionAt       = now + 600;
                return;
            }

            if (actionMgr != null &&
                IsActionUnlocked(targetClassJobID, (uint)player.Level, ActWise) &&
                HasStatus(player, STATUS_SOLID_AGE) &&
                integrityRemaining < integrityMax)
            {
                var wiseID = ActWise.GetActionID(targetClassJobID);
                if (actionMgr->GetActionStatus(ActionType.Action, wiseID) == 0)
                {
                    plannedActions.Clear();
                    actionMgr->UseAction(ActionType.Action, wiseID);
                    nextActionAt = now + ACTION_COOLDOWN_MS;
                    statusText   = string.Format(OmniLoc.Get(this, "Feature.AutoGather.Gathering"), targetItemName, collected, targetDeltaQuantity);
                    return;
                }
            }

            if (plannedActions.Count == 0 && integrityRemaining > 0)
            {
                var remainingNeeded = Math.Max(0, targetDeltaQuantity - collected);
                var plan = BuildOptimalGatherPlan(
                    player,
                    targetClassJobID,
                    targetSlot,
                    integrityRemaining,
                    integrityMax,
                    isTimedNode: targetActiveHourMask != 0,
                    remainingNeeded: remainingNeeded);
                while (plan.TryDequeue(out var stepActionID))
                    plannedActions.Enqueue(stepActionID);
            }

            while (plannedActions.TryDequeue(out var nextSkillID))
            {
                if (nextSkillID == 0)
                    break;

                if (actionMgr != null && actionMgr->GetActionStatus(ActionType.Action, nextSkillID) == 0)
                {
                    actionMgr->UseAction(ActionType.Action, nextSkillID);
                    nextActionAt = now + ACTION_COOLDOWN_MS;
                    statusText   = string.Format(OmniLoc.Get(this, "Feature.AutoGather.Gathering"), targetItemName, collected, targetDeltaQuantity);
                    return;
                }
            }

            addon->FireCallbackInt(targetSlot.Index);
            nextActionAt = now + ACTION_COOLDOWN_MS;
            statusText   = string.Format(OmniLoc.Get(this, "Feature.AutoGather.Gathering"), targetItemName, collected, targetDeltaQuantity);
            return;
        }

        if (luckUsedOnNode || activeNodeObjectID != 0 || activeNodeBaseID != 0)
        {
            // 采集点耗尽后窗口自然关闭，记录已访问点位以便轮巡下一簇或标记当前窗口期耗尽。
            if (activeNodeBaseID != 0 || activeNodeObjectID != 0)
                RecordVisitedNode(activeNodeBaseID, activeNodeObjectID, now);
            activeNodeObjectID    = 0;
            activeNodeBaseID      = 0;
            nodeInteractStartedAt = 0;
            anchorArrivedAt       = 0;
        }

        luckUsedOnNode = false;
        lastIntegrity  = 0;
        plannedActions.Clear();
        PruneExpiredCooldowns(now);

        // 4. 在 ObjectTable 中查找最近可交互的匹配采集点（同时检查是否存在正在刷新的不可交互点位）
        var node = FindNearestMatchingNode(player, targetClassJobID, targetItemID, now, out var respawningNode);
        if (node is not null)
        {
            untargetableWaitStartedAt = 0;
            respawnWaitUntil          = 0;
            anchorArrivedAt           = 0;

            var dist = Vector3.Distance(player.Position, node.Position);
            if (dist <= 3.5f)
            {
                NavexNavigation.StopPathfind();
                if (DalamudServices.Condition[ConditionFlag.Mounted])
                {
                    AutoMount.DismountNow(autoMount, forceNativeWhileFlying: true);
                    nextActionAt = now + 650;
                    return;
                }

                if (activeNodeObjectID != node.GameObjectID)
                {
                    activeNodeObjectID    = node.GameObjectID;
                    activeNodeBaseID      = node.DataID;
                    nodeInteractStartedAt = now;
                }
                else if (now - nodeInteractStartedAt > NODE_INTERACT_TIMEOUT_MS)
                {
                    // 交互超时多为点位正在消失或无法响应，临时加入冷却跳过而非中止整项任务。
                    cooldownObjects[node.GameObjectID] = now + NODE_OBJECT_COOLDOWN_MS;
                    activeNodeObjectID    = 0;
                    activeNodeBaseID      = 0;
                    nodeInteractStartedAt = 0;
                    nextActionAt          = now + 400;
                    return;
                }

                if (TargetManager.Target?.GameObjectID != node.GameObjectID)
                    TargetManager.Target = node;

                var interacted = TargetManager.Instance().InteractWithObject(node, checkLoS: false) != 0;
                statusText = string.Format(
                    OmniLoc.Get(this, interacted ? "Feature.AutoGather.Gathering" : "Feature.AutoGather.MovingToNode"),
                    targetItemName,
                    collected,
                    targetDeltaQuantity);
                nextActionAt = now + 800;
                return;
            }

            if (!EnsureNavexReady(now))
                return;

            if (dist > 10f && EnsureMountedForTravel(player, now))
                return;

            var dest = ResolveFloorPoint(node.Position, 12f);
            var fly = DalamudServices.Condition[ConditionFlag.Mounted] && NavexNavigation.IsFlightReady;
            if (!DriveNavigationTo(dest, fly, now, 500, out var nodePlanFailed))
                return;

            if (nodePlanFailed && navFailAttempts >= 3)
            {
                cooldownObjects[node.GameObjectID] = now + NODE_OBJECT_COOLDOWN_MS;
                navFailAttempts                    = 0;
                nextActionAt                       = now + 400;
                return;
            }

            statusText = string.Format(OmniLoc.Get(this, "Feature.AutoGather.MovingToNode"), targetItemName, collected, targetDeltaQuantity);
            return;
        }

        if (respawningNode is not null)
        {
            if (untargetableWaitStartedAt == 0)
                untargetableWaitStartedAt = now;

            if (now - untargetableWaitStartedAt <= NODE_RESPAWN_TARGET_TIMEOUT_MS)
            {
                statusText = string.Format(OmniLoc.Get(this, "Feature.AutoGather.WaitingRespawn"), targetItemName, collected, targetDeltaQuantity);
                nextActionAt = now + 500;
                return;
            }

            cooldownObjects[respawningNode.GameObjectID] = now + NODE_OBJECT_COOLDOWN_MS;
            untargetableWaitStartedAt = 0;
        }
        else
        {
            untargetableWaitStartedAt = 0;
        }

        // 5. 视野内暂无可见点位：限时点优先参考小地图采集标记；普通点轮巡真实刷新坐标锚点并在全部暂空时等待刷新重试
        if (targetActiveHourMask != 0 && !waitingForTimedWindow && TryGetMiniMapGatheringMarker(out var markerPos))
        {
            var markerDist = Vector2.Distance(new Vector2(player.Position.X, player.Position.Z), markerPos);
            if (markerDist >= 14f)
            {
                if (!EnsureNavexReady(now))
                    return;
                if (markerDist > 12f && EnsureMountedForTravel(player, now))
                    return;

                var markerDest = ResolveFloorPointXZ(markerPos, player.Position.Y, 45f);
                var fly = DalamudServices.Condition[ConditionFlag.Mounted] && NavexNavigation.IsFlightReady;
                if (!DriveNavigationTo(markerDest, fly, now, 600, out _))
                    return;

                statusText = string.Format(OmniLoc.Get(this, "Feature.AutoGather.MovingToNode"), targetItemName, collected, targetDeltaQuantity);
                return;
            }
        }

        if (anchorPoints.Count == 0)
        {
            Stop(OmniLoc.Get(this, "Feature.AutoGather.NoNodeFound"));
            return;
        }

        if (waitingForTimedWindow)
        {
            nextActionAt = now + 1_000;
            return;
        }

        if (respawnWaitUntil > now)
        {
            if (now - lastProgressAt > RESPAWN_WAIT_TIMEOUT_MS)
            {
                Stop(string.Format(OmniLoc.Get(this, "Feature.AutoGather.RespawnTimeout"), targetItemName, collected, targetDeltaQuantity));
                return;
            }

            statusText = string.Format(OmniLoc.Get(this, "Feature.AutoGather.WaitingRespawn"), targetItemName, collected, targetDeltaQuantity);
            nextActionAt = now + 500;
            return;
        }

        if (!EnsureNavexReady(now))
            return;

        if (anchorIndex < 0 || anchorIndex >= anchorPoints.Count || seenEmptyAnchors.Contains(anchorIndex))
        {
            var nextIndex = SelectNextAnchorIndex(player.Position, anchorPoints, seenEmptyAnchors, visitedPointIDs);
            if (nextIndex < 0)
            {
                if (now - lastProgressAt > RESPAWN_WAIT_TIMEOUT_MS)
                {
                    Stop(string.Format(OmniLoc.Get(this, "Feature.AutoGather.RespawnTimeout"), targetItemName, collected, targetDeltaQuantity));
                    return;
                }

                // 全部锚点均已巡检且暂无点位刷新，短暂等待后清空巡检记录以重扫新刷出的采集簇。
                seenEmptyAnchors.Clear();
                visitedPointIDs.Clear();
                anchorIndex      = -1;
                anchorArrivedAt  = 0;
                respawnWaitUntil = now + RESPAWN_WAIT_INTERVAL_MS;
                statusText       = string.Format(OmniLoc.Get(this, "Feature.AutoGather.WaitingRespawn"), targetItemName, collected, targetDeltaQuantity);
                nextActionAt     = now + 500;
                return;
            }

            anchorIndex     = nextIndex;
            anchorArrivedAt = 0;
        }

        var anchor = anchorPoints[anchorIndex];
        var anchorDist = Vector2.Distance(new Vector2(player.Position.X, player.Position.Z), new Vector2(anchor.Position.X, anchor.Position.Z));
        if (anchorDist < 14f)
        {
            if (anchorArrivedAt == 0)
                anchorArrivedAt = now;

            // 抵达锚点后留出短暂加载窗口，等待附近采集点流式加载并变为可选中状态。
            if (now - anchorArrivedAt < ANCHOR_SCAN_WAIT_MS)
            {
                statusText = string.Format(OmniLoc.Get(this, "Feature.AutoGather.WaitingRespawn"), targetItemName, collected, targetDeltaQuantity);
                nextActionAt = now + 400;
                return;
            }

            MarkNearbyAnchorsSeenEmpty(player.Position);
            seenEmptyAnchors.Add(anchorIndex);
            anchorIndex     = -1;
            anchorArrivedAt = 0;
            nextActionAt    = now + 250;
            return;
        }

        anchorArrivedAt = 0;
        if (anchorDist > 12f && EnsureMountedForTravel(player, now))
            return;

        var anchorDest = anchor.HasExactY
            ? ResolveFloorPoint(anchor.Position, 12f)
            : ResolveFloorPointXZ(new Vector2(anchor.Position.X, anchor.Position.Z), player.Position.Y, 45f);
        var anchorFly = DalamudServices.Condition[ConditionFlag.Mounted] && NavexNavigation.IsFlightReady;
        if (!DriveNavigationTo(anchorDest, anchorFly, now, 600, out var anchorPlanFailed))
            return;

        if (anchorPlanFailed && navFailAttempts >= 2 && anchorPoints.Count > 1)
        {
            seenEmptyAnchors.Add(anchorIndex);
            anchorIndex     = -1;
            navFailAttempts = 0;
            nextActionAt    = now + 400;
            return;
        }

        statusText = string.Format(OmniLoc.Get(this, "Feature.AutoGather.MovingToNode"), targetItemName, collected, targetDeltaQuantity);
    }

    private bool DriveNavigationTo(Vector3 destination, bool fly, long now, long dispatchCooldownMs, out bool planFailed)
    {
        planFailed = false;
        if (NavexNavigation.IsCustomPathRunning)
            return true;

        var planInfo = NavexNavigation.GetActiveMovePlanInfo();
        switch (planInfo.State)
        {
            case NavexIPC.PlanState.Planning:
                return true;
            case NavexIPC.PlanState.Ready:
                if (NavexNavigation.ExecuteActiveMovePlan())
                {
                    nextActionAt = now + 200;
                    return true;
                }
                break;
            case NavexIPC.PlanState.Moving:
            case NavexIPC.PlanState.Paused:
                navFailAttempts = 0;
                return true;
            case NavexIPC.PlanState.UserCanceled:
                Stop();
                return false;
            case NavexIPC.PlanState.PlanFailed:
            case NavexIPC.PlanState.StuckAborted:
                NavexNavigation.StopPathfind();
                planFailed = true;
                if (++navFailAttempts >= 5)
                {
                    Stop(OmniLoc.Get(this, "Feature.AutoGather.NavUnavailable"));
                    return false;
                }
                nextActionAt = now + 700;
                return true;
        }

        if (NavexNavigation.PathfindAndMoveTo(destination, fly: fly))
        {
            mountAttempts   = 0;
            takeoffAttempts = 0;
            nextActionAt    = now + dispatchCooldownMs;
            return true;
        }

        planFailed = true;
        if (++navFailAttempts >= 5)
        {
            Stop(OmniLoc.Get(this, "Feature.AutoGather.NavUnavailable"));
            return false;
        }

        nextActionAt = now + 700;
        return true;
    }

    private unsafe bool EnsureNavexReady(long now)
    {
        var playerState = PlayerState.Instance();
        var requireFlight = playerState != null && playerState->CanFly && NavexNavigation.IsFlightSupported;
        switch (navWaiter.Poll(now, out var progress, requireFlight))
        {
            case NavexReadyState.Ready:
                return true;
            case NavexReadyState.Waiting:
                lastProgressAt = now;
                statusText = progress is >= 0f and <= 1f
                    ? string.Format(OmniLoc.Get("ItemAtlas.Queue.WaitingNavexProgress"), (int)MathF.Round(progress * 100f))
                    : OmniLoc.Get("ItemAtlas.Queue.WaitingNavex");
                return false;
            default:
                Stop(OmniLoc.Get(this, "Feature.AutoGather.NavUnavailable"));
                return false;
        }
    }

    private unsafe bool EnsureMountedForTravel(IPlayerCharacter player, long now)
    {
        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.InCombat])
            return false;

        if (AutoMount.IsMountCast(player) || condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71])
        {
            statusText = string.Format(OmniLoc.Get(this, "Feature.AutoGather.Mounting"), targetItemName);
            return true;
        }

        if (!condition[ConditionFlag.Mounted])
        {
            takeoffAttempts = 0;
            if (!autoMount.IsEnabled)
                return false;

            if (autoMount.IsAvailable && autoMount.RequestMount())
            {
                mountAttempts = 0;
                nextActionAt  = now + 900;
                statusText    = string.Format(OmniLoc.Get(this, "Feature.AutoGather.Mounting"), targetItemName);
                return true;
            }

            if (autoMount.IsAvailable && mountAttempts < 2)
            {
                mountAttempts++;
                nextActionAt = now + 400;
                statusText   = string.Format(OmniLoc.Get(this, "Feature.AutoGather.Mounting"), targetItemName);
                return true;
            }

            return false;
        }

        mountAttempts = 0;

        var playerState = PlayerState.Instance();
        if (playerState != null && playerState->CanFly && !condition[ConditionFlag.InFlight])
        {
            if (takeoffAttempts >= 3)
                return false;

            takeoffAttempts++;
            autoMount.JumpForNavigation();
            nextActionAt = now + 450;
            return true;
        }

        takeoffAttempts = 0;
        return false;
    }

    private static Vector3 ResolveFloorPoint(Vector3 pos, float halfExtentXZ) =>
        NavexNavigation.QueryPointOnFloor(pos, false, halfExtentXZ) ??
        NavexNavigation.QueryNearestPointOnMesh(pos, MathF.Max(halfExtentXZ, 80f), 2048f) ??
        pos;

    // 仅持有平面 XZ（小地图标记或无精确 Y 锚点）时，优先经 Navex 可达性分层解析，避免多层地形误吸附到不可达山顶。
    private static Vector3 ResolveFloorPointXZ(Vector2 worldXZ, float fallbackY, float halfExtentXZ)
    {
        if (NavexIPC.QueryResolveWorldXZ(worldXZ) is { } resolved &&
            NavexIPC.QueryGroundContains(resolved, 3f) &&
            Vector2.DistanceSquared(new Vector2(resolved.X, resolved.Z), worldXZ) <= halfExtentXZ * halfExtentXZ)
            return resolved;

        return ResolveFloorPoint(new Vector3(worldXZ.X, fallbackY, worldXZ.Y), halfExtentXZ);
    }

    private static bool HasStatus(IPlayerCharacter player, uint statusID) =>
        player.StatusList.HasStatus(statusID);

    private void RecordVisitedNode(uint pointBaseID, ulong objectID, long now)
    {
        if (objectID != 0)
            cooldownObjects[objectID] = now + 10_000;

        if (targetActiveHourMask != 0)
        {
            var windowKey = GetActiveWindowKey(targetActiveHourMask, GetCurrentEorzeaTimeSeconds());
            if (windowKey >= 0)
                depletedWindowKey = windowKey;
            return;
        }

        if (pointBaseID == 0 || uniquePointCount <= 2)
            return;

        seenEmptyAnchors.Clear();
        var maxVisited = uniquePointCount <= 4 ? 1 : 3;
        visitedPointIDs.Remove(pointBaseID);
        visitedPointIDs.Add(pointBaseID);
        while (visitedPointIDs.Count > maxVisited)
            visitedPointIDs.RemoveAt(0);
    }

    private void PruneExpiredCooldowns(long now)
    {
        if (cooldownObjects.Count == 0)
            return;

        List<ulong>? expired = null;
        foreach (var (id, until) in cooldownObjects)
        {
            if (now >= until)
                (expired ??= []).Add(id);
        }

        if (expired is not null)
        {
            foreach (var id in expired)
                cooldownObjects.Remove(id);
        }
    }

    private void MarkNearbyAnchorsSeenEmpty(Vector3 playerPos)
    {
        var player2 = new Vector2(playerPos.X, playerPos.Z);
        for (var i = 0; i < anchorPoints.Count; i++)
        {
            var pos = anchorPoints[i].Position;
            if (Vector2.Distance(player2, new Vector2(pos.X, pos.Z)) < NODE_VISIBILITY_DISTANCE)
                seenEmptyAnchors.Add(i);
        }
    }

    private static int GetNextDistinctWindowSeconds(uint hourMask, long eorzeaTimeSeconds, long currentWindowKey, out int nextStartHour)
    {
        nextStartHour = 0;
        if (hourMask == 0 || eorzeaTimeSeconds < 0)
            return -1;

        var secInDay = eorzeaTimeSeconds % 86400;
        if (secInDay < 0)
            secInDay += 86400;
        var baseTotalHour = eorzeaTimeSeconds / 3600;
        for (var offset = 1; offset <= 24; offset++)
        {
            var futureSec = (baseTotalHour + offset) * 3600;
            var key = GetActiveWindowKey(hourMask, futureSec);
            if (key >= 0 && key != currentWindowKey)
            {
                nextStartHour = (int)(((baseTotalHour + offset) % 24 + 24) % 24);
                var etSecondsWait = offset * 3600.0 - (secInDay % 3600);
                return Math.Max(1, (int)Math.Ceiling(etSecondsWait * (REAL_SECONDS_PER_EORZEA_HOUR / 3600.0)));
            }
        }

        return -1;
    }

    private static unsafe bool TryGetMiniMapGatheringMarker(out Vector2 worldXZ)
    {
        worldXZ = Vector2.Zero;
        var agentMap = AgentMap.Instance();
        if (agentMap == null)
            return false;

        foreach (var marker in agentMap->MiniMapGatheringMarkers)
        {
            if (marker.MapMarker.X != 0 && marker.MapMarker.Y != 0)
            {
                worldXZ = new Vector2(marker.MapMarker.X / 16f, marker.MapMarker.Y / 16f);
                return true;
            }
        }

        return false;
    }

    private unsafe IGameObject? FindNearestMatchingNode
    (
        IGameObject      player,
        uint             classJobID,
        uint             itemID,
        long             now,
        out IGameObject? respawningNode
    )
    {
        respawningNode = null;
        IGameObject? best = null;
        var bestDistSq = float.MaxValue;
        IGameObject? bestVisited = null;
        var bestVisitedDistSq = float.MaxValue;
        var bestRespawningDistSq = float.MaxValue;
        var expectedJobGroup = classJobID == 16 ? 0u : 1u;

        foreach (var candidate in DalamudServices.ObjectTable)
        {
            if (candidate.ObjectKind != ObjectKind.GatheringPoint || !candidate.IsValid())
                continue;

            if (cooldownObjects.TryGetValue(candidate.GameObjectID, out var until) && now < until)
                continue;

            var native = (NativeGatheringPoint*)candidate.Address;
            var handler = native->Impl == null ? null : native->Impl->EventHandler;
            if (handler == null || !LuminaGetter.TryGetRow<GatheringPointBase>(handler->BaseRowId, out var row))
                continue;

            if (row.GatheringType.RowId / 2 != expectedJobGroup)
                continue;

            var matched = false;
            foreach (var itemRef in row.Item)
            {
                if (itemRef.RowId != 0 &&
                    LuminaGetter.TryGetRow<GatheringItem>(itemRef.RowId, out var gItem) &&
                    gItem.Item.RowId == itemID)
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
                continue;

            var distSq = Vector3.DistanceSquared(player.Position, candidate.Position);
            if (!candidate.IsTargetable)
            {
                if (distSq < bestRespawningDistSq)
                {
                    bestRespawningDistSq = distSq;
                    respawningNode = candidate;
                }
                continue;
            }

            if (visitedPointIDs.Contains(candidate.DataID))
            {
                if (distSq < bestVisitedDistSq)
                {
                    bestVisitedDistSq = distSq;
                    bestVisited = candidate;
                }
                continue;
            }

            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best       = candidate;
            }
        }

        return best ?? bestVisited;
    }

    private unsafe void CloseGatheringAddonIfOwned()
    {
        if (activeNodeObjectID == 0)
            return;

        var framework = EventFramework.Instance();
        if (framework != null &&
            (framework->EventState1.ObjectId == activeNodeObjectID || framework->EventState2.ObjectId == activeNodeObjectID))
        {
            var addon = DalamudServices.GameGUI.GetAddonByName<AddonGathering>("Gathering");
            if (addon != null && addon->IsVisible)
                addon->Close(true);
        }
    }
}
