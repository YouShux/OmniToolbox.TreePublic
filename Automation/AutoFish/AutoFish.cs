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
        public bool                                    DebugLogging               { get; set; }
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
            ["Feature.AutoFish.DebugLogging"]                    = "Feature.AutoFish.DebugLogging",
            ["Feature.AutoFish.DebugLogging.Help"]               = "Feature.AutoFish.DebugLogging.Help",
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
            ["Feature.AutoFish.Disabled"]                        = "Feature.AutoFish.Disabled",
            ["Feature.AutoLogCompletion.Prereq.GatheringInsufficient"]  = "Feature.AutoLogCompletion.Prereq.GatheringInsufficient",
            ["Feature.AutoLogCompletion.Prereq.PerceptionInsufficient"] = "Feature.AutoLogCompletion.Prereq.PerceptionInsufficient"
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
    private bool                statsVerifiedOnFisher;
    private uint                currentCastBaitOrMoochID;
    private uint                lastCompletedCastBaitID;
    private int                 lastHookPredictedYield = 1;
    private (uint SpotID, uint FishID, uint BaitID, bool Intuition, long Bucket) competitionCacheKey;
    private SpotCompetitionInfo cachedStepCompetition;
    private string              lastDebugDecisionKey = string.Empty;

    // 寻路与站位状态
    private bool             approachedSpotArea;
    private Vector3          approachTarget;
    private bool             shoreCandidatesBuilt;
    private int              shoreBuildRetries;
    private long             nextShoreBuildRetryAt;
    private bool             hasCastThisSession;
    private Vector3          provenCastPosition;
    private bool             shoreStepAttempted;
    private long             nextMidFlightProbeAt;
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
    private bool         hookedThisCast;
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

    public bool DebugLogging => config.DebugLogging;

    public bool IsWaitingForFishingWindow => isRunning && isWaitingForWindow;

    public uint CurrentTargetItemID => isRunning ? targetItemID : 0u;

    public uint CurrentSpotID => isRunning ? targetSpotID : 0u;

    public bool HasCastInCurrentSession => isRunning && hasCastThisSession;

    public string LastShoreDiagnostic => lastShoreDiagnostic;

    public bool IsBusyInBiteOrIntuition
    {
        get
        {
            var handler = GetFishingHandler();
            if (!isRunning || !IsInFishingStance(handler))
                return false;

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

    public static bool IsItemAlwaysCollectable(uint fishItemID) =>
        fishItemID != 0 &&
        LuminaGetter.TryGetRow<Item>(fishItemID, out var item) &&
        item.AlwaysCollectable;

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

        if (OmniFishCatalog.TryGet(itemID, out var startCatalog) &&
            !ValidateFisherStatsOrFormatError(startCatalog, out error))
        {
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
        targetSpotRadius    = Math.Clamp(spotRadius, 20f, 560f);
        targetDeltaQuantity = Math.Max(1, quantity);
        baselineCount       = GameUIHelper.GetOwnedItemCount(itemID);
        targetCatalogEntry  = OmniFishCatalog.TryGet(itemID, out var entry) ? entry : null;
        activeGoalFishID    = ResolveBestPredatorOrTargetID(itemID, targetCatalogEntry, spotID, hasFishEyes: false);
        activeBaitID        = preferredBaitID != 0 && activeGoalFishID == itemID
            ? preferredBaitID
            : OmniFishCatalog.PickBestOwnedBait(activeGoalFishID, spotID);
        activeCompetition   = GetCachedSpotCompetition(spotID, activeGoalFishID, activeBaitID, hasIntuition: false, EorzeaWeatherCalculator.GetCurrentUnixSeconds());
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
        DebugLog(
            $"开始目标 {targetItemName} (#{itemID}) spot={spotID} terr={territoryID} qty={targetDeltaQuantity} " +
            $"goal=#{activeGoalFishID} bait=#{activeBaitID} winOpen={currentWindowStatus.IsOpenNow} " +
            $"startsIn={currentWindowStatus.StartsInSeconds}s endsIn={currentWindowStatus.EndsInSeconds}s");
    }

    private uint ResolveBestPredatorOrTargetID(uint targetID, FishCatalogEntry? entry, uint spotID, bool hasFishEyes)
    {
        if (entry is not { RequiresPredators: true })
            return targetID;

        var nowUnix = EorzeaWeatherCalculator.GetCurrentUnixSeconds();
        uint firstUnfinished = 0;
        uint bestOpenPredID = 0;
        var bestOpenEndsIn = long.MaxValue;
        uint fishEyesOpenablePredID = 0;

        for (var i = 0; i < entry.Predators.Length; i++)
        {
            var pred = entry.Predators[i];
            if (predatorCaughtCounts.GetValueOrDefault(pred.FishItemID) >= pred.RequiredCount)
                continue;

            if (firstUnfinished == 0)
                firstUnfinished = pred.FishItemID;

            if (!OmniFishCatalog.TryGet(pred.FishItemID, out var predEntry))
                continue;

            if (OmniFishCatalog.IsFishWindowOpenNow(predEntry, spotID, nowUnix, hasFishEyes))
            {
                var win = predEntry.HasEffectiveWindowRestriction
                    ? OmniFishCatalog.EvaluateWindow(predEntry, spotID, nowUnix)
                    : new FishingWindowStatus(true, true, 0, EorzeaWeatherCalculator.EORZEA_DAY_REAL_SECONDS, spotID);
                var endsIn = win.IsOpenNow && win.EndsInSeconds > 0 ? win.EndsInSeconds : EorzeaWeatherCalculator.EORZEA_DAY_REAL_SECONDS;
                if (bestOpenPredID == 0 || endsIn < bestOpenEndsIn)
                {
                    bestOpenPredID = pred.FishItemID;
                    bestOpenEndsIn = endsIn;
                }
            }
            else if (fishEyesOpenablePredID == 0 &&
                     !hasFishEyes &&
                     OmniFishCatalog.IsFishWindowOpenNow(predEntry, spotID, nowUnix, hasFishEyes: true))
            {
                fishEyesOpenablePredID = pred.FishItemID;
            }
        }

        if (bestOpenPredID != 0)
            return bestOpenPredID;
        if (fishEyesOpenablePredID != 0)
            return fishEyesOpenablePredID;
        return firstUnfinished != 0 ? firstUnfinished : targetID;
    }

    private bool ValidateFisherStatsOrFormatError(FishCatalogEntry catalog, out string error)
    {
        error = string.Empty;
        if (CanMeetFishStats(
                catalog.EffectiveMinGathering,
                catalog.EffectiveMinPerception,
                out var maxGathering,
                out var maxPerception,
                out var gatheringFailed))
            return true;

        error = gatheringFailed
            ? string.Format(OmniLoc.Get(this, "Feature.AutoLogCompletion.Prereq.GatheringInsufficient"), catalog.EffectiveMinGathering, maxGathering)
            : string.Format(OmniLoc.Get(this, "Feature.AutoLogCompletion.Prereq.PerceptionInsufficient"), catalog.EffectiveMinPerception, maxPerception);
        return false;
    }

    public void Stop(string? reason = null, bool userInitiated = false)
    {
        var stoppingTargetID = targetItemID;
        var stoppingTargetName = targetItemName;
        if (navDispatched || NavexNavigation.IsPathfindRunning)
            NavexNavigation.StopPathfind();
        if (teleportDispatched)
            cancelTeleport();

        if (IsInFishingStance(GetFishingHandler()))
            TryQuitFishing();

        lastSessionCollectedCount = targetItemID == 0 ? 0 : Math.Max(0, GameUIHelper.GetOwnedItemCount(targetItemID) - baselineCount);
        stoppedByUser             = userInitiated;
        if (stoppingTargetID != 0)
        {
            DebugLog(
                $"停止目标 {stoppingTargetName} (#{stoppingTargetID}) collected=+{lastSessionCollectedCount} " +
                $"byUser={userInitiated} reason={(string.IsNullOrWhiteSpace(reason) ? "normal" : reason)}");
        }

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
            !config.GuideAutoDiscardBigFish && config.AutoAssistManualFishing && !config.DebugLogging &&
            config.DefaultQuantity == 10 && config.PanelPosition is null)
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
        config.DebugLogging               = false;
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
            IsInFishingStance(GetFishingHandler()) &&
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
        nextMidFlightProbeAt  = 0;
        hasCastThisSession    = false;
        provenCastPosition    = Vector3.Zero;
        shoreStepAttempted    = false;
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

        if (IsInFishingStance(GetFishingHandler()))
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

        var handler = GetFishingHandler();
        var collected = CollectedCount;
        if (collected >= targetDeltaQuantity)
        {
            if (IsInFishingStance(handler))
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

        if (!statsVerifiedOnFisher)
        {
            statsVerifiedOnFisher = true;
            if (targetCatalogEntry is not null && !ValidateFisherStatsOrFormatError(targetCatalogEntry, out var statErr))
            {
                Stop(statErr);
                return;
            }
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

        // 3. 以原生 FishingEventHandler->State 判定持竿态（含 PoleReady）：鱼脱钩或收竿回到 PoleReady 时绝不回退寻路或转圈调面向
        if (!IsInFishingStance(handler))
        {
            TickApproachAndStartFishing(player, now);
            return;
        }

        // 4. 已进入持竿钓鱼态：确保停止残余寻路、锁定已验证钓位与朝向并运行实时最优钓鱼求解器
        if (navDispatched || NavexNavigation.IsPathfindRunning)
        {
            NavexNavigation.StopPathfind();
            navDispatched = false;
        }

        if (handler == null)
            return;

        if (handler->State is FishingState.CastingOut or FishingState.LineInWater or FishingState.Bite or FishingState.Hooking or FishingState.PoleReady)
        {
            hasCastThisSession = true;
            arrivedAtCandidate = true;
            castAngleAttempts  = 0;
            castFacingApplied  = false;
            lastCastAttemptAt  = 0;
            shoreStepAttempted = false;
            provenCastPosition = player.Position;

            if (!spotCachedThisSession)
            {
                spotCachedThisSession  = true;
                lastProgressAt         = now;
                candidateWaterRotation = player.Rotation;
                RecordSuccessfulSpotPosition(targetSpotID, DalamudServices.ClientState.TerritoryType, player.Position, player.Rotation);
            }
        }

        UpdateActiveGoalForIntuition(player);
        TickFishingSolver(player, handler, now, manualMode: false);
    }

    private void UpdateActiveGoalForIntuition(IPlayerCharacter player)
    {
        var collected = CollectedCount;
        var hasIntuition = HasStatus(player, AutoFishSolver.STATUS_FISHERS_INTUITION);
        var hasFishEyes = HasStatus(player, AutoFishSolver.STATUS_FISH_EYES);
        if (wasInIntuition != hasIntuition)
        {
            if (wasInIntuition && !hasIntuition)
                predatorCaughtCounts.Clear();
            DebugLog(hasIntuition ? $"已触发鱼识爆发 -> 目标 {targetItemName} (#{targetItemID})" : "鱼识状态已结束，重置直感前置计数");
        }
        wasInIntuition = hasIntuition;

        var desiredGoalID = targetCatalogEntry is { RequiresPredators: true } && !hasIntuition
            ? ResolveBestPredatorOrTargetID(targetItemID, targetCatalogEntry, targetSpotID, hasFishEyes)
            : targetItemID;

        if (desiredGoalID != targetItemID && targetCatalogEntry is { RequiresPredators: true })
        {
            var got = predatorCaughtCounts.GetValueOrDefault(desiredGoalID);
            var reqCount = 1;
            for (var i = 0; i < targetCatalogEntry.Predators.Length; i++)
            {
                if (targetCatalogEntry.Predators[i].FishItemID == desiredGoalID)
                {
                    reqCount = targetCatalogEntry.Predators[i].RequiredCount;
                    break;
                }
            }

            var predName = LuminaGetter.TryGetRow<Item>(desiredGoalID, out var row)
                ? row.Name.ToString()
                : $"#{desiredGoalID}";
            statusText = string.Format(
                OmniLoc.Get(this, "Feature.AutoFish.StatusPredator"),
                predName,
                got,
                reqCount,
                targetItemName);
        }
        else
        {
            statusText = config.WaitForWindow &&
                         targetCatalogEntry is { HasEffectiveWindowRestriction: true } &&
                         !currentWindowStatus.IsOpenNow
                ? string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusPreWindowPrep"), targetItemName, FormatSeconds(currentWindowStatus.StartsInSeconds))
                : string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusFishing"), targetItemName, collected, targetDeltaQuantity);
        }

        if (desiredGoalID != activeGoalFishID)
        {
            activeGoalFishID  = desiredGoalID;
            activeBaitID      = OmniFishCatalog.PickBestOwnedBait(activeGoalFishID, targetSpotID);
            activeCompetition = GetCachedSpotCompetition(targetSpotID, activeGoalFishID, activeBaitID, hasIntuition, EorzeaWeatherCalculator.GetCurrentUnixSeconds());
            DebugLog($"切换阶段目标 goal=#{activeGoalFishID} bait=#{activeBaitID} intuition={hasIntuition}");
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

        var teleportRef = ResolveSpotTeleportReference(targetSpotID, targetTerritoryID, targetWaterCenter, config.CachedSpots);
        var started = teleportRef != Vector3.Zero
            ? tryTeleportToNearest(targetTerritoryID, teleportRef)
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
        // 本轮已成功抛竿后（如中途吃食/清包/换饵暂退持竿态），只要仍在原钓位附近便原地续抛，绝不重新寻路或换点。
        if (hasCastThisSession)
        {
            if (provenCastPosition == Vector3.Zero ||
                Vector3.DistanceSquared(player.Position, provenCastPosition) <= 4.5f * 4.5f)
            {
                TickCastFromCurrentStand(player, now, preferredRotation: candidateWaterRotation, fromCache: false);
                return;
            }

            hasCastThisSession = false;
        }

        var playerState = PlayerState.Instance();
        var canMount = LuminaGetter.TryGetRow<TerritoryType>(targetTerritoryID, out var terrRow) && terrRow.Mount;
        var canFly = canMount && playerState != null && playerState->CanFly && NavexNavigation.IsFlightSupported;
        var hasCachedSpot = targetSpotID != 0 &&
                            config.CachedSpots.TryGetValue(targetSpotID, out var cachedEntry) &&
                            cachedEntry.TerritoryID == targetTerritoryID;

        // 第一阶段：当玩家仍远离钓场近岸时，先沿全图 NavMesh 飞/跑至近侧水陆交界点（approachTarget）附近；
        // 进入 55m 碰撞加载范围后提前用 0x8000 水面射线锁定真实河岸，一次飞行直达河边而非落到内陆再反复重寻。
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
            var nearApproach = distToApproachXZ <= 14f && MathF.Abs(player.Position.Y - approachTarget.Y) <= 6.5f;
            var nearSmallSpot = targetSpotRadius <= 36f &&
                                distToWaterXZ <= MathF.Min(targetSpotRadius + 6f, 28f) &&
                                (MathF.Abs(targetWaterCenter.Y) <= 0.01f || MathF.Abs(player.Position.Y - targetWaterCenter.Y) <= 8.5f);

            if (!nearApproach && !nearSmallSpot && !hasCachedSpot && distToApproachXZ <= 55f && now >= nextMidFlightProbeAt)
            {
                nextMidFlightProbeAt = now + 1_200;
                var earlyCandidates = BuildShoreCandidates(
                    targetSpotID,
                    targetTerritoryID,
                    targetWaterCenter,
                    targetSpotRadius,
                    approachTarget,
                    player.Position,
                    out var earlyDiag);
                if (earlyCandidates.Count > 0 && earlyCandidates[0].CastVerified)
                {
                    NavexNavigation.StopPathfind();
                    navDispatched        = false;
                    navFailAttempts      = 0;
                    approachedSpotArea   = true;
                    shoreCandidatesBuilt = true;
                    candidateIndex       = 0;
                    arrivedAtCandidate   = false;
                    dismountRejectCount  = 0;
                    castAngleAttempts    = 0;
                    castFacingApplied    = false;
                    shoreStepAttempted   = false;
                    shoreCandidates.Clear();
                    shoreCandidates.AddRange(earlyCandidates);
                    lastShoreDiagnostic = earlyDiag;
                    DebugLog($"钓场 #{targetSpotID} ({targetItemName}) 途中提前锁定 {shoreCandidates.Count} 个可抛河岸点 [{lastShoreDiagnostic}]");
                }
            }

            if (!shoreCandidatesBuilt && (nearApproach || nearSmallSpot))
            {
                NavexNavigation.StopPathfind();
                navDispatched      = false;
                navFailAttempts    = 0;
                approachedSpotArea = true;
            }
            else if (!shoreCandidatesBuilt)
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
                        DebugLog($"接近钓场 #{targetSpotID} ({targetItemName}) 寻路派发失败 target={approachTarget}");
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
                    DebugLog($"接近钓场 #{targetSpotID} ({targetItemName}) 移动受阻，重新评估位置 distApp={distToApproachXZ:F1}");
                }

                NavexNavigation.StopPathfind();
                navDispatched = false;
                var closeToApproach = distToApproachXZ <= 24f && MathF.Abs(player.Position.Y - approachTarget.Y) <= 8.5f;
                var closeToWater = distToWaterXZ <= MathF.Min(targetSpotRadius + 16f, 42f) &&
                                   (MathF.Abs(targetWaterCenter.Y) <= 0.01f || MathF.Abs(player.Position.Y - targetWaterCenter.Y) <= 10.5f);
                if (closeToApproach || closeToWater)
                {
                    approachedSpotArea = true;
                    navFailAttempts    = 0;
                }
                else if (++navFailAttempts >= 3)
                {
                    DebugLog($"接近钓场 #{targetSpotID} ({targetItemName}) 寻路终止 state={approachPlan.State} distApp={distToApproachXZ:F1}");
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
            DebugLog($"钓场 #{targetSpotID} ({targetItemName}) 本地采得 {shoreCandidates.Count} 个安全岸点 [{lastShoreDiagnostic}]");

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
            castFacingApplied    = false;
            shoreStepAttempted   = false;
        }

        if (candidateIndex >= shoreCandidates.Count)
        {
            DebugLog($"钓场 #{targetSpotID} ({targetItemName}) 候选岸点均不可用（共 {shoreCandidates.Count} 个，{lastShoreDiagnostic}）");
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
            var maxPlanarDist = shoreStepAttempted ? 0.55f : (isMounted ? 1.2f : 1.8f);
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

                    var closeTolerance = shoreStepAttempted ? 0.35f : 0.8f;
                    if (NavexNavigation.PathfindAndMoveToClosely(candidate.Position, useFly, closeTolerance))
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
                    DebugLog($"钓场 #{targetSpotID} 前往岸点 {candidateIndex} 移动受阻，中止并切换");
                }

                NavexNavigation.StopPathfind();
                navDispatched = false;
                var deltaY = player.Position.Y - candidate.Position.Y;
                var arrivedAfterNav = shoreStepAttempted
                    ? planarDistSq <= 0.9f * 0.9f && MathF.Abs(deltaY) <= 2.2f
                    : isMounted
                        ? planarDistSq <= 2.5f * 2.5f && deltaY is >= -1.5f and <= 4.0f
                        : planarDistSq <= 2.2f * 2.2f && MathF.Abs(deltaY) <= 2.5f;
                if (!navStalled && arrivedAfterNav)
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

        // 已抵达岸边候选点：优先经由 AutoMount 正常地面校验下坐骑；
        // 若仅因河岸树冠/斜坡被 raw_ray/footprint/los 拒绝，二次核验脚下为干燥可走陆地网格后直接安全下骑。
        if (DalamudServices.Condition[ConditionFlag.Mounted])
        {
            if (now < nextActionAt)
                return;

            if (!AutoMount.TryDismountNow(autoMount, forceNativeWhileFlying: true, out var dismountReject))
            {
                if (dismountReject is "raw_ray" or "footprint" or "los" && CanSafelyDismountAtRiverbank(player))
                {
                    MovementManager.Instance().Dismount(restoreControlMode: false);
                }
                else
                {
                    if (++dismountRejectCount >= 3)
                    {
                        DebugLog($"钓场 #{targetSpotID} 岸点 {candidateIndex} 地面下坐骑校验未通过（{dismountReject}），切换下一候选");
                        AdvanceShoreCandidate(now, evictIfCached: candidate.FromCache);
                        return;
                    }
                    nextActionAt = now + 450;
                    return;
                }
            }

            dismountRejectCount = 0;
            statusText          = OmniLoc.Get(this, "Feature.AutoFish.Dismounting");
            nextActionAt        = now + 650;
            return;
        }

        TickCastFromCurrentStand(player, now, preferredRotation: candidate.PreferredRotation, fromCache: candidate.FromCache);
    }

    private void TickCastFromCurrentStand(IPlayerCharacter player, long now, float? preferredRotation, bool fromCache)
    {
        if (DalamudServices.Condition[ConditionFlag.Mounted])
        {
            if (now >= nextActionAt)
            {
                if (!AutoMount.TryDismountNow(autoMount, forceNativeWhileFlying: true) && CanSafelyDismountAtRiverbank(player))
                    MovementManager.Instance().Dismount(restoreControlMode: false);
                nextActionAt = now + 650;
            }
            return;
        }

        var actionMgr = ActionManager.Instance();
        if (DalamudServices.Condition[ConditionFlag.Jumping] ||
            (actionMgr != null && actionMgr->AnimationLock > 0.05f))
            return;

        if (now < nextActionAt)
            return;

        if (!EnsureBestBaitEquipped(now))
            return;

        if (castAngleAttempts > 0 && lastCastAttemptAt > 0 && now - lastCastAttemptAt < CAST_CONFIRM_TIMEOUT_MS)
            return;

        if (!hasCastThisSession && castAngleAttempts >= 6)
        {
            AdvanceShoreCandidate(now, evictIfCached: fromCache);
            return;
        }

        // 先面向开阔水域并校验原生抛竿可用态（GetActionStatus(289) == 0），再决定守窗等待或起竿；
        // 确保提前到场守窗时已就位且 100% 处于可抛竿朝向，开窗瞬间首帧落竿。
        if (!castFacingApplied)
        {
            candidateWaterRotation ??= preferredRotation ?? ResolveBestWaterFacingRotation(player.Position, targetWaterCenter);
            var facing = hasCastThisSession
                ? candidateWaterRotation.Value
                : ComputeWaterFacingFromBase(candidateWaterRotation.Value, castAngleAttempts);
            FaceDirection(player, facing);
            castFacingApplied   = true;
            castFacingAppliedAt = now;
            return;
        }

        if (now - castFacingAppliedAt < 250)
            return;

        if (!IsActionReady(AutoFishSolver.ACTION_CAST))
        {
            if (hasCastThisSession)
            {
                // 已在当前钓位抛过竿：仅原地等待动作冷却/硬直恢复，不换点也不重寻路
                nextActionAt = now + 300;
                return;
            }

            if (!shoreStepAttempted &&
                castAngleAttempts == 0 &&
                candidateWaterRotation.HasValue &&
                candidateIndex < shoreCandidates.Count &&
                TryStepCloserToWaterEdge(player, candidateWaterRotation.Value, now))
            {
                return;
            }

            castAngleAttempts++;
            castFacingApplied = false;
            lastCastAttemptAt = 0;
            nextActionAt      = now + 150;
            return;
        }

        // 守窗等待：此时已面向水域且通过 CastReady 校验；开窗前 2 分钟内自动补获得力食物，其余时间原地静候。
        if (isWaitingForWindow)
        {
            if (currentWindowStatus.StartsInSeconds is > 0 and <= AutoFishSolver.PRE_WINDOW_FOOD_LEAD_SEC &&
                TryEatGatheringFoodIfNeeded(player, now))
                return;

            statusText = FormatWindowWaitStatus();
            return;
        }

        if (TryEatGatheringFoodIfNeeded(player, now))
            return;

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
            if (!hasCastThisSession)
                castAngleAttempts++;
            castFacingApplied = false;
            lastCastAttemptAt = 0;
            nextActionAt      = now + 350;
        }
    }

    private static bool CanSafelyDismountAtRiverbank(IPlayerCharacter player)
    {
        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.Diving] ||
            condition[ConditionFlag.Swimming] ||
            player.IsSwimming ||
            condition[ConditionFlag.RidingPillion])
            return false;

        if (!TryFindWalkableGround(player.Position, player.Position.Y + 1.0f, out var walkable, out var submerged) || submerged)
            return false;

        var heightAboveGround = player.Position.Y - walkable.Y;
        if (heightAboveGround is < -0.5f or > 4.0f)
            return false;

        if (NavexIPC.IsPluginEnabled())
        {
            if (NavexIPC.QueryIsUnderwater(walkable))
                return false;
            if (NavexIPC.IsGroundReady && !NavexIPC.QueryGroundContains(walkable, 2.5f))
                return false;
        }

        return true;
    }

    private bool TryStepCloserToWaterEdge(IPlayerCharacter player, float waterRotation, long now)
    {
        shoreStepAttempted = true;
        var (sin, cos) = MathF.SinCos(waterRotation);
        var forward = new Vector3(sin, 0f, cos);
        var desired = player.Position + forward * 1.4f;

        if (!TryFindWalkableGround(desired, desired.Y + 1.0f, out var stepGround, out var submerged) || submerged)
            return false;

        if (MathF.Abs(stepGround.Y - player.Position.Y) > 1.5f)
            return false;

        if (NavexIPC.IsPluginEnabled())
        {
            if (NavexIPC.QueryIsUnderwater(stepGround))
                return false;
            if (NavexIPC.IsGroundReady && !NavexIPC.QueryGroundContains(stepGround, 2.0f))
                return false;
        }

        var current = shoreCandidates[candidateIndex];
        shoreCandidates[candidateIndex] = current with { Position = stepGround, FromCache = false };
        arrivedAtCandidate              = false;
        navDispatched                   = false;
        castFacingApplied               = false;
        nextActionAt                    = now + 150;
        return true;
    }

    private void AdvanceShoreCandidate(long now, bool evictIfCached)
    {
        if (evictIfCached)
            EvictCachedSpot(targetSpotID);

        candidateIndex++;
        arrivedAtCandidate     = false;
        navDispatched          = false;
        navFailAttempts        = 0;
        dismountRejectCount    = 0;
        castAngleAttempts      = 0;
        castFacingApplied      = false;
        shoreStepAttempted     = false;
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
        hookedThisCast         = false;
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
        LogSolverDecisionIfNeeded(in solverState, in decision, manualMode);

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
                    if (IsInFishingStance(handler))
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
                hookedThisCast         = false;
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
            hookedThisCast   = true;
        }
        else if (current == FishingState.PoleReady && wasHookingOrBite)
        {
            lastCompletedCastBaitID = currentCastBaitOrMoochID != 0 ? currentCastBaitOrMoochID : activeBaitID;
            var wasHooked = hookedThisCast;
            wasHookingOrBite       = false;
            hookedThisCast         = false;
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
                var predatorProgress = string.Empty;
                if (targetCatalogEntry is { RequiresPredators: true } && delta > 0)
                {
                    for (var i = 0; i < targetCatalogEntry.Predators.Length; i++)
                    {
                        if (targetCatalogEntry.Predators[i].FishItemID == caught)
                        {
                            var newCount = predatorCaughtCounts.GetValueOrDefault(caught) + delta;
                            predatorCaughtCounts[caught] = newCount;
                            predatorProgress             = $" predator={newCount}/{targetCatalogEntry.Predators[i].RequiredCount}";
                            break;
                        }
                    }
                }

                if (config.DebugLogging)
                {
                    var caughtName = LuminaGetter.TryGetRow<Item>(caught, out var caughtRow) ? caughtRow.Name.ToString() : $"#{caught}";
                    DebugLog($"钓获 {caughtName} (#{caught}) ×{delta} bait=#{lastCompletedCastBaitID}{predatorProgress}");
                }
            }
            else if (wasHooked)
            {
                // 已执行提钩但无收获（经过 PullingPoleIn 返回 PoleReady）-> 脱钩/逃脱计数，原地继续垂钓
                lastCaughtItemID = 0;
                consecutiveSlips++;
                DebugLog($"提钩未获（鱼逃脱/脱钩）consecutiveSlips={consecutiveSlips} bait=#{lastCompletedCastBaitID}");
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
            if (actionID == AutoFishSolver.ACTION_TRIPLE_HOOK)
                lastHookPredictedYield = 3;
            else if (actionID == AutoFishSolver.ACTION_DOUBLE_HOOK)
                lastHookPredictedYield = 2;
            else if (actionID is AutoFishSolver.ACTION_HOOK or AutoFishSolver.ACTION_PRECISION_HS or AutoFishSolver.ACTION_POWERFUL_HS)
                lastHookPredictedYield = 1;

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

        if (actionID is AutoFishSolver.ACTION_MOOCH or AutoFishSolver.ACTION_MOOCH2)
        {
            currentCastBaitOrMoochID = lastCaughtItemID;
            castStartedAt            = now;
            nextActionAt             = now + 800;
            return;
        }

        if (actionID == AutoFishSolver.ACTION_CAST)
        {
            var handler = GetFishingHandler();
            if (handler != null && handler->CurrentSelectedSwimBait is >= 0 and < 3)
            {
                var swimSlot = handler->CurrentSelectedSwimBait;
                var swimIDs = handler->SwimBaitItemIds;
                currentCastBaitOrMoochID = swimSlot < swimIDs.Length && swimIDs[swimSlot] != 0 ? swimIDs[swimSlot] : activeBaitID;
            }
            else
            {
                currentCastBaitOrMoochID = activeBaitID;
            }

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
        bool hasSnagging = false, hasCollect = false, hasMakeshift = false, hasPrize = false, hasFishEyes = false;

        foreach (var status in player.StatusList)
        {
            switch (status.StatusID)
            {
                case AutoFishSolver.STATUS_FISHERS_INTUITION:
                    hasIntuition = true;
                    break;
                case AutoFishSolver.STATUS_FISH_EYES:
                    hasFishEyes = true;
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
                case AutoFishSolver.STATUS_INEFFICIENT_HOOKING:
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

        var nowUnix = EorzeaWeatherCalculator.GetCurrentUnixSeconds();
        var isMoochCast = (handler->CurrentCastBaitFlags & (FishingBaitFlags.Mooch | FishingBaitFlags.Swimbait)) != 0;
        var isHuntingPredator = !manualMode && activeGoalFishID != 0 && activeGoalFishID != targetItemID && !hasIntuition;
        var remainingPredator = 0;
        FishCatalogEntry? goalEntry = null;
        FishCatalogEntry? activeStep = null;
        var stepBaitID = activeBaitID;

        if (!manualMode)
        {
            if (isHuntingPredator)
            {
                OmniFishCatalog.TryGet(activeGoalFishID, out goalEntry);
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
            }
            else
            {
                goalEntry = targetCatalogEntry;
            }

            if (goalEntry is not null)
            {
                ResolveActiveMoochStepAndBait(
                    goalEntry,
                    handler,
                    state,
                    isMoochCast,
                    hasMakeshift,
                    out activeStep,
                    out stepBaitID);
            }
        }

        var stepCompetition = !manualMode && activeStep is not null && stepBaitID != 0
            ? GetCachedSpotCompetition(targetSpotID, activeStep.ItemID, stepBaitID, hasIntuition, nowUnix)
            : (manualMode ? default : activeCompetition);
        activeCompetition = stepCompetition;

        var (cordialID, cordialGP, cordialReady) = FindBestAvailableCordial();
        var elapsedSec = castStartedAt > 0 && now >= castStartedAt ? (now - castStartedAt) / 1000f : 0f;
        var remaining = manualMode ? 1 : Math.Max(1, targetDeltaQuantity - CollectedCount);
        var rateBaitForLastCatch = lastCompletedCastBaitID != 0 ? lastCompletedCastBaitID : activeBaitID;
        var lastBiteRate = !manualMode && lastCaughtItemID != 0 &&
                           OmniFishCatalog.TryGetEmpiricalBiteRate(targetSpotID, rateBaitForLastCatch, lastCaughtItemID, out var r)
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
            CanSparefulHand: IsActionReady(AutoFishSolver.ACTION_SPAREFUL_HAND),
            HasUnlockedSurfaceSlap: IsFishingActionLearned(player, AutoFishSolver.ACTION_SURFACE_SLAP),
            HasUnlockedSparefulHand: IsFishingActionLearned(player, AutoFishSolver.ACTION_SPAREFUL_HAND),
            CanFishEyes: IsActionReady(AutoFishSolver.ACTION_FISH_EYES));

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

        var reqGa = !manualMode && targetCatalogEntry is not null ? targetCatalogEntry.EffectiveMinGathering : 0;
        var reqPe = !manualMode && targetCatalogEntry is not null ? targetCatalogEntry.EffectiveMinPerception : 0;
        var checkFood = !manualMode && config.AutoEatFood && (reqGa > 0 || reqPe > 0);
        var currentGathering = checkFood ? ReadCurrentGathering() : 0;
        var currentPerception = checkFood ? ReadCurrentPerception() : 0;
        var activeGaBonus = 0;
        var activePeBonus = 0;
        var hasStatFood = checkFood && HasActiveFishingFood(player, currentGathering, currentPerception, out activeGaBonus, out activePeBonus);
        var bestFoodID = checkFood
            ? FindBestOwnedFishingFood(currentGathering, reqGa, activeGaBonus, currentPerception, reqPe, activePeBonus, out _, out _)
            : 0u;
        var needsStatFood = bestFoodID != 0 &&
                            ((reqGa > 0 && currentGathering > 0 && currentGathering < reqGa) ||
                             (reqPe > 0 && currentPerception > 0 && currentPerception < reqPe));

        var isWindowOpen = manualMode || !config.WaitForWindow || targetCatalogEntry is not { HasEffectiveWindowRestriction: true } || currentWindowStatus.IsOpenNow;
        var isGoalWindowOpen = manualMode || goalEntry is null || OmniFishCatalog.IsFishWindowOpenNow(goalEntry, targetSpotID, nowUnix, hasFishEyes);
        var stepForFishEyes = activeStep ?? goalEntry;
        var isStepOpenNow = manualMode || stepForFishEyes is null || OmniFishCatalog.IsSingleStepWindowOpenNow(stepForFishEyes, targetSpotID, nowUnix, hasFishEyes);
        var canOpenGoalWithFishEyes = !manualMode &&
                                      !isStepOpenNow &&
                                      !hasFishEyes &&
                                      stepForFishEyes is not null &&
                                      OmniFishCatalog.IsSingleStepWindowOpenNow(stepForFishEyes, targetSpotID, nowUnix, hasFishEyes: true) &&
                                      (goalEntry is null || OmniFishCatalog.IsFishWindowOpenNow(goalEntry, targetSpotID, nowUnix, hasFishEyes: true));
        var onlyOnePredatorSpeciesLeft = !manualMode && isHuntingPredator && HasOnlySingleUnfinishedPredatorSpecies();
        var isLastPredator = onlyOnePredatorSpeciesLeft && IsLastPredatorBeforeIntuition();
        var canHoldPredatorCollectable = onlyOnePredatorSpeciesLeft && DoesFishSupportCollectable(activeGoalFishID);
        var targetRequiresCollectable = !manualMode && targetItemID != 0 && IsItemAlwaysCollectable(targetItemID);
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
            Competition: stepCompetition,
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
            HasGatheringFood: hasStatFood,
            AwarenessLevel: manualMode ? FishAwarenessLevel.None : CurrentAwarenessLevel,
            IsLastPredatorBeforeIntuition: isLastPredator,
            CanHoldLastPredatorCollectable: canHoldPredatorCollectable,
            GoalFish: goalEntry,
            HasFishEyes: hasFishEyes,
            IsGoalWindowOpen: isGoalWindowOpen,
            CanOpenGoalWithFishEyes: canOpenGoalWithFishEyes,
            TargetRequiresCollectable: targetRequiresCollectable,
            LastHookPredictedYield: lastHookPredictedYield,
            CurrentPerception: currentPerception,
            NeedsStatFood: needsStatFood);
    }

    private void ResolveActiveMoochStepAndBait
    (
        FishCatalogEntry     goalEntry,
        FishingEventHandler* handler,
        FishingState         state,
        bool                 isMoochCast,
        bool                 hasMakeshift,
        out FishCatalogEntry activeStep,
        out uint             stepBaitID
    )
    {
        var chain = goalEntry.GetMoochChainForSpot(targetSpotID);
        if (chain.Length == 0)
        {
            activeStep = goalEntry;
            stepBaitID = activeBaitID;
            return;
        }

        static FishCatalogEntry AdvanceAlongChain(FishCatalogEntry goal, ReadOnlySpan<uint> moochChain, uint baitFishID)
        {
            for (var i = moochChain.Length - 1; i >= 0; i--)
            {
                if (moochChain[i] != baitFishID)
                    continue;

                if (i + 1 < moochChain.Length && OmniFishCatalog.TryGet(moochChain[i + 1], out var nextMooch))
                    return nextMooch;

                return goal;
            }

            return goal;
        }

        if (state is FishingState.CastingOut or FishingState.LineInWater or FishingState.Bite or FishingState.Hooking)
        {
            if (!isMoochCast)
            {
                activeStep = OmniFishCatalog.TryGet(chain[0], out var starter) ? starter : goalEntry;
                stepBaitID = currentCastBaitOrMoochID != 0 ? currentCastBaitOrMoochID : activeBaitID;
                return;
            }

            var moochFishID = currentCastBaitOrMoochID != 0 ? currentCastBaitOrMoochID : lastCaughtItemID;
            activeStep = moochFishID != 0 ? AdvanceAlongChain(goalEntry, chain, moochFishID) : goalEntry;
            stepBaitID = moochFishID != 0 ? moochFishID : chain[^1];
            return;
        }

        if (handler != null && handler->CurrentSelectedSwimBait is >= 0 and < 3)
        {
            var slot = handler->CurrentSelectedSwimBait;
            var swimIDs = handler->SwimBaitItemIds;
            var swimID = slot < swimIDs.Length ? swimIDs[slot] : 0u;
            if (swimID != 0)
            {
                activeStep = AdvanceAlongChain(goalEntry, chain, swimID);
                stepBaitID = swimID;
                return;
            }
        }

        if (lastCaughtItemID != 0 &&
            (handler != null && (handler->CanMoochPreviousCatch || handler->CanMooch2PreviousCatch) || hasMakeshift))
        {
            for (var i = chain.Length - 1; i >= 0; i--)
            {
                if (chain[i] == lastCaughtItemID)
                {
                    activeStep = AdvanceAlongChain(goalEntry, chain, lastCaughtItemID);
                    stepBaitID = lastCaughtItemID;
                    return;
                }
            }
        }

        activeStep = OmniFishCatalog.TryGet(chain[0], out var firstStep) ? firstStep : goalEntry;
        stepBaitID = activeBaitID;
    }

    private SpotCompetitionInfo GetCachedSpotCompetition
    (
        uint spotID,
        uint fishID,
        uint baitID,
        bool hasIntuition,
        long nowUnix
    )
    {
        var key = (spotID, fishID, baitID, hasIntuition, nowUnix / 35L);
        if (key == competitionCacheKey)
            return cachedStepCompetition;

        competitionCacheKey   = key;
        cachedStepCompetition = OmniFishCatalog.AnalyzeSpotCompetition(spotID, fishID, baitID, hasIntuition, nowUnix);
        return cachedStepCompetition;
    }

    private void RefreshFishingWindow(long now, bool force = false)
    {
        if (targetCatalogEntry is not { HasEffectiveWindowRestriction: true })
        {
            currentWindowStatus = new FishingWindowStatus(true, true, 0, EorzeaWeatherCalculator.EORZEA_DAY_REAL_SECONDS, targetSpotID);
            return;
        }

        if (!force && now - lastWindowEvalAt < WINDOW_EVAL_INTERVAL_MS)
            return;

        lastWindowEvalAt = now;
        var player = DalamudServices.ObjectTable.LocalPlayer;
        var handler = GetFishingHandler();
        var hasIntuitionOrHeldPredator = (player is not null && HasStatus(player, AutoFishSolver.STATUS_FISHERS_INTUITION)) ||
                                         (handler != null &&
                                          handler->State == FishingState.ConfirmingCollectable &&
                                          CanCompleteAllPredatorsWithYield(Math.Max(1, lastHookPredictedYield)));

        currentWindowStatus = OmniFishCatalog.EvaluateWindow(
            targetCatalogEntry,
            targetSpotID,
            EorzeaWeatherCalculator.GetCurrentUnixSeconds(),
            hasActiveIntuition: hasIntuitionOrHeldPredator);
    }

    private void UpdateWindowWaitingFlag()
    {
        if (!config.WaitForWindow || targetCatalogEntry is not { HasEffectiveWindowRestriction: true } || currentWindowStatus.IsOpenNow)
        {
            isWaitingForWindow = false;
            return;
        }

        var startsIn = currentWindowStatus.StartsInSeconds;
        var prepLeadSec = AutoFishSolver.ComputePreWindowLeadSeconds(targetCatalogEntry);
        var player = DalamudServices.ObjectTable.LocalPlayer;
        var nowUnix = EorzeaWeatherCalculator.GetCurrentUnixSeconds();
        var hasPrepOpportunity = false;

        if (startsIn > 0 && startsIn <= prepLeadSec)
        {
            if (targetCatalogEntry.RequiresPredators)
            {
                var hasIntuition = player is not null && HasStatus(player, AutoFishSolver.STATUS_FISHERS_INTUITION);
                var hasFishEyes = player is not null && HasStatus(player, AutoFishSolver.STATUS_FISH_EYES);
                if (!hasIntuition)
                {
                    var predID = activeGoalFishID != 0 && activeGoalFishID != targetItemID
                        ? activeGoalFishID
                        : ResolveBestPredatorOrTargetID(targetItemID, targetCatalogEntry, targetSpotID, hasFishEyes);
                    var predEntry = OmniFishCatalog.TryGet(predID, out var pe) ? pe : null;
                    var predOpenOrFishEyes = predEntry is null ||
                                             OmniFishCatalog.IsFishWindowOpenNow(predEntry, targetSpotID, nowUnix, hasFishEyes) ||
                                             (player is not null &&
                                              IsFishingActionLearned(player, AutoFishSolver.ACTION_FISH_EYES) &&
                                              OmniFishCatalog.IsFishWindowOpenNow(predEntry, targetSpotID, nowUnix, hasFishEyes: true));

                    var maxSingleCatchYield = EstimateMaxPredatorHookYield(player, predEntry);
                    if (predOpenOrFishEyes &&
                        (!CanCompleteAllPredatorsWithYield(maxSingleCatchYield) ||
                         (config.UseCollectablePrepHold && DoesFishSupportCollectable(predID))))
                    {
                        hasPrepOpportunity = true;
                    }
                    else if (predEntry is { RequiresMooch: true } &&
                             config.UseSwimbait &&
                             player is not null &&
                             IsFishingActionLearned(player, AutoFishSolver.ACTION_SPAREFUL_HAND) &&
                             CanBankMoreSwimbaitsForEntry(predEntry, startsIn))
                    {
                        hasPrepOpportunity = true;
                    }
                }
            }

            if (!hasPrepOpportunity &&
                targetCatalogEntry.RequiresMooch &&
                config.UseSwimbait &&
                player is not null &&
                IsFishingActionLearned(player, AutoFishSolver.ACTION_SPAREFUL_HAND) &&
                CanBankMoreSwimbaitsForEntry(targetCatalogEntry, startsIn))
            {
                hasPrepOpportunity = true;
            }

            if (!hasPrepOpportunity &&
                !targetCatalogEntry.RequiresMooch &&
                config.UseOptimalBuffs &&
                startsIn <= AutoFishSolver.PRE_WINDOW_SLAP_LEAD_SEC &&
                activeCompetition.TotalFishOnBait >= 2 &&
                player is not null &&
                !HasStatus(player, AutoFishSolver.STATUS_SURFACE_SLAP) &&
                IsFishingActionLearned(player, AutoFishSolver.ACTION_SURFACE_SLAP))
            {
                hasPrepOpportunity = true;
            }
        }

        isWaitingForWindow = !hasPrepOpportunity;
        if (!isWaitingForWindow && startsIn > 0)
            statusText = string.Format(OmniLoc.Get(this, "Feature.AutoFish.StatusPreWindowPrep"), targetItemName, FormatSeconds(startsIn));
    }

    private bool CanBankMoreSwimbaitsForEntry(FishCatalogEntry entry, long startsIn)
    {
        var handler = GetFishingHandler();
        var filledSlots = 0;
        var hasMatching = false;
        if (handler != null)
        {
            var slots = handler->SwimBaitItemIds;
            var chain = entry.GetMoochChainForSpot(targetSpotID);
            for (var i = 0; i < slots.Length; i++)
            {
                if (slots[i] == 0)
                    continue;
                filledSlots++;
                for (var c = 0; c < chain.Length; c++)
                {
                    if (chain[c] == slots[i])
                    {
                        hasMatching = true;
                        break;
                    }
                }
            }
        }

        return filledSlots < 3 && (!hasMatching || startsIn > 90);
    }

    private int EstimateMaxPredatorHookYield(IPlayerCharacter? player, FishCatalogEntry? predEntry)
    {
        if (!config.UseOptimalBuffs || player is null || predEntry is { IsBigFish: true })
            return 1;

        if (player.MaxGp >= AutoFishSolver.GP_TRIPLE_HOOK && IsFishingActionLearned(player, AutoFishSolver.ACTION_TRIPLE_HOOK))
        {
            var rem = TotalRemainingPredators();
            if (rem >= 3)
                return 3;
        }

        if (player.MaxGp >= AutoFishSolver.GP_DOUBLE_HOOK && IsFishingActionLearned(player, AutoFishSolver.ACTION_DOUBLE_HOOK))
            return 2;

        return 1;
    }

    private int TotalRemainingPredators()
    {
        if (targetCatalogEntry is not { RequiresPredators: true })
            return 0;

        var totalRemaining = 0;
        for (var i = 0; i < targetCatalogEntry.Predators.Length; i++)
        {
            var pred = targetCatalogEntry.Predators[i];
            var rem = pred.RequiredCount - predatorCaughtCounts.GetValueOrDefault(pred.FishItemID);
            if (rem > 0)
                totalRemaining += rem;
        }

        return totalRemaining;
    }

    private bool HasOnlySingleUnfinishedPredatorSpecies()
    {
        if (targetCatalogEntry is not { RequiresPredators: true })
            return false;

        var unfinishedSpecies = 0;
        for (var i = 0; i < targetCatalogEntry.Predators.Length; i++)
        {
            var pred = targetCatalogEntry.Predators[i];
            if (predatorCaughtCounts.GetValueOrDefault(pred.FishItemID) < pred.RequiredCount)
                unfinishedSpecies++;
        }

        return unfinishedSpecies == 1;
    }

    private bool CanCompleteAllPredatorsWithYield(int maxHookYield) =>
        HasOnlySingleUnfinishedPredatorSpecies() &&
        TotalRemainingPredators() is > 0 &&
        TotalRemainingPredators() <= Math.Max(1, maxHookYield);

    private bool IsLastPredatorBeforeIntuition() =>
        TotalRemainingPredators() == 1;

    private bool TryEatGatheringFoodIfNeeded(IPlayerCharacter player, long now)
    {
        if (!config.AutoEatFood || targetCatalogEntry is null)
            return false;

        var reqGa = targetCatalogEntry.EffectiveMinGathering;
        var reqPe = targetCatalogEntry.EffectiveMinPerception;
        if (reqGa <= 0 && reqPe <= 0)
            return false;

        var curGa = ReadCurrentGathering();
        var curPe = ReadCurrentPerception();
        var needGa = reqGa > 0 && curGa > 0 && curGa < reqGa;
        var needPe = reqPe > 0 && curPe > 0 && curPe < reqPe;
        if (!needGa && !needPe)
            return false;

        _ = HasActiveFishingFood(player, curGa, curPe, out var activeGaBonus, out var activePeBonus);
        var foodID = FindBestOwnedFishingFood(curGa, reqGa, activeGaBonus, curPe, reqPe, activePeBonus, out _, out _);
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
            activeCompetition = GetCachedSpotCompetition(targetSpotID, goalFishID, activeBaitID, hasIntuition: false, EorzeaWeatherCalculator.GetCurrentUnixSeconds());
        }

        if (ps->FishingBait == activeBaitID)
        {
            baitChangeAttempts = 0;
            return true;
        }

        if (now < nextActionAt)
            return false;

        if (++baitChangeAttempts >= 3 && IsInFishingStance(handler))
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

    private static bool IsFishingActionLearned(IPlayerCharacter player, uint actionID) =>
        LuminaGetter.TryGetRow<Lumina.Excel.Sheets.Action>(actionID, out var row) &&
        player.Level >= row.ClassJobLevel &&
        (row.UnlockLink.RowId == 0 || QuestManager.IsQuestComplete(row.UnlockLink.RowId));

    /// <summary>
    ///     判断是否处于钓鱼持竿态：FFXIV 在收竿/鱼逃脱回到 PoleReady (4) 时 ConditionFlag.Fishing 为 false、
    ///     ConditionFlag.Gathering 为 true 且角色移动锁定；必须以 FishingEventHandler->State != None 为主判据。
    /// </summary>
    private static bool IsInFishingStance(FishingEventHandler* handler) =>
        (handler != null && handler->State != FishingState.None) ||
        DalamudServices.Condition[ConditionFlag.Fishing];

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

    private void DebugLog(string message)
    {
        if (config.DebugLogging)
            DalamudServices.PluginLog.Information("[AutoFish] {Message}", message);
    }

    private void LogSolverDecisionIfNeeded(in FishSolverState s, in FishSolverDecision decision, bool manualMode)
    {
        if (!config.DebugLogging)
            return;

        if (decision.Kind == FishSolverActionKind.Wait)
        {
            if (decision.Reason == "wait")
                return;

            var waitKey = $"{decision.Phase}|{s.Stage}|{decision.Reason}";
            if (waitKey == lastDebugDecisionKey)
                return;

            lastDebugDecisionKey = waitKey;
            DebugLog(
                $"等待 phase={decision.Phase} stage={s.Stage} reason={decision.Reason} " +
                $"gp={s.CurrentGP}/{s.MaxGP} startsIn={s.WindowStartsInSec}s");
            return;
        }

        lastDebugDecisionKey = string.Empty;
        var stepID = s.ActiveStepFish?.ItemID ?? 0u;
        var goalID = s.GoalFish?.ItemID ?? s.TargetFish?.ItemID ?? 0u;
        var biteDetail = s.Stage == FishSolverStage.Bite
            ? $" tug={s.BiteTug} elapsed={s.ElapsedCastSec:F1}s guaranteed={s.HasGuaranteedBite}"
            : string.Empty;
        DebugLog(
            $"决策 mode={(manualMode ? "manual" : "auto")} phase={decision.Phase} stage={s.Stage} " +
            $"kind={decision.Kind} id={decision.ActionOrItemID} reason={decision.Reason} " +
            $"goal=#{goalID} step=#{stepID} mooch={s.IsMoochCast} gp={s.CurrentGP}/{s.MaxGP}{biteDetail}");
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
        wasInIntuition           = false;
        currentWindowStatus      = default;
        lastWindowEvalAt         = 0;
        statsVerifiedOnFisher    = false;
        currentCastBaitOrMoochID = 0;
        lastCompletedCastBaitID  = 0;
        lastHookPredictedYield   = 1;
        competitionCacheKey      = default;
        cachedStepCompetition    = default;
        lastDebugDecisionKey     = string.Empty;
        Volatile.Write(ref guaranteedBiteFlag, 0);
        approachedSpotArea    = false;
        approachTarget        = Vector3.Zero;
        shoreCandidatesBuilt  = false;
        shoreBuildRetries     = 0;
        nextShoreBuildRetryAt = 0;
        nextMidFlightProbeAt  = 0;
        hasCastThisSession    = false;
        provenCastPosition    = Vector3.Zero;
        shoreStepAttempted    = false;
        hookedThisCast        = false;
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
