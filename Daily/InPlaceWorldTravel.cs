using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Lumina;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.UI.Theme;
using ExpandedAgentWorldTravel = FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent.AgentWorldTravel;
using TreeTools.Data;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class InPlaceWorldTravel : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Daily,
        IsUnderDevelopment = true,
        Commands =
        [
            new ModuleCommand("CommandDescription", OmniCommandCatalog.FormatModule(nameof(InPlaceWorldTravel), "服务器名称或ID"))
        ]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "Feature.InPlaceWorldTravel.Title",
            ["Description"] = "Feature.InPlaceWorldTravel.Description",
            ["CommandDescription"] = "Feature.InPlaceWorldTravel.CommandDescription",
            ["Target"] = "Feature.InPlaceWorldTravel.Target",
            ["Select"] = "Feature.InPlaceWorldTravel.Select",
            ["Request"] = "Feature.InPlaceWorldTravel.Request",
            ["Help"] = "Feature.InPlaceWorldTravel.Help",
            ["Current"] = "Feature.InPlaceWorldTravel.Current",
            ["Ready"] = "Feature.InPlaceWorldTravel.Ready",
            ["Requested"] = "Feature.InPlaceWorldTravel.Requested",
            ["Cancelled"] = "Feature.InPlaceWorldTravel.Cancelled",
            ["Arrived"] = "Feature.InPlaceWorldTravel.Arrived",
            ["Unconfirmed"] = "Feature.InPlaceWorldTravel.Unconfirmed",
            ["Unavailable"] = "Feature.InPlaceWorldTravel.Unavailable",
            ["InvalidTarget"] = "Feature.InPlaceWorldTravel.InvalidTarget",
            ["Busy"] = "Feature.InPlaceWorldTravel.Busy",
            ["MissingAgent"] = "Feature.InPlaceWorldTravel.MissingAgent",
            ["Source"] = "Feature.InPlaceWorldTravel.Source",
            ["Reset"] = "Feature.InPlaceWorldTravel.Reset"
        });

    private uint   selectedWorldID;
    private uint   pendingWorldID;
    private uint   sourceWorldID;
    private uint   sourceTerritoryID;
    private long   observationDeadline;
    private string statusKey = "Ready";
    private string cancellationMessage = string.Empty;
    private string lastError = string.Empty;

    protected override void OnStart(FeatureLifetime activation)
    {
        statusKey           = "Ready";
        sourceWorldID       = 0;
        pendingWorldID      = 0;
        observationDeadline = 0;
        lastError           = string.Empty;
        cancellationMessage = LuminaGetter.TryGetRow<LogMessage>(9411, out var cancellationRow)
            ? cancellationRow.Text.ExtractText().ReplaceLineEndings(string.Empty)
            : string.Empty;
        activation.OnStopping(() => DalamudServices.ChatGUI.ChatMessage -= OnChatMessage);
        DalamudServices.ChatGUI.ChatMessage += OnChatMessage;
        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));
        if (!FrameworkManager.Instance().Reg(OnUpdate))
        {
            throw new InvalidOperationException("In-place world travel update registration failed.");
        }
    }

    protected override void OnStop()
    {
        observationDeadline = 0;
        pendingWorldID      = 0;
    }

    public override bool TryHandleCommand(string arguments)
    {
        if (!IsEnabled || Activation.IsStopping || observationDeadline != 0)
        {
            return false;
        }

        arguments = arguments.Trim();
        selectedWorldID = uint.TryParse(arguments, out var worldID)
            ? worldID
            : CNWorldSheets.Worlds.Values.FirstOrDefault(world =>
                string.Equals(world.Name.ToString(), arguments, StringComparison.OrdinalIgnoreCase)).RowId;
        return RequestTravel();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var currentWorldID = DalamudServices.PlayerState.CurrentWorld.RowId;
        ImGui.TextUnformatted(string.Format(OmniLoc.Get(this, "Current"), GetWorldLabel(currentWorldID)));

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(OmniLoc.Get(this, "Target"));
        OmniControls.SameLineOrWrap(OmniTheme.Scale(240f));
        using (ImRaii.Disabled(observationDeadline != 0))
        using (var combo = OmniControls.Combo(
                   "##inPlaceWorldTravelTarget",
                   selectedWorldID == 0 ? OmniLoc.Get(this, "Select") : GetWorldLabel(selectedWorldID),
                   Math.Min(OmniTheme.Scale(240f), ImGui.GetContentRegionAvail().X)))
        {
            if (combo)
            {
                foreach (var world in CNWorldSheets.Worlds.Values.OrderBy(world => world.DataCenter.RowId).ThenBy(world => world.RowId))
                {
                    if (world.RowId == currentWorldID)
                    {
                        continue;
                    }

                    if (ImGui.Selectable($"{GetWorldLabel(world.RowId)}##{world.RowId}", selectedWorldID == world.RowId))
                    {
                        selectedWorldID = world.RowId;
                        sourceWorldID   = 0;
                        statusKey       = "Ready";
                        lastError       = string.Empty;
                    }
                }
            }
        }

        using (ImRaii.Disabled(!IsEnabled || observationDeadline != 0))
        {
            if (OmniControls.SmallButton(OmniLoc.Get(this, "Request"), false))
            {
                RequestTravel();
            }
        }

        OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Help"));

        ImGui.TextWrapped(OmniLoc.Get(this, statusKey));
        if (!string.IsNullOrEmpty(lastError))
        {
            ImGui.TextWrapped(lastError);
        }

        if (sourceWorldID != 0)
        {
            ImGui.TextUnformatted(string.Format(OmniLoc.Get(this, "Source"), LuminaWrapper.GetWorldName(sourceWorldID), sourceTerritoryID));
        }

        if (observationDeadline != 0 && OmniControls.SmallButton(OmniLoc.Get(this, "Reset"), false))
        {
            observationDeadline = 0;
            statusKey           = "Unconfirmed";
        }

        return false;
    }

    private bool RequestTravel()
    {
        if (!IsEnabled || Activation.IsStopping || !GameState.IsCN ||
            !DalamudServices.ClientState.IsLoggedIn || !UIModule.IsScreenReady() ||
            DalamudServices.ClientState.IsPvP ||
            DalamudServices.Condition.Any(
                ConditionFlag.InCombat,
                ConditionFlag.BoundByDuty,
                ConditionFlag.BoundByDuty56,
                ConditionFlag.BoundByDuty95,
                ConditionFlag.WatchingCutscene,
                ConditionFlag.WatchingCutscene78,
                ConditionFlag.OccupiedInCutSceneEvent))
        {
            statusKey = "Unavailable";
            return false;
        }

        var currentWorldID = DalamudServices.PlayerState.CurrentWorld.RowId;
        if (currentWorldID == 0 || selectedWorldID == currentWorldID || !CNWorldSheets.Worlds.ContainsKey(selectedWorldID))
        {
            statusKey = "InvalidTarget";
            return false;
        }

        var agent = AgentWorldTravel.Instance();
        if (agent == null)
        {
            statusKey = "MissingAgent";
            return false;
        }

        if (((ExpandedAgentWorldTravel*)agent)->IsWorldTraveling != 0 || observationDeadline != 0)
        {
            statusKey = "Busy";
            return false;
        }

        sourceWorldID       = currentWorldID;
        sourceTerritoryID   = DalamudServices.ClientState.TerritoryType;
        pendingWorldID      = selectedWorldID;
        observationDeadline = Environment.TickCount64 + 180_000;
        statusKey           = "Requested";
        lastError           = string.Empty;
        DalamudServices.PluginLog.Information(
            "[InPlaceWorldTravel] Calling native entry: sourceWorld={SourceWorld}, targetWorld={TargetWorld}, territory={Territory}",
            sourceWorldID, pendingWorldID, sourceTerritoryID);
        agent->TravelTo(pendingWorldID);
        return true;
    }

    private void OnChatMessage(IHandleableChatMessage message)
    {
        if (Activation.IsStopping || observationDeadline == 0 ||
            message.LogKind != XivChatType.ErrorMessage || string.IsNullOrEmpty(cancellationMessage))
        {
            return;
        }

        var text = SeString.Parse(message.OriginalMessage.Data.Span).TextValue;
        if (!string.Equals(text.ReplaceLineEndings(string.Empty), cancellationMessage, StringComparison.Ordinal))
        {
            return;
        }

        observationDeadline = 0;
        statusKey           = "Cancelled";
        lastError           = text;
        DalamudServices.PluginLog.Warning(
            "[InPlaceWorldTravel] Game cancelled request: logMessage=9411, sourceWorld={SourceWorld}, targetWorld={TargetWorld}, territory={Territory}",
            sourceWorldID, pendingWorldID, sourceTerritoryID);
    }

    private void OnUpdate(IFramework _)
    {
        if (observationDeadline == 0)
        {
            return;
        }

        if (DalamudServices.ClientState.IsLoggedIn && UIModule.IsScreenReady() &&
            DalamudServices.PlayerState.CurrentWorld.RowId == pendingWorldID)
        {
            observationDeadline = 0;
            statusKey           = "Arrived";
            DalamudServices.PluginLog.Information(
                "[InPlaceWorldTravel] Arrival observed: sourceWorld={SourceWorld}, targetWorld={TargetWorld}, originTerritory={OriginTerritory}, destinationTerritory={DestinationTerritory}",
                sourceWorldID, pendingWorldID, sourceTerritoryID, DalamudServices.ClientState.TerritoryType);
            return;
        }

        if (Environment.TickCount64 >= observationDeadline)
        {
            observationDeadline = 0;
            statusKey           = "Unconfirmed";
            DalamudServices.PluginLog.Warning(
                "[InPlaceWorldTravel] Arrival unconfirmed after observation timeout: sourceWorld={SourceWorld}, targetWorld={TargetWorld}, territory={Territory}",
                sourceWorldID, pendingWorldID, sourceTerritoryID);
        }
    }

    private static string GetWorldLabel(uint worldID) =>
        CNWorldSheets.Worlds.TryGetValue(worldID, out var world)
            ? $"{world.Name} · {world.DataCenter.Value.Name}"
            : LuminaWrapper.GetWorldName(worldID);
}
