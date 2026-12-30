using OmniToolbox.UI.Widgets;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.AddonEvent;
using OmenTools.Interop.Game.AgentEvent;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Operations;
using OmniToolbox.UI.Theme;
using TreeTools.Threading;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class AutoLogin
(
    AutoLogin.Settings config,
    Action      saveConfig
) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System,
        Commands =
        [
            new ModuleCommand(
                "Feature.AutoLogin.CommandDescription",
                OmniCommandCatalog.Format("relogin", "角色名@服务器"))
        ]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoLoginTitle",
            ["Description"] = "AutoLoginDescription",
            ["Feature.AutoLogin.Add"] = "Feature.AutoLogin.Add",
            ["Feature.AutoLogin.Column.Actions"] = "Feature.AutoLogin.Column.Actions",
            ["Feature.AutoLogin.Column.CharacterName"] = "Feature.AutoLogin.Column.CharacterName",
            ["Feature.AutoLogin.Column.World"] = "Feature.AutoLogin.Column.World",
            ["Feature.AutoLogin.CommandDescription"] = "Feature.AutoLogin.CommandDescription",
            ["Feature.AutoLogin.Delete"] = "Feature.AutoLogin.Delete"
        });

    private TaskHelper          tasks               = null!;
    private AddonEventRegistry? addonEvents;
    private AutoLoginTarget?    manualTarget;
    private bool                suspendedUntilLogin;
    private bool                suppressNextLogout;
    private long                nextLoginAttemptAt;

    protected override void OnStart(FeatureLifetime activation)
    {
        tasks = new()
        {
            RetryIntervalMS = 100,
            TimeoutMS = 180_000
        };
        activation.Add(tasks);
        activation.OnStopping(() => addonEvents?.Dispose());
        activation.OnStopping(() => DalamudServices.ClientState.Login -= OnLogin);
        activation.OnStopping(() => DalamudServices.ClientState.Logout -= OnLogout);
        activation.OnStopping(() => tasks.Abort());
        activation.OnStopping(() =>
        {
            if (characterSwitch is { } request)
            {
                CompleteCharacterSwitch(request, OperationState.Cancelled, "ModuleStopped");
                PublishCharacterSwitchResult(request);
            }
        });
        tasks.LeaveBusyState += OnLoginTasksIdle;
        activation.OnStopping(() => tasks.LeaveBusyState -= OnLoginTasksIdle);

        suspendedUntilLogin = false;
        suppressNextLogout  = false;
        nextLoginAttemptAt  = 0;

        Activation.OnStopping(() => tasks.TaskTimeout -= OnTaskFailed);
        tasks.TaskTimeout += OnTaskFailed;
        Activation.OnStopping(() => tasks.TaskGetException -= OnTaskFailed);
        tasks.TaskGetException += OnTaskFailed;
        DalamudServices.ClientState.Login += OnLogin;
        DalamudServices.ClientState.Logout += OnLogout;
        addonEvents = new(DalamudServices.AddonLifecycle);
        addonEvents.Register(AddonEvent.PostSetup, "LobbyDKT", OnLobbyTravel);
        addonEvents.Register(AddonEvent.PostSetup, "_TitleMenu", OnLoginLobby);
        addonEvents.Register(AddonEvent.PreDraw, "_TitleMenu", OnLoginLobby);
        addonEvents.Register(AddonEvent.PostSetup, "_CharaSelectListMenu", OnLoginLobby);
        addonEvents.Register(AddonEvent.PreDraw, "_CharaSelectListMenu", OnLoginLobby);
        addonEvents.Register(AddonEvent.PreDraw, "Dialogue", OnLoginDialogue);
        StartLoginLockBypass(activation);
        if (GameState.IsLoggedIn)
            GetCurrentAccountTargets();
        OnLoginDialogue(AddonEvent.PreDraw, null);
        OnLoginLobby(AddonEvent.PostSetup, null);
    }

    protected override void OnStop()
    {
        StopLoginLockBypass();
        if (characterSwitch is { } request)
        {
            CompleteCharacterSwitch(request, OperationState.Cancelled, "ModuleStopped");
            PublishCharacterSwitchResult(request);
        }
        tasks        = null!;
        addonEvents  = null;
        manualTarget = null;
    }

    protected override bool OnInterruptAutomation()
    {
        if (characterSwitch is { } request)
        {
            CompleteCharacterSwitch(request, OperationState.Cancelled, "Cancelled");
            return true;
        }

        if (tasks is not { IsBusy: true } && nextLoginAttemptAt == 0)
        {
            return false;
        }

        SuspendUntilNextLogin();
        return true;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = false;
        using var cellPadding = ImRaii.PushStyle(
            ImGuiStyleVar.CellPadding,
            new Vector2(ImGui.GetStyle().CellPadding.X, OmniTheme.Scale(2f)));
        var rowContentHeight = MathF.Max(
            OmniTheme.CheckboxSize(),
            MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight()));
        var addLabel = OmniLoc.Get(this, "Feature.AutoLogin.Add");
        var deleteLabel = OmniLoc.Get(this, "Feature.AutoLogin.Delete");
        var addSize = OmniControls.CompactButtonSize(addLabel);
        var deleteSize = OmniControls.CompactButtonSize(deleteLabel);
        var actionLabel = OmniLoc.Get(this, "Feature.AutoLogin.Column.Actions");
        var actionWidth = MathF.Max(OmniTextMeasurements.Measure(actionLabel).X, MathF.Max(addSize.X, deleteSize.X));
        var rowStride = rowContentHeight + ImGui.GetStyle().CellPadding.Y * 2f;
        var border = ImGui.GetStyle().ChildBorderSize * 2f;
        var inlineHeight = OmniControls.AdaptiveInlineTableHeight(
            rowStride * (config.Targets.Count + 1) + border,
            rowStride * 5f + border,
            out var scroll);
        var tableHeight = scroll ? inlineHeight : 0f;
        bool addTarget;

        var nameWidth = ImGui.GetFontSize() * 6f;
        var worldWidth = ImGui.GetFontSize() * 6f;
        foreach (var target in config.Targets)
        {
            nameWidth  = MathF.Max(nameWidth, OmniTextMeasurements.Measure(target.CharacterName).X);
            worldWidth = MathF.Max(worldWidth, OmniTextMeasurements.Measure(LuminaWrapper.GetWorldName(target.WorldID)).X + ImGui.GetTextLineHeight());
        }
        using (var table = OmniControls.DataTable(
                   "##AutoLoginTargets",
                   ["##autoLoginEnabled", OmniLoc.Get(this, "Feature.AutoLogin.Column.CharacterName"),
                       OmniLoc.Get(this, "Feature.AutoLogin.Column.World"), actionLabel],
                   [OmniControls.MeasureCheckbox(string.Empty).X, nameWidth, worldWidth, actionWidth],
                   [OmniControls.MeasureCheckbox(string.Empty).X, nameWidth, worldWidth, actionWidth], out var detailLayout,
                   ImGuiTableFlags.Borders |
                   ImGuiTableFlags.RowBg |
                   (scroll ? ImGuiTableFlags.ScrollY : ImGuiTableFlags.None) |
                   ImGuiTableFlags.NoSavedSettings |
                   ImGuiTableFlags.SizingStretchProp,
                   2, new Vector2(ImGui.GetContentRegionAvail().X, tableHeight), stretchColumn: 1))
        {
            if (!table)
            {
                return false;
            }

            ImGui.TableSetupScrollFreeze(0, 1);
            OmniControls.BeginTableHeaderRow(rowContentHeight);
            ImGui.TableNextColumn();
            ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
            var allEnabled = config.Targets.Count > 0 && config.Targets.All(static target => target.Enabled);
            using (ImRaii.Disabled(config.Targets.Count == 0))
            {
                OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowContentHeight);
                if (OmniControls.Checkbox("##autoLoginAllEnabled", ref allEnabled))
                {
                    foreach (var target in config.Targets)
                    {
                        target.Enabled = allEnabled;
                    }

                    changed = true;
                }
            }

            if (!detailLayout)
            {
                OmniControls.TableHeader(OmniLoc.Get(this, "Feature.AutoLogin.Column.CharacterName"), rowContentHeight);
                OmniControls.TableHeader(OmniLoc.Get(this, "Feature.AutoLogin.Column.World"), rowContentHeight);
                OmniControls.TableHeader(actionLabel, rowContentHeight);
            }

            var removeIndex = -1;
            for (var index = 0; index < config.Targets.Count; index++)
            {
                var target = config.Targets[index];
                using var targetID = ImRaii.PushId($"autoLoginTarget{index}");
                ImGui.TableNextRow(ImGuiTableRowFlags.None, rowContentHeight);

                ImGui.TableNextColumn();
                OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowContentHeight);
                var enabled = target.Enabled;
                if (OmniControls.Checkbox("##enabled", ref enabled))
                {
                    target.Enabled = enabled;
                    changed        = true;
                }

                OmniControls.NextTableField(OmniLoc.Get(this, "Feature.AutoLogin.Column.CharacterName"), detailLayout);
                if (detailLayout)
                    OmniControls.TableTextWrappedCentered(target.CharacterName);
                else
                    OmniControls.TableTextCentered(target.CharacterName, rowContentHeight);

                OmniControls.NextTableField(OmniLoc.Get(this, "Feature.AutoLogin.Column.World"), detailLayout);
                OmniControls.TableWorldNameCentered(LuminaWrapper.GetWorldName(target.WorldID), rowContentHeight);

                OmniControls.NextTableField(actionLabel, detailLayout);
                OmniControls.CenterTableItem(deleteSize, rowContentHeight);
                if (OmniControls.SmallButton($"{deleteLabel}##delete", false, deleteSize))
                {
                    removeIndex = index;
                }
            }

            if (removeIndex >= 0)
            {
                config.Targets.RemoveAt(removeIndex);
                changed = true;
            }

            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowContentHeight);
            ImGui.TableSetColumnIndex(detailLayout ? 0 : 3);
            OmniControls.CenterTableItem(addSize, rowContentHeight);
            addTarget = OmniControls.SmallButton($"{addLabel}##add", false, addSize);
        }

        if (addTarget)
        {
            changed |= TryAddTarget();
        }

        return changed;
    }

    private void OnTaskFailed(TaskHelperTask task)
    {
        if (task.Name.StartsWith($"{nameof(SwitchCharacterAsync)}:", StringComparison.Ordinal))
            return;

        if (GameState.IsLoggedIn)
            SuspendUntilNextLogin();
        else
            RetryLogin();
    }

    private void RetryLogin()
    {
        tasks.Abort();
        nextLoginAttemptAt = Environment.TickCount64 + LOGIN_RETRY_DELAY_MS;
    }

    public void SuspendUntilNextLogin()
    {
        if (characterSwitch is { } request)
        {
            CompleteCharacterSwitch(request, OperationState.Failed, "LoginSuspended");
            return;
        }

        suspendedUntilLogin = true;
        nextLoginAttemptAt  = 0;
        tasks.Abort();
        manualTarget = null;
    }

    internal void SuppressNextLogoutAutoLogin()
    {
        if (characterSwitch is not null)
        {
            return;
        }

        suppressNextLogout  = true;
        suspendedUntilLogin = true;
        nextLoginAttemptAt  = 0;
        tasks.Abort();
        manualTarget = null;
    }

    internal void ClearNextLogoutAutoLoginSuppression()
    {
        if (!suppressNextLogout)
        {
            return;
        }

        suppressNextLogout  = false;
        suspendedUntilLogin = false;
    }

    private void OnLogin()
    {
        if (characterSwitch is null)
        {
            tasks.Abort();
            manualTarget = null;
        }
        suppressNextLogout  = false;
        suspendedUntilLogin = false;
        nextLoginAttemptAt  = 0;
        GetCurrentAccountTargets();
    }

    private void OnLogout
    (
        int _,
        int unusedReason
    )
    {
        if (characterSwitch is not null)
            return;

        tasks.Abort();
        nextLoginAttemptAt = 0;
        if (suppressNextLogout)
        {
            suppressNextLogout  = false;
            suspendedUntilLogin = true;
            return;
        }

        suspendedUntilLogin = false;
    }

    public AutoLoginTarget[] GetCurrentAccountTargets()
    {
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (!GameState.IsLoggedIn || player is null)
            return [];

        var accountInfo = AccountInfo.Instance();
        if (accountInfo is null || accountInfo->AccountID == 0)
            return [];

        var accountID = accountInfo->AccountID;
        var characterName = player.Name;
        var homeWorldID = DalamudServices.PlayerState.HomeWorld.RowId;
        var currentContentID = LocalPlayerState.ContentID;
        var hasCurrentCharacter = currentContentID != 0 &&
                                  accountInfo->Characters.Any(character => character.ContentID == currentContentID);
        var changed = false;
        foreach (var target in config.Targets)
        {
            if (target.AccountID == accountID)
                continue;

            var isCurrentCharacter = target.WorldID == homeWorldID &&
                                     target.CharacterName.Equals(characterName, StringComparison.Ordinal);
            if (!isCurrentCharacter &&
                (!hasCurrentCharacter || !accountInfo->Characters.Any(character =>
                    character.ContentID != 0 && character.HomeWorld == target.WorldID &&
                    character.Name.ToString().Equals(target.CharacterName, StringComparison.Ordinal))))
                continue;

            target.AccountID = accountID;
            changed          = true;
        }

        if (changed)
            saveConfig();

        return [.. config.Targets.Where(target => target.AccountID == accountID)];
    }

    public bool TryRelog(AutoLoginTarget target)
    {
        if (!IsEnabled || Activation.IsStopping ||
            suspendedUntilLogin ||
            !GameState.IsLoggedIn ||
            GameState.ContentFinderCondition != 0 ||
            characterSwitch is not null ||
            tasks.IsBusy ||
            !config.Targets.Any(candidate =>
                candidate.WorldID == target.WorldID &&
                candidate.CharacterName.Equals(target.CharacterName, StringComparison.Ordinal)))
        {
            return false;
        }

        var current = DalamudServices.ObjectTable.LocalPlayer;
        if (current is not null &&
            current.Name.Equals(target.CharacterName, StringComparison.Ordinal) &&
            DalamudServices.PlayerState.CurrentWorld.RowId == target.WorldID)
        {
            return false;
        }

        manualTarget = target;
        tasks.Abort();
        EnqueueLoginStep(null,
            () =>
            {
                if (!GameState.IsLoggedIn)
                    return true;

                ChatManager.Instance().SendMessage("/logout");
                return true;
            },
            "Request logout");
        EnqueueLoginStep(null,
            () => !GameState.IsLoggedIn || AddonSelectYesnoEvent.ClickYes(),
            "Confirm logout",
            timeoutMS: 30_000);
        return true;
    }

    public override bool TryHandleCommand
    (
        string command,
        string arguments
    )
    {
        if (!TryParseTarget(arguments, out var target))
        {
            return false;
        }

        TryRelog(target);
        return true;
    }

    private void OnLobbyTravel
    (
        AddonEvent eventType,
        AddonArgs  args
    ) => SuspendUntilNextLogin();

    private void OnLoginDialogue
    (
        AddonEvent eventType,
        AddonArgs? args
    )
    {
        if (Activation.IsStopping || suspendedUntilLogin ||
            characterSwitch is not null || GameState.IsLoggedIn ||
            Environment.TickCount64 < nextLoginAttemptAt ||
            (manualTarget is null && !config.Targets.Any(candidate => candidate.Enabled)) ||
            IsLobbyTravelReady())
            return;

        if (!AddonHelper.TryGetByName("Dialogue", out var dialogue) ||
            !dialogue->IsAddonAndNodesReady())
            return;

        var confirm = dialogue->GetComponentButtonById(4);
        if (confirm == null || !confirm->IsEnabled)
            return;

        RetryLogin();
        confirm->Click();
    }

    private void OnLoginLobby
    (
        AddonEvent eventType,
        AddonArgs? args
    )
    {
        if (Activation.IsStopping || suspendedUntilLogin ||
            Environment.TickCount64 < nextLoginAttemptAt)
        {
            return;
        }

        var lobbyTravelReady = IsLobbyTravelReady();
        var target = manualTarget;
        if (GameState.IsLoggedIn || tasks.IsBusy || lobbyTravelReady ||
            characterSwitch is not null ||
            (target is null && !config.Targets.Any(candidate => candidate.Enabled)))
        {
            return;
        }

        if ((AddonHelper.TryGetByName("Dialogue", out var dialogue) && dialogue->IsAddonAndNodesReady()) ||
            (AddonHelper.TryGetByName("TitleConnect", out var connecting) && connecting->IsAddonAndNodesReady()) ||
            (AddonHelper.TryGetByName("SelectYesno", out var confirmation) && confirmation->IsAddonAndNodesReady()))
            return;

        if (!(AddonHelper.TryGetByName("_TitleMenu", out var titleMenu) && titleMenu->IsAddonAndNodesReady()) &&
            !(AddonHelper.TryGetByName("_CharaSelectListMenu", out var characterSelect) && characterSelect->IsAddonAndNodesReady()))
            return;

        nextLoginAttemptAt = 0;
        EnqueueLogin(target);
    }

    private void EnqueueLogin
    (
        AutoLoginTarget?        target,
        CharacterSwitchRequest? request = null
    )
    {
        if (request is not null)
            request.AwaitingLogin = true;

        uint dataCenterID = 0;
        if (target is not null)
        {
            if (!Worlds.TryGetPlayableWorld(target.WorldID, out var targetWorld))
            {
                return;
            }

            dataCenterID = targetWorld.DataCenter.RowId;
        }

        if (request is null)
            tasks.Abort();
        EnqueueLoginStep(request,
            () =>
            {
                tasks.DelayNext(LOBBY_TRAVEL_SETTLE_DELAY_MS);
                return true;
            },
            "Wait for lobby travel state");
        EnqueueLoginStep(request,
            () =>
            {
                if (target is null || GameState.IsCN || IsLobbyTravelReady())
                    return true;

                var agent = AgentLobby.Instance();
                if (agent == null)
                {
                    return false;
                }

                if (HasLoadedWorld(agent, target.WorldID))
                {
                    return true;
                }

                var characters = agent->LobbyData.LobbyUIClient.CurrentDataCenterCharacters;
                for (var index = 0; index < characters.Count; index++)
                {
                    var entry = characters[index];
                    if (entry.HomeWorldId == target.WorldID &&
                        entry.NameString.Equals(target.CharacterName, StringComparison.Ordinal) &&
                        entry.LoginFlags == CharaSelectCharacterEntryLoginFlags.DCTraveling &&
                        HasLoadedWorld(agent, entry.CurrentWorldId))
                    {
                        return true;
                    }
                }

                if (AddonHelper.TryGetByName("_CharaSelectListMenu", out var characterSelect) &&
                    characterSelect->IsAddonAndNodesReady())
                {
                    AgentLobbyEvent.CloseCharacterSelect();
                    return false;
                }

                if (AddonHelper.TryGetByName("TitleDCWorldMap", out var dataCenterSelect) &&
                    dataCenterSelect->IsAddonAndNodesReady())
                {
                    return true;
                }

                if (!AddonHelper.TryGetByName("_TitleMenu", out var titleMenu) ||
                    !titleMenu->IsAddonAndNodesReady())
                {
                    return false;
                }

                var button = titleMenu->GetComponentButtonById(5);
                if (button == null || !button->IsEnabled || button->OwnerNode == null ||
                    !button->OwnerNode->IsVisible() ||
                    button->OwnerNode->AtkResNode.AtkEventManager.Event == null)
                {
                    return false;
                }

                button->Click();
                return true;
            },
            "Open data center selection",
            timeoutMS: CHARACTER_SELECT_TIMEOUT_MS);
        EnqueueLoginStep(request,
            () =>
            {
                if (target is null || IsLobbyTravelReady() || GameState.IsCN)
                    return true;

                var agent = AgentLobby.Instance();
                if (agent != null && HasLoadedWorld(agent, target.WorldID))
                    return true;

                if (!AddonHelper.TryGetByName("TitleDCWorldMap", out var dataCenterSelect) ||
                    !dataCenterSelect->IsAddonAndNodesReady())
                    return false;

                dataCenterSelect->Callback(17, (int)dataCenterID);
                return true;
            },
            "Select target data center",
            timeoutMS: CHARACTER_SELECT_TIMEOUT_MS);
        EnqueueLoginStep(request,
            () =>
            {
                if (IsLobbyTravelReady())
                {
                    return true;
                }

                if (GameState.IsLoggedIn)
                {
                    tasks.Abort();
                    return true;
                }

                var agent = AgentLobby.Instance();
                if (agent == null ||
                    (AddonHelper.TryGetByName("TitleDCWorldMap", out var dataCenterSelect) &&
                     dataCenterSelect->IsAddonAndNodesReady()) ||
                    (AddonHelper.TryGetByName("TitleConnect", out var connecting) &&
                     connecting->IsAddonAndNodesReady()))
                    return false;

                if (AddonHelper.TryGetByName("_CharaSelectListMenu", out var characterSelect) &&
                    characterSelect->IsAddonAndNodesReady())
                    return true;

                if (!AddonHelper.TryGetByName("_TitleMenu", out var titleMenu) ||
                    !titleMenu->IsAddonAndNodesReady())
                    return false;

                AgentLobbyEvent.OpenCharacterSelect();
                return true;
            },
            "Open character selection");
        EnqueueLoginStep(request,
            () =>
            {
                if (IsLobbyTravelReady())
                {
                    return true;
                }

                if (!AddonHelper.TryGetByName("_CharaSelectListMenu", out var addon) ||
                    !addon->IsAddonAndNodesReady())
                    return false;

                var agent = AgentLobby.Instance();
                if (agent == null ||
                    (AddonHelper.TryGetByName("TitleConnect", out var connecting) &&
                     connecting->IsAddonAndNodesReady()))
                    return false;

                var worlds = agent->LobbyData.LobbyUIClient.CurrentDataCenterWorlds;
                return worlds.Count > 0 && (target is null || HasLoadedWorld(agent, target.WorldID));
            },
            "Wait for character selection",
            timeoutMS: CHARACTER_SELECT_TIMEOUT_MS);
        EnqueueLoginStep(request,
            () =>
            {
                if (IsLobbyTravelReady())
                {
                    return true;
                }

                var agent = AgentLobby.Instance();
                if (agent == null)
                {
                    return false;
                }

                var client = agent->LobbyData.LobbyUIClient;
                if (client.CurrentDataCenterWorlds.Count == 0)
                    return false;

                var loginTarget = target ?? config.Targets.FirstOrDefault(candidate =>
                    candidate.Enabled && client.CurrentDataCenterCharacters.Any(entry =>
                        entry.HomeWorldId == candidate.WorldID &&
                        entry.NameString.Equals(candidate.CharacterName, StringComparison.Ordinal) &&
                        HasLoadedWorld(agent, entry.CurrentWorldId)));
                if (loginTarget is null)
                {
                    SuspendUntilNextLogin();
                    return true;
                }

                for (var index = 0; index < client.CurrentDataCenterCharacters.Count; index++)
                {
                    var entry = client.CurrentDataCenterCharacters[index];
                    if (entry.HomeWorldId != loginTarget.WorldID ||
                        !entry.NameString.Equals(loginTarget.CharacterName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (request is not null)
                    {
                        if (entry.ContentId == 0 ||
                            (request.ExpectedContentID != 0 && request.ExpectedContentID != entry.ContentId))
                        {
                            CompleteCharacterSwitch(request, OperationState.Failed, "TargetMismatch");
                            return true;
                        }

                        request.ExpectedContentID = entry.ContentId;
                    }

                    var worldID = entry.LoginFlags == CharaSelectCharacterEntryLoginFlags.DCTraveling
                        ? entry.CurrentWorldId
                        : entry.HomeWorldId;
                    EnqueueLoginStep(request,
                        () =>
                        {
                            if (IsLobbyTravelReady())
                            {
                                return true;
                            }

                            return SelectWorldByID(worldID);
                        },
                        "Select target world");
                    EnqueueLoginStep(request,
                        () =>
                        {
                            if (IsLobbyTravelReady())
                            {
                                return true;
                            }

                            var currentAgent = AgentLobby.Instance();
                            return currentAgent != null && currentAgent->WorldId == worldID;
                        },
                        "Wait for target world",
                        timeoutMS: CHARACTER_SELECT_TIMEOUT_MS);
                    EnqueueLoginStep(request,
                        () =>
                        {
                            if (IsLobbyTravelReady())
                            {
                                return true;
                            }

                            return AgentLobbyEvent.SelectCharacter(character => character.ContentId == entry.ContentId);
                        },
                        "Select target character",
                        timeoutMS: CHARACTER_SELECT_TIMEOUT_MS);
                    EnqueueLoginStep(request,
                        () =>
                        {
                            if (!GameState.IsLoggedIn)
                                return false;

                            manualTarget = null;
                            return true;
                        },
                        "Wait for login",
                        timeoutMS: 180_000);
                    return true;
                }

                return false;
            },
            "Select target character",
            timeoutMS: CHARACTER_SELECT_TIMEOUT_MS);
    }

    private static bool SelectWorldByID(uint worldID)
    {
        var agent = AgentLobby.Instance();
        if (agent == null)
            return false;
        if (agent->WorldId == worldID)
            return true;

        var worlds = agent->LobbyData.LobbyUIClient.CurrentDataCenterWorlds;
        for (var index = 0; index < worlds.Count; index++)
        {
            if (worlds[index].Id != worldID)
                continue;

            AgentLobbyEvent.SelectWorldByIndex((uint)index);
            return true;
        }

        return false;
    }

    private static bool HasLoadedWorld
    (
        AgentLobby* agent,
        uint        worldID
    )
    {
        var worlds = agent->LobbyData.LobbyUIClient.CurrentDataCenterWorlds;
        for (var index = 0; index < worlds.Count; index++)
        {
            if (worlds[index].Id == worldID)
                return true;
        }
        return false;
    }

    private bool IsLobbyTravelReady()
    {
        if (suspendedUntilLogin)
            return true;

        if (!Addons.LobbyDKT->IsAddonAndNodesReady())
            return false;

        SuspendUntilNextLogin();
        return true;
    }

    internal bool IsCurrentCharacterEnabled()
    {
        var localPlayer = DalamudServices.ObjectTable.LocalPlayer;
        if (localPlayer is null)
            return false;

        var homeWorldID = DalamudServices.PlayerState.HomeWorld.RowId;
        var name = localPlayer.Name;
        for (var index = 0; index < config.Targets.Count; index++)
        {
            var candidate = config.Targets[index];
            if (candidate.Enabled &&
                candidate.WorldID == homeWorldID &&
                candidate.CharacterName.Equals(name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal bool TryEnsureCurrentCharacterEnabled()
    {
        var localPlayer = DalamudServices.ObjectTable.LocalPlayer;
        if (localPlayer is null)
            return false;

        var homeWorldID = DalamudServices.PlayerState.HomeWorld.RowId;
        var name = localPlayer.Name;
        for (var index = 0; index < config.Targets.Count; index++)
        {
            var candidate = config.Targets[index];
            if (candidate.WorldID == homeWorldID &&
                candidate.CharacterName.Equals(name, StringComparison.Ordinal))
            {
                if (!candidate.Enabled)
                {
                    candidate.Enabled = true;
                    saveConfig();
                }
                return true;
            }
        }

        return TryAddTarget();
    }

    private bool TryAddTarget()
    {
        var localPlayer = DalamudServices.ObjectTable.LocalPlayer;
        if (localPlayer is null)
        {
            return false;
        }

        var target = new AutoLoginTarget(
            DalamudServices.PlayerState.HomeWorld.RowId,
            localPlayer.Name)
        {
            AccountID = LocalPlayerState.AccountID
        };
        GetCurrentAccountTargets();
        if (config.Targets.Any(candidate => candidate.WorldID == target.WorldID &&
            candidate.CharacterName.Equals(target.CharacterName, StringComparison.Ordinal)))
        {
            return false;
        }

        config.Targets.Add(target);
        saveConfig();
        return true;
    }

    private static bool TryParseTarget
    (
        string              text,
        out AutoLoginTarget target
    )
    {
        target = null!;
        var separator = text.LastIndexOf('@');
        if (separator <= 0 || separator == text.Length - 1)
        {
            return false;
        }

        var characterName = text[..separator].Trim();
        var worldName = text[(separator + 1)..].Trim();
        if (string.IsNullOrWhiteSpace(characterName) ||
            !Worlds.TryFindPlayableWorldByName(worldName, out var world))
        {
            return false;
        }

        target = new(world.RowId, characterName);
        return true;
    }


    #region 常量

    private const int CHARACTER_SELECT_TIMEOUT_MS = 30_000;

    private const int LOBBY_TRAVEL_SETTLE_DELAY_MS = 2_500;

    private const int LOGIN_RETRY_DELAY_MS = 5_000;

    #endregion

    public sealed class Settings
    {
        public List<AutoLoginTarget> Targets { get; set; } = [];
    }
}
