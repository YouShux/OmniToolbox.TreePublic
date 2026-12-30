using System.Globalization;
using System.Text.Json;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Game.Crafting;
using OmniToolbox.Game.Crafting.SirenCraft;
using OmniToolbox.Operations;
using Action = System.Action;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed partial class AutoCraft : OmniModuleBase, IModuleAutomation, IAutoCraftService
{
    public sealed class Settings
    {
        public bool                  ShowRecipeNotePanel     { get; set; } = true;
        public bool                  AutoTakeoverManualCraft { get; set; }
        public CraftGoal             DefaultGoal             { get; set; } = CraftGoal.Best;
        public CraftSpecialistPolicy SpecialistPolicy        { get; set; } = CraftSpecialistPolicy.ExpertOnly;
        public int                   ActionDelayMs           { get; set; } = OmniCraftDefaults.DEFAULT_ACTION_DELAY_MS;
        public uint                  FoodItemID              { get; set; }
        public bool                  FoodIsHQ                { get; set; } = true;
        public uint                  PotionItemID            { get; set; }
        public bool                  PotionIsHQ              { get; set; } = true;
    }

    public override ModuleInfo Info { get; } = new()
    {
        Category    = ModuleCategory.Automation,
        Author      = "Siren，YouShu",
        SupportUrls = ["https://github.com/extrant"]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]                                     = "AutoCraftTitle",
            ["Description"]                               = "AutoCraftDescription",
            ["Feature.AutoCraft.PanelTitle"]              = "Feature.AutoCraft.PanelTitle",
            ["Feature.AutoCraft.ShowPanel"]               = "Feature.AutoCraft.ShowPanel",
            ["Feature.AutoCraft.ShowPanel.Help"]          = "Feature.AutoCraft.ShowPanel.Help",
            ["Feature.AutoCraft.AutoTakeover"]            = "Feature.AutoCraft.AutoTakeover",
            ["Feature.AutoCraft.AutoTakeover.Help"]       = "Feature.AutoCraft.AutoTakeover.Help",
            ["Feature.AutoCraft.Goal"]                    = "Feature.AutoCraft.Goal",
            ["Feature.AutoCraft.Goal.Help"]               = "Feature.AutoCraft.Goal.Help",
            ["Feature.AutoCraft.Goal.Best"]               = "Feature.AutoCraft.Goal.Best",
            ["Feature.AutoCraft.Goal.Top"]                = "Feature.AutoCraft.Goal.Top",
            ["Feature.AutoCraft.Goal.Finish"]             = "Feature.AutoCraft.Goal.Finish",
            ["Feature.AutoCraft.Goal.Best.Short"]         = "Feature.AutoCraft.Goal.Best.Short",
            ["Feature.AutoCraft.Goal.Top.Short"]          = "Feature.AutoCraft.Goal.Top.Short",
            ["Feature.AutoCraft.Goal.Finish.Short"]       = "Feature.AutoCraft.Goal.Finish.Short",
            ["Feature.AutoCraft.Specialist"]              = "Feature.AutoCraft.Specialist",
            ["Feature.AutoCraft.Specialist.Help"]         = "Feature.AutoCraft.Specialist.Help",
            ["Feature.AutoCraft.Specialist.ExpertOnly"]   = "Feature.AutoCraft.Specialist.ExpertOnly",
            ["Feature.AutoCraft.Specialist.Always"]       = "Feature.AutoCraft.Specialist.Always",
            ["Feature.AutoCraft.Specialist.Never"]        = "Feature.AutoCraft.Specialist.Never",
            ["Feature.AutoCraft.Specialist.ExpertOnly.Short"] = "Feature.AutoCraft.Specialist.ExpertOnly.Short",
            ["Feature.AutoCraft.Specialist.Always.Short"]     = "Feature.AutoCraft.Specialist.Always.Short",
            ["Feature.AutoCraft.Specialist.Never.Short"]      = "Feature.AutoCraft.Specialist.Never.Short",
            ["Feature.AutoCraft.ActionDelay"]                 = "Feature.AutoCraft.ActionDelay",
            ["Feature.AutoCraft.ActionDelay.Help"]            = "Feature.AutoCraft.ActionDelay.Help",
            ["Feature.AutoCraft.StrategySection"]         = "Feature.AutoCraft.StrategySection",
            ["Feature.AutoCraft.Food"]                    = "Feature.AutoCraft.Food",
            ["Feature.AutoCraft.Food.Help"]               = "Feature.AutoCraft.Food.Help",
            ["Feature.AutoCraft.Potion"]                  = "Feature.AutoCraft.Potion",
            ["Feature.AutoCraft.Potion.Help"]             = "Feature.AutoCraft.Potion.Help",
            ["Feature.AutoCraft.ConsumableNone"]          = "Feature.AutoCraft.ConsumableNone",
            ["Feature.AutoCraft.CraftableCount"]          = "Feature.AutoCraft.CraftableCount",
            ["Feature.AutoCraft.PreviewChance"]           = "Feature.AutoCraft.PreviewChance",
            ["Feature.AutoCraft.PreviewStatsLow"]         = "Feature.AutoCraft.PreviewStatsLow",
            ["Feature.AutoCraft.WillSwitchJob"]           = "Feature.AutoCraft.WillSwitchJob",
            ["Feature.AutoCraft.CraftStart"]              = "Feature.AutoCraft.CraftStart",
            ["Feature.AutoCraft.CraftAll"]                = "Feature.AutoCraft.CraftAll",
            ["Feature.AutoCraft.CraftStop"]               = "Feature.AutoCraft.CraftStop",
            ["Feature.AutoCraft.NoRecipeSelected"]        = "Feature.AutoCraft.NoRecipeSelected",
            ["Feature.AutoCraft.StatusRunning"]           = "Feature.AutoCraft.StatusRunning",
            ["Feature.AutoCraft.StatusManualTakeover"]    = "Feature.AutoCraft.StatusManualTakeover",
            ["Feature.AutoCraft.PanelStatusRunning"]      = "Feature.AutoCraft.PanelStatusRunning",
            ["Feature.AutoCraft.PanelStatusManualTakeover"] = "Feature.AutoCraft.PanelStatusManualTakeover",
            ["Feature.AutoCraft.StatusStopping"]          = "Feature.AutoCraft.StatusStopping",
            ["Feature.AutoCraft.ResultSummary"]           = "Feature.AutoCraft.ResultSummary",
            ["Feature.AutoCraft.ResultFailed"]            = "Feature.AutoCraft.ResultFailed"
        });

    private readonly Settings config;
    private readonly Action   saveConfig;

    private OmniCraftResult? lastSessionResult;
    private string           lastStartError = string.Empty;

    public AutoCraft
    (
        Settings config,
        Action   saveConfig
    )
    {
        this.config     = config;
        this.saveConfig = saveConfig;
        SyncDefaults();
    }

    public Settings CurrentSettings => config;

    public bool CanYieldToEquipmentMaintenance => OmniCraftService.IsYieldingToMaintenance;

    public bool IsAvailable => OmniCraftService.IsAvailable;

    public bool IsBusy => OmniCraftService.IsBusy;

    public bool IsManualTakeoverEnabled => IsEnabled && OmniCraftService.IsManualTakeoverEnabled;

    public OperationSnapshot? LatestOperation => OmniCraftService.LatestOperation;

    public IReadOnlyList<string> AutomationActions => ["start", "stop"];

    public bool IsAutomationBusy => OmniCraftService.IsBusy;

    public string AutomationState => FormatAutomationState();

    public override bool HasSettings => true;

    public event Action<OperationSnapshot>? OperationChanged
    {
        add => OmniCraftService.OperationChanged += value;
        remove => OmniCraftService.OperationChanged -= value;
    }

    public event Action<OmniCraftResult>? SessionCompleted
    {
        add => OmniCraftService.SessionCompleted += value;
        remove => OmniCraftService.SessionCompleted -= value;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        SyncDefaults();
        OmniCraftService.SetManualTakeoverEnabled(config.AutoTakeoverManualCraft);
        OmniCraftService.SessionCompleted += OnSessionCompleted;
        activation.OnStopping(() => OmniCraftService.SessionCompleted -= OnSessionCompleted);
        DalamudServices.PluginInterface.UiBuilder.Draw += DrawCompanionPanel;
        activation.OnStopping(() => DalamudServices.PluginInterface.UiBuilder.Draw -= DrawCompanionPanel);
    }

    protected override void OnStop()
    {
        OmniCraftService.SetManualTakeoverEnabled(false);
        var snapshot = OmniCraftService.GetSnapshot();
        if (snapshot.IsBusy &&
            (snapshot.IsManualTakeover || string.Equals(snapshot.Owner, nameof(AutoCraft), StringComparison.Ordinal)))
        {
            OmniCraftService.RequestStop();
        }
    }

    public override bool ResetSettings()
    {
        var defaults = new Settings();
        config.ShowRecipeNotePanel     = defaults.ShowRecipeNotePanel;
        config.AutoTakeoverManualCraft = defaults.AutoTakeoverManualCraft;
        config.DefaultGoal             = defaults.DefaultGoal;
        config.SpecialistPolicy        = defaults.SpecialistPolicy;
        config.ActionDelayMs           = defaults.ActionDelayMs;
        config.FoodItemID              = defaults.FoodItemID;
        config.FoodIsHQ                = defaults.FoodIsHQ;
        config.PotionItemID            = defaults.PotionItemID;
        config.PotionIsHQ              = defaults.PotionIsHQ;
        SyncDefaults();
        if (IsEnabled)
            OmniCraftService.SetManualTakeoverEnabled(config.AutoTakeoverManualCraft);
        return true;
    }

    public OmniCraftSnapshot GetSnapshot() => OmniCraftService.GetSnapshot();

    public OperationSnapshot? GetOperation(string operationID) => OmniCraftService.GetOperation(operationID);

    public IReadOnlyList<OmniCraftResult> GetRecentResults(int maxCount = 50) =>
        OmniCraftService.GetRecentResults(maxCount);

    public OmniCraftResult? GetResultByOperation(string operationID) =>
        OmniCraftService.GetResultByOperation(operationID);

    public bool TryStart
    (
        OmniCraftRequest request,
        out string       operationID,
        out string       error
    )
    {
        SyncDefaults();
        return OmniCraftService.TryStart(request, out operationID, out error);
    }

    public bool TryStartByItem
    (
        uint       itemID,
        int        count,
        bool       requireHQ,
        string     owner,
        out string operationID,
        out string error
    )
    {
        SyncDefaults();
        return OmniCraftService.TryStartByItem(itemID, count, requireHQ, owner, out operationID, out error);
    }

    public bool RequestStop() => OmniCraftService.RequestStop();

    public bool CancelOperation(string operationID) => OmniCraftService.CancelOperation(operationID);

    public bool TryRunAutomation(string action, string arguments, out string error)
    {
        error = string.Empty;
        if (string.Equals(action, "stop", StringComparison.OrdinalIgnoreCase))
            return StopAutomation();

        if (!string.Equals(action, "start", StringComparison.OrdinalIgnoreCase))
        {
            error = "invalid_arguments";
            return false;
        }

        if (!TryParseStartArguments(arguments, out var recipeID, out var itemID, out var count, out var requireHQ))
        {
            error = "invalid_arguments";
            return false;
        }

        if (recipeID > 0)
        {
            return TryStart(new OmniCraftRequest
            {
                RecipeID  = recipeID,
                Count     = count,
                Goal      = requireHQ ? CraftGoal.Top : null,
                RequireHQ = requireHQ,
                Owner     = nameof(AutoCraft)
            }, out _, out error);
        }

        return TryStartByItem(itemID, count, requireHQ, nameof(AutoCraft), out _, out error);
    }

    public bool StopAutomation() => OmniCraftService.RequestStop();

    private void SyncDefaults()
    {
        var defaults = OmniCraftService.Defaults;
        defaults.DefaultGoal             = config.DefaultGoal;
        defaults.HQMaterialPolicy        = CraftHQMaterialPolicy.AutoMinimal;
        defaults.SpecialistPolicy        = config.SpecialistPolicy;
        defaults.ActionDelayMs           = Math.Clamp(
            config.ActionDelayMs,
            OmniCraftDefaults.MIN_ACTION_DELAY_MS,
            OmniCraftDefaults.MAX_ACTION_DELAY_MS);
        defaults.FoodItemID              = config.FoodItemID;
        defaults.FoodIsHQ                = config.FoodIsHQ;
        defaults.PotionItemID            = config.PotionItemID;
        defaults.PotionIsHQ              = config.PotionIsHQ;
        defaults.AutoTakeoverManualCraft = IsEnabled && config.AutoTakeoverManualCraft;
    }

    private void OnSessionCompleted(OmniCraftResult result)
    {
        lastSessionResult = result;
        if (string.IsNullOrEmpty(result.ErrorCode))
            lastStartError = string.Empty;
    }

    private string FormatAutomationState()
    {
        var snap = OmniCraftService.GetSnapshot();
        if (!snap.IsBusy)
            return string.Empty;
        if (snap.IsStopping)
            return OmniLoc.Get(this, "Feature.AutoCraft.StatusStopping");
        if (snap.IsManualTakeover)
            return string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoCraft.StatusManualTakeover"),
                snap.ItemName,
                snap.CurrentStep,
                Math.Clamp((int)MathF.Round(snap.LastChance * 100f), 0, 100));

        return string.Format(
            CultureInfo.InvariantCulture,
            OmniLoc.Get(this, "Feature.AutoCraft.StatusRunning"),
            snap.ItemName,
            snap.CompletedCount,
            snap.TargetCount,
            Math.Clamp((int)MathF.Round(snap.LastChance * 100f), 0, 100));
    }

    private string FormatPanelStatus(OmniCraftSnapshot snap)
    {
        if (!snap.IsBusy)
            return string.Empty;
        if (snap.IsStopping)
            return OmniLoc.Get(this, "Feature.AutoCraft.StatusStopping");

        var pct = Math.Clamp((int)MathF.Round(snap.LastChance * 100f), 0, 100);
        if (snap.IsManualTakeover)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoCraft.PanelStatusManualTakeover"),
                snap.CurrentStep,
                pct);
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            OmniLoc.Get(this, "Feature.AutoCraft.PanelStatusRunning"),
            snap.CompletedCount,
            snap.TargetCount,
            pct);
    }

    private static bool TryParseStartArguments
    (
        string   arguments,
        out uint recipeID,
        out uint itemID,
        out int  count,
        out bool requireHQ
    )
    {
        recipeID  = 0;
        itemID    = 0;
        count     = 1;
        requireHQ = false;

        var text = arguments?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return false;

        if (text[0] == '{')
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return false;
                if (root.TryGetProperty("recipeID", out var rProp) && rProp.TryGetUInt32(out var rVal))
                    recipeID = rVal;
                if (root.TryGetProperty("itemID", out var iProp) && iProp.TryGetUInt32(out var iVal))
                    itemID = iVal;
                if (root.TryGetProperty("count", out var cProp) && cProp.TryGetInt32(out var cVal) && cVal > 0)
                    count = cVal;
                if (root.TryGetProperty("requireHQ", out var hProp) && hProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    requireHQ = hProp.GetBoolean();
                return recipeID > 0 || itemID > 0;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        // 支持简写格式："recipeID[:count[:hq]]" 或 "item:itemID[:count[:hq]]"
        var parts = text.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;

        var idx = 0;
        var byItem = false;
        if (string.Equals(parts[0], "item", StringComparison.OrdinalIgnoreCase))
        {
            byItem = true;
            idx    = 1;
        }

        if (idx >= parts.Length || !uint.TryParse(parts[idx], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
            return false;

        if (byItem) itemID = id;
        else recipeID      = id;

        if (idx + 1 < parts.Length && int.TryParse(parts[idx + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedCount) && parsedCount > 0)
            count = parsedCount;

        if (idx + 2 < parts.Length)
            requireHQ = string.Equals(parts[idx + 2], "hq", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(parts[idx + 2], "true", StringComparison.OrdinalIgnoreCase);

        return true;
    }
}
