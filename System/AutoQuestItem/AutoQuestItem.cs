using System.Collections.Frozen;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using LuminaQuest = Lumina.Excel.Sheets.Quest;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class AutoQuestItem
(
    AutoQuestItem.Settings config,
    Func<bool>             isAbortInputDown
) : OmniModuleBase
{
    private const long ACTION_COOLDOWN_MS = 150;
    private const long EVENT_ITEM_SUPPRESS_WINDOW_MS = 1500;
    private const int MAX_EVENT_ITEM_RETRIES = 30;
    private const uint HQ_ITEM_OFFSET = 1_000_000;
    private const uint KEY_ITEM_OFFSET = 2_000_000;
    private const uint LOG_MESSAGE_CANNOT_USE_NOW = 579;
    private const uint QUEST_ID_NORMALIZATION_MASK = 0x10000;

    private static readonly string[] InventoryEventAddons =
    [
        "InventoryEventGrid",
        "InventoryEventGrid0",
        "InventoryEventGrid0E"
    ];

    private static readonly FrozenSet<uint> SuppressedEventItemLogIDs =
    [
        7732,
        563
    ];

    private static readonly Lazy<FrozenDictionary<uint, HashSet<uint>>> QuestRowIDToEventItems = new(() =>
        LuminaGetter.Get<EventItem>()
            .Where(static item => item.Quest.RowId != 0 && item.Action.RowId != 0)
            .GroupBy(static item => item.Quest.RowId)
            .ToFrozenDictionary(
                static group => group.Key,
                static group => group.Select(static item => item.RowId).ToHashSet()));

    private readonly Settings config = config;

    private nint lastRequestAddon;
    private ushort lastRequestAddonID;
    private int pendingSlot = -1;
    private bool pendingOptionSent;
    private bool pendingSentHQ;
    private bool pendingConfirmSent;
    private uint pendingItemID;
    private InventoryType pendingContainer;
    private ushort pendingInventorySlot;
    private long lastRequestActionTick;
    private long lastEventItemAttemptTick;
    private int eventItemRetryCount;
    private bool pendingEventItemRetry;
    private bool requestSelectYesnoRegistered;
    private AddonEventRegistry? addonEvents;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoQuestItemTitle",
            ["Description"] = "AutoQuestItemDescription",
            ["Feature.AutoQuestItem.SubmitHQItem"] = "Feature.AutoQuestItem.SubmitHQItem",
            ["Feature.AutoQuestItem.SubmitHQItem.Help"] = "Feature.AutoQuestItem.SubmitHQItem.Help",
            ["Feature.AutoQuestItem.AutoUseEventItem"] = "Feature.AutoQuestItem.AutoUseEventItem",
            ["Feature.AutoQuestItem.AutoUseEventItem.Help"] = "Feature.AutoQuestItem.AutoUseEventItem.Help"
        });

    public override bool HasSettings => true;

    public override bool DrawSettings() => Panel.Draw(this, config);

    public override bool ResetSettings()
    {
        if (config.IsDefault)
            return false;

        config.ResetToDefaults();
        return true;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        ResetRuntimeState();

        var events = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        addonEvents = events;
        activation.OnStopping(() =>
        {
            UnregisterRequestSelectYesno();
            addonEvents = null;
            events.Dispose();
        });

        events.Register(AddonEvent.PostSetup, "Request", OnAddonRequest);
        events.Register(AddonEvent.PostDraw, "Request", OnAddonRequest);
        events.Register(AddonEvent.PreFinalize, "Request", OnAddonRequest);
        foreach (var addonName in InventoryEventAddons)
            events.Register(AddonEvent.PreShow, addonName, OnAddonInventoryEvent);

        if (!LogMessageManager.Instance().RegPre(OnPreReceiveMessage))
            throw new InvalidOperationException("Auto quest item log message registration failed.");
        activation.OnStopping(() => LogMessageManager.Instance().Unreg(OnPreReceiveMessage));

        if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, 100))
            throw new InvalidOperationException("Auto quest item update registration failed.");
        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));

        var request = DalamudServices.GameGUI.GetAddonByName<AddonRequest>("Request");
        if (request != null && request->IsVisible)
            RegisterRequestSelectYesno();
    }

    protected override void OnStop() => ResetRuntimeState();

    protected override bool OnInterruptAutomation()
    {
        if (!pendingEventItemRetry)
            return false;

        pendingEventItemRetry = false;
        eventItemRetryCount = 0;
        return true;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!pendingEventItemRetry || !IsEnabled || Activation.IsStopping)
            return;

        if (!config.AutoUseEventItem || isAbortInputDown())
        {
            pendingEventItemRetry = false;
            eventItemRetryCount = 0;
            return;
        }

        if (++eventItemRetryCount > MAX_EVENT_ITEM_RETRIES)
        {
            pendingEventItemRetry = false;
            eventItemRetryCount = 0;
            return;
        }

        TryUseNearbyEventItem();
    }

    private void OnPreReceiveMessage
    (
        ref bool                isPrevented,
        ref uint                logMessageID,
        ref LogMessageQueueItem values
    )
    {
        if (!IsEnabled || Activation.IsStopping || !config.AutoUseEventItem)
            return;

        if (SuppressedEventItemLogIDs.Contains(logMessageID) &&
            lastEventItemAttemptTick != 0 &&
            Environment.TickCount64 - lastEventItemAttemptTick <= EVENT_ITEM_SUPPRESS_WINDOW_MS)
        {
            isPrevented = true;
        }

        if (logMessageID == LOG_MESSAGE_CANNOT_USE_NOW &&
            values.Parameters.Count > 0 &&
            values.Parameters[0].IntValue > 0 &&
            LuminaGetter.TryGetRow<EventItem>((uint)values.Parameters[0].IntValue, out _))
        {
            TryUseNearbyEventItem();
        }
    }

    private void OnAddonRequest
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (!IsEnabled || Activation.IsStopping)
            return;

        switch (type)
        {
            case AddonEvent.PostSetup:
                ResetRequestState();
                RegisterRequestSelectYesno();
                break;
            case AddonEvent.PostDraw:
                if (!isAbortInputDown())
                    OperateOnRequest((AddonRequest*)args.Addon.Address);
                break;
            case AddonEvent.PreFinalize:
                UnregisterRequestSelectYesno();
                ResetRequestState();
                break;
        }
    }

    private void OnAddonSelectYesno
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (!IsEnabled || Activation.IsStopping || !config.SubmitHQItem || isAbortInputDown())
            return;

        if (!pendingOptionSent || !pendingSentHQ || pendingConfirmSent)
            return;

        var confirmation = (AddonSelectYesno*)args.Addon.Address;
        if (confirmation == null || !confirmation->IsVisible || confirmation->PromptText == null)
            return;

        var prompt = confirmation->PromptText->NodeText.ToString();
        if (!QuestAddonHelpers.MatchesHQConfirmationText(prompt))
            return;

        var request = DalamudServices.GameGUI.GetAddonByName<AddonRequest>("Request");
        var manager = InventoryManager.Instance();
        if (request == null || !request->IsVisible || (nint)request != lastRequestAddon ||
            ((AtkUnitBase*)request)->Id != lastRequestAddonID || manager == null)
            return;

        var candidate = manager->GetInventorySlot(pendingContainer, pendingInventorySlot);
        if (candidate == null || candidate->GetItemId() != pendingItemID)
            return;

        if (QuestAddonHelpers.ClickQuestButton((AtkUnitBase*)confirmation, confirmation->YesButton))
            pendingConfirmSent = true;
    }

    private void OperateOnRequest(AddonRequest* addon)
    {
        if (addon == null || !addon->IsVisible || !((AtkUnitBase*)addon)->IsReady)
            return;

        var now = Environment.TickCount64;
        if (now - lastRequestActionTick < ACTION_COOLDOWN_MS)
            return;

        var addonPtr = (nint)addon;
        var addonID = ((AtkUnitBase*)addon)->Id;
        if (addonPtr != lastRequestAddon || addonID != lastRequestAddonID)
        {
            ResetRequestState();
            lastRequestAddon = addonPtr;
            lastRequestAddonID = addonID;
            RegisterRequestSelectYesno();
        }

        var uiState = UIState.Instance();
        var agent = AgentNpcTrade.Instance();
        var manager = InventoryManager.Instance();
        var handIn = manager == null ? null : manager->GetInventoryContainer(InventoryType.HandIn);
        if (uiState == null || agent == null || handIn == null || !handIn->IsLoaded)
            return;

        var requests = uiState->NpcTrade.Requests;
        if (requests.Count == 0 || requests.Count > requests.Items.Length || requests.Count > handIn->Size)
            return;

        if (addon->HandOverButton != null && addon->HandOverButton->IsEnabled)
        {
            if (QuestAddonHelpers.ClickQuestButton((AtkUnitBase*)addon, addon->HandOverButton))
                lastRequestActionTick = now;
            return;
        }

        for (ushort i = 0; i < requests.Count; i++)
        {
            var req = requests.Items[i];
            if (req.ItemId == 0 || req.RequiredQuantity <= 0 || req.WantCollectible || req.MinCollectibility != 0 ||
                req.WantMateriaFilledSlots != 0 || req.WantMateriaIds.ContainsAnyExcept((ushort)0))
                return;

            var baseItemID = req.ItemId is >= HQ_ITEM_OFFSET and < KEY_ITEM_OFFSET
                ? req.ItemId - HQ_ITEM_OFFSET
                : req.ItemId;
            var requireHQ = req.WantHQ || req.ItemId is >= HQ_ITEM_OFFSET and < KEY_ITEM_OFFSET;

            var slotState = handIn->GetInventorySlot(i);
            if (QuestAddonHelpers.MatchesHandOverRequirement(slotState, baseItemID, req.RequiredQuantity, requireHQ))
            {
                if (pendingSlot == i)
                {
                    pendingSlot = -1;
                    pendingOptionSent = false;
                    pendingSentHQ = false;
                    pendingConfirmSent = false;
                }
                continue;
            }

            if (pendingSlot == i && pendingOptionSent)
                return;

            var picker = DalamudServices.GameGUI.GetAddonByName<AtkUnitBase>("ContextIconMenu");
            if (picker == null || !picker->IsVisible || !picker->IsReady || agent->SelectedTurnInSlot != i)
            {
                if (pendingSlot != i)
                {
                    pendingSlot = i;
                    pendingOptionSent = false;
                    pendingSentHQ = false;
                    pendingConfirmSent = false;
                    agent->SelectTurnInSlot(i);
                    lastRequestActionTick = now;
                }
                return;
            }

            var optionCount = agent->SelectedTurnInSlotItemOptions;
            if (optionCount <= 0 || optionCount > agent->SelectedTurnInSlotItemOptionValues.Length)
                return;

            var choice = -1;
            InventoryItem* selected = null;
            for (var option = 0; option < optionCount; option++)
            {
                var candidate = agent->SelectedTurnInSlotItemOptionValues[option].Value;
                if (!QuestAddonHelpers.MatchesHandOverRequirement(candidate, baseItemID, req.RequiredQuantity, requireHQ))
                    continue;
                if (!requireHQ && candidate->IsHighQuality() && !config.SubmitHQItem)
                    continue;
                if (selected != null && (!selected->IsHighQuality() || candidate->IsHighQuality()))
                    continue;

                choice = option;
                selected = candidate;
            }

            if (selected == null)
                return;

            pendingSlot = i;
            pendingOptionSent = true;
            pendingSentHQ = selected->IsHighQuality();
            pendingConfirmSent = false;
            pendingItemID = selected->GetItemId();
            pendingContainer = selected->GetInventoryType();
            pendingInventorySlot = selected->GetSlot();
            lastRequestActionTick = now;
            AgentId.NpcTrade.SendEvent(1, 0, choice, pendingItemID, 0U, 0);
            return;
        }
    }

    private void OnAddonInventoryEvent
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (!IsEnabled || Activation.IsStopping || !config.AutoUseEventItem || isAbortInputDown())
            return;

        eventItemRetryCount = 0;
        TryUseNearbyEventItem();
    }

    private void TryUseNearbyEventItem()
    {
        var uiModule = UIModule.Instance();
        if (uiModule == null || !uiModule->IsInventoryOpen() ||
            DalamudServices.Condition[ConditionFlag.Casting] ||
            DalamudServices.Condition[ConditionFlag.InCombat])
            return;

        var request = DalamudServices.GameGUI.GetAddonByName<AddonRequest>("Request");
        if (request != null && request->IsVisible)
            return;

        if (!TryFindNearbyQuest(out var questRowID))
            return;

        if (!QuestRowIDToEventItems.Value.TryGetValue(questRowID, out var validEventItems))
            return;

        if (DalamudServices.Condition[ConditionFlag.OccupiedInQuestEvent])
        {
            pendingEventItemRetry = true;
            return;
        }

        pendingEventItemRetry = false;
        eventItemRetryCount = 0;

        var target = ResolveEventItemTarget();
        if (target is null)
            return;

        var container = InventoryManager.Instance()->GetInventoryContainer(InventoryType.KeyItems);
        if (container == null || !container->IsLoaded)
            return;

        lastEventItemAttemptTick = Environment.TickCount64;
        var useActionManager = UseActionManager.Instance();
        for (var i = 0; i < container->Size; i++)
        {
            if (DalamudServices.Condition[ConditionFlag.Casting])
                return;

            var slot = container->GetInventorySlot(i);
            if (slot == null || slot->ItemId == 0 || !validEventItems.Contains(slot->ItemId))
                continue;

            useActionManager.UseActionLocation(ActionType.EventItem, slot->ItemId, target.GameObjectID, target.Position);
        }
    }

    private static bool TryFindNearbyQuest(out uint questRowID)
    {
        questRowID = 0;
        var localPlayer = DalamudServices.ObjectTable.LocalPlayer;
        var hud = AgentHUD.Instance();
        var questManager = QuestManager.Instance();
        if (localPlayer is null || hud == null || questManager == null)
            return false;

        var validMarkerNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var marker in hud->MapMarkers.AsSpan())
        {
            if (marker.TooltipString == null || (nint)marker.TooltipString <= 0)
                continue;

            var markerName = marker.TooltipString->ToString();
            if (string.IsNullOrWhiteSpace(markerName))
                continue;

            var distance = Vector3.Distance(localPlayer.Position, marker.Position);
            var threshold = marker.Radius <= 1f ? 5f : marker.Radius;
            if (distance <= threshold)
                validMarkerNames.Add(markerName);
        }

        if (validMarkerNames.Count == 0)
            return false;

        foreach (var quest in questManager->NormalQuests)
        {
            if (quest.QuestId == 0 || quest.IsHidden)
                continue;

            var rowID = NormalizeQuestID(quest.QuestId);
            if (!LuminaGetter.TryGetRow<LuminaQuest>(rowID, out var row))
                continue;

            var name = row.Name.ToString();
            if (!string.IsNullOrEmpty(name) && validMarkerNames.Contains(name))
            {
                questRowID = rowID;
                return true;
            }
        }

        return false;
    }

    private static IGameObject? ResolveEventItemTarget()
    {
        var objectTable = OmenTools.Dalamud.Services.Game.Object.Abstractions.IObjectTable.Instance();
        var target = objectTable.CreateObjectReference((nint)TargetSystem.Instance()->Target);
        if (target is not null)
            return target;

        var localPlayer = objectTable.LocalPlayer;
        if (localPlayer is null)
            return null;

        IGameObject? nearest = null;
        var nearestDistSq = float.MaxValue;
        foreach (var obj in objectTable)
        {
            if (obj is null || obj.GameObjectID is 0 or 0xE000_0000 || !obj.IsTargetable)
                continue;

            if (obj.ObjectKind is not (Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj or
                Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventNpc or
                Dalamud.Game.ClientState.Objects.Enums.ObjectKind.BattleNpc))
                continue;

            var distSq = Vector3.DistanceSquared(localPlayer.Position, obj.Position);
            if (distSq < nearestDistSq)
            {
                nearestDistSq = distSq;
                nearest = obj;
            }
        }

        return nearest;
    }

    private void RegisterRequestSelectYesno()
    {
        if (requestSelectYesnoRegistered || addonEvents is null)
            return;

        addonEvents.Register(AddonEvent.PostSetup, "SelectYesno", OnAddonSelectYesno);
        requestSelectYesnoRegistered = true;
    }

    private void UnregisterRequestSelectYesno()
    {
        if (!requestSelectYesnoRegistered || addonEvents is null)
            return;

        addonEvents.Release(AddonEvent.PostSetup, "SelectYesno", OnAddonSelectYesno);
        requestSelectYesnoRegistered = false;
    }

    private void ResetRequestState()
    {
        lastRequestAddon = 0;
        lastRequestAddonID = 0;
        pendingSlot = -1;
        pendingOptionSent = false;
        pendingSentHQ = false;
        pendingConfirmSent = false;
        pendingItemID = 0;
        pendingContainer = default;
        pendingInventorySlot = 0;
    }

    private void ResetRuntimeState()
    {
        ResetRequestState();
        lastRequestActionTick = 0;
        lastEventItemAttemptTick = 0;
        eventItemRetryCount = 0;
        pendingEventItemRetry = false;
    }

    private static uint NormalizeQuestID(uint id) =>
        id is > 0 and < QUEST_ID_NORMALIZATION_MASK ? id | QUEST_ID_NORMALIZATION_MASK : id;

    public sealed class Settings
    {
        public bool SubmitHQItem = true;
        public bool AutoUseEventItem = true;

        internal bool IsDefault =>
            SubmitHQItem &&
            AutoUseEventItem;

        internal void ResetToDefaults()
        {
            SubmitHQItem = true;
            AutoUseEventItem = true;
        }
    }
}
