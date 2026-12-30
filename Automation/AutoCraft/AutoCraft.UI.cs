using System.Globalization;
using Dalamud.Game.Text;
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
    private const float  PANEL_WIDTH           = 288f;
    private const long   CONSUMABLE_REFRESH_MS = 1_000;

    private static readonly string HQSymbol = ((char)SeIconChar.HighQuality).ToString();

    private static readonly CraftGoal[]             GoalValues       = [CraftGoal.Best, CraftGoal.Top, CraftGoal.Finish];
    private static readonly CraftSpecialistPolicy[] SpecialistValues = [CraftSpecialistPolicy.ExpertOnly, CraftSpecialistPolicy.Always, CraftSpecialistPolicy.Never];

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
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Error))
                ImGui.TextUnformatted(PluginDependencies.DescribeFailure(prereq) ?? prereq);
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
        var twoPerRow = ImGui.GetContentRegionAvail().X >= MeasureDualColumnBreakpoint();
        changed |= DrawPolicySelectors("##settingsPolicyTable", twoPerRow, compact: false);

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
        var pad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
        var panelW = MathF.Max(OmniTheme.Scale(PANEL_WIDTH), MeasureMinimumCompanionWidth(note) + pad.X * 2f);
        var gap = OmniTheme.Scale(6f);
        var desiredX = viewport.Pos.X + note.AddonPos.X + note.AddonSize.X + gap;
        var desiredY = viewport.Pos.Y + note.AddonPos.Y;
        if (desiredX + panelW > viewport.WorkPos.X + viewport.WorkSize.X)
            desiredX = MathF.Max(viewport.WorkPos.X, viewport.Pos.X + note.AddonPos.X - panelW - gap);
        desiredY = Math.Clamp(
            desiredY,
            viewport.WorkPos.Y,
            MathF.Max(viewport.WorkPos.Y, viewport.WorkPos.Y + viewport.WorkSize.Y - OmniTheme.Scale(160f)));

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
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Error))
                ImGui.TextUnformatted(PluginDependencies.DescribeFailure(prereqFailure) ?? prereqFailure);
            ImGui.PopTextWrapPos();
            OmniControls.VerticalGap(OmniTheme.Scale(4f));
        }

        var snapshot = OmniCraftService.GetSnapshot();
        if (note.RecipeID == 0)
        {
            ImGui.TextDisabled(OmniLoc.Get(this, "Feature.AutoCraft.NoRecipeSelected"));
        }
        else
        {
            DrawRecipeHeader(note, snapshot, contentWidth);
        }

        OmniControls.VerticalGap(OmniTheme.Scale(4f));
        var autoTakeoverLabel = OmniLoc.Get(this, "Feature.AutoCraft.AutoTakeover");
        var takeover = config.AutoTakeoverManualCraft;
        if (DrawToggleRow(
                "##panelAutoTakeover",
                autoTakeoverLabel,
                OmniLoc.Get(this, "Feature.AutoCraft.AutoTakeover.Help"),
                ref takeover,
                contentWidth))
        {
            config.AutoTakeoverManualCraft = takeover;
            OmniCraftService.SetManualTakeoverEnabled(takeover);
            changed = true;
        }

        if (note.RecipeID != 0)
        {
            OmniControls.VerticalGap(OmniTheme.Scale(4f));
            DrawActionDeck(note, snapshot, contentWidth, prereqFailure is not null);
        }

        OmniControls.VerticalGap(OmniTheme.Scale(6f));
        ImGui.Separator();
        OmniControls.VerticalGap(OmniTheme.Scale(4f));

        // 策略设置折叠栏统一收纳食物、药品、品质目标与能工巧匠图纸。
        var strategyLabel = OmniLoc.Get(this, "Feature.AutoCraft.StrategySection");
        if (OmniControls.CollapsingHeader($"{strategyLabel}##acStrategyDrawer"))
        {
            OmniControls.VerticalGap(OmniTheme.Scale(4f));
            changed |= DrawPolicySelectors("##panelPolicyTable", twoPerRow: false, compact: true);
        }

        if (changed)
        {
            SyncDefaults();
            saveConfig();
        }

        DrawConditionalStatus(snapshot, contentWidth);
    }

    private void DrawRecipeHeader
    (
        SelectedRecipeNoteInfo note,
        OmniCraftSnapshot      snapshot,
        float                  contentWidth
    )
    {
        var iconSize = OmniTheme.Scale(30f);
        var gap = OmniTheme.Scale(8f);
        var startPos = ImGui.GetCursorScreenPos();
        var textWidth = contentWidth;
        if (note.IconID != 0)
        {
            ImGui.Dummy(new Vector2(iconSize, iconSize));
            FramedGameIcon.Draw(note.IconID, startPos, new Vector2(iconSize), itemID: note.ResultItemID);
            ImGui.SameLine(0f, gap);
            textWidth = MathF.Max(1f, contentWidth - iconSize - gap);
        }

        ImGui.BeginGroup();
        var title = string.IsNullOrEmpty(note.ItemName) ? $"#{note.RecipeID}" : note.ItemName;
        DrawSingleLineClippedText(title, textWidth, OmniTheme.Tokens.Text);

        if (snapshot.IsBusy)
        {
            DrawSingleLineClippedText(FormatAutomationState(), textWidth, OmniTheme.ControlAccent);
        }
        else
        {
            var subText = string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoCraft.CraftableCount"),
                note.MaxCraftable);
            var subColor = note.MaxCraftable > 0
                ? OmniTheme.Tokens.Text with { W = 0.72f }
                : OmniTheme.Tokens.Warning;

            if (note.RequiresJobSwitch)
            {
                subText = $"{subText} · {OmniLoc.Get(this, "Feature.AutoCraft.WillSwitchJob")}";
            }
            else if (note.MaxCraftable > 0 &&
                     OmniCraftService.TryEvaluateRecipePreview(
                         (int)note.RecipeID,
                         config.DefaultGoal,
                         CraftHQMaterialPolicy.AutoMinimal,
                         config.SpecialistPolicy,
                         out var chance,
                         out var statsOK))
            {
                if (!statsOK)
                {
                    subText  = OmniLoc.Get(this, "Feature.AutoCraft.PreviewStatsLow");
                    subColor = OmniTheme.Tokens.Error;
                }
                else
                {
                    var pct = Math.Clamp((int)MathF.Round(chance * 100f), 0, 100);
                    subText  = $"{subText} · {pct}%";
                    subColor = pct >= 95 ? OmniTheme.Tokens.Success : (pct >= 70 ? OmniTheme.Tokens.Warning : OmniTheme.Tokens.Error);
                }
            }

            DrawSingleLineClippedText(subText, textWidth, subColor);
        }

        ImGui.EndGroup();
    }

    private void DrawActionDeck
    (
        SelectedRecipeNoteInfo note,
        OmniCraftSnapshot      snapshot,
        float                  contentWidth,
        bool                   prereqBlocked
    )
    {
        var btnH = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var gap = OmniTheme.Scale(6f);

        if (snapshot.IsBusy)
        {
            if (!snapshot.IsManualTakeover && snapshot.TargetCount > 1)
            {
                var ratio = Math.Clamp(snapshot.CompletedCount / (float)snapshot.TargetCount, 0f, 1f);
                DrawSlimProgressBar(contentWidth, ratio);
                OmniControls.VerticalGap(OmniTheme.Scale(4f));
            }

            var stopLabel = OmniLoc.Get(this, "Feature.AutoCraft.CraftStop");
            using (ImRaii.Disabled(snapshot.IsStopping))
            {
                if (OmniControls.SmallButton($"{stopLabel}##panelCraftStop", true, new Vector2(contentWidth, btnH)))
                    OmniCraftService.RequestStop();
            }

            return;
        }

        panelBatchCount = Math.Clamp(panelBatchCount, 1, 999);
        var inputW = OmniTheme.Scale(52f);
        var steppedTotalW = inputW + (btnH + gap) * 2f;
        OmniControls.SteppedInputInt(
            "##panelCraftCount",
            ref panelBatchCount,
            inputW,
            minimum: 1,
            maximum: 999,
            stepFast: 10,
            groupThousands: false);
        panelBatchCount = Math.Clamp(panelBatchCount, 1, 999);

        var allLabel = string.Format(
            CultureInfo.InvariantCulture,
            OmniLoc.Get(this, "Feature.AutoCraft.CraftAll"),
            note.MaxCraftable);
        var allW = MathF.Max(OmniControls.CompactButtonSize(allLabel).X, contentWidth - steppedTotalW - gap);

        ImGui.SameLine(0f, gap);
        using (ImRaii.Disabled(prereqBlocked || note.MaxCraftable <= 0))
        {
            if (OmniControls.SmallButton($"{allLabel}##panelCraftAll", false, new Vector2(allW, btnH)))
                StartPanelCraft(note.RecipeID, note.MaxCraftable);

            var startLabel = OmniLoc.Get(this, "Feature.AutoCraft.CraftStart");
            var primaryH = MathF.Max(btnH, OmniTheme.Scale(30f));
            if (OmniControls.SmallButton($"{startLabel}##panelCraftStart", true, new Vector2(contentWidth, primaryH)))
                StartPanelCraft(note.RecipeID, Math.Min(panelBatchCount, Math.Max(1, note.MaxCraftable)));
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

    private float MeasureMinimumCompanionWidth(SelectedRecipeNoteInfo note)
    {
        var btnH = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var gap = OmniTheme.Scale(6f);
        var steppedTotalW = OmniTheme.Scale(52f) + (btnH + gap) * 2f;
        var allLabel = string.Format(
            CultureInfo.InvariantCulture,
            OmniLoc.Get(this, "Feature.AutoCraft.CraftAll"),
            note.MaxCraftable);
        var actionRowW = steppedTotalW + gap + OmniControls.CompactButtonSize(allLabel).X;

        var takeoverW = OmniTextMeasurements.Measure(OmniLoc.Get(this, "Feature.AutoCraft.AutoTakeover")).X +
                        OmniTheme.Scale(4f) + OmniControls.HelpIconSize().X +
                        OmniTheme.Scale(12f) + OmniTheme.Scale(34f);

        var labelW = MeasurePolicyLabelWidth(
            OmniLoc.Get(this, "Feature.AutoCraft.Food"),
            OmniLoc.Get(this, "Feature.AutoCraft.Potion"),
            OmniLoc.Get(this, "Feature.AutoCraft.Goal"),
            OmniLoc.Get(this, "Feature.AutoCraft.Specialist"));
        var minSegW = MathF.Max(
            MeasureSegmentedMinWidth(GetGoalShortLabels()),
            MeasureSegmentedMinWidth(GetSpecialistShortLabels()));
        var policyRowW = labelW + MathF.Max(OmniTheme.Scale(148f), minSegW);

        return MathF.Max(MathF.Max(actionRowW, takeoverW), policyRowW);
    }

    private float MeasureDualColumnBreakpoint()
    {
        var leftLabelW = MeasurePolicyLabelWidth(
            OmniLoc.Get(this, "Feature.AutoCraft.Food"),
            OmniLoc.Get(this, "Feature.AutoCraft.Goal"));
        var rightLabelW = MeasurePolicyLabelWidth(
            OmniLoc.Get(this, "Feature.AutoCraft.Potion"),
            OmniLoc.Get(this, "Feature.AutoCraft.Specialist"));
        var minCtrlW = MathF.Max(
            OmniTheme.Scale(168f),
            MathF.Max(
                MeasureSegmentedMinWidth(GetGoalShortLabels()),
                MeasureSegmentedMinWidth(GetSpecialistShortLabels())));
        return leftLabelW + rightLabelW + OmniTheme.Scale(14f) + minCtrlW * 2f + ImGui.GetStyle().CellPadding.X * 8f;
    }

    private static float MeasurePolicyLabelWidth(params string[] labels)
    {
        var maxTextW = 0f;
        for (var i = 0; i < labels.Length; i++)
            maxTextW = MathF.Max(maxTextW, OmniTextMeasurements.Measure(labels[i]).X);

        return maxTextW + OmniTheme.Scale(4f) + OmniControls.HelpIconSize().X + OmniTheme.Scale(8f);
    }

    private static float MeasureSegmentedMinWidth(ReadOnlySpan<string> labels)
    {
        var maxItemW = 0f;
        for (var i = 0; i < labels.Length; i++)
            maxItemW = MathF.Max(maxItemW, OmniTextMeasurements.Measure(labels[i]).X);

        return (maxItemW + OmniTheme.Scale(12f)) * labels.Length + OmniTheme.Scale(8f);
    }

    private static void DrawPolicyLabelWithHelp(string label, string helpText)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.SameLine(0f, OmniTheme.Scale(4f));
        OmniControls.HelpIcon(helpText, referenceText: label);
    }

    private bool DrawPolicySelectors(string tableID, bool twoPerRow, bool compact)
    {
        EnsureConsumableCache();
        var changed = false;

        var foodLabel = OmniLoc.Get(this, "Feature.AutoCraft.Food");
        var foodHelp = OmniLoc.Get(this, "Feature.AutoCraft.Food.Help");
        var potionLabel = OmniLoc.Get(this, "Feature.AutoCraft.Potion");
        var potionHelp = OmniLoc.Get(this, "Feature.AutoCraft.Potion.Help");
        var goalLabel = OmniLoc.Get(this, "Feature.AutoCraft.Goal");
        var goalHelp = OmniLoc.Get(this, "Feature.AutoCraft.Goal.Help");
        var specLabel = OmniLoc.Get(this, "Feature.AutoCraft.Specialist");
        var specHelp = OmniLoc.Get(this, "Feature.AutoCraft.Specialist.Help");

        if (twoPerRow)
        {
            var leftLabelW = MeasurePolicyLabelWidth(foodLabel, goalLabel);
            var rightLabelW = MeasurePolicyLabelWidth(potionLabel, specLabel);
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

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawPolicyLabelWithHelp(foodLabel, foodHelp);
            ImGui.TableNextColumn();
            changed |= DrawConsumablePicker("##acFoodPicker", cachedFoods, isPotion: false);
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            DrawPolicyLabelWithHelp(potionLabel, potionHelp);
            ImGui.TableNextColumn();
            changed |= DrawConsumablePicker("##acPotionPicker", cachedPotions, isPotion: true);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawPolicyLabelWithHelp(goalLabel, goalHelp);
            ImGui.TableNextColumn();
            changed |= DrawGoalSegmented("##acGoalSeg", compact);
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            DrawPolicyLabelWithHelp(specLabel, specHelp);
            ImGui.TableNextColumn();
            changed |= DrawSpecialistSegmented("##acSpecSeg", compact);
            return changed;
        }

        var labelW = MeasurePolicyLabelWidth(foodLabel, potionLabel, goalLabel, specLabel);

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
            DrawPolicyLabelWithHelp(foodLabel, foodHelp);
            ImGui.TableNextColumn();
            changed |= DrawConsumablePicker("##acFoodPicker", cachedFoods, isPotion: false);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawPolicyLabelWithHelp(potionLabel, potionHelp);
            ImGui.TableNextColumn();
            changed |= DrawConsumablePicker("##acPotionPicker", cachedPotions, isPotion: true);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawPolicyLabelWithHelp(goalLabel, goalHelp);
            ImGui.TableNextColumn();
            changed |= DrawGoalSegmented("##acGoalSeg", compact);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawPolicyLabelWithHelp(specLabel, specHelp);
            ImGui.TableNextColumn();
            changed |= DrawSpecialistSegmented("##acSpecSeg", compact);
        }

        return changed;
    }

    private bool DrawGoalSegmented(string id, bool compact)
    {
        var availW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var fullLabels = new[]
        {
            OmniLoc.Get(this, "Feature.AutoCraft.Goal.Best"),
            OmniLoc.Get(this, "Feature.AutoCraft.Goal.Top"),
            OmniLoc.Get(this, "Feature.AutoCraft.Goal.Finish")
        };
        var labels = !compact && availW >= MeasureSegmentedMinWidth(fullLabels)
            ? fullLabels
            : GetGoalShortLabels();

        var current = config.DefaultGoal;
        if (!DrawSegmentedControl(id, GoalValues, labels, ref current, availW))
            return false;

        config.DefaultGoal = current;
        return true;
    }

    private bool DrawSpecialistSegmented(string id, bool compact)
    {
        var availW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var fullLabels = new[]
        {
            OmniLoc.Get(this, "Feature.AutoCraft.Specialist.ExpertOnly"),
            OmniLoc.Get(this, "Feature.AutoCraft.Specialist.Always"),
            OmniLoc.Get(this, "Feature.AutoCraft.Specialist.Never")
        };
        var labels = !compact && availW >= MeasureSegmentedMinWidth(fullLabels)
            ? fullLabels
            : GetSpecialistShortLabels();

        var current = config.SpecialistPolicy;
        if (!DrawSegmentedControl(id, SpecialistValues, labels, ref current, availW))
            return false;

        config.SpecialistPolicy = current;
        return true;
    }

    private static bool DrawSegmentedControl<T>
    (
        string               id,
        ReadOnlySpan<T>      values,
        ReadOnlySpan<string> labels,
        ref T                current,
        float                width
    ) where T : struct, Enum
    {
        var count = values.Length;
        if (count == 0)
            return false;

        var height = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(MathF.Max(1f, width), height);
        var drawList = ImGui.GetWindowDrawList();
        var radius = OmniTheme.Scale(OmniTheme.Tokens.ButtonRadius);
        var border = OmniTheme.BorderThickness();
        var inset = OmniTheme.Scale(2f);
        var segGap = OmniTheme.Scale(2f);

        drawList.AddRectFilled(
            pos,
            pos + size,
            OmniTheme.Color(OmniTheme.InputBackground),
            radius,
            ImDrawFlags.RoundCornersAll);
        drawList.AddRect(
            pos,
            pos + size,
            OmniTheme.Color(OmniTheme.Tokens.Border),
            radius,
            ImDrawFlags.RoundCornersAll,
            border);

        var innerW = MathF.Max(1f, size.X - inset * 2f - segGap * (count - 1));
        var segW = innerW / count;
        var segH = MathF.Max(1f, size.Y - inset * 2f);
        var innerRadius = MathF.Max(1f, radius - inset * 0.5f);

        var changed = false;
        using var scope = ImRaii.PushId(id);
        for (var i = 0; i < count; i++)
        {
            var segMin = new Vector2(pos.X + inset + i * (segW + segGap), pos.Y + inset);
            var segMax = new Vector2(
                i == count - 1 ? pos.X + size.X - inset : segMin.X + segW,
                segMin.Y + segH);
            var segSize = segMax - segMin;

            ImGui.SetCursorScreenPos(segMin);
            var clicked = ImGui.InvisibleButton($"##seg_{i}", segSize);
            var hovered = ImGui.IsItemHovered();
            var active = ImGui.IsItemActive();
            var selected = EqualityComparer<T>.Default.Equals(current, values[i]);

            if (selected)
            {
                drawList.AddRectFilled(
                    segMin,
                    segMax,
                    OmniTheme.Color(OmniTheme.SelectedButtonFill),
                    innerRadius,
                    ImDrawFlags.RoundCornersAll);
                drawList.AddRect(
                    segMin,
                    segMax,
                    OmniTheme.Color(OmniTheme.SelectedBorderColor),
                    innerRadius,
                    ImDrawFlags.RoundCornersAll,
                    border);
            }
            else if (active || hovered)
            {
                drawList.AddRectFilled(
                    segMin,
                    segMax,
                    OmniTheme.Color(active ? OmniTheme.ActiveBackground : OmniTheme.HoverBackground),
                    innerRadius,
                    ImDrawFlags.RoundCornersAll);
            }

            var text = labels[i];
            var textSize = OmniTextMeasurements.Measure(text);
            var textPos = new Vector2(
                segMin.X + MathF.Max(0f, (segSize.X - textSize.X) * 0.5f),
                segMin.Y + MathF.Max(0f, (segSize.Y - textSize.Y) * 0.5f));
            var textColor = selected
                ? OmniTheme.Tokens.Text
                : OmniTheme.Tokens.Text with { W = hovered ? 0.95f : 0.72f };
            drawList.PushClipRect(segMin, segMax, true);
            drawList.AddText(textPos, OmniTheme.Color(textColor), text);
            drawList.PopClipRect();

            if (clicked && !selected)
            {
                current = values[i];
                changed = true;
            }
        }

        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(size);
        return changed;
    }

    private static bool DrawToggleRow
    (
        string   id,
        string   label,
        string   helpText,
        ref bool value,
        float    contentWidth
    )
    {
        var switchW = OmniTheme.Scale(34f);
        var switchH = OmniTheme.Scale(18f);
        var rowH = MathF.Max(ImGui.GetFrameHeight(), switchH);
        var rowPos = ImGui.GetCursorScreenPos();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.SameLine(0f, OmniTheme.Scale(4f));
        OmniControls.HelpIcon(helpText, referenceText: label);

        var switchPos = new Vector2(
            rowPos.X + MathF.Max(0f, contentWidth - switchW),
            rowPos.Y);
        ImGui.SetCursorScreenPos(switchPos);
        var clicked = ImGui.InvisibleButton(id, new Vector2(switchW, rowH));
        var hovered = ImGui.IsItemHovered();
        if (clicked)
            value = !value;

        var drawList = ImGui.GetWindowDrawList();
        var trackPos = new Vector2(switchPos.X, rowPos.Y + MathF.Max(0f, (rowH - switchH) * 0.5f));
        var radius = switchH * 0.5f;
        var trackColor = value
            ? OmniTheme.ControlAccent with { W = hovered ? 0.92f : 0.80f }
            : (hovered ? OmniTheme.HoverBackground : OmniTheme.InputBackground);
        var borderColor = value ? OmniTheme.SelectedBorderColor : OmniTheme.Tokens.Border;

        drawList.AddRectFilled(
            trackPos,
            trackPos + new Vector2(switchW, switchH),
            OmniTheme.Color(trackColor),
            radius,
            ImDrawFlags.RoundCornersAll);
        drawList.AddRect(
            trackPos,
            trackPos + new Vector2(switchW, switchH),
            OmniTheme.Color(borderColor),
            radius,
            ImDrawFlags.RoundCornersAll,
            OmniTheme.BorderThickness());

        var knobPad = OmniTheme.Scale(2.5f);
        var knobR = MathF.Max(2f, (switchH - knobPad * 2f) * 0.5f);
        var knobCenterX = value ? trackPos.X + switchW - knobPad - knobR : trackPos.X + knobPad + knobR;
        var knobColor = value ? Vector4.One : OmniTheme.Tokens.Text with { W = 0.72f };
        drawList.AddCircleFilled(
            new Vector2(knobCenterX, trackPos.Y + switchH * 0.5f),
            knobR,
            OmniTheme.Color(knobColor));

        return clicked;
    }

    private bool DrawConsumablePicker
    (
        string                         id,
        List<CraftingConsumableOption> options,
        bool                           isPotion
    )
    {
        var currentID = isPotion ? config.PotionItemID : config.FoodItemID;
        var currentHQ = isPotion ? config.PotionIsHQ : config.FoodIsHQ;
        var noneLabel = OmniLoc.Get(this, "Feature.AutoCraft.ConsumableNone");

        uint previewIconID = 0;
        var previewName = noneLabel;
        var previewCount = -1;
        var previewIsHQ = false;

        if (currentID > 0)
        {
            previewIsHQ = currentHQ;
            var matched = false;
            for (var i = 0; i < options.Count; i++)
            {
                if (options[i].ItemID == currentID && options[i].IsHQ == currentHQ)
                {
                    previewIconID = options[i].IconID;
                    previewName   = options[i].Name;
                    previewCount  = options[i].Count;
                    matched       = true;
                    break;
                }
            }

            if (!matched)
            {
                previewIconID = OmniCraftService.GetItemIconID(currentID);
                var name = OmniCraftService.GetItemName(currentID);
                previewName  = string.IsNullOrEmpty(name) ? $"#{currentID}" : name;
                previewCount = 0;
            }
        }

        var width = MathF.Max(OmniTheme.Scale(116f), ImGui.GetContentRegionAvail().X);
        var height = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, height);
        var popupID = $"{id}_popup";
        var popupOpen = ImGui.IsPopupOpen(popupID);

        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();

        var drawList = ImGui.GetWindowDrawList();
        var radius = OmniTheme.Scale(OmniTheme.Tokens.ButtonRadius);
        var fill = active
            ? OmniTheme.ActiveBackground
            : hovered || popupOpen
                ? OmniTheme.HoverBackground
                : OmniTheme.InputBackground;
        var borderColor = popupOpen ? OmniTheme.SelectedBorderColor : OmniTheme.Tokens.Border;

        drawList.AddRectFilled(pos, pos + size, OmniTheme.Color(fill), radius, ImDrawFlags.RoundCornersAll);
        drawList.AddRect(pos, pos + size, OmniTheme.Color(borderColor), radius, ImDrawFlags.RoundCornersAll, OmniTheme.BorderThickness());

        var padX = OmniTheme.Scale(6f);
        var arrowAreaW = OmniTheme.Scale(16f);
        var rightCursor = pos.X + size.X - arrowAreaW;
        var leftCursor = pos.X + padX;
        var centerY = pos.Y + size.Y * 0.5f;

        if (previewIconID != 0)
        {
            var iconSize = MathF.Min(OmniTheme.Scale(20f), size.Y - OmniTheme.Scale(4f));
            var iconPos = new Vector2(leftCursor, centerY - iconSize * 0.5f);
            FramedGameIcon.Draw(drawList, previewIconID, iconPos, new Vector2(iconSize), itemHQ: previewIsHQ, itemID: currentID);
            leftCursor += iconSize + OmniTheme.Scale(6f);
        }

        if (previewCount >= 0)
        {
            var countText = previewCount.ToString(CultureInfo.InvariantCulture);
            var countSize = OmniTextMeasurements.Measure(countText);
            var countX = rightCursor - countSize.X - OmniTheme.Scale(4f);
            var countColor = previewCount > 0 ? OmniTheme.Tokens.Text with { W = 0.68f } : OmniTheme.Tokens.Warning;
            drawList.AddText(new Vector2(countX, centerY - countSize.Y * 0.5f), OmniTheme.Color(countColor), countText);
            rightCursor = countX - OmniTheme.Scale(6f);
        }

        var hqGap = OmniTheme.Scale(2f);
        var hqSize = previewIsHQ ? OmniTextMeasurements.Measure(HQSymbol) : Vector2.Zero;
        var maxNameW = MathF.Max(1f, rightCursor - leftCursor - (previewIsHQ ? hqSize.X + hqGap : 0f));
        var displayName = EllipsizeText(previewName, maxNameW);
        var nameSize = OmniTextMeasurements.Measure(displayName);
        var nameColor = currentID == 0 ? OmniTheme.Tokens.Text with { W = 0.78f } : OmniTheme.Tokens.Text;
        drawList.AddText(new Vector2(leftCursor, centerY - nameSize.Y * 0.5f), OmniTheme.Color(nameColor), displayName);

        if (previewIsHQ)
        {
            var hqX = leftCursor + nameSize.X + hqGap;
            drawList.AddText(new Vector2(hqX, centerY - hqSize.Y * 0.5f), OmniTheme.Color(OmniTheme.Tokens.Warning), HQSymbol);
        }

        // 下拉指示三角与 OmniControls.Combo 保持一致。
        var triCenter = new Vector2(pos.X + size.X - arrowAreaW * 0.5f, centerY);
        var triHalf = OmniTheme.Scale(3.5f);
        var triColor = OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.72f });
        drawList.AddTriangleFilled(
            new Vector2(triCenter.X - triHalf, triCenter.Y - triHalf * 0.5f),
            new Vector2(triCenter.X + triHalf, triCenter.Y - triHalf * 0.5f),
            new Vector2(triCenter.X, triCenter.Y + triHalf * 0.75f),
            triColor);

        if (clicked)
            ImGui.OpenPopup(popupID);

        var changed = false;
        var popupPad = Vector2.Max(OmniTheme.Scale(OmniTheme.Tokens.WindowPadding), new Vector2(OmniTheme.Scale(6f)));
        var popupMinW = MathF.Max(width, OmniTheme.Scale(236f));
        var maxPopupH = OmniTheme.Scale(248f);
        var viewport = ImGui.GetMainViewport();
        var popupX = Math.Clamp(pos.X, viewport.WorkPos.X, MathF.Max(viewport.WorkPos.X, viewport.WorkPos.X + viewport.WorkSize.X - popupMinW));
        var belowY = pos.Y + size.Y + OmniTheme.Scale(3f);
        var popupY = belowY + maxPopupH > viewport.WorkPos.Y + viewport.WorkSize.Y
            ? MathF.Max(viewport.WorkPos.Y, pos.Y - MathF.Min(maxPopupH, OmniTheme.Scale(180f)))
            : belowY;

        ImGui.SetNextWindowPos(new Vector2(MathF.Round(popupX), MathF.Round(popupY)), ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(new Vector2(popupMinW, 0f), new Vector2(MathF.Max(popupMinW, OmniTheme.Scale(340f)), maxPopupH));

        using var popupStyles = ImRaii.PushStyle(ImGuiStyleVar.PopupRounding, radius)
            .Push(ImGuiStyleVar.PopupBorderSize, OmniTheme.BorderThickness())
            .Push(ImGuiStyleVar.WindowPadding, popupPad);
        var popupBg = Vector4.Lerp(OmniTheme.Tokens.Background, OmniTheme.Tokens.Surface, OmniTheme.Tokens.Surface.W) with { W = 1f };
        using var popupColors = ImRaii.PushColor(ImGuiCol.PopupBg, popupBg)
            .Push(ImGuiCol.Border, OmniTheme.Tokens.Border)
            .Push(ImGuiCol.BorderShadow, Vector4.Zero);

        using var popup = ImRaii.Popup(popupID);
        if (!popup)
            return false;

        var rowW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var noneSelected = currentID == 0;
        if (OmniControls.RoundedSelectable($"{noneLabel}##cons_none", noneSelected, ImGuiSelectableFlags.None, new Vector2(rowW, 0f), false))
        {
            if (!noneSelected)
            {
                if (isPotion) config.PotionItemID = 0;
                else config.FoodItemID            = 0;
                changed                           = true;
            }

            ImGui.CloseCurrentPopup();
        }

        if (options.Count > 0)
            ImGui.Separator();

        var itemIconSize = OmniTheme.Scale(26f);
        var rowPadX = OmniTheme.Scale(6f);
        var rowPadY = OmniTheme.Scale(4f);
        var lineH = ImGui.GetTextLineHeight();

        for (var i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            var selected = currentID == opt.ItemID && currentHQ == opt.IsHQ;
            var hasStats = !string.IsNullOrEmpty(opt.StatSummary);
            var rowH = hasStats
                ? MathF.Max(itemIconSize + rowPadY * 2f, lineH * 2f + OmniTheme.Scale(2f) + rowPadY * 2f)
                : MathF.Max(itemIconSize + rowPadY * 2f, height);

            var rowPos = ImGui.GetCursorScreenPos();
            var rowSize = new Vector2(rowW, rowH);
            var rowClicked = ImGui.InvisibleButton($"##cons_{opt.ItemID}_{opt.IsHQ}", rowSize);
            var rowHovered = ImGui.IsItemHovered();
            var pDraw = ImGui.GetWindowDrawList();

            if (selected)
            {
                pDraw.AddRectFilled(rowPos, rowPos + rowSize, OmniTheme.Color(OmniTheme.SelectedButtonFill), radius * 0.75f);
                pDraw.AddRect(rowPos, rowPos + rowSize, OmniTheme.Color(OmniTheme.SelectedBorderColor), radius * 0.75f, ImDrawFlags.RoundCornersAll, OmniTheme.BorderThickness());
            }
            else if (rowHovered)
            {
                pDraw.AddRectFilled(rowPos, rowPos + rowSize, OmniTheme.Color(OmniTheme.HoverBackground), radius * 0.75f);
            }

            var rowCenterY = rowPos.Y + rowH * 0.5f;
            var optIconPos = new Vector2(rowPos.X + rowPadX, rowCenterY - itemIconSize * 0.5f);
            if (opt.IconID != 0)
                FramedGameIcon.Draw(pDraw, opt.IconID, optIconPos, new Vector2(itemIconSize), itemHQ: opt.IsHQ, itemID: opt.ItemID);

            var optCountText = $"×{opt.Count}";
            var optCountSize = OmniTextMeasurements.Measure(optCountText);
            var optCountX = rowPos.X + rowW - rowPadX - optCountSize.X;
            pDraw.AddText(
                new Vector2(optCountX, rowCenterY - optCountSize.Y * 0.5f),
                OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.74f }),
                optCountText);

            var textX = optIconPos.X + itemIconSize + OmniTheme.Scale(7f);
            var optHQSize = opt.IsHQ ? OmniTextMeasurements.Measure(HQSymbol) : Vector2.Zero;
            var maxOptNameW = MathF.Max(1f, optCountX - textX - OmniTheme.Scale(6f) - (opt.IsHQ ? optHQSize.X + hqGap : 0f));
            var optDisplayName = EllipsizeText(opt.Name, maxOptNameW);
            var optNameSize = OmniTextMeasurements.Measure(optDisplayName);

            var titleY = hasStats
                ? rowPos.Y + rowPadY
                : rowCenterY - optNameSize.Y * 0.5f;
            pDraw.AddText(new Vector2(textX, titleY), OmniTheme.Color(OmniTheme.Tokens.Text), optDisplayName);

            if (opt.IsHQ)
            {
                pDraw.AddText(
                    new Vector2(textX + optNameSize.X + hqGap, titleY + (optNameSize.Y - optHQSize.Y) * 0.5f),
                    OmniTheme.Color(OmniTheme.Tokens.Warning),
                    HQSymbol);
            }

            if (hasStats)
            {
                var statMaxW = MathF.Max(1f, optCountX - textX - OmniTheme.Scale(6f));
                var statText = EllipsizeText(opt.StatSummary, statMaxW);
                pDraw.AddText(
                    new Vector2(textX, titleY + lineH + OmniTheme.Scale(1f)),
                    OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.62f }),
                    statText);
            }

            if (rowClicked)
            {
                if (!selected)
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

                ImGui.CloseCurrentPopup();
            }
        }

        return changed;
    }

    private void DrawConditionalStatus(OmniCraftSnapshot snapshot, float contentWidth)
    {
        if (snapshot.IsBusy)
            return;

        if (!string.IsNullOrEmpty(lastStartError))
        {
            OmniControls.VerticalGap(OmniTheme.Scale(6f));
            ImGui.Separator();
            OmniControls.VerticalGap(OmniTheme.Scale(4f));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + contentWidth);
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Error))
                ImGui.TextUnformatted(PluginDependencies.DescribeFailure(lastStartError) ?? lastStartError);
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
        using (ImRaii.PushColor(ImGuiCol.Text, color))
            ImGui.TextUnformatted(line);
        ImGui.PopTextWrapPos();
    }

    private static void DrawSlimProgressBar(float width, float ratio)
    {
        var h = OmniTheme.Scale(4f);
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var radius = h * 0.5f;
        drawList.AddRectFilled(pos, pos + new Vector2(width, h), OmniTheme.Color(OmniTheme.InputBackground), radius);
        var fillW = MathF.Max(0f, width * Math.Clamp(ratio, 0f, 1f));
        if (fillW > 0.5f)
            drawList.AddRectFilled(pos, pos + new Vector2(fillW, h), OmniTheme.Color(OmniTheme.ControlAccent), radius);
        ImGui.Dummy(new Vector2(width, h));
    }

    private static void DrawSingleLineClippedText(string text, float maxWidth, Vector4 color)
    {
        var clipped = EllipsizeText(text, maxWidth);
        using var colorScope = ImRaii.PushColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(clipped);
    }

    private static string EllipsizeText(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 1f)
            return string.Empty;
        if (OmniTextMeasurements.Measure(text).X <= maxWidth)
            return text;

        const string ellipsis = "…";
        var ellipsisW = OmniTextMeasurements.Measure(ellipsis).X;
        if (maxWidth <= ellipsisW)
            return ellipsis;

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

        return lo > 0 ? $"{text[..lo]}{ellipsis}" : ellipsis;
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

    private string[] GetGoalShortLabels() =>
    [
        OmniLoc.Get(this, "Feature.AutoCraft.Goal.Best.Short"),
        OmniLoc.Get(this, "Feature.AutoCraft.Goal.Top.Short"),
        OmniLoc.Get(this, "Feature.AutoCraft.Goal.Finish.Short")
    ];

    private string[] GetSpecialistShortLabels() =>
    [
        OmniLoc.Get(this, "Feature.AutoCraft.Specialist.ExpertOnly.Short"),
        OmniLoc.Get(this, "Feature.AutoCraft.Specialist.Always.Short"),
        OmniLoc.Get(this, "Feature.AutoCraft.Specialist.Never.Short")
    ];
}
