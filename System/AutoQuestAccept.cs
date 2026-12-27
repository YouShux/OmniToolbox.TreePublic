using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoQuestAccept(Func<bool> isAbortInputDown) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoQuestAcceptTitle",
            ["Description"] = "AutoQuestAcceptDescription"
        });

    private nint lastAcceptAddon;
    private ushort lastAcceptAddonID;
    private uint lastAcceptQuestID;

    protected override void OnStart(FeatureLifetime activation)
    {
        ResetState();

        var events = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        activation.OnStopping(events.Dispose);
        events.Register(AddonEvent.PostSetup, "JournalAccept", OnAddonJournalAccept);
        events.Register(AddonEvent.PostRefresh, "JournalAccept", OnAddonJournalAccept);
        events.Register(AddonEvent.PostDraw, "JournalAccept", OnAddonJournalAccept);
        events.Register(AddonEvent.PreFinalize, "JournalAccept", OnAddonJournalAccept);

        TryAccept((AddonJournalAccept*)DalamudServices.GameGUI.GetAddonByName("JournalAccept").Address);
    }

    protected override void OnStop() => ResetState();

    private void OnAddonJournalAccept
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (type == AddonEvent.PreFinalize)
        {
            ResetState();
            return;
        }

        TryAccept((AddonJournalAccept*)args.Addon.Address);
    }

    private void TryAccept(AddonJournalAccept* addon)
    {
        if (Activation.IsStopping || isAbortInputDown())
            return;

        var native = (AtkUnitBase*)addon;
        if (addon == null || !native->IsVisible || !native->IsReady ||
            native->AtkValues == null || native->AtkValuesCount <= 261)
            return;

        var isAcceptable = native->AtkValues[4].UInt;
        var questID = native->AtkValues[261].UInt;
        if (isAcceptable == 0 || questID == 0)
            return;

        var ptr = (nint)addon;
        if (ptr == lastAcceptAddon && native->Id == lastAcceptAddonID && questID == lastAcceptQuestID)
            return;

        if (QuestAddonHelpers.ClickQuestButton(native, addon->AcceptButton))
        {
            lastAcceptAddon = ptr;
            lastAcceptAddonID = native->Id;
            lastAcceptQuestID = questID;
        }
    }

    private void ResetState()
    {
        lastAcceptAddon = 0;
        lastAcceptAddonID = 0;
        lastAcceptQuestID = 0;
    }
}
