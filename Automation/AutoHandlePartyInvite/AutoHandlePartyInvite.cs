using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using OmenTools;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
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
    private const uint ADDON_TEXT_LOG_FILTERS     = 370;
    private const long RESPONSE_RETRY_INTERVAL_MS = 500;
    private const int  MAX_RESPONSE_ATTEMPTS      = 10;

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
            ["Empty"] = "Feature.AutoHandlePartyInvite.Empty",
            ["NotLoggedIn"] = "Feature.AutoHandlePartyInvite.NotLoggedIn",
            ["Notify.RuleSet"] = "Feature.AutoHandlePartyInvite.Notify.RuleSet",
            ["Notify.Accepted"] = "Feature.AutoHandlePartyInvite.Notify.Accepted",
            ["Notify.Declined"] = "Feature.AutoHandlePartyInvite.Notify.Declined",
            ["Common.Action"] = "Common.Action",
            ["Common.Delete"] = "Common.Delete"
        });

    private readonly Settings       config;
    private readonly System.Action  saveConfig;
    private readonly IFeatureAccess featureGate;

    private ulong  trackedOwnerContentID;
    private uint   trackedInviteTime;
    private string trackedInviterName = string.Empty;
    private ushort trackedWorldID;
    private bool   trackedHandled;
    private int    trackedAttempts;
    private long   nextAttemptTick;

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
        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));
        if (!FrameworkManager.Instance().Reg(OnUpdate, 100))
        {
            throw new InvalidOperationException("Auto handle party invite framework registration failed.");
        }

        var entry = new PartyInviteMenuEntry(this);
        activation.OnStopping(() => ContextMenuManager.Instance().Unreg(entry));
        ContextMenuManager.Instance().Reg(entry);
    }

    protected override void OnStop()
    {
        ResetTracking();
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
                ResetTracking();
            }

            return;
        }

        var proxy = InfoProxyPartyInvite.Instance();
        if (proxy == null)
        {
            ResetTracking();
            return;
        }

        var inviteTime = proxy->InviteTime;
        if (inviteTime == 0 || proxy->InviterName.IsEmpty || proxy->InviterName.StringPtr.Value == null)
        {
            ResetTracking();
            return;
        }

        var inviterName = proxy->InviterName.ToString().Trim();
        if (inviterName.Length == 0)
        {
            ResetTracking();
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

        if (!TryGetRuleAction(rules, inviterName, inviterWorldID, out var action))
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
                      TryGetRuleAction(rules, playerName, worldID, out currentAction);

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

            if (rule.Enabled && rule.Action == action)
            {
                return;
            }

            rule.Enabled = true;
            rule.Action  = action;
            updated      = true;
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
        string           playerName,
        ushort           worldID,
        out HandleAction action
    )
    {
        for (var index = 0; index < rules.Count; index++)
        {
            var rule = rules[index];
            if (rule.Enabled &&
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
        trackedOwnerContentID = 0;
        trackedInviteTime     = 0;
        trackedInviterName    = string.Empty;
        trackedWorldID        = 0;
        trackedHandled        = false;
        trackedAttempts       = 0;
        nextAttemptTick       = 0;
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

        public HandleAction Action { get; set; } = HandleAction.Accept;
    }

    public sealed class Settings
    {
        public Dictionary<ulong, List<PlayerRule>> Characters { get; set; } = [];
    }
}
