using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoUseLostAction
{
    private static class Panel
    {
        private static readonly LostActionCategory[] Categories =
        [
            LostActionCategory.Offensive,
            LostActionCategory.Defensive,
            LostActionCategory.Restorative,
            LostActionCategory.Beneficial,
            LostActionCategory.Tactical,
            LostActionCategory.Detrimental
        ];

        private static readonly Dictionary<LostActionCategory, LostActionDef[]> SkillsByCategory = BuildSkillsByCategory();

        public static bool Draw
        (
            AutoUseLostAction module,
            Settings          config
        )
        {
            var changed = false;

            var replenishLabel = OmniLoc.Get(module, "AutoReplenish");
            var autoReplenish = config.AutoReplenishFromHolster;
            if (OmniControls.Checkbox(replenishLabel, ref autoReplenish))
            {
                config.AutoReplenishFromHolster = autoReplenish;
                changed = true;
            }

            ImGui.SameLine(0f, OmniTheme.Scale(4f));
            OmniControls.HelpIcon(OmniLoc.Get(module, "AutoReplenish.Help"));

            DrawCategoryFilterBar(module);

            var visibleSkills = module.selectedCategory == 0
                ? Catalog
                : SkillsByCategory.TryGetValue(module.selectedCategory, out var group)
                    ? group
                    : Catalog;

            var checkboxHeight = MathF.Max(ImGui.GetTextLineHeight(), OmniTheme.CheckboxSize());
            var sliderHeight = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
            var rowHeight = MathF.Max(MathF.Max(checkboxHeight, sliderHeight), OmniTheme.Scale(24f));
            var itemGap = OmniTheme.Scale(6f);
            var helpGap = OmniTheme.Scale(4f);
            var nameWidth = MeasureMaxActionNameWidth(visibleSkills);
            var secondsFormat = OmniNumberFormatter.SecondsFormat("%d");

            using var cellPadding = ImRaii.PushStyle(
                ImGuiStyleVar.CellPadding,
                new Vector2(OmniTheme.Scale(8f), OmniTheme.Scale(4f)));
            using var table = ImRaii.Table(
                "##autoUseLostActionGrid",
                2,
                ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoBordersInBody,
                new Vector2(ImGui.GetContentRegionAvail().X, 0f));
            if (!table)
            {
                return changed;
            }

            for (var index = 0; index < visibleSkills.Length; index++)
            {
                if (index % 2 == 0)
                {
                    ImGui.TableNextRow();
                }

                ImGui.TableNextColumn();

                var def = visibleSkills[index];
                var entry = GetOrCreateSkillSetting(config, def);
                var enabled = entry.Enabled;
                var threshold = entry.Threshold;
                var format = def.ThresholdKind switch
                {
                    ThresholdKind.Percent => "%d%%",
                    ThresholdKind.Seconds => secondsFormat,
                    _ => "%d"
                };

                if (DrawSkillCell(
                        def,
                        ref enabled,
                        ref threshold,
                        format,
                        OmniLoc.Get(module, def.HelpKey),
                        rowHeight,
                        checkboxHeight,
                        sliderHeight,
                        itemGap,
                        helpGap,
                        nameWidth,
                        out var toggleChanged,
                        out var valueCommitted))
                {
                    entry.Enabled = enabled;
                    if (def.ThresholdKind != ThresholdKind.None)
                    {
                        entry.Threshold = Math.Clamp(threshold, def.MinValue, def.MaxValue);
                    }

                    changed |= toggleChanged || valueCommitted;
                }
            }

            return changed;
        }

        private static void DrawCategoryFilterBar(AutoUseLostAction module)
        {
            var buttonGap = ImGui.GetStyle().ItemSpacing.X;
            var allLabel = OmniLoc.Get(module, "Category.All");

            for (var index = 0; index < Categories.Length; index++)
            {
                var category = Categories[index];
                var label = GetCategoryShortName(category);
                if (index > 0)
                {
                    OmniControls.SameLineOrWrap(MeasureCategoryButtonWidth(label), buttonGap);
                }

                if (OmniControls.SmallButton($"{label}##cat_{(byte)category}", module.selectedCategory == category))
                {
                    module.selectedCategory = category;
                }
            }

            OmniControls.SameLineOrWrap(MeasureCategoryButtonWidth(allLabel), buttonGap);
            if (OmniControls.SmallButton($"{allLabel}##cat_all", module.selectedCategory == 0))
            {
                module.selectedCategory = 0;
            }
        }

        private static float MeasureCategoryButtonWidth(string label) =>
            MathF.Ceiling(MathF.Max(
                OmniTheme.SmallButtonSize().X,
                OmniTextMeasurements.Measure(label).X + ImGui.GetStyle().FramePadding.X * 2f));

        private static string GetCategoryShortName(LostActionCategory category)
        {
            if (LuminaGetter.TryGetRow<MYCTemporaryItemUICategory>((uint)category, out var row))
            {
                var shortName = row.Unknown0.ToString();
                if (!string.IsNullOrWhiteSpace(shortName))
                {
                    return shortName;
                }

                var fullName = row.Name.ToString();
                if (!string.IsNullOrWhiteSpace(fullName))
                {
                    return fullName;
                }
            }

            return category.ToString();
        }

        private static bool DrawSkillCell
        (
            LostActionDef def,
            ref bool      enabled,
            ref int       value,
            string        format,
            string        tooltip,
            float         rowHeight,
            float         checkboxHeight,
            float         sliderHeight,
            float         itemGap,
            float         helpGap,
            float         alignedNameWidth,
            out bool      toggleChanged,
            out bool      valueCommitted
        )
        {
            using var scope = ImRaii.PushId((int)def.ActionID);

            var hasAction = LuminaGetter.TryGetRow<LuminaAction>(def.ActionID, out var actionRow);
            var actionName = hasAction ? actionRow.Name.ToString() : def.ActionID.ToString();
            var rowTop = ImGui.GetCursorPosY();
            var rowScreenTop = ImGui.GetCursorScreenPos().Y;

            // 1. 勾选框
            ImGui.SetCursorPosY(rowTop + MathF.Max(0f, (rowHeight - checkboxHeight) * 0.5f));
            toggleChanged = OmniControls.Checkbox("##enable", ref enabled);

            // 2. 技能图标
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

            // 3. 技能名（按整行几何中心绘制，避免继承 Checkbox 基线偏移）
            ImGui.SameLine(0f, itemGap);
            ImGui.SetCursorPosY(rowTop);
            var nameScreenOrigin = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(alignedNameWidth, rowHeight));
            var textHeight = ImGui.GetTextLineHeight();
            ImGui.GetWindowDrawList().AddText(
                new Vector2(nameScreenOrigin.X, rowScreenTop + (rowHeight - textHeight) * 0.5f),
                OmniTheme.Color(OmniTheme.Tokens.Text, ImGui.GetStyle().Alpha),
                actionName);

            var sliderChanged = false;
            valueCommitted = false;

            if (def.ThresholdKind != ThresholdKind.None)
            {
                // 4. 阈值滑条
                ImGui.SameLine(0f, itemGap);
                ImGui.SetCursorPosY(rowTop + MathF.Max(0f, (rowHeight - sliderHeight) * 0.5f));
                var helpReserve = helpGap + OmniControls.HelpIconSize().X;
                var sliderWidth = MathF.Max(OmniTheme.Scale(72f), ImGui.GetContentRegionAvail().X - helpReserve);

                using (ImRaii.Disabled(!enabled))
                {
                    sliderChanged = OmniControls.SliderInt("##value", ref value, def.MinValue, def.MaxValue, format, sliderWidth);
                    valueCommitted = ImGui.IsItemDeactivatedAfterEdit();
                }

                // 5. i 信息图标
                ImGui.SameLine(0f, helpGap);
                OmniControls.HelpIcon(tooltip);
            }
            else
            {
                var helpSize = OmniControls.HelpIconSize();
                ImGui.SameLine(0f, helpGap);
                ImGui.SetCursorPosY(rowTop + MathF.Max(0f, (rowHeight - helpSize.Y) * 0.5f));
                OmniControls.HelpIcon(tooltip);
            }

            ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), rowTop + rowHeight));
            return toggleChanged || sliderChanged || valueCommitted;
        }

        private static float MeasureMaxActionNameWidth(LostActionDef[] skills)
        {
            var maxWidth = 0f;
            foreach (var def in skills)
            {
                var name = LuminaGetter.TryGetRow<LuminaAction>(def.ActionID, out var actionRow)
                    ? actionRow.Name.ToString()
                    : def.ActionID.ToString();
                maxWidth = MathF.Max(maxWidth, OmniTextMeasurements.Measure(name).X);
            }

            return maxWidth;
        }

        private static Dictionary<LostActionCategory, LostActionDef[]> BuildSkillsByCategory()
        {
            var grouped = new Dictionary<LostActionCategory, List<LostActionDef>>(Categories.Length);
            foreach (var category in Categories)
            {
                grouped[category] = [];
            }

            foreach (var def in Catalog)
            {
                grouped[def.Category].Add(def);
            }

            var result = new Dictionary<LostActionCategory, LostActionDef[]>(Categories.Length);
            foreach (var pair in grouped)
            {
                result[pair.Key] = [.. pair.Value];
            }

            return result;
        }
    }
}
