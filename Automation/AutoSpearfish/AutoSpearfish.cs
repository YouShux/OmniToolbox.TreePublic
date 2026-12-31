using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.UI;
using OmniToolbox.UI.Controls;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.Dalamud;
using TreeTools.Interop;
using Action = System.Action;

namespace OmniToolbox.TreePublic;

/// <summary>
///     自研独立自动刺鱼模块：支持小游戏内自动识别鱼影位置并自适应出叉，以及结合 Navex 水下寻路前往目标渔场刷取指定刺鱼。
///     原生窗口结构依据 FFXIVClientStructs <see cref="AddonSpearFishing" /> 与 FishingHarpoon.uld 节点 ID（轨道 43，鱼道自下而上 61/60/59）。
/// </summary>
[ModuleApiVersion(1)]
public sealed class AutoSpearfish : OmniModuleBase, IModuleAutomation
{
    private const uint LANE_AREA_NODE_ID       = 43;
    private const uint ACTION_GIG              = 7632;
    private const uint ACTION_NATURES_BOUNTY   = 7909;
    private const uint ACTION_TRUTH_OCEANS     = 7911;
    private const uint ACTION_THALIAKS_FAVOR   = 26804;
    private const uint ACTION_BAITED_BREATH    = 26871;
    private const uint ACTION_ELECTRIC_CURRENT = 26872;
    private const uint STATUS_NATURES_BOUNTY   = 1171;
    private const uint STATUS_TRUTH_OCEANS     = 1173;
    private const long GIG_COOLDOWN_MS         = 360;
    private const long SKILL_COOLDOWN_MS       = 450;
    private const long TRAVEL_SETTLE_MS        = 1_200;
    private const long NODE_STALL_TIMEOUT_MS   = 45_000;

    private static readonly uint[] FishSpriteNodeIds = [61, 60, 59];

    public sealed class Settings
    {
        public bool CatchSmall       { get; set; } = true;
        public bool CatchAverage     { get; set; } = true;
        public bool CatchLarge      { get; set; } = true;
        public int  DefaultQuantity { get; set; } = 10;
    }

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Automation,
        Author   = "YouShu"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]                                = "AutoSpearfishTitle",
            ["Description"]                          = "AutoSpearfishDescription",
            ["Feature.AutoSpearfish.SizeLabel"]      = "Feature.AutoSpearfish.SizeLabel",
            ["Feature.AutoSpearfish.SizeSmall"]      = "Feature.AutoSpearfish.SizeSmall",
            ["Feature.AutoSpearfish.SizeAverage"]    = "Feature.AutoSpearfish.SizeAverage",
            ["Feature.AutoSpearfish.SizeLarge"]      = "Feature.AutoSpearfish.SizeLarge",
            ["Feature.AutoSpearfish.StatusFarming"]  = "Feature.AutoSpearfish.StatusFarming",
            ["Feature.AutoSpearfish.StatusMinigame"] = "Feature.AutoSpearfish.StatusMinigame",
            ["Feature.AutoSpearfish.Completed"]      = "Feature.AutoSpearfish.Completed",
            ["Feature.AutoSpearfish.JobMissing"]     = "Feature.AutoSpearfish.JobMissing",
            ["Feature.AutoSpearfish.NoLocation"]     = "Feature.AutoSpearfish.NoLocation",
            ["Feature.AutoSpearfish.TeleportFailed"] = "Feature.AutoSpearfish.TeleportFailed",
            ["Feature.AutoSpearfish.NavUnavailable"] = "Feature.AutoSpearfish.NavUnavailable",
            ["Feature.AutoSpearfish.Disabled"]       = "Feature.AutoSpearfish.Disabled",
            ["Feature.AutoSpearfish.LevelRequired"]  = "Feature.AutoSpearfish.LevelRequired",
            ["Feature.AutoSpearfish.MountRequired"]  = "Feature.AutoSpearfish.MountRequired"
        });

    private readonly Settings                  config;
    private readonly Action                    saveConfig;
    private readonly Func<uint, Vector3, bool> tryTeleportToNearest;
    private readonly Func<uint, bool>          tryTeleportToTerritory;
    private readonly Func<bool>                isTeleportBusy;
    private readonly Action                    cancelTeleport;
    private readonly AutoMount                 autoMount;
    private readonly List<Vector3>             anchorPoints = [];
    private readonly float[]                   lastHitX     = new float[3];
    private readonly bool[]                    hasLastHitX  = new bool[3];

    private bool   isRunning;
    private bool   waitingForFinish;
    private ulong  activeNodeObjectID;
    private uint   targetItemID;
    private string targetItemName = string.Empty;
    private uint   targetTerritoryID;
    private int    baselineCount;
    private int    targetDeltaQuantity;
    private int    anchorIndex;
    private long   nextGigAt;
    private long   nextSkillAt;
    private long             nextActionAt;
    private long             zoneEnteredAt;
    private long             lastProgressAt;
    private long             teleportWaitStartedAt;
    private int              teleportAttempts;
    private int              mountAttempts;
    private int              takeoffAttempts;
    private int              navFailAttempts;
    private bool             teleportDispatched;
    private NavexReadyWaiter navWaiter;
    private string statusText = string.Empty;

    public AutoSpearfish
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
        this.saveConfig             = saveConfig;
        this.tryTeleportToNearest   = tryTeleportToNearest;
        this.tryTeleportToTerritory = tryTeleportToTerritory;
        this.isTeleportBusy         = isTeleportBusy;
        this.cancelTeleport         = cancelTeleport;
        this.autoMount              = autoMount;
    }

    public bool IsRunning => isRunning;

    public string StatusText => statusText;

    public int CollectedCount => targetItemID == 0 ? 0 : Math.Max(0, GameUIHelper.GetOwnedItemCount(targetItemID) - baselineCount);

    public IReadOnlyList<string> AutomationActions => ["start", "stop"];

    public bool IsAutomationBusy => isRunning;

    public string AutomationState => isRunning ? statusText : string.Empty;

    public override bool HasSettings => true;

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
            return TryStartByItemID(parsedID, Math.Clamp(config.DefaultQuantity, 1, 999), out error);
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
            error = OmniLoc.Get(this, "Feature.AutoSpearfish.MountRequired");
            return false;
        }

        if (!TryResolveSpearfishTarget(itemID, out var itemName, out var territoryID, out var anchors, out var requiredLevel))
        {
            error = OmniLoc.Get(this, "Feature.AutoSpearfish.NoLocation");
            return false;
        }

        var playerState = PlayerState.Instance();
        if (playerState != null && requiredLevel > 0 &&
            LuminaGetter.TryGetRow<ClassJob>(18, out var job) &&
            job.ExpArrayIndex >= 0 && job.ExpArrayIndex < playerState->ClassJobLevels.Length &&
            playerState->ClassJobLevels[job.ExpArrayIndex] < requiredLevel)
        {
            error = string.Format(OmniLoc.Get(this, "Feature.AutoSpearfish.LevelRequired"), job.Name.ToString(), requiredLevel);
            return false;
        }

        StartTarget(
            itemID,
            itemName,
            territoryID,
            anchors.Count > 0 ? anchors[0] : Vector3.Zero,
            anchors.Count > 0,
            quantity,
            anchors);
        return true;
    }

    public void StartTarget
    (
        uint                    itemID,
        string                  itemName,
        uint                    territoryID,
        Vector3                 worldPos,
        bool                    hasWorldPos,
        int                     quantity,
        IReadOnlyList<Vector3>? extraAnchors = null
    )
    {
        Stop();
        if (itemID == 0 || quantity <= 0)
            return;

        anchorPoints.Clear();
        if (extraAnchors is { Count: > 0 })
        {
            anchorPoints.AddRange(extraAnchors);
        }
        else
        {
            CollectNotebookAnchors(territoryID, anchorPoints);
            if (anchorPoints.Count == 0 && hasWorldPos)
                anchorPoints.Add(worldPos);
        }

        targetItemID        = itemID;
        targetItemName      = string.IsNullOrEmpty(itemName) ? $"#{itemID}" : itemName;
        targetTerritoryID   = territoryID;
        baselineCount       = GameUIHelper.GetOwnedItemCount(itemID);
        targetDeltaQuantity = Math.Clamp(quantity, 1, 999);
        anchorIndex         = 0;
        teleportDispatched  = false;
        waitingForFinish    = false;
        activeNodeObjectID  = 0;
        nextSkillAt         = 0;
        nextActionAt          = 0;
        zoneEnteredAt         = Environment.TickCount64;
        lastProgressAt        = Environment.TickCount64;
        teleportWaitStartedAt = 0;
        teleportAttempts      = 0;
        mountAttempts         = 0;
        takeoffAttempts       = 0;
        navFailAttempts       = 0;
        navWaiter.Reset();
        isRunning             = true;
        statusText          = string.Format(OmniLoc.Get(this, "Feature.AutoSpearfish.StatusFarming"), targetItemName, 0, targetDeltaQuantity);
    }

    public void Stop(string? reason = null)
    {
        if (isRunning)
        {
            NavexNavigation.StopPathfind();
            if (teleportDispatched && isTeleportBusy())
                cancelTeleport();
        }

        isRunning             = false;
        waitingForFinish      = false;
        activeNodeObjectID    = 0;
        nextSkillAt           = 0;
        teleportDispatched    = false;
        teleportWaitStartedAt = 0;
        teleportAttempts      = 0;
        mountAttempts         = 0;
        takeoffAttempts       = 0;
        navFailAttempts       = 0;
        navWaiter.Reset();
        ResetHitTracking();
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
        Stop(OmniLoc.Get(this, "Feature.AutoSpearfish.Disabled"));
    }

    protected override bool OnInterruptAutomation()
    {
        if (!isRunning)
            return false;

        Stop();
        return true;
    }

    public override bool DrawSettings()
    {
        var changed = false;
        var sizeLabel = OmniLoc.Get(this, "Feature.AutoSpearfish.SizeLabel");
        var smallLabel = OmniLoc.Get(this, "Feature.AutoSpearfish.SizeSmall");
        var averageLabel = OmniLoc.Get(this, "Feature.AutoSpearfish.SizeAverage");
        var largeLabel = OmniLoc.Get(this, "Feature.AutoSpearfish.SizeLarge");
        var groupGap = OmniTheme.Scale(12f);

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(sizeLabel);
        ImGui.SameLine(0f, groupGap);

        var small = config.CatchSmall;
        if (OmniControls.Checkbox(smallLabel, ref small))
        {
            config.CatchSmall = small;
            changed           = true;
        }

        ImGui.SameLine(0f, groupGap);

        var average = config.CatchAverage;
        if (OmniControls.Checkbox(averageLabel, ref average))
        {
            config.CatchAverage = average;
            changed             = true;
        }

        ImGui.SameLine(0f, groupGap);

        var large = config.CatchLarge;
        if (OmniControls.Checkbox(largeLabel, ref large))
        {
            config.CatchLarge = large;
            changed           = true;
        }

        if (isRunning && !string.IsNullOrEmpty(statusText))
        {
            ImGui.Spacing();
            ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.72f }, statusText);
        }

        if (changed)
            saveConfig();
        return changed;
    }

    public void TickExternal()
    {
        if (isRunning && !IsEnabled)
            TickAll();
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (IsEnabled || isRunning)
            TickAll();
    }

    private long nextSpearfishAddonCheckTick;
    private bool spearfishWindowOpen;

    private unsafe void TickAll()
    {
        if (!DalamudServices.ClientState.IsLoggedIn || DalamudServices.ObjectTable.LocalPlayer is not { } player)
            return;

        if (!isRunning && !spearfishWindowOpen)
        {
            var nowTick = Environment.TickCount64;
            if (nowTick < nextSpearfishAddonCheckTick)
                return;
            nextSpearfishAddonCheckTick = nowTick + 100;
        }

        // 优先处理刺鱼小游戏窗口（手动辅助与队列模式均自动出叉）
        if (TryDriveMinigame(player))
        {
            spearfishWindowOpen = true;
            return;
        }

        spearfishWindowOpen = false;
        if (isRunning)
            TickFarmTravel(player);
    }

    private void ResetHitTracking()
    {
        hasLastHitX[0] = false;
        hasLastHitX[1] = false;
        hasLastHitX[2] = false;
    }

    // 按 FishingHarpoon.uld 组件 1045 三档缩放（0.5 / 0.75 / 1.0）围绕基准半宽分配容差。
    private static float GetBaseHalfWidth(SpearfishSize size) => size switch
    {
        SpearfishSize.Small   => 18f,
        SpearfishSize.Average => 24f,
        SpearfishSize.Large   => 28f,
        _                     => 24f
    };

    private unsafe bool TryDriveMinigame(IPlayerCharacter player)
    {
        var addon = DalamudServices.GameGUI.GetAddonByName<AddonSpearFishing>("SpearFishing");
        if (addon == null || !addon->IsVisible)
        {
            ResetHitTracking();
            return false;
        }

        ref var unitBase = ref addon->AtkUnitBase;
        if (unitBase.RootNode == null)
        {
            ResetHitTracking();
            return true;
        }

        var linesNode = unitBase.GetNodeById(LANE_AREA_NODE_ID);
        if (linesNode == null || linesNode->Width <= 1)
        {
            ResetHitTracking();
            return true;
        }

        var trackWidth = (float)linesNode->Width;
        var centerX = trackWidth * 0.5f;
        var now = Environment.TickCount64;

        // 达到目标数量后不再继续出叉，等待当前出叉动作结束后安全关闭刺鱼窗口。
        if (isRunning && (waitingForFinish || CollectedCount >= targetDeltaQuantity))
        {
            waitingForFinish = true;
            if (now >= nextGigAt && !DalamudServices.Condition[ConditionFlag.ExecutingGatheringAction] && now >= nextActionAt)
            {
                addon->Close(true);
                nextActionAt = now + 400;
            }
            return true;
        }

        var actionMgr = ActionManager.Instance();
        if (actionMgr == null)
            return true;

        var warinessRatio = 0f;
        if (addon->GaugeBar != null && addon->GaugeBar->MaxValue > 0 && addon->GaugeBar->Values.Length > 0)
            warinessRatio = Math.Clamp((float)addon->GaugeBar->Values[0].ValueInt / addon->GaugeBar->MaxValue, 0f, 1f);

        var visibleFishCount = 0;
        var hasDesiredVisible = false;
        for (var i = 0; i < 3; i++)
        {
            if (!addon->Fish[i].Available)
                continue;

            var node = unitBase.GetNodeById(FishSpriteNodeIds[i]);
            if (node == null || !node->IsVisible() || node->Width == 0)
                continue;

            var x = node->X + node->Width * node->ScaleX * 0.5f;
            if (x <= 0f || x >= trackWidth)
                continue;

            visibleFishCount++;
            if (ShouldCatchSize(addon->Fish[i].Size))
                hasDesiredVisible = true;
        }

        if (now >= nextSkillAt)
        {
            // 1. 沙利亚克的恩宠（3 档捕鱼人之计 -> +150 GP）
            if (player.MaxGp - player.CurrentGp >= 150 &&
                actionMgr->GetActionStatus(ActionType.Action, ACTION_THALIAKS_FAVOR) == 0)
            {
                actionMgr->UseAction(ActionType.Action, ACTION_THALIAKS_FAVOR);
                nextSkillAt = now + SKILL_COOLDOWN_MS;
                return true;
            }

            // 2. 电水流（0 GP，连刺 10 次后每个渔场限一次，捕获当前视野内全部鱼影）
            if (((visibleFishCount >= 2 && hasDesiredVisible) || (hasDesiredVisible && warinessRatio >= 0.75f)) &&
                actionMgr->GetActionStatus(ActionType.Action, ACTION_ELECTRIC_CURRENT) == 0)
            {
                actionMgr->UseAction(ActionType.Action, ACTION_ELECTRIC_CURRENT);
                nextSkillAt = now + SKILL_COOLDOWN_MS;
                nextGigAt   = now + GIG_COOLDOWN_MS;
                return true;
            }

            // 3. 闭气（300 GP，警戒度高且尚未闪烁前降低警戒）
            if (warinessRatio >= 0.65f &&
                actionMgr->GetActionStatus(ActionType.Action, ACTION_BAITED_BREATH) == 0)
            {
                actionMgr->UseAction(ActionType.Action, ACTION_BAITED_BREATH);
                nextSkillAt = now + SKILL_COOLDOWN_MS;
                return true;
            }

            // 4. 嘉惠（100 GP，仅在勾选大尺寸时开启，并尽量为闭气预留 300 GP）
            var preserveGpForBreath = player.Level >= 75 && (config.CatchSmall || config.CatchAverage);
            if (config.CatchLarge &&
                !HasStatus(player, STATUS_NATURES_BOUNTY) &&
                (!preserveGpForBreath || player.CurrentGp >= 400) &&
                actionMgr->GetActionStatus(ActionType.Action, ACTION_NATURES_BOUNTY) == 0)
            {
                actionMgr->UseAction(ActionType.Action, ACTION_NATURES_BOUNTY);
                nextSkillAt = now + SKILL_COOLDOWN_MS;
                return true;
            }
        }

        var canGig = now >= nextGigAt;
        var fired = false;

        for (var slot = 0; slot < 3; slot++)
        {
            var fish = addon->Fish[slot];
            if (!fish.Available)
            {
                hasLastHitX[slot] = false;
                continue;
            }

            var fishNode = unitBase.GetNodeById(FishSpriteNodeIds[slot]);
            if (fishNode == null || !fishNode->IsVisible() || fishNode->Width == 0)
            {
                hasLastHitX[slot] = false;
                continue;
            }

            var hitX = fishNode->X + fishNode->Width * fishNode->ScaleX * (fish.InverseDirection ? 0.52f : 0.42f);
            var hasPrev = hasLastHitX[slot];
            var prevX = lastHitX[slot];
            lastHitX[slot] = hitX;
            hasLastHitX[slot] = true;

            if (!canGig || fired || !ShouldCatchSize(fish.Size))
                continue;

            var step = hasPrev ? MathF.Abs(hitX - prevX) : 0f;
            var isContinuous = hasPrev && step <= trackWidth * 0.25f;
            var halfWidth = MathF.Max(GetBaseHalfWidth(fish.Size), isContinuous ? step * 0.6f : 0f);
            var withinBand = MathF.Abs(hitX - centerX) <= halfWidth;
            var crossedCenter = isContinuous && (prevX - centerX) * (hitX - centerX) <= 0f;
            if (!withinBand && !crossedCenter)
                continue;

            actionMgr->UseAction(ActionType.Action, ACTION_GIG);
            nextGigAt = now + GIG_COOLDOWN_MS;
            fired = true;
            if (isRunning)
                statusText = string.Format(OmniLoc.Get(this, "Feature.AutoSpearfish.StatusMinigame"), targetItemName, CollectedCount, targetDeltaQuantity);
        }

        return true;
    }

    private unsafe void TickFarmTravel(IPlayerCharacter player)
    {
        var now = Environment.TickCount64;
        var collected = CollectedCount;
        if (waitingForFinish || collected >= targetDeltaQuantity)
        {
            waitingForFinish = true;
            NavexNavigation.StopPathfind();
            if (DalamudServices.Condition[ConditionFlag.Gathering] ||
                DalamudServices.Condition[ConditionFlag.ExecutingGatheringAction] ||
                DalamudServices.Condition[ConditionFlag.OccupiedInEvent])
                return;

            isRunning          = false;
            waitingForFinish   = false;
            activeNodeObjectID = 0;
            statusText         = string.Format(OmniLoc.Get(this, "Feature.AutoSpearfish.Completed"), targetItemName, collected);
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

        // 1. 切换捕鱼人套装
        if (player.ClassJob.RowId != 18)
        {
            if (DalamudServices.Condition[ConditionFlag.InCombat])
                return;

            if (!LocalPlayerState.TryFindClassJobGearset(18, out var gearset) ||
                !LocalPlayerState.SwitchGearset(gearset))
            {
                Stop(OmniLoc.Get(this, "Feature.AutoSpearfish.JobMissing"));
                return;
            }

            nextActionAt = now + 900;
            return;
        }

        // 2. 传送至目标刺鱼地图
        if (targetTerritoryID <= 1)
        {
            Stop(OmniLoc.Get(this, "Feature.AutoSpearfish.NoLocation"));
            return;
        }

        if (DalamudServices.ClientState.TerritoryType != targetTerritoryID)
        {
            if (isTeleportBusy())
                return;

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
                ? tryTeleportToNearest(targetTerritoryID, anchorPoints[0])
                : tryTeleportToTerritory(targetTerritoryID);
            if (!ok)
            {
                teleportAttempts++;
                if (teleportAttempts < 3)
                {
                    nextActionAt = now + 900;
                    return;
                }

                Stop(string.Format(OmniLoc.Get(this, "Feature.AutoSpearfish.TeleportFailed"), targetItemName));
                return;
            }

            teleportWaitStartedAt = 0;
            teleportAttempts      = 0;
            teleportDispatched    = true;
            nextActionAt          = now + 1_000;
            return;
        }

        teleportWaitStartedAt = 0;
        teleportAttempts      = 0;

        if (isTeleportBusy() || now - zoneEnteredAt < TRAVEL_SETTLE_MS)
            return;

        // 3. 自动开启海洋之相
        if (!HasStatus(player, STATUS_TRUTH_OCEANS))
        {
            ActionManager.Instance()->UseAction(ActionType.Action, ACTION_TRUTH_OCEANS);
            nextActionAt = now + 700;
            return;
        }

        // 4. 查找视野内最近的可交互水下鱼影（GatheringPoint）
        IGameObject? nearestNode = null;
        var bestDistSq = float.MaxValue;
        foreach (var candidate in DalamudServices.ObjectTable)
        {
            if (candidate.ObjectKind != ObjectKind.GatheringPoint || !candidate.IsValid() || !candidate.IsTargetable)
                continue;

            var distSq = Vector3.DistanceSquared(player.Position, candidate.Position);
            if (distSq < bestDistSq)
            {
                bestDistSq  = distSq;
                nearestNode = candidate;
            }
        }

        if (nearestNode is not null)
        {
            if (bestDistSq <= 3.8f * 3.8f)
            {
                NavexNavigation.StopPathfind();
                if (DalamudServices.Condition[ConditionFlag.Mounted] && !DalamudServices.Condition[ConditionFlag.Diving])
                {
                    AutoMount.DismountNow(autoMount, forceNativeWhileFlying: true);
                    nextActionAt = now + 650;
                    return;
                }

                if (activeNodeObjectID != nearestNode.GameObjectID)
                {
                    activeNodeObjectID = nearestNode.GameObjectID;
                    lastProgressAt     = now;
                }
                else if (now - lastProgressAt > NODE_STALL_TIMEOUT_MS)
                {
                    Stop(OmniLoc.Get(this, "Feature.AutoSpearfish.NoLocation"));
                    return;
                }

                if (TargetManager.Target?.GameObjectID != nearestNode.GameObjectID)
                    TargetManager.Target = nearestNode;

                TargetManager.Instance().InteractWithObject(nearestNode, checkLoS: false);
                nextActionAt = now + 900;
                statusText   = string.Format(OmniLoc.Get(this, "Feature.AutoSpearfish.StatusFarming"), targetItemName, collected, targetDeltaQuantity);
                return;
            }

            if (!EnsureNavexReady(now))
                return;

            if (bestDistSq > 12f * 12f && EnsureMountedIfAboveWater(player, now))
                return;

            if (!DriveNavigationTo(nearestNode.Position, now, 500, out _))
                return;

            statusText = string.Format(OmniLoc.Get(this, "Feature.AutoSpearfish.StatusFarming"), targetItemName, collected, targetDeltaQuantity);
            return;
        }

        // 5. 视野内暂无鱼影：按 SpearfishingNotebook 锚点水下轮巡
        if (anchorPoints.Count == 0)
        {
            Stop(OmniLoc.Get(this, "Feature.AutoSpearfish.NoLocation"));
            return;
        }

        if (!EnsureNavexReady(now))
            return;

        var anchor = anchorPoints[anchorIndex % anchorPoints.Count];
        var dist2D = Vector2.Distance(new Vector2(player.Position.X, player.Position.Z), new Vector2(anchor.X, anchor.Z));
        if (dist2D < 15f)
        {
            if (anchorPoints.Count > 1)
            {
                anchorIndex  = (anchorIndex + 1) % anchorPoints.Count;
                nextActionAt = now + 500;
                return;
            }
            if (now - lastProgressAt > 90_000)
            {
                Stop(OmniLoc.Get(this, "Feature.AutoSpearfish.NoLocation"));
                return;
            }
        }

        if (EnsureMountedIfAboveWater(player, now))
            return;

        if (!DriveNavigationTo(anchor, now, 600, out var anchorPlanFailed))
            return;

        if (anchorPlanFailed && navFailAttempts >= 2 && anchorPoints.Count > 1)
        {
            anchorIndex     = (anchorIndex + 1) % anchorPoints.Count;
            navFailAttempts = 0;
            nextActionAt    = now + 400;
            return;
        }

        statusText = string.Format(OmniLoc.Get(this, "Feature.AutoSpearfish.StatusFarming"), targetItemName, collected, targetDeltaQuantity);
    }

    private bool DriveNavigationTo(Vector3 destination, long now, long dispatchCooldownMs, out bool planFailed)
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
                    Stop(OmniLoc.Get(this, "Feature.AutoSpearfish.NavUnavailable"));
                    return false;
                }
                nextActionAt = now + 700;
                return true;
        }

        if (NavexNavigation.PathfindAndMoveTo(destination, fly: true))
        {
            mountAttempts   = 0;
            takeoffAttempts = 0;
            nextActionAt    = now + dispatchCooldownMs;
            return true;
        }

        planFailed = true;
        if (++navFailAttempts >= 5)
        {
            Stop(OmniLoc.Get(this, "Feature.AutoSpearfish.NavUnavailable"));
            return false;
        }

        nextActionAt = now + 700;
        return true;
    }

    private bool EnsureNavexReady(long now)
    {
        switch (navWaiter.Poll(now, out var progress, requireFlight: true))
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
                Stop(OmniLoc.Get(this, "Feature.AutoSpearfish.NavUnavailable"));
                return false;
        }
    }

    private unsafe bool EnsureMountedIfAboveWater(IPlayerCharacter player, long now)
    {
        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.Diving] || condition[ConditionFlag.InCombat])
            return false;

        if (AutoMount.IsMountCast(player) || condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71])
            return true;

        if (!condition[ConditionFlag.Mounted])
        {
            takeoffAttempts = 0;
            if (!autoMount.IsEnabled)
                return false;

            if (autoMount.IsAvailable && autoMount.RequestMount())
            {
                mountAttempts = 0;
                nextActionAt  = now + 900;
                return true;
            }

            if (autoMount.IsAvailable && mountAttempts < 2)
            {
                mountAttempts++;
                nextActionAt = now + 400;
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

    private bool ShouldCatchSize(SpearfishSize size) => size switch
    {
        SpearfishSize.Small   => config.CatchSmall,
        SpearfishSize.Average => config.CatchAverage,
        SpearfishSize.Large   => config.CatchLarge,
        _                     => false
    };

    private static bool HasStatus(IPlayerCharacter player, uint statusID) =>
        player.StatusList.HasStatus(statusID);

    private static bool TryResolveSpearfishTarget
    (
        uint              itemID,
        out string        itemName,
        out uint          territoryID,
        out List<Vector3> anchors,
        out byte          requiredLevel
    )
    {
        itemName      = LuminaGetter.TryGetRow<Item>(itemID, out var itemRow) ? itemRow.Name.ToString() : $"#{itemID}";
        territoryID   = 0;
        anchors       = [];
        requiredLevel = 0;

        foreach (var row in LuminaGetter.Get<SpearfishingItem>())
        {
            if (row.Item.RowId != itemID)
                continue;

            territoryID   = row.TerritoryType.RowId;
            requiredLevel = row.GatheringItemLevel.ValueNullable is { } lvl ? (byte)lvl.GatheringItemLevel : (byte)0;
            break;
        }

        if (territoryID == 0)
            return false;

        CollectNotebookAnchors(territoryID, anchors);
        return true;
    }

    private static void CollectNotebookAnchors(uint territoryID, List<Vector3> target)
    {
        if (territoryID == 0)
            return;

        foreach (var notebook in LuminaGetter.Get<SpearfishingNotebook>())
        {
            if (notebook.RowId == 0 || notebook.TerritoryType.RowId != territoryID)
                continue;

            if (notebook.TerritoryType.ValueNullable is not { } territory ||
                territory.Map.ValueNullable is not { } mapRow)
                continue;

            var mapPos = PositionHelper.TextureToMap(notebook.X, notebook.Y, mapRow.SizeFactor);
            var world2D = PositionHelper.MapToWorld(mapPos, mapRow);
            var pos = new Vector3(world2D.X, -30f, world2D.Y);
            if (!target.Any(existing => Vector2.DistanceSquared(new Vector2(existing.X, existing.Z), new Vector2(pos.X, pos.Z)) < 100f))
                target.Add(pos);
        }
    }
}
