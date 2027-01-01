using System.Threading;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Sound;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using InteropGenerator.Runtime;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Info.Game.Packets.Upstream;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Lumina;
using OmenTools.Interop.Game.Models;
using OmenTools.OmenService;
using OmniToolbox.Collections;
using OmniToolbox.Common.Fishing;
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
using GameControl = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;

namespace OmniToolbox.TreePublic;

/// <summary>
///     内置自动钓鱼模块：基于原生 <see cref="FishingEventHandler" /> 与实时最优求解器实现自动选饵、精确力度提钩、
///     专一/双三提/拍击/撒饵/强心剂循环、脱钩恢复与本地成功钓位缓存。
/// </summary>
[ModuleApiVersion(1)]
public sealed unsafe partial class AutoFish : OmniModuleBase, IModuleAutomation
{
    private const uint CLASS_JOB_FSH             = 18;
    private const uint CORDIAL_RECAST_GROUP      = 68;
    private const long TRAVEL_SETTLE_MS          = 1_200;
    private const long ACTION_COOLDOWN_MS        = 350;
    private const long BITE_HOOK_DEBOUNCE_MS     = 450;
    private const long BAIT_CHANGE_SETTLE_MS     = 450;
    private const long CAST_CONFIRM_TIMEOUT_MS   = 1_350;
    private const long FISHING_STALL_TIMEOUT_MS  = 75_000;
    private const long NAV_MOVE_STALL_TIMEOUT_MS = 4_000;
    private const long BITE_TUG_GRACE_MS         = 200;
    private const long TELEPORT_WAIT_TIMEOUT_MS  = 25_000;
    private const long WINDOW_EVAL_INTERVAL_MS   = 1_000;
    private const int  MAX_TELEPORT_ATTEMPTS     = 3;
    private const int  MIN_EMPTY_BAG_SLOTS       = 2;

    private static readonly Dictionary<uint, (uint BookItemID, string BookName)> FishFolkloreCache = [];
    private static bool fishFolkloreCacheBuilt;

    private static ReadOnlySpan<byte> GuaranteedBiteSoundPath => "sound/battle/etc/SE_Bt_Etc_Fsh_Combo_Success.scd"u8;

    // 按回复量降序排列强心剂（优先高效强心剂，次选 HQ/NQ 强心剂与稀释强心剂）
    private static readonly (uint ItemID, uint RestoreGP)[] Cordials =
    [
        (12669, 400),   // 高效强心剂
        (1006141, 350), // HQ 强心剂
        (6141, 300),    // NQ 强心剂
        (1016911, 200), // HQ 稀释强心剂
        (16911, 150)    // NQ 稀释强心剂
    ];

    public sealed class Settings
    {
        public int                                     SettingsVersion            { get; set; }
        public bool                                    ShowFishingPanel           { get; set; } = true;
        public Vector2?                                PanelPosition              { get; set; }
        public bool                                    UseCordials                { get; set; } = true;
        public bool                                    UseOptimalBuffs            { get; set; } = true;
        public bool                                    UseEarlyRest               { get; set; } = true;
        public bool                                    UseLureSkills              { get; set; } = true;
        public bool                                    AutoConfirmCollectable     { get; set; } = true;
        public bool                                    UseSwimbait                { get; set; } = true;
        public bool                                    AutoResetAwareness         { get; set; } = true;
        public bool                                    WaitForWindow              { get; set; } = true;
        public bool                                    AutoEatFood                { get; set; } = true;
        public bool                                    UseCollectablePrepHold     { get; set; } = true;
        public bool                                    GuideAutoDiscardNormalFish { get; set; } = true;
        public bool                                    GuideAutoDiscardBigFish    { get; set; }
        public bool                                    AutoAssistManualFishing    { get; set; } = true;
        public int                                     DefaultQuantity            { get; set; } = 10;
        public Dictionary<uint, CachedFishingPosition> CachedSpots                { get; set; } = [];
    }

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Automation,
        Author   = "YouShu"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]                                            = "AutoFishTitle",
            ["Description"]                                      = "AutoFishDescription",
            ["Feature.AutoFish.PanelTitle"]                      = "Feature.AutoFish.PanelTitle",
            ["Feature.AutoFish.ShowPanel"]                       = "Feature.AutoFish.ShowPanel",
            ["Feature.AutoFish.ShowPanel.Help"]                  = "Feature.AutoFish.ShowPanel.Help",
            ["Feature.AutoFish.UseCordials"]                     = "Feature.AutoFish.UseCordials",
            ["Feature.AutoFish.UseCordials.Help"]                = "Feature.AutoFish.UseCordials.Help",
            ["Feature.AutoFish.AutoEatFood"]                     = "Feature.AutoFish.AutoEatFood",
            ["Feature.AutoFish.AutoEatFood.Help"]                = "Feature.AutoFish.AutoEatFood.Help",
            ["Feature.AutoFish.GuideAutoDiscardNormalFish"]      = "Feature.AutoFish.GuideAutoDiscardNormalFish",
            ["Feature.AutoFish.GuideAutoDiscardNormalFish.Help"] = "Feature.AutoFish.GuideAutoDiscardNormalFish.Help",
            ["Feature.AutoFish.GuideAutoDiscardBigFish"]         = "Feature.AutoFish.GuideAutoDiscardBigFish",
            ["Feature.AutoFish.GuideAutoDiscardBigFish.Help"]    = "Feature.AutoFish.GuideAutoDiscardBigFish.Help",
            ["Feature.AutoFish.AutoAssistManual"]                = "Feature.AutoFish.AutoAssistManual",
            ["Feature.AutoFish.AutoAssistManual.Help"]           = "Feature.AutoFish.AutoAssistManual.Help",
            ["Feature.AutoFish.Panel.ManualMode"]                = "Feature.AutoFish.Panel.ManualMode",
            ["Feature.AutoFish.Panel.Bait"]                      = "Feature.AutoFish.Panel.Bait",
            ["Feature.AutoFish.Panel.Swimbait"]                  = "Feature.AutoFish.Panel.Swimbait",
            ["Feature.AutoFish.Panel.LastCatch"]                 = "Feature.AutoFish.Panel.LastCatch",
            ["Feature.AutoFish.Panel.Stop"]                      = "Feature.AutoFish.Panel.Stop",
            ["Feature.AutoFish.Panel.AssistPaused"]              = "Feature.AutoFish.Panel.AssistPaused",
            ["Feature.AutoFish.Panel.State.PoleReady"]           = "Feature.AutoFish.Panel.State.PoleReady",
            ["Feature.AutoFish.Panel.State.Casting"]             = "Feature.AutoFish.Panel.State.Casting",
            ["Feature.AutoFish.Panel.State.WaitingBite"]         = "Feature.AutoFish.Panel.State.WaitingBite",
            ["Feature.AutoFish.Panel.State.Bite"]                = "Feature.AutoFish.Panel.State.Bite",
            ["Feature.AutoFish.Panel.State.Hooking"]             = "Feature.AutoFish.Panel.State.Hooking",
            ["Feature.AutoFish.Panel.State.Collectable"]         = "Feature.AutoFish.Panel.State.Collectable",
            ["Feature.AutoFish.Panel.Tug.Weak"]                  = "Feature.AutoFish.Panel.Tug.Weak",
            ["Feature.AutoFish.Panel.Tug.Strong"]                = "Feature.AutoFish.Panel.Tug.Strong",
            ["Feature.AutoFish.Panel.Tug.Legendary"]             = "Feature.AutoFish.Panel.Tug.Legendary",
            ["Feature.AutoFish.Panel.GuaranteedBite"]            = "Feature.AutoFish.Panel.GuaranteedBite",
            ["Feature.AutoFish.StatusTraveling"]                 = "Feature.AutoFish.StatusTraveling",
            ["Feature.AutoFish.StatusFishing"]                   = "Feature.AutoFish.StatusFishing",
            ["Feature.AutoFish.StatusPredator"]                  = "Feature.AutoFish.StatusPredator",
            ["Feature.AutoFish.StatusWaitingWindow"]             = "Feature.AutoFish.StatusWaitingWindow",
            ["Feature.AutoFish.StatusPreWindowPrep"]             = "Feature.AutoFish.StatusPreWindowPrep",
            ["Feature.AutoFish.StatusHoldCollectable"]           = "Feature.AutoFish.StatusHoldCollectable",
            ["Feature.AutoFish.StatusEatingFood"]                = "Feature.AutoFish.StatusEatingFood",
            ["Feature.AutoFish.ResettingAwareness"]              = "Feature.AutoFish.ResettingAwareness",
            ["Feature.AutoFish.GlobalAwareness"]                 = "Feature.AutoFish.GlobalAwareness",
            ["Feature.AutoFish.StatusManualAssist"]              = "Feature.AutoFish.StatusManualAssist",
            ["Feature.AutoFish.Completed"]                       = "Feature.AutoFish.Completed",
            ["Feature.AutoFish.JobMissing"]                      = "Feature.AutoFish.JobMissing",
            ["Feature.AutoFish.NoLocation"]                      = "Feature.AutoFish.NoLocation",
            ["Feature.AutoFish.NoBait"]                          = "Feature.AutoFish.NoBait",
            ["Feature.AutoFish.TeleportFailed"]                  = "Feature.AutoFish.TeleportFailed",
            ["Feature.AutoFish.NavUnavailable"]                  = "Feature.AutoFish.NavUnavailable",
            ["Feature.AutoFish.MountRequired"]                   = "Feature.AutoFish.MountRequired",
            ["Feature.AutoFish.Dismounting"]                     = "Feature.AutoFish.Dismounting",
            ["Feature.AutoFish.NoValidShore"]                    = "Feature.AutoFish.NoValidShore",
            ["Feature.AutoFish.LevelRequired"]                   = "Feature.AutoFish.LevelRequired",
            ["Feature.AutoFish.FolkloreMissing"]                 = "Feature.AutoFish.FolkloreMissing",
            ["Feature.AutoFish.BagFull"]                         = "Feature.AutoFish.BagFull",
            ["Feature.AutoFish.Disabled"]                        = "Feature.AutoFish.Disabled"
        });

    private readonly Settings                  config;
    private readonly Action                    saveConfig;
    private readonly Func<uint, Vector3, bool> tryTeleportToNearest;
    private readonly Func<uint, bool>          tryTeleportToTerritory;
    private readonly Func<bool>                isTeleportBusy;
    private readonly Action                    cancelTeleport;
    private readonly AutoMount                 autoMount;

    private readonly List<FishShoreCandidate>  shoreCandidates      = [];
    private readonly Dictionary<uint, int>     spotFishInventory    = [];
    private readonly Dictionary<uint, int>     predatorCaughtCounts = [];

    private Hook<FishingEventHandler.Delegates.PlayAnimation>? playAnimationHook;
    private Hook<SoundManager.Delegates.PlaySystemSound>?      playSystemSoundHook;

    // 任务状态
    private bool                isRunning;
    private bool                waitingForQuit;
    private bool                isWaitingForWindow;
    private uint                targetItemID;
    private string              targetItemName = string.Empty;
    private uint                targetSpotID;
    private uint                targetTerritoryID;
    private Vector3             targetWaterCenter;
    private float               targetSpotRadius = 18f;
    private int                 baselineCount;
    private int                 targetDeltaQuantity;
    private FishCatalogEntry?   targetCatalogEntry;
    private uint                activeGoalFishID;
    private uint                activeBaitID;
    private SpotCompetitionInfo activeCompetition;
    private bool                wasInIntuition;
    private FishingWindowStatus currentWindowStatus;
    private long                lastWindowEvalAt;
    private int                 guaranteedBiteFlag;

    // 寻路与站位状态
    private bool             approachedSpotArea;
    private Vector3          approachTarget;
    private bool             shoreCandidatesBuilt;
    private int              shoreBuildRetries;
    private long             nextShoreBuildRetryAt;
    private bool             hasCastThisSession;
    private string           lastShoreDiagnostic = string.Empty;
    private int              candidateIndex;
    private bool             arrivedAtCandidate;
    private bool             navDispatched;
    private int              navFailAttempts;
    private int              dismountRejectCount;
    private int              castAngleAttempts;
    private bool             castFacingApplied;
    private long             castFacingAppliedAt;
    private long             lastCastAttemptAt;
    private float?           candidateWaterRotation;
    private Vector3          navMoveAnchorPos;
    private long             navMoveAnchorAt;
    private int              baitChangeAttempts;
    private bool             spotCachedThisSession;
    private long             zoneEnteredAt;
    private long             teleportWaitStartedAt;
    private int              teleportAttempts;
    private bool             teleportDispatched;
    private int              mountAttempts;
    private int              takeoffAttempts;
    private long             nextMountActionAt;
    private NavexReadyWaiter navWaiter;

    // 实时钓鱼状态机追踪
    private FishingState lastFishingState;
    private FishTug      currentBiteTug;
    private long         currentBiteAt;
    private long         biteEnteredAt;
    private long         castStartedAt;
    private long         lastHookSentAt;
    private long         nextActionAt;
    private long         lastProgressAt;
    private byte         lureStacksThisCast;
    private uint         lastCaughtItemID;
    private int          consecutiveSlips;
    private bool         hookDispatchedThisBite;
    private bool         wasHookingOrBite;
    private string       statusText = string.Empty;
    private string       lastFailureReason = string.Empty;
    private int          lastSessionCollectedCount;
    private bool         stoppedByUser;
    private bool         pendingMigrationSave;
    private uint         manualSpotID;
    private string       manualSpotName = string.Empty;
    private uint         manualSpotTerritoryID;
    private Vector3      manualSpotResolvedPos;

    public AutoFish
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

        if (config.SettingsVersion < 1)
        {
            config.SettingsVersion         = 1;
            config.ShowFishingPanel        = true;
            config.AutoAssistManualFishing = true;
            config.UseOptimalBuffs         = true;
            config.UseEarlyRest            = true;
            config.UseLureSkills           = true;
            config.AutoConfirmCollectable  = true;
            config.UseSwimbait             = true;
            config.AutoResetAwareness      = true;
            config.WaitForWindow           = true;
            config.UseCollectablePrepHold  = true;
            pendingMigrationSave           = true;
        }
    }

    public bool IsRunning => isRunning;

    public bool IsWaitingForFishingWindow => isRunning && isWaitingForWindow;

    public uint CurrentTargetItemID => isRunning ? targetItemID : 0u;

    public uint CurrentSpotID => isRunning ? targetSpotID : 0u;

    public bool HasCastInCurrentSession => isRunning && hasCastThisSession;

    public string LastShoreDiagnostic => lastShoreDiagnostic;

    public bool IsBusyInBiteOrIntuition
    {
        get
        {
            if (!isRunning || !DalamudServices.Condition[ConditionFlag.Fishing])
                return false;

            var handler = GetFishingHandler();
            if (handler != null &&
                handler->State is FishingState.Bite or FishingState.Hooking or FishingState.ConfirmingCollectable)
                return true;

            var player = DalamudServices.ObjectTable.LocalPlayer;
            return player is not null &&
                   HasStatus(player, AutoFishSolver.STATUS_FISHERS_INTUITION) &&
                   currentWindowStatus.IsOpenNow;
        }
    }

    public static bool IsFishCaughtInGuide(uint fishParameterID)
    {
        if (fishParameterID == 0)
            return false;

        var ps = PlayerState.Instance();
        return ps != null &&
               ps->CaughtFishBitArray.TryGet((int)fishParameterID, out var caught) &&
               caught;
    }

    public static bool DoesFishSupportCollectable(uint fishItemID)
    {
        if (fishItemID == 0)
            return false;

        if (LuminaGetter.TryGetRow<Item>(fishItemID, out var item))
            return item.IsCollectable || item.AlwaysCollectable;

        return OmniFishCatalog.TryGet(fishItemID, out var entry) && entry.IsCollectable;
    }

    public static bool TryGetFishFolkloreRequirement
    (
        uint       fishItemID,
        out uint   bookItemID,
        out string bookName,
        out bool   isUnlocked
    )
    {
        bookItemID = 0;
        bookName   = string.Empty;
        isUnlocked = true;
        if (fishItemID == 0)
            return false;

        EnsureFishFolkloreCache();
        if (!FishFolkloreCache.TryGetValue(fishItemID, out var req) || req.BookItemID == 0)
            return false;

        bookItemID = req.BookItemID;
        bookName   = req.BookName;
        if (!DalamudServices.ClientState.IsLoggedIn || !LuminaGetter.TryGetRow<Item>(req.BookItemID, out var bookItem))
            return true;

        if (string.IsNullOrEmpty(bookName))
            bookName = bookItem.Name.ToString();

        isUnlocked = DalamudServices.UnlockState.IsItemUnlocked(bookItem);
        return true;
    }

    public static bool IsFishFolkloreUnlocked(uint fishItemID, out string missingBookName)
    {
        missingBookName = string.Empty;
        if (!TryGetFishFolkloreRequirement(fishItemID, out _, out var bookName, out var isUnlocked) || isUnlocked)
            return true;

        missingBookName = bookName;
        return false;
    }

    public static int GetEmptyBagSlots()
    {
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : (int)inv->GetEmptySlotsInBag();
    }

    private static void EnsureFishFolkloreCache()
    {
        if (fishFolkloreCacheBuilt)
            return;

        fishFolkloreCacheBuilt = true;
        foreach (var param in LuminaGetter.Get<FishParameter>())
        {
            var itemID = param.Item.RowId;
            if (itemID == 0)
                continue;

            var bookItemID = 0u;
            var bookName = string.Empty;
            if (param.GatheringSubCategory.ValueNullable is { RowId: > 0 } subCat &&
                subCat.Item.ValueNullable is { RowId: > 0 } bookItem)
            {
                bookItemID = bookItem.RowId;
                bookName   = bookItem.Name.ToString();
            }

            if (!FishFolkloreCache.TryGetValue(itemID, out var existing) || (existing.BookItemID != 0 && bookItemID == 0))
                FishFolkloreCache[itemID] = (bookItemID, bookName);
        }
    }

    public string StatusText => statusText;

    public string LastFailureReason => lastFailureReason;

    public bool WasStoppedByUser => stoppedByUser;

    public int CollectedCount =>
        targetItemID == 0
            ? lastSessionCollectedCount
            : Math.Max(0, GameUIHelper.GetOwnedItemCount(targetItemID) - baselineCount);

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

    public bool TryStartByItemID(uint itemID, int quantity, out string error, uint preferredTerritoryID = 0, bool isGuideMode = false)
    {
        error = string.Empty;
        if (!IsEnabled)
        {
            error = OmniLoc.Get(this, "Feature.AutoFish.Disabled");
            return false;
        }

        if (!autoMount.IsEnabled)
        {
            error = OmniLoc.Get(this, "Feature.AutoFish.MountRequired");
            return false;
        }

        if (GetEmptyBagSlots() < MIN_EMPTY_BAG_SLOTS)
        {
            error = OmniLoc.Get(this, "Feature.AutoFish.BagFull");
            return false;
        }

        if (!IsFishFolkloreUnlocked(itemID, out var missingFolklore))
        {
            error = string.Format(OmniLoc.Get(this, "Feature.AutoFish.FolkloreMissing"), missingFolklore);
            return false;
        }

        var spotID = OmniFishCatalog.ResolveSpotForFish(itemID, preferredTerritoryID, out var spotRadius, out var territoryID);
        if (spotID == 0 || !TryResolveFishingSpotCenter(spotID, out territoryID, out var waterCenter, out spotRadius))
        {
            error = OmniLoc.Get(this, "Feature.AutoFish.NoLocation");
            return false;
        }

        var baitID = OmniFishCatalog.PickBestOwnedBait(itemID, spotID);
        if (baitID == 0)
        {
            error = OmniLoc.Get(this, "Feature.AutoFish.NoBait");
            return false;
        }

        var itemName = LuminaGetter.TryGetRow<Item>(itemID, out var itemRow)
            ? itemRow.Name.ToString()
            : $"#{itemID}";

        StartTarget(itemID, itemName, spotID, territoryID, waterCenter, spotRadius, quantity, baitID, isGuideMode);
        return true;
    }

    public void StartTarget
    (
        uint    itemID,
        string  itemName,
        uint    spotID,
        uint    territoryID,
        Vector3 waterCenter,
        float   spotRadius,
        int     quantity,
        uint    preferredBaitID = 0,
        bool    isGuideMode     = false
    )
    {
        ResetRuntimeState();
        guideMode           = isGuideMode;
        targetItemID        = itemID;
        targetItemName      = string.IsNullOrWhiteSpace(itemName) ? $"#{itemID}" : itemName;
        targetSpotID        = spotID;
        targetTerritoryID   = territoryID;
        targetWaterCenter   = waterCenter;
        targetSpotRadius    = Math.Clamp(spotRadius, 16f, 280f);
        targetDeltaQuantity = Math.Max(1, quantity);
        baselineCount       = GameUIHelper.GetOwnedItemCount(itemID);
        targetCatalogEntry  = OmniFishCatalog.TryGet(itemID, out var entry) ? entry : null;
        activeGoalFishID    = ResolveInitialGoalFishID(itemID, targetCatalogEntry);
        activeBaitID        = preferredBaitID != 0 && activeGoalFishID == itemID
            ? preferredBaitID
            : OmniFishCatalog.PickBestOwnedBait(activeGoalFishID, spotID);
        activeCompetition   = OmniFishCatalog.AnalyzeSpotCompetition(spotID, activeGoalFishID, activeBaitID);
        isRunning                 = true;
        lastProgressAt            = Environment.TickCount64;
        lastFailureReason         = string.Empty;
        lastShoreDiagnostic       = string.Empty;
        lastSessionCollectedCount = 0;
        stoppedByUser             = false;
        RefreshFishingWindow(lastProgressAt, force: true);
        UpdateWindowWaitingFlag();
        statusText          = isWaitingForWindow
            ? FormatWindowWaitStatus()
            : string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusTraveling"), targetItemName);
        SnapshotSpotFishInventory(spotID);
    }

    private static uint ResolveInitialGoalFishID(uint targetID, FishCatalogEntry? entry) =>
        entry is { RequiresPredators: true } ? entry.Predators[0].FishItemID : targetID;

    public void Stop(string? reason = null, bool userInitiated = false)
    {
        if (navDispatched || NavexNavigation.IsPathfindRunning)
            NavexNavigation.StopPathfind();
        if (teleportDispatched)
            cancelTeleport();

        if (DalamudServices.Condition[ConditionFlag.Fishing])
            TryQuitFishing();

        lastSessionCollectedCount = targetItemID == 0 ? 0 : Math.Max(0, GameUIHelper.GetOwnedItemCount(targetItemID) - baselineCount);
        stoppedByUser             = userInitiated;
        ResetRuntimeState();
        if (!string.IsNullOrWhiteSpace(reason))
        {
            statusText        = reason;
            lastFailureReason = reason;
        }
    }

    public override bool ResetSettings()
    {
        if (config.ShowFishingPanel && config.UseCordials && config.UseOptimalBuffs && config.UseEarlyRest &&
            config.UseLureSkills && config.AutoConfirmCollectable && config.UseSwimbait &&
            config.AutoResetAwareness && config.WaitForWindow && config.AutoEatFood &&
            config.UseCollectablePrepHold && config.GuideAutoDiscardNormalFish &&
            !config.GuideAutoDiscardBigFish && config.AutoAssistManualFishing && config.DefaultQuantity == 10 &&
            config.PanelPosition is null)
            return false;

        config.SettingsVersion            = 1;
        config.ShowFishingPanel           = true;
        config.PanelPosition              = null;
        config.UseCordials                = true;
        config.UseOptimalBuffs            = true;
        config.UseEarlyRest               = true;
        config.UseLureSkills              = true;
        config.AutoConfirmCollectable     = true;
        config.UseSwimbait                = true;
        config.AutoResetAwareness         = true;
        config.WaitForWindow              = true;
        config.AutoEatFood                = true;
        config.UseCollectablePrepHold     = true;
        config.GuideAutoDiscardNormalFish = true;
        config.GuideAutoDiscardBigFish    = false;
        config.AutoAssistManualFishing    = true;
        config.DefaultQuantity            = 10;
        panelRestore                      = true;
        saveConfig();
        return true;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        if (pendingMigrationSave)
        {
            pendingMigrationSave = false;
            saveConfig();
        }

        TryAttachPlayAnimationHook(activation);
        TryAttachPlaySystemSoundHook(activation);
        InitializeAwarenessAndCollectableHooks(activation);

        activation.OnStopping(() =>
        {
            DalamudServices.Framework.Update             -= OnUpdate;
            DalamudServices.ClientState.TerritoryChanged -= OnTerritoryChanged;
            DalamudServices.PluginInterface.UiBuilder.Draw -= DrawCompanionPanel;
        });

        DalamudServices.Framework.Update               += OnUpdate;
        DalamudServices.ClientState.TerritoryChanged   += OnTerritoryChanged;
        DalamudServices.PluginInterface.UiBuilder.Draw += DrawCompanionPanel;
    }

    protected override void OnStop()
    {
        Stop();
        playAnimationHook   = null;
        playSystemSoundHook = null;
    }

    protected override bool OnInterruptAutomation()
    {
        if (!isRunning)
            return false;

        Stop();
        return true;
    }

    private void TryAttachPlayAnimationHook(FeatureLifetime activation)
    {
        var vtable = FishingEventHandler.StaticVirtualTablePointer;
        if (vtable == null)
            return;

        var funcAddr = (nint)vtable->PlayAnimation;
        if (funcAddr == 0)
            return;

        playAnimationHook = DalamudServices.Hook.HookFromAddress<FishingEventHandler.Delegates.PlayAnimation>(
            funcAddr,
            PlayAnimationDetour);
        activation.Add(playAnimationHook);
        activation.OnStopping(playAnimationHook.Disable);
        playAnimationHook.Enable();
    }

    private bool PlayAnimationDetour
    (
        FishingEventHandler* thisPtr,
        Character*           chara,
        ushort               actionTimelineID,
        ulong                callbackParam
    )
    {
        var localPlayer = GameControl.GetLocalPlayer();
        if (localPlayer != null && chara == (Character*)localPlayer)
        {
            var tug = (FishingHookStrength)actionTimelineID switch
            {
                FishingHookStrength.Weak      => FishTug.Weak,
                FishingHookStrength.Strong    => FishTug.Strong,
                FishingHookStrength.Legendary => FishTug.Legendary,
                _                             => FishTug.Unknown
            };

            if (tug != FishTug.Unknown)
            {
                currentBiteTug = tug;
                currentBiteAt  = Environment.TickCount64;
            }
        }

        return playAnimationHook!.Original(thisPtr, chara, actionTimelineID, callbackParam);
    }

    private void TryAttachPlaySystemSoundHook(FeatureLifetime activation)
    {
        if (SoundManager.MemberFunctionPointers.PlaySystemSound == null)
            return;

        playSystemSoundHook = DalamudServices.Hook.HookFromMemberFunction(
            typeof(SoundManager.MemberFunctionPointers),
            nameof(SoundManager.PlaySystemSound),
            (SoundManager.Delegates.PlaySystemSound)PlaySystemSoundDetour);
        activation.Add(playSystemSoundHook);
        activation.OnStopping(playSystemSoundHook.Disable);
        playSystemSoundHook.Enable();
    }

    private SoundData* PlaySystemSoundDetour
    (
        SoundManager*       soundManager,
        CStringPointer      path,
        float               volume,
        uint                soundNumber,
        uint                fadeInDuration,
        bool                autoRelease,
        SoundVolumeCategory volumeCategory
    )
    {
        if ((isRunning || config.AutoAssistManualFishing || config.ShowFishingPanel) &&
            DalamudServices.Condition[ConditionFlag.Fishing] &&
            path.HasValue &&
            path.AsSpan().SequenceEqual(GuaranteedBiteSoundPath))
        {
            Volatile.Write(ref guaranteedBiteFlag, 1);
        }

        return playSystemSoundHook!.Original(soundManager, path, volume, soundNumber, fadeInDuration, autoRelease, volumeCategory);
    }

    private void OnTerritoryChanged(uint territoryID)
    {
        zoneEnteredAt         = Environment.TickCount64;
        approachedSpotArea    = false;
        approachTarget        = Vector3.Zero;
        shoreCandidatesBuilt  = false;
        shoreBuildRetries     = 0;
        nextShoreBuildRetryAt = 0;
        shoreCandidates.Clear();
        candidateIndex       = 0;
        arrivedAtCandidate   = false;
        navDispatched        = false;
        navFailAttempts      = 0;
        dismountRejectCount  = 0;
        castAngleAttempts      = 0;
        castFacingApplied      = false;
        candidateWaterRotation = null;
        navMoveAnchorAt        = 0;
        baitChangeAttempts     = 0;
        navWaiter.Reset();
    }

    public void TickExternal()
    {
        if (isRunning && !IsEnabled)
            TickTargetSession();
    }

    private void OnUpdate(IFramework _)
    {
        if (Activation.IsStopping || !DalamudServices.ClientState.IsLoggedIn)
            return;

        if (isRunning)
        {
            TickTargetSession();
            return;
        }

        if (guideDiscardActive)
        {
            TickGuideDiscardPass(Environment.TickCount64);
            return;
        }

        if (DalamudServices.Condition[ConditionFlag.Fishing])
        {
            if (config.AutoAssistManualFishing)
                TickManualAssist();
            else
                ObserveManualFishingState();
        }
        else if (lastFishingState != FishingState.None || manualSpotID != 0)
        {
            ResetManualObservation();
        }
    }

    private void TickTargetSession()
    {
        var now = Environment.TickCount64;
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null || DalamudServices.Condition.IsBetweenAreas || !UIModule.IsScreenReady())
            return;

        var collected = CollectedCount;
        if (collected >= targetDeltaQuantity)
        {
            if (DalamudServices.Condition[ConditionFlag.Fishing])
            {
                if (!waitingForQuit || now >= nextActionAt)
                {
                    waitingForQuit = true;
                    TryQuitFishing();
                    nextActionAt = now + 500;
                }
                return;
            }

            var doneText = string.Format(OmniLoc.Get(this, "Feature.AutoFish.Completed"), targetItemName, collected);
            lastSessionCollectedCount = collected;
            stoppedByUser             = false;
            ResetRuntimeState();
            statusText = doneText;
            return;
        }

        RefreshFishingWindow(now);
        UpdateWindowWaitingFlag();

        // 1. 切换捕鱼人职业
        if (DalamudServices.PlayerState.ClassJob.RowId != CLASS_JOB_FSH)
        {
            if (now < nextActionAt)
                return;

            if (DalamudServices.Condition[ConditionFlag.Mounted])
            {
                AutoMount.TryDismountNow(autoMount, forceNativeWhileFlying: true);
                nextActionAt = now + 600;
                return;
            }

            if (!LocalPlayerState.TryFindClassJobGearset(CLASS_JOB_FSH, out var gearset) ||
                !LocalPlayerState.SwitchGearset(gearset))
            {
                Stop(OmniLoc.Get(this, "Feature.AutoFish.JobMissing"));
                return;
            }

            nextActionAt = now + 700;
            return;
        }

        // 2. 传送至目标地图
        if (targetTerritoryID != 0 && DalamudServices.ClientState.TerritoryType != targetTerritoryID)
        {
            TickTeleport(now);
            return;
        }

        if (isTeleportBusy() || now - zoneEnteredAt < TRAVEL_SETTLE_MS)
            return;

        teleportDispatched = false;

        // 2.5 若已触发钓场警戒消除流程或笔记补全中途清包，优先完成后再续钓
        if (TickAwarenessRecovery(player, now))
            return;

        if (TickGuideDiscardPass(now))
            return;

        // 3. 若当前尚未进入钓鱼状态：导航至缓存/干燥岸边候选点并下坐骑面向水域抛竿
        if (!DalamudServices.Condition[ConditionFlag.Fishing])
        {
            TickApproachAndStartFishing(player, now);
            return;
        }

        // 4. 已进入钓鱼状态：确保停止残余寻路、记录成功钓位缓存并运行实时最优钓鱼求解器
        if (navDispatched || NavexNavigation.IsPathfindRunning)
        {
            NavexNavigation.StopPathfind();
            navDispatched = false;
        }

        var handler = GetFishingHandler();
        if (handler == null)
            return;

        if (!spotCachedThisSession &&
            handler->State is FishingState.CastingOut or FishingState.LineInWater or FishingState.PoleReady)
        {
            spotCachedThisSession  = true;
            hasCastThisSession     = true;
            lastProgressAt         = now;
            candidateWaterRotation = player.Rotation;
            RecordSuccessfulSpotPosition(targetSpotID, DalamudServices.ClientState.TerritoryType, player.Position, player.Rotation);
        }

        UpdateActiveGoalForIntuition(player);
        TickFishingSolver(player, handler, now, manualMode: false);
    }

    private void UpdateActiveGoalForIntuition(IPlayerCharacter player)
    {
        var collected = CollectedCount;
        var hasIntuition = HasStatus(player, AutoFishSolver.STATUS_FISHERS_INTUITION);
        if (wasInIntuition && !hasIntuition)
            predatorCaughtCounts.Clear();
        wasInIntuition = hasIntuition;

        var desiredGoalID = targetItemID;
        if (targetCatalogEntry is { RequiresPredators: true } && !hasIntuition)
        {
            for (var i = 0; i < targetCatalogEntry.Predators.Length; i++)
            {
                var pred = targetCatalogEntry.Predators[i];
                var got = predatorCaughtCounts.GetValueOrDefault(pred.FishItemID);
                if (got < pred.RequiredCount)
                {
                    desiredGoalID = pred.FishItemID;
                    var predName = LuminaGetter.TryGetRow<Item>(pred.FishItemID, out var row)
                        ? row.Name.ToString()
                        : $"#{pred.FishItemID}";
                    statusText = string.Format(
                        OmniLoc.Get(this, "Feature.AutoFish.StatusPredator"),
                        predName,
                        got,
                        pred.RequiredCount,
                        targetItemName);
                    break;
                }
            }
        }

        if (desiredGoalID == targetItemID)
        {
            statusText = config.WaitForWindow &&
                         targetCatalogEntry is { HasWindowRestriction: true } &&
                         !currentWindowStatus.IsOpenNow
                ? string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusPreWindowPrep"), targetItemName, FormatSeconds(currentWindowStatus.StartsInSeconds))
                : string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusFishing"), targetItemName, collected, targetDeltaQuantity);
        }

        if (desiredGoalID != activeGoalFishID)
        {
            activeGoalFishID  = desiredGoalID;
            activeBaitID      = OmniFishCatalog.PickBestOwnedBait(activeGoalFishID, targetSpotID);
            activeCompetition = OmniFishCatalog.AnalyzeSpotCompetition(targetSpotID, activeGoalFishID, activeBaitID);
        }
    }

    private static bool HasStatus(IPlayerCharacter player, uint statusID)
    {
        foreach (var st in player.StatusList)
        {
            if (st.StatusID == statusID)
                return true;
        }
        return false;
    }

    private void TickTeleport(long now)
    {
        if (teleportDispatched)
        {
            if (isTeleportBusy())
                return;

            if (now - teleportWaitStartedAt < 2_000)
                return;

            teleportDispatched = false;
            if (++teleportAttempts >= MAX_TELEPORT_ATTEMPTS)
            {
                Stop(OmniLoc.Get(this, "Feature.AutoFish.TeleportFailed"));
                return;
            }
        }

        if (isTeleportBusy() || now < nextActionAt)
            return;

        var started = targetWaterCenter != Vector3.Zero
            ? tryTeleportToNearest(targetTerritoryID, targetWaterCenter)
            : tryTeleportToTerritory(targetTerritoryID);
        if (!started)
            started = tryTeleportToTerritory(targetTerritoryID);

        if (!started)
        {
            if (++teleportAttempts >= MAX_TELEPORT_ATTEMPTS)
            {
                Stop(OmniLoc.Get(this, "Feature.AutoFish.TeleportFailed"));
                return;
            }
            nextActionAt = now + 1_200;
            return;
        }

        teleportDispatched    = true;
        teleportWaitStartedAt = now;
        nextActionAt          = now + 2_000;
        statusText            = string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusTraveling"), targetItemName);
    }

    private void TickApproachAndStartFishing(IPlayerCharacter player, long now)
    {
        var playerState = PlayerState.Instance();
        var canMount = LuminaGetter.TryGetRow<TerritoryType>(targetTerritoryID, out var terrRow) && terrRow.Mount;
        var canFly = canMount && playerState != null && playerState->CanFly && NavexNavigation.IsFlightSupported;

        // 第一阶段：当玩家仍远离钓场近岸时，先沿全图 NavMesh 飞/跑至近侧水陆交界点（approachTarget）附近，
        // 待局部碰撞网格加载后再做高精度近岸校验，避免直奔水域中心。
        if (!approachedSpotArea && !shoreCandidatesBuilt)
        {
            if (!NavexNavigation.IsPluginEnabled())
            {
                Stop(OmniLoc.Get(this, "Feature.AutoFish.NavUnavailable"));
                return;
            }

            var navReady = navWaiter.Poll(now, out _, requireFlight: canFly);
            if (navReady == NavexReadyState.Waiting)
                return;
            if (navReady == NavexReadyState.Unavailable)
            {
                Stop(OmniLoc.Get(this, "Feature.AutoFish.NavUnavailable"));
                return;
            }

            if (approachTarget == Vector3.Zero)
            {
                if (targetSpotID != 0 && TryResolveFishingSpotCenter(targetSpotID, out _, out var resolvedCenter, out var resolvedRadius))
                {
                    targetWaterCenter = resolvedCenter;
                    targetSpotRadius  = resolvedRadius;
                }
                approachTarget = ResolveSpotApproachPoint(targetSpotID, targetTerritoryID, targetWaterCenter, targetSpotRadius, player.Position);
            }

            var dxWater = player.Position.X - targetWaterCenter.X;
            var dzWater = player.Position.Z - targetWaterCenter.Z;
            var distToWaterXZ = MathF.Sqrt(dxWater * dxWater + dzWater * dzWater);
            var dxApp = player.Position.X - approachTarget.X;
            var dzApp = player.Position.Z - approachTarget.Z;
            var distToApproachXZ = MathF.Sqrt(dxApp * dxApp + dzApp * dzApp);
            var nearApproach = distToApproachXZ <= 14f && MathF.Abs(player.Position.Y - approachTarget.Y) <= 18f;
            var nearSmallSpot = targetSpotRadius <= 36f && distToWaterXZ <= MathF.Min(targetSpotRadius + 6f, 28f);

            if (nearApproach || nearSmallSpot)
            {
                NavexNavigation.StopPathfind();
                navDispatched      = false;
                navFailAttempts    = 0;
                approachedSpotArea = true;
            }
            else
            {
                if (canMount && distToApproachXZ > 14f && EnsureMountedForTravel(player, canFly, now))
                    return;

                var useFlyApproach = canFly && (DalamudServices.Condition[ConditionFlag.InFlight] || DalamudServices.Condition.IsOnMount);
                if (!navDispatched)
                {
                    if (now < nextActionAt)
                        return;

                    if (NavexNavigation.PathfindAndMoveToClosely(approachTarget, useFlyApproach, 4.0f))
                    {
                        navDispatched    = true;
                        navMoveAnchorPos = player.Position;
                        navMoveAnchorAt  = now;
                        nextActionAt     = now + 450;
                    }
                    else if (++navFailAttempts >= 3)
                    {
                        DalamudServices.PluginLog.Information("[AutoFish] 接近钓场 #{SpotID} ({Fish}) 寻路派发失败 target={Target}", targetSpotID, targetItemName, approachTarget);
                        Stop(OmniLoc.Get(this, "Feature.AutoFish.NoValidShore"));
                    }
                    else
                    {
                        nextActionAt = now + 500;
                    }
                    return;
                }

                var approachPlan = NavexNavigation.GetActiveMovePlanInfo();
                if (approachPlan.State == NavexIPC.PlanState.Ready)
                {
                    NavexNavigation.ExecuteActiveMovePlan();
                    navMoveAnchorPos = player.Position;
                    navMoveAnchorAt  = now;
                    return;
                }

                if (approachPlan.State is NavexIPC.PlanState.Planning or NavexIPC.PlanState.Paused)
                {
                    navMoveAnchorPos = player.Position;
                    navMoveAnchorAt  = now;
                    return;
                }

                if (approachPlan.State == NavexIPC.PlanState.Moving)
                {
                    if (!IsNavMovementStalled(player.Position, now))
                        return;
                    DalamudServices.PluginLog.Information("[AutoFish] 接近钓场 #{SpotID} ({Fish}) 移动受阻，重新评估位置 distApp={Dist:F1}", targetSpotID, targetItemName, distToApproachXZ);
                }

                NavexNavigation.StopPathfind();
                navDispatched = false;
                if (distToApproachXZ <= 24f || distToWaterXZ <= MathF.Min(targetSpotRadius + 16f, 42f))
                {
                    approachedSpotArea = true;
                    navFailAttempts    = 0;
                }
                else if (++navFailAttempts >= 3)
                {
                    DalamudServices.PluginLog.Information("[AutoFish] 接近钓场 #{SpotID} ({Fish}) 寻路终止 state={State} distApp={Dist:F1}", targetSpotID, targetItemName, approachPlan.State, distToApproachXZ);
                    Stop(OmniLoc.Get(this, "Feature.AutoFish.NoValidShore"));
                    return;
                }
                else
                {
                    nextActionAt = now + 500;
                    return;
                }
            }
        }

        // 第二阶段：已抵达钓场附近且局部碰撞网格已加载，构建安全干燥岸点列表；若为空先本地重试等待碰撞加载，不立即中断传走
        if (!shoreCandidatesBuilt)
        {
            if (now < nextShoreBuildRetryAt)
                return;

            if (NavexNavigation.IsPluginEnabled() && !NavexNavigation.IsGroundReady)
            {
                var ready = navWaiter.Poll(now, out _, requireFlight: canFly);
                if (ready == NavexReadyState.Waiting)
                    return;
            }

            if (targetSpotID != 0 && TryResolveFishingSpotCenter(targetSpotID, out _, out var resolvedCenter, out var resolvedRadius))
            {
                targetWaterCenter = resolvedCenter;
                targetSpotRadius  = resolvedRadius;
            }

            shoreCandidates.Clear();
            shoreCandidates.AddRange(BuildShoreCandidates(
                targetSpotID,
                targetTerritoryID,
                targetWaterCenter,
                targetSpotRadius,
                approachTarget,
                player.Position,
                out lastShoreDiagnostic));
            DalamudServices.PluginLog.Information(
                "[AutoFish] 钓场 #{SpotID} ({Fish}) 本地采得 {Count} 个安全岸点 [{Diag}]",
                targetSpotID,
                targetItemName,
                shoreCandidates.Count,
                lastShoreDiagnostic);

            if (shoreCandidates.Count == 0 && shoreBuildRetries < 3)
            {
                shoreBuildRetries++;
                nextShoreBuildRetryAt = now + 1_500;
                return;
            }

            shoreCandidatesBuilt = true;
            candidateIndex       = 0;
            arrivedAtCandidate   = false;
            navDispatched        = false;
            navFailAttempts      = 0;
            dismountRejectCount  = 0;
            castAngleAttempts    = 0;
        }

        if (candidateIndex >= shoreCandidates.Count)
        {
            DalamudServices.PluginLog.Information(
                "[AutoFish] 钓场 #{SpotID} ({Fish}) 候选岸点均不可用（共 {Count} 个，{Diag}）",
                targetSpotID,
                targetItemName,
                shoreCandidates.Count,
                lastShoreDiagnostic);
            Stop(OmniLoc.Get(this, "Feature.AutoFish.NoValidShore"));
            return;
        }

        var candidate = shoreCandidates[candidateIndex];
        var cdx = player.Position.X - candidate.Position.X;
        var cdz = player.Position.Z - candidate.Position.Z;
        var planarDistSq = cdx * cdx + cdz * cdz;

        if (!arrivedAtCandidate)
        {
            var isMounted = DalamudServices.Condition[ConditionFlag.Mounted];
            var maxPlanarDist = isMounted ? 1.2f : 1.8f;
            var maxVerticalDist = isMounted ? 1.6f : 2.2f;
            if (planarDistSq <= maxPlanarDist * maxPlanarDist && MathF.Abs(player.Position.Y - candidate.Position.Y) <= maxVerticalDist)
            {
                NavexNavigation.StopPathfind();
                navDispatched          = false;
                arrivedAtCandidate     = true;
                castAngleAttempts      = 0;
                castFacingApplied      = false;
                candidateWaterRotation = null;
                dismountRejectCount    = 0;
            }
            else
            {
                if (!NavexNavigation.IsPluginEnabled())
                {
                    Stop(OmniLoc.Get(this, "Feature.AutoFish.NavUnavailable"));
                    return;
                }

                var navState = navWaiter.Poll(now, out _, requireFlight: canFly);
                if (navState == NavexReadyState.Waiting)
                    return;
                if (navState == NavexReadyState.Unavailable)
                {
                    Stop(OmniLoc.Get(this, "Feature.AutoFish.NavUnavailable"));
                    return;
                }

                var needFlightForSlope = canFly && MathF.Abs(player.Position.Y - candidate.Position.Y) > 3.0f;
                if (canMount && (planarDistSq > 16f * 16f || needFlightForSlope) && EnsureMountedForTravel(player, canFly, now))
                    return;

                var useFly = canFly && (DalamudServices.Condition[ConditionFlag.InFlight] || DalamudServices.Condition.IsOnMount);
                if (!navDispatched)
                {
                    if (now < nextActionAt)
                        return;

                    if (NavexNavigation.PathfindAndMoveToClosely(candidate.Position, useFly, 0.8f))
                    {
                        navDispatched    = true;
                        navMoveAnchorPos = player.Position;
                        navMoveAnchorAt  = now;
                        nextActionAt     = now + 450;
                    }
                    else
                    {
                        AdvanceShoreCandidate(now, evictIfCached: candidate.FromCache);
                    }
                    return;
                }

                var planInfo = NavexNavigation.GetActiveMovePlanInfo();
                if (planInfo.State == NavexIPC.PlanState.Ready)
                {
                    NavexNavigation.ExecuteActiveMovePlan();
                    navMoveAnchorPos = player.Position;
                    navMoveAnchorAt  = now;
                    return;
                }

                if (planInfo.State is NavexIPC.PlanState.Planning or NavexIPC.PlanState.Paused)
                {
                    navMoveAnchorPos = player.Position;
                    navMoveAnchorAt  = now;
                    return;
                }

                var navStalled = false;
                if (planInfo.State == NavexIPC.PlanState.Moving)
                {
                    if (!IsNavMovementStalled(player.Position, now))
                        return;
                    navStalled = true;
                    DalamudServices.PluginLog.Information("[AutoFish] 钓场 #{SpotID} 前往岸点 {Idx} 移动受阻，中止并切换", targetSpotID, candidateIndex);
                }

                NavexNavigation.StopPathfind();
                navDispatched = false;
                if (!navStalled && planarDistSq <= 2.2f * 2.2f && MathF.Abs(player.Position.Y - candidate.Position.Y) <= 2.5f)
                {
                    arrivedAtCandidate     = true;
                    castAngleAttempts      = 0;
                    castFacingApplied      = false;
                    candidateWaterRotation = null;
                    return;
                }

                if (navStalled ||
                    planInfo.State is NavexIPC.PlanState.PlanFailed or NavexIPC.PlanState.StuckAborted or NavexIPC.PlanState.UserCanceled ||
                    ++navFailAttempts >= 2)
                {
                    AdvanceShoreCandidate(now, evictIfCached: candidate.FromCache);
                    return;
                }

                nextActionAt = now + 500;
                return;
            }
        }

        // 已抵达岸边候选点：严格经由 AutoMount 正常地面校验下坐骑；若该点不可下坐骑则立即切换下一岸边点
        if (DalamudServices.Condition[ConditionFlag.Mounted])
        {
            if (now < nextActionAt)
                return;

            if (!AutoMount.TryDismountNow(autoMount, forceNativeWhileFlying: true, out var dismountReject))
            {
                if (++dismountRejectCount >= 3)
                {
                    DalamudServices.PluginLog.Information(
                        "[AutoFish] 钓场 #{SpotID} 岸点 {Idx} 地面下坐骑校验未通过（{Reason}），切换下一候选",
                        targetSpotID,
                        candidateIndex,
                        dismountReject);
                    AdvanceShoreCandidate(now, evictIfCached: candidate.FromCache);
                    return;
                }
                nextActionAt = now + 450;
                return;
            }

            dismountRejectCount = 0;
            statusText          = OmniLoc.Get(this, "Feature.AutoFish.Dismounting");
            nextActionAt        = now + 650;
            return;
        }

        var actionMgr = ActionManager.Instance();
        if (DalamudServices.Condition[ConditionFlag.Jumping] ||
            (actionMgr != null && actionMgr->AnimationLock > 0f))
            return;

        if (now < nextActionAt)
            return;

        // 校验与切换目标鱼饵
        if (!EnsureBestBaitEquipped(now))
            return;

        // 守窗等待：距离开窗仍早于窗前预备期时不抛竿、不提前吃食，静候进入预备窗口
        if (isWaitingForWindow)
        {
            statusText = FormatWindowWaitStatus();
            return;
        }

        // 若目标鱼有获得力门槛且当前不足，站立态在首竿前自动吃获得力食物
        if (TryEatGatheringFoodIfNeeded(player, now))
            return;

        // 面向水域并结合原生抛竿可用态探测（GetActionStatus(289) == 0），6 个方位均不可抛竿则切下一近岸候选。
        if (castAngleAttempts > 0 && lastCastAttemptAt > 0 && now - lastCastAttemptAt < CAST_CONFIRM_TIMEOUT_MS)
            return;

        if (castAngleAttempts >= 6)
        {
            AdvanceShoreCandidate(now, evictIfCached: candidate.FromCache);
            return;
        }

        if (!castFacingApplied)
        {
            candidateWaterRotation ??= candidate.PreferredRotation ?? ResolveBestWaterFacingRotation(player.Position, targetWaterCenter);
            var facing = ComputeWaterFacingFromBase(candidateWaterRotation.Value, castAngleAttempts);
            FaceDirection(player, facing);
            castFacingApplied   = true;
            castFacingAppliedAt = now;
            return;
        }

        if (now - castFacingAppliedAt < 250)
            return;

        if (!IsActionReady(AutoFishSolver.ACTION_CAST))
        {
            castAngleAttempts++;
            castFacingApplied = false;
            lastCastAttemptAt = 0;
            nextActionAt      = now + 120;
            return;
        }

        if (UseFishingAction(AutoFishSolver.ACTION_CAST))
        {
            castAngleAttempts++;
            castFacingApplied = false;
            lastCastAttemptAt = now;
            castStartedAt     = now;
            nextActionAt      = now + 400;
            SnapshotSpotFishInventory(targetSpotID);
        }
        else
        {
            castAngleAttempts++;
            castFacingApplied = false;
            lastCastAttemptAt = 0;
            nextActionAt      = now + 350;
        }
    }

    private void AdvanceShoreCandidate(long now, bool evictIfCached)
    {
        if (evictIfCached)
            EvictCachedSpot(targetSpotID);

        candidateIndex++;
        arrivedAtCandidate  = false;
        navDispatched       = false;
        navFailAttempts     = 0;
        dismountRejectCount = 0;
        castAngleAttempts      = 0;
        castFacingApplied      = false;
        candidateWaterRotation = null;
        lastCastAttemptAt      = 0;
        navMoveAnchorAt        = 0;
        nextActionAt           = now + 400;
    }

    private bool IsNavMovementStalled(Vector3 currentPos, long now)
    {
        if (navMoveAnchorAt == 0 || Vector3.DistanceSquared(currentPos, navMoveAnchorPos) >= 0.45f * 0.45f)
        {
            navMoveAnchorPos = currentPos;
            navMoveAnchorAt  = now;
            return false;
        }

        return now - navMoveAnchorAt >= NAV_MOVE_STALL_TIMEOUT_MS;
    }

    private bool EnsureMountedForTravel(IPlayerCharacter player, bool canFly, long now)
    {
        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.InFlight])
        {
            mountAttempts   = 0;
            takeoffAttempts = 0;
            return false;
        }

        if (!condition.IsOnMount)
        {
            if (AutoMount.IsMountCast(player) || condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71])
                return true;

            if (now < nextMountActionAt)
                return true;

            if (mountAttempts < 3)
            {
                autoMount.TryMountForNavigation(useRoulette: mountAttempts > 0);
                mountAttempts++;
                nextMountActionAt = now + 1_100;
                return true;
            }

            return false;
        }

        if (canFly && !condition[ConditionFlag.InFlight] && takeoffAttempts < 3)
        {
            if (now < nextMountActionAt)
                return true;

            autoMount.JumpForNavigation();
            takeoffAttempts++;
            nextMountActionAt = now + 650;
            return true;
        }

        return false;
    }

    private void TickManualAssist()
    {
        var player = DalamudServices.ObjectTable.LocalPlayer;
        var handler = GetFishingHandler();
        if (player is null || handler == null)
            return;

        EnsureManualSpotResolved(player);
        statusText = OmniLoc.Get(this, "Feature.AutoFish.StatusManualAssist");
        TickFishingSolver(player, handler, Environment.TickCount64, manualMode: true);
    }

    private void ObserveManualFishingState()
    {
        var player = DalamudServices.ObjectTable.LocalPlayer;
        var handler = GetFishingHandler();
        if (player is null || handler == null)
            return;

        EnsureManualSpotResolved(player);
        ObserveStateTransition(handler->State, handler, Environment.TickCount64);
    }

    private void EnsureManualSpotResolved(IPlayerCharacter player)
    {
        var territoryID = DalamudServices.ClientState.TerritoryType;
        if (manualSpotTerritoryID == territoryID &&
            manualSpotID != 0 &&
            Vector3.DistanceSquared(manualSpotResolvedPos, player.Position) < 16f)
            return;

        manualSpotTerritoryID = territoryID;
        manualSpotResolvedPos = player.Position;
        if (TryResolveNearestFishingSpot(territoryID, player.Position, out var spotID, out var spotName))
        {
            manualSpotID   = spotID;
            manualSpotName = spotName;
        }
        else
        {
            manualSpotID   = 0;
            manualSpotName = string.Empty;
        }
    }

    private void ResetManualObservation()
    {
        lastFishingState       = FishingState.None;
        currentBiteTug         = FishTug.Unknown;
        currentBiteAt          = 0;
        castStartedAt          = 0;
        lastCaughtItemID       = 0;
        consecutiveSlips       = 0;
        lureStacksThisCast     = 0;
        hookDispatchedThisBite = false;
        wasHookingOrBite       = false;
        manualSpotID           = 0;
        manualSpotName         = string.Empty;
        manualSpotTerritoryID  = 0;
        Volatile.Write(ref guaranteedBiteFlag, 0);
        spotFishInventory.Clear();
    }

    private void TickFishingSolver(IPlayerCharacter player, FishingEventHandler* handler, long now, bool manualMode)
    {
        var state = handler->State;
        ObserveStateTransition(state, handler, now);

        // 每次重新回到待抛状态时检查背包空位与当前鱼饵库存并在耗尽时自动切备用有效饵
        if (!manualMode && state is FishingState.PoleReady or FishingState.None)
        {
            var freeSlots = GetEmptyBagSlots();
            if (guideMode && freeSlots < GUIDE_MID_SESSION_DISCARD_SLOTS &&
                BeginGuideDiscardPass(protectedItemID: targetItemID, midSession: true))
                return;

            if (freeSlots < MIN_EMPTY_BAG_SLOTS)
            {
                Stop(OmniLoc.Get(this, "Feature.AutoFish.BagFull"));
                return;
            }

            if (!EnsureBestBaitEquipped(now))
                return;
        }

        // 长时间无任何钓鱼状态流转时原地收线重抛；仅在尚未成功开竿时才切换候选岸点，避免已就位后误触发爬坡寻路。
        if (!manualMode && state == FishingState.LineInWater && now - lastProgressAt > FISHING_STALL_TIMEOUT_MS)
        {
            RecoverStalledCastInPlace(now);
            lastProgressAt = now;
            return;
        }

        if (state == FishingState.Bite)
        {
            if (hookDispatchedThisBite)
                return;
            if (currentBiteTug == FishTug.Unknown && biteEnteredAt > 0 && now - biteEnteredAt < BITE_TUG_GRACE_MS)
                return;
            if (lastHookSentAt > 0 && now - lastHookSentAt < 120)
                return;
        }
        else if (now < nextActionAt)
        {
            return;
        }

        var solverState = BuildSolverState(player, handler, state, now, manualMode);
        var decision = AutoFishSolver.Decide(in solverState);

        switch (decision.Kind)
        {
            case FishSolverActionKind.Wait:
                if (!manualMode)
                {
                    if (decision.Reason == "hold_collectable_for_window")
                        statusText = string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusHoldCollectable"), targetItemName, FormatSeconds(currentWindowStatus.StartsInSeconds));
                    else if (decision.Phase == FishExecutionPhase.WaitWindow)
                        statusText = FormatWindowWaitStatus();
                }
                return;

            case FishSolverActionKind.TriggerAwarenessReset:
                BeginAwarenessReset(player, now);
                return;

            case FishSolverActionKind.QuitAndReposition:
                consecutiveSlips = 0;
                if (manualMode)
                {
                    TryQuitFishing();
                    nextActionAt = now + 900;
                }
                else
                {
                    RecoverStalledCastInPlace(now);
                }
                return;

            case FishSolverActionKind.SelectSwimbait:
                FishingCommand.SwimBait(decision.ActionOrItemID);
                nextActionAt = now + BAIT_CHANGE_SETTLE_MS;
                return;

            case FishSolverActionKind.ConfirmCollectable:
                if (TryConfirmCollectableDialog(decision.ActionOrItemID != 0))
                    nextActionAt = now + 450;
                else
                    nextActionAt = now + 200;
                return;

            case FishSolverActionKind.UseItem:
                if (decision.Reason == "eat_gathering_food")
                {
                    if (DalamudServices.Condition[ConditionFlag.Fishing])
                    {
                        TryQuitFishing();
                        nextActionAt = now + 800;
                        return;
                    }

                    statusText   = string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusEatingFood"), targetItemName);
                    nextActionAt = now + (TryEatFoodItem(decision.ActionOrItemID) ? 1_600 : 500);
                    return;
                }

                if (TryUseCordial(decision.ActionOrItemID))
                    nextActionAt = now + 1_200;
                else
                    nextActionAt = now + 450;
                return;

            case FishSolverActionKind.UseAction:
                ExecuteSolverAction(decision.ActionOrItemID, state, now);
                return;
        }
    }

    private void ObserveStateTransition(FishingState current, FishingEventHandler* handler, long now)
    {
        if (current == lastFishingState)
            return;

        lastProgressAt = now;

        if (current is FishingState.CastingOut or FishingState.LineInWater)
        {
            if (lastFishingState is not (FishingState.CastingOut or FishingState.LineInWater))
            {
                castStartedAt          = now;
                currentBiteTug         = FishTug.Unknown;
                biteEnteredAt          = 0;
                hookDispatchedThisBite = false;
                lureStacksThisCast     = 0;
                wasHookingOrBite       = false;
                Volatile.Write(ref guaranteedBiteFlag, 0);
                SnapshotSpotFishInventory(targetSpotID != 0 ? targetSpotID : manualSpotID);
            }
        }
        else if (current == FishingState.Bite)
        {
            wasHookingOrBite       = true;
            biteEnteredAt          = now;
            hookDispatchedThisBite = false;
            if (now - currentBiteAt > 3_000)
                currentBiteTug = FishTug.Unknown;
        }
        else if (current == FishingState.Hooking)
        {
            wasHookingOrBite = true;
        }
        else if (current == FishingState.PoleReady && wasHookingOrBite)
        {
            wasHookingOrBite       = false;
            biteEnteredAt          = 0;
            hookDispatchedThisBite = false;
            Volatile.Write(ref guaranteedBiteFlag, 0);
            var (caught, delta) = DetectCaughtFishFromDelta();
            if (caught != 0)
            {
                lastCaughtItemID = caught;
                consecutiveSlips = 0;
                if (guideMode)
                    guideCaughtFishIDs?.Add(caught);
                if (targetCatalogEntry is { RequiresPredators: true } && delta > 0)
                {
                    for (var i = 0; i < targetCatalogEntry.Predators.Length; i++)
                    {
                        if (targetCatalogEntry.Predators[i].FishItemID == caught)
                        {
                            predatorCaughtCounts[caught] = predatorCaughtCounts.GetValueOrDefault(caught) + delta;
                            break;
                        }
                    }
                }
            }
            else if (lastFishingState == FishingState.Hooking)
            {
                // 已执行提钩但无收获 -> 脱钩/逃脱计数
                lastCaughtItemID = 0;
                consecutiveSlips++;
            }
            else
            {
                // 主动放竿跳过错竿型杂鱼不算脱钩
                lastCaughtItemID = 0;
            }
        }

        lastFishingState = current;
        _ = handler;
    }

    private void RecoverStalledCastInPlace(long now)
    {
        if (hasCastThisSession)
        {
            if (UseFishingAction(AutoFishSolver.ACTION_REST))
            {
                nextActionAt = now + 1_200;
                return;
            }

            TryQuitFishing();
            arrivedAtCandidate = true;
            castAngleAttempts  = 0;
            castFacingApplied  = false;
            lastCastAttemptAt  = 0;
            nextActionAt       = now + 900;
            return;
        }

        TryQuitFishing();
        AdvanceShoreCandidate(now, evictIfCached: false);
        nextActionAt = now + 900;
    }

    private void ExecuteSolverAction(uint actionID, FishingState state, long now)
    {
        var executed = UseFishingAction(actionID);
        if (!executed)
        {
            if (state == FishingState.Bite)
                lastHookSentAt = now;
            nextActionAt = now + 250;
            return;
        }

        if (state == FishingState.Bite)
        {
            hookDispatchedThisBite = true;
            lastHookSentAt         = now;
            nextActionAt           = now + BITE_HOOK_DEBOUNCE_MS;
            return;
        }

        if (actionID is AutoFishSolver.ACTION_AMBITIOUS_LURE or AutoFishSolver.ACTION_MODEST_LURE)
        {
            lureStacksThisCast++;
            nextActionAt = now + 1_400;
            return;
        }

        if (actionID is AutoFishSolver.ACTION_CAST or AutoFishSolver.ACTION_MOOCH or AutoFishSolver.ACTION_MOOCH2)
        {
            castStartedAt = now;
            nextActionAt  = now + 800;
            return;
        }

        nextActionAt = now + ACTION_COOLDOWN_MS;
    }

    private FishSolverState BuildSolverState
    (
        IPlayerCharacter     player,
        FishingEventHandler* handler,
        FishingState         state,
        long                 now,
        bool                 manualMode
    )
    {
        var stage = state switch
        {
            FishingState.None                  => FishSolverStage.Idle,
            FishingState.PoleReady             => FishSolverStage.PoleReady,
            FishingState.CastingOut            => FishSolverStage.CastingOut,
            FishingState.LineInWater           => FishSolverStage.LineInWater,
            FishingState.Bite                  => FishSolverStage.Bite,
            FishingState.Hooking               => FishSolverStage.Hooking,
            FishingState.ConfirmingCollectable => FishSolverStage.ConfirmingCollectable,
            _                                  => FishSolverStage.Busy
        };

        byte anglersArt = 0;
        bool hasIntuition = false, hasIdentical = false, hasSlap = false, hasChum = false, hasPatience = false;
        bool hasSnagging = false, hasCollect = false, hasMakeshift = false, hasPrize = false;

        foreach (var status in player.StatusList)
        {
            switch (status.StatusID)
            {
                case AutoFishSolver.STATUS_FISHERS_INTUITION:
                    hasIntuition = true;
                    break;
                case AutoFishSolver.STATUS_ANGLERS_ART:
                    anglersArt = (byte)Math.Clamp((int)status.Param, 0, 10);
                    break;
                case AutoFishSolver.STATUS_IDENTICAL_CAST:
                    hasIdentical = true;
                    break;
                case AutoFishSolver.STATUS_SURFACE_SLAP:
                    hasSlap = true;
                    break;
                case AutoFishSolver.STATUS_CHUM:
                    hasChum = true;
                    break;
                case AutoFishSolver.STATUS_ANGLERS_FORTUNE:
                    hasPatience = true;
                    break;
                case AutoFishSolver.STATUS_SNAGGING:
                    hasSnagging = true;
                    break;
                case AutoFishSolver.STATUS_COLLECTORS_GLOVE:
                    hasCollect = true;
                    break;
                case AutoFishSolver.STATUS_MAKESHIFT_BAIT:
                    hasMakeshift = true;
                    break;
                case AutoFishSolver.STATUS_PRIZE_CATCH:
                    hasPrize = true;
                    break;
            }
        }

        var isMoochCast = (handler->CurrentCastBaitFlags & (FishingBaitFlags.Mooch | FishingBaitFlags.Swimbait)) != 0;
        var isHuntingPredator = !manualMode && activeGoalFishID != 0 && activeGoalFishID != targetItemID && !hasIntuition;
        var remainingPredator = 0;
        FishCatalogEntry? activeStep = null;

        if (!manualMode)
        {
            if (isHuntingPredator)
            {
                OmniFishCatalog.TryGet(activeGoalFishID, out var predEntry);
                if (targetCatalogEntry is not null)
                {
                    for (var i = 0; i < targetCatalogEntry.Predators.Length; i++)
                    {
                        var pred = targetCatalogEntry.Predators[i];
                        if (pred.FishItemID == activeGoalFishID)
                        {
                            remainingPredator = Math.Max(1, pred.RequiredCount - predatorCaughtCounts.GetValueOrDefault(activeGoalFishID));
                            break;
                        }
                    }
                }

                if (predEntry is { RequiresMooch: true } && !isMoochCast)
                {
                    var chain = predEntry.GetMoochChainForSpot(targetSpotID);
                    activeStep = chain.Length > 0 && OmniFishCatalog.TryGet(chain[0], out var starter) ? starter : predEntry;
                }
                else
                {
                    activeStep = predEntry;
                }
            }
            else if (targetCatalogEntry is not null)
            {
                if (targetCatalogEntry.RequiresMooch && !isMoochCast)
                {
                    var chain = targetCatalogEntry.GetMoochChainForSpot(targetSpotID);
                    activeStep = chain.Length > 0 && OmniFishCatalog.TryGet(chain[0], out var starter)
                        ? starter
                        : targetCatalogEntry;
                }
                else
                {
                    activeStep = targetCatalogEntry;
                }
            }
        }

        var (cordialID, cordialGP, cordialReady) = FindBestAvailableCordial();
        var elapsedSec = castStartedAt > 0 && now >= castStartedAt ? (now - castStartedAt) / 1000f : 0f;
        var remaining = manualMode ? 1 : Math.Max(1, targetDeltaQuantity - CollectedCount);
        var lastBiteRate = !manualMode && lastCaughtItemID != 0 &&
                           OmniFishCatalog.TryGetEmpiricalBiteRate(targetSpotID, activeBaitID, lastCaughtItemID, out var r)
            ? r
            : 0f;

        var swimbaits = handler->SwimBaitItemIds;
        var sb0 = swimbaits.Length > 0 ? swimbaits[0] : 0u;
        var sb1 = swimbaits.Length > 1 ? swimbaits[1] : 0u;
        var sb2 = swimbaits.Length > 2 ? swimbaits[2] : 0u;

        var skills = new FishSkillAvailability(
            CanIdenticalCastAction: IsActionReady(AutoFishSolver.ACTION_IDENTICAL_CAST),
            CanSurfaceSlapAction: IsActionReady(AutoFishSolver.ACTION_SURFACE_SLAP),
            CanChum: IsActionReady(AutoFishSolver.ACTION_CHUM),
            CanThaliaksFavor: IsActionReady(AutoFishSolver.ACTION_THALIAKS_FAVOR),
            CanDoubleHook: IsActionReady(AutoFishSolver.ACTION_DOUBLE_HOOK),
            CanTripleHook: IsActionReady(AutoFishSolver.ACTION_TRIPLE_HOOK),
            CanPrecisionHookset: IsActionReady(AutoFishSolver.ACTION_PRECISION_HS),
            CanPowerfulHookset: IsActionReady(AutoFishSolver.ACTION_POWERFUL_HS),
            CanPatience: IsActionReady(AutoFishSolver.ACTION_PATIENCE),
            CanPatience2: IsActionReady(AutoFishSolver.ACTION_PATIENCE2),
            CanMooch: IsActionReady(AutoFishSolver.ACTION_MOOCH),
            CanMooch2: IsActionReady(AutoFishSolver.ACTION_MOOCH2),
            CanMakeshiftBait: IsActionReady(AutoFishSolver.ACTION_MAKESHIFT_BAIT),
            CanPrizeCatch: IsActionReady(AutoFishSolver.ACTION_PRIZE_CATCH),
            CanSnagging: IsActionReady(AutoFishSolver.ACTION_SNAGGING),
            CanCollectorsGlove: IsActionReady(AutoFishSolver.ACTION_COLLECTORS_GLOVE),
            CanRest: IsActionReady(AutoFishSolver.ACTION_REST),
            CanAmbitiousLure: IsActionReady(AutoFishSolver.ACTION_AMBITIOUS_LURE),
            CanModestLure: IsActionReady(AutoFishSolver.ACTION_MODEST_LURE),
            CanSparefulHand: IsActionReady(AutoFishSolver.ACTION_SPAREFUL_HAND));

        var options = new FishSolverOptions(
            UseCordials: config.UseCordials,
            UseOptimalBuffs: config.UseOptimalBuffs,
            UseEarlyRest: config.UseEarlyRest,
            UseLureSkills: config.UseLureSkills,
            AutoConfirmCollectable: config.AutoConfirmCollectable,
            UseSwimbait: config.UseSwimbait,
            WaitForWindow: config.WaitForWindow,
            UseCollectablePrepHold: config.UseCollectablePrepHold,
            AutoEatFood: config.AutoEatFood);

        var currentGathering = !manualMode && config.AutoEatFood && targetCatalogEntry is { MinGathering: > 0 }
            ? ReadCurrentGathering()
            : 0;
        var activeFoodBonus = 0;
        var hasGatheringFood = currentGathering > 0 && HasActiveGatheringFood(player, out activeFoodBonus);
        var bestFoodID = currentGathering > 0 && !hasGatheringFood && targetCatalogEntry is not null
            ? FindBestOwnedGatheringFood(currentGathering, targetCatalogEntry.MinGathering, activeFoodBonus)
            : 0u;
        var isWindowOpen = manualMode || !config.WaitForWindow || targetCatalogEntry is not { HasWindowRestriction: true } || currentWindowStatus.IsOpenNow;
        var isLastPredator = !manualMode && isHuntingPredator && IsLastPredatorBeforeIntuition();
        var canHoldLastPredator = isLastPredator && DoesFishSupportCollectable(activeGoalFishID);
        var hasGuaranteedBite = Volatile.Read(ref guaranteedBiteFlag) != 0;

        return new FishSolverState(
            Stage: stage,
            CurrentGP: player.CurrentGp,
            MaxGP: player.MaxGp,
            AnglersArtStacks: anglersArt,
            HasIdenticalCast: hasIdentical,
            HasSurfaceSlap: hasSlap,
            HasChum: hasChum,
            HasPatience: hasPatience,
            HasSnagging: hasSnagging,
            HasCollectorsGlove: hasCollect,
            HasMakeshiftBait: hasMakeshift,
            HasPrizeCatch: hasPrize,
            LureStacksApplied: lureStacksThisCast,
            CanMoochPrevious: handler->CanMoochPreviousCatch,
            CanMooch2Previous: handler->CanMooch2PreviousCatch,
            CanIdenticalCastPrevious: handler->CanIdenticalCastPreviousCatch,
            CanSurfaceSlapPrevious: handler->CanSurfaceSlapPreviousCatch,
            IsMoochCast: isMoochCast,
            TargetFish: manualMode ? null : targetCatalogEntry,
            ActiveStepFish: activeStep,
            Competition: manualMode ? default : activeCompetition,
            RemainingTargetCount: remaining,
            LastCaughtItemID: lastCaughtItemID,
            ConsecutiveSlips: consecutiveSlips,
            ElapsedCastSec: elapsedSec,
            BiteTug: currentBiteTug,
            BestCordialItemID: cordialID,
            BestCordialRestoreGP: cordialGP,
            IsCordialReady: cordialReady,
            Skills: skills,
            Options: options,
            HasFishersIntuition: hasIntuition,
            IsHuntingPredator: isHuntingPredator,
            RemainingPredatorCount: remainingPredator,
            SwimBaitSlot0: sb0,
            SwimBaitSlot1: sb1,
            SwimBaitSlot2: sb2,
            SelectedSwimBaitSlot: handler->CurrentSelectedSwimBait,
            LastCaughtBiteRate: lastBiteRate,
            HasGuaranteedBite: hasGuaranteedBite,
            IsWindowOpen: isWindowOpen,
            WindowStartsInSec: isWindowOpen ? 0 : currentWindowStatus.StartsInSeconds,
            WindowEndsInSec: isWindowOpen ? currentWindowStatus.EndsInSeconds : 0,
            CurrentGathering: currentGathering,
            BestFoodItemID: bestFoodID,
            HasGatheringFood: hasGatheringFood,
            AwarenessLevel: manualMode ? FishAwarenessLevel.None : CurrentAwarenessLevel,
            IsLastPredatorBeforeIntuition: isLastPredator,
            CanHoldLastPredatorCollectable: canHoldLastPredator);
    }

    private void RefreshFishingWindow(long now, bool force = false)
    {
        if (targetCatalogEntry is not { HasWindowRestriction: true })
        {
            currentWindowStatus = new FishingWindowStatus(true, true, 0, 4200, targetSpotID);
            return;
        }

        if (!force && now - lastWindowEvalAt < WINDOW_EVAL_INTERVAL_MS)
            return;

        lastWindowEvalAt    = now;
        currentWindowStatus = OmniFishCatalog.EvaluateWindow(
            targetCatalogEntry,
            targetSpotID,
            EorzeaWeatherCalculator.GetCurrentUnixSeconds());
    }

    private void UpdateWindowWaitingFlag()
    {
        if (!config.WaitForWindow || targetCatalogEntry is not { HasWindowRestriction: true } || currentWindowStatus.IsOpenNow)
        {
            isWaitingForWindow = false;
            return;
        }

        var startsIn = currentWindowStatus.StartsInSeconds;
        var hasPrepOpportunity = startsIn is > 0 and <= AutoFishSolver.PRE_WINDOW_PREP_LEAD_SEC &&
                                 (targetCatalogEntry.RequiresPredators ||
                                  targetCatalogEntry.RequiresMooch ||
                                  (startsIn <= AutoFishSolver.PRE_WINDOW_SLAP_LEAD_SEC && activeCompetition.TotalFishOnBait >= 2));

        isWaitingForWindow = !hasPrepOpportunity;
        if (!isWaitingForWindow && startsIn > 0)
            statusText = string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusPreWindowPrep"), targetItemName, FormatSeconds(startsIn));
    }

    private bool IsLastPredatorBeforeIntuition()
    {
        if (targetCatalogEntry is not { RequiresPredators: true })
            return false;

        var totalRemaining = 0;
        for (var i = 0; i < targetCatalogEntry.Predators.Length; i++)
        {
            var pred = targetCatalogEntry.Predators[i];
            var rem = pred.RequiredCount - predatorCaughtCounts.GetValueOrDefault(pred.FishItemID);
            if (rem > 0)
                totalRemaining += rem;
        }

        return totalRemaining == 1;
    }

    private bool TryEatGatheringFoodIfNeeded(IPlayerCharacter player, long now)
    {
        if (!config.AutoEatFood || targetCatalogEntry is not { MinGathering: > 0 })
            return false;

        var currentGathering = ReadCurrentGathering();
        if (currentGathering <= 0 || currentGathering >= targetCatalogEntry.MinGathering)
            return false;

        if (HasActiveGatheringFood(player, out var activeBonus))
            return false;

        var foodID = FindBestOwnedGatheringFood(currentGathering, targetCatalogEntry.MinGathering, activeBonus);
        if (foodID == 0)
            return false;

        if (now < nextActionAt)
            return true;

        statusText   = string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusEatingFood"), targetItemName);
        nextActionAt = now + (TryEatFoodItem(foodID) ? 1_600 : 500);
        return true;
    }

    private string FormatWindowWaitStatus()
    {
        var remainText = currentWindowStatus.HasWindow && currentWindowStatus.StartsInSeconds > 0
            ? FormatSeconds(currentWindowStatus.StartsInSeconds)
            : "--:--";
        return string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusWaitingWindow"), targetItemName, remainText);
    }

    private static string FormatSeconds(long seconds)
    {
        if (seconds <= 0)
            return "00:00";

        var mins = seconds / 60;
        var secs = seconds % 60;
        return mins >= 60 ? $"{mins / 60}h{mins % 60:00}m" : $"{mins:00}:{secs:00}";
    }

    private void ClearTransientCastExpectations()
    {
        lastCaughtItemID   = 0;
        consecutiveSlips   = 0;
        lureStacksThisCast = 0;
        Volatile.Write(ref guaranteedBiteFlag, 0);
    }

    private bool EnsureBestBaitEquipped(long now)
    {
        var inv = InventoryManager.Instance();
        var ps = PlayerState.Instance();
        if (inv == null || ps == null)
            return false;

        // 若已选中有效的游动饵槽位，则保持游动饵而不被常规鱼饵覆盖。
        var handler = GetFishingHandler();
        if (config.UseSwimbait && handler != null && handler->CurrentSelectedSwimBait >= 0)
            return true;

        var goalFishID = activeGoalFishID != 0 ? activeGoalFishID : targetItemID;
        if (activeBaitID == 0 || inv->GetInventoryItemCount(activeBaitID) <= 0)
        {
            var nextBait = OmniFishCatalog.PickBestOwnedBait(goalFishID, targetSpotID);
            if (nextBait == 0)
            {
                Stop(OmniLoc.Get(this, "Feature.AutoFish.NoBait"));
                return false;
            }

            activeBaitID      = nextBait;
            activeCompetition = OmniFishCatalog.AnalyzeSpotCompetition(targetSpotID, goalFishID, activeBaitID);
        }

        if (ps->FishingBait == activeBaitID)
        {
            baitChangeAttempts = 0;
            return true;
        }

        if (now < nextActionAt)
            return false;

        if (++baitChangeAttempts >= 3 && DalamudServices.Condition[ConditionFlag.Fishing])
        {
            // 持竿待抛态若直切鱼饵未生效，先原地收竿再切饵并立即原地续抛，避免停滞。
            baitChangeAttempts = 0;
            TryQuitFishing();
            arrivedAtCandidate = true;
            castAngleAttempts  = 0;
            castFacingApplied  = false;
            nextActionAt       = now + 700;
            return false;
        }

        FishingCommand.ChangeBait(activeBaitID);
        nextActionAt = now + BAIT_CHANGE_SETTLE_MS;
        return false;
    }

    private void SnapshotSpotFishInventory(uint spotID)
    {
        spotFishInventory.Clear();
        var inv = InventoryManager.Instance();
        if (inv == null)
            return;

        void Track(uint id)
        {
            if (id != 0 && !spotFishInventory.ContainsKey(id))
                spotFishInventory[id] = inv->GetInventoryItemCount(id) + inv->GetInventoryItemCount(id, isHq: true);
        }

        Track(targetItemID);
        if (targetCatalogEntry is { RequiresPredators: true })
        {
            for (var i = 0; i < targetCatalogEntry.Predators.Length; i++)
                Track(targetCatalogEntry.Predators[i].FishItemID);
        }

        if (spotID != 0 && LuminaGetter.TryGetRow<FishingSpot>(spotID, out var spot))
        {
            foreach (var itemRef in spot.Item)
                Track(itemRef.RowId);
        }
    }

    private (uint ItemID, int Delta) DetectCaughtFishFromDelta()
    {
        var inv = InventoryManager.Instance();
        if (inv == null)
            return (0, 0);

        uint caughtID = 0;
        var caughtDelta = 0;
        var keys = spotFishInventory.Keys.ToArray();
        for (var i = 0; i < keys.Length; i++)
        {
            var id = keys[i];
            var cur = inv->GetInventoryItemCount(id) + inv->GetInventoryItemCount(id, isHq: true);
            var delta = cur - spotFishInventory[id];
            if (delta > 0)
            {
                caughtID              = id;
                caughtDelta           = delta;
                spotFishInventory[id] = cur;
            }
            else if (cur != spotFishInventory[id])
            {
                spotFishInventory[id] = cur;
            }
        }

        return (caughtID, caughtDelta);
    }

    private static (uint ItemID, uint RestoreGP, bool Ready) FindBestAvailableCordial()
    {
        var inv = InventoryManager.Instance();
        var mgr = ActionManager.Instance();
        if (inv == null || mgr == null)
            return (0, 0, false);

        var detail = mgr->GetRecastGroupDetail((int)CORDIAL_RECAST_GROUP);
        var ready = detail == null || !detail->IsActive || detail->Elapsed >= detail->Total;

        for (var i = 0; i < Cordials.Length; i++)
        {
            var (rawID, gp) = Cordials[i];
            var baseID = rawID % 1_000_000u;
            var isHQ = rawID >= 1_000_000u;
            if (inv->GetInventoryItemCount(baseID, isHq: isHQ) > 0)
                return (rawID, gp, ready);
        }

        return (0, 0, false);
    }

    private static bool TryUseCordial(uint itemID)
    {
        var ctx = AgentInventoryContext.Instance();
        if (ctx == null || itemID == 0)
            return false;

        ctx->UseItem(itemID);
        return true;
    }

    private static bool IsActionReady(uint actionID)
    {
        var mgr = ActionManager.Instance();
        if (mgr == null)
            return false;

        var adjusted = mgr->GetAdjustedActionId(actionID);
        return mgr->GetActionStatus(ActionType.Action, adjusted) == 0;
    }

    private static bool UseFishingAction(uint actionID)
    {
        var mgr = ActionManager.Instance();
        if (mgr == null)
            return false;

        var adjusted = mgr->GetAdjustedActionId(actionID);
        if (mgr->GetActionStatus(ActionType.Action, adjusted) != 0)
            return false;

        return mgr->UseAction(ActionType.Action, adjusted);
    }

    private static void TryQuitFishing()
    {
        var mgr = ActionManager.Instance();
        if (mgr != null && mgr->GetActionStatus(ActionType.Action, AutoFishSolver.ACTION_QUIT) == 0)
            mgr->UseAction(ActionType.Action, AutoFishSolver.ACTION_QUIT);
        else
            FishingCommand.Quit();
    }

    private static FishingEventHandler* GetFishingHandler()
    {
        var ef = EventFramework.Instance();
        return ef == null ? null : ef->EventHandlerModule.FishingEventHandler;
    }

    private static float ComputeWaterFacingFromBase(float baseRot, int attemptIndex)
    {
        ReadOnlySpan<float> offsets = [0f, 0.45f, -0.45f, 1.05f, -1.05f, MathF.PI];
        var rot = baseRot + offsets[attemptIndex % offsets.Length];
        while (rot > MathF.PI) rot -= MathF.Tau;
        while (rot < -MathF.PI) rot += MathF.Tau;
        return rot;
    }

    private static float ComputeWaterFacingRotation(Vector3 playerPos, Vector3 waterCenter, int attemptIndex)
    {
        var baseRot = ResolveBestWaterFacingRotation(playerPos, waterCenter);
        return ComputeWaterFacingFromBase(baseRot, attemptIndex);
    }

    private static void FaceDirection(IPlayerCharacter player, float rotation)
    {
        var raw = GameControl.GetLocalPlayer();
        if (raw != null)
            raw->SetRotation(rotation);

        new PositionUpdatePacket(rotation, player.Position).Send();
    }

    private void ResetRuntimeState()
    {
        isRunning             = false;
        guideMode             = false;
        waitingForQuit        = false;
        isWaitingForWindow    = false;
        CancelGuideDiscardPass();
        targetItemID          = 0;
        targetItemName        = string.Empty;
        targetSpotID          = 0;
        targetTerritoryID     = 0;
        targetWaterCenter     = Vector3.Zero;
        targetSpotRadius      = 18f;
        baselineCount         = 0;
        targetDeltaQuantity   = 0;
        targetCatalogEntry    = null;
        activeGoalFishID      = 0;
        activeBaitID          = 0;
        activeCompetition     = default;
        wasInIntuition        = false;
        currentWindowStatus   = default;
        lastWindowEvalAt      = 0;
        Volatile.Write(ref guaranteedBiteFlag, 0);
        approachedSpotArea    = false;
        approachTarget        = Vector3.Zero;
        shoreCandidatesBuilt  = false;
        shoreBuildRetries     = 0;
        nextShoreBuildRetryAt = 0;
        hasCastThisSession    = false;
        shoreCandidates.Clear();
        spotFishInventory.Clear();
        predatorCaughtCounts.Clear();
        ResetAwarenessState();
        candidateIndex        = 0;
        arrivedAtCandidate    = false;
        navDispatched         = false;
        navFailAttempts       = 0;
        dismountRejectCount   = 0;
        castAngleAttempts      = 0;
        castFacingApplied      = false;
        castFacingAppliedAt    = 0;
        lastCastAttemptAt      = 0;
        candidateWaterRotation = null;
        navMoveAnchorPos       = Vector3.Zero;
        navMoveAnchorAt        = 0;
        baitChangeAttempts     = 0;
        spotCachedThisSession  = false;
        teleportDispatched     = false;
        teleportAttempts       = 0;
        mountAttempts          = 0;
        takeoffAttempts        = 0;
        lastFishingState       = FishingState.None;
        currentBiteTug         = FishTug.Unknown;
        currentBiteAt          = 0;
        biteEnteredAt          = 0;
        castStartedAt         = 0;
        lastHookSentAt        = 0;
        nextActionAt          = 0;
        lastProgressAt        = 0;
        lureStacksThisCast    = 0;
        lastCaughtItemID      = 0;
        consecutiveSlips      = 0;
        hookDispatchedThisBite = false;
        wasHookingOrBite      = false;
        manualSpotID          = 0;
        manualSpotName        = string.Empty;
        manualSpotTerritoryID = 0;
        navWaiter.Reset();
    }
}
