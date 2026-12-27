using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using LuminaStatus = Lumina.Excel.Sheets.Status;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class StatusOrder : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "StatusOrderTitle",
            ["Description"] = "StatusOrderDescription",
            ["BuffOrder"] = "Feature.StatusOrder.BuffOrder",
            ["BuffOrder.Help"] = "Feature.StatusOrder.BuffOrder.Help",
            ["DebuffOrder"] = "Feature.StatusOrder.DebuffOrder",
            ["DebuffOrder.Help"] = "Feature.StatusOrder.DebuffOrder.Help",
            ["Mode.Default"] = "Feature.StatusOrder.Mode.Default",
            ["Mode.ShortestFirst"] = "Feature.StatusOrder.Mode.ShortestFirst",
            ["Mode.LongestFirst"] = "Feature.StatusOrder.Mode.LongestFirst"
        });

    private readonly Settings                               config;
    private readonly AddonState                             combinedState            = new();
    private readonly AddonState                             enhancementsState        = new();
    private readonly AddonState                             enfeeblementsState       = new();
    private readonly AddonState                             conditionalState         = new();
    private readonly Dictionary<(int, uint), long>          debuffArrivals           = [];
    private readonly Dictionary<(int, uint), float>         lastDebuffRemaining      = [];
    private readonly HashSet<(int, uint)>                   presentDebuffKeys        = [];
    private readonly List<(int, uint)>                      staleDebuffKeys          = [];
    private readonly List<SlotItem>                         visibleSlots             = new(30);
    private readonly List<StatusEntry>                      statusEntries            = new(60);
    private readonly List<MatchCandidate>                   matchCandidates          = new(64);
    private readonly HashSet<int>                           matchedSlots             = [];
    private readonly HashSet<int>                           matchedEntries           = [];
    private readonly List<int>                              subsetIndices            = new(30);
    private readonly List<Vector2>                          targetPositions          = new(30);
    private readonly Dictionary<uint, bool>                 statusIsDebuffCache      = [];
    private          bool                                   debuffPollRegistered;
    private          bool                                   seededArrivals;

    public StatusOrder(Settings config)
    {
        this.config = config;
        config.Normalize();
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        ResetRuntimeState();
        SeedCurrentArrivals();

        var addonEvents = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        activation.OnStopping(addonEvents.Dispose);
        RegisterAddonListeners(addonEvents, STATUS_ADDON_NAME);
        RegisterAddonListeners(addonEvents, STATUS_ENHANCEMENTS_ADDON_NAME);
        RegisterAddonListeners(addonEvents, STATUS_ENFEEBLEMENTS_ADDON_NAME);
        RegisterAddonListeners(addonEvents, STATUS_CONDITIONAL_ADDON_NAME);

        activation.OnStopping(UnregisterDebuffPoll);
        SyncDebuffPollRegistration();
    }

    protected override void OnStop()
    {
        UnregisterDebuffPoll();
        RestoreAllAddons(clearOriginals: true);
        ResetRuntimeState();
        statusIsDebuffCache.Clear();
    }

    private void SyncDebuffPollRegistration()
    {
        var shouldPoll = config.DebuffOrder != SortMode.Default && !Activation.IsStopping;
        if (shouldPoll == debuffPollRegistered)
            return;

        if (shouldPoll)
        {
            if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, 100))
                throw new InvalidOperationException("Status order update registration failed.");
            debuffPollRegistered = true;
        }
        else
        {
            UnregisterDebuffPoll();
        }
    }

    private void UnregisterDebuffPoll()
    {
        if (!debuffPollRegistered)
            return;

        debuffPollRegistered = false;
        FrameworkManager.Instance().Unreg(OnFrameworkUpdate);
    }

    private void RegisterAddonListeners
    (
        AddonEventRegistry events,
        string             addonName
    )
    {
        events.Register(AddonEvent.PreDraw, addonName, OnAddonPreDraw);
        events.Register(AddonEvent.PostSetup, addonName, OnAddonReset);
        events.Register(AddonEvent.PreFinalize, addonName, OnAddonReset);
    }

    private void OnSettingsChanged()
    {
        if (!IsEnabled)
        {
            return;
        }

        if (config.BuffOrder == SortMode.Default)
        {
            RestoreAddon(STATUS_ENHANCEMENTS_ADDON_NAME, enhancementsState, clearOriginals: false);
            RestoreAddon(STATUS_CONDITIONAL_ADDON_NAME, conditionalState, clearOriginals: false);
        }

        if (config.DebuffOrder == SortMode.Default)
        {
            RestoreAddon(STATUS_ENFEEBLEMENTS_ADDON_NAME, enfeeblementsState, clearOriginals: false);
            ClearArrivalTracking();
        }
        else if (!seededArrivals)
        {
            SeedCurrentArrivals();
        }

        if (config.BuffOrder == SortMode.Default && config.DebuffOrder == SortMode.Default)
        {
            RestoreAddon(STATUS_ADDON_NAME, combinedState, clearOriginals: false);
        }

        SyncDebuffPollRegistration();
    }

    private void OnAddonReset
    (
        AddonEvent _,
        AddonArgs  args
    )
    {
        if (TryResolveAddon(args.AddonName, out BarKind _, out var state))
        {
            state.Clear();
        }
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        if (config.DebuffOrder == SortMode.Default)
        {
            if (debuffArrivals.Count > 0 || seededArrivals)
            {
                ClearArrivalTracking();
            }

            UnregisterDebuffPoll();
            return;
        }

        UpdateDebuffArrivals(recordAsUnknown: !seededArrivals);
    }

    private void SeedCurrentArrivals()
    {
        if (config.DebuffOrder == SortMode.Default)
        {
            return;
        }

        UpdateDebuffArrivals(recordAsUnknown: true);
    }

    private void UpdateDebuffArrivals(bool recordAsUnknown)
    {
        var localPlayer = Control.GetLocalPlayer();
        if (localPlayer == null)
        {
            ClearArrivalTracking();
            return;
        }

        var statusManager = localPlayer->GetStatusManager();
        if (statusManager == null)
        {
            ClearArrivalTracking();
            return;
        }

        var now = Environment.TickCount64;
        presentDebuffKeys.Clear();

        var statuses = statusManager->Status;
        for (var index = 0; index < statuses.Length; index++)
        {
            var status = statuses[index];
            if (status.StatusId == 0)
            {
                continue;
            }

            if (!statusIsDebuffCache.TryGetValue(status.StatusId, out var isDebuff))
            {
                isDebuff = LuminaGetter.TryGetRow<LuminaStatus>(status.StatusId, out var row) && row.StatusCategory == 2;
                statusIsDebuffCache[status.StatusId] = isDebuff;
            }

            if (!isDebuff)
            {
                continue;
            }

            var key = (index, (uint)status.StatusId);
            presentDebuffKeys.Add(key);

            if (!debuffArrivals.ContainsKey(key))
            {
                debuffArrivals[key] = recordAsUnknown ? long.MinValue : now;
            }
            else if (lastDebuffRemaining.TryGetValue(key, out var previous) &&
                     status.RemainingTime > previous + REFRESH_THRESHOLD_SECONDS)
            {
                debuffArrivals[key] = now;
            }

            lastDebuffRemaining[key] = status.RemainingTime;
        }

        seededArrivals = true;
        PruneMissingKeys(debuffArrivals, presentDebuffKeys, staleDebuffKeys);
        PruneMissingKeys(lastDebuffRemaining, presentDebuffKeys, staleDebuffKeys);
    }

    private void OnAddonPreDraw
    (
        AddonEvent _,
        AddonArgs  args
    )
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null || !TryResolveAddon(args.AddonName, out var barKind, out var state))
        {
            return;
        }

        try
        {
            ProcessAddon(addon, barKind, state);
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Error(ex, "StatusOrder failed to update {AddonName}; disabling module.", args.AddonName);
            RestoreAddonInstance(addon, state, clearOriginals: true);
            RequestEnabled(false);
        }
    }

    private void ProcessAddon
    (
        AtkUnitBase* addon,
        BarKind      barKind,
        AddonState   state
    )
    {
        var addonAddress = (nint)addon;
        if (state.AddonAddress != addonAddress)
        {
            state.Clear();
            state.AddonAddress = addonAddress;
        }

        var unitManager = RaptureAtkUnitManager.Instance();
        if (unitManager != null && unitManager->IsEditingHudLayout)
        {
            if (state.LastSetPositions.Count > 0 || state.OriginalPositions.Count > 0)
            {
                RestoreAddonInstance(addon, state, clearOriginals: true);
            }

            return;
        }

        if (!addon->IsVisible || addon->UldManager.LoadedState != AtkLoadState.Loaded || addon->UldManager.NodeList == null)
        {
            return;
        }

        if (!IsBarSortingActive(barKind))
        {
            if (state.LastSetPositions.Count > 0)
            {
                RestoreAddonInstance(addon, state, clearOriginals: false);
            }

            return;
        }

        CollectVisibleSlots(addon, state, visibleSlots);
        if (visibleSlots.Count == 0)
        {
            return;
        }

        // ULD 中状态槽位节点 ID 按槽位序号升序编号（2..N），按 NodeId 排序即可自动贴合左对齐、右对齐与多行/靠下布局方向。
        visibleSlots.Sort(static (left, right) => left.NodeID.CompareTo(right.NodeID));
        for (var index = 0; index < visibleSlots.Count; index++)
        {
            var slot = visibleSlots[index];
            slot.OriginalOrder  = index;
            visibleSlots[index] = slot;
        }

        BuildLocalStatusEntries(statusEntries);
        if (config.DebuffOrder != SortMode.Default &&
            barKind is BarKind.Enfeeblements or BarKind.Combined)
        {
            ApplyDebuffPairGrouping(statusEntries, PAIR_WINDOW_MS);
        }

        MatchSlotsToStatuses(barKind, visibleSlots, statusEntries, matchCandidates, matchedSlots, matchedEntries);

        if (barKind == BarKind.Combined)
        {
            ApplyCombinedBar(state);
        }
        else
        {
            subsetIndices.Clear();
            for (var index = 0; index < visibleSlots.Count; index++)
            {
                subsetIndices.Add(index);
            }

            var mode = barKind == BarKind.Enfeeblements ? config.DebuffOrder : config.BuffOrder;
            ApplySubsetOrder(state, subsetIndices, mode);
        }
    }

    private void ApplyCombinedBar(AddonState state)
    {
        subsetIndices.Clear();
        for (var index = 0; index < visibleSlots.Count; index++)
        {
            if (visibleSlots[index].Group == StatusGroup.Buff)
            {
                subsetIndices.Add(index);
            }
        }

        ApplySubsetOrder(state, subsetIndices, config.BuffOrder);

        subsetIndices.Clear();
        for (var index = 0; index < visibleSlots.Count; index++)
        {
            if (visibleSlots[index].Group == StatusGroup.Debuff)
            {
                subsetIndices.Add(index);
            }
        }

        ApplySubsetOrder(state, subsetIndices, config.DebuffOrder);

        for (var index = 0; index < visibleSlots.Count; index++)
        {
            var slot = visibleSlots[index];
            if (slot.Group == StatusGroup.Other && state.LastSetPositions.Remove(slot.NodeAddress))
            {
                SetNodePositionIfChanged((AtkResNode*)slot.NodeAddress, slot.OriginalPosition);
            }
        }
    }

    private void ApplySubsetOrder
    (
        AddonState state,
        List<int>  indices,
        SortMode   mode
    )
    {
        if (indices.Count == 0)
        {
            return;
        }

        if (mode == SortMode.Default)
        {
            for (var index = 0; index < indices.Count; index++)
            {
                var slot = visibleSlots[indices[index]];
                if (state.LastSetPositions.Remove(slot.NodeAddress))
                {
                    SetNodePositionIfChanged((AtkResNode*)slot.NodeAddress, slot.OriginalPosition);
                }
            }

            return;
        }

        targetPositions.Clear();
        for (var index = 0; index < indices.Count; index++)
        {
            targetPositions.Add(visibleSlots[indices[index]].OriginalPosition);
        }

        SortSlotSubset(visibleSlots, indices, mode);

        // 仅移动槽位节点坐标而不改写槽位内容，原生悬停提示与右键取消增益均保持准确。
        for (var index = 0; index < indices.Count; index++)
        {
            var slot = visibleSlots[indices[index]];
            var target = targetPositions[index];
            SetNodePositionIfChanged((AtkResNode*)slot.NodeAddress, target);

            if (NearlyEqual(target, slot.OriginalPosition))
            {
                state.LastSetPositions.Remove(slot.NodeAddress);
            }
            else
            {
                state.LastSetPositions[slot.NodeAddress] = target;
            }
        }
    }

    private static void CollectVisibleSlots
    (
        AtkUnitBase*   addon,
        AddonState     state,
        List<SlotItem> result
    )
    {
        result.Clear();
        var manager = &addon->UldManager;
        for (var index = 0; index < manager->NodeListCount; index++)
        {
            var node = manager->NodeList[index];
            if (node == null || node->NodeId < FIRST_SLOT_NODE_ID || node->GetNodeType() != NodeType.Component)
            {
                continue;
            }

            var key = (nint)node;
            var current = new Vector2(node->X, node->Y);
            if (!state.LastSetPositions.TryGetValue(key, out var lastSet) || !NearlyEqual(lastSet, current))
            {
                state.OriginalPositions[key] = current;
                state.LastSetPositions.Remove(key);
            }

            var original = state.OriginalPositions[key];
            if (!node->IsVisible())
            {
                if (state.LastSetPositions.Remove(key))
                {
                    SetNodePositionIfChanged(node, original);
                }

                continue;
            }

            var componentNode = (AtkComponentNode*)node;
            var iconID = ReadSlotIconID(componentNode);
            if (iconID == 0)
            {
                if (state.LastSetPositions.Remove(key))
                {
                    SetNodePositionIfChanged(node, original);
                }

                continue;
            }

            result.Add(new SlotItem
            {
                NodeAddress      = key,
                NodeID           = node->NodeId,
                IconID           = iconID,
                ShownSeconds     = ReadSlotTimerSeconds(componentNode),
                OriginalPosition = original,
                SortRemaining    = float.PositiveInfinity,
                GroupLeaderIndex = int.MaxValue
            });
        }
    }

    private void BuildLocalStatusEntries(List<StatusEntry> entries)
    {
        entries.Clear();
        var localPlayer = Control.GetLocalPlayer();
        if (localPlayer == null)
        {
            return;
        }

        var statusManager = localPlayer->GetStatusManager();
        if (statusManager == null)
        {
            return;
        }

        var statuses = statusManager->Status;
        for (var index = 0; index < statuses.Length; index++)
        {
            var status = statuses[index];
            if (status.StatusId == 0 || !LuminaGetter.TryGetRow<LuminaStatus>(status.StatusId, out var row) || row.Icon == 0)
            {
                continue;
            }

            var group = ClassifyStatusGroup(row.StatusCategory, row.CanIncreaseRewards, row.IsFcBuff);
            var hasTimer = !row.IsPermanent && float.IsFinite(status.RemainingTime) && status.RemainingTime > 0f;
            var arrivedTick = group == StatusGroup.Debuff &&
                              debuffArrivals.TryGetValue((index, status.StatusId), out var tick)
                ? tick
                : long.MinValue;

            var remaining = hasTimer ? status.RemainingTime : float.PositiveInfinity;
            entries.Add(new StatusEntry
            {
                IconID             = ResolveStatusIconID(row.Icon, row.MaxStacks, status.Param),
                BaseIconID         = row.Icon,
                IconSpan           = Math.Max(1u, row.MaxStacks),
                Group              = group,
                CanIncreaseRewards = row.CanIncreaseRewards,
                HasTimer           = hasTimer,
                Remaining          = remaining,
                ArrivedTick        = arrivedTick,
                StatusIndex        = index,
                GroupRemaining     = remaining,
                GroupLeaderIndex   = index
            });
        }
    }

    private static uint ReadSlotIconID(AtkComponentNode* componentNode)
    {
        var component = componentNode->Component;
        if (component == null || component->UldManager.NodeList == null)
        {
            return 0;
        }

        var iconNode = component->UldManager.SearchNodeById(SLOT_ICON_NODE_ID);
        if (iconNode != null && iconNode->Type == NodeType.Image)
        {
            var directID = TryReadImageIconID((AtkImageNode*)iconNode);
            if (directID != 0)
            {
                return directID;
            }
        }

        var manager = &component->UldManager;
        for (var index = 0; index < manager->NodeListCount; index++)
        {
            var child = manager->NodeList[index];
            if (child == null || child->Type != NodeType.Image || child->NodeId == SLOT_DISPEL_BAR_NODE_ID)
            {
                continue;
            }

            var fallbackID = TryReadImageIconID((AtkImageNode*)child);
            if (fallbackID != 0)
            {
                return fallbackID;
            }
        }

        return 0;
    }

    private static uint TryReadImageIconID(AtkImageNode* imageNode)
    {
        if (imageNode == null ||
            imageNode->PartsList == null ||
            imageNode->PartsList->Parts == null ||
            imageNode->PartId >= imageNode->PartsList->PartCount)
        {
            return 0;
        }

        var asset = imageNode->PartsList->Parts[imageNode->PartId].UldAsset;
        if (asset == null ||
            asset->AtkTexture.TextureType != TextureType.Resource ||
            asset->AtkTexture.Resource == null)
        {
            return 0;
        }

        var resource = asset->AtkTexture.Resource;
        if (resource->IconId != 0 && resource->IconId != uint.MaxValue)
        {
            return resource->IconId % ICON_HIGH_RES_OFFSET;
        }

        if (resource->TexFileResourceHandle == null)
        {
            return 0;
        }

        return ParseIconIDFromPath(resource->TexFileResourceHandle->ResourceHandle.FileName.ToString());
    }

    private static float ReadSlotTimerSeconds(AtkComponentNode* componentNode)
    {
        var component = componentNode->Component;
        if (component == null || component->UldManager.NodeList == null)
        {
            return float.NaN;
        }

        var timerNode = component->UldManager.SearchNodeById(SLOT_TIMER_NODE_ID);
        if (timerNode != null && timerNode->Type == NodeType.Text && timerNode->IsVisible())
        {
            var direct = TryReadTextTimer((AtkTextNode*)timerNode);
            if (!float.IsNaN(direct))
            {
                return direct;
            }
        }

        var manager = &component->UldManager;
        for (var index = 0; index < manager->NodeListCount; index++)
        {
            var child = manager->NodeList[index];
            if (child == null || child->Type != NodeType.Text || !child->IsVisible())
            {
                continue;
            }

            var parsed = TryReadTextTimer((AtkTextNode*)child);
            if (!float.IsNaN(parsed))
            {
                return parsed;
            }
        }

        return float.NaN;
    }

    private static float TryReadTextTimer(AtkTextNode* textNode)
    {
        var pointer = textNode->NodeText.StringPtr;
        if (!pointer.HasValue || *pointer.Value == 0)
        {
            return float.NaN;
        }

        var text = MemoryHelper.ReadSeStringNullTerminated((nint)pointer.Value).TextValue;
        return ParseTimer(text);
    }

    private void RestoreAllAddons(bool clearOriginals)
    {
        RestoreAddon(STATUS_ADDON_NAME, combinedState, clearOriginals);
        RestoreAddon(STATUS_ENHANCEMENTS_ADDON_NAME, enhancementsState, clearOriginals);
        RestoreAddon(STATUS_ENFEEBLEMENTS_ADDON_NAME, enfeeblementsState, clearOriginals);
        RestoreAddon(STATUS_CONDITIONAL_ADDON_NAME, conditionalState, clearOriginals);
    }

    private static void RestoreAddon
    (
        string     addonName,
        AddonState state,
        bool       clearOriginals
    )
    {
        if (AddonHelper.TryGetByName(addonName, out var addon))
        {
            RestoreAddonInstance(addon, state, clearOriginals);
            return;
        }

        if (clearOriginals)
        {
            state.Clear();
        }
        else
        {
            state.LastSetPositions.Clear();
        }
    }

    private static void RestoreAddonInstance
    (
        AtkUnitBase* addon,
        AddonState   state,
        bool         clearOriginals
    )
    {
        if (addon != null &&
            (nint)addon == state.AddonAddress &&
            addon->UldManager.LoadedState == AtkLoadState.Loaded &&
            addon->UldManager.NodeList != null &&
            state.LastSetPositions.Count > 0)
        {
            var manager = &addon->UldManager;
            for (var index = 0; index < manager->NodeListCount; index++)
            {
                var node = manager->NodeList[index];
                if (node == null)
                {
                    continue;
                }

                var key = (nint)node;
                if (state.LastSetPositions.ContainsKey(key) &&
                    state.OriginalPositions.TryGetValue(key, out var original))
                {
                    SetNodePositionIfChanged(node, original);
                }
            }
        }

        if (clearOriginals)
        {
            state.Clear();
        }
        else
        {
            state.LastSetPositions.Clear();
        }
    }

    private bool IsBarSortingActive(BarKind barKind) => barKind switch
    {
        BarKind.Enhancements or BarKind.ConditionalEnhancements => config.BuffOrder != SortMode.Default,
        BarKind.Enfeeblements => config.DebuffOrder != SortMode.Default,
        BarKind.Combined => config.BuffOrder != SortMode.Default || config.DebuffOrder != SortMode.Default,
        _ => false
    };

    private bool TryResolveAddon
    (
        string         addonName,
        out BarKind    barKind,
        out AddonState state
    )
    {
        switch (addonName)
        {
            case STATUS_ADDON_NAME:
                barKind = BarKind.Combined;
                state   = combinedState;
                return true;
            case STATUS_ENHANCEMENTS_ADDON_NAME:
                barKind = BarKind.Enhancements;
                state   = enhancementsState;
                return true;
            case STATUS_ENFEEBLEMENTS_ADDON_NAME:
                barKind = BarKind.Enfeeblements;
                state   = enfeeblementsState;
                return true;
            case STATUS_CONDITIONAL_ADDON_NAME:
                barKind = BarKind.ConditionalEnhancements;
                state   = conditionalState;
                return true;
            default:
                barKind = default;
                state   = combinedState;
                return false;
        }
    }

    private void ResetRuntimeState()
    {
        combinedState.Clear();
        enhancementsState.Clear();
        enfeeblementsState.Clear();
        conditionalState.Clear();
        ClearArrivalTracking();
        visibleSlots.Clear();
        statusEntries.Clear();
        matchCandidates.Clear();
        matchedSlots.Clear();
        matchedEntries.Clear();
        subsetIndices.Clear();
        targetPositions.Clear();
    }

    private void ClearArrivalTracking()
    {
        debuffArrivals.Clear();
        lastDebuffRemaining.Clear();
        presentDebuffKeys.Clear();
        staleDebuffKeys.Clear();
        seededArrivals = false;
    }

    private static void PruneMissingKeys<TValue>
    (
        Dictionary<(int, uint), TValue> target,
        HashSet<(int, uint)>            present,
        List<(int, uint)>               buffer
    )
    {
        buffer.Clear();
        foreach (var key in target.Keys)
        {
            if (!present.Contains(key))
            {
                buffer.Add(key);
            }
        }

        for (var index = 0; index < buffer.Count; index++)
        {
            target.Remove(buffer[index]);
        }
    }

    private static void SetNodePositionIfChanged
    (
        AtkResNode* node,
        Vector2     position
    )
    {
        if (MathF.Abs(node->X - position.X) > POSITION_EPSILON ||
            MathF.Abs(node->Y - position.Y) > POSITION_EPSILON)
        {
            node->SetPositionFloat(position.X, position.Y);
        }
    }

    private static bool NearlyEqual
    (
        Vector2 left,
        Vector2 right
    ) =>
        MathF.Abs(left.X - right.X) <= POSITION_EPSILON &&
        MathF.Abs(left.Y - right.Y) <= POSITION_EPSILON;

    private string Text(string key) => OmniLoc.Get(this, key);

    private sealed class AddonState
    {
        public nint                         AddonAddress;
        public Dictionary<nint, Vector2>    OriginalPositions { get; } = [];
        public Dictionary<nint, Vector2>    LastSetPositions  { get; } = [];

        public void Clear()
        {
            AddonAddress = nint.Zero;
            OriginalPositions.Clear();
            LastSetPositions.Clear();
        }
    }

    #region 常量

    private const string STATUS_ADDON_NAME              = "_Status";
    private const string STATUS_ENHANCEMENTS_ADDON_NAME = "_StatusCustom0";
    private const string STATUS_ENFEEBLEMENTS_ADDON_NAME = "_StatusCustom1";
    private const string STATUS_CONDITIONAL_ADDON_NAME  = "_StatusCustom3";
    private const uint   FIRST_SLOT_NODE_ID             = 2;
    private const uint   SLOT_TIMER_NODE_ID             = 2;
    private const uint   SLOT_ICON_NODE_ID              = 3;
    private const uint   SLOT_DISPEL_BAR_NODE_ID        = 4;
    private const uint   ICON_HIGH_RES_OFFSET           = 1_000_000;
    private const long   PAIR_WINDOW_MS                 = 500;
    private const float  REFRESH_THRESHOLD_SECONDS      = 1f;
    private const float  POSITION_EPSILON               = 0.01f;

    #endregion
}
