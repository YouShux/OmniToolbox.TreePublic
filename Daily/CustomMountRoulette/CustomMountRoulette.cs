using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class CustomMountRoulette : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Daily
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "CustomMountRouletteTitle",
            ["Description"] = "CustomMountRouletteDescription",
            ["Mode.Normal"] = "Feature.CustomMountRoulette.Mode.Normal",
            ["Mode.PVP"] = "Feature.CustomMountRoulette.Mode.PVP",
            ["Help"] = "Feature.CustomMountRoulette.Help",
            ["SearchHint"] = "Feature.CustomMountRoulette.SearchHint",
            ["OwnedOnly"] = "Feature.CustomMountRoulette.OwnedOnly",
            ["SelectedOnly"] = "Feature.CustomMountRoulette.SelectedOnly",
            ["Clear"] = "Feature.CustomMountRoulette.Clear",
            ["SyncToPVP"] = "Feature.CustomMountRoulette.SyncToPVP",
            ["SyncToNormal"] = "Feature.CustomMountRoulette.SyncToNormal",
            ["NoMatches"] = "Feature.CustomMountRoulette.NoMatches"
        });

    private readonly Settings config;

    public CustomMountRoulette(Settings config)
    {
        this.config = config;
        config.PVEMounts ??= [];
        config.PVPMounts ??= [];
        config.PVEMounts.Remove(0);
        config.PVPMounts.Remove(0);
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        activation.OnStopping(() => UseActionManager.Instance().Unreg(OnPreUseAction));
        if (!UseActionManager.Instance().RegPreUseAction(OnPreUseAction))
            throw new InvalidOperationException("Custom mount roulette action registration failed.");
    }

    public override bool HasSettings => true;

    public override bool ResetSettings()
    {
        if (config.PVEMounts.Count == 0 && config.PVPMounts.Count == 0)
            return false;

        config.PVEMounts.Clear();
        config.PVPMounts.Clear();
        return true;
    }

    private void OnPreUseAction
    (
        ref bool                        isPrevented,
        ref ActionType                  actionType,
        ref uint                        actionID,
        ref ulong                       targetID,
        ref uint                        extraParam,
        ref ActionManager.UseActionMode queueState,
        ref uint                        comboRouteID
    )
    {
        if (isPrevented ||
            Activation.IsStopping ||
            actionType != ActionType.GeneralAction ||
            actionID is not (MOUNT_ROULETTE_ACTION_ID or FLYING_MOUNT_ROULETTE_ACTION_ID) ||
            !DalamudServices.ClientState.IsLoggedIn ||
            DalamudServices.Condition[ConditionFlag.Mounted] ||
            DalamudServices.Condition[ConditionFlag.RidingPillion])
            return;

        var configuredMounts = GameState.IsInPVPArea ? config.PVPMounts : config.PVEMounts;
        if (configuredMounts.Count == 0)
            return;

        var actionManager = ActionManager.Instance();
        var playerState = PlayerState.Instance();
        if (actionManager == null || playerState == null)
            return;

        var selectedMount = 0u;
        var availableCount = 0;
        foreach (var mountID in configuredMounts)
        {
            if (mountID == 0 ||
                !playerState->IsMountUnlocked(mountID) ||
                actionManager->GetActionStatus(
                    ActionType.Mount,
                    mountID,
                    checkRecastActive: false,
                    checkCastingActive: false) != 0)
                continue;

            availableCount++;
            if (Random.Shared.Next(availableCount) == 0)
                selectedMount = mountID;
        }

        if (selectedMount == 0)
            return;

        actionType = ActionType.Mount;
        actionID   = selectedMount;
    }

    public sealed class Settings
    {
        public HashSet<uint> PVEMounts = [];
        public HashSet<uint> PVPMounts = [];
    }

    #region 常量

    private const uint MOUNT_ROULETTE_ACTION_ID = 9;
    private const uint FLYING_MOUNT_ROULETTE_ACTION_ID = 24;

    #endregion
}
