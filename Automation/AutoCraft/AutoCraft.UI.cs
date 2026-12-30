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
    private const string PANEL_WINDOW_ID         = "###OmniAutoCraftPanel";
    private const string PANEL_PREVIEW_IMAGE_URL = "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Automation/AutoCraft-1.png";
    private const float  PANEL_WIDTH             = 304f;
    private const long   CONSUMABLE_REFRESH_MS   = 1_000;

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
                       OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(showPanelLabel), OmniControls.HelpIconSize(), OmniControls.HelpIconSize()]),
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
                if (OmniControls.Checkbox($"{showPanelLabel}##autoCraftShowPanel", ref showPanel))
                {
                    config.ShowRecipeNotePanel = showPanel;
                    changed                    = true;
                }
                OmniControls.PreviewImageIcon(PANEL_PREVIEW_IMAGE_URL, referenceText: showPanelLabel);
                ImGui.SameLine(0f, OmniTheme.Scale(6f));
                OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.AutoCraft.ShowPanel.Help"), referenceText: showPanelLabel);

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

        OmniControls.VerticalGap(OmniTheme.Scale(6f));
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

        if (note.RecipeID != 0)
        {
            OmniControls.VerticalGap(OmniTheme.Scale(6f));
            DrawActionDeck(note, snapshot, contentWidth, prereqFailure is not null);
        }

        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        // 策略设置折叠栏统一收纳食物、药品、品质目标与能工巧匠图纸。
        var strategyLabel = OmniLoc.Get(this, "Feature.AutoCraft.StrategySection");
        if (OmniControls.CollapsingHeader($"{strategyLabel}##acStrategyDrawer"))
        {
            OmniControls.VerticalGap(OmniTheme.Scale(6f));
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
        var lineH = ImGui.GetTextLineHeight();
        var lineGap = OmniTheme.Scale(3f);
        var textBlockH = lineH * 2f + lineGap;
        var iconSize = MathF.Round(MathF.Max(OmniTheme.Scale(42f), textBlockH));
        var padX = OmniTheme.Scale(8f);
        var padY = OmniTheme.Scale(7f);
        var gap = OmniTheme.Scale(9f);
        var cardH = MathF.Ceiling(MathF.Max(iconSize, textBlockH) + padY * 2f);
        var cardPos = ImGui.GetCursorScreenPos();
        var cardSize = new Vector2(MathF.Max(1f, contentWidth), cardH);
        var drawList = ImGui.GetWindowDrawList();

        OmniControls.DrawCardBackground(cardPos, cardSize, active: false, hoverProgress: 0f, framedBorder: true);

        var isCraftingHQ = snapshot.IsBusy
            ? snapshot.TargetHQ
            : note.CanHQ && config.DefaultGoal != CraftGoal.Finish;

        var textX = cardPos.X + padX;
        var textWidth = MathF.Max(1f, cardSize.X - padX * 2f);
        if (note.IconID != 0)
        {
            var iconPos = new Vector2(cardPos.X + padX, MathF.Round(cardPos.Y + (cardH - iconSize) * 0.5f));
            FramedGameIcon.Draw(drawList, note.IconID, iconPos, new Vector2(iconSize), itemHQ: isCraftingHQ, itemID: note.ResultItemID);
            textX     = iconPos.X + iconSize + gap;
            textWidth = MathF.Max(1f, cardPos.X + cardSize.X - padX - textX);
        }

        var title = string.IsNullOrEmpty(note.ItemName) ? $"#{note.RecipeID}" : note.ItemName;
        string subText;
        Vector4 subColor;
        if (snapshot.IsBusy)
        {
            subText  = FormatPanelStatus(snapshot);
            subColor = snapshot.IsStopping ? OmniTheme.Tokens.Warning : OmniTheme.ControlAccent;
        }
        else
        {
            subText = string.Format(
                CultureInfo.InvariantCulture,
                OmniLoc.Get(this, "Feature.AutoCraft.CraftableCount"),
                note.MaxCraftable);
            subColor = note.MaxCraftable > 0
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
        }

        var titleClipped = EllipsizeText(title, textWidth);
        var subClipped = EllipsizeText(subText, textWidth);
        var titleY = MathF.Round(cardPos.Y + (cardH - textBlockH) * 0.5f);
        var subY = MathF.Round(titleY + lineH + lineGap);

        drawList.AddText(new Vector2(textX, titleY), OmniTheme.Color(OmniTheme.Tokens.Text), titleClipped);
        drawList.AddText(new Vector2(textX, subY), OmniTheme.Color(subColor), subClipped);

        var titleTruncated = !string.Equals(titleClipped, title, StringComparison.Ordinal);
        var subTruncated = !string.Equals(subClipped, subText, StringComparison.Ordinal);

        ImGui.SetCursorScreenPos(cardPos);
        ImGui.Dummy(cardSize);
        if ((titleTruncated || subTruncated) && ImGui.IsItemHovered())
        {
            OmniControls.HelpTooltip(() =>
            {
                if (titleTruncated)
                    ImGui.TextUnformatted(title);
                if (subTruncated)
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, subColor))
                        ImGui.TextUnformatted(subText);
                }
            });
        }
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
                DrawOmniProgressRow(contentWidth, snapshot.CompletedCount, snapshot.TargetCount);
                OmniControls.VerticalGap(OmniTheme.Scale(6f));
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

        var takeoverLabel = OmniLoc.Get(this, "Feature.AutoCraft.AutoTakeover");
        var takeoverW = OmniControls.MeasureCheckbox(takeoverLabel).X + OmniTheme.Scale(4f) + OmniControls.HelpIconSize().X;

        var labelW = MeasurePolicyLabelWidth(
            OmniLoc.Get(this, "Feature.AutoCraft.Food"),
            OmniLoc.Get(this, "Feature.AutoCraft.Potion"),
            OmniLoc.Get(this, "Feature.AutoCraft.Goal"),
            OmniLoc.Get(this, "Feature.AutoCraft.Specialist"),
            OmniLoc.Get(this, "Feature.AutoCraft.ActionDelay"));
        var minSegW = MathF.Max(
            MeasureSegmentedMinWidth(GetGoalShortLabels()),
            MeasureSegmentedMinWidth(GetSpecialistShortLabels()));
        var policyRowW = labelW + ImGui.GetStyle().CellPadding.X * 2f + MathF.Max(OmniTheme.Scale(148f), minSegW);

        return MathF.Max(MathF.Max(actionRowW, takeoverW), policyRowW);
    }

    private float MeasureDualColumnBreakpoint()
    {
        var leftLabelW = MeasurePolicyLabelWidth(
            OmniLoc.Get(this, "Feature.AutoCraft.Food"),
            OmniLoc.Get(this, "Feature.AutoCraft.Goal"),
            OmniLoc.Get(this, "Feature.AutoCraft.ActionDelay"));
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
        if (labels.Length == 0)
            return 0f;

        // 对齐 OmniControls.DrawOutlinedButton 实际最小宽度（文本宽 + 2*FramePadding.X 向上取整），
        // 避免按钮在窄栏被撑宽后触发 WrapControl 折行。
        var padX = MathF.Max(OmniTheme.Scale(14f), ImGui.GetStyle().FramePadding.X * 2f);
        var gap = OmniTheme.Scale(4f);
        var maxItemW = 0f;
        for (var i = 0; i < labels.Length; i++)
            maxItemW = MathF.Max(maxItemW, MathF.Ceiling(OmniTextMeasurements.Measure(labels[i]).X + padX));

        return maxItemW * labels.Length + gap * (labels.Length - 1);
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
        var delayLabel = OmniLoc.Get(this, "Feature.AutoCraft.ActionDelay");
        var delayHelp = OmniLoc.Get(this, "Feature.AutoCraft.ActionDelay.Help");

        if (twoPerRow)
        {
            var leftLabelW = MeasurePolicyLabelWidth(foodLabel, goalLabel, delayLabel);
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

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawPolicyLabelWithHelp(delayLabel, delayHelp);
            ImGui.TableNextColumn();
            changed |= DrawActionDelaySlider("##acActionDelay");
            return changed;
        }

        var labelW = MeasurePolicyLabelWidth(foodLabel, potionLabel, goalLabel, specLabel, delayLabel);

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

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawPolicyLabelWithHelp(delayLabel, delayHelp);
            ImGui.TableNextColumn();
            changed |= DrawActionDelaySlider("##acActionDelay");
        }

        return changed;
    }

    private bool DrawActionDelaySlider(string id)
    {
        var delay = Math.Clamp(
            config.ActionDelayMs,
            OmniCraftDefaults.MIN_ACTION_DELAY_MS,
            OmniCraftDefaults.MAX_ACTION_DELAY_MS);
        var width = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        if (OmniControls.SliderInt(
                id,
                ref delay,
                OmniCraftDefaults.MIN_ACTION_DELAY_MS,
                OmniCraftDefaults.MAX_ACTION_DELAY_MS,
                OmniNumberFormatter.MillisecondsFormat("%d"),
                width))
        {
            config.ActionDelayMs = Math.Clamp(
                delay,
                OmniCraftDefaults.MIN_ACTION_DELAY_MS,
                OmniCraftDefaults.MAX_ACTION_DELAY_MS);
            SyncDefaults();
        }

        return ImGui.IsItemDeactivatedAfterEdit();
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
        var gap = OmniTheme.Scale(4f);
        var totalW = MathF.Max(1f, width);
        var segW = MathF.Floor(MathF.Max(1f, (totalW - gap * (count - 1)) / count));
        var rowStart = ImGui.GetCursorScreenPos();
        var xOffset = 0f;

        var changed = false;
        using var scope = ImRaii.PushId(id);
        for (var i = 0; i < count; i++)
        {
            var itemW = i == count - 1
                ? MathF.Max(1f, totalW - xOffset)
                : segW;

            ImGui.SetCursorScreenPos(new Vector2(rowStart.X + xOffset, rowStart.Y));
            var selected = EqualityComparer<T>.Default.Equals(current, values[i]);
            if (OmniControls.SmallButton($"{labels[i]}##seg_{i}", selected, new Vector2(itemW, height)) && !selected)
            {
                current = values[i];
                changed = true;
            }

            xOffset += MathF.Max(itemW, ImGui.GetItemRectSize().X) + gap;
        }

        return changed;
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
        var previewStat = string.Empty;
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
                    previewStat   = options[i].StatSummary;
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

        var drawList = ImGui.GetWindowDrawList();
        OmniControls.DrawCardBackground(
            pos,
            size,
            active: popupOpen,
            hoverProgress: hovered || popupOpen ? 1f : 0f,
            framedBorder: true);

        var padX = OmniTheme.Scale(7f);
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

        var triCenter = new Vector2(pos.X + size.X - arrowAreaW * 0.5f, centerY);
        var triHalf = OmniTheme.Scale(3.5f);
        var triColor = OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.72f });
        drawList.AddTriangleFilled(
            new Vector2(triCenter.X - triHalf, triCenter.Y - triHalf * 0.5f),
            new Vector2(triCenter.X + triHalf, triCenter.Y - triHalf * 0.5f),
            new Vector2(triCenter.X, triCenter.Y + triHalf * 0.75f),
            triColor);

        if (hovered && !popupOpen && !string.Equals(displayName, previewName, StringComparison.Ordinal))
        {
            var tipTitle = previewIsHQ ? $"{previewName}{HQSymbol}" : previewName;
            OmniControls.HelpTooltip(() =>
            {
                ImGui.TextUnformatted(tipTitle);
                if (!string.IsNullOrEmpty(previewStat))
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Text with { W = 0.72f }))
                        ImGui.TextUnformatted(previewStat);
                }
            });
        }

        if (clicked)
            ImGui.OpenPopup(popupID);

        var lineH = ImGui.GetTextLineHeight();
        var lineGap = OmniTheme.Scale(2f);
        var twoLineH = lineH * 2f + lineGap;
        var itemIconSize = MathF.Round(MathF.Max(OmniTheme.Scale(38f), twoLineH));
        var rowPadX = OmniTheme.Scale(8f);
        var rowPadY = OmniTheme.Scale(5f);
        var rowGap = OmniTheme.Scale(4f);
        var iconTextGap = OmniTheme.Scale(8f);
        var textCountGap = OmniTheme.Scale(10f);
        var noneRowH = MathF.Ceiling(MathF.Max(height, lineH + rowPadY * 2f));
        var sepBlockH = options.Count > 0 ? MathF.Ceiling(OmniTheme.Scale(9f)) : 0f;

        var frameInset = OmniTheme.ChromeFrameInset();
        var innerPad = OmniTheme.Scale(6f);
        var windowPad = new Vector2(frameInset + innerPad, frameInset + innerPad);

        var naturalRowW = OmniTextMeasurements.Measure(noneLabel).X + rowPadX * 2f;
        var itemsTotalH = 0f;
        for (var i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            var hasStats = !string.IsNullOrEmpty(opt.StatSummary);
            var rowH = MathF.Ceiling(hasStats
                ? MathF.Max(itemIconSize, twoLineH) + rowPadY * 2f
                : MathF.Max(itemIconSize, height) + rowPadY * 2f);
            itemsTotalH += rowH;
            if (i > 0)
                itemsTotalH += rowGap;

            var nameW = OmniTextMeasurements.Measure(opt.Name).X +
                        (opt.IsHQ ? hqGap + OmniTextMeasurements.Measure(HQSymbol).X : 0f);
            var statW = hasStats ? OmniTextMeasurements.Measure(opt.StatSummary).X : 0f;
            var countW = OmniTextMeasurements.Measure($"×{opt.Count}").X;
            var optNaturalW = rowPadX * 2f + itemIconSize + iconTextGap + MathF.Max(nameW, statW) + textCountGap + countW;
            naturalRowW = MathF.Max(naturalRowW, optNaturalW);
        }

        var minRowW = MathF.Max(width, OmniTheme.Scale(248f));
        var maxRowW = MathF.Max(minRowW, OmniTheme.Scale(348f));
        var targetRowW = MathF.Ceiling(Math.Clamp(naturalRowW, minRowW, maxRowW));
        var totalContentH = MathF.Ceiling(windowPad.Y * 2f + noneRowH + sepBlockH + itemsTotalH);
        var maxPopupH = MathF.Ceiling(OmniTheme.Scale(280f));
        var needsScroll = totalContentH > maxPopupH;
        var scrollReserve = needsScroll ? ImGui.GetStyle().ScrollbarSize + OmniTheme.Scale(4f) : 0f;
        var popupW = MathF.Ceiling(targetRowW + windowPad.X * 2f + scrollReserve);
        var popupH = needsScroll ? maxPopupH : totalContentH;

        var viewport = ImGui.GetMainViewport();
        var popupX = Math.Clamp(pos.X, viewport.WorkPos.X, MathF.Max(viewport.WorkPos.X, viewport.WorkPos.X + viewport.WorkSize.X - popupW));
        var belowY = pos.Y + size.Y + OmniTheme.Scale(3f);
        var popupY = belowY + popupH > viewport.WorkPos.Y + viewport.WorkSize.Y
            ? MathF.Max(viewport.WorkPos.Y, pos.Y - popupH - OmniTheme.Scale(3f))
            : belowY;

        ImGui.SetNextWindowPos(new Vector2(MathF.Round(popupX), MathF.Round(popupY)), ImGuiCond.Appearing);
        ImGui.SetNextWindowSize(new Vector2(popupW, popupH), ImGuiCond.Always);

        var popupFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                         ImGuiWindowFlags.NoSavedSettings |
                         (needsScroll ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);

        using var popupStyles = ImRaii.PushStyle(ImGuiStyleVar.PopupBorderSize, 0f)
            .Push(ImGuiStyleVar.WindowPadding, windowPad)
            .Push(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        using var popupColors = ImRaii.PushColor(ImGuiCol.PopupBg, Vector4.Zero)
            .Push(ImGuiCol.Border, Vector4.Zero)
            .Push(ImGuiCol.BorderShadow, Vector4.Zero);

        using var popup = ImRaii.Popup(popupID, popupFlags);
        if (!popup)
            return false;

        OmniControls.DrawPopupBackground();

        var changed = false;
        var rowW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var pDraw = ImGui.GetWindowDrawList();

        // “不指定（沿用当前）”与下方食药项共用统一行宽、左右内边距与 Omni 卡片高亮风格。
        var noneSelected = currentID == 0;
        var nonePos = ImGui.GetCursorScreenPos();
        var noneSize = new Vector2(rowW, noneRowH);
        var noneClicked = ImGui.InvisibleButton("##cons_none", noneSize);
        var noneHovered = ImGui.IsItemHovered();
        if (noneSelected || noneHovered)
        {
            OmniControls.DrawCardBackground(
                nonePos,
                noneSize,
                active: noneSelected,
                hoverProgress: noneHovered ? 1f : 0f,
                framedBorder: noneSelected);
        }

        var noneDisplay = EllipsizeText(noneLabel, MathF.Max(1f, rowW - rowPadX * 2f));
        pDraw.AddText(
            new Vector2(nonePos.X + rowPadX, MathF.Round(nonePos.Y + (noneRowH - lineH) * 0.5f)),
            OmniTheme.Color(noneSelected ? OmniTheme.Tokens.Text : OmniTheme.Tokens.Text with { W = 0.84f }),
            noneDisplay);

        if (noneClicked)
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
        {
            var sepPos = ImGui.GetCursorScreenPos();
            var sepY = MathF.Round(sepPos.Y + sepBlockH * 0.5f);
            pDraw.AddLine(
                new Vector2(sepPos.X + OmniTheme.Scale(2f), sepY),
                new Vector2(sepPos.X + rowW - OmniTheme.Scale(2f), sepY),
                OmniTheme.Color(OmniTheme.Tokens.Border),
                OmniTheme.BorderThickness());
            ImGui.Dummy(new Vector2(rowW, sepBlockH));
        }

        for (var i = 0; i < options.Count; i++)
        {
            if (i > 0)
                ImGui.Dummy(new Vector2(rowW, rowGap));

            var opt = options[i];
            var selected = currentID == opt.ItemID && currentHQ == opt.IsHQ;
            var hasStats = !string.IsNullOrEmpty(opt.StatSummary);
            var rowH = MathF.Ceiling(hasStats
                ? MathF.Max(itemIconSize, twoLineH) + rowPadY * 2f
                : MathF.Max(itemIconSize, height) + rowPadY * 2f);

            var rowPos = ImGui.GetCursorScreenPos();
            var rowSize = new Vector2(rowW, rowH);
            var rowClicked = ImGui.InvisibleButton($"##cons_{opt.ItemID}_{opt.IsHQ}", rowSize);
            var rowHovered = ImGui.IsItemHovered();

            if (selected || rowHovered)
            {
                OmniControls.DrawCardBackground(
                    rowPos,
                    rowSize,
                    active: selected,
                    hoverProgress: rowHovered ? 1f : 0f,
                    framedBorder: selected);
            }

            var rowCenterY = rowPos.Y + rowH * 0.5f;
            var optIconPos = new Vector2(rowPos.X + rowPadX, MathF.Round(rowCenterY - itemIconSize * 0.5f));
            if (opt.IconID != 0)
                FramedGameIcon.Draw(pDraw, opt.IconID, optIconPos, new Vector2(itemIconSize), itemHQ: opt.IsHQ, itemID: opt.ItemID);

            var optCountText = $"×{opt.Count}";
            var optCountSize = OmniTextMeasurements.Measure(optCountText);
            var optCountX = rowPos.X + rowW - rowPadX - optCountSize.X;
            pDraw.AddText(
                new Vector2(optCountX, MathF.Round(rowCenterY - optCountSize.Y * 0.5f)),
                OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.74f }),
                optCountText);

            var textX = optIconPos.X + itemIconSize + iconTextGap;
            var optHQSize = opt.IsHQ ? OmniTextMeasurements.Measure(HQSymbol) : Vector2.Zero;
            var maxOptNameW = MathF.Max(1f, optCountX - textX - textCountGap - (opt.IsHQ ? optHQSize.X + hqGap : 0f));
            var optDisplayName = EllipsizeText(opt.Name, maxOptNameW);
            var optNameSize = OmniTextMeasurements.Measure(optDisplayName);

            var titleY = hasStats
                ? MathF.Round(rowPos.Y + (rowH - twoLineH) * 0.5f)
                : MathF.Round(rowCenterY - optNameSize.Y * 0.5f);
            pDraw.AddText(new Vector2(textX, titleY), OmniTheme.Color(OmniTheme.Tokens.Text), optDisplayName);

            if (opt.IsHQ)
            {
                pDraw.AddText(
                    new Vector2(textX + optNameSize.X + hqGap, MathF.Round(titleY + (optNameSize.Y - optHQSize.Y) * 0.5f)),
                    OmniTheme.Color(OmniTheme.Tokens.Warning),
                    HQSymbol);
            }

            var statText = string.Empty;
            if (hasStats)
            {
                var statMaxW = MathF.Max(1f, optCountX - textX - textCountGap);
                statText = EllipsizeText(opt.StatSummary, statMaxW);
                pDraw.AddText(
                    new Vector2(textX, MathF.Round(titleY + lineH + lineGap)),
                    OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.66f }),
                    statText);
            }

            var nameTruncated = !string.Equals(optDisplayName, opt.Name, StringComparison.Ordinal);
            var statTruncated = hasStats && !string.Equals(statText, opt.StatSummary, StringComparison.Ordinal);
            if (rowHovered && (nameTruncated || statTruncated))
            {
                var fullTitle = opt.IsHQ ? $"{opt.Name}{HQSymbol}" : opt.Name;
                OmniControls.HelpTooltip(() =>
                {
                    ImGui.TextUnformatted($"{fullTitle}  ×{opt.Count}");
                    if (hasStats)
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Text with { W = 0.76f }))
                            ImGui.TextUnformatted(opt.StatSummary);
                    }
                });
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

    private static void DrawOmniProgressRow(float width, int completed, int target)
    {
        var countText = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", completed, target);
        var countSize = OmniTextMeasurements.Measure(countText);
        var gap = OmniTheme.Scale(8f);
        var trackH = OmniTheme.Scale(6f);
        var rowH = MathF.Max(countSize.Y, trackH);
        var trackW = MathF.Max(OmniTheme.Scale(24f), width - countSize.X - gap);
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var trackPos = new Vector2(pos.X, MathF.Round(pos.Y + (rowH - trackH) * 0.5f));
        var radius = trackH * 0.5f;

        drawList.AddRectFilled(trackPos, trackPos + new Vector2(trackW, trackH), OmniTheme.Color(OmniTheme.InputBackground), radius);
        drawList.AddRect(trackPos, trackPos + new Vector2(trackW, trackH), OmniTheme.Color(OmniTheme.Tokens.Border), radius, ImDrawFlags.RoundCornersAll, OmniTheme.BorderThickness());

        var ratio = target > 0 ? Math.Clamp(completed / (float)target, 0f, 1f) : 0f;
        var fillW = MathF.Max(0f, trackW * ratio);
        if (fillW > 0.5f)
            drawList.AddRectFilled(trackPos, trackPos + new Vector2(fillW, trackH), OmniTheme.Color(OmniTheme.ControlAccent), radius);

        drawList.AddText(
            new Vector2(pos.X + trackW + gap, MathF.Round(pos.Y + (rowH - countSize.Y) * 0.5f)),
            OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.78f }),
            countText);
        ImGui.Dummy(new Vector2(width, rowH));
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
