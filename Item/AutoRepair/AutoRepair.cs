using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using OmenTools;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Info.Game.AetheryteRecord;
using OmenTools.Info.Game.Data;
using OmenTools.Info.Lumina.Enums;
using OmenTools.Interop.Game.AddonEvent;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Equipment;
using OmniToolbox.Notifications;
using OmniToolbox.Operations;
using OmniToolbox.Quests;
using OmniToolbox.UI;
using TreeTools.Threading;
using IGameObject = OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds.IGameObject;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class AutoRepair : OmniModuleBase, IAutoRepairService
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        RequiresPrivateProvider = true,
        Commands =
        [
            new("CommandDescription", OmniCommandCatalog.Format("repair"))
        ]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoRepairTitle",
            ["Description"] = "AutoRepairDescription",
            ["CommandDescription"] = "Command.repair.Description",
            ["Threshold"] = "Feature.AutoRepair.Threshold",
            ["Mode"] = "Feature.AutoRepair.Mode",
            ["ModeHelp"] = "Feature.AutoRepair.Mode.Help",
            ["Self"] = "Feature.AutoRepair.Self",
            ["NearbyNPC"] = "Feature.AutoRepair.NearbyNPC",
            ["Auto"] = "Feature.AutoRepair.Auto",
            ["PlayerRequest"] = "Feature.AutoRepair.PlayerRequest",
            ["Menu"] = "Feature.AutoRepair.Menu",
            ["MenuAdded"] = "Feature.AutoRepair.MenuAdded",
            ["Column.CharacterName"] = "Feature.AutoRepair.Column.CharacterName",
            ["Column.World"] = "Feature.AutoRepair.Column.World",
            ["Empty"] = "Feature.AutoRepair.Empty",
            ["NotLoggedIn"] = "Feature.AutoRepair.NotLoggedIn",
            ["Notify.TargetAdded"] = "Feature.AutoRepair.Notify.TargetAdded",
            ["Common.Action"] = "Common.Action",
            ["Common.Delete"] = "Common.Delete",
            ["Unavailable"] = "Feature.Equipment.Unavailable"
        });

    private static readonly Lazy<MenderLocation[]> MenderCatalog = new(BuildMenderCatalog);
    private static readonly Lazy<string> RepairMenuText = new(() =>
        LuminaGetter.GetRowOrDefault<CustomTalk>(REPAIR_EVENT_ID).MainOption.ToString());
    private static readonly Lazy<string> SelectAllText = new(() =>
        LuminaWrapper.GetAddonText(ADDON_TEXT_REPAIR_SELECT_ALL).Trim());
    private static readonly Lazy<string> SubmitRequestText = new(() =>
        LuminaWrapper.GetAddonText(ADDON_TEXT_REPAIR_SUBMIT).Trim());
    private static readonly Lazy<string> AcceptRequestText = new(() =>
        LuminaWrapper.GetAddonText(ADDON_TEXT_REPAIR_ACCEPT).Trim());
    private static readonly Lazy<string> HigherCatalystConfirmText = new(() =>
        LuminaWrapper.GetAddonText(ADDON_TEXT_HIGHER_CATALYST_CONFIRM).Replace("\n", string.Empty).Trim());
    private static readonly RepairPageDefinition EquippedPage = new(
        EQUIPPED_PAGE_INDEX,
        true,
        [InventoryType.EquippedItems]);
    private static readonly RepairPageDefinition[] OtherPages =
    [
        new(0, false, [InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand]),
        new(1, false, [InventoryType.ArmoryHead, InventoryType.ArmoryBody, InventoryType.ArmoryHands]),
        new(2, false, [InventoryType.ArmoryWaist, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets]),
        new(3, false, [InventoryType.ArmoryEar, InventoryType.ArmoryNeck]),
        new(4, false, [InventoryType.ArmoryWrist, InventoryType.ArmoryRings]),
        new(5, false, [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4])
    ];

    private readonly Settings config;
    private readonly IFeatureAccess featureGate;
    private readonly EquipmentOperation operation;
    private readonly IQuestTravelService? travel;
    private readonly System.Action? saveConfig;
    private TaskHelper? tasks;
    private bool npcRepair;
    private bool playerRequest;
    private bool pendingRepair;
    private bool interacting;
    private bool autoTriggered;
    private bool wasInDuty;
    private ushort ownedRepairAddonID;
    private ushort ownedRepairRequestAddonID;
    private uint targetRepairPlayerEntityID;
    private long nextPlayerRequestClickTick;
    private long playerRequestClosedAtTick;
    private long nextIncomingAcceptTick;
    private long nextCatalystConfirmTick;
    private long incomingAcceptWindowUntilTick;
    private string travelOperationID = string.Empty;
    private MenderLocation? targetMender;
    private long nextMenuSelectTick;
    private long idleSinceTick;
    private long autoCooldownUntilTick;

    public AutoRepair
    (
        Settings                      config,
        IFeatureAccess                featureGate,
        EquipmentOperationCoordinator coordinator,
        IQuestTravelService?          travel     = null,
        System.Action?                saveConfig = null
    )
    {
        this.config = config;
        this.featureGate = featureGate;
        this.travel = travel;
        this.saveConfig = saveConfig;
        operation = new(nameof(AutoRepair), featureGate, coordinator);
        if (NormalizeConfig(config))
            saveConfig?.Invoke();
    }

    public Func<bool>? IsAutomationRunning { get; set; }

    public bool IsBusy => operation.IsBusy;

    public OperationSnapshot? LatestOperation => operation.Tracker.Latest;

    public event Action<OperationSnapshot>? OperationChanged
    {
        add => operation.Tracker.Changed += value;
        remove => operation.Tracker.Changed -= value;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        if (!featureGate.CanUsePrivateFeature(out var reason))
            throw new InvalidOperationException(reason);
        tasks = new() { RetryIntervalMS = 100, TimeoutMS = 15_000 };
        activation.Add(tasks);
        activation.OnStopping(() => Finish(OperationState.Cancelled, "module_disabled"));
        tasks.TaskTimeout += _ => Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "timeout");
        tasks.TaskGetException += _ => Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "operation_exception");
        wasInDuty = EquipmentOperation.IsInDuty();
        idleSinceTick = 0;
        autoCooldownUntilTick = 0;
        operation.RegisterAutoParticipant(AUTO_PRIORITY, HasPendingAutoWork);
        activation.OnStopping(() =>
        {
            operation.UnregisterAutoParticipant();
            FrameworkManager.Instance().Unreg(OnAutoUpdate);
        });
        if (!FrameworkManager.Instance().Reg(OnAutoUpdate, AUTO_POLL_INTERVAL_MS))
        {
            operation.UnregisterAutoParticipant();
            throw new InvalidOperationException("AutoRepair update registration failed.");
        }

        var menuEntry = new RepairTargetMenuEntry(this);
        activation.OnStopping(() => ContextMenuManager.Instance().Unreg(menuEntry));
        ContextMenuManager.Instance().Reg(menuEntry);
    }

    protected override void OnStop()
    {
        operation.UnregisterAutoParticipant();
        tasks = null;
        wasInDuty = false;
        idleSinceTick = 0;
        autoCooldownUntilTick = 0;
        autoTriggered = false;
        nextIncomingAcceptTick = 0;
        nextCatalystConfirmTick = 0;
        incomingAcceptWindowUntilTick = 0;
    }

    protected override bool OnInterruptAutomation()
    {
        if (!IsBusy)
            return false;
        Finish(OperationState.Cancelled, "cancelled");
        return true;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        if (!Panel.Draw(this, config))
            return false;
        autoCooldownUntilTick = 0;
        return true;
    }

    public override bool ResetSettings()
    {
        var changed = false;
        if (config.ThresholdPercent != 20)
        {
            config.ThresholdPercent = 20;
            changed = true;
        }
        if (config.Mode != MODE_SELF)
        {
            config.Mode = MODE_SELF;
            changed = true;
        }
        if (TryGetCurrentCharacterID(out var contentID) && config.Characters.Remove(contentID))
            changed = true;
        if (!changed)
            return false;
        autoCooldownUntilTick = 0;
        return true;
    }

    public override bool TryHandleCommand
    (
        string command,
        string arguments
    )
    {
        if (!string.Equals(command, "repair", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(arguments))
            return false;

        var threshold = Math.Clamp(config.ThresholdPercent, 1, 100);
        if (!TryStartInternal(threshold, config.Mode, false, out _, out _))
            OmniNotifier.ChatError(OmniLoc.Get(this, "Unavailable"));
        return true;
    }

    public bool TryStart(int thresholdPercent, string mode, out string operationID, out string error) =>
        TryStartInternal(thresholdPercent, mode, false, out operationID, out error);

    private bool TryStartInternal
    (
        int        thresholdPercent,
        string     mode,
        bool       isAuto,
        out string operationID,
        out string error
    )
    {
        operationID = string.Empty;
        error = "invalid_argument";
        if (thresholdPercent is < 1 or > 100 ||
            mode is not (MODE_SELF or MODE_NEARBY_NPC or MODE_AUTO or MODE_PLAYER_REQUEST))
            return false;
        if (tasks is null || tasks.IsBusy)
        {
            error = "busy";
            return false;
        }
        if (IsNativeRepairBusy())
        {
            error = "repair_window_busy";
            return false;
        }
        if (!operation.TryBegin(IsEnabled && !Activation.IsStopping, "repair", out operationID, out error,
                allowMounted: mode is MODE_NEARBY_NPC or MODE_AUTO))
            return false;
        try
        {
            autoTriggered = isAuto;
            pendingRepair = false;
            interacting = false;
            npcRepair = false;
            playerRequest = false;
            ownedRepairAddonID = 0;
            ownedRepairRequestAddonID = 0;
            targetRepairPlayerEntityID = 0;
            nextPlayerRequestClickTick = 0;
            playerRequestClosedAtTick = 0;
            travelOperationID = string.Empty;
            targetMender = null;
            nextMenuSelectTick = 0;
            var conditionThreshold = thresholdPercent * 300;
            if (!TryBuildRepairPlan(conditionThreshold, mode, out var plan, out var planError))
            {
                Finish(OperationState.Failed, planError);
                return true;
            }
            if (plan.Pages.Count == 0)
            {
                Finish(OperationState.Succeeded);
                return true;
            }
            npcRepair = plan.Kind == RepairExecutionKind.NPC;
            playerRequest = plan.Kind == RepairExecutionKind.PlayerRequest;
            if (!npcRepair && DalamudServices.Condition[ConditionFlag.Mounted])
            {
                Finish(OperationState.Failed, "player_busy");
                return true;
            }
            if (playerRequest)
            {
                var repairPlayer = FindReachableRepairPlayer();
                if (repairPlayer is null)
                {
                    Finish(OperationState.Failed, "repair_player_unavailable");
                    return true;
                }
                targetRepairPlayerEntityID = repairPlayer.EntityID;
                tasks.Enqueue(OpenPlayerRepairRequest);
                tasks.Enqueue(SubmitPlayerRepairRequest, timeoutMS: PLAYER_REQUEST_OPEN_TIMEOUT_MS);
                tasks.Enqueue(() => WaitForPlayerRepairConfirmation(plan.Pages), timeoutMS: PLAYER_REQUEST_CONFIRM_TIMEOUT_MS);
                tasks.Enqueue(() => Finish(OperationState.Succeeded));
                return true;
            }
            if (npcRepair)
            {
                if (FindReachableMender() is null)
                {
                    if (DalamudServices.Condition.IsBoundByDuty || travel is null ||
                        !TryFindNearestMender(out var destination))
                    {
                        Finish(OperationState.Failed, "nearby_mender_unavailable");
                        return true;
                    }
                    if (!travel.TryStart(operationID,
                            new QuestTravelTarget(destination.TerritoryID, destination.Position, MENDER_TRAVEL_RADIUS, true)
                            {
                                PreferTeleport = true
                            }, out var travelError))
                    {
                        Finish(OperationState.Failed, travelError ?? "nearby_mender_unavailable");
                        return true;
                    }
                    travelOperationID = operationID;
                    targetMender = destination;
                    tasks.Enqueue(WaitForMenderTravel, timeoutMS: TRAVEL_TIMEOUT_MS);
                }

                tasks.Enqueue(OpenMender);
                tasks.Enqueue(WaitForMender);
            }
            foreach (var page in plan.Pages)
            {
                if (npcRepair)
                    tasks.Enqueue(() => RepairPageNPC(page));
                else
                    tasks.Enqueue(() => RepairSelfPage(page));
                tasks.Enqueue(() => WaitForRepairConfirmation([page]));
            }
            tasks.Enqueue(() => Finish(OperationState.Succeeded));
        }
        catch
        {
            Finish(OperationState.Failed, "initialization_failed");
        }
        return true;
    }

    public OperationSnapshot? GetOperation(string operationID) => operation.Tracker.Get(operationID);

    public bool CancelOperation(string operationID)
    {
        if (!operation.Owns(operationID))
            return false;
        Finish(OperationState.Cancelled, "cancelled");
        return true;
    }

    private void OnAutoUpdate(IFramework framework)
    {
        if (Activation.IsStopping || DalamudServices.IsUnloading)
        {
            idleSinceTick = 0;
            return;
        }

        var now = Environment.TickCount64;
        if (!IsBusy && !playerRequest && featureGate.CanUsePrivateFeature(out _))
            HandleIncomingRepairRequest(now);

        if (tasks is not { IsBusy: false })
        {
            idleSinceTick = 0;
            return;
        }

        var inDuty = EquipmentOperation.IsInDuty();
        if (inDuty)
        {
            wasInDuty = true;
            idleSinceTick = 0;
            return;
        }

        if (wasInDuty)
        {
            wasInDuty = false;
            autoCooldownUntilTick = 0;
            idleSinceTick = 0;
        }

        if (IsBusy || operation.IsCoordinatorBusy || operation.IsAutoCoolingDown ||
            operation.HasHigherPriorityAutoPending(AUTO_PRIORITY) ||
            IsAutomationRunning?.Invoke() == true ||
            !EquipmentOperation.IsIdleForAutomation() ||
            IsEquipmentWindowBusy())
        {
            idleSinceTick = 0;
            return;
        }

        if (idleSinceTick == 0)
        {
            idleSinceTick = now;
            return;
        }

        if (now - idleSinceTick < AUTO_IDLE_DELAY_MS || now < autoCooldownUntilTick)
            return;

        var threshold = Math.Clamp(config.ThresholdPercent, 1, 100);
        if (!TryBuildRepairPlan(threshold * 300, config.Mode, out var plan, out var planError))
        {
            if (planError == "self_repair_unavailable")
                autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
            return;
        }

        if (plan.Pages.Count == 0)
            return;

        if (plan.Kind == RepairExecutionKind.PlayerRequest)
        {
            if (FindReachableRepairPlayer() is null)
                return;
        }
        else if (plan.Kind == RepairExecutionKind.NPC && FindReachableMender() is null)
        {
            if (DalamudServices.Condition.IsBoundByDuty)
                return;
            if (travel is null || !TryFindNearestMender(out _))
            {
                autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
                return;
            }
        }

        idleSinceTick = 0;
        if (!TryStartInternal(threshold, config.Mode, true, out _, out _))
            autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
    }

    private bool HasPendingAutoWork()
    {
        if (!IsEnabled || Activation.IsStopping || DalamudServices.IsUnloading || tasks is not { IsBusy: false })
            return false;
        if (EquipmentOperation.IsInDuty() || Environment.TickCount64 < autoCooldownUntilTick)
            return false;
        if (IsEquipmentWindowBusy())
            return false;

        var threshold = Math.Clamp(config.ThresholdPercent, 1, 100);
        if (!TryBuildRepairPlan(threshold * 300, config.Mode, out var plan, out _) || plan.Pages.Count == 0)
            return false;

        if (plan.Kind == RepairExecutionKind.PlayerRequest)
            return FindReachableRepairPlayer() is not null;

        if (plan.Kind == RepairExecutionKind.NPC &&
            FindReachableMender() is null &&
            (DalamudServices.Condition.IsBoundByDuty || travel is null || !TryFindNearestMender(out _)))
            return false;

        return true;
    }

    private bool TryBuildRepairPlan
    (
        int            conditionThreshold,
        string         mode,
        out RepairPlan plan,
        out string     error
    )
    {
        plan = default;
        error = string.Empty;

        var manager = InventoryManager.Instance();
        if (manager == null)
        {
            error = "inventory_unavailable";
            return false;
        }

        if (!TryCollectPageTargets(manager, EquippedPage, conditionThreshold, out var equippedItems))
        {
            error = "inventory_unavailable";
            return false;
        }

        if (mode == MODE_PLAYER_REQUEST)
        {
            if (!HasTriggeredTarget(equippedItems, false))
            {
                plan = new([], RepairExecutionKind.PlayerRequest);
                return true;
            }

            var equippedPages = BuildPagePlans(equippedItems, [], false, false);
            plan = new(equippedPages, RepairExecutionKind.PlayerRequest);
            return true;
        }

        var otherPageItems = new List<RepairTarget>[OtherPages.Length];
        for (var index = 0; index < OtherPages.Length; index++)
        {
            if (!TryCollectPageTargets(manager, OtherPages[index], conditionThreshold, out var pageItems))
            {
                error = "inventory_unavailable";
                return false;
            }
            otherPageItems[index] = pageItems;
        }

        var hasAnyTrigger = HasTriggeredTarget(equippedItems, false);
        if (!hasAnyTrigger)
        {
            for (var index = 0; index < otherPageItems.Length; index++)
            {
                if (HasTriggeredTarget(otherPageItems[index], false))
                {
                    hasAnyTrigger = true;
                    break;
                }
            }
        }

        if (!hasAnyTrigger)
        {
            plan = new([], RepairExecutionKind.Self);
            return true;
        }

        if (mode == MODE_SELF)
        {
            var equippedSelfTriggered = HasTriggeredTarget(equippedItems, true);
            var otherSelfTriggered = false;
            for (var index = 0; index < otherPageItems.Length; index++)
            {
                if (HasTriggeredTarget(otherPageItems[index], true))
                {
                    otherSelfTriggered = true;
                    break;
                }
            }

            if (!equippedSelfTriggered && !otherSelfTriggered)
            {
                error = "self_repair_unavailable";
                return false;
            }

            var selfPages = BuildPagePlans(equippedItems, otherPageItems, otherSelfTriggered, true);
            if (selfPages.Count == 0 || !CanSelfRepairPages(selfPages))
            {
                error = "self_repair_unavailable";
                return false;
            }

            plan = new(selfPages, RepairExecutionKind.Self);
            return true;
        }

        var otherTriggered = false;
        for (var index = 0; index < otherPageItems.Length; index++)
        {
            if (HasTriggeredTarget(otherPageItems[index], false))
            {
                otherTriggered = true;
                break;
            }
        }

        var pages = BuildPagePlans(equippedItems, otherPageItems, otherTriggered, false);
        if (pages.Count == 0)
        {
            plan = new([], RepairExecutionKind.Self);
            return true;
        }

        if (mode == MODE_NEARBY_NPC)
        {
            plan = new(pages, RepairExecutionKind.NPC);
            return true;
        }

        // 自行修理优先：先尝试自行修理 -> 无法自行修理时尝试委托 45m 内已添加玩家修理（仅限已装备物品） -> 否则回退至最近 NPC 修理
        if (CanSelfRepairPages(pages))
        {
            plan = new(pages, RepairExecutionKind.Self);
            return true;
        }

        if (HasTriggeredTarget(equippedItems, false) && FindReachableRepairPlayer() is not null)
        {
            var equippedPages = BuildPagePlans(equippedItems, [], false, false);
            plan = new(equippedPages, RepairExecutionKind.PlayerRequest);
            return true;
        }

        plan = new(pages, RepairExecutionKind.NPC);
        return true;
    }

    private static bool TryCollectPageTargets
    (
        InventoryManager*      manager,
        RepairPageDefinition   page,
        int                    conditionThreshold,
        out List<RepairTarget> targets
    )
    {
        targets = [];
        foreach (var containerType in page.Containers)
        {
            var container = manager->GetInventoryContainer(containerType);
            if (container == null || !container->IsLoaded)
            {
                if (containerType == InventoryType.ArmoryWaist)
                    continue;
                return false;
            }
            for (var index = 0; index < container->Size; index++)
            {
                var item = container->GetInventorySlot(index);
                if (item == null || item->IsSymbolic || item->ItemId == 0 ||
                    (item->Flags & InventoryItem.ItemFlags.Collectable) != 0 ||
                    item->Condition >= REPAIRABLE_CONDITION)
                    continue;
                if (!LuminaGetter.TryGetRow<Item>(item->GetBaseItemId(), out var data) ||
                    data.EquipSlotCategory.RowId == 0 ||
                    data.ClassJobRepair.RowId == 0 ||
                    data.ItemRepair.RowId == 0)
                    continue;
                var requiredLevel = Math.Max(1, data.LevelEquip - 10);
                var canSelfRepairByLevel = LocalPlayerState.GetClassJobLevel(data.ClassJobRepair.RowId) >= requiredLevel;
                targets.Add(new(
                    containerType,
                    (ushort)index,
                    item->ItemId,
                    (byte)item->Flags,
                    item->Condition,
                    data.ItemRepair.RowId,
                    item->Condition < conditionThreshold,
                    canSelfRepairByLevel));
            }
        }
        return true;
    }

    private static bool HasTriggeredTarget(List<RepairTarget> items, bool requireSelfRepairable)
    {
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item.IsTriggered && (!requireSelfRepairable || item.CanSelfRepairByLevel))
                return true;
        }
        return false;
    }

    private static List<RepairPagePlan> BuildPagePlans
    (
        List<RepairTarget>   equippedItems,
        List<RepairTarget>[] otherPageItems,
        bool                 includeAllPages,
        bool                 onlySelfRepairable
    )
    {
        List<RepairPagePlan> pages = [];
        AddPagePlanIfNonEmpty(pages, EquippedPage, equippedItems, onlySelfRepairable);
        if (!includeAllPages)
            return pages;

        for (var index = 0; index < OtherPages.Length; index++)
            AddPagePlanIfNonEmpty(pages, OtherPages[index], otherPageItems[index], onlySelfRepairable);
        return pages;
    }

    private static void AddPagePlanIfNonEmpty
    (
        List<RepairPagePlan> pages,
        RepairPageDefinition page,
        List<RepairTarget>   items,
        bool                 onlySelfRepairable
    )
    {
        List<RepairTarget> filtered = [];
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (!onlySelfRepairable || item.CanSelfRepairByLevel)
                filtered.Add(item);
        }
        if (filtered.Count > 0)
            pages.Add(new(page.PageIndex, page.IsEquipped, filtered));
    }

    private static bool CanSelfRepairPages(IReadOnlyList<RepairPagePlan> pages)
    {
        var resources = LuminaGetter.Get<ItemRepairResource>()
            .Where(row => row.Item.RowId != 0)
            .OrderBy(row => row.RowId)
            .ToDictionary(row => row.RowId, row => LocalPlayerState.GetItemCount(row.Item.RowId));
        foreach (var page in pages)
        {
            foreach (var target in page.Targets)
            {
                if (!target.CanSelfRepairByLevel)
                    return false;
                var resource = resources.FirstOrDefault(pair => pair.Key >= target.RepairResourceID && pair.Value > 0);
                if (resource.Key == 0)
                    return false;
                resources[resource.Key]--;
            }
        }
        return true;
    }

    private bool WaitForMenderTravel()
    {
        if (!operation.IsBusy)
            return true;
        if (!featureGate.CanUsePrivateFeature(out _))
        {
            Finish(OperationState.Failed, "access_denied");
            return true;
        }
        if (travel is null || travelOperationID.Length == 0)
        {
            Finish(OperationState.Failed, "navigation_failed");
            return true;
        }
        var status = travel.Tick(travelOperationID);
        if (status.State == QuestWorkState.Running)
            return false;
        travelOperationID = string.Empty;
        if (status.State == QuestWorkState.Succeeded)
            return true;
        Finish(OperationState.Failed, status.Error ?? "navigation_failed");
        return true;
    }

    private bool OpenMender()
    {
        if (!CanContinue())
            return true;
        if (interacting)
        {
            // 骑乘时交互被拒，由“自动上下坐骑”下坐骑后重放交互
            var repair = Addons.Repair;
            var menu = Addons.SelectIconString;
            if ((repair != null && repair->IsVisible) || (menu != null && menu->IsVisible))
                return true;
            if (DalamudServices.Condition[ConditionFlag.Mounted])
                return false;
        }
        if (!IsAbleToOpenMender())
            return false;
        if (IsNativeRepairBusy())
        {
            Finish(OperationState.Failed, "repair_window_busy");
            return true;
        }
        if (DalamudServices.ObjectTable.LocalPlayer is null)
        {
            Finish(OperationState.Failed, "character_unavailable");
            return true;
        }
        var npc = FindReachableMender(targetMender?.NPCID ?? 0) ?? FindReachableMender();
        if (npc is null)
        {
            if (targetMender is not null)
                return false;
            Finish(OperationState.Failed, "nearby_mender_unavailable");
            return true;
        }
        interacting = true;
        nextMenuSelectTick = 0;
        if (npc.Interact())
            return true;
        if (DalamudServices.Condition[ConditionFlag.Mounted] || targetMender is not null)
            return false;
        Finish(OperationState.Failed, "nearby_mender_unavailable");
        return true;
    }

    private bool WaitForMender()
    {
        if (!CanContinue())
            return true;
        var addon = Addons.Repair;
        if (addon != null && addon->IsAddonAndNodesReady() && addon->IsVisible)
        {
            ownedRepairAddonID = addon->Id;
            return true;
        }
        var menu = Addons.SelectIconString;
        if (menu != null && menu->IsAddonAndNodesReady() && menu->IsVisible)
        {
            var now = Environment.TickCount64;
            if (now >= nextMenuSelectTick && RepairMenuText.Value.Length > 0 &&
                AddonSelectIconStringEvent.Select(RepairMenuText.Value))
                nextMenuSelectTick = now + 350;
        }
        return false;
    }

    private bool RepairPageNPC(RepairPagePlan page)
    {
        if (!CanContinue())
            return true;
        var addon = Addons.Repair;
        if (addon == null || !addon->IsVisible || addon->Id != ownedRepairAddonID)
        {
            Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "repair_window_closed");
            return true;
        }
        // NPC 修理界面打开期间玩家处于事件交互状态，只以界面就绪作为发送条件
        if (!addon->IsAddonAndNodesReady())
            return false;
        if (!TryCheckPageNeedsRepair(page, out var needsRepair) || !needsRepair)
            return true;
        if (page.IsEquipped)
            RepairCommand.RepairEquippedNPC();
        else
            RepairCommand.RepairPageNPC((RepairCommand.RepairPageCategory)page.PageIndex);
        InventoryCommand.Refresh();
        pendingRepair = true;
        return true;
    }

    private bool RepairSelfPage(RepairPagePlan page)
    {
        if (!CanContinue())
            return true;
        if (!IsAbleToRepair())
            return false;
        if (!TryCheckPageNeedsRepair(page, out var needsRepair) || !needsRepair)
            return true;
        var manager = RepairManager.Instance();
        var dispatched = manager != null && (page.IsEquipped
            ? manager->RepairEquipped(false)
            : manager->RepairAllItems(false, page.PageIndex, 0));
        if (!dispatched)
        {
            Finish(OperationState.Failed, "repair_rejected");
            return true;
        }
        pendingRepair = true;
        return true;
    }

    private bool WaitForRepairConfirmation(IReadOnlyList<RepairPagePlan> pages)
    {
        if (!CanContinue())
            return true;
        if (npcRepair && pendingRepair && (Addons.Repair == null || !Addons.Repair->IsVisible ||
                                           Addons.Repair->Id != ownedRepairAddonID))
        {
            Finish(OperationState.Unconfirmed, "repair_window_closed");
            return true;
        }
        if (pendingRepair)
        {
            for (var index = 0; index < pages.Count; index++)
            {
                foreach (var target in pages[index].Targets)
                {
                    var item = GetItem(target);
                    if (item == null)
                    {
                        Finish(OperationState.Unconfirmed, "equipment_changed");
                        return true;
                    }
                    if (item->Condition < REPAIRABLE_CONDITION || item->Condition <= target.Condition)
                        return false;
                }
            }
            pendingRepair = false;
        }
        return npcRepair || IsRepairSettled();
    }

    /// <returns>页面物品已变化时结束操作并返回 false。</returns>
    private bool TryCheckPageNeedsRepair(RepairPagePlan page, out bool needsRepair)
    {
        needsRepair = false;
        foreach (var target in page.Targets)
        {
            var item = GetItem(target);
            if (item == null)
            {
                Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "equipment_changed");
                return false;
            }
            needsRepair |= item->Condition < REPAIRABLE_CONDITION;
        }
        return true;
    }

    private bool OpenPlayerRepairRequest()
    {
        if (!CanContinue())
            return true;
        if (!IsRepairSettled(allowMounted: false) || LocalPlayerState.Instance().IsMoving)
            return false;
        if (IsNativeRepairBusy())
        {
            Finish(OperationState.Failed, "repair_window_busy");
            return true;
        }
        var target = FindReachableRepairPlayer(targetRepairPlayerEntityID) ?? FindReachableRepairPlayer();
        if (target is null)
        {
            Finish(OperationState.Failed, "repair_player_unavailable");
            return true;
        }
        targetRepairPlayerEntityID = target.EntityID;
        interacting = true;
        nextPlayerRequestClickTick = 0;
        playerRequestClosedAtTick = 0;
        RepairCommand.SendRequest(target.EntityID);
        return true;
    }

    private bool SubmitPlayerRepairRequest()
    {
        if (!CanContinue())
            return true;
        var addon = Addons.RepairRequest;
        if (addon == null || !addon->IsVisible || !addon->IsAddonAndNodesReady())
            return false;

        var submitButton = addon->GetComponentButtonById(REPAIR_REQUEST_SUBMIT_BUTTON_ID);
        if (!IsButtonVisible(submitButton))
            return false;

        var submitText = GetButtonText(submitButton);
        if (SubmitRequestText.Value.Length > 0 &&
            !string.Equals(submitText, SubmitRequestText.Value, StringComparison.Ordinal))
            return false;

        ownedRepairRequestAddonID = addon->Id;
        var now = Environment.TickCount64;
        if (now < nextPlayerRequestClickTick)
            return false;

        // 若当前并非全部勾选（按钮显示“全选”），先点一次全选以修理所有耐久不足的已装备物品。
        var selectAllButton = addon->GetComponentButtonById(REPAIR_REQUEST_SELECT_ALL_BUTTON_ID);
        if (IsButtonVisible(selectAllButton) && selectAllButton->IsEnabled &&
            SelectAllText.Value.Length > 0 &&
            string.Equals(GetButtonText(selectAllButton), SelectAllText.Value, StringComparison.Ordinal))
        {
            selectAllButton->Click();
            nextPlayerRequestClickTick = now + 250;
            return false;
        }

        if (!submitButton->IsEnabled)
            return false;

        submitButton->Click();
        nextPlayerRequestClickTick = now + 400;
        pendingRepair = true;
        return true;
    }

    private bool WaitForPlayerRepairConfirmation(IReadOnlyList<RepairPagePlan> pages)
    {
        if (!CanContinue())
            return true;

        var allRepaired = true;
        for (var index = 0; index < pages.Count; index++)
        {
            foreach (var target in pages[index].Targets)
            {
                var item = GetItem(target);
                if (item == null)
                {
                    Finish(OperationState.Unconfirmed, "equipment_changed");
                    return true;
                }
                if (item->Condition < REPAIRABLE_CONDITION && item->Condition <= target.Condition)
                {
                    allRepaired = false;
                    break;
                }
            }
            if (!allRepaired)
                break;
        }

        if (allRepaired)
        {
            pendingRepair = false;
            return true;
        }

        var addon = Addons.RepairRequest;
        var windowOpen = addon != null && addon->IsVisible &&
                         (ownedRepairRequestAddonID == 0 || addon->Id == ownedRepairRequestAddonID);
        if (!windowOpen)
        {
            var now = Environment.TickCount64;
            if (playerRequestClosedAtTick == 0)
            {
                playerRequestClosedAtTick = now;
                return false;
            }
            if (now - playerRequestClosedAtTick >= 1_000)
            {
                Finish(OperationState.Failed, "repair_request_cancelled");
                return true;
            }
        }
        else
        {
            playerRequestClosedAtTick = 0;
        }

        return false;
    }

    private void HandleIncomingRepairRequest(long now)
    {
        var addon = Addons.RepairRequest;
        var requestVisible = addon != null && addon->IsVisible;
        if (requestVisible && addon->IsAddonAndNodesReady())
        {
            var acceptButton = addon->GetComponentButtonById(REPAIR_REQUEST_SUBMIT_BUTTON_ID);
            var selectAllButton = addon->GetComponentButtonById(REPAIR_REQUEST_SELECT_ALL_BUTTON_ID);
            if (IsButtonVisible(acceptButton) && acceptButton->IsEnabled &&
                !IsButtonVisible(selectAllButton) &&
                AcceptRequestText.Value.Length > 0 &&
                string.Equals(GetButtonText(acceptButton), AcceptRequestText.Value, StringComparison.Ordinal))
            {
                incomingAcceptWindowUntilTick = now + 6_000;
                if (now >= nextIncomingAcceptTick)
                {
                    acceptButton->Click();
                    nextIncomingAcceptTick = now + 400;
                }
            }
        }

        // 受托修理缺少对应等级暗物质时，自动确认“缺少所需触媒，确定要使用上级触媒代替吗？”。
        if ((requestVisible || now < incomingAcceptWindowUntilTick) &&
            now >= nextCatalystConfirmTick &&
            HigherCatalystConfirmText.Value.Length > 0 &&
            AddonSelectYesnoEvent.ClickYes(HigherCatalystConfirmText.Value))
        {
            nextCatalystConfirmTick = now + 400;
        }
    }

    private IPlayerCharacter? FindReachableRepairPlayer(uint preferredEntityID = 0)
    {
        var localPlayer = DalamudServices.ObjectTable.LocalPlayer;
        if (localPlayer is null || !TryGetCurrentCharacterID(out var ownerContentID))
            return null;
        if (!config.Characters.TryGetValue(ownerContentID, out var targets) || targets.Count == 0)
            return null;

        var localPos = localPlayer.Position;
        var maxRangeSq = PLAYER_REQUEST_RANGE * PLAYER_REQUEST_RANGE;
        IPlayerCharacter? best = null;
        var bestDistSq = float.PositiveInfinity;

        foreach (var obj in DalamudServices.ObjectTable)
        {
            if (obj is not IPlayerCharacter other ||
                other.GameObjectID == localPlayer.GameObjectID ||
                other.IsDead || !other.IsTargetable)
                continue;
            if (preferredEntityID != 0 && other.EntityID != preferredEntityID)
                continue;
            var distSq = Vector3.DistanceSquared(localPos, other.Position);
            if (distSq > maxRangeSq || distSq >= bestDistSq)
                continue;

            var name = other.Name.Trim();
            var worldID = (ushort)other.HomeWorld.RowId;
            if (!IsEnabledRepairTarget(targets, name, worldID))
                continue;

            bestDistSq = distSq;
            best = other;
        }

        return best;
    }

    private static bool IsButtonVisible(AtkComponentButton* button) =>
        button != null && button->OwnerNode != null && button->OwnerNode->AtkResNode.IsVisible();

    private static string GetButtonText(AtkComponentButton* button) =>
        button != null && button->ButtonTextNode != null
            ? button->ButtonTextNode->NodeText.ToString().Trim()
            : string.Empty;

    private bool CanContinue()
    {
        if (!operation.IsBusy)
            return false;
        if (operation.Validate(out var error, interacting, npcRepair || playerRequest))
            return true;
        Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, error);
        return false;
    }

    private static IGameObject? FindReachableMender(uint preferredNPCID = 0)
    {
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
            return null;
        var playerPosition = player.Position;
        // 修理 NPC 在 25m 内即可交互；原生范围检查可能被交互限制类 Hook 放行，不作为依据
        return DalamudServices.ObjectTable
            .Where(gameObject =>
                gameObject.IsTargetable &&
                Vector3.DistanceSquared(playerPosition, gameObject.Position) <=
                MENDER_INTERACT_DISTANCE * MENDER_INTERACT_DISTANCE &&
                (preferredNPCID == 0 || gameObject.DataID == preferredNPCID) &&
                LuminaGetter.TryGetRow<ENpcBase>(gameObject.DataID, out var data) &&
                data.ENpcData.Any(entry => entry.RowId == REPAIR_EVENT_ID))
            .MinBy(gameObject => Vector3.DistanceSquared(playerPosition, gameObject.Position));
    }

    private static bool TryFindNearestMender(out MenderLocation best)
    {
        best = default;
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
            return false;
        var currentTerritory = DalamudServices.ClientState.TerritoryType;
        var unlockedCosts = new Dictionary<uint, uint>();
        foreach (var entry in DalamudServices.AetheryteList)
        {
            if (entry.TerritoryID == 0 || entry.SubIndex != 0 || entry.Ward != 0 || entry.Plot != 0 ||
                entry.IsSharedHouse || entry.IsApartment ||
                entry.AetheryteData.ValueNullable is not { IsAetheryte: true })
                continue;
            if (!unlockedCosts.TryGetValue(entry.TerritoryID, out var existing) || entry.GilCost < existing)
                unlockedCosts[entry.TerritoryID] = entry.GilCost;
        }

        var found = false;
        var bestCost = uint.MaxValue;
        var bestSameTerritory = int.MaxValue;
        var bestPureRank = int.MaxValue;
        var bestDistance = float.MaxValue;
        foreach (var mender in MenderCatalog.Value)
        {
            uint cost;
            int sameTerritory;
            float distance;
            if (mender.TerritoryID == currentTerritory)
            {
                cost = 0;
                sameTerritory = 0;
                distance = Vector3.Distance(player.Position, mender.Position);
            }
            else if (unlockedCosts.TryGetValue(mender.TerritoryID, out cost))
            {
                sameTerritory = 1;
                distance = mender.DistanceToAetheryte;
            }
            else
            {
                continue;
            }

            var pureRank = mender.IsPureMender ? 0 : 1;
            if (cost > bestCost ||
                cost == bestCost && sameTerritory > bestSameTerritory ||
                cost == bestCost && sameTerritory == bestSameTerritory && pureRank > bestPureRank ||
                cost == bestCost && sameTerritory == bestSameTerritory && pureRank == bestPureRank && distance >= bestDistance)
                continue;

            found = true;
            best = mender;
            bestCost = cost;
            bestSameTerritory = sameTerritory;
            bestPureRank = pureRank;
            bestDistance = distance;
        }

        return found;
    }

    private static MenderLocation[] BuildMenderCatalog()
    {
        var excludedNPCIDs = new HashSet<uint>();
        if (LuminaGetter.TryGetRow<CustomTalk>(REPAIR_EVENT_ID, out var repairTalk))
        {
            foreach (var script in repairTalk.Script)
            {
                if (script.ScriptArg != 0 &&
                    script.ScriptInstruction.ToString().StartsWith("ENPC_", StringComparison.Ordinal))
                    excludedNPCIDs.Add(script.ScriptArg);
            }
        }

        var aetherytesByTerritory = new Dictionary<uint, List<Vector3>>();
        foreach (var aetheryte in LuminaGetter.Get<Aetheryte>())
        {
            if (aetheryte.RowId <= 1 || !aetheryte.IsAetheryte || aetheryte.Invisible || aetheryte.PlaceName.RowId == 0)
                continue;
            var record = AetheryteRecord.Parse(aetheryte);
            if (record is null || record.ZoneID == 0)
                continue;
            if (!aetherytesByTerritory.TryGetValue(record.ZoneID, out var list))
            {
                list = [];
                aetherytesByTerritory[record.ZoneID] = list;
            }
            list.Add(record.Position);
        }

        var result = new List<MenderLocation>();
        var seen = new HashSet<(uint TerritoryID, uint NPCID)>();
        foreach (var territory in LuminaGetter.Get<TerritoryType>())
        {
            if (territory.RowId == 0 || territory.Bg.IsEmpty ||
                territory.TerritoryIntendedUse.RowId is not (0 or 1 or 23) ||
                territory.RowId is 886 or 1237 or 1291 ||
                !territory.TryGetLGB(LGBFileType.PlanEvent, out var lgb))
                continue;
            aetherytesByTerritory.TryGetValue(territory.RowId, out var aetherytes);
            foreach (var instance in lgb.GetInstanceObjects(LayerEntryType.EventNPC))
            {
                var npcID = ((LayerCommon.ENPCInstanceObject)instance.Object).ParentData.ParentData.BaseId;
                if (npcID == 0 || excludedNPCIDs.Contains(npcID) ||
                    !seen.Add((territory.RowId, npcID)) ||
                    !LuminaGetter.TryGetRow<ENpcBase>(npcID, out var enpc))
                    continue;
                var hasRepair = false;
                var otherHandlers = false;
                foreach (var entry in enpc.ENpcData)
                {
                    if (entry.RowId == 0)
                        continue;
                    if (entry.RowId == REPAIR_EVENT_ID)
                        hasRepair = true;
                    else
                        otherHandlers = true;
                }
                if (!hasRepair)
                    continue;
                var position = new Vector3(
                    instance.Transform.Translation.X,
                    instance.Transform.Translation.Y,
                    instance.Transform.Translation.Z);
                var distanceToAetheryte = float.MaxValue;
                if (aetherytes is not null)
                {
                    foreach (var aetherytePos in aetherytes)
                        distanceToAetheryte = MathF.Min(distanceToAetheryte, Vector3.Distance(position, aetherytePos));
                }
                result.Add(new(territory.RowId, npcID, position, !otherHandlers, distanceToAetheryte));
            }
        }
        return [.. result];
    }

    private static bool IsNativeRepairBusy()
    {
        if ((Addons.Repair != null && Addons.Repair->IsVisible) ||
            (Addons.RepairRequest != null && Addons.RepairRequest->IsVisible))
            return true;
        var agent = AgentRepair.Instance();
        return agent != null && agent->RepairAutoAddonId != 0;
    }

    private static bool IsEquipmentWindowBusy()
    {
        if (IsNativeRepairBusy())
            return true;
        var materialize = Addons.Materialize;
        var dialog = Addons.MaterializeDialog;
        return (materialize != null && materialize->IsVisible) || (dialog != null && dialog->IsVisible);
    }

    private static bool IsAbleToOpenMender()
    {
        if (!IsRepairSettled(allowMounted: true))
            return false;
        return !LocalPlayerState.Instance().IsMoving;
    }

    private static bool IsAbleToRepair()
    {
        if (!IsRepairSettled())
            return false;

        var actionManager = ActionManager.Instance();
        return !LocalPlayerState.Instance().IsMoving &&
               actionManager != null &&
               actionManager->GetActionStatus(ActionType.GeneralAction, REPAIR_GENERAL_ACTION_ID) == 0;
    }

    private static bool IsRepairSettled(bool allowMounted = false)
    {
        if (!UIModule.IsScreenReady() || GameState.IsInPVPInstance)
            return false;

        var condition = DalamudServices.Condition;
        if ((!allowMounted && condition[ConditionFlag.Mounted]) || condition[ConditionFlag.RidingPillion] ||
            condition[ConditionFlag.Gathering] || condition[ConditionFlag.Crafting] ||
            condition[ConditionFlag.Occupied39] || condition[ConditionFlag.Occupied] ||
            condition[ConditionFlag.MeldingMateria] || condition.IsCasting ||
            condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.OccupiedInQuestEvent])
            return false;

        if (DalamudServices.ObjectTable.LocalPlayer is not { IsDead: false, IsCasting: false })
            return false;

        var actionManager = ActionManager.Instance();
        return actionManager != null && actionManager->AnimationLock <= 0;
    }

    private static InventoryItem* GetItem(RepairTarget target)
    {
        var manager = InventoryManager.Instance();
        var container = manager == null ? null : manager->GetInventoryContainer(target.Container);
        var item = container == null || !container->IsLoaded ? null : container->GetInventorySlot(target.Slot);
        return item != null && !item->IsSymbolic && item->ItemId == target.ItemID && (byte)item->Flags == target.Flags
            ? item
            : null;
    }

    private void Finish(OperationState state, string error = "")
    {
        try
        {
            if (travelOperationID.Length > 0)
                travel?.Cancel(travelOperationID);
            tasks?.Abort();
            var addon = Addons.Repair;
            if (ownedRepairAddonID != 0 && addon != null && addon->Id == ownedRepairAddonID &&
                operation.Tracker.Current?.CharacterContentID == DalamudServices.PlayerState.ContentId)
                addon->Close(true);
            var requestAddon = Addons.RepairRequest;
            if (playerRequest && ownedRepairRequestAddonID != 0 && requestAddon != null &&
                requestAddon->Id == ownedRepairRequestAddonID && requestAddon->IsVisible &&
                operation.Tracker.Current?.CharacterContentID == DalamudServices.PlayerState.ContentId)
            {
                if (state != OperationState.Succeeded)
                    RepairCommand.CancelRequest();
                requestAddon->Close(true);
            }
        }
        finally
        {
            var wasAuto = autoTriggered;
            autoTriggered = false;
            travelOperationID = string.Empty;
            targetMender = null;
            nextMenuSelectTick = 0;
            ownedRepairAddonID = 0;
            ownedRepairRequestAddonID = 0;
            targetRepairPlayerEntityID = 0;
            nextPlayerRequestClickTick = 0;
            playerRequestClosedAtTick = 0;
            interacting = false;
            pendingRepair = false;
            npcRepair = false;
            playerRequest = false;
            if (wasAuto)
            {
                idleSinceTick = 0;
                if (state != OperationState.Succeeded)
                    autoCooldownUntilTick = Environment.TickCount64 + AUTO_FAILURE_COOLDOWN_MS;
            }
            operation.Complete(state, error);
        }
    }

    private ContextMenuItem? CreateMenuItem(ContextMenuOpenedArgs args)
    {
        if (!IsEnabled ||
            Activation.IsStopping ||
            DalamudServices.IsUnloading ||
            !featureGate.CanUsePrivateFeature(out _) ||
            !TryGetCurrentCharacterID(out var ownerContentID) ||
            !TryResolveTargetPlayer(args, ownerContentID, out var playerName, out var worldID))
            return null;

        var menuTitle = OmniLoc.Get(this, "Menu");
        var alreadyEnabled = config.Characters.TryGetValue(ownerContentID, out var targets) &&
                             IsEnabledRepairTarget(targets, playerName, worldID);
        var label = alreadyEnabled
            ? string.Format(OmniLoc.Get(this, "MenuAdded"), menuTitle)
            : menuTitle;

        return new()
        {
            Name = label,
            Prefix = OmniContextMenu.Prefix,
            IsEnabled = !alreadyEnabled,
            OnClicked = _ => AddTargetFromContextMenu(playerName, worldID)
        };
    }

    private void AddTargetFromContextMenu(string playerName, ushort worldID)
    {
        if (!IsEnabled ||
            Activation.IsStopping ||
            DalamudServices.IsUnloading ||
            !featureGate.CanUsePrivateFeature(out _) ||
            !TryGetCurrentCharacterID(out var ownerContentID))
            return;

        if (!config.Characters.TryGetValue(ownerContentID, out var targets))
        {
            targets = [];
            config.Characters[ownerContentID] = targets;
        }

        var updated = false;
        for (var index = 0; index < targets.Count; index++)
        {
            var entry = targets[index];
            if (entry.WorldID != worldID ||
                !string.Equals(entry.PlayerName, playerName, StringComparison.Ordinal))
                continue;
            if (entry.Enabled)
                return;
            entry.Enabled = true;
            updated = true;
            break;
        }

        if (!updated)
        {
            targets.Add(new()
            {
                Enabled = true,
                PlayerName = playerName,
                WorldID = worldID
            });
        }

        autoCooldownUntilTick = 0;
        saveConfig?.Invoke();
        OmniNotifier.Chat(BuildNotificationMessage(OmniLoc.Get(this, "Notify.TargetAdded"), playerName, worldID));
    }

    private static bool TryGetCurrentCharacterID(out ulong contentID)
    {
        contentID = 0;
        if (!DalamudServices.ClientState.IsLoggedIn || !DalamudServices.PlayerState.IsLoaded)
            return false;
        contentID = DalamudServices.PlayerState.ContentId;
        return contentID != 0;
    }

    private static bool IsEnabledRepairTarget(List<PlayerRepairTarget> targets, string playerName, ushort worldID)
    {
        for (var index = 0; index < targets.Count; index++)
        {
            var target = targets[index];
            if (target.Enabled &&
                target.WorldID == worldID &&
                string.Equals(target.PlayerName, playerName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool TryResolveTargetPlayer
    (
        ContextMenuOpenedArgs args,
        ulong                 ownerContentID,
        out string            playerName,
        out ushort            worldID
    )
    {
        playerName = string.Empty;
        worldID = 0;

        if (args.DefaultAgentContext == null ||
            args.InventoryAgentContext != null ||
            args.TargetItemID != 0)
            return false;

        var addonName = args.Addon == null ? null : args.Addon->NameString;
        if (!IsSupportedContextAddon(addonName))
            return false;

        if (IsChatLogAddon(addonName) && IsChatTabMenu(args.DefaultAgentContext))
            return false;

        if (args.TargetObjectID != 0 &&
            DalamudServices.ObjectTable.SearchByID(args.TargetObjectID) is { } targetObject)
        {
            if (targetObject is not IPlayerCharacter targetPlayer)
                return false;
            playerName = targetPlayer.Name.Trim();
            worldID = (ushort)targetPlayer.HomeWorld.RowId;
        }
        else if (args.TargetCharacter != null)
        {
            playerName = args.TargetCharacter->NameString.Trim();
            worldID = args.TargetCharacter->HomeWorld;
        }
        else if (!string.IsNullOrWhiteSpace(args.TargetName) && args.TargetHomeWorldID > 0)
        {
            playerName = args.TargetName.Trim();
            worldID = (ushort)args.TargetHomeWorldID;
        }

        if (playerName.Length == 0 ||
            worldID == 0 ||
            !LuminaGetter.TryGetRow<World>(worldID, out var world) ||
            world.Name.IsEmpty)
            return false;

        if (args.TargetContentID != 0 && args.TargetContentID == ownerContentID)
            return false;

        if (DalamudServices.ObjectTable.LocalPlayer is { } localPlayer &&
            localPlayer.HomeWorld.RowId == worldID &&
            string.Equals(localPlayer.Name, playerName, StringComparison.Ordinal))
            return false;

        return true;
    }

    private static bool IsSupportedContextAddon(string? addonName) =>
        addonName is null or
            "_TargetInfo" or
            "_TargetInfoMainTarget" or
            "_TargetInfoTargetTarget" or
            "_FocusTargetInfo" or
            "_PartyList" or
            "ChatLog" or
            "ChatLogPanel_0" or
            "ChatLogPanel_1" or
            "ChatLogPanel_2" or
            "ChatLogPanel_3";

    private static bool IsChatLogAddon(string? addonName) =>
        addonName is "ChatLog" or
            "ChatLogPanel_0" or
            "ChatLogPanel_1" or
            "ChatLogPanel_2" or
            "ChatLogPanel_3";

    private static bool IsChatTabMenu(AgentContext* agentContext)
    {
        var contextMenu = agentContext->CurrentContextMenu;
        if (contextMenu == null || contextMenu->EventParams[0].Int <= 0)
            return false;
        var firstText = contextMenu->EventParams[8].GetValueAsString();
        return firstText.Equals(LuminaWrapper.GetAddonText(ADDON_TEXT_LOG_FILTERS), StringComparison.OrdinalIgnoreCase);
    }

    private static SeString BuildNotificationMessage(string template, string playerName, ushort worldID)
    {
        var playerDisplay = BuildPlayerSeString(playerName, worldID);
        using var rented = new RentedSeStringBuilder();
        var builder = rented.Builder;
        for (var index = 0; index < template.Length;)
        {
            if (index + 2 < template.Length && template[index] == '{' &&
                template[index + 1] == '0' && template[index + 2] == '}')
            {
                builder.Append(playerDisplay);
                index += 3;
                continue;
            }
            var nextPlaceholder = template.IndexOf('{', index + 1);
            var end = nextPlaceholder < 0 ? template.Length : nextPlaceholder;
            builder.Append(template.AsSpan(index, end - index));
            index = end;
        }
        return builder.ToReadOnlySeString().ToDalamudString();
    }

    private static ReadOnlySeString BuildPlayerSeString(string playerName, ushort worldID)
    {
        var worldName = LuminaWrapper.GetWorldName(worldID);
        if (string.IsNullOrWhiteSpace(worldName))
        {
            using var fallback = new RentedSeStringBuilder();
            return fallback.Builder.Append($"{playerName} (#{worldID})").ToReadOnlySeString();
        }

        using var display = new RentedSeStringBuilder();
        display.Builder
            .Append(playerName)
            .AppendIcon((uint)BitmapFontIcon.CrossWorld)
            .Append(worldName);
        return ReadOnlySeString.CreatePlayerLink(playerName, worldID, display.ToReadOnlySeString());
    }

    private static bool NormalizeConfig(Settings config)
    {
        var changed = false;
        if (config.Mode is not (MODE_SELF or MODE_NEARBY_NPC or MODE_AUTO or MODE_PLAYER_REQUEST))
        {
            config.Mode = MODE_SELF;
            changed = true;
        }
        if (config.Characters is null)
        {
            config.Characters = [];
            return true;
        }

        List<ulong>? emptyCharacterIDs = null;
        foreach (var (contentID, targets) in config.Characters)
        {
            if (contentID == 0 || targets is null)
            {
                emptyCharacterIDs ??= [];
                emptyCharacterIDs.Add(contentID);
                continue;
            }

            var seen = new HashSet<(string Name, ushort WorldID)>();
            for (var index = targets.Count - 1; index >= 0; index--)
            {
                var target = targets[index];
                var name = target?.PlayerName?.Trim() ?? string.Empty;
                if (target is null || name.Length == 0 || target.WorldID == 0 || !seen.Add((name, target.WorldID)))
                {
                    targets.RemoveAt(index);
                    changed = true;
                    continue;
                }
                if (!string.Equals(target.PlayerName, name, StringComparison.Ordinal))
                {
                    target.PlayerName = name;
                    changed = true;
                }
            }

            if (targets.Count == 0)
            {
                emptyCharacterIDs ??= [];
                emptyCharacterIDs.Add(contentID);
            }
        }

        if (emptyCharacterIDs is not null)
        {
            for (var index = 0; index < emptyCharacterIDs.Count; index++)
                config.Characters.Remove(emptyCharacterIDs[index]);
            changed = true;
        }

        return changed;
    }

    private sealed class RepairTargetMenuEntry(AutoRepair module) : ContextMenuEntry
    {
        public override string Identifier => nameof(AutoRepair);

        public override ContextMenuItem? Create(ContextMenuOpenedArgs args) => module.CreateMenuItem(args);
    }

    private enum RepairExecutionKind
    {
        Self,
        NPC,
        PlayerRequest
    }

    private sealed record RepairPageDefinition(int PageIndex, bool IsEquipped, InventoryType[] Containers);

    private readonly record struct RepairTarget
    (
        InventoryType Container,
        ushort        Slot,
        uint          ItemID,
        byte          Flags,
        ushort        Condition,
        uint          RepairResourceID,
        bool          IsTriggered,
        bool          CanSelfRepairByLevel
    );

    private readonly record struct RepairPagePlan(int PageIndex, bool IsEquipped, List<RepairTarget> Targets);

    private readonly record struct RepairPlan(List<RepairPagePlan> Pages, RepairExecutionKind Kind);

    private readonly record struct MenderLocation
    (
        uint    TerritoryID,
        uint    NPCID,
        Vector3 Position,
        bool    IsPureMender,
        float   DistanceToAetheryte
    );

    public sealed class PlayerRepairTarget
    {
        public bool Enabled { get; set; } = true;

        public string PlayerName { get; set; } = string.Empty;

        public ushort WorldID { get; set; }
    }

    public sealed class Settings
    {
        public int ThresholdPercent = 20;
        public string Mode = MODE_SELF;
        public Dictionary<ulong, List<PlayerRepairTarget>> Characters { get; set; } = [];
    }

    #region 常量

    private const string MODE_SELF = "self";
    private const string MODE_NEARBY_NPC = "nearbyNpc";
    private const string MODE_AUTO = "auto";
    private const string MODE_PLAYER_REQUEST = "playerRequest";
    private const uint REPAIR_EVENT_ID = 720915;
    private const uint REPAIR_GENERAL_ACTION_ID = 6;
    private const uint ADDON_TEXT_LOG_FILTERS = 370;
    private const uint ADDON_TEXT_REPAIR_SELECT_ALL = 14923;
    private const uint ADDON_TEXT_REPAIR_SUBMIT = 14935;
    private const uint ADDON_TEXT_REPAIR_ACCEPT = 14939;
    private const uint ADDON_TEXT_HIGHER_CATALYST_CONFIRM = 14943;
    private const uint REPAIR_REQUEST_SELECT_ALL_BUTTON_ID = 6;
    private const uint REPAIR_REQUEST_SUBMIT_BUTTON_ID = 33;
    private const ushort REPAIRABLE_CONDITION = 30_000;
    private const float MENDER_INTERACT_DISTANCE = 25f;
    private const float PLAYER_REQUEST_RANGE = 45f;
    // 寻路到达判定在地面按水平距离计算，留出高度差余量
    private const float MENDER_TRAVEL_RADIUS = 20f;
    private const int EQUIPPED_PAGE_INDEX = -1;
    private const int AUTO_PRIORITY = 1;
    private const int TRAVEL_TIMEOUT_MS = 180_000;
    private const int PLAYER_REQUEST_OPEN_TIMEOUT_MS = 15_000;
    private const int PLAYER_REQUEST_CONFIRM_TIMEOUT_MS = 45_000;
    private const uint AUTO_POLL_INTERVAL_MS = 250;
    private const long AUTO_IDLE_DELAY_MS = 2_500;
    private const long AUTO_RETRY_COOLDOWN_MS = 15_000;
    private const long AUTO_FAILURE_COOLDOWN_MS = 60_000;

    #endregion
}
