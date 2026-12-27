using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using OmenTools.Extensions;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed partial class AutoCancelPartyBuff(AutoCancelPartyBuff.Settings config) : OmniModuleBase
{
    internal const int FIRST_PROFILE_ID = 1;
    private const long REMOVAL_COOLDOWN_MS = 500;
    private const uint UNKNOWN_SOURCE_OBJECT_ID = 0xE000_0000;

    private readonly Settings config = Prepare(config);
    private readonly Dictionary<(uint StatusID, uint SourceID), long> removalCooldowns = [];
    private readonly HashSet<(uint StatusID, uint SourceID)> visibleMatchingKeys = [];
    private readonly List<(uint StatusID, uint SourceID)> staleCooldownKeys = [];

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoCancelPartyBuffTitle",
            ["Description"] = "AutoCancelPartyBuffDescription",
            ["Feature.AutoCancelPartyBuff.Row.Profile"] = "Feature.AutoCancelPartyBuff.Row.Profile",
            ["Feature.AutoCancelPartyBuff.Row.Options"] = "Feature.AutoCancelPartyBuff.Row.Options",
            ["Feature.AutoCancelPartyBuff.Profile.NameFormat"] = "Feature.AutoCancelPartyBuff.Profile.NameFormat",
            ["Feature.AutoCancelPartyBuff.Profile.DefaultName"] = "Feature.AutoCancelPartyBuff.Profile.DefaultName",
            ["Feature.AutoCancelPartyBuff.Profile.DefaultLockedHint"] = "Feature.AutoCancelPartyBuff.Profile.DefaultLockedHint",
            ["Feature.AutoCancelPartyBuff.Profile.RenameTitle"] = "Feature.AutoCancelPartyBuff.Profile.RenameTitle",
            ["Feature.AutoCancelPartyBuff.Profile.Name"] = "Feature.AutoCancelPartyBuff.Profile.Name",
            ["Feature.AutoCancelPartyBuff.Zone.Profile"] = "Feature.AutoCancelPartyBuff.Zone.Profile",
            ["Feature.AutoCancelPartyBuff.OnlyOtherPlayers"] = "Feature.AutoCancelPartyBuff.OnlyOtherPlayers",
            ["Feature.AutoCancelPartyBuff.OnlyOtherPlayers.Help"] = "Feature.AutoCancelPartyBuff.OnlyOtherPlayers.Help",
            ["Feature.AutoCancelPartyBuff.OnlyInCombat"] = "Feature.AutoCancelPartyBuff.OnlyInCombat",
            ["Feature.AutoCancelPartyBuff.OnlyInCombat.Help"] = "Feature.AutoCancelPartyBuff.OnlyInCombat.Help",
            ["Feature.AutoCancelPartyBuff.BuffsTitle"] = "Feature.AutoCancelPartyBuff.BuffsTitle",
            ["Feature.AutoCancelPartyBuff.Column.Job"] = "Feature.AutoCancelPartyBuff.Column.Job",
            ["Feature.AutoCancelPartyBuff.Column.Status"] = "Feature.AutoCancelPartyBuff.Column.Status",
            ["Feature.AutoCancelPartyBuff.Column.Id"] = "Feature.AutoCancelPartyBuff.Column.Id",
            ["Feature.AutoCancelPartyBuff.Column.Action"] = "Feature.AutoCancelPartyBuff.Column.Action",
            ["Feature.AutoCancelPartyBuff.CustomStatusId"] = "Feature.AutoCancelPartyBuff.CustomStatusId",
            ["Feature.AutoCancelPartyBuff.AddCustom"] = "Feature.AutoCancelPartyBuff.AddCustom",
            ["Feature.AutoCancelPartyBuff.InvalidStatusId"] = "Feature.AutoCancelPartyBuff.InvalidStatusId",
            ["Feature.AutoCancelPartyBuff.CustomTag"] = "Feature.AutoCancelPartyBuff.CustomTag"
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
        ClearRuntimeState();

        if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, 100))
            throw new InvalidOperationException("Auto cancel party buff update registration failed.");

        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));
    }

    protected override void OnStop() => ClearRuntimeState();

    private unsafe void OnFrameworkUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping || !GameState.IsLoggedIn || DalamudServices.Condition.IsBetweenAreas)
        {
            ClearRuntimeState();
            return;
        }

        var localPlayer = Control.Instance()->LocalPlayer;
        if (localPlayer == null)
        {
            ClearRuntimeState();
            return;
        }

        var profile = ResolveActiveProfile();
        if (profile.IsLockedDefault || profile.SelectedStatusIDs.Count == 0 || DalamudServices.ClientState.IsPvP)
        {
            ClearRuntimeState();
            return;
        }

        if (profile.OnlyInCombat && !DalamudServices.Condition[ConditionFlag.InCombat])
            return;

        var now = Environment.TickCount64;
        var localEntityID = localPlayer->EntityId;
        visibleMatchingKeys.Clear();

        foreach (var status in localPlayer->StatusManager.Status)
        {
            uint statusID = status.StatusId;
            if (statusID == 0 || !profile.SelectedStatusIDs.Contains(statusID))
                continue;

            var sourceID = status.SourceObject.ObjectId;
            if (profile.OnlyOtherPlayers && sourceID == localEntityID)
                continue;

            var targetSourceID = sourceID == 0 ? UNKNOWN_SOURCE_OBJECT_ID : sourceID;
            var key = (statusID, targetSourceID);
            visibleMatchingKeys.Add(key);

            if (removalCooldowns.TryGetValue(key, out var lastTick) && now - lastTick < REMOVAL_COOLDOWN_MS)
                continue;

            removalCooldowns[key] = now;
            StatusCommand.Remove(statusID, targetSourceID);
        }

        if (removalCooldowns.Count == 0)
            return;

        staleCooldownKeys.Clear();
        foreach (var key in removalCooldowns.Keys)
        {
            if (!visibleMatchingKeys.Contains(key))
                staleCooldownKeys.Add(key);
        }

        foreach (var key in staleCooldownKeys)
            removalCooldowns.Remove(key);
    }

    private CancelProfile ResolveActiveProfile()
    {
        if (config.ZoneProfiles.TryGetValue(GameState.TerritoryType, out var profileID) &&
            config.TryGetProfile(profileID, out var zoneProfile))
        {
            return zoneProfile;
        }

        return config.GetActiveProfile();
    }

    private void ClearRuntimeState()
    {
        removalCooldowns.Clear();
        visibleMatchingKeys.Clear();
        staleCooldownKeys.Clear();
    }

    private static Settings Prepare(Settings value)
    {
        value.Normalize();
        return value;
    }

    public sealed class Settings
    {
        public int ActiveProfileID = FIRST_PROFILE_ID;
        public List<CancelProfile> Profiles = [new() { ID = FIRST_PROFILE_ID }];
        public List<uint> ZoneOrder = [];
        public Dictionary<uint, int> ZoneProfiles = [];

        internal bool IsDefault =>
            ActiveProfileID == FIRST_PROFILE_ID &&
            Profiles.Count == 1 &&
            Profiles[0].ID == FIRST_PROFILE_ID &&
            Profiles[0].IsDefault &&
            ZoneOrder.Count == 0 &&
            ZoneProfiles.Count == 0;

        internal CancelProfile GetActiveProfile() => GetProfile(ActiveProfileID);

        internal CancelProfile GetProfile(int profileID) =>
            FindProfile(profileID) ?? FindProfile(FIRST_PROFILE_ID) ?? Profiles[0];

        internal bool TryGetProfile(int profileID, out CancelProfile profile)
        {
            profile = FindProfile(profileID)!;
            return profile is not null;
        }

        internal void Normalize()
        {
            Profiles ??= [];
            ZoneOrder ??= [];
            ZoneProfiles ??= [];

            var seen = new HashSet<int>();
            Profiles.RemoveAll(profile => profile is null || profile.ID <= 0 || !seen.Add(profile.ID));
            if (FindProfile(FIRST_PROFILE_ID) is null)
                Profiles.Insert(0, new() { ID = FIRST_PROFILE_ID });

            foreach (var profile in Profiles)
                profile.Normalize();

            if (FindProfile(ActiveProfileID) is null)
                ActiveProfileID = FIRST_PROFILE_ID;

            for (var index = ZoneOrder.Count - 1; index >= 0; index--)
            {
                var territoryID = ZoneOrder[index];
                if (!ZoneProfiles.ContainsKey(territoryID) || ZoneOrder.IndexOf(territoryID) != index)
                    ZoneOrder.RemoveAt(index);
            }

            foreach (var territoryID in ZoneProfiles.Keys.ToArray())
            {
                if (FindProfile(ZoneProfiles[territoryID]) is null)
                    ZoneProfiles[territoryID] = FIRST_PROFILE_ID;
            }

            foreach (var territoryID in ZoneProfiles.Keys)
            {
                if (!ZoneOrder.Contains(territoryID))
                    ZoneOrder.Add(territoryID);
            }
        }

        internal void ResetToDefaults()
        {
            ActiveProfileID = FIRST_PROFILE_ID;
            Profiles = [new() { ID = FIRST_PROFILE_ID }];
            ZoneOrder.Clear();
            ZoneProfiles.Clear();
        }

        private CancelProfile? FindProfile(int profileID) =>
            Profiles.FirstOrDefault(profile => profile.ID == profileID);
    }

    public sealed class CancelProfile
    {
        public int ID = FIRST_PROFILE_ID;
        public string Name = string.Empty;
        public bool OnlyOtherPlayers = true;
        public bool OnlyInCombat;
        public HashSet<uint> SelectedStatusIDs = [];
        public List<uint> CustomStatusIDs = [];

        internal bool IsLockedDefault => ID == FIRST_PROFILE_ID;

        internal bool IsDefault =>
            Name.Length == 0 &&
            OnlyOtherPlayers &&
            !OnlyInCombat &&
            SelectedStatusIDs.Count == 0 &&
            CustomStatusIDs.Count == 0;

        internal void Normalize()
        {
            SelectedStatusIDs ??= [];
            CustomStatusIDs ??= [];

            if (IsLockedDefault)
            {
                Name = string.Empty;
                OnlyOtherPlayers = true;
                OnlyInCombat = false;
                SelectedStatusIDs.Clear();
                CustomStatusIDs.Clear();
                return;
            }

            Name = Name.Trim();
            SelectedStatusIDs.Remove(0);

            var seen = new HashSet<uint>();
            CustomStatusIDs.RemoveAll(id => id == 0 || !seen.Add(id) ||
                                            PresetBuffs.Any(preset => preset.StatusID == id));
        }
    }
}
