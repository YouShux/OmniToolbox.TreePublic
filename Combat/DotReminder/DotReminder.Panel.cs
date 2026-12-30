using Dalamud.Interface;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaClassJob = Lumina.Excel.Sheets.ClassJob;
using LuminaStatus = Lumina.Excel.Sheets.Status;

namespace OmniToolbox.TreePublic;

public sealed partial class DotReminder
{
    private sealed class Panel
    {
        private int    customStatusInput;
        private int    customActionInput;
        private uint   customJobID;
        private float  customThresholdInput = DEFAULT_THRESHOLD_SECONDS;
        private string customRuleError      = string.Empty;

        public bool Draw
        (
            DotReminder module,
            Settings    config,
            Overlay     overlay
        )
        {
            var changed = false;
            changed |= DrawMainSettingsGrid(module, config, overlay);
            ImGui.Separator();
            changed |= DrawRulesSection(module, config);
            return changed;
        }

        private static bool DrawMainSettingsGrid
        (
            DotReminder module,
            Settings    config,
            Overlay     overlay
        )
        {
            var changed = false;
            var helpGap = OmniTheme.Scale(4f);
            var itemGap = OmniTheme.Scale(6f);
            var helpSize = OmniControls.HelpIconSize();
            var baseSliderWidth = OmniTheme.Scale(140f);

            var minHPLabel = OmniLoc.Get(module, "Feature.DotReminder.MinTargetHP");
            var hotbarLabel = OmniLoc.Get(module, "Feature.DotReminder.HighlightHotbarAction");
            var missingLabel = OmniLoc.Get(module, "Feature.DotReminder.RemindWhenMissing");
            var partyLabel = OmniLoc.Get(module, "Feature.DotReminder.MonitorPartyDots");
            var styleLabel = OmniLoc.Get(module, "Feature.DotReminder.OverlayStyle");
            var detailedLabel = OmniLoc.Get(module, "Feature.DotReminder.Style.Detailed");
            var compactHorizLabel = OmniLoc.Get(module, "Feature.DotReminder.Style.CompactHorizontal");
            var compactVertLabel = OmniLoc.Get(module, "Feature.DotReminder.Style.CompactVertical");
            var disabledLabel = OmniLoc.Get(module, "Feature.DotReminder.Style.Disabled");
            var urgentOnlyLabel = OmniLoc.Get(module, "Feature.DotReminder.OnlyShowUrgent");
            var previewBtnLabel = overlay.IsInteractivePreviewActive
                ? OmniLoc.Get(module, "Feature.DotReminder.FinishPreview")
                : OmniLoc.Get(module, "Feature.DotReminder.EditPreview");
            var resetOverlayLabel = OmniLoc.Get(module, "Feature.DotReminder.ResetOverlay");

            var styleComboW = MathF.Max(
                MathF.Max(
                    OmniControls.MeasureCombo(detailedLabel, OmniTheme.Scale(106f)).X,
                    OmniControls.MeasureCombo(disabledLabel, OmniTheme.Scale(106f)).X),
                MathF.Max(
                    OmniControls.MeasureCombo(compactHorizLabel, OmniTheme.Scale(106f)).X,
                    OmniControls.MeasureCombo(compactVertLabel, OmniTheme.Scale(106f)).X));

            var frameH = ImGui.GetFrameHeight();
            var minHPGroup = OmniControls.MeasureGroup([OmniTextMeasurements.Measure(minHPLabel), new(baseSliderWidth, frameH), helpSize], itemGap);
            var hotbarGroup = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(hotbarLabel), helpSize], helpGap);
            var missingGroup = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(missingLabel), helpSize], helpGap);
            var partyGroup = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(partyLabel), helpSize], helpGap);
            var styleGroup = OmniControls.MeasureGroup([OmniTextMeasurements.Measure(styleLabel), new(styleComboW, frameH), helpSize], itemGap);
            var urgentGroup = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(urgentOnlyLabel), helpSize], helpGap);
            var buttonsGroup = OmniControls.MeasureGroup([OmniControls.CompactButtonSize(previewBtnLabel), OmniControls.CompactButtonSize(resetOverlayLabel)], itemGap);

            void DrawMinHP(bool spanTwoCols)
            {
                var minHP = config.MinTargetHPPercent;
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(minHPLabel);
                ImGui.SameLine(0f, itemGap);
                var availForSlider = ImGui.GetContentRegionAvail().X - helpGap - helpSize.X - (spanTwoCols ? OmniTheme.Scale(14f) : 0f);
                var sliderW = spanTwoCols
                    ? Math.Clamp(availForSlider, baseSliderWidth, OmniTheme.Scale(280f))
                    : MathF.Max(OmniTheme.Scale(74f), MathF.Min(baseSliderWidth, availForSlider));
                if (OmniControls.SliderInt(
                        "##drMinTargetHP",
                        ref minHP,
                        MIN_TARGET_HP_PERCENT,
                        MAX_TARGET_HP_PERCENT,
                        "%d%%",
                        sliderW))
                {
                    config.MinTargetHPPercent = Math.Clamp(minHP, MIN_TARGET_HP_PERCENT, MAX_TARGET_HP_PERCENT);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
                ImGui.SameLine(0f, helpGap);
                OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.MinTargetHP.Help"), referenceText: minHPLabel);
            }

            void DrawHotbar()
            {
                var highlightHotbar = config.HighlightHotbarAction;
                if (OmniControls.Checkbox($"{hotbarLabel}##drHotbar", ref highlightHotbar))
                {
                    config.HighlightHotbarAction = highlightHotbar;
                    changed                      = true;
                }

                ImGui.SameLine(0f, helpGap);
                OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.HighlightHotbarAction.Help"), referenceText: hotbarLabel);
            }

            void DrawMissing()
            {
                var remindMissing = config.RemindWhenMissing;
                if (OmniControls.Checkbox($"{missingLabel}##drRemindMissing", ref remindMissing))
                {
                    config.RemindWhenMissing = remindMissing;
                    changed                  = true;
                }

                ImGui.SameLine(0f, helpGap);
                OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.RemindWhenMissing.Help"), referenceText: missingLabel);
            }

            void DrawParty()
            {
                using (ImRaii.Disabled(!config.IsOverlayEnabled()))
                {
                    var monitorParty = config.MonitorPartyDots;
                    if (OmniControls.Checkbox($"{partyLabel}##drMonitorParty", ref monitorParty))
                    {
                        config.MonitorPartyDots = monitorParty;
                        changed                 = true;
                    }

                    ImGui.SameLine(0f, helpGap);
                    OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.MonitorPartyDots.Help"), referenceText: partyLabel);
                }
            }

            void DrawOverlayStyle()
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(styleLabel);
                ImGui.SameLine(0f, itemGap);
                var currentStyleName = config.OverlayStyle switch
                {
                    OverlayDisplayStyle.CompactHorizontal => compactHorizLabel,
                    OverlayDisplayStyle.CompactVertical   => compactVertLabel,
                    OverlayDisplayStyle.Disabled          => disabledLabel,
                    _                                     => detailedLabel
                };
                if (OmniControls.BeginCombo("##drOverlayStyle", currentStyleName, styleComboW))
                {
                    if (ImGui.Selectable(detailedLabel, config.OverlayStyle == OverlayDisplayStyle.Detailed))
                    {
                        config.OverlayStyle = OverlayDisplayStyle.Detailed;
                        changed             = true;
                    }

                    if (ImGui.Selectable(compactHorizLabel, config.OverlayStyle == OverlayDisplayStyle.CompactHorizontal))
                    {
                        config.OverlayStyle = OverlayDisplayStyle.CompactHorizontal;
                        changed             = true;
                    }

                    if (ImGui.Selectable(compactVertLabel, config.OverlayStyle == OverlayDisplayStyle.CompactVertical))
                    {
                        config.OverlayStyle = OverlayDisplayStyle.CompactVertical;
                        changed             = true;
                    }

                    if (ImGui.Selectable(disabledLabel, config.OverlayStyle == OverlayDisplayStyle.Disabled))
                    {
                        config.OverlayStyle = OverlayDisplayStyle.Disabled;
                        overlay.SetInteractivePreview(false);
                        changed = true;
                    }

                    ImGui.EndCombo();
                }

                ImGui.SameLine(0f, helpGap);
                OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.OverlayStyle.Help"), referenceText: styleLabel);
            }

            void DrawUrgentOnly()
            {
                using (ImRaii.Disabled(!config.IsOverlayEnabled()))
                {
                    var onlyUrgent = config.OnlyShowUrgent;
                    if (OmniControls.Checkbox($"{urgentOnlyLabel}##drOnlyUrgent", ref onlyUrgent))
                    {
                        config.OnlyShowUrgent = onlyUrgent;
                        changed               = true;
                    }

                    ImGui.SameLine(0f, helpGap);
                    OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.OnlyShowUrgent.Help"), referenceText: urgentOnlyLabel);
                }
            }

            void DrawOverlayButtons()
            {
                using (ImRaii.Disabled(!config.IsOverlayEnabled()))
                {
                    if (OmniControls.SmallButton($"{previewBtnLabel}##drTogglePreview", overlay.IsInteractivePreviewActive))
                    {
                        var next = !overlay.IsInteractivePreviewActive;
                        overlay.SetInteractivePreview(next);
                        if (next)
                        {
                            overlay.RequestPositionSync();
                        }
                    }

                    OmniControls.SameLineOrWrap(OmniControls.CompactButtonSize(resetOverlayLabel).X, itemGap);
                    if (OmniControls.SmallButton($"{resetOverlayLabel}##drResetOverlay", false))
                    {
                        config.FloatingAlertOffset = DefaultFloatingAlertOffset;
                        config.DetailedCardWidth   = DEFAULT_DETAILED_CARD_WIDTH;
                        config.DetailedRowHeight   = DEFAULT_DETAILED_ROW_HEIGHT;
                        config.CompactIconSize     = DEFAULT_COMPACT_ICON_SIZE;
                        overlay.RequestPositionSync();
                        changed = true;
                    }
                }
            }

            var available = ImGui.GetContentRegionAvail().X;
            var innerPad = ImGui.GetStyle().CellPadding.X * 2f;
            var maxSingleColW = MathF.Max(
                MathF.Max(hotbarGroup.X, missingGroup.X),
                MathF.Max(MathF.Max(partyGroup.X, styleGroup.X), MathF.Max(urgentGroup.X, buttonsGroup.X)));
            var fitsFourCols = maxSingleColW * 4f + innerPad * 3f <= available + 1f;

            if (fitsFourCols)
            {
                var colW = MathF.Max(1f, (available - innerPad * 3f) * 0.25f);
                var spanTwoW = colW * 2f + innerPad;
                const ImGuiTableFlags TABLE_FLAGS = ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX | ImGuiTableFlags.NoSavedSettings;

                // 第 1 行：停报血量占前 2 列，热键栏虚线高亮与未上毒也提醒分别与第 2 行第 3、4 列对齐。
                using (var row1 = ImRaii.Table("##dotReminderRow1", 3, TABLE_FLAGS, new Vector2(available, 0f)))
                {
                    if (row1)
                    {
                        ImGui.TableSetupColumn("##drR1C0", ImGuiTableColumnFlags.WidthStretch, spanTwoW);
                        ImGui.TableSetupColumn("##drR1C1", ImGuiTableColumnFlags.WidthStretch, colW);
                        ImGui.TableSetupColumn("##drR1C2", ImGuiTableColumnFlags.WidthStretch, colW);
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        DrawMinHP(spanTwoCols: true);
                        ImGui.TableNextColumn();
                        DrawHotbar();
                        ImGui.TableNextColumn();
                        DrawMissing();
                    }
                }

                // 第 2 行：4 等宽列（监控队友续毒 / 浮层 / 仅临期显示 / 预览与调整+重置浮层）。
                using (var row2 = ImRaii.Table("##dotReminderRow2", 4, TABLE_FLAGS, new Vector2(available, 0f)))
                {
                    if (row2)
                    {
                        ImGui.TableSetupColumn("##drR2C0", ImGuiTableColumnFlags.WidthStretch, colW);
                        ImGui.TableSetupColumn("##drR2C1", ImGuiTableColumnFlags.WidthStretch, colW);
                        ImGui.TableSetupColumn("##drR2C2", ImGuiTableColumnFlags.WidthStretch, colW);
                        ImGui.TableSetupColumn("##drR2C3", ImGuiTableColumnFlags.WidthStretch, colW);
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        DrawParty();
                        ImGui.TableNextColumn();
                        DrawOverlayStyle();
                        ImGui.TableNextColumn();
                        DrawUrgentOnly();
                        ImGui.TableNextColumn();
                        DrawOverlayButtons();
                    }
                }

                return changed;
            }

            using var fallbackTable = OmniControls.SettingsTable(
                "##dotReminderMainNarrow",
                [minHPGroup, hotbarGroup, missingGroup, partyGroup, styleGroup, urgentGroup, buttonsGroup],
                ["##drNC0", "##drNC1"],
                columnsPerRow: 2,
                flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
            if (!fallbackTable)
            {
                return false;
            }

            ImGui.TableNextColumn();
            DrawMinHP(spanTwoCols: false);
            ImGui.TableNextColumn();
            DrawHotbar();
            ImGui.TableNextColumn();
            DrawMissing();
            ImGui.TableNextColumn();
            DrawParty();
            ImGui.TableNextColumn();
            DrawOverlayStyle();
            ImGui.TableNextColumn();
            DrawUrgentOnly();
            ImGui.TableNextColumn();
            DrawOverlayButtons();
            return changed;
        }

        private bool DrawRulesSection
        (
            DotReminder module,
            Settings    config
        )
        {
            var changed = false;
            var idWidth = OmniTheme.Scale(88f);
            var thresholdWidth = OmniTheme.Scale(78f);
            var jobComboWidth = OmniTheme.Scale(106f);
            var itemGap = OmniTheme.Scale(6f);
            var secondsFormat = OmniNumberFormatter.SecondsFormat("%.1f");

            // 表格上方直接呈现自定义规则添加栏；新规则插入队首以便置顶查看与删除。
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(OmniLoc.Get(module, "Feature.DotReminder.CustomStatusID"));
            ImGui.SameLine(0f, itemGap);
            if (OmniControls.InputInt("##drCustomStatusID", ref customStatusInput, idWidth))
            {
                customRuleError = string.Empty;
            }

            OmniControls.SameLineOrWrap(OmniTextMeasurements.Measure(OmniLoc.Get(module, "Feature.DotReminder.CustomActionID")).X + idWidth + itemGap, itemGap);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(OmniLoc.Get(module, "Feature.DotReminder.CustomActionID"));
            ImGui.SameLine(0f, itemGap);
            if (OmniControls.InputInt("##drCustomActionID", ref customActionInput, idWidth))
            {
                customRuleError = string.Empty;
            }

            OmniControls.SameLineOrWrap(OmniTextMeasurements.Measure(OmniLoc.Get(module, "Feature.DotReminder.CustomJob")).X + jobComboWidth + itemGap, itemGap);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(OmniLoc.Get(module, "Feature.DotReminder.CustomJob"));
            ImGui.SameLine(0f, itemGap);
            var jobPreview = customJobID == 0
                ? OmniLoc.Get(module, "Feature.DotReminder.AllJobs")
                : GetJobDisplayName(customJobID);
            if (OmniControls.BeginCombo("##drCustomJob", jobPreview, jobComboWidth))
            {
                if (ImGui.Selectable(OmniLoc.Get(module, "Feature.DotReminder.AllJobs"), customJobID == 0))
                {
                    customJobID = 0;
                }

                for (var index = 0; index < CombatJobIDs.Length; index++)
                {
                    var jobID = CombatJobIDs[index];
                    if (ImGui.Selectable(GetJobDisplayName(jobID), customJobID == jobID))
                    {
                        customJobID = jobID;
                    }
                }

                ImGui.EndCombo();
            }

            var addLabel = OmniLoc.Get(module, "Feature.DotReminder.AddRule");
            OmniControls.SameLineOrWrap(thresholdWidth + OmniControls.CompactButtonSize(addLabel).X + itemGap, itemGap);
            ImGui.SetNextItemWidth(thresholdWidth);
            if (OmniControls.InputFloat("##drCustomThreshold", ref customThresholdInput, 0f, 0f, secondsFormat))
            {
                customThresholdInput = ClampThreshold(customThresholdInput);
            }

            ImGui.SameLine(0f, itemGap);
            if (OmniControls.SmallButton($"{addLabel}##drAddCustomRule", false))
            {
                var statusID = customStatusInput > 0 ? (uint)customStatusInput : 0u;
                var actionID = customActionInput > 0 ? (uint)customActionInput : 0u;
                if (statusID == 0 ||
                    actionID == 0 ||
                    !LuminaGetter.TryGetRow<LuminaStatus>(statusID, out _) ||
                    !LuminaGetter.TryGetRow<LuminaAction>(actionID, out _))
                {
                    customRuleError = OmniLoc.Get(module, "Feature.DotReminder.InvalidCustomRule");
                }
                else if (config.CustomRules.Any(r => r.StatusID == statusID && r.ActionID == actionID && r.ClassJobID == customJobID))
                {
                    customRuleError = OmniLoc.Get(module, "Feature.DotReminder.DuplicateCustomRule");
                }
                else
                {
                    config.CustomRules.Insert(0, new CustomRule
                    {
                        StatusID         = statusID,
                        ActionID         = actionID,
                        ClassJobID       = customJobID,
                        ThresholdSeconds = ClampThreshold(customThresholdInput),
                        Enabled          = true
                    });
                    customStatusInput = 0;
                    customActionInput = 0;
                    customRuleError   = string.Empty;
                    changed           = true;
                }
            }

            DrawCustomInputPreview();

            if (!string.IsNullOrEmpty(customRuleError))
            {
                using var errorColor = ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Warning);
                ImGui.TextUnformatted(customRuleError);
            }

            var checkWidth = OmniControls.MeasureCheckbox(string.Empty).X;
            var jobColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Job");
            var statusColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Status");
            var actionColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Action");
            var thresholdColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Threshold");
            var operationColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Operation");
            var resetThresholdText = OmniLoc.Get(module, "Feature.DotReminder.ResetPresetThreshold");
            var allJobsLabel = OmniLoc.Get(module, "Feature.DotReminder.AllJobs");
            var jobWidth = MathF.Max(MeasurePresetJobWidth(jobColTitle), OmniTextMeasurements.Measure(allJobsLabel).X + OmniTheme.Scale(20f));
            var thresholdColWidth = MathF.Max(
                OmniTextMeasurements.Measure(thresholdColTitle).X + ImGui.GetStyle().CellPadding.X * 2f,
                OmniControls.MeasureFloatInput(15.0f, secondsFormat, OmniTheme.Scale(82f)).X);
            var opColWidth = MathF.Max(
                OmniTextMeasurements.Measure(operationColTitle).X + ImGui.GetStyle().CellPadding.X * 2f,
                ImGui.GetFrameHeight() + OmniTheme.Scale(10f));
            var iconSize = OmniTheme.StatusIconSize(MathF.Max(OmniTheme.Scale(22f), ImGui.GetFrameHeight()));
            var actionIconSize = new Vector2(MathF.Max(OmniTheme.Scale(22f), ImGui.GetFrameHeight()));
            var rowHeight = MathF.Max(ImGui.GetFrameHeight(), MathF.Max(iconSize.Y, actionIconSize.Y));
            var headerHeight = MathF.Max(ImGui.GetFrameHeight(), OmniTheme.SmallButtonSize().Y);
            var totalRows = config.CustomRules.Count + BuiltinPresets.Length;
            var rowStride = rowHeight + ImGui.GetStyle().CellPadding.Y * 2f;
            var headerBlock = headerHeight + ImGui.GetStyle().CellPadding.Y * 2f + OmniTheme.BorderThickness() * 2f;
            var tableHeight = OmniControls.AdaptiveInlineTableHeight(
                headerBlock + rowStride * Math.Max(totalRows, 1),
                headerBlock + rowStride * 4f);

            using var table = ImRaii.Table(
                "##dotReminderRulesTable",
                6,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                new Vector2(0f, tableHeight));
            if (!table)
            {
                return changed;
            }

            ImGui.TableSetupColumn("##drRuleEnable", ImGuiTableColumnFlags.WidthFixed, checkWidth);
            ImGui.TableSetupColumn(jobColTitle, ImGuiTableColumnFlags.WidthFixed, jobWidth);
            ImGui.TableSetupColumn(statusColTitle, ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(actionColTitle, ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(thresholdColTitle, ImGuiTableColumnFlags.WidthFixed, thresholdColWidth);
            ImGui.TableSetupColumn(operationColTitle, ImGuiTableColumnFlags.WidthFixed, opColWidth);
            ImGui.TableSetupScrollFreeze(0, 1);

            var enabledCount = 0;
            for (var index = 0; index < config.CustomRules.Count; index++)
            {
                if (config.CustomRules[index].Enabled)
                {
                    enabledCount++;
                }
            }

            for (var index = 0; index < BuiltinPresets.Length; index++)
            {
                if (config.IsPresetEnabled(BuiltinPresets[index].ID))
                {
                    enabledCount++;
                }
            }

            OmniControls.BeginTableHeaderRow(headerHeight);
            ImGui.TableNextColumn();
            OmniControls.CenterTableItem(new Vector2(checkWidth), headerHeight);
            var allEnabled = totalRows > 0 && enabledCount == totalRows;
            if (OmniControls.Checkbox("##drRulesToggleAll", ref allEnabled))
            {
                for (var index = 0; index < config.CustomRules.Count; index++)
                {
                    config.CustomRules[index].Enabled = allEnabled;
                }

                for (var index = 0; index < BuiltinPresets.Length; index++)
                {
                    config.GetOrCreatePresetOverride(BuiltinPresets[index].ID).Enabled = allEnabled;
                }

                changed = true;
            }

            OmniControls.TableHeader(jobColTitle, headerHeight);
            OmniControls.TableHeader(statusColTitle, headerHeight);
            OmniControls.TableHeader(actionColTitle, headerHeight);
            OmniControls.TableHeader(thresholdColTitle, headerHeight);
            OmniControls.TableHeader(operationColTitle, headerHeight);

            var opBtnSize = new Vector2(MathF.Min(ImGui.GetFrameHeight(), rowHeight));

            // 自定义规则置顶显示（后添加在前），支持删除。
            var deleteIndex = -1;
            for (var index = 0; index < config.CustomRules.Count; index++)
            {
                var rule = config.CustomRules[index];
                using var idScope = ImRaii.PushId($"custom:{index}");
                ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);

                ImGui.TableNextColumn();
                OmniControls.CenterTableItem(new Vector2(checkWidth), rowHeight);
                var enabled = rule.Enabled;
                if (OmniControls.Checkbox("##enabled", ref enabled))
                {
                    rule.Enabled = enabled;
                    changed      = true;
                }

                ImGui.TableNextColumn();
                OmniControls.TableTextCentered(rule.ClassJobID == 0 ? allJobsLabel : GetJobDisplayName(rule.ClassJobID), rowHeight);

                ImGui.TableNextColumn();
                DrawStatusCell(rule.StatusID, iconSize, rowHeight);

                ImGui.TableNextColumn();
                DrawActionCell(rule.ActionID, actionIconSize, rowHeight);

                ImGui.TableNextColumn();
                var threshold = rule.ThresholdSeconds;
                OmniControls.CenterTableItem(new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight()), rowHeight);
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (OmniControls.InputFloat("##threshold", ref threshold, 0f, 0f, secondsFormat))
                {
                    rule.ThresholdSeconds = ClampThreshold(threshold);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();

                ImGui.TableNextColumn();
                OmniControls.CenterTableItem(opBtnSize, rowHeight);
                if (OmniControls.IconButton("##delete", FontAwesomeIcon.TrashAlt, false, opBtnSize, OmniLoc.Get("Common.Delete")))
                {
                    deleteIndex = index;
                }
            }

            if (deleteIndex >= 0)
            {
                config.CustomRules.RemoveAt(deleteIndex);
                changed = true;
            }

            // 内置职业预设紧随自定义规则之后。
            for (var index = 0; index < BuiltinPresets.Length; index++)
            {
                var preset = BuiltinPresets[index];
                using var idScope = ImRaii.PushId($"preset:{preset.ID}");
                ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);

                ImGui.TableNextColumn();
                OmniControls.CenterTableItem(new Vector2(checkWidth), rowHeight);
                var enabled = config.IsPresetEnabled(preset.ID);
                if (OmniControls.Checkbox("##enabled", ref enabled))
                {
                    config.GetOrCreatePresetOverride(preset.ID).Enabled = enabled;
                    changed                                             = true;
                }

                ImGui.TableNextColumn();
                OmniControls.TableTextCentered(GetJobDisplayName(preset.DisplayJobID), rowHeight);

                ImGui.TableNextColumn();
                DrawStatusCell(preset.DisplayStatusID, iconSize, rowHeight);

                ImGui.TableNextColumn();
                DrawActionCell(preset.DisplayActionID, actionIconSize, rowHeight);

                ImGui.TableNextColumn();
                var overrideValue = config.GetPresetThresholdOverride(preset.ID);
                var displayValue = preset.ResolveThreshold(config);
                OmniControls.CenterTableItem(new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight()), rowHeight);
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (OmniControls.InputFloat("##threshold", ref displayValue, 0f, 0f, secondsFormat))
                {
                    config.GetOrCreatePresetOverride(preset.ID).ThresholdSeconds = ClampThreshold(displayValue);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();

                ImGui.TableNextColumn();
                if (overrideValue.HasValue)
                {
                    OmniControls.CenterTableItem(opBtnSize, rowHeight);
                    if (OmniControls.IconButton("##resetThreshold", FontAwesomeIcon.Undo, false, opBtnSize, resetThresholdText))
                    {
                        config.GetOrCreatePresetOverride(preset.ID).ThresholdSeconds = null;
                        changed                                                      = true;
                    }
                }
            }

            return changed;
        }

        private void DrawCustomInputPreview()
        {
            LuminaStatus statusRow = default;
            LuminaAction actionRow = default;
            var hasStatus = customStatusInput > 0 && LuminaGetter.TryGetRow((uint)customStatusInput, out statusRow) && !statusRow.Name.IsEmpty;
            var hasAction = customActionInput > 0 && LuminaGetter.TryGetRow((uint)customActionInput, out actionRow) && !actionRow.Name.IsEmpty;
            if (!hasStatus && !hasAction)
            {
                return;
            }

            using var color = ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
            var preview = (hasStatus, hasAction) switch
            {
                (true, true)  => $"{statusRow.Name} (#{statusRow.RowId}) -> {actionRow.Name} (#{actionRow.RowId})",
                (true, false) => $"{statusRow.Name} (#{statusRow.RowId})",
                _             => $"{actionRow.Name} (#{actionRow.RowId})"
            };
            ImGui.TextUnformatted(preview);
        }

        private static void DrawStatusCell
        (
            uint    statusID,
            Vector2 iconSize,
            float   rowHeight
        )
        {
            var startPos = ImGui.GetCursorScreenPos();
            var textHeight = ImGui.GetTextLineHeight();
            var hasRow = LuminaGetter.TryGetRow<LuminaStatus>(statusID, out var row);
            var textX = startPos.X;
            if (hasRow && ImageHelper.GetGameIcon(row.Icon) is { } icon)
            {
                ImGui.SetCursorScreenPos(new Vector2(startPos.X, startPos.Y + MathF.Max(0f, (rowHeight - iconSize.Y) * 0.5f)));
                ImGui.Image(icon.Handle, iconSize);
                textX += iconSize.X + ImGui.GetStyle().ItemInnerSpacing.X;
            }

            var displayName = hasRow && !row.Name.IsEmpty ? row.Name.ToString() : $"#{statusID}";
            ImGui.SetCursorScreenPos(new Vector2(textX, startPos.Y + MathF.Max(0f, (rowHeight - textHeight) * 0.5f)));
            ImGui.TextUnformatted(displayName);
            ImGui.SetCursorScreenPos(startPos);
            ImGui.Dummy(new Vector2(0f, rowHeight));
        }

        private static void DrawActionCell
        (
            uint    actionID,
            Vector2 iconSize,
            float   rowHeight
        )
        {
            var startPos = ImGui.GetCursorScreenPos();
            var textHeight = ImGui.GetTextLineHeight();
            var hasRow = LuminaGetter.TryGetRow<LuminaAction>(actionID, out var row);
            var textX = startPos.X;
            if (hasRow)
            {
                ImGui.SetCursorScreenPos(new Vector2(startPos.X, startPos.Y + MathF.Max(0f, (rowHeight - iconSize.Y) * 0.5f)));
                FramedGameIcon.DrawAction(row, iconSize);
                textX += iconSize.X + ImGui.GetStyle().ItemInnerSpacing.X;
            }

            var displayName = hasRow && !row.Name.IsEmpty ? row.Name.ToString() : $"#{actionID}";
            ImGui.SetCursorScreenPos(new Vector2(textX, startPos.Y + MathF.Max(0f, (rowHeight - textHeight) * 0.5f)));
            ImGui.TextUnformatted(displayName);
            ImGui.SetCursorScreenPos(startPos);
            ImGui.Dummy(new Vector2(0f, rowHeight));
        }

        private static float MeasurePresetJobWidth(string headerTitle)
        {
            var width = OmniTextMeasurements.Measure(headerTitle).X;
            for (var index = 0; index < BuiltinPresets.Length; index++)
            {
                width = MathF.Max(width, OmniTextMeasurements.Measure(GetJobDisplayName(BuiltinPresets[index].DisplayJobID)).X);
            }

            return width + OmniTheme.Scale(20f);
        }

        private static string GetJobDisplayName(uint jobID) =>
            LuminaGetter.TryGetRow<LuminaClassJob>(jobID, out var row) && !row.Name.IsEmpty
                ? row.Name.ToString()
                : $"#{jobID}";

        private static readonly uint[] CombatJobIDs =
        [
            19, 21, 32, 37,
            24, 28, 33, 40,
            20, 22, 30, 34, 39, 41,
            23, 31, 38,
            25, 27, 35, 42, 36
        ];
    }
}
