using System.Globalization;
using OmniToolbox.Game.Crafting;
using OmniToolbox.Game.Crafting.SirenCraft;
using OmniToolbox.UI;
using OmniToolbox.UI.Controls;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoCraft
{
    private const string PANEL_WINDOW_ID       = "###OmniAutoCraftPanel";
    private const float  PANEL_WIDTH           = 308f;
    private const long   CONSUMABLE_REFRESH_MS = 1_000;

    private bool                           panelCollapsed;
    private int                            panelBatchCount = 1;
    private uint                           lastPanelRecipeID;
    private long                           consumablesRefreshedAt;
    private List<CraftingConsumableOption> cachedFoods   = [];
    private List<CraftingConsumableOption> cachedPotions = [];

    public override bool DrawSettings()
    {
        var changed = false;

        if (PluginDependencies.GetAutomationPrerequisiteFailure(requireAutoRepair: true) is { } prereq)
        {
            ImGui.TextColored(OmniTheme.Tokens.Error, PluginDependencies.DescribeFailure(prereq) ?? prereq);
            OmniControls.VerticalGap(OmniTheme.Scale(6f));
        }

        var showPanelLabel = OmniLoc.Get(this, "Feature.AutoCraft.ShowPanel");
        var autoTakeoverLabel = OmniLoc.Get(this, "Feature.AutoCraft.AutoTakeover");

        using (var table = OmniControls.SettingsTable(
                   "##autoCraftToggleSettings",
                   [
                       OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(showPanelLabel), OmniControls.HelpIconSize()]),
                       OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(autoTakeoverLabel), OmniControls.HelpIconSize()])
                   ],
                   ["##acShowPanel", "##acAutoTakeover"],
                   flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
                   columnsPerRow: 2))
        {
            if (table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var showPanel = config.ShowRecipeNotePanel;
                if (OmniControls.CheckboxWithHelp(
                        $"{showPanelLabel}##autoCraftShowPanel",
                        ref showPanel,
                        OmniLoc.Get(this, "Feature.AutoCraft.ShowPanel.Help"),
                        showPanelLabel))
                {
                    config.ShowRecipeNotePanel = showPanel;
                    changed                    = true;
                }

                ImGui.TableNextColumn();
                var autoTakeover = config.AutoTakeoverManualCraft;
                if (OmniControls.CheckboxWithHelp(
                        $"{autoTakeoverLabel}##autoCraftTakeover",
                        ref autoTakeover,
                        OmniLoc.Get(this, "Feature.AutoCraft.AutoTakeover.Help"),
                        autoTakeoverLabel))
                {
                    config.AutoTakeoverManualCraft = autoTakeover;
                    if (IsEnabled)
                        OmniCraftService.SetManualTakeoverEnabled(autoTakeover);
                    changed = true;
                }
            }
        }

        OmniControls.VerticalGap(OmniTheme.Scale(6f));
        var twoPerRow = ImGui.GetContentRegionAvail().X >= OmniTheme.Scale(460f);
        changed |= DrawPolicySelectors("##settingsPolicyTable", twoPerRow);

        if (changed)
            SyncDefaults();

        return changed;
    }

    private void DrawCompanionPanel()
    {
        if (!IsEnabled || !config.ShowRecipeNotePanel || !DalamudServices.ClientState.IsLoggedIn)
            return;

        if (!OmniCraftService.TryReadSelectedRecipeNote(out var note))
            return;

        EnsureConsumableCache();

        if (note.RecipeID != 0 && note.RecipeID != lastPanelRecipeID)
        {
            lastPanelRecipeID = note.RecipeID;
            panelBatchCount   = Math.Max(1, Math.Min(panelBatchCount, Math.Max(1, note.MaxCraftable)));
        }

        using var font = Fonts.GetUIFont().Push();
        using var style = new OmniStyleScope();

        var viewport = ImGui.GetMainViewport();
        var panelW = OmniTheme.Scale(PANEL_WIDTH);
        var gap = OmniTheme.Scale(6f);
        var desiredX = viewport.Pos.X + note.AddonPos.X + note.AddonSize.X + gap;
        var desiredY = viewport.Pos.Y + note.AddonPos.Y;
        if (desiredX + panelW > viewport.WorkPos.X + viewport.WorkSize.X)
            desiredX = MathF.Max(viewport.WorkPos.X, viewport.Pos.X + note.AddonPos.X - panelW - gap);
        desiredY = Math.Clamp(desiredY, viewport.WorkPos.Y, MathF.Max(viewport.WorkPos.Y, viewport.WorkPos.Y + viewport.WorkSize.Y - OmniTheme.Scale(160f)));

        ImGui.SetNextWindowPos(new Vector2(MathF.Round(desiredX), MathF.Round(desiredY)), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(panelW, 0f), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground |
                    ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing;

        using var appearance = OmniWindowAppearance.BeginScope();
        if (!OmniWindowChrome.Begin(PANEL_WINDOW_ID, flags, panelCollapsed))
        {
            ImGui.End();
            return;
        }

        try
        {
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            var (framePos, frameSize) = OmniWindowChrome.GetFrameBounds(winPos, winSize, panelCollapsed);
            var chrome = OmniAutomationPanel.DrawChrome(
                framePos,
                frameSize,
                panelCollapsed,
                OmniLoc.Get(this, "Feature.AutoCraft.PanelTitle"),
                "##collapseAutoCraftPanel",
                "##closeAutoCraftPanel");

            if (chrome.CloseClicked)
            {
                config.ShowRecipeNotePanel = false;
                saveConfig();
                return;
            }

            if (chrome.ApplyCollapse(ref panelCollapsed) || panelCollapsed)
                return;

            var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
            var headerH = OmniTheme.Scale(34f);
            ImGui.SetCursorScreenPos(new Vector2(framePos.X + pad.X, framePos.Y + headerH + OmniTheme.Scale(6f)));
            ImGui.BeginGroup();
            ImGui.PushItemWidth(MathF.Max(1f, frameSize.X - pad.X * 2f));
            DrawCompanionPanelBody(note, frameSize.X - pad.X * 2f);
            ImGui.PopItemWidth();
            ImGui.EndGroup();
            ImGui.Dummy(new Vector2(0f, pad.Y));
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawCompanionPanelBody(SelectedRecipeNoteInfo note, float contentWidth)
    {
        var changed = false;
        var prereqFailure = PluginDependencies.GetAutomationPrerequisiteFailure(requireAutoRepair: true);

        if (prereqFailure is not null)
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + contentWidth);
            ImGui.TextColored(OmniTheme.Tokens.Error, PluginDependencies.DescribeFailure(prereqFailure) ?? prereqFailure);
            ImGui.PopTextWrapPos();
            OmniControls.VerticalGap(OmniTheme.Scale(4f));
        }

        var autoTakeoverLabel = OmniLoc.Get(this, "Feature.AutoCraft.AutoTakeover");
        var takeover = config.AutoTakeoverManualCraft;
        if (OmniControls.CheckboxWithHelp(
                $"{autoTakeoverLabel}##panelAutoTakeover",
                ref takeover,
                OmniLoc.Get(this, "Feature.AutoCraft.AutoTakeover.Help"),
                autoTakeoverLabel))
        {
            config.AutoTakeoverManualCraft = takeover;
            OmniCraftService.SetManualTakeoverEnabled(takeover);
            changed = true;
        }

        OmniControls.VerticalGap(OmniTheme.Scale(6f));
        ImGui.Separator();
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        var snapshot = OmniCraftService.GetSnapshot();
        if (note.RecipeID == 0)
        {
            ImGui.TextDisabled(OmniLoc.Get(this, "Feature.AutoCraft.NoRecipeSelected"));
        }
        else
        {
            DrawSelectedRecipeSection(note, snapshot, contentWidth, prereqFailure is not null);
        }

        OmniControls.VerticalGap(OmniTheme.Scale(6f));
        ImGui.Separator();
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        changed |= DrawPolicySelectors("##panelPolicyTable", twoPerRow: false);

        if (changed)
        {
            SyncDefaults();
            saveConfig();
        }

        DrawFooterStatus(snapshot, contentWidth);
    }

    private void DrawSelectedRecipeSection
    (
        SelectedRecipeNoteInfo note,
        OmniCraftSnapshot      snapshot,
        float                  contentWidth,
        bool                   prereqBlocked
    )
    {
        var iconSize = OmniTheme.Scale(28f);
        var startPos = ImGui.GetCursorScreenPos();
        if (note.IconID != 0)
        {
            ImGui.Dummy(new Vector2(iconSize, iconSize));
            FramedGameIcon.Draw(note.IconID, startPos, new Vector2(iconSize), itemID: note.ResultItemID);
            ImGui.SameLine(0f, OmniTheme.Scale(8f));
        }

        ImGui.BeginGroup();
        ImGui.TextUnformatted(string.IsNullOrEmpty(note.ItemName) ? $"#{note.RecipeID}" : note.ItemName);
        var subText = string.Format(
            CultureInfo.InvariantCulture,
            OmniLoc.Get(this, "Feature.AutoCraft.CraftableCount"),
            note.MaxCraftable);
        if (note.RequiresJobSwitch)
            subText = $"{subText} · {OmniLoc.Get(this, "Feature.AutoCraft.WillSwitchJob")}";
        ImGui.TextColored(
            note.MaxCraftable > 0 ? OmniTheme.Tokens.Text with { W = 0.72f } : OmniTheme.Tokens.Warning,
            subText);
        ImGui.EndGroup();

        var hasMissing = false;
        for (var i = 0; i < note.Ingredients.Length; i++)
        {
            if (note.Ingredients[i].Missing > 0)
            {
                hasMissing = true;
                break;
            }
        }

        if (hasMissing)
        {
            ImGui.TextColored(OmniTheme.Tokens.Warning, OmniLoc.Get(this, "Feature.AutoCraft.MissingMaterials"));
            for (var i = 0; i < note.Ingredients.Length; i++)
            {
                var ing = note.Ingredients[i];
                if (ing.Missing <= 0)
                    continue;
                ImGui.TextColored(
                    OmniTheme.Tokens.Warning with { W = 0.9f },
                    $"  - {ing.Name} (×{ing.Missing})");
            }
        }
        else if (!note.RequiresJobSwitch &&
                 OmniCraftService.TryEvaluateRecipePreview(
                     (int)note.RecipeID,
                     config.DefaultGoal,
                     config.HQMaterialPolicy,
                     config.SpecialistPolicy,
                     out var chance,
                     out var statsOK))
        {
            if (!statsOK)
            {
                ImGui.TextColored(OmniTheme.Tokens.Error, OmniLoc.Get(this, "Feature.AutoCraft.PreviewStatsLow"));
            }
            else
            {
                var pct = Math.Clamp((int)MathF.Round(chance * 100f), 0, 100);
                var color = pct >= 95 ? OmniTheme.Tokens.Success : (pct >= 70 ? OmniTheme.Tokens.Warning : OmniTheme.Tokens.Error);
                ImGui.TextColored(
                    color,
                    string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoCraft.PreviewChance"), pct));
            }
        }

        OmniControls.VerticalGap(OmniTheme.Scale(4f));

        var btnH = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        panelBatchCount = Math.Clamp(panelBatchCount, 1, 999);
        var gap = OmniTheme.Scale(6f);

        if (snapshot.IsBusy)
        {
            var stopLabel = OmniLoc.Get(this, "Feature.AutoCraft.CraftStop");
            using (ImRaii.Disabled(snapshot.IsStopping))
            {
                if (OmniControls.SmallButton($"{stopLabel}##panelCraftStop", true, new Vector2(contentWidth, btnH)))
                    OmniCraftService.RequestStop();
            }
        }
        else
        {
            var inputW = OmniTheme.Scale(74f);
            OmniControls.SteppedInputInt(
                "##panelCraftCount",
                ref panelBatchCount,
                inputW,
                minimum: 1,
                stepFast: 10,
                groupThousands: false);
            panelBatchCount = Math.Clamp(panelBatchCount, 1, 999);

            var startLabel = OmniLoc.Get(this, "Feature.AutoCraft.CraftStart");
            var allLabel = string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoCraft.CraftAll"),
                note.MaxCraftable);
            var remainW = MathF.Max(1f, contentWidth - inputW - gap * 2f);
            var startW = MathF.Floor(remainW * 0.48f);
            var allW = MathF.Max(1f, remainW - startW);

            ImGui.SameLine(0f, gap);
            using (ImRaii.Disabled(prereqBlocked || note.MaxCraftable <= 0))
            {
                if (OmniControls.SmallButton($"{startLabel}##panelCraftStart", true, new Vector2(startW, btnH)))
                    StartPanelCraft(note.RecipeID, Math.Min(panelBatchCount, Math.Max(1, note.MaxCraftable)));

                ImGui.SameLine(0f, gap);
                if (OmniControls.SmallButton($"{allLabel}##panelCraftAll", false, new Vector2(allW, btnH)))
                    StartPanelCraft(note.RecipeID, note.MaxCraftable);
            }
        }
    }

    private void StartPanelCraft(uint recipeID, int count)
    {
        lastStartError = string.Empty;
        if (!TryStart(new OmniCraftRequest
            {
                RecipeID = recipeID,
                Count    = Math.Max(1, count),
                Owner    = nameof(AutoCraft)
            }, out _, out var error))
        {
            lastStartError = error;
        }
    }

    private bool DrawPolicySelectors(string tableID, bool twoPerRow)
    {
        EnsureConsumableCache();
        var changed = false;

        var foodLabel = OmniLoc.Get(this, "Feature.AutoCraft.Food");
        var potionLabel = OmniLoc.Get(this, "Feature.AutoCraft.Potion");
        var goalLabel = OmniLoc.Get(this, "Feature.AutoCraft.Goal");
        var hqLabel = OmniLoc.Get(this, "Feature.AutoCraft.HQPolicy");
        var specLabel = OmniLoc.Get(this, "Feature.AutoCraft.Specialist");

        if (twoPerRow)
        {
            var leftLabelW = MathF.Max(
                OmniTextMeasurements.Measure(foodLabel).X,
                MathF.Max(OmniTextMeasurements.Measure(goalLabel).X, OmniTextMeasurements.Measure(specLabel).X)) + OmniTheme.Scale(8f);
            var rightLabelW = MathF.Max(
                OmniTextMeasurements.Measure(potionLabel).X,
                OmniTextMeasurements.Measure(hqLabel).X) + OmniTheme.Scale(8f);
            var pairGap = OmniTheme.Scale(14f);

            using var table = ImRaii.Table(
                tableID,
                5,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
            if (!table)
                return false;

            ImGui.TableSetupColumn("##acLabelL", ImGuiTableColumnFlags.WidthFixed, leftLabelW);
            ImGui.TableSetupColumn("##acCtrlL", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("##acMidGap", ImGuiTableColumnFlags.WidthFixed, pairGap);
            ImGui.TableSetupColumn("##acLabelR", ImGuiTableColumnFlags.WidthFixed, rightLabelW);
            ImGui.TableSetupColumn("##acCtrlR", ImGuiTableColumnFlags.WidthStretch, 1f);

            // 第一行：食物使用 | 药品使用
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(foodLabel);
            ImGui.TableNextColumn();
            changed |= DrawConsumableCombo("##acFoodCombo", cachedFoods, isPotion: false);
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(potionLabel);
            ImGui.TableNextColumn();
            changed |= DrawConsumableCombo("##acPotionCombo", cachedPotions, isPotion: true);

            // 第二行：品质目标 | HQ 垫料策略
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(goalLabel);
            ImGui.TableNextColumn();
            changed |= DrawGoalCombo();
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(hqLabel);
            ImGui.TableNextColumn();
            changed |= DrawHQPolicyCombo();

            // 第三行：专家之证
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(specLabel);
            ImGui.TableNextColumn();
            changed |= DrawSpecialistCombo();
            return changed;
        }

        var labelW = MathF.Max(
            MathF.Max(OmniTextMeasurements.Measure(foodLabel).X, OmniTextMeasurements.Measure(potionLabel).X),
            MathF.Max(
                OmniTextMeasurements.Measure(goalLabel).X,
                MathF.Max(OmniTextMeasurements.Measure(hqLabel).X, OmniTextMeasurements.Measure(specLabel).X))) + OmniTheme.Scale(8f);

        using (var table = ImRaii.Table(
                   tableID,
                   2,
                   ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            if (!table)
                return false;

            ImGui.TableSetupColumn("##acLabel", ImGuiTableColumnFlags.WidthFixed, labelW);
            ImGui.TableSetupColumn("##acControl", ImGuiTableColumnFlags.WidthStretch, 1f);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(foodLabel);
            ImGui.TableNextColumn();
            changed |= DrawConsumableCombo("##acFoodCombo", cachedFoods, isPotion: false);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(potionLabel);
            ImGui.TableNextColumn();
            changed |= DrawConsumableCombo("##acPotionCombo", cachedPotions, isPotion: true);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(goalLabel);
            ImGui.TableNextColumn();
            changed |= DrawGoalCombo();

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(hqLabel);
            ImGui.TableNextColumn();
            changed |= DrawHQPolicyCombo();

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(specLabel);
            ImGui.TableNextColumn();
            changed |= DrawSpecialistCombo();
        }

        return changed;
    }

    private bool DrawGoalCombo()
    {
        var changed = false;
        if (OmniControls.BeginCombo("##acGoalCombo", GetGoalLabel(config.DefaultGoal), ImGui.GetContentRegionAvail().X))
        {
            foreach (var g in new[] { CraftGoal.Best, CraftGoal.Top, CraftGoal.Finish })
            {
                var selected = config.DefaultGoal == g;
                if (ImGui.Selectable(GetGoalLabel(g), selected) && !selected)
                {
                    config.DefaultGoal = g;
                    changed            = true;
                }
            }

            ImGui.EndCombo();
        }

        return changed;
    }

    private bool DrawHQPolicyCombo()
    {
        var changed = false;
        if (OmniControls.BeginCombo("##acHQPolicyCombo", GetHQPolicyLabel(config.HQMaterialPolicy), ImGui.GetContentRegionAvail().X))
        {
            foreach (var p in new[] { CraftHQMaterialPolicy.AutoMinimal, CraftHQMaterialPolicy.PreferNQ, CraftHQMaterialPolicy.MaximizeHQ })
            {
                var selected = config.HQMaterialPolicy == p;
                if (ImGui.Selectable(GetHQPolicyLabel(p), selected) && !selected)
                {
                    config.HQMaterialPolicy = p;
                    changed                 = true;
                }
            }

            ImGui.EndCombo();
        }

        return changed;
    }

    private bool DrawSpecialistCombo()
    {
        var changed = false;
        if (OmniControls.BeginCombo("##acSpecCombo", GetSpecialistLabel(config.SpecialistPolicy), ImGui.GetContentRegionAvail().X))
        {
            foreach (var s in new[] { CraftSpecialistPolicy.ExpertOnly, CraftSpecialistPolicy.Always, CraftSpecialistPolicy.Never })
            {
                var selected = config.SpecialistPolicy == s;
                if (ImGui.Selectable(GetSpecialistLabel(s), selected) && !selected)
                {
                    config.SpecialistPolicy = s;
                    changed                 = true;
                }
            }

            ImGui.EndCombo();
        }

        return changed;
    }

    private bool DrawConsumableCombo
    (
        string                         id,
        List<CraftingConsumableOption> options,
        bool                           isPotion
    )
    {
        var currentID = isPotion ? config.PotionItemID : config.FoodItemID;
        var currentHQ = isPotion ? config.PotionIsHQ : config.FoodIsHQ;
        var noneLabel = OmniLoc.Get(this, "Feature.AutoCraft.ConsumableNone");
        var preview = noneLabel;
        if (currentID > 0)
        {
            var matched = false;
            for (var i = 0; i < options.Count; i++)
            {
                if (options[i].ItemID == currentID && options[i].IsHQ == currentHQ)
                {
                    preview = FormatConsumableOption(options[i]);
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                var name = OmniCraftService.GetItemName(currentID);
                preview = $"{(currentHQ ? "[HQ] " : string.Empty)}{(string.IsNullOrEmpty(name) ? $"#{currentID}" : name)} (0)";
            }
        }

        var changed = false;
        if (OmniControls.BeginCombo(id, preview, ImGui.GetContentRegionAvail().X))
        {
            var noneSelected = currentID == 0;
            if (ImGui.Selectable(noneLabel, noneSelected) && !noneSelected)
            {
                if (isPotion) config.PotionItemID = 0;
                else config.FoodItemID            = 0;
                changed                           = true;
            }

            for (var i = 0; i < options.Count; i++)
            {
                var opt = options[i];
                var selected = currentID == opt.ItemID && currentHQ == opt.IsHQ;
                if (ImGui.Selectable($"{FormatConsumableOption(opt)}##cons_{opt.ItemID}_{opt.IsHQ}", selected) && !selected)
                {
                    if (isPotion)
                    {
                        config.PotionItemID = opt.ItemID;
                        config.PotionIsHQ   = opt.IsHQ;
                    }
                    else
                    {
                        config.FoodItemID = opt.ItemID;
                        config.FoodIsHQ   = opt.IsHQ;
                    }

                    changed = true;
                }
            }

            ImGui.EndCombo();
        }

        return changed;
    }

    private void DrawFooterStatus(OmniCraftSnapshot snapshot, float contentWidth)
    {
        if (snapshot.IsBusy)
        {
            OmniControls.VerticalGap(OmniTheme.Scale(6f));
            ImGui.Separator();
            OmniControls.VerticalGap(OmniTheme.Scale(4f));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + contentWidth);
            ImGui.TextColored(OmniTheme.ControlAccent, FormatAutomationState());
            ImGui.PopTextWrapPos();
            return;
        }

        if (!string.IsNullOrEmpty(lastStartError))
        {
            OmniControls.VerticalGap(OmniTheme.Scale(6f));
            ImGui.Separator();
            OmniControls.VerticalGap(OmniTheme.Scale(4f));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + contentWidth);
            ImGui.TextColored(
                OmniTheme.Tokens.Error,
                PluginDependencies.DescribeFailure(lastStartError) ?? lastStartError);
            ImGui.PopTextWrapPos();
            return;
        }

        if (lastSessionResult is not { } result)
            return;

        OmniControls.VerticalGap(OmniTheme.Scale(6f));
        ImGui.Separator();
        OmniControls.VerticalGap(OmniTheme.Scale(4f));
        var seconds = result.ElapsedMs / 1000.0;
        var color = result.Outcome switch
        {
            OmniCraftSessionOutcome.Succeeded => OmniTheme.Tokens.Success,
            OmniCraftSessionOutcome.Failed    => OmniTheme.Tokens.Error,
            _                                 => OmniTheme.Tokens.Warning
        };
        var line = string.IsNullOrEmpty(result.ErrorCode)
            ? string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoCraft.ResultSummary"),
                result.ItemName,
                seconds,
                result.ProducedTotal,
                result.ProducedHQ,
                result.ProducedNQ)
            : string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoCraft.ResultFailed"),
                result.ItemName,
                seconds,
                PluginDependencies.DescribeFailure(result.ErrorCode) ?? result.ErrorCode);

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + contentWidth);
        ImGui.TextColored(color, line);
        ImGui.PopTextWrapPos();
    }

    private void EnsureConsumableCache()
    {
        var now = Environment.TickCount64;
        if (now - consumablesRefreshedAt < CONSUMABLE_REFRESH_MS)
            return;
        consumablesRefreshedAt = now;
        cachedFoods            = OmniCraftService.ListInventoryCraftingConsumables(isPotion: false);
        cachedPotions          = OmniCraftService.ListInventoryCraftingConsumables(isPotion: true);
    }

    private static string FormatConsumableOption(CraftingConsumableOption opt) =>
        $"{(opt.IsHQ ? "[HQ] " : string.Empty)}{opt.Name} ({opt.Count})";

    private string GetGoalLabel(CraftGoal goal) => goal switch
    {
        CraftGoal.Top    => OmniLoc.Get(this, "Feature.AutoCraft.Goal.Top"),
        CraftGoal.Finish => OmniLoc.Get(this, "Feature.AutoCraft.Goal.Finish"),
        _                => OmniLoc.Get(this, "Feature.AutoCraft.Goal.Best")
    };

    private string GetHQPolicyLabel(CraftHQMaterialPolicy policy) => policy switch
    {
        CraftHQMaterialPolicy.PreferNQ   => OmniLoc.Get(this, "Feature.AutoCraft.HQPolicy.PreferNQ"),
        CraftHQMaterialPolicy.MaximizeHQ => OmniLoc.Get(this, "Feature.AutoCraft.HQPolicy.MaximizeHQ"),
        _                                => OmniLoc.Get(this, "Feature.AutoCraft.HQPolicy.AutoMinimal")
    };

    private string GetSpecialistLabel(CraftSpecialistPolicy policy) => policy switch
    {
        CraftSpecialistPolicy.Always => OmniLoc.Get(this, "Feature.AutoCraft.Specialist.Always"),
        CraftSpecialistPolicy.Never  => OmniLoc.Get(this, "Feature.AutoCraft.Specialist.Never"),
        _                            => OmniLoc.Get(this, "Feature.AutoCraft.Specialist.ExpertOnly")
    };
}
