using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Notifications;
using OmniToolbox.UI.Widgets;
using TreeTools.Threading;
using Blacklist = FFXIVClientStructs.Expansion.FFXIV.Client.UI.Info.InfoProxyBlacklist;
using NativeBlacklist = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyBlacklist;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoPlayerCommend : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Automation
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "Feature.AutoPlayerCommend.Title",
            ["Description"] = "Feature.AutoPlayerCommend.Description",
            ["ChatReminder"] = "Feature.AutoPlayerCommend.ChatReminder",
            ["BannerReminder"] = "Feature.AutoPlayerCommend.BannerReminder",
            ["IgnoreBlacklist"] = "Feature.AutoPlayerCommend.IgnoreBlacklist",
            ["IgnoreBlacklistHelp"] = "Feature.AutoPlayerCommend.IgnoreBlacklistHelp",
            ["ExcludeDeaths"] = "Feature.AutoPlayerCommend.ExcludeDeaths",
            ["DeathThreshold"] = "Feature.AutoPlayerCommend.DeathThreshold",
            ["DeathThresholdHint"] = "Feature.AutoPlayerCommend.DeathThresholdHint",
            ["ResetOnWipe"] = "Feature.AutoPlayerCommend.ResetOnWipe",
            ["DutyWorkMode"] = "Feature.AutoPlayerCommend.Duty.WorkMode",
            ["DutyBlacklist"] = "Feature.AutoPlayerCommend.Duty.Blacklist",
            ["DutyWhitelist"] = "Feature.AutoPlayerCommend.Duty.Whitelist",
            ["DutyWorkModeHelp"] = "Feature.AutoPlayerCommend.Duty.WorkMode.Help",
            ["MessagePrefix"] = "Feature.AutoPlayerCommend.MessagePrefix",
            ["MessageSuffix"] = "Feature.AutoPlayerCommend.MessageSuffix",
            ["Preview"] = "Feature.AutoPlayerCommend.Preview",
            ["PreviewUnavailable"] = "Feature.AutoPlayerCommend.PreviewUnavailable"
        });

    private Settings config;
    private readonly TerritorySelector excludedTerritories = new(nameof(AutoPlayerCommend));
    private readonly Dictionary<ulong, DeathRecord> deaths = [];
    private TaskHelper? tasks;
    private ulong ownerContentID;
    private uint territoryID;
    private uint dutyID;
    private bool completionHandled;
    private uint? previousDisplayType;
    private Candidate[] candidates = [];

    public AutoPlayerCommend(Settings config)
    {
        this.config = config;
        config.ExcludedTerritoryIDs ??= [];
        config.WhitelistedTerritoryIDs ??= [];
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        ClearSession();
        tasks = new() { RetryIntervalMS = 100, TimeoutMS = 10_000 };
        activation.Add(tasks);
        tasks.LeaveBusyState += RestoreDisplayType;

        var services = DService.Instance();
        activation.OnStopping(ClearSession);
        activation.OnStopping(() => services.DutyState.DutyCompleted -= OnDutyCompleted);
        activation.OnStopping(() => services.DutyState.DutyWiped -= OnDutyWiped);
        activation.OnStopping(() => services.ClientState.TerritoryChanged -= OnTerritoryChanged);
        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));
        services.DutyState.DutyCompleted += OnDutyCompleted;
        services.DutyState.DutyWiped += OnDutyWiped;
        services.ClientState.TerritoryChanged += OnTerritoryChanged;
        if (!FrameworkManager.Instance().Reg(OnUpdate, 100))
            throw new InvalidOperationException("Player commendation update registration failed.");

        RefreshSession();
        TrackDeaths();
        if (AddonHelper.GetByName("VoteMvp")->IsAddonAndNodesReady() ||
            AddonHelper.GetByName("_NotificationIcMvp")->IsAddonAndNodesReady())
            QueueCommendation();
    }

    protected override void OnStop()
    {
        ClearSession();
        tasks = null;
    }

    protected override bool OnInterruptAutomation()
    {
        if (tasks is not { IsBusy: true })
            return false;

        tasks.Abort();
        RestoreDisplayType();
        return true;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = false;
        if (config.DeathThreshold is < 1 or > 8)
        {
            config.DeathThreshold = Math.Clamp(config.DeathThreshold, 1, 8);
            changed = true;
        }

        var chatReminderLabel = OmniLoc.Get(this, "ChatReminder");
        var bannerReminderLabel = OmniLoc.Get(this, "BannerReminder");
        var excludeDeathsLabel = OmniLoc.Get(this, "ExcludeDeaths");
        var thresholdLabel = OmniLoc.Get(this, "DeathThreshold");
        var ignoreBlacklistLabel = OmniLoc.Get(this, "IgnoreBlacklist");
        var resetOnWipeLabel = OmniLoc.Get(this, "ResetOnWipe");
        var dutyWorkModeLabel = OmniLoc.Get(this, "DutyWorkMode");
        var dutyBlacklistLabel = OmniLoc.Get(this, "DutyBlacklist");
        var dutyWhitelistLabel = OmniLoc.Get(this, "DutyWhitelist");
        var reminderSpacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var sliderWidth = 100f * ImGuiHelpers.GlobalScale;
        var thresholdGroupSize = OmniControls.MeasureGroup(
        [
            OmniTextMeasurements.Measure(thresholdLabel),
            new(sliderWidth, ImGui.GetFrameHeight()),
            OmniControls.HelpIconSize()
        ], reminderSpacing);
        using (var table = OmniControls.SettingsTable(
            "##autoPlayerCommendSettings",
            [
                OmniControls.MeasureCheckbox(chatReminderLabel),
                OmniControls.MeasureCheckbox(bannerReminderLabel),
                OmniControls.MeasureCheckbox(excludeDeathsLabel),
                thresholdGroupSize,
                OmniControls.MeasureGroup(
                    [OmniControls.MeasureCheckbox(ignoreBlacklistLabel), OmniControls.HelpIconSize()], reminderSpacing),
                OmniControls.MeasureCheckbox(resetOnWipeLabel)
            ],
            ["##chatReminder", "##bannerReminder", "##excludeDeaths", "##deathThreshold"],
            columnsPerRow: 4,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            if (!table)
                return changed;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            changed |= OmniControls.Checkbox(chatReminderLabel, ref config.NotifyChat);
            ImGui.TableNextColumn();
            changed |= OmniControls.Checkbox(bannerReminderLabel, ref config.NotifyBanner);
            ImGui.TableNextColumn();
            changed |= OmniControls.Checkbox(excludeDeathsLabel, ref config.ExcludeDeaths);
            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.ExcludeDeaths))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(thresholdLabel);
                OmniControls.SameLineOrWrap(
                    sliderWidth + OmniControls.HelpIconSize().X + reminderSpacing, reminderSpacing);
                if (OmniControls.SliderInt(
                        "##autoPlayerCommendDeathThreshold",
                        ref config.DeathThreshold,
                        1,
                        8,
                        "%d",
                        MathF.Min(sliderWidth, MathF.Max(1f, ImGui.GetContentRegionAvail().X))))
                {
                    config.DeathThreshold = Math.Clamp(config.DeathThreshold, 1, 8);
                }
                changed |= ImGui.IsItemDeactivatedAfterEdit();

                OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X, reminderSpacing);
                OmniControls.HelpIcon(OmniLoc.Get(this, "DeathThresholdHint"), referenceText: thresholdLabel);
            }

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            changed |= OmniControls.Checkbox(ignoreBlacklistLabel, ref config.IgnoreBlacklist);
            OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X, reminderSpacing);
            OmniControls.HelpIcon(OmniLoc.Get(this, "IgnoreBlacklistHelp"), referenceText: ignoreBlacklistLabel);
            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.ExcludeDeaths))
                changed |= OmniControls.Checkbox(resetOnWipeLabel, ref config.ResetOnWipe);
        }

        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(dutyWorkModeLabel);
        ImGui.SameLine();
        if (OmniControls.RadioButton(
                $"{dutyBlacklistLabel}##autoPlayerCommendDutyBlacklist",
                !config.UseDutyWhitelist))
        {
            config.UseDutyWhitelist = false;
            changed = true;
        }

        ImGui.SameLine();
        if (OmniControls.RadioButton(
                $"{dutyWhitelistLabel}##autoPlayerCommendDutyWhitelist",
                config.UseDutyWhitelist))
        {
            config.UseDutyWhitelist = true;
            changed = true;
        }

        OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
        OmniControls.HelpIcon(
            OmniLoc.Get(this, "DutyWorkModeHelp"),
            referenceText: config.UseDutyWhitelist ? dutyWhitelistLabel : dutyBlacklistLabel);
        OmniControls.SameLineOrWrap(OmniControls.CompactButtonSize(OmniLoc.Get(this, "Preview")).X);
        if (OmniControls.SmallButton(OmniLoc.Get(this, "Preview"), false))
            PreviewRecommendationNotifications();

        ImGui.Spacing();
        changed |= excludedTerritories.Draw(
            config.UseDutyWhitelist ? config.WhitelistedTerritoryIDs : config.ExcludedTerritoryIDs,
            string.Empty);
        return changed;
    }

    public override bool ResetSettings()
    {
        if (config.NotifyChat && config.NotifyBanner && config.IgnoreBlacklist && config.ExcludeDeaths &&
            config.DeathThreshold == 3 && config.ResetOnWipe && !config.UseDutyWhitelist &&
            config.ExcludedTerritoryIDs.Count == 0 && config.WhitelistedTerritoryIDs.Count == 0)
            return false;

        config.NotifyChat = true;
        config.NotifyBanner = true;
        config.IgnoreBlacklist = true;
        config.ExcludeDeaths = true;
        config.DeathThreshold = 3;
        config.ResetOnWipe = true;
        config.UseDutyWhitelist = false;
        config.ExcludedTerritoryIDs.Clear();
        config.WhitelistedTerritoryIDs.Clear();
        return true;
    }

    private void OnUpdate(IFramework framework)
    {
        if (Activation.IsStopping)
            return;

        RefreshSession();
        if (ownerContentID != 0 && !completionHandled)
            TrackDeaths();
    }

    private void OnTerritoryChanged(uint _) => ClearSession();

    private void OnDutyWiped(IDutyStateEventArgs _)
    {
        if (!config.ResetOnWipe || !RefreshSession())
            return;

        deaths.Clear();
        TrackDeaths();
    }

    private void OnDutyCompleted(IDutyStateEventArgs _)
    {
        if (!RefreshSession())
            return;

        TrackDeaths();
        QueueCommendation();
    }

    private bool RefreshSession()
    {
        var services = DService.Instance();
        var currentOwner = services.PlayerState.ContentId;
        var currentTerritory = (uint)services.ClientState.TerritoryType;
        var currentDuty = GameState.ContentFinderCondition;
        if (!services.ClientState.IsLoggedIn || currentOwner == 0 || currentDuty == 0 ||
            !services.Condition.IsBoundByDuty || services.ClientState.IsPvP)
        {
            if (ownerContentID != 0)
                ClearSession();
            return false;
        }

        if (ownerContentID != currentOwner || territoryID != currentTerritory || dutyID != currentDuty)
        {
            ClearSession();
            ownerContentID = currentOwner;
            territoryID = currentTerritory;
            dutyID = currentDuty;
        }
        return true;
    }

    private void TrackDeaths()
    {
        foreach (var member in DService.Instance().PartyList)
        {
            if (member.ContentId == 0 || member.ContentId == ownerContentID || member.GameObject is not { } player)
                continue;

            var isDead = player.IsDead;
            if (deaths.TryGetValue(member.ContentId, out var previous))
            {
                var count = previous.Count;
                if (isDead && !previous.IsDead && count < int.MaxValue)
                    count++;
                deaths[member.ContentId] = new(isDead, count);
            }
            else
                deaths[member.ContentId] = new(isDead, 0);
        }
    }

    private void QueueCommendation()
    {
        if (completionHandled || tasks is not { IsBusy: false } helper || ownerContentID == 0 ||
            !IsDutyAllowed(territoryID))
            return;

        completionHandled = true;
        candidates = RankCandidates();
        if (candidates.Length == 0)
            return;

        helper.Enqueue(() =>
        {
            if (!IsCurrentSession())
                return;
            var uiConfig = DService.Instance().GameConfig.UiConfig;
            var displayType = uiConfig.GetUInt("MipDispType");
            if (displayType == 0)
                return;
            previousDisplayType = displayType;
            uiConfig.Set("MipDispType", 0u);
        }, name: "Prepare player commendation");
        helper.Enqueue(OpenCommendWindow, name: "Open player commendation");
        helper.Enqueue(SubmitCommendation, name: "Submit player commendation");
        helper.Enqueue(RestoreDisplayType, name: "Restore commendation display");
    }

    private void PreviewRecommendationNotifications()
    {
        var services = DService.Instance();
        if (!services.ClientState.IsLoggedIn || !services.PlayerState.IsLoaded)
        {
            NotifyHelper.Toast(OmniLoc.Get(this, "PreviewUnavailable"));
            return;
        }

        var playerName = LocalPlayerState.Name;
        if (string.IsNullOrWhiteSpace(playerName))
        {
            NotifyHelper.Toast(OmniLoc.Get(this, "PreviewUnavailable"));
            return;
        }

        var message = BuildRecommendationMessage(
            LocalPlayerState.ClassJob, services.PlayerState.HomeWorld.RowId, playerName);
        OmniNotifier.Chat(message.ToDalamudString());
        NotifyHelper.Toast(message);
    }

    private ReadOnlySeString BuildRecommendationMessage(uint classJob, uint homeWorld, string playerName)
    {
        var playerDisplay = ReadOnlySeString.CreatePlayer(playerName, homeWorld);
        if (LuminaGetter.TryGetRow<ClassJob>(classJob, out var job))
        {
            using var jobDisplay = new RentedSeStringBuilder();
            jobDisplay.AppendIcon((uint)job.ToBitmapFontIcon()).Append(playerDisplay);
            playerDisplay = jobDisplay.ToReadOnlySeString();
        }

        var playerLink = ReadOnlySeString.CreatePlayerLink(playerName, homeWorld, playerDisplay);
        using var message = new RentedSeStringBuilder();
        message.Append(OmniLoc.Get(this, "MessagePrefix"))
               .Append(playerLink)
               .Append(OmniLoc.Get(this, "MessageSuffix"));
        return message.ToReadOnlySeString();
    }

    private Candidate[] RankCandidates()
    {
        var party = new List<Candidate>();
        var jobs = new Dictionary<uint, int>();
        var checkBetterBlacklist = config.IgnoreBlacklist && IsBetterBlacklistEnabled();
        var nativeBlacklist = checkBetterBlacklist ? NativeBlacklist.Instance() : null;
        foreach (var member in DService.Instance().PartyList)
        {
            if (member.ContentId == 0 || member.ContentId == ownerContentID ||
                !LuminaGetter.TryGetRow<ClassJob>(member.ClassJob.RowId, out var job))
                continue;

            var name = member.Name.ToString();
            if (string.IsNullOrWhiteSpace(name))
                continue;
            party.Add(new(member.ContentId, name, job.RowId, member.World.RowId,
                job.ClassJobCategory.RowId, job.Role));
            jobs[job.RowId] = jobs.GetValueOrDefault(job.RowId) + 1;
        }

        var selfJob = LocalPlayerState.ClassJob;
        var selfData = LocalPlayerState.ClassJobData;
        var blacklist = Blacklist.Instance();
        return party
            .Where(candidate =>
            {
                if (nativeBlacklist == null)
                    return true;
                var result = new NativeBlacklist.BlockResult();
                nativeBlacklist->GetBlockResult(&result, 0, candidate.ContentID);
                return result.Type == NativeBlacklist.BlockResultType.NotBlocked;
            })
            .Where(candidate => (!config.IgnoreBlacklist ||
                                 blacklist != null && !blacklist->IsContentBlocked(candidate.ContentID)) &&
                                (!config.ExcludeDeaths || !deaths.TryGetValue(candidate.ContentID, out var record) ||
                                 record.Count < Math.Clamp(config.DeathThreshold, 1, 8)) &&
                                party.Count(other => other.Name == candidate.Name) == 1)
            .OrderByDescending(candidate => GetPrimaryPriority(candidate, selfJob, selfData))
            .ThenByDescending(candidate => selfData.Role is 2 or 3 && candidate.Role is 2 or 3 &&
                                           candidate.ClassJob != selfJob && jobs[candidate.ClassJob] >= 2 ? 0 : 1)
            .ThenByDescending(candidate => selfData.Role switch
            {
                1 or 4 => candidate.Role is 1 or 4 ? 1 : 0,
                2 => candidate.Role switch { 2 => 3, 3 => 2, 4 => 1, _ => 0 },
                3 => candidate.Role switch { 3 => 3, 2 => 2, 4 => 1, _ => 0 },
                _ => 0
            })
            .ToArray();
    }

    private static bool IsBetterBlacklistEnabled()
    {
        try
        {
            var ipc = DService.Instance().PI.GetIpcSubscriber<string, bool?>("DailyRoutines.IsModuleEnabled");
            return ipc.HasFunction && ipc.InvokeFunc("BetterBlacklist") == true;
        }
        catch
        {
            return false;
        }
    }

    private static int GetPrimaryPriority(Candidate candidate, uint selfJob, ClassJob selfData)
    {
        if (candidate.ClassJob == selfJob)
            return 2;
        if (selfData.Role is 2 or 3 && candidate.Role is 2 or 3)
            return selfData.Role == candidate.Role && selfData.ClassJobCategory.RowId == candidate.Category ? 1 : 0;
        return selfData.Role == candidate.Role ? 1 : 0;
    }

    private bool OpenCommendWindow()
    {
        if (!IsCurrentSession())
            return true;
        if (AddonHelper.GetByName("VoteMvp")->IsAddonAndNodesReady())
            return true;

        var notification = AddonHelper.GetByName("_Notification");
        var commendation = AddonHelper.GetByName("_NotificationIcMvp");
        if (!notification->IsAddonAndNodesReady() || !commendation->IsAddonAndNodesReady())
            return false;

        notification->Callback(0, 11);
        return true;
    }

    private bool SubmitCommendation()
    {
        if (!IsCurrentSession())
            return true;

        var addon = AddonHelper.GetByName("VoteMvp");
        var agents = AgentModule.Instance();
        var agent = agents == null ? null : agents->GetAgentByInternalId(AgentId.ContentsMvp);
        if (!addon->IsAddonAndNodesReady() || agent == null || !agent->IsAgentActive())
            return false;
        if (addon->AtkValues == null || addon->AtkValuesCount < 2 ||
            !TryReadUInt(addon->AtkValues[1], out var count) || count > 7)
            return true;
        if (count == 0)
            return false;
        if (addon->AtkValuesCount < 16 + count)
            return true;

        foreach (var candidate in candidates)
        {
            if (!DService.Instance().PartyList.Any(member => member.ContentId == candidate.ContentID))
                continue;

            var matchedIndex = -1;
            var matches = 0;
            for (var index = 0; index < (int)count; index++)
            {
                var nameValue = addon->AtkValues[9 + index];
                if (nameValue.Type is not (AtkValueType.String or AtkValueType.ManagedString) ||
                    !nameValue.String.HasValue || nameValue.String.ToString() != candidate.Name)
                    continue;

                matches++;
                if (TryReadUInt(addon->AtkValues[16 + index], out var enabled) && enabled == 1 &&
                    TryReadUInt(addon->AtkValues[2 + index], out var icon) && icon == 62100 + candidate.ClassJob)
                    matchedIndex = index;
            }
            if (matches != 1 || matchedIndex < 0)
                continue;

            AgentId.ContentsMvp.SendEvent(0, 0, matchedIndex);
            var message = BuildRecommendationMessage(candidate.ClassJob, candidate.HomeWorld, candidate.Name);
            if (config.NotifyChat)
                OmniNotifier.Chat(message.ToDalamudString());
            if (config.NotifyBanner)
                NotifyHelper.Toast(message);
            return true;
        }
        return true;
    }

    private bool IsCurrentSession()
    {
        var services = DService.Instance();
        return !Activation.IsStopping && services.ClientState.IsLoggedIn && !services.ClientState.IsPvP &&
               ownerContentID != 0 && services.PlayerState.ContentId == ownerContentID &&
               services.ClientState.TerritoryType == territoryID && GameState.ContentFinderCondition == dutyID &&
               services.Condition.IsBoundByDuty && IsDutyAllowed(territoryID);
    }

    private bool IsDutyAllowed(uint currentTerritoryID) => config.UseDutyWhitelist
        ? config.WhitelistedTerritoryIDs.Contains(currentTerritoryID)
        : !config.ExcludedTerritoryIDs.Contains(currentTerritoryID);

    private void RestoreDisplayType()
    {
        if (previousDisplayType is not { } original)
            return;

        previousDisplayType = null;
        var services = DService.Instance();
        var currentOwner = services.PlayerState.ContentId;
        if ((currentOwner == 0 || currentOwner == ownerContentID) &&
            services.GameConfig.UiConfig.GetUInt("MipDispType") == 0)
            services.GameConfig.UiConfig.Set("MipDispType", original);
    }

    private void ClearSession()
    {
        tasks?.Abort();
        RestoreDisplayType();
        ownerContentID = 0;
        territoryID = 0;
        dutyID = 0;
        completionHandled = false;
        candidates = [];
        deaths.Clear();
    }

    private static bool TryReadUInt(AtkValue value, out uint result)
    {
        result = 0;
        if (value.Type == AtkValueType.UInt)
        {
            result = value.UInt;
            return true;
        }
        if (value.Type != AtkValueType.Int || value.Int < 0)
            return false;

        result = (uint)value.Int;
        return true;
    }

    private readonly record struct DeathRecord(bool IsDead, int Count);

    private sealed record Candidate
        (ulong ContentID, string Name, uint ClassJob, uint HomeWorld, uint Category, byte Role);

    public sealed class Settings
    {
        public bool NotifyChat = true;
        public bool NotifyBanner = true;
        public bool IgnoreBlacklist = true;
        public bool ExcludeDeaths = true;
        public int DeathThreshold = 3;
        public bool ResetOnWipe = true;
        public bool UseDutyWhitelist;
        public HashSet<uint> ExcludedTerritoryIDs = [];
        public HashSet<uint> WhitelistedTerritoryIDs = [];
    }
}
