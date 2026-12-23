using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoQuestComplete
(
    AutoQuestComplete.Settings config,
    Func<bool>                 isAbortInputDown
) : OmniModuleBase
{
    private readonly Settings config = config;
    private nint lastResultAddon;
    private ushort lastResultAddonID;
    private nint lastSatisfactionAddon;
    private ushort lastSatisfactionAddonID;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoQuestCompleteTitle",
            ["Description"] = "AutoQuestCompleteDescription",
            ["Feature.AutoQuestComplete.AutoPickFirstReward"] = "Feature.AutoQuestComplete.AutoPickFirstReward",
            ["Feature.AutoQuestComplete.AutoPickFirstReward.Help"] = "Feature.AutoQuestComplete.AutoPickFirstReward.Help"
        });

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var label = OmniLoc.Get(this, "Feature.AutoQuestComplete.AutoPickFirstReward");
        return OmniControls.CheckboxWithHelp(
            label,
            ref config.AutoPickFirstReward,
            OmniLoc.Get(this, "Feature.AutoQuestComplete.AutoPickFirstReward.Help"),
            label);
    }

    public override bool ResetSettings()
    {
        if (config.IsDefault)
            return false;

        config.AutoPickFirstReward = false;
        return true;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        ResetState();

        var events = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        activation.OnStopping(events.Dispose);
        events.Register(AddonEvent.PostSetup, "JournalResult", OnAddonJournalResult);
        events.Register(AddonEvent.PostDraw, "JournalResult", OnAddonJournalResult);
        events.Register(AddonEvent.PreFinalize, "JournalResult", OnAddonJournalResult);
        events.Register(AddonEvent.PostSetup, "SatisfactionSupplyResult", OnAddonSatisfactionResult);
        events.Register(AddonEvent.PostDraw, "SatisfactionSupplyResult", OnAddonSatisfactionResult);
        events.Register(AddonEvent.PreFinalize, "SatisfactionSupplyResult", OnAddonSatisfactionResult);
    }

    protected override void OnStop() => ResetState();

    private void OnAddonJournalResult
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (type == AddonEvent.PreFinalize)
        {
            lastResultAddon = 0;
            lastResultAddonID = 0;
            return;
        }

        if (!IsEnabled || Activation.IsStopping || isAbortInputDown())
            return;

        var addon = (AddonJournalResult*)args.Addon.Address;
        var native = (AtkUnitBase*)addon;
        if (addon == null || !native->IsVisible || !native->IsReady ||
            native->AtkValues == null || native->AtkValuesCount <= 86)
            return;

        var ptr = (nint)addon;
        if (ptr == lastResultAddon && native->Id == lastResultAddonID)
            return;

        var firstOptionalItem = native->AtkValues[82].UInt;
        var hasMultipleOptionalRewards = firstOptionalItem != 0 && native->AtkValues[83].UInt != 0;
        if (hasMultipleOptionalRewards && !config.AutoPickFirstReward)
            return;

        if (firstOptionalItem == 0)
        {
            if (QuestAddonHelpers.ClickQuestButton(native, addon->CompleteButton))
            {
                lastResultAddon = ptr;
                lastResultAddonID = native->Id;
            }
            return;
        }

        native->Callback(0, firstOptionalItem);
        lastResultAddon = ptr;
        lastResultAddonID = native->Id;
    }

    private void OnAddonSatisfactionResult
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (type == AddonEvent.PreFinalize)
        {
            lastSatisfactionAddon = 0;
            lastSatisfactionAddonID = 0;
            return;
        }

        if (!IsEnabled || Activation.IsStopping || isAbortInputDown())
            return;

        var native = (AtkUnitBase*)args.Addon.Address;
        if (native == null || !native->IsVisible || !native->IsReady)
            return;

        var ptr = (nint)native;
        if (ptr == lastSatisfactionAddon && native->Id == lastSatisfactionAddonID)
            return;

        native->Callback(1);
        lastSatisfactionAddon = ptr;
        lastSatisfactionAddonID = native->Id;
    }

    private void ResetState()
    {
        lastResultAddon = 0;
        lastResultAddonID = 0;
        lastSatisfactionAddon = 0;
        lastSatisfactionAddonID = 0;
    }

    public sealed class Settings
    {
        public bool AutoPickFirstReward;

        internal bool IsDefault => !AutoPickFirstReward;
    }
}
