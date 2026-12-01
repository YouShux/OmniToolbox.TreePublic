using OmenTools.Interop.Game.Lumina;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoUseVariantAction
{
    private static class Panel
    {
        private static readonly uint[] DisplayActionIDs =
        [
            ACTION_VARIANT_CURE_MERCHANT,
            ACTION_VARIANT_SPIRIT_DART_MERCHANT,
            ACTION_VARIANT_ULTIMATUM,
            ACTION_VARIANT_RAMPART_MERCHANT,
            ACTION_VARIANT_EAGLE_EYE_SHOT,
            ACTION_VARIANT_RAISE
        ];

        public static bool Draw
        (
            AutoUseVariantAction module,
            Settings             config
        )
        {
            var changed = false;
            var checkboxHeight = MathF.Max(ImGui.GetTextLineHeight(), OmniTheme.CheckboxSize());
            var sliderHeight = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
            var rowHeight = MathF.Max(MathF.Max(checkboxHeight, sliderHeight), OmniTheme.Scale(24f));
            var itemGap = OmniTheme.Scale(6f);
            var helpGap = OmniTheme.Scale(4f);
            var nameWidth = MeasureMaxActionNameWidth();
            var secondsFormat = OmniNumberFormatter.SecondsFormat("%d");

            using var cellPadding = ImRaii.PushStyle(
                ImGuiStyleVar.CellPadding,
                new Vector2(OmniTheme.Scale(8f), OmniTheme.Scale(4f)));
            using var table = ImRaii.Table(
                "##autoUseVariantActionGrid",
                2,
                ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoBordersInBody,
                new Vector2(ImGui.GetContentRegionAvail().X, 0f));
            if (!table)
            {
                return false;
            }

            // 第 1 行：多变治疗 | 多变精神镖
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var enableCure = config.EnableCure;
            var cureThreshold = config.CureHpThreshold;
            if (DrawSkillCell(
                    "cure",
                    ACTION_VARIANT_CURE_MERCHANT,
                    ref enableCure,
                    ref cureThreshold,
                    MIN_CURE_HP_THRESHOLD,
                    MAX_CURE_HP_THRESHOLD,
                    "%d%%",
                    OmniLoc.Get(module, "Cure.Help"),
                    rowHeight,
                    checkboxHeight,
                    sliderHeight,
                    itemGap,
                    helpGap,
                    nameWidth,
                    out var cureToggleChanged,
                    out var cureValueCommitted))
            {
                config.EnableCure = enableCure;
                config.CureHpThreshold = Math.Clamp(cureThreshold, MIN_CURE_HP_THRESHOLD, MAX_CURE_HP_THRESHOLD);
                changed |= cureToggleChanged || cureValueCommitted;
            }

            ImGui.TableNextColumn();
            var enableSpiritDart = config.EnableSpiritDart;
            var spiritDartMinHp = config.SpiritDartMinTargetHpPercent;
            if (DrawSkillCell(
                    "spiritDart",
                    ACTION_VARIANT_SPIRIT_DART_MERCHANT,
                    ref enableSpiritDart,
                    ref spiritDartMinHp,
                    0,
                    MAX_TARGET_HP_PERCENT,
                    "%d%%",
                    OmniLoc.Get(module, "SpiritDart.Help"),
                    rowHeight,
                    checkboxHeight,
                    sliderHeight,
                    itemGap,
                    helpGap,
                    nameWidth,
                    out var dartToggleChanged,
                    out var dartValueCommitted))
            {
                config.EnableSpiritDart = enableSpiritDart;
                config.SpiritDartMinTargetHpPercent = Math.Clamp(spiritDartMinHp, 0, MAX_TARGET_HP_PERCENT);
                changed |= dartToggleChanged || dartValueCommitted;
            }

            // 第 2 行：多变最后通牒 | 多变铁壁
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var enableUltimatum = config.EnableUltimatum;
            var ultimatumRefresh = config.UltimatumRefreshSeconds;
            if (DrawSkillCell(
                    "ultimatum",
                    ACTION_VARIANT_ULTIMATUM,
                    ref enableUltimatum,
                    ref ultimatumRefresh,
                    0,
                    MAX_BUFF_REFRESH_SECONDS,
                    secondsFormat,
                    OmniLoc.Get(module, "Ultimatum.Help"),
                    rowHeight,
                    checkboxHeight,
                    sliderHeight,
                    itemGap,
                    helpGap,
                    nameWidth,
                    out var ultimatumToggleChanged,
                    out var ultimatumValueCommitted))
            {
                config.EnableUltimatum = enableUltimatum;
                config.UltimatumRefreshSeconds = Math.Clamp(ultimatumRefresh, 0, MAX_BUFF_REFRESH_SECONDS);
                changed |= ultimatumToggleChanged || ultimatumValueCommitted;
            }

            ImGui.TableNextColumn();
            var enableRampart = config.EnableRampart;
            var rampartRefresh = config.RampartRefreshSeconds;
            if (DrawSkillCell(
                    "rampart",
                    ACTION_VARIANT_RAMPART_MERCHANT,
                    ref enableRampart,
                    ref rampartRefresh,
                    0,
                    MAX_BUFF_REFRESH_SECONDS,
                    secondsFormat,
                    OmniLoc.Get(module, "Rampart.Help"),
                    rowHeight,
                    checkboxHeight,
                    sliderHeight,
                    itemGap,
                    helpGap,
                    nameWidth,
                    out var rampartToggleChanged,
                    out var rampartValueCommitted))
            {
                config.EnableRampart = enableRampart;
                config.RampartRefreshSeconds = Math.Clamp(rampartRefresh, 0, MAX_BUFF_REFRESH_SECONDS);
                changed |= rampartToggleChanged || rampartValueCommitted;
            }

            // 第 3 行：多变锐眼追击 | 多变复活
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var enableEagleEye = config.EnableEagleEyeShot;
            var eagleEyeMinHp = config.EagleEyeShotMinTargetHpPercent;
            if (DrawSkillCell(
                    "eagleEyeShot",
                    ACTION_VARIANT_EAGLE_EYE_SHOT,
                    ref enableEagleEye,
                    ref eagleEyeMinHp,
                    0,
                    MAX_TARGET_HP_PERCENT,
                    "%d%%",
                    OmniLoc.Get(module, "EagleEyeShot.Help"),
                    rowHeight,
                    checkboxHeight,
                    sliderHeight,
                    itemGap,
                    helpGap,
                    nameWidth,
                    out var eagleToggleChanged,
                    out var eagleValueCommitted))
            {
                config.EnableEagleEyeShot = enableEagleEye;
                config.EagleEyeShotMinTargetHpPercent = Math.Clamp(eagleEyeMinHp, 0, MAX_TARGET_HP_PERCENT);
                changed |= eagleToggleChanged || eagleValueCommitted;
            }

            ImGui.TableNextColumn();
            var enableRaise = config.EnableRaise;
            var raiseDelay = config.RaiseDelaySeconds;
            if (DrawSkillCell(
                    "raise",
                    ACTION_VARIANT_RAISE,
                    ref enableRaise,
                    ref raiseDelay,
                    0,
                    MAX_RAISE_DELAY_SECONDS,
                    secondsFormat,
                    OmniLoc.Get(module, "Raise.Help"),
                    rowHeight,
                    checkboxHeight,
                    sliderHeight,
                    itemGap,
                    helpGap,
                    nameWidth,
                    out var raiseToggleChanged,
                    out var raiseValueCommitted))
            {
                config.EnableRaise = enableRaise;
                config.RaiseDelaySeconds = Math.Clamp(raiseDelay, 0, MAX_RAISE_DELAY_SECONDS);
                changed |= raiseToggleChanged || raiseValueCommitted;
            }

            return changed;
        }

        private static bool DrawSkillCell
        (
            string   id,
            uint     actionID,
            ref bool enabled,
            ref int  value,
            int      min,
            int      max,
            string   format,
            string   tooltip,
            float    rowHeight,
            float    checkboxHeight,
            float    sliderHeight,
            float    itemGap,
            float    helpGap,
            float    alignedNameWidth,
            out bool toggleChanged,
            out bool valueCommitted
        )
        {
            using var scope = ImRaii.PushId(id);

            var hasAction = LuminaGetter.TryGetRow<LuminaAction>(actionID, out var actionRow);
            var actionName = hasAction ? actionRow.Name.ToString() : actionID.ToString();
            var rowTop = ImGui.GetCursorPosY();
            var rowScreenTop = ImGui.GetCursorScreenPos().Y;

            // 1. 勾选框
            ImGui.SetCursorPosY(rowTop + MathF.Max(0f, (rowHeight - checkboxHeight) * 0.5f));
            toggleChanged = OmniControls.Checkbox("##enable", ref enabled);

            // 2. 技能图标（统一使用 OmniTheme.ActionIconSize，并垂直居中于行高，不改变勾选框等其余控件位置）
            ImGui.SameLine(0f, itemGap);
            var iconSize = new Vector2(OmniTheme.ActionIconSize());
            ImGui.SetCursorPosY(rowTop + MathF.Max(0f, (rowHeight - iconSize.Y) * 0.5f));
            if (hasAction)
            {
                FramedGameIcon.DrawAction(actionRow, iconSize);
            }
            else
            {
                ImGui.Dummy(iconSize);
            }

            // 3. 技能名（按整行几何中心直接绘制，避免继承 Checkbox 的 CurrLineTextBaseOffset 造成偏下）
            ImGui.SameLine(0f, itemGap);
            ImGui.SetCursorPosY(rowTop);
            var nameScreenOrigin = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(alignedNameWidth, rowHeight));
            var textHeight = ImGui.GetTextLineHeight();
            ImGui.GetWindowDrawList().AddText(
                new Vector2(nameScreenOrigin.X, rowScreenTop + (rowHeight - textHeight) * 0.5f),
                OmniTheme.Color(OmniTheme.Tokens.Text, ImGui.GetStyle().Alpha),
                actionName);

            // 4. 滚动条（为右侧 i 信息图标预留宽度，不换行）
            ImGui.SameLine(0f, itemGap);
            ImGui.SetCursorPosY(rowTop + MathF.Max(0f, (rowHeight - sliderHeight) * 0.5f));
            var helpReserve = helpGap + OmniControls.HelpIconSize().X;
            var sliderWidth = MathF.Max(OmniTheme.Scale(72f), ImGui.GetContentRegionAvail().X - helpReserve);

            var sliderChanged = false;
            valueCommitted = false;
            using (ImRaii.Disabled(!enabled))
            {
                sliderChanged = OmniControls.SliderInt("##value", ref value, min, max, format, sliderWidth);
                valueCommitted = ImGui.IsItemDeactivatedAfterEdit();
            }

            // 5. i 信息图标（以紧邻滚动条的垂直中心自动对齐，仅悬停 i 图标时显示悬浮说明）
            ImGui.SameLine(0f, helpGap);
            OmniControls.HelpIcon(tooltip);

            ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), rowTop + rowHeight));
            return toggleChanged || sliderChanged || valueCommitted;
        }

        private static float MeasureMaxActionNameWidth()
        {
            var maxWidth = 0f;
            foreach (var actionID in DisplayActionIDs)
            {
                var name = LuminaGetter.TryGetRow<LuminaAction>(actionID, out var actionRow)
                    ? actionRow.Name.ToString()
                    : actionID.ToString();
                maxWidth = MathF.Max(maxWidth, OmniTextMeasurements.Measure(name).X);
            }

            return maxWidth;
        }
    }
}
