using OmniToolbox.UI.Widgets;
using System.Threading.Tasks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Dalamud.Abstractions;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Info.Lumina;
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
    System.Action      saveConfig
) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Daily,
        Commands =
        [
            new ModuleCommand(
                "Feature.AutoLogin.CommandDescription",
                OmniCommandCatalog.Format("relogin", "角色名@世界名"))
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
            ["Feature.AutoLogin.DataCenterUnavailable"] = "Feature.AutoLogin.DataCenterUnavailable",
            ["Feature.AutoLogin.Delete"] = "Feature.AutoLogin.Delete"
        });

    private TaskHelper                                 tasks                           = null!;
    private readonly IPCSubscriber<string, Task<bool>> selectDataCenterAndLogin        = new(
        "DCTravelerX.SelectDCAndLogin",
        static () => Task.FromException<bool>(
            new InvalidOperationException("DCTravelerX.SelectDCAndLogin IPC is unavailable.")));
    private AddonEventRegistry?                        addonEvents;
    private AutoLoginTarget?                           manualTarget;
    private bool                                       suspendedUntilLogin;
    private bool                                       crossDataCenterTravelInProgress;
    private long                                       nextLoginAttemptAt;

    protected override void OnStart(FeatureLifetime activation)
    {
        tasks = new()
        {
            RetryIntervalMS = 100,
            TimeoutMS = 180_000
        };
        activation.Add(tasks);
        activation.OnStopping(() => addonEvents?.Dispose());
        activation.OnStopping(() => DService.Instance().ClientState.Login -= OnLogin);
        activation.OnStopping(() => DService.Instance().ClientState.Logout -= OnLogout);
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
        nextLoginAttemptAt  = 0;

        Activation.OnStopping(() => tasks.TaskTimeout -= OnTaskFailed);
        tasks.TaskTimeout += OnTaskFailed;
        Activation.OnStopping(() => tasks.TaskGetException -= OnTaskFailed);
        tasks.TaskGetException += OnTaskFailed;
        DService.Instance().ClientState.Login += OnLogin;
        DService.Instance().ClientState.Logout += OnLogout;
        addonEvents = new(DalamudServices.AddonLifecycle);
        addonEvents.Register(AddonEvent.PostSetup, "LobbyDKT", OnLobbyTravel);
        addonEvents.Register(AddonEvent.PostSetup, "_TitleMenu", OnLoginLobby);
        addonEvents.Register(AddonEvent.PreDraw, "_TitleMenu", OnLoginLobby);
        addonEvents.Register(AddonEvent.PostSetup, "_CharaSelectListMenu", OnLoginLobby);
        addonEvents.Register(AddonEvent.PreDraw, "_CharaSelectListMenu", OnLoginLobby);
        addonEvents.Register(AddonEvent.PreDraw, "Dialogue", OnLoginDialogue);
        if (GameState.IsLoggedIn)
            GetCurrentAccountTargets();
        OnLoginDialogue(AddonEvent.PreDraw, null);
        OnLoginLobby(AddonEvent.PostSetup, null);
    }

    protected override void OnStop()
    {
        if (characterSwitch is { } request)
        {
            CompleteCharacterSwitch(request, OperationState.Cancelled, "ModuleStopped");
            PublishCharacterSwitchResult(request);
        }
        tasks                           = null!;
        addonEvents                     = null;
        manualTarget                    = null;
        crossDataCenterTravelInProgress = false;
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

    protected override void OnDestroy()
    {
        selectDataCenterAndLogin.Dispose();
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
        var scroll = config.Targets.Count > 5;
        var tableHeight = scroll
            ? (rowContentHeight + ImGui.GetStyle().CellPadding.Y * 2f) * 6f +
              ImGui.GetStyle().ChildBorderSize * 2f
            : 0f;
        var addTarget = false;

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
        tasks?.Abort();
        manualTarget = null;
    }

    public void BeginCrossDataCenterTravel()
    {
        crossDataCenterTravelInProgress = true;
        SuspendUntilNextLogin();
    }

    private void OnLogin()
    {
        if (characterSwitch is null)
        {
            tasks.Abort();
            manualTarget = null;
        }
        crossDataCenterTravelInProgress = false;
        suspendedUntilLogin             = false;
        nextLoginAttemptAt              = 0;
        GetCurrentAccountTargets();
    }

    private void OnLogout
    (
        int _,
        int unusedReason
    )
    {
        if (crossDataCenterTravelInProgress || characterSwitch is not null)
            return;

        tasks.Abort();
        suspendedUntilLogin = false;
        nextLoginAttemptAt  = 0;
    }

    public AutoLoginTarget[] GetCurrentAccountTargets()
    {
        var player = DService.Instance().ObjectTable.LocalPlayer;
        if (!GameState.IsLoggedIn || player is null)
            return [];

        var accountInfo = AccountInfo.Instance();
        if (accountInfo is null || accountInfo->AccountID == 0)
            return [];

        var accountID = accountInfo->AccountID;
        var characterName = player.Name.ToString();
        var homeWorldID = DService.Instance().PlayerState.HomeWorld.RowId;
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

        var current = DService.Instance().ObjectTable.LocalPlayer;
        if (current is not null &&
            current.Name.ToString().Equals(target.CharacterName, StringComparison.Ordinal) &&
            DService.Instance().PlayerState.CurrentWorld.RowId == target.WorldID)
        {
            return false;
        }

        if (GameState.IsCN &&
            LuminaWrapper.GetWorldDC(target.WorldID) != LuminaWrapper.GetWorldDC(GameState.CurrentWorld) &&
            !IsDataCenterLoginAvailable())
        {
            NotifyHelper.Instance().NotificationWarning("切换大区需要启用 DCTravelerX，当前登录接口未就绪，已取消切号。");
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
        if (Activation.IsStopping || suspendedUntilLogin || crossDataCenterTravelInProgress ||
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
        if (Activation.IsStopping || suspendedUntilLogin || crossDataCenterTravelInProgress ||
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
        var requiresDataCenterLogin = target is not null && GameState.IsCN;
        if (target is not null)
        {
            if (!Sheets.Worlds.TryGetValue(target.WorldID, out var targetWorld))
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
                if (target is null || IsLobbyTravelReady())
                    return true;

                var agent = AgentLobby.Instance();
                if (agent == null)
                {
                    return false;
                }

                var loadedDataCenterID = GetLoadedDataCenterID(agent);
                var characters = agent->LobbyData.LobbyUIClient.CurrentDataCenterCharacters;
                for (var index = 0; index < characters.Count; index++)
                {
                    var entry = characters[index];
                    if (entry.HomeWorldId == target.WorldID &&
                        entry.NameString.Equals(target.CharacterName, StringComparison.Ordinal) &&
                        entry.LoginFlags == CharaSelectCharacterEntryLoginFlags.DCTraveling &&
                        Sheets.Worlds.TryGetValue(entry.CurrentWorldId, out var currentWorld) &&
                        currentWorld.DataCenter.RowId == loadedDataCenterID)
                    {
                        dataCenterID = currentWorld.DataCenter.RowId;
                        break;
                    }
                }

                if (requiresDataCenterLogin && loadedDataCenterID != 0 && loadedDataCenterID == dataCenterID)
                {
                    requiresDataCenterLogin = false;
                    return true;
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

                if (GameState.IsCN)
                    return true;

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
        if (target is not null && GameState.IsCN)
        {
            tasks.EnqueueAsync(
                cancellationToken =>
                {
                    if (Activation.IsStopping)
                        return Task.FromResult(true);

                    var operation = request is null
                        ? RequestDataCenterLoginAsync(dataCenterID, requiresDataCenterLogin)
                        : RequestCharacterSwitchDataCenterAsync(dataCenterID, requiresDataCenterLogin, request, cancellationToken);
                    Activation.Track(operation);
                    return operation;
                },
                request is null ? "Select target data center via DCTravelerX" : $"{nameof(SwitchCharacterAsync)}: Select target data center via DCTravelerX",
                timeoutMS: CHARACTER_SELECT_TIMEOUT_MS,
                timeoutAction: request is null ? null : () => CompleteCharacterSwitch(request, OperationState.Failed, "TaskTimeout"),
                exceptionAction: request is null ? null : () => CompleteCharacterSwitch(request, OperationState.Failed, "TaskFailed"));
        }
        EnqueueLoginStep(request,
            () =>
            {
                if (target is null || IsLobbyTravelReady() || GameState.IsCN)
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

                if (requiresDataCenterLogin)
                {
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

                var loadedDataCenterID = GetLoadedDataCenterID(agent);
                return loadedDataCenterID != 0 &&
                       (target is null || loadedDataCenterID == dataCenterID);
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
                var currentDataCenterID = GetLoadedDataCenterID(agent);
                if (currentDataCenterID == 0)
                    return false;

                var loginTarget = target ?? config.Targets.FirstOrDefault(candidate =>
                    candidate.Enabled && client.CurrentDataCenterCharacters.Any(entry =>
                        entry.HomeWorldId == candidate.WorldID &&
                        entry.NameString.Equals(candidate.CharacterName, StringComparison.Ordinal) &&
                        LuminaWrapper.GetWorldDC(entry.CurrentWorldId) == currentDataCenterID));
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

                            return AgentLobbyEvent.SelectWorldByID(worldID);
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

    private static uint GetLoadedDataCenterID(AgentLobby* agent)
    {
        var worlds = agent->LobbyData.LobbyUIClient.CurrentDataCenterWorlds;
        return worlds.Count > 0 ? LuminaWrapper.GetWorldDC(worlds[0].Id) : 0;
    }

    private static bool IsDataCenterLoginAvailable() =>
        DalamudServices.PluginInterface.GetIpcSubscriber<string, Task<bool>>("DCTravelerX.SelectDCAndLogin").HasFunction;

    private bool IsLobbyTravelReady()
    {
        if (suspendedUntilLogin)
            return true;

        if (!Addons.LobbyDKT->IsAddonAndNodesReady())
            return false;

        SuspendUntilNextLogin();
        return true;
    }

    private bool TryAddTarget()
    {
        var localPlayer = DService.Instance().ObjectTable.LocalPlayer;
        if (localPlayer is null)
        {
            return false;
        }

        var target = new AutoLoginTarget(
            DService.Instance().PlayerState.HomeWorld.RowId,
            localPlayer.Name.ToString())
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
        var world = Sheets.Worlds.Values.FirstOrDefault(
            value => value.Name.ToString().Equals(worldName, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(characterName) || world.RowId == 0)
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
