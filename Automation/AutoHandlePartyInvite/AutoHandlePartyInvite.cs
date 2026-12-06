using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Network;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using OmenTools;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Info.Game.Enums;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Notifications;
using OmniToolbox.UI;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class AutoHandlePartyInvite : OmniModuleBase
{
    private const uint ADDON_TEXT_LOG_FILTERS              = 370;
    private const uint ADDON_TEXT_TELEPORT_ACCEPT          = 1801;
    private const uint ADDON_TEXT_TELEPORT_DECLINE         = 1802;
    private const uint ADDON_TEXT_TELEPORT_HOLD            = 1803;
    private const uint ACTOR_CONTROL_RECEIVE_TELEPORT_OFFER = 204;
    private const uint ACTOR_CONTROL_CANCEL_TELEPORT_OFFER  = 205;
    private const uint TELEPORT_OFFER_PERMISSION_ID        = 142;
    private const long RESPONSE_RETRY_INTERVAL_MS          = 500;
    private const int  MAX_RESPONSE_ATTEMPTS               = 10;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Automation,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "Feature.AutoHandlePartyInvite.Title",
            ["Description"] = "Feature.AutoHandlePartyInvite.Description",
            ["Menu"] = "Feature.AutoHandlePartyInvite.Menu",
            ["Action.Accept"] = "Feature.AutoHandlePartyInvite.Action.Accept",
            ["Action.Decline"] = "Feature.AutoHandlePartyInvite.Action.Decline",
            ["CurrentSuffix"] = "Feature.AutoHandlePartyInvite.CurrentSuffix",
            ["Column.CharacterName"] = "Feature.AutoHandlePartyInvite.Column.CharacterName",
            ["Column.World"] = "Feature.AutoHandlePartyInvite.Column.World",
            ["Column.Party"] = "Feature.AutoHandlePartyInvite.Column.Party",
            ["Column.Teleport"] = "Feature.AutoHandlePartyInvite.Column.Teleport",
            ["Empty"] = "Feature.AutoHandlePartyInvite.Empty",
            ["NotLoggedIn"] = "Feature.AutoHandlePartyInvite.NotLoggedIn",
            ["Notify.RuleSet"] = "Feature.AutoHandlePartyInvite.Notify.RuleSet",
            ["Notify.Accepted"] = "Feature.AutoHandlePartyInvite.Notify.Accepted",
            ["Notify.Declined"] = "Feature.AutoHandlePartyInvite.Notify.Declined",
            ["Notify.TeleportAccepted"] = "Feature.AutoHandlePartyInvite.Notify.TeleportAccepted",
            ["Notify.TeleportDeclined"] = "Feature.AutoHandlePartyInvite.Notify.TeleportDeclined",
            ["Common.Action"] = "Common.Action",
            ["Common.Delete"] = "Common.Delete"
        });

    private readonly Settings       config;
    private readonly System.Action  saveConfig;
    private readonly IFeatureAccess featureGate;

    private Hook<PacketDispatcher.Delegates.HandleActorControlPacket>? HandleActorControlHook;

    private ulong  trackedOwnerContentID;
    private uint   trackedInviteTime;
    private string trackedInviterName = string.Empty;
    private ushort trackedWorldID;
    private bool   trackedHandled;
    private int    trackedAttempts;
    private long   nextAttemptTick;

    private ulong  trackedTeleportOwnerContentID;
    private string trackedTeleportInviterName = string.Empty;
    private ushort trackedTeleportWorldID;
    private uint   trackedTeleportAetheryteID;
    private bool   trackedTeleportHandled;

    internal AutoHandlePartyInvite
    (
        Settings       config,
        System.Action  saveConfig,
        IFeatureAccess featureGate
    )
    {
        this.config      = config;
        this.saveConfig  = saveConfig;
        this.featureGate = featureGate;
        if (NormalizeConfig(config))
        {
            saveConfig();
        }
    }

    public override bool HasSettings => true;

    public override bool DrawSettings() => Panel.Draw(this, config);

    public override bool ResetSettings()
    {
        if (!TryGetCurrentCharacterID(out var contentID) ||
            !config.Characters.Remove(contentID))
        {
            return false;
        }

        ResetTracking();
        return true;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        if (!featureGate.CanUsePrivateFeature(out var reason))
        {
            throw new InvalidOperationException(reason);
        }

        ResetTracking();
        HandleActorControlHook = DalamudServices.Hook.HookFromMemberFunction(
            typeof(PacketDispatcher.MemberFunctionPointers),
            nameof(PacketDispatcher.MemberFunctionPointers.HandleActorControlPacket),
            (PacketDispatcher.Delegates.HandleActorControlPacket)OnHandleActorControlPacket);
        activation.Add(HandleActorControlHook);
        activation.OnStopping(HandleActorControlHook.Disable);

        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));
        if (!FrameworkManager.Instance().Reg(OnUpdate, 100))
        {
            throw new InvalidOperationException("Auto handle party invite framework registration failed.");
        }

        var entry = new PartyInviteMenuEntry(this);
        activation.OnStopping(() => ContextMenuManager.Instance().Unreg(entry));
        ContextMenuManager.Instance().Reg(entry);
        HandleActorControlHook.Enable();
    }

    protected override void OnStop()
    {
        HandleActorControlHook = null;
        ResetTracking();
    }

    private void OnHandleActorControlPacket
    (
        uint         entityID,
        uint         category,
        uint         arg1,
        uint         arg2,
        uint         arg3,
        uint         arg4,
        uint         arg5,
        uint         arg6,
        uint         arg7,
        uint         arg8,
        GameObjectId targetID,
        bool         isRecorded
    )
    {
        HandleActorControlHook!.Original(
            entityID, category, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, targetID, isRecorded);

        if (isRecorded || !IsEnabled || Activation.IsStopping || DalamudServices.IsUnloading)
        {
            return;
        }

        try
        {
            if (category == ACTOR_CONTROL_CANCEL_TELEPORT_OFFER)
            {
                ResetTeleportTracking();
                return;
            }

            if (category == ACTOR_CONTROL_RECEIVE_TELEPORT_OFFER)
            {
                CaptureTeleportOffer(arg1, arg2, arg3);
            }
        }
        catch (Exception)
        {
        }
    }

    private void CaptureTeleportOffer
    (
        uint errorCode,
        uint aetheryteID,
        uint partyMemberIndex
    )
    {
        if (errorCode != 0 || aetheryteID == 0 || !TryGetCurrentCharacterID(out var ownerContentID))
        {
            ResetTeleportTracking();
            return;
        }

        var telepo = Telepo.Instance();
        if (telepo == null || !telepo->ActiveTeleportRequest)
        {
            ResetTeleportTracking();
            return;
        }

        var groupManager = GroupManager.Instance();
        var group = groupManager == null ? null : groupManager->GetGroup();
        var member = group == null ? null : group->GetPartyMemberByIndex((int)partyMemberIndex);
        if (member == null)
        {
            ResetTeleportTracking();
            return;
        }

        var inviterName = member->NameString.Trim();
        var inviterWorldID = ResolvePartyMemberHomeWorld(member);
        if (inviterName.Length == 0 || inviterWorldID == 0)
        {
            ResetTeleportTracking();
            return;
        }

        trackedTeleportOwnerContentID = ownerContentID;
        trackedTeleportInviterName    = inviterName;
        trackedTeleportWorldID        = inviterWorldID;
        trackedTeleportAetheryteID    = aetheryteID;
        trackedTeleportHandled        = false;
    }

    private void OnUpdate(IFramework framework)
    {
        if (!IsEnabled ||
            Activation.IsStopping ||
            DalamudServices.IsUnloading ||
            !featureGate.CanUsePrivateFeature(out _))
        {
            return;
        }

        if (!TryGetCurrentCharacterID(out var ownerContentID))
        {
            ResetTracking();
            return;
        }

        if (!config.Characters.TryGetValue(ownerContentID, out var rules) || rules.Count == 0)
        {
            if (trackedOwnerContentID != ownerContentID)
            {
                ResetPartyTracking();
            }

            if (trackedTeleportOwnerContentID != ownerContentID)
            {
                ResetTeleportTracking();
            }

            return;
        }

        ProcessPartyInvite(ownerContentID, rules);
        ProcessTeleportOffer(ownerContentID, rules);
    }

    private void ProcessPartyInvite
    (
        ulong            ownerContentID,
        List<PlayerRule> rules
    )
    {
        var proxy = InfoProxyPartyInvite.Instance();
        if (proxy == null)
        {
            ResetPartyTracking();
            return;
        }

        var inviteTime = proxy->InviteTime;
        if (inviteTime == 0 || proxy->InviterName.IsEmpty || proxy->InviterName.StringPtr.Value == null)
        {
            ResetPartyTracking();
            return;
        }

        var inviterName = proxy->InviterName.ToString().Trim();
        if (inviterName.Length == 0)
        {
            ResetPartyTracking();
            return;
        }

        var inviterWorldID = proxy->InviterWorldId;
        if (inviterWorldID == 0 && DalamudServices.ObjectTable.LocalPlayer is { } localPlayer)
        {
            inviterWorldID = (ushort)localPlayer.CurrentWorld.RowId;
        }

        if (inviterWorldID == 0)
        {
            return;
        }

        var isSameInvite = trackedOwnerContentID == ownerContentID &&
                           trackedInviteTime == inviteTime &&
                           trackedWorldID == inviterWorldID &&
                           string.Equals(trackedInviterName, inviterName, StringComparison.Ordinal);
        if (!isSameInvite)
        {
            trackedOwnerContentID = ownerContentID;
            trackedInviteTime     = inviteTime;
            trackedInviterName    = inviterName;
            trackedWorldID        = inviterWorldID;
            trackedHandled        = false;
            trackedAttempts       = 0;
            nextAttemptTick       = 0;
        }

        if (trackedHandled || trackedAttempts >= MAX_RESPONSE_ATTEMPTS)
        {
            return;
        }

        if (!TryGetRuleAction(rules, InviteKind.Party, inviterName, inviterWorldID, out var action))
        {
            return;
        }

        if (DalamudServices.Condition[ConditionFlag.BetweenAreas] ||
            DalamudServices.Condition[ConditionFlag.BetweenAreas51])
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now < nextAttemptTick)
        {
            return;
        }

        trackedAttempts++;
        var accept = action == HandleAction.Accept;
        if (!proxy->RespondToInvitation(proxy->InviterName.StringPtr, accept))
        {
            nextAttemptTick = now + RESPONSE_RETRY_INTERVAL_MS;
            return;
        }

        trackedHandled = true;
        var agent = AgentPartyInvite.Instance();
        if (agent != null && (agent->ConfirmAddonId != 0 || agent->IsAgentActive()))
        {
            agent->Hide();
        }

        OmniNotifier.Chat(
            BuildNotificationMessage(
                OmniLoc.Get(this, accept ? "Notify.Accepted" : "Notify.Declined"),
                inviterName,
                inviterWorldID));
    }

    private void ProcessTeleportOffer
    (
        ulong            ownerContentID,
        List<PlayerRule> rules
    )
    {
        var telepo = Telepo.Instance();
        var agent = AgentTeleport.Instance();
        if (telepo == null ||
            !telepo->ActiveTeleportRequest ||
            (trackedTeleportAetheryteID is > 0 and <= byte.MaxValue && agent != null && agent->PendingAetheryteId == 0))
        {
            ResetTeleportTracking();
            return;
        }

        if (trackedTeleportOwnerContentID != ownerContentID ||
            trackedTeleportInviterName.Length == 0 ||
            trackedTeleportWorldID == 0 ||
            trackedTeleportHandled)
        {
            return;
        }

        if (!TryGetRuleAction(rules, InviteKind.Teleport, trackedTeleportInviterName, trackedTeleportWorldID, out var action))
        {
            return;
        }

        if (DalamudServices.Condition[ConditionFlag.BetweenAreas] ||
            DalamudServices.Condition[ConditionFlag.BetweenAreas51])
        {
            return;
        }

        var accept = action == HandleAction.Accept;
        if (accept)
        {
            var conditions = Conditions.Instance();
            if (conditions == null || !conditions->HasPermission(TELEPORT_OFFER_PERMISSION_ID))
            {
                return;
            }
        }

        var selectYesno = Addons.SelectYesno;
        if (selectYesno != null && !selectYesno->IsAddonAndNodesReady())
        {
            return;
        }

        if (TryGetTeleportOfferDialog(selectYesno, out var dialog))
        {
            dialog->AtkUnitBase.Callback(accept ? 0 : 2);
        }
        else
        {
            ExecuteCommandManager.Instance().ExecuteCommand(
                ExecuteCommandFlag.AcceptTeleportOffer,
                accept ? 0u : 1u);
        }

        trackedTeleportHandled = true;
        OmniNotifier.Chat(
            BuildNotificationMessage(
                OmniLoc.Get(this, accept ? "Notify.TeleportAccepted" : "Notify.TeleportDeclined"),
                trackedTeleportInviterName,
                trackedTeleportWorldID));
    }

    private ContextMenuItem? CreateMenuItem(ContextMenuOpenedArgs args)
    {
        if (!IsEnabled ||
            Activation.IsStopping ||
            DalamudServices.IsUnloading ||
            !featureGate.CanUsePrivateFeature(out _) ||
            !TryGetCurrentCharacterID(out var ownerContentID) ||
            !TryResolveTargetPlayer(args, ownerContentID, out var playerName, out var worldID))
        {
            return null;
        }

        var menuTitle = OmniLoc.Get(this, "Menu");
        HandleAction currentAction = default;
        var hasRule = config.Characters.TryGetValue(ownerContentID, out var rules) &&
                      TryGetRuleAction(rules, InviteKind.Any, playerName, worldID, out currentAction);

        return new()
        {
            Name = menuTitle,
            Prefix = OmniContextMenu.Prefix,
            Submenu = new()
            {
                Title = menuTitle,
                Entries =
                [
                    new ContextMenuEntryInfo(
                        nameof(AutoHandlePartyInvite),
                        _ => CreateActionSubmenuItem(
                            playerName,
                            worldID,
                            HandleAction.Accept,
                            hasRule && currentAction == HandleAction.Accept)),
                    new ContextMenuEntryInfo(
                        nameof(AutoHandlePartyInvite),
                        _ => CreateActionSubmenuItem(
                            playerName,
                            worldID,
                            HandleAction.Decline,
                            hasRule && currentAction == HandleAction.Decline))
                ]
            }
        };
    }

    private ContextMenuItem CreateActionSubmenuItem
    (
        string       playerName,
        ushort       worldID,
        HandleAction action,
        bool         isCurrent
    )
    {
        var actionText = GetActionText(action);
        var label = isCurrent
            ? string.Format(OmniLoc.Get(this, "CurrentSuffix"), actionText)
            : actionText;

        return new()
        {
            Name = label,
            IsEnabled = !isCurrent,
            OnClicked = _ => SetRuleFromContextMenu(playerName, worldID, action)
        };
    }

    private void SetRuleFromContextMenu
    (
        string       playerName,
        ushort       worldID,
        HandleAction action
    )
    {
        if (!IsEnabled ||
            Activation.IsStopping ||
            DalamudServices.IsUnloading ||
            !featureGate.CanUsePrivateFeature(out _) ||
            !TryGetCurrentCharacterID(out var ownerContentID))
        {
            return;
        }

        if (!config.Characters.TryGetValue(ownerContentID, out var rules))
        {
            rules = [];
            config.Characters[ownerContentID] = rules;
        }

        var updated = false;
        for (var index = 0; index < rules.Count; index++)
        {
            var rule = rules[index];
            if (rule.WorldID != worldID ||
                !string.Equals(rule.PlayerName, playerName, StringComparison.Ordinal))
            {
                continue;
            }

            if (rule.Enabled && rule.Action == action && (rule.PartyInvite || rule.TeleportOffer))
            {
                return;
            }

            rule.Enabled = true;
            rule.Action  = action;
            if (!rule.PartyInvite && !rule.TeleportOffer)
            {
                rule.PartyInvite   = true;
                rule.TeleportOffer = true;
            }

            updated = true;
            break;
        }

        if (!updated)
        {
            rules.Add(
                new()
                {
                    Enabled = true,
                    PlayerName = playerName,
                    WorldID = worldID,
                    PartyInvite = true,
                    TeleportOffer = true,
                    Action = action
                });
        }

        if (trackedOwnerContentID == ownerContentID &&
            trackedWorldID == worldID &&
            string.Equals(trackedInviterName, playerName, StringComparison.Ordinal))
        {
            trackedHandled  = false;
            trackedAttempts = 0;
            nextAttemptTick = 0;
        }

        if (trackedTeleportOwnerContentID == ownerContentID &&
            trackedTeleportWorldID == worldID &&
            string.Equals(trackedTeleportInviterName, playerName, StringComparison.Ordinal))
        {
            trackedTeleportHandled = false;
        }

        saveConfig();
        OmniNotifier.Chat(
            BuildNotificationMessage(
                OmniLoc.Get(this, "Notify.RuleSet"),
                playerName,
                worldID,
                GetActionText(action)));
    }

    private static bool TryGetCurrentCharacterID(out ulong contentID)
    {
        contentID = 0;
        if (!DalamudServices.ClientState.IsLoggedIn || !DalamudServices.PlayerState.IsLoaded)
        {
            return false;
        }

        contentID = DalamudServices.PlayerState.ContentId;
        return contentID != 0;
    }

    private static bool TryGetRuleAction
    (
        List<PlayerRule> rules,
        InviteKind       kind,
        string           playerName,
        ushort           worldID,
        out HandleAction action
    )
    {
        for (var index = 0; index < rules.Count; index++)
        {
            var rule = rules[index];
            var matchesKind = kind switch
            {
                InviteKind.Party => rule.PartyInvite,
                InviteKind.Teleport => rule.TeleportOffer,
                _ => rule.PartyInvite || rule.TeleportOffer
            };
            if (rule.Enabled &&
                matchesKind &&
                rule.WorldID == worldID &&
                string.Equals(rule.PlayerName, playerName, StringComparison.Ordinal))
            {
                action = rule.Action;
                return true;
            }
        }

        action = default;
        return false;
    }

    private static ushort ResolvePartyMemberHomeWorld(PartyMember* member)
    {
        if (member->ContentId != 0)
        {
            var partyProxy = InfoProxyPartyMember.Instance();
            if (partyProxy != null)
            {
                var entry = partyProxy->GetEntryByContentId(member->ContentId);
                if (entry != null && entry->HomeWorld != 0)
                {
                    return entry->HomeWorld;
                }
            }
        }

        if (member->HomeWorld != 0)
        {
            return member->HomeWorld;
        }

        if (member->ContentId != 0)
        {
            for (var index = 0; index < DalamudServices.PartyList.Length; index++)
            {
                var partyMember = DalamudServices.PartyList[index];
                if (partyMember?.ContentId == member->ContentId && partyMember.World.RowId != 0)
                {
                    return (ushort)partyMember.World.RowId;
                }
            }
        }

        return DalamudServices.ObjectTable.LocalPlayer is { } localPlayer
            ? (ushort)localPlayer.CurrentWorld.RowId
            : (ushort)0;
    }

    private static bool TryGetTeleportOfferDialog
    (
        AtkUnitBase*          selectYesno,
        out AddonSelectYesno* dialog
    )
    {
        dialog = null;
        if (selectYesno == null || !selectYesno->IsAddonAndNodesReady())
        {
            return false;
        }

        var addon = (AddonSelectYesno*)selectYesno;
        if (addon->AtkValuesCount < 4)
        {
            return false;
        }

        if (!TryExtractAtkValueText(addon->AtkValues[1], out var button1) ||
            !TryExtractAtkValueText(addon->AtkValues[2], out var button2) ||
            !TryExtractAtkValueText(addon->AtkValues[3], out var button3))
        {
            return false;
        }

        if (!string.Equals(button1, LuminaWrapper.GetAddonText(ADDON_TEXT_TELEPORT_ACCEPT).Trim(), StringComparison.Ordinal) ||
            !string.Equals(button2, LuminaWrapper.GetAddonText(ADDON_TEXT_TELEPORT_HOLD).Trim(), StringComparison.Ordinal) ||
            !string.Equals(button3, LuminaWrapper.GetAddonText(ADDON_TEXT_TELEPORT_DECLINE).Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        dialog = addon;
        return true;
    }

    private static bool TryExtractAtkValueText
    (
        AtkValue   value,
        out string text
    )
    {
        if (value.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) ||
            !value.String.HasValue)
        {
            text = string.Empty;
            return false;
        }

        text = new ReadOnlySeStringSpan(value.String.AsSpan()).ExtractText().Trim();
        return text.Length > 0;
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
        worldID    = 0;

        if (args.DefaultAgentContext == null ||
            args.InventoryAgentContext != null ||
            args.TargetItemID != 0)
        {
            return false;
        }

        var addonName = args.Addon == null ? null : args.Addon->NameString;
        if (!IsSupportedAddon(addonName))
        {
            return false;
        }

        if (IsChatLogAddon(addonName) && IsChatTabMenu(args.DefaultAgentContext))
        {
            return false;
        }

        if (args.TargetObjectID != 0 &&
            DalamudServices.ObjectTable.SearchByID(args.TargetObjectID) is { } targetObject)
        {
            if (targetObject is not IPlayerCharacter targetPlayer)
            {
                return false;
            }

            playerName = targetPlayer.Name.Trim();
            worldID    = (ushort)targetPlayer.HomeWorld.RowId;
        }
        else if (args.TargetCharacter != null)
        {
            playerName = args.TargetCharacter->NameString.Trim();
            worldID    = args.TargetCharacter->HomeWorld;
        }
        else if (!string.IsNullOrWhiteSpace(args.TargetName) && args.TargetHomeWorldID > 0)
        {
            playerName = args.TargetName.Trim();
            worldID    = (ushort)args.TargetHomeWorldID;
        }

        if (playerName.Length == 0 ||
            worldID == 0 ||
            !LuminaGetter.TryGetRow<World>(worldID, out var world) ||
            world.Name.IsEmpty)
        {
            return false;
        }

        if (args.TargetContentID != 0 && args.TargetContentID == ownerContentID)
        {
            return false;
        }

        if (DalamudServices.ObjectTable.LocalPlayer is { } localPlayer &&
            localPlayer.HomeWorld.RowId == worldID &&
            string.Equals(localPlayer.Name, playerName, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private static bool IsSupportedAddon(string? addonName) =>
        addonName is null or
            "_TargetInfo" or
            "_TargetInfoMainTarget" or
            "_TargetInfoTargetTarget" or
            "_FocusTargetInfo" or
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
        {
            return false;
        }

        var firstText = contextMenu->EventParams[8].GetValueAsString();
        return firstText.Equals(LuminaWrapper.GetAddonText(ADDON_TEXT_LOG_FILTERS), StringComparison.OrdinalIgnoreCase);
    }

    private string GetActionText(HandleAction action) =>
        OmniLoc.Get(this, action == HandleAction.Accept ? "Action.Accept" : "Action.Decline");

    private static SeString BuildNotificationMessage
    (
        string  template,
        string  playerName,
        ushort  worldID,
        string? secondArg = null
    )
    {
        var playerDisplay = BuildPlayerSeString(playerName, worldID);
        using var rented = new RentedSeStringBuilder();
        var builder = rented.Builder;

        for (var index = 0; index < template.Length;)
        {
            if (index + 2 < template.Length && template[index] == '{' && template[index + 2] == '}')
            {
                if (template[index + 1] == '0')
                {
                    builder.Append(playerDisplay);
                    index += 3;
                    continue;
                }

                if (template[index + 1] == '1' && secondArg is not null)
                {
                    builder.Append(secondArg);
                    index += 3;
                    continue;
                }
            }

            var nextPlaceholder = template.IndexOf('{', index + 1);
            var end = nextPlaceholder < 0 ? template.Length : nextPlaceholder;
            builder.Append(template.AsSpan(index, end - index));
            index = end;
        }

        return builder.ToReadOnlySeString().ToDalamudString();
    }

    private static ReadOnlySeString BuildPlayerSeString
    (
        string playerName,
        ushort worldID
    )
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

    private void ResetTracking()
    {
        ResetPartyTracking();
        ResetTeleportTracking();
    }

    private void ResetPartyTracking()
    {
        trackedOwnerContentID = 0;
        trackedInviteTime     = 0;
        trackedInviterName    = string.Empty;
        trackedWorldID        = 0;
        trackedHandled        = false;
        trackedAttempts       = 0;
        nextAttemptTick       = 0;
    }

    private void ResetTeleportTracking()
    {
        trackedTeleportOwnerContentID = 0;
        trackedTeleportInviterName    = string.Empty;
        trackedTeleportWorldID        = 0;
        trackedTeleportAetheryteID    = 0;
        trackedTeleportHandled        = false;
    }

    private void ReevaluatePendingInvites()
    {
        ResetPartyTracking();
        trackedTeleportHandled = false;
    }

    private static bool NormalizeConfig(Settings config)
    {
        var changed = false;
        if (config.Characters is null)
        {
            config.Characters = [];
            return true;
        }

        List<ulong>? emptyCharacterIDs = null;
        foreach (var (contentID, rules) in config.Characters)
        {
            if (contentID == 0 || rules is null)
            {
                emptyCharacterIDs ??= [];
                emptyCharacterIDs.Add(contentID);
                continue;
            }

            var seen = new HashSet<(string Name, ushort WorldID)>();
            for (var index = rules.Count - 1; index >= 0; index--)
            {
                var rule = rules[index];
                var name = rule?.PlayerName?.Trim() ?? string.Empty;
                if (rule is null || name.Length == 0 || rule.WorldID == 0 || !seen.Add((name, rule.WorldID)))
                {
                    rules.RemoveAt(index);
                    changed = true;
                    continue;
                }

                if (!string.Equals(rule.PlayerName, name, StringComparison.Ordinal))
                {
                    rule.PlayerName = name;
                    changed         = true;
                }

                if (rule.Action is not (HandleAction.Accept or HandleAction.Decline))
                {
                    rule.Action = HandleAction.Accept;
                    changed     = true;
                }
            }

            if (rules.Count == 0)
            {
                emptyCharacterIDs ??= [];
                emptyCharacterIDs.Add(contentID);
            }
        }

        if (emptyCharacterIDs is not null)
        {
            for (var index = 0; index < emptyCharacterIDs.Count; index++)
            {
                config.Characters.Remove(emptyCharacterIDs[index]);
            }

            changed = true;
        }

        return changed;
    }

    private sealed class PartyInviteMenuEntry(AutoHandlePartyInvite module) : ContextMenuEntry
    {
        public override string Identifier => nameof(AutoHandlePartyInvite);

        public override ContextMenuItem? Create(ContextMenuOpenedArgs args) => module.CreateMenuItem(args);
    }

    private enum InviteKind
    {
        Any = 0,
        Party = 1,
        Teleport = 2
    }

    public enum HandleAction
    {
        Accept = 0,
        Decline = 1
    }

    public sealed class PlayerRule
    {
        public bool Enabled { get; set; } = true;

        public string PlayerName { get; set; } = string.Empty;

        public ushort WorldID { get; set; }

        public bool PartyInvite { get; set; } = true;

        public bool TeleportOffer { get; set; } = true;

        public HandleAction Action { get; set; } = HandleAction.Accept;
    }

    public sealed class Settings
    {
        public Dictionary<ulong, List<PlayerRule>> Characters { get; set; } = [];
    }
}
