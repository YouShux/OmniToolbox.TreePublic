using System.Globalization;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using OmenTools.OmenService;
using OmniToolbox.Game.Crafting;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoIshgardRestoration
{
    private DateTime nextCheckAt;

    private DateTime phaseStartedAt;

    private DateTime nextActionAt;

    private bool running;

    private uint activeRecipeID;

    private uint activeItemID;

    private uint pendingRecipeJobSwitchID;

    private DateTime pendingRecipeJobSwitchDeadline;

    private DateTime nextPendingJobSwitchAttemptAt;

    private int sessionCraftedCount;

    private long sessionScripsEarned;

    private AutomationPhase phase;

    private string? status;

    private string lastError = string.Empty;

    private Dictionary<AutomationPhase, Action<RecipeOption>> automationHandlers = [];

    private unsafe void TrySwitchToRecipeJobImmediate(RecipeOption recipe)
    {
        lastError                = string.Empty;
        pendingRecipeJobSwitchID = 0;
        if (!running && !startPending)
            status = null;

        var playerState = DalamudServices.PlayerState;
        if (!playerState.IsLoaded || playerState.ClassJob.RowId == recipe.JobID)
            return;

        if (!LocalPlayerState.TryFindClassJobGearset(recipe.JobID, out var gearset))
        {
            lastError = FormatCraftFailure("craft_job_or_recipe_unavailable");
            return;
        }

        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.InCombat] ||
            condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] ||
            condition[ConditionFlag.InFlight] ||
            condition[ConditionFlag.Crafting] ||
            condition[ConditionFlag.PreparingToCraft] ||
            condition[ConditionFlag.ExecutingCraftingAction] ||
            IsOccupied())
        {
            return;
        }

        if (condition[ConditionFlag.Mounted])
        {
            var actionManager = ActionManager.Instance();
            if (actionManager != null)
                actionManager->UseAction(ActionType.GeneralAction, 23);

            pendingRecipeJobSwitchID       = recipe.JobID;
            pendingRecipeJobSwitchDeadline = DateTime.UtcNow.AddSeconds(4);
            nextPendingJobSwitchAttemptAt  = DateTime.UtcNow.AddMilliseconds(350);
            status                         = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get("ItemAtlas.Queue.SwitchingJob"), recipe.ItemName);
            return;
        }

        if (LocalPlayerState.SwitchGearset(gearset))
        {
            pendingRecipeJobSwitchID       = recipe.JobID;
            pendingRecipeJobSwitchDeadline = DateTime.UtcNow.AddSeconds(3);
            nextPendingJobSwitchAttemptAt  = DateTime.UtcNow.AddMilliseconds(500);
            status                         = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get("ItemAtlas.Queue.SwitchingJob"), recipe.ItemName);
        }
    }

    private void TickPendingRecipeJobSwitch()
    {
        if (pendingRecipeJobSwitchID == 0 || running || startPending)
        {
            pendingRecipeJobSwitchID = 0;
            return;
        }

        var now = DateTime.UtcNow;
        var playerState = DalamudServices.PlayerState;
        if (!playerState.IsLoaded || playerState.ClassJob.RowId == pendingRecipeJobSwitchID || now >= pendingRecipeJobSwitchDeadline)
        {
            pendingRecipeJobSwitchID = 0;
            status                   = null;
            InvalidateUITelemetryCache();
            return;
        }

        if (now < nextPendingJobSwitchAttemptAt)
            return;

        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.InCombat] || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] || IsOccupied())
        {
            pendingRecipeJobSwitchID = 0;
            status                   = null;
            return;
        }

        if (condition[ConditionFlag.Mounted])
        {
            nextPendingJobSwitchAttemptAt = now.AddMilliseconds(250);
            return;
        }

        if (LocalPlayerState.TryFindClassJobGearset(pendingRecipeJobSwitchID, out var gearset))
            LocalPlayerState.SwitchGearset(gearset);

        nextPendingJobSwitchAttemptAt = now.AddMilliseconds(500);
    }

    private void StartProduction()
    {
        if (running)
        {
            return;
        }

        pendingRecipeJobSwitchID = 0;
        lastError                = string.Empty;
        if (GetPrerequisiteFailure() is { } prerequisiteFailure)
        {
            Fail(PluginDependencies.DescribeFailure(prerequisiteFailure) ?? prerequisiteFailure);
            return;
        }

        var playerState = DalamudServices.PlayerState;
        if (!playerState.IsLoaded)
        {
            Fail(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.PlayerNotLoggedIn"));
            return;
        }

        var recipe = FindRecipe(config.SelectedRecipeID);
        if (recipe is null)
        {
            Fail(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.RecipeSelectionRequired"));
            return;
        }

        if (TryStopAtScripThreshold(recipe.Value)) return;

        if (config.AutoBuyScrips)
        {
            EnsureScripCatalog();
            if (GetSelectedScripProduct() is null && GetFallbackScripProduct() is null)
            {
                Fail(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.PurchaseItemRequired"));
                return;
            }
        }

        var targetJobLevel = LocalPlayerState.GetClassJobLevel(recipe.Value.JobID, false);
        if (targetJobLevel < recipe.Value.Level)
        {
            Fail(string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.JobLevelRequired"), recipe.Value.Level));
            return;
        }

        if (playerState.ClassJob.RowId != recipe.Value.JobID &&
            !LocalPlayerState.TryFindClassJobGearset(recipe.Value.JobID, out _))
        {
            Fail(FormatCraftFailure("craft_job_or_recipe_unavailable"));
            return;
        }

        if (!OmniCraftService.IsAvailable)
        {
            Fail(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanUnavailable"));
            return;
        }

        if (OmniCraftService.IsBusy)
        {
            Fail(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.ArtisanBusy"));
            return;
        }

        running             = true;
        turnInGeneration    = 0;
        purchasedGeneration = -1;
        sessionCraftedCount = 0;
        sessionScripsEarned = 0;
        activeRecipeID      = recipe.Value.RecipeID;
        activeItemID            = recipe.Value.ItemID;
        nextCheckAt             = DateTime.UtcNow;

        if (playerState.ClassJob.RowId != recipe.Value.JobID)
        {
            EnterPhase(AutomationPhase.SwitchJob);
            nextActionAt = DateTime.UtcNow;
            status       = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get("ItemAtlas.Queue.SwitchingJob"), recipe.Value.ItemName);
            return;
        }

        BeginFirmamentTravelOrCrafting();
    }

    private void BeginFirmamentTravelOrCrafting()
    {
        if (DalamudServices.ClientState.TerritoryType != FIRMAMENT_TERRITORY_ID)
        {
            firmamentTravelStartedByModule = tryTeleport(FIRMAMENT_TELEPORT_DESTINATION);
            if (!firmamentTravelStartedByModule)
            {
                FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.TeleportCommandFailed"));
                return;
            }

            EnterPhase(AutomationPhase.WaitForFirmament);
            status = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.TeleportingToFirmament");
            return;
        }

        EnterPhase(AutomationPhase.WaitForPlayerMovable);
        status = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.AlreadyInFirmament");
    }

    private unsafe void DriveSwitchJob(RecipeOption recipe)
    {
        if (DalamudServices.PlayerState.ClassJob.RowId == recipe.JobID)
        {
            BeginFirmamentTravelOrCrafting();
            return;
        }

        if (DateTime.UtcNow < nextActionAt)
            return;

        var condition = DalamudServices.Condition;
        if (condition[ConditionFlag.Mounted])
        {
            var actionManager = ActionManager.Instance();
            if (actionManager != null)
                actionManager->UseAction(ActionType.GeneralAction, 23);
            nextActionAt = DateTime.UtcNow.AddMilliseconds(500);
            status       = OmniLoc.Get("ItemAtlas.Queue.Dismounting");
            if (PhaseTimedOut(TimeSpan.FromSeconds(10)))
                FailAutomation(FormatCraftFailure("craft_dismount_timeout"));
            return;
        }

        if (IsOccupied() || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.InCombat])
        {
            if (PhaseTimedOut(TimeSpan.FromSeconds(15)))
                FailAutomation(FormatCraftFailure("class_job_switch_unconfirmed"));
            return;
        }

        if (!LocalPlayerState.TryFindClassJobGearset(recipe.JobID, out var gearset) ||
            !LocalPlayerState.SwitchGearset(gearset))
        {
            FailAutomation(FormatCraftFailure("craft_job_or_recipe_unavailable"));
            return;
        }

        nextActionAt = DateTime.UtcNow.AddMilliseconds(600);
        status       = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get("ItemAtlas.Queue.SwitchingJob"), recipe.ItemName);
        if (PhaseTimedOut(TimeSpan.FromSeconds(12)))
            FailAutomation(FormatCraftFailure("class_job_switch_unconfirmed"));
    }

    private void StopProduction(string? reason = null)
    {
        StopOwnedTeleport();
        CleanupScripPurchase();
        StopOwnedArtisan();
        StopOwnedVnavPath();

        running                     = false;
        pendingRecipeJobSwitchID    = 0;
        phase                       = AutomationPhase.Idle;
        activeRecipeID              = 0;
        activeItemID                = 0;
        ticketsToPlay               = 0;
        lotteryScratched            = false;
        lotteryTicketCounted        = false;
        lotteryScratchAttempts      = 0;
        craftCycleStartingItemCount = 0;
        movableSince                = null;
        initialDestination          = default;
        vnavPathStartedByModule     = false;
        status                      = reason;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        TickPendingRecipeJobSwitch();

        if (startPending)
        {
            startPending = false;
            if (!IsEnabled)
            {
                return;
            }

            StartProduction();
            return;
        }
        if (!running || DateTime.UtcNow < nextCheckAt)
        {
            return;
        }

        nextCheckAt = DateTime.UtcNow.AddMilliseconds(100);
        if (GetPrerequisiteFailure() is { } prerequisiteFailure)
        {
            FailAutomation(PluginDependencies.DescribeFailure(prerequisiteFailure) ?? prerequisiteFailure);
            return;
        }

        var activeRecipe = FindRecipe(activeRecipeID);
        if (activeRecipe is null || activeRecipe.Value.ItemID != activeItemID)
        {
            StopProduction(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.InvalidRunData"));
            return;
        }

        if (TryStopAtScripThreshold(activeRecipe.Value)) return;

        UpdateVoucherCount(DateTime.UtcNow);
        if (IsScripPurchasePhase())
        {
            DriveScripPurchase();
            return;
        }

        DriveAutomation(activeRecipe.Value);
    }

    private void EnsureAutomationHandlers()
    {
        if (automationHandlers.Count != 0) return;
        automationHandlers = new()
        {
            [AutomationPhase.SwitchJob] = DriveSwitchJob,
            [AutomationPhase.WaitForFirmament] = _ => DriveWaitForFirmament(),
            [AutomationPhase.WaitForPlayerMovable] = _ => DriveWaitForPlayerMovable(),
            [AutomationPhase.MoveToInitialPoint] = DriveMoveToInitialPoint,
            [AutomationPhase.WaitArtisanStart] = DriveWaitArtisanStart,
            [AutomationPhase.Crafting] = DriveCrafting,
            [AutomationPhase.WaitArtisanStop] = _ => DriveWaitArtisanStop(),
            [AutomationPhase.MoveToAppraiser] = _ => DriveStartNPCEvent(
                [APPRAISER_NPC_ID_1, APPRAISER_NPC_ID_2], AutomationPhase.OpenAppraiser, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.AppraiserNPC")),
            [AutomationPhase.OpenAppraiser] = _ => DriveOpenAppraiser(),
            [AutomationPhase.SelectJob] = DriveSelectJob,
            [AutomationPhase.SelectItem] = DriveSelectItem,
            [AutomationPhase.FillRequest] = _ => DriveFillRequest(),
            [AutomationPhase.WaitTurnIn] = DriveWaitTurnIn,
            [AutomationPhase.WaitSupplyRefresh] = DriveWaitSupplyRefresh,
            [AutomationPhase.MoveToLottery] = _ => DriveStartNPCEvent(
                [LOTTERY_NPC_ID], AutomationPhase.OpenLottery, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.LotteryNPC")),
            [AutomationPhase.OpenLottery] = _ => DriveOpenLottery(),
            [AutomationPhase.PlayLottery] = _ => DrivePlayLottery(),
            [AutomationPhase.PostLottery] = DrivePostLottery,
            [AutomationPhase.PrepareNextCycle] = DrivePrepareNextCycle
        };
    }

    private void DriveAutomation(RecipeOption recipe)
    {
        EnsureAutomationHandlers();
        if (automationHandlers.TryGetValue(phase, out var handler))
        {
            handler(recipe);
        }
    }

    private bool TryHandleCompletedCraftResult(RecipeOption recipe, InventorySnapshot snapshot)
    {
        if (OmniCraftService.IsBusy || string.IsNullOrEmpty(craftOperationID))
            return false;

        var result = OmniCraftService.GetResultByOperation(craftOperationID);
        if (result is null)
            return false;

        CompleteArtisanCycle();
        var producedDelta = Math.Max(result.CompletedCrafts, Math.Max(0, snapshot.ItemCount - craftCycleStartingItemCount));
        if (producedDelta > 0)
            sessionCraftedCount += producedDelta;
        if (snapshot.ItemCount > craftCycleStartingItemCount)
        {
            BeginSubmission(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.ArtisanCycleEnded"));
            return true;
        }

        if (result.Outcome == OmniCraftSessionOutcome.Failed &&
            !string.IsNullOrEmpty(result.ErrorCode) &&
            !string.Equals(result.ErrorCode, "materials_insufficient", StringComparison.Ordinal))
        {
            FailAutomation(FormatCraftFailure(result.ErrorCode));
            return true;
        }

        CompleteAutomation(string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.CannotContinueCrafting"), recipe.ItemName));
        return true;
    }

    private void DriveWaitArtisanStart(RecipeOption recipe)
    {
        var snapshot = ReadInventory(activeItemID);
        if (ShouldStop(recipe, snapshot, ReadSkybuildersScrips(), out var reason))
        {
            RequestArtisanStop();
            EnterPhase(AutomationPhase.WaitArtisanStop);
            status = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.WaitingForArtisanStop"), reason);
        }
        else if (OmniCraftService.IsBusy)
        {
            EnterPhase(AutomationPhase.Crafting);
            status = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.ArtisanCrafting"), recipe.ItemName);
        }
        else if (TryHandleCompletedCraftResult(recipe, snapshot))
        {
            return;
        }
        else if (PhaseTimedOut(TimeSpan.FromSeconds(15)))
        {
            CompleteArtisanCycle();
            if (snapshot.ItemCount > craftCycleStartingItemCount)
                BeginSubmission(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.ArtisanCycleCompleted"));
            else
                CompleteAutomation(string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.CannotContinueCrafting"), recipe.ItemName));
        }
    }

    private void DriveCrafting(RecipeOption recipe)
    {
        var snapshot = ReadInventory(activeItemID);
        if (ShouldStop(recipe, snapshot, ReadSkybuildersScrips(), out var reason))
        {
            RequestArtisanStop();
            EnterPhase(AutomationPhase.WaitArtisanStop);
            status = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.WaitingForArtisanStop"), reason);
        }
        else if (!OmniCraftService.IsBusy)
        {
            if (TryHandleCompletedCraftResult(recipe, snapshot))
                return;

            CompleteArtisanCycle();
            if (snapshot.ItemCount > craftCycleStartingItemCount)
                BeginSubmission(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.ArtisanCycleEnded"));
            else
                CompleteAutomation(string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.CannotContinueCrafting"), recipe.ItemName));
        }
    }

    private void DriveWaitArtisanStop()
    {
        if (!OmniCraftService.IsBusy)
        {
            var result = !string.IsNullOrEmpty(craftOperationID)
                ? OmniCraftService.GetResultByOperation(craftOperationID)
                : null;
            var snapshot = ReadInventory(activeItemID);
            var producedDelta = Math.Max(result?.CompletedCrafts ?? 0, Math.Max(0, snapshot.ItemCount - craftCycleStartingItemCount));
            if (producedDelta > 0)
                sessionCraftedCount += producedDelta;

            CompleteArtisanCycle();
            BeginSubmission(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.ArtisanStopped"));
        }
        else if (PhaseTimedOut(TimeSpan.FromSeconds(30)))
        {
            FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.ArtisanStopTimedOut"));
        }
    }

    private void BeginNextCraftingCycle(string reason)
    {
        CloseAddon("Request");
        CloseAddon("HWDSupply");
        EnterPhase(AutomationPhase.PrepareNextCycle);
        nextActionAt = DateTime.UtcNow.AddMilliseconds(800);
        status       = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.PreparingNextCraftingCycle"), reason);
    }

    private unsafe void DrivePrepareNextCycle(RecipeOption recipe)
    {
        if (DateTime.UtcNow < nextActionAt)
        {
            return;
        }

        if (GetAddon("Request") != null || GetAddon("HWDSupply") != null)
        {
            CloseAddon("Request");
            CloseAddon("HWDSupply");
            nextActionAt = DateTime.UtcNow.AddMilliseconds(500);
            status       = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.ClosingSupplyForCrafting");
            return;
        }

        if (IsOccupied())
        {
            status = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.WaitingForInteractionBeforeCrafting");
            if (PhaseTimedOut(TimeSpan.FromSeconds(20)))
            {
                FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.PlayerOccupiedBeforeCrafting"));
            }
            return;
        }

        StartCraftingCycle(recipe, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.StartingNextCycle"));
    }

    private void EnterPhase(AutomationPhase next)
    {
        phase          = next;
        phaseStartedAt = DateTime.UtcNow;
    }

    private bool PhaseTimedOut(TimeSpan timeout) => DateTime.UtcNow - phaseStartedAt > timeout;

    private void CompleteAutomation(string message)
    {
        running                     = false;
        phase                       = AutomationPhase.Idle;
        activeRecipeID              = 0;
        activeItemID                = 0;
        ticketsToPlay               = 0;
        lotteryScratched            = false;
        lotteryTicketCounted        = false;
        lotteryScratchAttempts      = 0;
        craftCycleStartingItemCount = 0;
        craftOperationID            = string.Empty;
        movableSince                = null;
        initialDestination          = default;
        status                      = message;
    }

    private void FailAutomation(string message)
    {
        StopOwnedTeleport();
        CleanupScripPurchase();
        StopOwnedArtisan();
        StopOwnedVnavPath();

        running   = false;
        phase     = AutomationPhase.Idle;
        lastError = message;
        status    = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.AutomationStopped");
    }

    private bool ShouldStop
    (
        RecipeOption      recipe,
        InventorySnapshot snapshot,
        uint              balance,
        out string        reason
    )
    {
        if (snapshot.FreeSlots <= MIN_FREE_SLOTS)
        {
            reason = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.StoppedForFreeSlots"), snapshot.FreeSlots);
            return true;
        }

        var threshold = GetEffectiveScripThreshold(recipe);
        if (snapshot.PendingScrips > 0 && balance + snapshot.PendingScrips >= threshold)
        {
            reason = string.Format(CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoIshgardRestoration.StoppedForScrips"), balance, snapshot.PendingScrips, threshold);
            return true;
        }

        reason = string.Empty;
        return false;
    }

    private bool TryStopAtScripThreshold(RecipeOption recipe)
    {
        if (config.AutoBuyScrips) return false;

        var balance = ReadSkybuildersScrips();
        var threshold = GetEffectiveScripThreshold(recipe);
        if (balance < threshold) return false;

        StopProduction(string.Format(CultureInfo.InvariantCulture,
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ScripStopReached"), balance, threshold));
        return true;
    }

    private void Fail(string message)
    {
        lastError = message;
        status    = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.CannotStart");
    }

    private enum AutomationPhase
    {
        Idle,
        SwitchJob,
        WaitForFirmament,
        WaitForPlayerMovable,
        MoveToInitialPoint,
        WaitArtisanStart,
        Crafting,
        WaitArtisanStop,
        MoveToAppraiser,
        OpenAppraiser,
        SelectJob,
        SelectItem,
        FillRequest,
        WaitTurnIn,
        WaitSupplyRefresh,
        MoveToLottery,
        OpenLottery,
        PlayLottery,
        PostLottery,
        PrepareNextCycle,
        PrepareScripPurchase,
        OpenScripShop,
        BuyScripItem,
        VerifyScripPurchase,
        CloseScripShop
    }
}
