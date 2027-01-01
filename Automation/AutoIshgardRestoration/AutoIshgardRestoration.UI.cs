using System.Globalization;
using OmenTools.OmenService;
using OmniToolbox.Game.Crafting;
using OmniToolbox.Game.Crafting.SirenCraft;
using OmniToolbox.Items;
using OmniToolbox.TreeHouse.InterfaceOperation;
using OmniToolbox.UI.Controls;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoIshgardRestoration
{
    private const long UI_TELEMETRY_REFRESH_MS = 500;

    private static readonly uint[] CraftJobIDs = [8, 9, 10, 11, 12, 13, 14, 15];

    private static readonly PluginRequirementsTable.Entry[] RequiredPlugins =
    [
        PluginRequirementsTable.Vnavmesh
    ];

    private static readonly Vector4 ScripGoldColor = new(0.812f, 0.725f, 0.510f, 1f);
    private static readonly Vector4 KupoAmberColor = new(0.910f, 0.612f, 0.329f, 1f);

    private bool windowOpen;

    private bool windowCollapsed;

    private readonly OmniWindowSize panelSize;

    private bool windowFocusRequested;

    private string recipeSearch = string.Empty;

    private string fallbackProductSearch = string.Empty;

    private uint selectedJobFilter;

    private long uiTelemetryRefreshedAt;

    private uint uiTelemetryRecipeID;

    private ItemInventoryLocation uiTelemetryRetrievalSources;

    private readonly Dictionary<uint, int> cachedCraftableByRecipe = [];

    private List<IngredientStockRow> cachedIngredients = [];

    private InventorySnapshot cachedInventory;

    private uint cachedScripBalance;

    private bool cachedSolverValid;

    private bool cachedSolverStatsOK;

    private float cachedSolverChance;

    private string workshopFeedback = string.Empty;

    private long workshopFeedbackUntilMs;

    private float cachedPolicyCardNaturalH;

    private (bool AutoBuy, bool DepsOpen, bool HasError, int WidthPx) cachedPolicyCardKey;

    private float cachedMaterialsCardNaturalH;

    private (uint RecipeID, int RowCount, bool HasFooter, int WidthPx) cachedMaterialsCardKey;

    public override bool DrawSettings()
    {
        if (OmniControls.SmallButton(Title, false)) OpenConfigurationWindow();
        return false;
    }

    private void DrawConfigurationWindow()
    {
        if (!windowOpen)
            return;

        using var font = Fonts.GetUIFont().Push();
        using var placement = new OmniWindowPlacement.WindowScope("###AutoIshgardRestorationWindow");
        using var style = new OmniStyleScope();
        var runLabel = OmniLoc.Get(this, running || startPending
            ? "Feature.AutoIshgardRestoration.UI.Stop" : "Feature.AutoIshgardRestoration.UI.Start");
        var compactLabel = OmniLoc.Get(this, panelSize.IsCompact
            ? "Feature.AutoIshgardRestoration.UI.Expand" : "Feature.AutoIshgardRestoration.UI.Collapse");
        var buttonSize = OmniAutomationPanel.MeasureButtons(runLabel, compactLabel);
        OmniAutomationPanel.ApplySize(panelSize, new(940f, 540f), new(760f, 420f), windowCollapsed, Title, buttonSize);
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar |
                    ImGuiWindowFlags.NoBackground;
        OmniWindowChrome.SetNextWindowPosition("###AutoIshgardRestorationWindow");
        if (windowFocusRequested)
        {
            ImGui.SetNextWindowFocus();
            windowFocusRequested = false;
        }

        using var appearance = OmniWindowAppearance.BeginScope();
        if (!OmniWindowChrome.Begin("###AutoIshgardRestorationWindow", flags, windowCollapsed, panelSize.IsCompact))
        {
            ImGui.End();
            return;
        }

        try
        {
            panelSize.SaveAfterResize();
            DrawWindowContents(ImGui.GetWindowPos(), ImGui.GetWindowSize(), buttonSize, runLabel, compactLabel);
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawWindowContents
    (
        Vector2 windowPosition,
        Vector2 windowSize,
        Vector2 buttonSize,
        string  runLabel,
        string  compactLabel
    )
    {
        var (framePosition, frameSize) = OmniWindowChrome.GetFrameBounds(windowPosition, windowSize, windowCollapsed);
        var chrome = OmniAutomationPanel.DrawChrome(
            framePosition,
            frameSize,
            windowCollapsed,
            Title,
            "##collapseAutoIshgardRestoration",
            "##closeAutoIshgardRestoration");

        if (chrome.CloseClicked)
        {
            windowOpen = false;
            return;
        }

        if (chrome.ApplyCollapse(ref windowCollapsed) || windowCollapsed)
            return;

        var prerequisiteFailure = GetPrerequisiteFailure();
        if (panelSize.IsCompact)
        {
            var compactLayout = OmniAutomationPanel.Arrange(
                framePosition,
                frameSize,
                buttonSize,
                showCollapseButton: true,
                minimumSelectorWidth: 0f,
                compact: true);
            var (runClicked, expandClicked) = OmniAutomationPanel.DrawButtons(
                compactLayout,
                runLabel,
                running || startPending,
                compactLabel,
                !(running || startPending) && prerequisiteFailure is not null);
            if (panelSize.ApplyCompact(expandClicked))
                return;
            if (runClicked)
                ToggleProduction();
            return;
        }

        var selected = FindRecipe(config.SelectedRecipeID);
        var playerState = DalamudServices.PlayerState;
        var isLoaded = playerState.IsLoaded;
        var currentJobID = isLoaded ? playerState.ClassJob.RowId : 0u;
        var currentLevel = isLoaded ? playerState.Level : (short)0;
        RefreshUITelemetryCache(selected, isLoaded, currentJobID);

        var (contentPos, contentSize) = OmniWindowChrome.GetContentBounds(framePosition, frameSize);
        var gap = OmniTheme.ContentGap();
        var railWidth = Math.Clamp(MathF.Floor(contentSize.X * 0.32f), OmniTheme.Scale(256f), OmniTheme.Scale(324f));
        var stageWidth = MathF.Max(OmniTheme.Scale(400f), contentSize.X - railWidth - gap);

        DrawRecipeCatalogRail(contentPos, new Vector2(railWidth, contentSize.Y), ref selected, isLoaded, currentJobID);

        var stagePos = new Vector2(contentPos.X + railWidth + gap, contentPos.Y);
        DrawStageConsole(
            stagePos,
            new Vector2(stageWidth, contentSize.Y),
            selected,
            isLoaded,
            currentJobID,
            currentLevel,
            prerequisiteFailure,
            runLabel,
            compactLabel,
            buttonSize);
    }

    private void RefreshUITelemetryCache(RecipeOption? selected, bool isLoaded, uint currentJobID)
    {
        var now = Environment.TickCount64;
        var selectedID = selected?.RecipeID ?? 0u;
        var retrievalSources = GetEnabledRetrievalSources();
        if (now - uiTelemetryRefreshedAt < UI_TELEMETRY_REFRESH_MS &&
            uiTelemetryRecipeID == selectedID &&
            uiTelemetryRetrievalSources == retrievalSources)
            return;

        uiTelemetryRefreshedAt      = now;
        uiTelemetryRecipeID         = selectedID;
        uiTelemetryRetrievalSources = retrievalSources;
        cachedCraftableByRecipe.Clear();
        cachedIngredients.Clear();
        cachedSolverValid   = false;
        cachedSolverStatsOK = false;
        cachedSolverChance  = 0f;

        if (!isLoaded)
        {
            cachedInventory    = default;
            cachedScripBalance = 0;
            return;
        }

        foreach (var recipe in Recipes)
            cachedCraftableByRecipe[recipe.RecipeID] = OmniCraftService.GetMaxCraftable(recipe.RecipeID);

        cachedScripBalance = ReadSkybuildersScrips();
        cachedInventory    = ReadInventory(selected?.ItemID ?? 0u);
        UpdateVoucherCount(DateTime.UtcNow);

        if (selected is { } active)
        {
            cachedIngredients = ReadRecipeIngredientStock(active.RecipeID);
            if (currentJobID == active.JobID &&
                cachedCraftableByRecipe.GetValueOrDefault(active.RecipeID) > 0 &&
                OmniCraftService.TryEvaluateRecipePreview(
                    (int)active.RecipeID,
                    CraftGoal.Best,
                    CraftHQMaterialPolicy.AutoMinimal,
                    OmniCraftService.Defaults.SpecialistPolicy,
                    out var chance,
                    out var statsOK))
            {
                cachedSolverValid   = true;
                cachedSolverStatsOK = statsOK;
                cachedSolverChance  = chance;
            }
        }
    }

    private void InvalidateUITelemetryCache() => uiTelemetryRefreshedAt = 0;

    private void DrawRecipeCatalogRail
    (
        Vector2           pos,
        Vector2           size,
        ref RecipeOption? selected,
        bool              isLoaded,
        uint              currentJobID
    )
    {
        OmniControls.DrawPanelBackground(pos, size, OmniTheme.Tokens.Surface);
        ImGui.SetCursorScreenPos(pos);
        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, pad);
        using var rail = ImRaii.Child(
            "##ishgardRecipeRail",
            size,
            false,
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar);
        if (!rail)
            return;

        var availW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var btnH = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var gap = OmniTheme.Scale(6f);

        var onlyLabel = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.OnlyCraftable");
        var onlyW = OmniControls.CompactButtonSize(onlyLabel).X;
        var searchW = MathF.Max(OmniTheme.Scale(80f), availW - onlyW - gap);
        OmniControls.InputTextWithHint(
            "##ishgardRailSearch",
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.SearchRecipe"),
            ref recipeSearch,
            128,
            searchW);
        ImGui.SameLine(0f, gap);
        if (OmniControls.SmallButton($"{onlyLabel}##ishOnlyCraft", config.OnlyCraftableRecipes, new Vector2(onlyW, btnH)))
        {
            config.OnlyCraftableRecipes = !config.OnlyCraftableRecipes;
            saveConfig();
        }

        OmniControls.VerticalGap(OmniTheme.Scale(6f));
        DrawJobFilterGrid(availW);
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        var listHeight = MathF.Max(1f, ImGui.GetContentRegionAvail().Y);
        using var list = ImRaii.Child("##ishgardRecipeCards", new Vector2(availW, listHeight), false);
        if (!list)
            return;

        var search = recipeSearch.Trim();
        var filtered = Recipes
            .Where(r =>
            {
                if (selectedJobFilter != 0 && r.JobID != selectedJobFilter)
                    return false;
                if (config.OnlyCraftableRecipes && cachedCraftableByRecipe.GetValueOrDefault(r.RecipeID) <= 0)
                    return false;
                if (search.Length > 0 &&
                    !r.ItemName.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                    !GetJobName(r.JobID).Contains(search, StringComparison.OrdinalIgnoreCase))
                    return false;
                return true;
            })
            .OrderByDescending(r => selectedJobFilter == 0 && currentJobID is >= 8 and <= 15 && r.JobID == currentJobID)
            .ThenByDescending(r => cachedCraftableByRecipe.GetValueOrDefault(r.RecipeID) > 0)
            .ThenByDescending(r => r.Level)
            .ThenByDescending(r => r.IsExpert)
            .ThenBy(r => r.JobID);

        var rowW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var lineH = ImGui.GetTextLineHeight();
        var lineGap = OmniTheme.Scale(2f);
        var iconSize = MathF.Round(MathF.Max(OmniTheme.Scale(32f), lineH * 2f + lineGap));
        var cardPadX = OmniTheme.Scale(7f);
        var cardPadY = OmniTheme.Scale(6f);
        var cardH = MathF.Ceiling(MathF.Max(iconSize, lineH * 2f + lineGap) + cardPadY * 2f);
        var hasAny = false;

        using (ImRaii.Disabled(running || startPending))
        {
            foreach (var recipe in filtered)
            {
                hasAny = true;
                var craftable = cachedCraftableByRecipe.GetValueOrDefault(recipe.RecipeID);
                var jobLevel = isLoaded ? LocalPlayerState.GetClassJobLevel(recipe.JobID, false) : (ushort)0;
                var levelOk = !isLoaded || jobLevel >= recipe.Level;
                var isSelected = config.SelectedRecipeID == recipe.RecipeID;

                var cardPos = ImGui.GetCursorScreenPos();
                var cardSize = new Vector2(rowW, cardH);
                var clicked = ImGui.InvisibleButton($"##ishCard_{recipe.RecipeID}", cardSize);
                var hovered = ImGui.IsItemHovered();
                var drawList = ImGui.GetWindowDrawList();

                OmniControls.DrawCardBackground(
                    cardPos,
                    cardSize,
                    active: isSelected,
                    hoverProgress: hovered ? 1f : 0f,
                    framedBorder: isSelected);

                var iconPos = new Vector2(cardPos.X + cardPadX, MathF.Round(cardPos.Y + (cardH - iconSize) * 0.5f));
                FramedGameIcon.Draw(drawList, recipe.IconID, iconPos, new Vector2(iconSize), dimmed: !levelOk, itemID: recipe.ItemID);

                var textX = iconPos.X + iconSize + OmniTheme.Scale(7f);
                var rightEdge = cardPos.X + rowW - cardPadX;
                var topY = MathF.Round(cardPos.Y + (cardH - (lineH * 2f + lineGap)) * 0.5f);
                var subY = MathF.Round(topY + lineH + lineGap);

                var cntText = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.CraftableShort"), craftable);
                var cntSize = OmniTextMeasurements.Measure(cntText);
                var cntPadX = OmniTheme.Scale(5f);
                var cntW = cntSize.X + cntPadX * 2f;
                var cntH = lineH + OmniTheme.Scale(2f);
                var cntPos = new Vector2(rightEdge - cntW, topY - OmniTheme.Scale(1f));
                var cntBg = craftable > 0
                    ? OmniTheme.Tokens.Success with { W = 0.16f }
                    : OmniTheme.Tokens.Error with { W = 0.14f };
                var cntFg = craftable > 0 ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Error;
                drawList.AddRectFilled(cntPos, cntPos + new Vector2(cntW, cntH), OmniTheme.Color(cntBg), OmniTheme.Scale(4f));
                drawList.AddText(new Vector2(cntPos.X + cntPadX, topY), OmniTheme.Color(cntFg), cntText);

                var maxNameW = MathF.Max(1f, cntPos.X - textX - OmniTheme.Scale(6f));
                var nameClipped = EllipsizeText(recipe.ItemName, maxNameW);
                var nameColor = levelOk ? OmniTheme.Tokens.Text : OmniTheme.Tokens.Text with { W = 0.45f };
                drawList.AddText(new Vector2(textX, topY), OmniTheme.Color(nameColor), nameClipped);

                var rewardText = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ScripRewardShort"), recipe.Rewards.HighScrips);
                if (recipe.Level == 80)
                    rewardText += " · " + OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.KupoBadge");
                var rewardSize = OmniTextMeasurements.Measure(rewardText);
                var rewardX = rightEdge - rewardSize.X;
                drawList.AddText(
                    new Vector2(rewardX, subY),
                    OmniTheme.Color(recipe.Level == 80 ? KupoAmberColor : ScripGoldColor),
                    rewardText);

                var subLeft = $"{GetJobName(recipe.JobID)} · {string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.LevelBadge"), recipe.Level)}" +
                              (recipe.IsExpert ? " " + OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ExpertRecipe") : string.Empty);
                var subLeftClipped = EllipsizeText(subLeft, MathF.Max(1f, rewardX - textX - OmniTheme.Scale(6f)));
                drawList.AddText(new Vector2(textX, subY), OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.56f }), subLeftClipped);

                if (hovered)
                {
                    OmniControls.HelpTooltip(() =>
                    {
                        ImGui.TextUnformatted(FormatRecipeWithJob(recipe));
                        var lvColor = levelOk ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Error;
                        using (ImRaii.PushColor(ImGuiCol.Text, lvColor))
                        {
                            ImGui.TextUnformatted($"{GetJobName(recipe.JobID)} Lv.{jobLevel} / {recipe.Level}");
                        }
                        ImGui.TextDisabled($"{recipe.Rewards.BaseRating}→{recipe.Rewards.BaseScrips} / {recipe.Rewards.MidRating}→{recipe.Rewards.MidScrips} / {recipe.Rewards.HighRating}→{recipe.Rewards.HighScrips}");
                    });
                }

                if (clicked && levelOk)
                {
                    config.SelectedRecipeID = recipe.RecipeID;
                    selected                = recipe;
                    saveConfig();
                    InvalidateUITelemetryCache();
                    TrySwitchToRecipeJobImmediate(recipe);
                }
            }
        }

        if (!hasAny)
            ImGui.TextDisabled(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.NoMatchingItems"));
    }

    private void DrawJobFilterGrid(float width)
    {
        var btnH = MathF.Max(OmniTheme.Scale(23f), ImGui.GetTextLineHeight() + OmniTheme.Scale(6f));
        using var cellPad = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(OmniTheme.Scale(2f), OmniTheme.Scale(2f)));
        using var table = ImRaii.Table("##ishgardJobGrid", 3, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoPadOuterX, new Vector2(width, 0f));
        if (!table)
            return;

        ImGui.TableNextColumn();
        var allLabel = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.AllJobs");
        if (OmniControls.SmallButton($"{allLabel}##jobF_0", selectedJobFilter == 0, new Vector2(ImGui.GetContentRegionAvail().X, btnH)))
            selectedJobFilter = 0;

        for (var i = 0; i < CraftJobIDs.Length; i++)
        {
            var jobID = CraftJobIDs[i];
            ImGui.TableNextColumn();
            var label = GetJobName(jobID);
            if (OmniControls.SmallButton($"{label}##jobF_{jobID}", selectedJobFilter == jobID, new Vector2(ImGui.GetContentRegionAvail().X, btnH)))
                selectedJobFilter = jobID;
        }
    }

    private void DrawStageConsole
    (
        Vector2       pos,
        Vector2       size,
        RecipeOption? selected,
        bool          isLoaded,
        uint          currentJobID,
        short         currentLevel,
        string?       prerequisiteFailure,
        string        runLabel,
        string        compactLabel,
        Vector2       buttonSize
    )
    {
        ImGui.SetCursorScreenPos(pos);
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var stage = ImRaii.Child("##ishgardStage", size, false, ImGuiWindowFlags.NoBackground);
        if (!stage)
            return;

        var stageW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var cardGap = OmniTheme.Scale(8f);
        var heroH = MeasureHeroCardHeight(buttonSize);
        var middleH = MeasureMiddleTelemetryHeight(stageW, selected);
        var minBottomH = MeasurePolicyAndDepsCardHeight(stageW);
        var bottomH = MathF.Ceiling(MathF.Max(minBottomH, size.Y - heroH - middleH - cardGap * 2f - OmniTheme.Scale(2f)));

        DrawHeroCard(stageW, heroH, selected, isLoaded, currentJobID, currentLevel, prerequisiteFailure, runLabel, compactLabel, buttonSize);
        OmniControls.VerticalGap(cardGap);

        DrawMiddleTelemetryRow(stageW, middleH, selected, isLoaded);
        OmniControls.VerticalGap(cardGap);

        DrawPolicyAndDependenciesCard(stageW, bottomH);
    }

    private static float MeasureHeroCardHeight(Vector2 buttonSize)
    {
        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        var lineH = ImGui.GetTextLineHeight();
        var topBlockH = MathF.Max(MathF.Max(OmniTheme.Scale(36f), buttonSize.Y), lineH * 2f + OmniTheme.Scale(4f));
        return MathF.Ceiling(pad.Y * 2f + topBlockH);
    }

    private void DrawHeroCard
    (
        float         width,
        float         cardH,
        RecipeOption? selected,
        bool          isLoaded,
        uint          currentJobID,
        short         currentLevel,
        string?       prerequisiteFailure,
        string        runLabel,
        string        compactLabel,
        Vector2       buttonSize
    )
    {
        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        var lineH = ImGui.GetTextLineHeight();
        var topBlockH = MathF.Max(1f, cardH - pad.Y * 2f);
        var cardPos = ImGui.GetCursorScreenPos();
        var cardSize = new Vector2(width, cardH);

        OmniControls.DrawPanelBackground(cardPos, cardSize, OmniTheme.Tokens.Surface);
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padScope = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, pad);
        using var child = ImRaii.Child(
            "##ishHeroCard",
            cardSize,
            false,
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar);
        if (!child)
            return;

        var innerW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var rowStart = ImGui.GetCursorScreenPos();
        var btnGap = OmniTheme.Scale(6f);
        var btnsW = buttonSize.X * 2f + btnGap;
        var leftW = MathF.Max(OmniTheme.Scale(160f), innerW - btnsW - OmniTheme.Scale(10f));
        var drawList = ImGui.GetWindowDrawList();

        var textX = rowStart.X;
        if (selected is { } active)
        {
            var iconSize = MathF.Round(OmniTheme.Scale(36f));
            var iconPos = new Vector2(rowStart.X, MathF.Round(rowStart.Y + (topBlockH - iconSize) * 0.5f));
            FramedGameIcon.Draw(drawList, active.IconID, iconPos, new Vector2(iconSize), itemID: active.ItemID);
            textX = iconPos.X + iconSize + OmniTheme.Scale(8f);
        }

        var maxTextW = MathF.Max(1f, rowStart.X + leftW - textX);
        var titleText = selected is { } s
            ? FormatRecipeWithJob(s)
            : OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.SelectRecipe");
        var subText = ResolveHeroSubtitle(selected, isLoaded, currentJobID, currentLevel, prerequisiteFailure, out var subColor);

        var titleY = MathF.Round(rowStart.Y + (topBlockH - (lineH * 2f + OmniTheme.Scale(3f))) * 0.5f);
        var subY = MathF.Round(titleY + lineH + OmniTheme.Scale(3f));
        drawList.AddText(new Vector2(textX, titleY), OmniTheme.Color(OmniTheme.Tokens.Text), EllipsizeText(titleText, maxTextW));
        drawList.AddText(new Vector2(textX, subY), OmniTheme.Color(subColor), EllipsizeText(subText, maxTextW));

        var btnY = MathF.Round(rowStart.Y + (topBlockH - buttonSize.Y) * 0.5f);
        var runBtnX = rowStart.X + innerW - btnsW;
        ImGui.SetCursorScreenPos(new Vector2(runBtnX, btnY));
        using (ImRaii.Disabled(!(running || startPending) && prerequisiteFailure is not null))
        {
            if (OmniControls.SmallButton($"{runLabel}##ishStageRun", running || startPending, buttonSize))
                ToggleProduction();
        }

        ImGui.SetCursorScreenPos(new Vector2(runBtnX + buttonSize.X + btnGap, btnY));
        if (OmniControls.SmallButton($"{compactLabel}##ishStageCompact", false, buttonSize))
            panelSize.ApplyCompact(true);
    }

    private string ResolveHeroSubtitle
    (
        RecipeOption? selected,
        bool          isLoaded,
        uint          currentJobID,
        short         currentLevel,
        string?       prerequisiteFailure,
        out Vector4   color
    )
    {
        if (prerequisiteFailure is not null)
        {
            color = OmniTheme.Tokens.Error;
            return PluginDependencies.DescribeFailure(prerequisiteFailure) ?? prerequisiteFailure;
        }

        if (!string.IsNullOrWhiteSpace(lastError))
        {
            color = OmniTheme.Tokens.Error;
            return string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.Error"), lastError);
        }

        if ((running || startPending) && !string.IsNullOrWhiteSpace(status))
        {
            color = OmniTheme.Tokens.Success;
            return status;
        }

        if (selected is null)
        {
            color = OmniTheme.Tokens.Text with { W = 0.72f };
            return OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.SelectRecipeHint");
        }

        var jobInfo = isLoaded
            ? string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.CurrentJob"), GetJobName(currentJobID), currentLevel)
            : OmniLoc.Get(this, "Feature.AutoIshgardRestoration.PlayerNotLoggedIn");
        if (!string.IsNullOrWhiteSpace(status))
        {
            color = OmniTheme.Tokens.Text with { W = 0.78f };
            return $"{jobInfo} · {status}";
        }

        var craftable = cachedCraftableByRecipe.GetValueOrDefault(selected.Value.RecipeID);
        color = craftable > 0 ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Warning;
        return $"{jobInfo} · {string.Format(CultureInfo.InvariantCulture, OmniLoc.Get("Feature.AutoCraft.CraftableCount"), craftable)}";
    }

    private bool HasMaterialsFooterLine =>
        (!string.IsNullOrEmpty(workshopFeedback) && Environment.TickCount64 < workshopFeedbackUntilMs) ||
        cachedSolverValid;

    private float MeasureMiddleTelemetryHeight(float stageWidth, RecipeOption? selected)
    {
        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        var lineH = ImGui.GetTextLineHeight();
        var spY = ImGui.GetStyle().ItemSpacing.Y;
        var headerH = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var rowH = MathF.Max(OmniTheme.Scale(22f), lineH + OmniTheme.Scale(6f));
        var cellPadY = ImGui.GetStyle().CellPadding.Y * 2f;
        var gap4 = MathF.Max(OmniTheme.Scale(4f), spY);
        var gap6 = MathF.Max(OmniTheme.Scale(6f), spY);
        var gap8 = MathF.Max(OmniTheme.Scale(8f), spY);

        var leftW = MathF.Floor((stageWidth - OmniTheme.Scale(8f)) * 0.48f);
        var matKey = (selected?.RecipeID ?? 0u, cachedIngredients.Count, HasMaterialsFooterLine, (int)MathF.Round(leftW));
        float leftNaturalH;
        if (cachedMaterialsCardKey == matKey && cachedMaterialsCardNaturalH > 0f)
        {
            leftNaturalH = cachedMaterialsCardNaturalH;
        }
        else
        {
            var matRows = Math.Max(1, cachedIngredients.Count);
            var tableHeaderH = headerH + cellPadY;
            var footerH = HasMaterialsFooterLine ? gap6 + lineH : 0f;
            leftNaturalH = pad.Y * 2f + headerH + gap6 + tableHeaderH + (rowH + cellPadY) * matRows + footerH + OmniTheme.Scale(4f);
        }

        var hasKupo = selected is null || selected.Value.Level == 80;
        var gaugeBlockH = lineH + spY + OmniTheme.Scale(8f);
        var tierBlockH = lineH + gap4 + (lineH * 2f + OmniTheme.Scale(12f));
        var kpiH = lineH * 2f + OmniTheme.Scale(14f);
        var rightNaturalH = pad.Y * 2f + headerH + gap6 + gaugeBlockH +
                            (hasKupo ? gap8 + gaugeBlockH : 0f) +
                            (selected is not null ? gap8 + tierBlockH : 0f) +
                            (cachedInventory.ItemCount > 0 ? gap6 + lineH : 0f) +
                            gap8 + kpiH;

        return MathF.Ceiling(MathF.Max(leftNaturalH, rightNaturalH));
    }

    private void DrawMiddleTelemetryRow(float width, float cardH, RecipeOption? selected, bool isLoaded)
    {
        var gap = OmniTheme.Scale(8f);
        var lineH = ImGui.GetTextLineHeight();
        var headerH = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var rowH = MathF.Max(OmniTheme.Scale(22f), lineH + OmniTheme.Scale(6f));
        var kpiH = lineH * 2f + OmniTheme.Scale(14f);

        var leftW = MathF.Floor((width - gap) * 0.48f);
        var rightW = MathF.Max(1f, width - gap - leftW);
        var rowPos = ImGui.GetCursorScreenPos();

        DrawMaterialsCard(rowPos, new Vector2(leftW, cardH), selected, isLoaded, headerH, rowH);
        DrawTelemetryCard(new Vector2(rowPos.X + leftW + gap, rowPos.Y), new Vector2(rightW, cardH), selected, headerH, kpiH);

        ImGui.SetCursorScreenPos(new Vector2(rowPos.X, rowPos.Y + cardH));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawMaterialsCard
    (
        Vector2       pos,
        Vector2       size,
        RecipeOption? selected,
        bool          isLoaded,
        float         headerH,
        float         rowH
    )
    {
        OmniControls.DrawPanelBackground(pos, size, OmniTheme.Tokens.Surface);
        ImGui.SetCursorScreenPos(pos);
        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padScope = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, pad);
        using var card = ImRaii.Child(
            "##ishMaterialsCard",
            size,
            false,
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar);
        if (!card)
            return;

        var innerW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var lineH = ImGui.GetTextLineHeight();
        var headPos = ImGui.GetCursorScreenPos();
        var btnGap = OmniTheme.Scale(4f);

        var hasRetrievable = isLoaded && selected is not null && cachedIngredients.Any(IsRetrievableIngredient);
        var hasUnstoredShortage = isLoaded && selected is not null && cachedIngredients.Any(static i => i.Owned + i.StoredTotal < i.Required);
        var showPush = hasUnstoredShortage && pushMaterialsToWorkshopCallback is not null && selected is not null;
        var showRetrieve = hasRetrievable && autoStoreService is not null;

        var rightBtnEdge = headPos.X + innerW;
        if (showPush && selected is { } activeRecipe)
        {
            var pushLabel = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.PushWorkshop");
            var pushW = OmniControls.CompactButtonSize(pushLabel).X;
            rightBtnEdge -= pushW;
            ImGui.SetCursorScreenPos(new Vector2(rightBtnEdge, headPos.Y));
            if (OmniControls.SmallButton($"{pushLabel}##ishPushWorkshop", false, new Vector2(pushW, headerH)))
                PushMissingMaterialsToWorkshop(activeRecipe);
            OmniControls.HelpTooltip(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.PushWorkshopHelp"));
            rightBtnEdge -= btnGap;
        }

        if (showRetrieve && autoStoreService is not null)
        {
            var retLabel = OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.RetrieveStorage");
            var retW = OmniControls.CompactButtonSize(retLabel).X;
            rightBtnEdge -= retW;
            ImGui.SetCursorScreenPos(new Vector2(rightBtnEdge, headPos.Y));
            var canRetrieve = !running && !startPending && autoStoreService.IsAvailable && !autoStoreService.IsBusy;
            using (ImRaii.Disabled(!canRetrieve))
            {
                if (OmniControls.SmallButton($"{retLabel}##ishRetrieveStorage", false, new Vector2(retW, headerH)))
                    RetrieveStoredMaterials();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                OmniControls.HelpTooltip(
                    !autoStoreService.IsAvailable
                        ? OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.RetrieveStorageUnavailable")
                        : OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.RetrieveStorageHelp"),
                    requireItemHover: false);
            }
            rightBtnEdge -= btnGap;
        }

        var maxTitleW = MathF.Max(1f, rightBtnEdge - headPos.X);
        var titleText = EllipsizeText(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.MaterialsTitle"), maxTitleW);
        ImGui.GetWindowDrawList().AddText(
            new Vector2(headPos.X, MathF.Round(headPos.Y + (headerH - lineH) * 0.5f)),
            OmniTheme.Color(OmniTheme.Tokens.Text),
            titleText);

        ImGui.SetCursorScreenPos(new Vector2(headPos.X, headPos.Y + headerH));
        ImGui.Dummy(Vector2.Zero);
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        var hasFeedback = !string.IsNullOrEmpty(workshopFeedback) && Environment.TickCount64 < workshopFeedbackUntilMs;
        var hasFooter = hasFeedback || cachedSolverValid;

        if (selected is null || cachedIngredients.Count == 0)
        {
            ImGui.TextDisabled(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.SelectRecipe"));
        }
        else
        {
            var colStockW = MathF.Max(
                OmniTextMeasurements.Measure(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ColStockNeed")).X,
                OmniTextMeasurements.Measure("9999 / 99").X);
            for (var i = 0; i < cachedIngredients.Count; i++)
                colStockW = MathF.Max(colStockW, OmniTextMeasurements.Measure(FormatIngredientStock(cachedIngredients[i])).X);
            colStockW += OmniTheme.Scale(14f);

            var colBatchW = MathF.Max(OmniTextMeasurements.Measure(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ColBatches")).X,
                OmniTextMeasurements.Measure("999").X) + OmniTheme.Scale(12f);

            using var table = ImRaii.Table(
                "##ishMaterialsTable",
                3,
                ImGuiTableFlags.RowBg | ImGuiTableFlags.NoPadOuterX,
                new Vector2(innerW, 0f));
            if (table)
            {
                ImGui.TableSetupColumn(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ColMaterial"), ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ColStockNeed"), ImGuiTableColumnFlags.WidthFixed, colStockW);
                ImGui.TableSetupColumn(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ColBatches"), ImGuiTableColumnFlags.WidthFixed, colBatchW);
                OmniControls.BeginTableHeaderRow();
                OmniControls.TableHeader(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ColMaterial"));
                OmniControls.TableHeader(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ColStockNeed"));
                OmniControls.TableHeader(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ColBatches"));

                var iconSz = MathF.Round(OmniTheme.Scale(18f));
                for (var i = 0; i < cachedIngredients.Count; i++)
                {
                    var ing = cachedIngredients[i];
                    var isBagShort = ing.Owned < ing.Required;
                    var isTotalShort = ing.Owned + ing.StoredTotal < ing.Required;
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowH);

                    ImGui.TableNextColumn();
                    var cellPos = ImGui.GetCursorScreenPos();
                    var cellW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
                    var drawList = ImGui.GetWindowDrawList();
                    var textX = cellPos.X;
                    if (ing.IconID != 0)
                    {
                        var icoPos = new Vector2(cellPos.X, MathF.Round(cellPos.Y + (rowH - iconSz) * 0.5f));
                        FramedGameIcon.Draw(drawList, ing.IconID, icoPos, new Vector2(iconSz), itemID: ing.ItemID);
                        textX = icoPos.X + iconSz + OmniTheme.Scale(5f);
                    }
                    var nameDisplay = EllipsizeText(ing.Name, MathF.Max(1f, cellPos.X + cellW - textX));
                    drawList.AddText(
                        new Vector2(textX, MathF.Round(cellPos.Y + (rowH - lineH) * 0.5f)),
                        OmniTheme.Color(OmniTheme.Tokens.Text),
                        nameDisplay);
                    ImGui.Dummy(new Vector2(cellW, rowH));
                    var nameClipped = !string.Equals(nameDisplay, ing.Name, StringComparison.Ordinal);
                    if ((nameClipped || ing.StoredTotal > 0) && ImGui.IsItemHovered())
                    {
                        OmniControls.HelpTooltip(() =>
                        {
                            ImGui.TextUnformatted(ing.Name);
                            if (ing.StoredTotal > 0)
                                ImGui.TextDisabled(FormatStorageBreakdown(ing, uiTelemetryRetrievalSources));
                        });
                    }

                    ImGui.TableNextColumn();
                    var stockColor = isTotalShort
                        ? OmniTheme.Tokens.Error
                        : isBagShort
                            ? OmniTheme.Tokens.Warning
                            : OmniTheme.Tokens.Text;
                    OmniControls.TableTextCentered(FormatIngredientStock(ing), rowH, stockColor);
                    if (ing.StoredTotal > 0 && ImGui.IsItemHovered())
                        OmniControls.HelpTooltip(FormatStorageBreakdown(ing, uiTelemetryRetrievalSources));

                    ImGui.TableNextColumn();
                    OmniControls.TableTextCentered(
                        ing.Batches.ToString(CultureInfo.InvariantCulture),
                        rowH,
                        ing.Batches > 0 ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Error);
                }
            }
        }

        if (hasFooter)
        {
            OmniControls.VerticalGap(OmniTheme.Scale(6f));
            if (hasFeedback)
            {
                ImGui.TextColored(OmniTheme.Tokens.Success, EllipsizeText(workshopFeedback, innerW));
            }
            else if (cachedSolverValid)
            {
                var solverText = cachedSolverStatsOK
                    ? string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.SolverChance"),
                        Math.Clamp((int)MathF.Round(cachedSolverChance * 100f), 0, 100))
                    : OmniLoc.Get("Feature.AutoCraft.PreviewStatsLow");
                var solverColor = !cachedSolverStatsOK
                    ? OmniTheme.Tokens.Error
                    : cachedSolverChance >= 0.90f
                        ? OmniTheme.Tokens.Success
                        : OmniTheme.Tokens.Warning;
                ImGui.TextColored(solverColor, EllipsizeText(solverText, innerW));
            }
        }

        cachedMaterialsCardKey      = (selected?.RecipeID ?? 0u, cachedIngredients.Count, hasFooter, (int)MathF.Round(size.X));
        cachedMaterialsCardNaturalH = MathF.Ceiling(ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + pad.Y + 1f);
    }

    private static bool IsCrystalItem(uint itemID) => itemID is >= 2 and <= 19;

    private static bool IsRetrievableIngredient(IngredientStockRow ing) =>
        ing.StoredTotal > 0 && (!IsCrystalItem(ing.ItemID) || ing.Owned < ing.Required * 20);

    private static string FormatIngredientStock(IngredientStockRow ing) =>
        ing.StoredTotal > 0
            ? $"{ing.Owned} (+{ing.StoredTotal}) / {ing.Required}"
            : $"{ing.Owned} / {ing.Required}";

    private static string FormatStorageBreakdown(IngredientStockRow ing, ItemInventoryLocation enabledSources)
    {
        var parts = new List<string>(4)
        {
            $"{OmniLoc.Get("ItemSearch.Location.Inventory")} {ing.Owned}"
        };
        if (enabledSources.HasFlag(ItemInventoryLocation.Saddlebag))
            parts.Add($"{OmniLoc.Get("ItemAtlas.Planner.Settings.RetrieveSaddlebag")} {ing.Saddlebag}");
        if (enabledSources.HasFlag(ItemInventoryLocation.Retainer))
            parts.Add($"{OmniLoc.Get("ItemAtlas.Planner.Settings.RetrieveRetainer")} {ing.Retainer}");
        if (enabledSources.HasFlag(ItemInventoryLocation.FreeCompanyChest))
            parts.Add($"{OmniLoc.Get("ItemAtlas.Planner.Settings.RetrieveFreeCompanyChest")} {ing.FreeCompanyChest}");
        return string.Join(" · ", parts);
    }

    private void RetrieveStoredMaterials()
    {
        if (autoStoreService is null || !autoStoreService.IsAvailable || autoStoreService.IsBusy || cachedIngredients.Count == 0)
            return;

        var enabledSources = GetEnabledRetrievalSources();
        if (enabledSources == ItemInventoryLocation.None)
            return;

        var requests = new List<AutoStoreItemRequest>();
        var distinctItems = 0;
        for (var i = 0; i < cachedIngredients.Count; i++)
        {
            var ing = cachedIngredients[i];
            if (!IsRetrievableIngredient(ing))
                continue;

            var remaining = IsCrystalItem(ing.ItemID)
                ? Math.Min(ing.StoredTotal, Math.Max(ing.Required, ing.Required * 20 - ing.Owned))
                : Math.Min(ing.StoredTotal, 999);
            if (remaining <= 0)
                continue;

            var addedForItem = false;
            if (remaining > 0 && enabledSources.HasFlag(ItemInventoryLocation.Saddlebag) && ing.Saddlebag > 0)
            {
                var take = Math.Min(remaining, ing.Saddlebag);
                requests.Add(new AutoStoreItemRequest(ing.ItemID, take) { Source = ItemInventoryLocation.Saddlebag });
                remaining -= take;
                addedForItem = true;
            }
            if (remaining > 0 && enabledSources.HasFlag(ItemInventoryLocation.Retainer) && ing.Retainer > 0)
            {
                var take = Math.Min(remaining, ing.Retainer);
                requests.Add(new AutoStoreItemRequest(ing.ItemID, take) { Source = ItemInventoryLocation.Retainer });
                remaining -= take;
                addedForItem = true;
            }
            if (remaining > 0 && enabledSources.HasFlag(ItemInventoryLocation.FreeCompanyChest) && ing.FreeCompanyChest > 0)
            {
                var take = Math.Min(remaining, ing.FreeCompanyChest);
                requests.Add(new AutoStoreItemRequest(ing.ItemID, take) { Source = ItemInventoryLocation.FreeCompanyChest });
                addedForItem = true;
            }

            if (addedForItem)
                distinctItems++;
        }

        if (requests.Count == 0)
            return;

        if (autoStoreService.RequestRetrieve(requests))
        {
            workshopFeedback = string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.RetrieveStorageStarted"),
                distinctItems);
            workshopFeedbackUntilMs = Environment.TickCount64 + 5_000;
            InvalidateUITelemetryCache();
        }
    }

    private void PushMissingMaterialsToWorkshop(RecipeOption selected)
    {
        if (pushMaterialsToWorkshopCallback is null || cachedIngredients.Count == 0)
            return;

        var workshopCanAutoRetrieve = autoStoreService is { IsAvailable: true };
        var missing = new List<(uint ItemID, int Quantity)>();
        for (var i = 0; i < cachedIngredients.Count; i++)
        {
            var ing = cachedIngredients[i];
            if (ing.Owned + ing.StoredTotal >= ing.Required)
                continue;

            // 工坊与本模块共用同一套补货来源设置：启用自动存取时交由工坊按配置先取货再补买，未启用时扣除已启用仓存以防重复买。
            var alreadyCovered = workshopCanAutoRetrieve ? ing.Owned : ing.Owned + ing.StoredTotal;
            var needQty = Math.Max(ing.Required - alreadyCovered, ing.Required * 10 - alreadyCovered);
            if (needQty > 0)
                missing.Add((ing.ItemID, needQty));
        }

        if (missing.Count == 0)
            return;

        var presetName = string.Format(
            CultureInfo.InvariantCulture,
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.WorkshopPresetName"),
            selected.ItemName);
        var queued = pushMaterialsToWorkshopCallback(missing, presetName);
        if (queued > 0)
        {
            workshopFeedback = string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.PushWorkshopDone"),
                queued);
            workshopFeedbackUntilMs = Environment.TickCount64 + 5_000;
        }
    }

    private void DrawTelemetryCard
    (
        Vector2       pos,
        Vector2       size,
        RecipeOption? selected,
        float         headerH,
        float         kpiH
    )
    {
        OmniControls.DrawPanelBackground(pos, size, OmniTheme.Tokens.Surface);
        ImGui.SetCursorScreenPos(pos);
        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padScope = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, pad);
        using var card = ImRaii.Child(
            "##ishTelemetryCard",
            size,
            false,
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar);
        if (!card)
            return;

        var innerW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var lineH = ImGui.GetTextLineHeight();
        var safeCap = selected is { } active ? GetEffectiveScripThreshold(active) : 9800;

        var headPos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddText(
            new Vector2(headPos.X, MathF.Round(headPos.Y + (headerH - lineH) * 0.5f)),
            OmniTheme.Color(OmniTheme.Tokens.Text),
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.TelemetryTitle"));

        var capText = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.SafeCapBadge"), safeCap);
        var capSize = OmniTextMeasurements.Measure(capText);
        var capPadX = OmniTheme.Scale(6f);
        var capW = capSize.X + capPadX * 2f;
        var capBoxPos = new Vector2(headPos.X + innerW - capW, MathF.Round(headPos.Y + (headerH - (lineH + OmniTheme.Scale(4f))) * 0.5f));
        drawList.AddRectFilled(capBoxPos, capBoxPos + new Vector2(capW, lineH + OmniTheme.Scale(4f)), OmniTheme.Color(OmniTheme.InputBackground), OmniTheme.Scale(4f));
        drawList.AddRect(capBoxPos, capBoxPos + new Vector2(capW, lineH + OmniTheme.Scale(4f)), OmniTheme.Color(OmniTheme.Tokens.Border), OmniTheme.Scale(4f));
        drawList.AddText(new Vector2(capBoxPos.X + capPadX, capBoxPos.Y + OmniTheme.Scale(2f)), OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.72f }), capText);

        ImGui.SetCursorScreenPos(new Vector2(headPos.X, headPos.Y + headerH));
        ImGui.Dummy(Vector2.Zero);
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        // 1. 天穹街振兴票叠加进度条
        var projected = Math.Min(SKYBUILDERS_SCRIP_CAP, (int)cachedScripBalance + cachedInventory.PendingScrips);
        var scripValText = string.Format(
            CultureInfo.InvariantCulture,
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ScripProjected"),
            cachedScripBalance,
            projected);
        DrawGaugeHeader(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ScripLabel"), scripValText, OmniTheme.Tokens.Text, innerW);
        DrawStackedScripBar(innerW, cachedScripBalance, projected, safeCap);

        // 2. 库啵好运票 10 格条（仅 80 级或未选配方时展示）
        if (selected is null || selected.Value.Level == 80)
        {
            OmniControls.VerticalGap(OmniTheme.Scale(8f));
            var kupoValText = FormatVoucherCount(voucherCount, voucherLimit);
            DrawGaugeHeader(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.KupoLabel"), kupoValText, KupoAmberColor, innerW);
            DrawKupoPipStrip(innerW, Math.Max(0, voucherCount));
        }

        // 3. 收藏价值档位与振兴票回报
        if (selected is { } activeRecipe)
        {
            OmniControls.VerticalGap(OmniTheme.Scale(8f));
            DrawRewardTierStrip(innerW, activeRecipe);
        }

        if (cachedInventory.ItemCount > 0)
        {
            OmniControls.VerticalGap(OmniTheme.Scale(6f));
            var pendingText = string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.PendingTurnIn"),
                cachedInventory.ItemCount,
                cachedInventory.PendingScrips);
            ImGui.TextColored(ScripGoldColor, EllipsizeText(pendingText, innerW));
        }

        // 4. 三列 KPI 块紧贴上方内容排列
        OmniControls.VerticalGap(OmniTheme.Scale(8f));
        var kpiStart = ImGui.GetCursorScreenPos();
        var kpiY = kpiStart.Y;
        var kpiGap = OmniTheme.Scale(6f);
        var kpiW = MathF.Floor(MathF.Max(1f, (innerW - kpiGap * 2f) / 3f));

        var bagColor = cachedInventory.FreeSlots <= MIN_FREE_SLOTS
            ? OmniTheme.Tokens.Error
            : cachedInventory.FreeSlots <= 10
                ? OmniTheme.Tokens.Warning
                : OmniTheme.Tokens.Text;
        DrawKpiTile(drawList, kpiStart, new Vector2(kpiW, kpiH),
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.KpiCrafted"),
            sessionCraftedCount.ToString(CultureInfo.InvariantCulture),
            OmniTheme.Tokens.Text);
        DrawKpiTile(drawList, new Vector2(kpiStart.X + kpiW + kpiGap, kpiY), new Vector2(kpiW, kpiH),
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.KpiScripsEarned"),
            $"+{sessionScripsEarned}",
            ScripGoldColor);
        DrawKpiTile(drawList, new Vector2(kpiStart.X + (kpiW + kpiGap) * 2f, kpiY), new Vector2(MathF.Max(1f, innerW - (kpiW + kpiGap) * 2f), kpiH),
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.KpiBagSlots"),
            $"{cachedInventory.FreeSlots} / {cachedInventory.TotalSlots}",
            bagColor);
        ImGui.Dummy(new Vector2(innerW, kpiH));
    }

    private static void DrawGaugeHeader(string label, string value, Vector4 valueColor, float width)
    {
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var lineH = ImGui.GetTextLineHeight();
        var valSize = OmniTextMeasurements.Measure(value);
        var valX = pos.X + MathF.Max(0f, width - valSize.X);
        var labelClipped = EllipsizeText(label, MathF.Max(1f, valX - pos.X - OmniTheme.Scale(8f)));

        drawList.AddText(pos, OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.72f }), labelClipped);
        drawList.AddText(new Vector2(valX, pos.Y), OmniTheme.Color(valueColor), value);
        ImGui.Dummy(new Vector2(width, lineH));
    }

    private static void DrawStackedScripBar(float width, uint current, int projected, int safeCap)
    {
        var trackH = OmniTheme.Scale(8f);
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var radius = trackH * 0.5f;

        drawList.AddRectFilled(pos, pos + new Vector2(width, trackH), OmniTheme.Color(OmniTheme.InputBackground), radius);
        var curRatio = Math.Clamp(current / (float)SKYBUILDERS_SCRIP_CAP, 0f, 1f);
        var projRatio = Math.Clamp(projected / (float)SKYBUILDERS_SCRIP_CAP, curRatio, 1f);
        var curW = width * curRatio;
        var projW = width * projRatio;

        if (projW > curW + 0.5f)
        {
            drawList.AddRectFilled(
                new Vector2(pos.X + curW, pos.Y),
                new Vector2(pos.X + projW, pos.Y + trackH),
                OmniTheme.Color(ScripGoldColor with { W = 0.34f }),
                radius);
        }

        if (curW > 0.5f)
        {
            drawList.AddRectFilled(pos, new Vector2(pos.X + curW, pos.Y + trackH), OmniTheme.Color(ScripGoldColor), radius);
        }

        var markerX = pos.X + width * Math.Clamp(safeCap / (float)SKYBUILDERS_SCRIP_CAP, 0f, 1f);
        drawList.AddLine(
            new Vector2(markerX, pos.Y),
            new Vector2(markerX, pos.Y + trackH),
            OmniTheme.Color(OmniTheme.Tokens.Success),
            OmniTheme.Scale(2f));
        drawList.AddRect(pos, pos + new Vector2(width, trackH), OmniTheme.Color(OmniTheme.Tokens.Border), radius, ImDrawFlags.RoundCornersAll, OmniTheme.BorderThickness());
        ImGui.Dummy(new Vector2(width, trackH));
    }

    private static void DrawKupoPipStrip(float width, int filledCount)
    {
        var pipH = OmniTheme.Scale(8f);
        var gap = OmniTheme.Scale(3f);
        var pipW = MathF.Floor(MathF.Max(1f, (width - gap * 9f) / 10f));
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var radius = OmniTheme.Scale(3f);

        for (var i = 0; i < 10; i++)
        {
            var x = pos.X + i * (pipW + gap);
            var w = i == 9 ? MathF.Max(1f, width - i * (pipW + gap)) : pipW;
            var filled = i < filledCount;
            var min = new Vector2(x, pos.Y);
            var max = new Vector2(x + w, pos.Y + pipH);
            drawList.AddRectFilled(min, max, OmniTheme.Color(filled ? KupoAmberColor : OmniTheme.InputBackground), radius);
            drawList.AddRect(min, max, OmniTheme.Color(filled ? KupoAmberColor with { W = 0.72f } : OmniTheme.Tokens.Border), radius);
        }

        ImGui.Dummy(new Vector2(width, pipH));
    }

    private static void DrawKpiTile(ImDrawListPtr drawList, Vector2 pos, Vector2 size, string label, string value, Vector4 valueColor)
    {
        var radius = OmniTheme.Scale(6f);
        var padX = OmniTheme.Scale(8f);
        var padY = OmniTheme.Scale(5f);
        var lineH = ImGui.GetTextLineHeight();
        drawList.AddRectFilled(pos, pos + size, OmniTheme.Color(OmniTheme.InputBackground), radius);
        drawList.AddRect(pos, pos + size, OmniTheme.Color(OmniTheme.Tokens.Border), radius);
        drawList.AddText(new Vector2(pos.X + padX, pos.Y + padY), OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.56f }), EllipsizeText(label, size.X - padX * 2f));
        drawList.AddText(new Vector2(pos.X + padX, pos.Y + padY + lineH + OmniTheme.Scale(2f)), OmniTheme.Color(valueColor), EllipsizeText(value, size.X - padX * 2f));
    }

    private void DrawRewardTierStrip(float width, RecipeOption recipe)
    {
        var lineH = ImGui.GetTextLineHeight();
        var drawList = ImGui.GetWindowDrawList();
        var labelPos = ImGui.GetCursorScreenPos();
        drawList.AddText(
            labelPos,
            OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.72f }),
            EllipsizeText(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.RewardTiersLabel"), width));
        ImGui.Dummy(new Vector2(width, lineH));
        OmniControls.VerticalGap(OmniTheme.Scale(4f));

        var tileH = lineH * 2f + OmniTheme.Scale(12f);
        var gap = OmniTheme.Scale(6f);
        var tileW = MathF.Floor(MathF.Max(1f, (width - gap * 2f) / 3f));
        var start = ImGui.GetCursorScreenPos();
        var rewards = recipe.Rewards;

        var baseLbl = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.RewardTierBase"), rewards.BaseRating);
        var midLbl = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.RewardTierMid"), rewards.MidRating);
        var highLbl = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.RewardTierHigh"), rewards.HighRating);
        var baseVal = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ScripRewardShort"), rewards.BaseScrips);
        var midVal = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ScripRewardShort"), rewards.MidScrips);
        var highVal = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ScripRewardShort"), rewards.HighScrips);
        if (recipe.Level == 80)
            highVal += " · " + OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.KupoBadge");

        DrawKpiTile(drawList, start, new Vector2(tileW, tileH), baseLbl, baseVal, OmniTheme.Tokens.Text with { W = 0.85f });
        DrawKpiTile(drawList, new Vector2(start.X + tileW + gap, start.Y), new Vector2(tileW, tileH), midLbl, midVal, ScripGoldColor);
        DrawKpiTile(drawList, new Vector2(start.X + (tileW + gap) * 2f, start.Y), new Vector2(MathF.Max(1f, width - (tileW + gap) * 2f), tileH),
            highLbl, highVal, recipe.Level == 80 ? KupoAmberColor : ScripGoldColor);

        ImGui.Dummy(new Vector2(width, tileH));
    }

    private float MeasurePolicyAndDepsCardHeight(float width)
    {
        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        var lineH = ImGui.GetTextLineHeight();
        var spY = ImGui.GetStyle().ItemSpacing.Y;
        var btnH = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var depH = PluginRequirementsTable.MeasureCollapsibleHeight("##ishgardRequiredPlugins", RequiredPlugins);
        var depsOpen = depH > ImGui.GetFrameHeightWithSpacing() + 1f;
        var hasError = !string.IsNullOrEmpty(scripCatalogError);
        var key = (config.AutoBuyScrips, depsOpen, hasError, (int)MathF.Round(width));

        if (cachedPolicyCardKey == key && cachedPolicyCardNaturalH > 0f)
            return cachedPolicyCardNaturalH;

        var gap6 = MathF.Max(OmniTheme.Scale(6f), spY);
        var gap8 = MathF.Max(OmniTheme.Scale(8f), spY);
        var extraBuyH = config.AutoBuyScrips
            ? gap8 + lineH + OmniTheme.Scale(8f) + btnH
            : 0f;
        var errH = !string.IsNullOrEmpty(scripCatalogError) ? lineH + spY : 0f;
        return MathF.Ceiling(pad.Y * 2f + lineH + gap6 + btnH + extraBuyH + errH + gap8 + depH + OmniTheme.Scale(4f));
    }

    private void DrawPolicyAndDependenciesCard(float width, float cardH)
    {
        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        var btnH = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var cardPos = ImGui.GetCursorScreenPos();
        var cardSize = new Vector2(width, cardH);

        OmniControls.DrawPanelBackground(cardPos, cardSize, OmniTheme.Tokens.Surface);
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padScope = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, pad);
        using var card = ImRaii.Child(
            "##ishPolicyCard",
            cardSize,
            false,
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!card)
            return;

        var innerW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        DrawGaugeHeader(
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ScripPolicyTitle"),
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ScripPolicyAutoHint"),
            OmniTheme.Tokens.Text with { W = 0.56f },
            innerW);
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        using (ImRaii.Disabled(running || startPending))
        {
            var segGap = OmniTheme.Scale(6f);
            var segW = MathF.Floor(MathF.Max(1f, (innerW - segGap) * 0.5f));
            if (OmniControls.SmallButton($"{OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.AutoStopScrips")}##ishModeStop", !config.AutoBuyScrips, new Vector2(segW, btnH)) && config.AutoBuyScrips)
            {
                config.AutoBuyScrips = false;
                saveConfig();
            }
            ImGui.SameLine(0f, segGap);
            if (OmniControls.SmallButton($"{OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.AutoBuyScrips")}##ishModeBuy", config.AutoBuyScrips, new Vector2(MathF.Max(1f, innerW - segW - segGap), btnH)) && !config.AutoBuyScrips)
            {
                config.AutoBuyScrips = true;
                saveConfig();
            }

            if (config.AutoBuyScrips)
            {
                OmniControls.VerticalGap(OmniTheme.Scale(8f));
                DrawDualProductPickers(innerW);
            }
        }

        if (!string.IsNullOrEmpty(scripCatalogError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Error))
                ImGui.TextWrapped(scripCatalogError);
        }

        OmniControls.VerticalGap(OmniTheme.Scale(8f));
        PluginRequirementsTable.DrawCollapsible("##ishgardRequiredPlugins", RequiredPlugins);

        var depAfterH = PluginRequirementsTable.MeasureCollapsibleHeight("##ishgardRequiredPlugins", RequiredPlugins);
        var depsOpenNow = depAfterH > ImGui.GetFrameHeightWithSpacing() + 1f;
        cachedPolicyCardKey      = (config.AutoBuyScrips, depsOpenNow, !string.IsNullOrEmpty(scripCatalogError), (int)MathF.Round(width));
        cachedPolicyCardNaturalH = MathF.Ceiling(ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + pad.Y + 1f);
    }

    private void DrawDualProductPickers(float width)
    {
        EnsureScripCatalog();
        var primary = GetSelectedScripProduct();
        var fallback = GetFallbackScripProduct();

        using var cellPad = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(OmniTheme.Scale(4f), OmniTheme.Scale(2f)));
        using var table = ImRaii.Table("##ishDualShopTable", 2, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoPadOuterX, new Vector2(width, 0f));
        if (!table)
            return;

        // 标签行与控件行拆分为两行，避免 ImGui RowTextBaseline 跨列错位。
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextDisabled(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.PurchaseItem"));
        ImGui.TableNextColumn();
        ImGui.TextDisabled(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.FallbackPurchaseItem"));

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        DrawProductCombo(
            "##ishgardPurchaseItem",
            "##scripProductSearch",
            "##scripProductResults",
            ref scripProductSearch,
            primary,
            allowNone: false,
            onSelect: product =>
            {
                config.ScripShopID = product?.ShopID ?? 0u;
                config.ScripItemID = product?.ItemID ?? 0u;
                saveConfig();
            });

        ImGui.TableNextColumn();
        DrawProductCombo(
            "##ishgardFallbackPurchaseItem",
            "##fallbackProductSearch",
            "##fallbackProductResults",
            ref fallbackProductSearch,
            fallback,
            allowNone: true,
            onSelect: product =>
            {
                config.FallbackScripShopID = product?.ShopID ?? 0u;
                config.FallbackScripItemID = product?.ItemID ?? 0u;
                saveConfig();
            });
    }

    private void DrawProductCombo
    (
        string                comboID,
        string                searchID,
        string                resultsID,
        ref string            searchText,
        ScripProduct?         selected,
        bool                  allowNone,
        Action<ScripProduct?> onSelect
    )
    {
        var popupHeight = MathF.Max(1f, MathF.Min(OmniTheme.Scale(340f), OmniWindowPlacement.GetWorkArea("###AutoIshgardRestorationWindow").Size.Y * 0.75f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(0f, popupHeight), new Vector2(float.MaxValue, popupHeight));
        var preview = selected is null
            ? OmniLoc.Get(this, allowNone ? "Feature.AutoIshgardRestoration.UI.FallbackNone" : "Feature.AutoIshgardRestoration.UI.SelectPurchaseItem")
            : string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ProductPrice"), selected.Name, selected.Price);

        if (!OmniControls.BeginCombo(comboID, preview, MathF.Max(1f, ImGui.GetContentRegionAvail().X)))
            return;

        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        var searchChanged = OmniControls.InputTextWithHint(
            searchID,
            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.SearchItem"),
            ref searchText,
            128,
            ImGui.GetContentRegionAvail().X);
        ImGui.Separator();

        var itemSelected = false;
        using (var results = ImRaii.Child(resultsID, new Vector2(0f, MathF.Max(1f, ImGui.GetContentRegionAvail().Y))))
        {
            if (results)
            {
                if (searchChanged) ImGui.SetScrollY(0f);
                var query = searchText.Trim();
                if (allowNone && query.Length == 0)
                {
                    if (OmniControls.RoundedSelectable(
                            OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.FallbackNone") + $"##{comboID}_none",
                            selected is null,
                            size: new Vector2(0f, OmniTheme.SmallButtonSize().Y)))
                    {
                        onSelect(null);
                        itemSelected = true;
                    }
                }

                var hasMatches = allowNone && query.Length == 0;
                foreach (var product in scripProducts)
                {
                    if (!product.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                        continue;
                    hasMatches = true;
                    var itemLabel = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ProductPrice"), product.Name, product.Price);
                    if (OmniControls.RoundedSelectable(
                            $"{itemLabel}##{comboID}_{product.ShopID}-{product.ItemID}",
                            selected == product,
                            size: new Vector2(0f, OmniTheme.SmallButtonSize().Y)))
                    {
                        onSelect(product);
                        itemSelected = true;
                    }
                }

                if (!hasMatches)
                    ImGui.TextDisabled(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.NoMatchingItems"));
            }
        }

        if (itemSelected) ImGui.CloseCurrentPopup();
        ImGui.EndCombo();
    }

    private static string EllipsizeText(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 1f)
            return string.Empty;
        if (OmniTextMeasurements.Measure(text).X <= maxWidth)
            return text;

        const string ELLIPSIS = "…";
        var ellipsisW = OmniTextMeasurements.Measure(ELLIPSIS).X;
        if (maxWidth <= ellipsisW)
            return ELLIPSIS;

        var lo = 0;
        var hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (OmniTextMeasurements.Measure(text[..mid]).X + ellipsisW <= maxWidth)
                lo = mid;
            else
                hi = mid - 1;
        }

        return lo > 0 ? $"{text[..lo]}{ELLIPSIS}" : ELLIPSIS;
    }

    private void OpenConfigurationWindow()
    {
        if (!windowOpen)
        {
            windowCollapsed     = false;
            panelSize.IsCompact = false;
        }
        windowOpen           = true;
        windowFocusRequested = true;
        InvalidateUITelemetryCache();
    }
}
