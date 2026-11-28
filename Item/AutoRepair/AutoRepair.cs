using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Game.AetheryteRecord;
using OmenTools.Info.Game.Data;
using OmenTools.Info.Lumina.Enums;
using OmenTools.Interop.Game.AddonEvent;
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
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.Threading;
using IGameObject = OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds.IGameObject;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoRepair : OmniModuleBase, IAutoRepairService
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
            ["Unavailable"] = "Feature.Equipment.Unavailable"
        });

    private static readonly Lazy<MenderLocation[]> MenderCatalog = new(BuildMenderCatalog);
    private static readonly Lazy<string> RepairMenuText = new(() =>
        LuminaGetter.GetRowOrDefault<CustomTalk>(REPAIR_EVENT_ID).MainOption.ToString());

    private readonly Settings config;
    private readonly IFeatureAccess featureGate;
    private readonly EquipmentOperation operation;
    private readonly IQuestTravelService? travel;
    private TaskHelper? tasks;
    private bool npcRepair;
    private bool pendingRepair;
    private bool interacting;
    private bool autoTriggered;
    private bool wasInDuty;
    private ushort ownedRepairAddonID;
    private int targetCondition;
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
        IQuestTravelService?          travel = null
    )
    {
        this.config = config;
        this.featureGate = featureGate;
        this.travel = travel;
        operation = new(nameof(AutoRepair), featureGate, coordinator);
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
        wasInDuty = DalamudServices.Condition.IsBoundByDuty;
        idleSinceTick = 0;
        autoCooldownUntilTick = 0;
        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnAutoUpdate));
        if (!FrameworkManager.Instance().Reg(OnAutoUpdate, AUTO_POLL_INTERVAL_MS))
            throw new InvalidOperationException("AutoRepair update registration failed.");
    }

    protected override void OnStop()
    {
        tasks = null;
        wasInDuty = false;
        idleSinceTick = 0;
        autoCooldownUntilTick = 0;
        autoTriggered = false;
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
        var changed = false;
        var spacing = OmniTheme.Scale(10f);
        var helpSpacing = OmniTheme.Scale(4f);
        var modeLabel = OmniLoc.Get(this, "Mode");
        var selfLabel = OmniLoc.Get(this, "Self");
        var npcLabel = OmniLoc.Get(this, "NearbyNPC");
        var autoLabel = OmniLoc.Get(this, "Auto");
        var thresholdLabel = OmniLoc.Get(this, "Threshold");
        var sliderWidth = OmniControls.MeasureIntInput(100, "%d%%", ImGui.GetFontSize() * 14f).X;

        using (ImRaii.Disabled(IsBusy))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(modeLabel);

            OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(selfLabel).X, spacing);
            if (OmniControls.RadioButton($"{selfLabel}##autoRepairSelf", config.Mode == "self"))
            {
                config.Mode = "self";
                changed = true;
            }

            OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(npcLabel).X, spacing);
            if (OmniControls.RadioButton($"{npcLabel}##autoRepairNpc", config.Mode == "nearbyNpc"))
            {
                config.Mode = "nearbyNpc";
                changed = true;
            }

            var autoGroupWidth = OmniControls.MeasureGroup(
                [OmniControls.MeasureCheckbox(autoLabel), OmniControls.HelpIconSize()], helpSpacing).X;
            OmniControls.SameLineOrWrap(autoGroupWidth, spacing);
            using (ImRaii.Group())
            {
                if (OmniControls.RadioButton($"{autoLabel}##autoRepairAuto", config.Mode == "auto"))
                {
                    config.Mode = "auto";
                    changed = true;
                }

                ImGui.SameLine(0f, helpSpacing);
                OmniControls.HelpIcon(OmniLoc.Get(this, "ModeHelp"), referenceText: autoLabel);
            }

            var thresholdGroupWidth = OmniControls.MeasureGroup(
                [OmniTextMeasurements.Measure(thresholdLabel), new(sliderWidth, ImGui.GetFrameHeight())], helpSpacing).X;
            OmniControls.SameLineOrWrap(thresholdGroupWidth, spacing);
            using (ImRaii.Group())
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(thresholdLabel);
                ImGui.SameLine(0f, helpSpacing);
                if (OmniControls.SliderInt(
                        "##autoRepairThreshold",
                        ref config.ThresholdPercent,
                        1,
                        100,
                        "%d%%",
                        MathF.Min(sliderWidth, MathF.Max(1f, ImGui.GetContentRegionAvail().X))))
                {
                    config.ThresholdPercent = Math.Clamp(config.ThresholdPercent, 1, 100);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
            }
        }

        if (changed)
            autoCooldownUntilTick = 0;

        return changed;
    }

    public override bool ResetSettings()
    {
        if (config.ThresholdPercent == 20 && config.Mode == "self")
            return false;
        config.ThresholdPercent = 20;
        config.Mode = "self";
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
        if (thresholdPercent is < 1 or > 100 || mode is not ("self" or "nearbyNpc" or "auto"))
            return false;
        if (tasks is null || tasks.IsBusy)
        {
            error = "busy";
            return false;
        }
        if (!operation.TryBegin(IsEnabled && !Activation.IsStopping, "repair", out operationID, out error))
            return false;
        try
        {
            autoTriggered = isAuto;
            pendingRepair = false;
            interacting = false;
            npcRepair = false;
            travelOperationID = string.Empty;
            targetMender = null;
            nextMenuSelectTick = 0;
            targetCondition = thresholdPercent * 300;
            var targets = CollectTargets(targetCondition);
            if (targets is null)
            {
                Finish(OperationState.Failed, "inventory_unavailable");
                return true;
            }
            if (targets.Count == 0)
            {
                Finish(OperationState.Succeeded);
                return true;
            }
            var selfRepairable = CanSelfRepair(targets);
            npcRepair = mode == "nearbyNpc" || mode == "auto" && !selfRepairable;
            if (!npcRepair && !selfRepairable)
            {
                Finish(OperationState.Failed, "self_repair_unavailable");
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
                            new QuestTravelTarget(destination.TerritoryID, destination.Position, 3f, true)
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

                tasks.Enqueue(DismountBeforeRepair, timeoutMS: 15_000);
                tasks.Enqueue(OpenMender);
                tasks.Enqueue(WaitForMender);
            }
            foreach (var target in targets)
            {
                tasks.Enqueue(() => Repair(target));
                tasks.Enqueue(() => WaitForRepair(target));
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
        if (Activation.IsStopping || DalamudServices.IsUnloading || tasks is not { IsBusy: false })
        {
            idleSinceTick = 0;
            return;
        }

        var inDuty = DalamudServices.Condition.IsBoundByDuty;
        if (inDuty)
        {
            wasInDuty = true;
            idleSinceTick = 0;
            return;
        }

        var now = Environment.TickCount64;
        if (wasInDuty)
        {
            wasInDuty = false;
            autoCooldownUntilTick = 0;
            idleSinceTick = 0;
        }

        if (IsBusy || operation.IsCoordinatorBusy || IsAutomationRunning?.Invoke() == true ||
            !EquipmentOperation.IsIdleForAutomation() ||
            (Addons.Repair != null && Addons.Repair->IsVisible))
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
        var conditionThreshold = threshold * 300;
        if (!HasRepairTarget(conditionThreshold))
            return;

        var targets = CollectTargets(conditionThreshold);
        if (targets is null || targets.Count == 0)
            return;

        var selfRepairable = CanSelfRepair(targets);
        if (config.Mode == "self" && !selfRepairable)
        {
            autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
            return;
        }

        if ((config.Mode == "nearbyNpc" || config.Mode == "auto" && !selfRepairable) &&
            FindReachableMender() is null &&
            (travel is null || !TryFindNearestMender(out _)))
        {
            autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
            return;
        }

        idleSinceTick = 0;
        if (!TryStartInternal(threshold, config.Mode, true, out _, out _))
            autoCooldownUntilTick = now + AUTO_RETRY_COOLDOWN_MS;
    }

    private static bool HasRepairTarget(int conditionThreshold)
    {
        var manager = InventoryManager.Instance();
        var container = manager == null ? null : manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (container == null || !container->IsLoaded)
            return false;
        for (var index = 0; index < container->Size; index++)
        {
            var item = container->GetInventorySlot(index);
            if (item == null || item->ItemId == 0 || item->Condition >= conditionThreshold)
                continue;
            if (LuminaGetter.TryGetRow<Item>(item->ItemId, out var data) && data.ClassJobRepair.RowId != 0)
                return true;
        }
        return false;
    }

    private static List<RepairTarget>? CollectTargets(int conditionThreshold)
    {
        var manager = InventoryManager.Instance();
        var container = manager == null ? null : manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (container == null || !container->IsLoaded)
            return null;
        List<RepairTarget> targets = [];
        for (var index = 0; index < container->Size; index++)
        {
            var item = container->GetInventorySlot(index);
            if (item == null || item->ItemId == 0 || item->Condition >= conditionThreshold)
                continue;
            if (!LuminaGetter.TryGetRow<Item>(item->ItemId, out var data) || data.ClassJobRepair.RowId == 0)
                continue;
            targets.Add(new((ushort)index, item->ItemId, (byte)item->Flags, item->Condition));
        }
        return targets;
    }

    private static bool CanSelfRepair(IReadOnlyList<RepairTarget> targets)
    {
        var resources = LuminaGetter.Get<ItemRepairResource>()
            .Where(row => row.Item.RowId != 0)
            .OrderBy(row => row.RowId)
            .ToDictionary(row => row.RowId, row => LocalPlayerState.GetItemCount(row.Item.RowId));
        foreach (var target in targets)
        {
            if (!LuminaGetter.TryGetRow<Item>(target.ItemID, out var data) ||
                LocalPlayerState.GetClassJobLevel(data.ClassJobRepair.RowId) < Math.Max(1, data.LevelEquip - 10))
                return false;
            var resource = resources.FirstOrDefault(pair => pair.Key >= data.ItemRepair.RowId && pair.Value > 0);
            if (resource.Key == 0)
                return false;
            resources[resource.Key]--;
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

    private bool DismountBeforeRepair()
    {
        if (!operation.IsBusy)
            return true;
        if (!featureGate.CanUsePrivateFeature(out _))
        {
            Finish(OperationState.Failed, "access_denied");
            return true;
        }
        if (DalamudServices.Condition.IsBetweenAreas || !UIModule.IsScreenReady())
            return false;
        if (!DalamudServices.ClientState.IsLoggedIn ||
            operation.Tracker.Current is not { } current ||
            current.CharacterContentID != DalamudServices.PlayerState.ContentId)
        {
            Finish(OperationState.Failed, "character_changed");
            return true;
        }
        if (DalamudServices.Condition[ConditionFlag.Mounted])
        {
            MovementManager.Instance().Dismount(restoreControlMode: false);
            return false;
        }
        return true;
    }

    private bool OpenMender()
    {
        if (!CanContinue() || !IsAbleToRepair())
            return false;
        if (Addons.Repair != null && Addons.Repair->IsVisible)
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
        if (npc is null || !npc.Interact())
        {
            if (targetMender is not null)
                return false;
            Finish(OperationState.Failed, "nearby_mender_unavailable");
            return true;
        }
        interacting = true;
        nextMenuSelectTick = 0;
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

    private bool Repair(RepairTarget target)
    {
        if (!CanContinue())
            return true;
        if (!IsAbleToRepair())
            return false;
        var item = GetItem(target);
        if (item == null)
        {
            Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "equipment_changed");
            return true;
        }
        if (item->Condition >= targetCondition)
            return true;
        if (npcRepair && (Addons.Repair == null || !Addons.Repair->IsVisible ||
                          Addons.Repair->Id != ownedRepairAddonID))
        {
            Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "repair_window_closed");
            return true;
        }
        var manager = RepairManager.Instance();
        if (manager == null || !manager->RepairItem(InventoryType.EquippedItems, target.Slot, npcRepair))
        {
            Finish(OperationState.Failed, "repair_rejected");
            return true;
        }
        pendingRepair = true;
        return true;
    }

    private bool WaitForRepair(RepairTarget target)
    {
        if (!CanContinue())
            return true;
        var item = GetItem(target);
        if (item == null)
        {
            Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, "equipment_changed");
            return true;
        }
        if (item->Condition < targetCondition || item->Condition <= target.Condition)
            return false;
        pendingRepair = false;
        return true;
    }

    private bool CanContinue()
    {
        if (!operation.IsBusy)
            return false;
        if (operation.Validate(out var error, interacting))
            return true;
        Finish(pendingRepair ? OperationState.Unconfirmed : OperationState.Failed, error);
        return false;
    }

    private static IGameObject? FindReachableMender(uint preferredNPCID = 0)
    {
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
            return null;
        return DalamudServices.ObjectTable
            .Where(gameObject =>
                gameObject.IsTargetable && gameObject.IsReachable() &&
                (preferredNPCID == 0 || gameObject.DataID == preferredNPCID) &&
                LuminaGetter.TryGetRow<ENpcBase>(gameObject.DataID, out var data) &&
                data.ENpcData.Any(entry => entry.RowId == REPAIR_EVENT_ID))
            .MinBy(gameObject => Vector3.DistanceSquared(player.Position, gameObject.Position));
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

    private static bool IsAbleToRepair()
    {
        return UIModule.IsScreenReady() && !GameState.IsInPVPInstance &&
               !DalamudServices.Condition[ConditionFlag.Mounted] && !DalamudServices.Condition[ConditionFlag.Gathering] &&
               !DalamudServices.Condition[ConditionFlag.Crafting] && DalamudServices.ObjectTable.LocalPlayer is { IsCasting: false };
    }

    private static InventoryItem* GetItem(RepairTarget target)
    {
        var manager = InventoryManager.Instance();
        var item = manager == null ? null : manager->GetInventorySlot(InventoryType.EquippedItems, target.Slot);
        return item != null && item->ItemId == target.ItemID && (byte)item->Flags == target.Flags ? item : null;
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
        }
        finally
        {
            var wasAuto = autoTriggered;
            autoTriggered = false;
            travelOperationID = string.Empty;
            targetMender = null;
            nextMenuSelectTick = 0;
            ownedRepairAddonID = 0;
            interacting = false;
            pendingRepair = false;
            npcRepair = false;
            targetCondition = 0;
            if (wasAuto)
            {
                idleSinceTick = 0;
                if (state != OperationState.Succeeded)
                    autoCooldownUntilTick = Environment.TickCount64 + AUTO_FAILURE_COOLDOWN_MS;
            }
            operation.Complete(state, error);
        }
    }

    private readonly record struct RepairTarget(ushort Slot, uint ItemID, byte Flags, ushort Condition);

    private readonly record struct MenderLocation
    (
        uint    TerritoryID,
        uint    NPCID,
        Vector3 Position,
        bool    IsPureMender,
        float   DistanceToAetheryte
    );

    public sealed class Settings
    {
        public int ThresholdPercent = 20;
        public string Mode = "self";
    }

    #region 常量

    private const uint REPAIR_EVENT_ID = 720915;
    private const int TRAVEL_TIMEOUT_MS = 180_000;
    private const uint AUTO_POLL_INTERVAL_MS = 500;
    private const long AUTO_IDLE_DELAY_MS = 2_500;
    private const long AUTO_RETRY_COOLDOWN_MS = 15_000;
    private const long AUTO_FAILURE_COOLDOWN_MS = 60_000;

    #endregion
}
