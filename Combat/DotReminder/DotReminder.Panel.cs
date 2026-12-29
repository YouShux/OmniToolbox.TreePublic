using System.Globalization;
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
            changed |= DrawTriggerSettings(module, config);
            ImGui.Separator();
            changed |= DrawDisplayAndChannelSettings(module, config, overlay);
            ImGui.Separator();
            changed |= DrawPresetsSection(module, config);
            changed |= DrawCustomRulesSection(module, config);
            return changed;
        }

        private static bool DrawTriggerSettings
        (
            DotReminder module,
            Settings    config
        )
        {
            var changed = false;
            var minHPLabel = OmniLoc.Get(module, "Feature.DotReminder.MinTargetHP");
            var offTargetLabel = OmniLoc.Get(module, "Feature.DotReminder.TrackOffTarget");
            var keepLabel = OmniLoc.Get(module, "Feature.DotReminder.KeepHighlightAfterExpire");
            var missingLabel = OmniLoc.Get(module, "Feature.DotReminder.RemindWhenMissing");

            var sliderWidth = OmniTheme.Scale(96f);
            var itemGap = OmniTheme.Scale(6f);
            var helpGap = OmniTheme.Scale(4f);
            var helpSize = OmniControls.HelpIconSize();

            var minHPGroup = OmniControls.MeasureGroup(
                [OmniTextMeasurements.Measure(minHPLabel), new(sliderWidth, ImGui.GetFrameHeight()), helpSize],
                itemGap);
            var offTargetGroup = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(offTargetLabel), helpSize], helpGap);
            var keepGroup = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(keepLabel), helpSize], helpGap);
            var missingGroup = OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(missingLabel), helpSize], helpGap);

            using var table = OmniControls.SettingsTable(
                "##dotReminderTriggerSettings",
                [minHPGroup, offTargetGroup, keepGroup, missingGroup],
                ["##drMinHP", "##drOffTarget", "##drKeep", "##drMissing"],
                columnsPerRow: 2,
                flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
            if (!table)
            {
                return false;
            }

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var minHP = config.MinTargetHPPercent;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(minHPLabel);
            OmniControls.SameLineOrWrap(sliderWidth + helpGap + helpSize.X, itemGap);
            if (OmniControls.SliderInt(
                    "##drMinTargetHP",
                    ref minHP,
                    MIN_TARGET_HP_PERCENT,
                    MAX_TARGET_HP_PERCENT,
                    "%d%%",
                    sliderWidth))
            {
                config.MinTargetHPPercent = Math.Clamp(minHP, MIN_TARGET_HP_PERCENT, MAX_TARGET_HP_PERCENT);
            }

            changed |= ImGui.IsItemDeactivatedAfterEdit();
            ImGui.SameLine(0f, helpGap);
            OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.MinTargetHP.Help"), referenceText: minHPLabel);

            ImGui.TableNextColumn();
            var trackOffTarget = config.TrackOffTargetEnemies;
            if (OmniControls.Checkbox($"{offTargetLabel}##drTrackOffTarget", ref trackOffTarget))
            {
                config.TrackOffTargetEnemies = trackOffTarget;
                changed                      = true;
            }

            ImGui.SameLine(0f, helpGap);
            OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.TrackOffTarget.Help"), referenceText: offTargetLabel);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var keepAfterExpire = config.KeepHighlightAfterExpire;
            if (OmniControls.Checkbox($"{keepLabel}##drKeepExpire", ref keepAfterExpire))
            {
                config.KeepHighlightAfterExpire = keepAfterExpire;
                changed                         = true;
            }

            ImGui.SameLine(0f, helpGap);
            OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.KeepHighlightAfterExpire.Help"), referenceText: keepLabel);

            ImGui.TableNextColumn();
            var remindMissing = config.RemindWhenMissing;
            if (OmniControls.Checkbox($"{missingLabel}##drRemindMissing", ref remindMissing))
            {
                config.RemindWhenMissing = remindMissing;
                changed                  = true;
            }

            ImGui.SameLine(0f, helpGap);
            OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.RemindWhenMissing.Help"), referenceText: missingLabel);

            return changed;
        }

        private static bool DrawDisplayAndChannelSettings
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
            var sliderWidth = OmniTheme.Scale(96f);

            var hotbarLabel = OmniLoc.Get(module, "Feature.DotReminder.HighlightHotbarAction");
            var soundLabel = OmniLoc.Get(module, "Feature.DotReminder.PlaySoundAlert");
            var testSoundLabel = OmniLoc.Get(module, "Feature.DotReminder.TestSound");
            var floatingLabel = OmniLoc.Get(module, "Feature.DotReminder.ShowFloatingAlert");
            var layoutLabel = OmniLoc.Get(module, "Feature.DotReminder.LayoutStyle");
            var detailedLabel = OmniLoc.Get(module, "Feature.DotReminder.Layout.Detailed");
            var compactLabel = OmniLoc.Get(module, "Feature.DotReminder.Layout.Compact");
            var dirLabel = OmniLoc.Get(module, "Feature.DotReminder.CompactDirection");
            var horizLabel = OmniLoc.Get(module, "Feature.DotReminder.Direction.Horizontal");
            var vertLabel = OmniLoc.Get(module, "Feature.DotReminder.Direction.Vertical");
            var displayModeLabel = OmniLoc.Get(module, "Feature.DotReminder.DisplayMode");
            var modeAlwaysLabel = OmniLoc.Get(module, "Feature.DotReminder.DisplayMode.Always");
            var modeUrgentLabel = OmniLoc.Get(module, "Feature.DotReminder.DisplayMode.UrgentOnly");
            var previewBtnLabel = overlay.IsInteractivePreviewActive
                ? OmniLoc.Get(module, "Feature.DotReminder.StopPreview")
                : OmniLoc.Get(module, "Feature.DotReminder.PlayPreview");
            var lockLabel = OmniLoc.Get(module, "Feature.DotReminder.LockFloatingAlert");
            var resetPosLabel = OmniLoc.Get(module, "Feature.DotReminder.ResetPosition");
            var scaleLabel = OmniLoc.Get(module, "Feature.DotReminder.FloatingAlertScale");
            var partyLabel = OmniLoc.Get(module, "Feature.DotReminder.MonitorPartyDots");
            var partyUrgentLabel = OmniLoc.Get(module, "Feature.DotReminder.PartyMode.UrgentOnly");
            var partyAlwaysLabel = OmniLoc.Get(module, "Feature.DotReminder.PartyMode.Always");

            var layoutComboW = MathF.Max(
                OmniControls.MeasureCombo(detailedLabel, OmniTheme.Scale(78f)).X,
                OmniControls.MeasureCombo(compactLabel, OmniTheme.Scale(78f)).X);
            var dirComboW = MathF.Max(
                OmniControls.MeasureCombo(horizLabel, OmniTheme.Scale(68f)).X,
                OmniControls.MeasureCombo(vertLabel, OmniTheme.Scale(68f)).X);
            var modeComboW = MathF.Max(
                OmniControls.MeasureCombo(modeAlwaysLabel, OmniTheme.Scale(116f)).X,
                OmniControls.MeasureCombo(modeUrgentLabel, OmniTheme.Scale(116f)).X);
            var partyComboW = MathF.Max(
                OmniControls.MeasureCombo(partyUrgentLabel, OmniTheme.Scale(106f)).X,
                OmniControls.MeasureCombo(partyAlwaysLabel, OmniTheme.Scale(106f)).X);

            var col1Size = Vector2.Max(
                Vector2.Max(
                    OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(hotbarLabel), helpSize], helpGap),
                    OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(floatingLabel), helpSize], helpGap)),
                Vector2.Max(
                    OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(partyLabel), helpSize], helpGap),
                    OmniControls.CompactButtonSize(previewBtnLabel)));
            var col2Size = Vector2.Max(
                OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(soundLabel), OmniControls.MeasureCombo("<se.16>", OmniTheme.Scale(74f)), OmniControls.CompactButtonSize(testSoundLabel)], itemGap),
                Vector2.Max(
                    OmniControls.MeasureGroup([OmniTextMeasurements.Measure(layoutLabel), new(layoutComboW, ImGui.GetFrameHeight()), new(dirComboW, ImGui.GetFrameHeight())], itemGap),
                    OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(lockLabel), helpSize, OmniControls.CompactButtonSize(resetPosLabel)], itemGap)));
            var col3Size = Vector2.Max(
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(displayModeLabel), new(modeComboW, ImGui.GetFrameHeight())], itemGap),
                Vector2.Max(
                    OmniControls.MeasureGroup([OmniTextMeasurements.Measure(scaleLabel), new(sliderWidth, ImGui.GetFrameHeight())], itemGap),
                    new Vector2(partyComboW, ImGui.GetFrameHeight())));

            using var table = OmniControls.SettingsTable(
                "##dotReminderChannelSettings",
                [col1Size, col2Size, col3Size],
                ["##drCh1", "##drCh2", "##drCh3"],
                columnsPerRow: 3,
                flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
            if (!table)
            {
                return false;
            }

            // 第 1 行：热键栏高亮 + 原生音效
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var highlightHotbar = config.HighlightHotbarAction;
            if (OmniControls.Checkbox($"{hotbarLabel}##drHotbar", ref highlightHotbar))
            {
                config.HighlightHotbarAction = highlightHotbar;
                changed                      = true;
            }

            ImGui.SameLine(0f, helpGap);
            OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.HighlightHotbarAction.Help"), referenceText: hotbarLabel);

            ImGui.TableNextColumn();
            var playSound = config.PlaySoundAlert;
            if (OmniControls.Checkbox($"{soundLabel}##drPlaySound", ref playSound))
            {
                config.PlaySoundAlert = playSound;
                changed               = true;
            }

            ImGui.SameLine(0f, itemGap);
            using (ImRaii.Disabled(!config.PlaySoundAlert))
            {
                var soundID = config.SoundEffectID;
                var soundPreview = $"<se.{soundID}>";
                var comboWidth = OmniControls.MeasureCombo("<se.16>", OmniTheme.Scale(74f)).X;
                if (OmniControls.BeginCombo("##drSoundEffect", soundPreview, comboWidth))
                {
                    for (var se = MIN_SOUND_EFFECT_ID; se <= MAX_SOUND_EFFECT_ID; se++)
                    {
                        var itemLabel = $"<se.{se}>";
                        if (ImGui.Selectable(itemLabel, se == soundID))
                        {
                            config.SoundEffectID = se;
                            PlayConfiguredSound(se);
                            changed = true;
                        }
                    }

                    ImGui.EndCombo();
                }

                ImGui.SameLine(0f, itemGap);
                if (OmniControls.SmallButton($"{testSoundLabel}##drTestSound", false))
                {
                    PlayConfiguredSound(config.SoundEffectID);
                }
            }

            ImGui.TableNextColumn();

            // 第 2 行：图标时间轴提醒 + 布局选择（详细/简洁）+ 显示时机
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var showFloating = config.ShowFloatingAlert;
            if (OmniControls.Checkbox($"{floatingLabel}##drFloating", ref showFloating))
            {
                config.ShowFloatingAlert = showFloating;
                if (!showFloating)
                {
                    overlay.SetInteractivePreview(false);
                }

                changed = true;
            }

            ImGui.SameLine(0f, helpGap);
            OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.ShowFloatingAlert.Help"), referenceText: floatingLabel);

            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.ShowFloatingAlert))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(layoutLabel);
                ImGui.SameLine(0f, itemGap);
                var currentLayoutName = config.LayoutStyle == AlertLayoutStyle.Detailed ? detailedLabel : compactLabel;
                if (OmniControls.BeginCombo("##drLayoutStyle", currentLayoutName, layoutComboW))
                {
                    if (ImGui.Selectable(detailedLabel, config.LayoutStyle == AlertLayoutStyle.Detailed))
                    {
                        config.LayoutStyle = AlertLayoutStyle.Detailed;
                        changed            = true;
                    }

                    if (ImGui.Selectable(compactLabel, config.LayoutStyle == AlertLayoutStyle.Compact))
                    {
                        config.LayoutStyle = AlertLayoutStyle.Compact;
                        changed            = true;
                    }

                    ImGui.EndCombo();
                }

                if (config.LayoutStyle == AlertLayoutStyle.Compact)
                {
                    ImGui.SameLine(0f, itemGap);
                    var currentDirName = config.CompactVertical ? vertLabel : horizLabel;
                    if (OmniControls.BeginCombo("##drCompactDir", currentDirName, dirComboW))
                    {
                        if (ImGui.Selectable(horizLabel, !config.CompactVertical))
                        {
                            config.CompactVertical = false;
                            changed                = true;
                        }

                        if (ImGui.Selectable(vertLabel, config.CompactVertical))
                        {
                            config.CompactVertical = true;
                            changed                = true;
                        }

                        ImGui.EndCombo();
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(dirLabel);
                    }
                }
            }

            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.ShowFloatingAlert))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(displayModeLabel);
                ImGui.SameLine(0f, itemGap);
                var currentModeName = config.AlwaysShowTimelineInCombat ? modeAlwaysLabel : modeUrgentLabel;
                if (OmniControls.BeginCombo("##drDisplayMode", currentModeName, modeComboW))
                {
                    if (ImGui.Selectable(modeAlwaysLabel, config.AlwaysShowTimelineInCombat))
                    {
                        config.AlwaysShowTimelineInCombat = true;
                        changed                           = true;
                    }

                    if (ImGui.Selectable(modeUrgentLabel, !config.AlwaysShowTimelineInCombat))
                    {
                        config.AlwaysShowTimelineInCombat = false;
                        changed                           = true;
                    }

                    ImGui.EndCombo();
                }
            }

            // 第 3 行：预览按钮 + 锁定/重置位置 + 缩放
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.ShowFloatingAlert))
            {
                if (OmniControls.SmallButton($"{previewBtnLabel}##drTogglePreview", overlay.IsInteractivePreviewActive))
                {
                    overlay.SetInteractivePreview(!overlay.IsInteractivePreviewActive);
                }
            }

            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.ShowFloatingAlert))
            {
                var lockFloating = config.LockFloatingAlert;
                if (OmniControls.Checkbox($"{lockLabel}##drLockFloating", ref lockFloating))
                {
                    config.LockFloatingAlert = lockFloating;
                    if (!lockFloating)
                    {
                        overlay.RequestPositionSync();
                    }

                    changed = true;
                }

                ImGui.SameLine(0f, helpGap);
                OmniControls.HelpIcon(OmniLoc.Get(module, "Feature.DotReminder.LockFloatingAlert.Help"), referenceText: lockLabel);

                ImGui.SameLine(0f, itemGap);
                if (OmniControls.SmallButton($"{resetPosLabel}##drResetFloatPos", false))
                {
                    config.FloatingAlertOffset = DefaultFloatingAlertOffset;
                    overlay.RequestPositionSync();
                    changed = true;
                }
            }

            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.ShowFloatingAlert))
            {
                var floatScale = config.FloatingAlertScale;
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(scaleLabel);
                OmniControls.SameLineOrWrap(sliderWidth, itemGap);
                if (OmniControls.SliderFloat(
                        "##drFloatingScale",
                        ref floatScale,
                        MIN_FLOATING_ALERT_SCALE,
                        MAX_FLOATING_ALERT_SCALE,
                        "%.2fx",
                        sliderWidth))
                {
                    config.FloatingAlertScale = Math.Clamp(floatScale, MIN_FLOATING_ALERT_SCALE, MAX_FLOATING_ALERT_SCALE);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
            }

            // 第 4 行：队友续毒监控（可选）
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.ShowFloatingAlert))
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

            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.ShowFloatingAlert || !config.MonitorPartyDots))
            {
                var currentPartyMode = config.PartyAlwaysShow ? partyAlwaysLabel : partyUrgentLabel;
                if (OmniControls.BeginCombo("##drPartyMode", currentPartyMode, partyComboW))
                {
                    if (ImGui.Selectable(partyUrgentLabel, !config.PartyAlwaysShow))
                    {
                        config.PartyAlwaysShow = false;
                        changed                = true;
                    }

                    if (ImGui.Selectable(partyAlwaysLabel, config.PartyAlwaysShow))
                    {
                        config.PartyAlwaysShow = true;
                        changed                = true;
                    }

                    ImGui.EndCombo();
                }
            }

            ImGui.TableNextColumn();
            return changed;
        }

        private static bool DrawPresetsSection
        (
            DotReminder module,
            Settings    config
        )
        {
            var enabledCount = 0;
            for (var index = 0; index < BuiltinPresets.Length; index++)
            {
                if (config.IsPresetEnabled(BuiltinPresets[index].ID))
                {
                    enabledCount++;
                }
            }

            var headerTitle = string.Format(
                CultureInfo.CurrentCulture,
                OmniLoc.Get(module, "Feature.DotReminder.PresetsHeader"),
                enabledCount,
                BuiltinPresets.Length);
            if (!OmniControls.CollapsingHeader($"{headerTitle}##drPresetsHeader", ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                return false;
            }

            var changed = false;
            var checkWidth = OmniControls.MeasureCheckbox(string.Empty).X;
            var jobColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Job");
            var statusColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Status");
            var actionColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Action");
            var thresholdColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Threshold");
            var resetThresholdText = OmniLoc.Get(module, "Feature.DotReminder.ResetPresetThreshold");
            var jobWidth = MeasurePresetJobWidth(jobColTitle);
            var thresholdWidth = MathF.Max(
                OmniTextMeasurements.Measure(thresholdColTitle).X + ImGui.GetStyle().CellPadding.X * 2f,
                OmniControls.MeasureFloatInput(15.0f, OmniNumberFormatter.SecondsFormat("%.1f"), OmniTheme.Scale(82f)).X +
                ImGui.GetFrameHeight() + OmniTheme.Scale(8f));
            var iconSize = OmniTheme.StatusIconSize(MathF.Max(OmniTheme.Scale(22f), ImGui.GetFrameHeight()));
            var actionIconSize = new Vector2(MathF.Max(OmniTheme.Scale(22f), ImGui.GetFrameHeight()));
            var rowHeight = MathF.Max(ImGui.GetFrameHeight(), MathF.Max(iconSize.Y, actionIconSize.Y));
            var headerHeight = MathF.Max(ImGui.GetFrameHeight(), OmniTheme.SmallButtonSize().Y);
            var visibleRows = Math.Clamp(BuiltinPresets.Length, 1, 7);
            var tableHeight = MathF.Ceiling(
                headerHeight + ImGui.GetStyle().CellPadding.Y * 2f +
                (rowHeight + ImGui.GetStyle().CellPadding.Y * 2f) * visibleRows +
                OmniTheme.BorderThickness() * 2f);

            using var table = ImRaii.Table(
                "##dotReminderPresetsTable",
                5,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                new Vector2(0f, tableHeight));
            if (!table)
            {
                return false;
            }

            ImGui.TableSetupColumn("##drPresetEnable", ImGuiTableColumnFlags.WidthFixed, checkWidth);
            ImGui.TableSetupColumn(jobColTitle, ImGuiTableColumnFlags.WidthFixed, jobWidth);
            ImGui.TableSetupColumn(statusColTitle, ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(actionColTitle, ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(thresholdColTitle, ImGuiTableColumnFlags.WidthFixed, thresholdWidth);
            ImGui.TableSetupScrollFreeze(0, 1);

            OmniControls.BeginTableHeaderRow(headerHeight);
            ImGui.TableNextColumn();
            OmniControls.CenterTableItem(new Vector2(checkWidth), headerHeight);
            var allEnabled = enabledCount == BuiltinPresets.Length;
            if (OmniControls.Checkbox("##drPresetsToggleAll", ref allEnabled))
            {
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

            var secondsFormat = OmniNumberFormatter.SecondsFormat("%.1f");
            for (var index = 0; index < BuiltinPresets.Length; index++)
            {
                var preset = BuiltinPresets[index];
                using var idScope = ImRaii.PushId(preset.ID);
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
                var effectiveValue = preset.ResolveThreshold(config);
                var inputWidth = MathF.Max(OmniTheme.Scale(64f), ImGui.GetContentRegionAvail().X - (overrideValue.HasValue ? ImGui.GetFrameHeight() + OmniTheme.Scale(4f) : 0f));
                var displayValue = effectiveValue;
                OmniControls.CenterTableItem(new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight()), rowHeight);
                ImGui.SetNextItemWidth(inputWidth);
                if (OmniControls.InputFloat("##threshold", ref displayValue, 0f, 0f, secondsFormat))
                {
                    config.GetOrCreatePresetOverride(preset.ID).ThresholdSeconds = ClampThreshold(displayValue);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
                if (overrideValue.HasValue)
                {
                    ImGui.SameLine(0f, OmniTheme.Scale(4f));
                    if (OmniControls.IconButton("##resetThreshold", FontAwesomeIcon.Undo, false, new Vector2(ImGui.GetFrameHeight()), resetThresholdText))
                    {
                        config.GetOrCreatePresetOverride(preset.ID).ThresholdSeconds = null;
                        changed                                                      = true;
                    }
                }
            }

            return changed;
        }

        private bool DrawCustomRulesSection
        (
            DotReminder module,
            Settings    config
        )
        {
            var headerTitle = string.Format(
                CultureInfo.CurrentCulture,
                OmniLoc.Get(module, "Feature.DotReminder.CustomHeader"),
                config.CustomRules.Count);
            if (!OmniControls.CollapsingHeader($"{headerTitle}##drCustomHeader", ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                return false;
            }

            var changed = false;
            var idWidth = OmniTheme.Scale(92f);
            var thresholdWidth = OmniTheme.Scale(82f);
            var jobComboWidth = OmniTheme.Scale(110f);
            var itemGap = OmniTheme.Scale(6f);
            var secondsFormat = OmniNumberFormatter.SecondsFormat("%.1f");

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

            OmniControls.SameLineOrWrap(thresholdWidth + OmniTheme.Scale(68f) + itemGap, itemGap);
            ImGui.SetNextItemWidth(thresholdWidth);
            if (OmniControls.InputFloat("##drCustomThreshold", ref customThresholdInput, 0f, 0f, secondsFormat))
            {
                customThresholdInput = ClampThreshold(customThresholdInput);
            }

            ImGui.SameLine(0f, itemGap);
            if (OmniControls.SmallButton($"{OmniLoc.Get(module, "Feature.DotReminder.AddRule")}##drAddCustomRule", false))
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
                    config.CustomRules.Add(new CustomRule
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

            if (config.CustomRules.Count == 0)
            {
                return changed;
            }

            var checkWidth = OmniControls.MeasureCheckbox(string.Empty).X;
            var jobColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Job");
            var statusColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Status");
            var actionColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Action");
            var thresholdColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Threshold");
            var operationColTitle = OmniLoc.Get(module, "Feature.DotReminder.Column.Operation");
            var allJobsLabel = OmniLoc.Get(module, "Feature.DotReminder.AllJobs");
            var iconSize = OmniTheme.StatusIconSize(MathF.Max(OmniTheme.Scale(22f), ImGui.GetFrameHeight()));
            var actionIconSize = new Vector2(MathF.Max(OmniTheme.Scale(22f), ImGui.GetFrameHeight()));
            var rowHeight = MathF.Max(ImGui.GetFrameHeight(), MathF.Max(iconSize.Y, actionIconSize.Y));
            var headerHeight = MathF.Max(ImGui.GetFrameHeight(), OmniTheme.SmallButtonSize().Y);
            var visibleRows = Math.Clamp(config.CustomRules.Count, 1, 5);
            var tableHeight = MathF.Ceiling(
                headerHeight + ImGui.GetStyle().CellPadding.Y * 2f +
                (rowHeight + ImGui.GetStyle().CellPadding.Y * 2f) * visibleRows +
                OmniTheme.BorderThickness() * 2f);

            using var table = ImRaii.Table(
                "##dotReminderCustomTable",
                6,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                new Vector2(0f, tableHeight));
            if (!table)
            {
                return changed;
            }

            ImGui.TableSetupColumn("##drCustomEnable", ImGuiTableColumnFlags.WidthFixed, checkWidth);
            ImGui.TableSetupColumn(jobColTitle, ImGuiTableColumnFlags.WidthFixed, MathF.Max(MeasurePresetJobWidth(jobColTitle), ImGui.CalcTextSize(allJobsLabel).X + OmniTheme.Scale(16f)));
            ImGui.TableSetupColumn(statusColTitle, ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(actionColTitle, ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(thresholdColTitle, ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(86f));
            ImGui.TableSetupColumn(operationColTitle, ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(44f));
            ImGui.TableSetupScrollFreeze(0, 1);

            OmniControls.BeginTableHeaderRow(headerHeight);
            OmniControls.TableHeader(OmniLoc.Get(module, "Feature.DotReminder.Column.Enable"), headerHeight);
            OmniControls.TableHeader(jobColTitle, headerHeight);
            OmniControls.TableHeader(statusColTitle, headerHeight);
            OmniControls.TableHeader(actionColTitle, headerHeight);
            OmniControls.TableHeader(thresholdColTitle, headerHeight);
            OmniControls.TableHeader(operationColTitle, headerHeight);

            var deleteIndex = -1;
            for (var index = 0; index < config.CustomRules.Count; index++)
            {
                var rule = config.CustomRules[index];
                using var idScope = ImRaii.PushId(index);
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
                var buttonSize = new Vector2(MathF.Min(ImGui.GetFrameHeight(), rowHeight));
                OmniControls.CenterTableItem(buttonSize, rowHeight);
                if (OmniControls.IconButton("##delete", FontAwesomeIcon.TrashAlt, false, buttonSize, OmniLoc.Get("Common.Delete")))
                {
                    deleteIndex = index;
                }
            }

            if (deleteIndex >= 0)
            {
                config.CustomRules.RemoveAt(deleteIndex);
                changed = true;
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
