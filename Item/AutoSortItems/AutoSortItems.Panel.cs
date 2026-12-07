using OmniToolbox.UI.Widgets;
using OmniToolbox.UI.Theme;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoSortItems
{
    internal sealed class Panel
    {
        private readonly List<string> categories = [];
        private readonly HashSet<string> categoryNames = new(StringComparer.Ordinal);
        private readonly HashSet<int> drawnRules = [];

        public bool Draw(Settings config)
        {
            var changed = false;
            var sortArmouryLabel = OmniLoc.Get("Feature.AutoSortItems.SortArmouryOnJobChange");
            var autoMergeLabel = OmniLoc.Get("Feature.AutoSortItems.AutoMerge");
            var saddlebagMergeButtonLabel = OmniLoc.Get("Feature.AutoSortItems.SaddlebagMergeButton");
            var helpSpacing = OmniTheme.Scale(4f);
            var helpSize = OmniControls.HelpIconSize();
            using (var optionsTable = OmniControls.SettingsTable(
                       "##autoSortItemsOptions",
                       [OmniControls.MeasureCheckbox(sortArmouryLabel),
                    OmniControls.MeasureCheckbox(autoMergeLabel),
                    OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(saddlebagMergeButtonLabel), helpSize], helpSpacing)],
                       ["##sortArmouryOnJobChange", "##autoMerge", "##saddlebagMergeButton"],
                       flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX, columnsPerRow: 3))
            {
                if (optionsTable)
                {
                    ImGui.TableNextColumn();
                    var sortArmouryOnJobChange = config.SortArmouryOnJobChange;
                    if (OmniControls.Checkbox(sortArmouryLabel, ref sortArmouryOnJobChange))
                    {
                        config.SortArmouryOnJobChange = sortArmouryOnJobChange;
                        changed                       = true;
                    }

                    ImGui.TableNextColumn();
                    var autoMerge = config.AutoMerge;
                    if (OmniControls.Checkbox(autoMergeLabel, ref autoMerge))
                    {
                        config.AutoMerge = autoMerge;
                        changed          = true;
                    }

                    ImGui.TableNextColumn();
                    var showSaddlebagMergeButton = config.ShowSaddlebagMergeButton;
                    if (OmniControls.Checkbox(saddlebagMergeButtonLabel, ref showSaddlebagMergeButton))
                    {
                        config.ShowSaddlebagMergeButton = showSaddlebagMergeButton;
                        changed                         = true;
                    }
                    ImGui.SameLine(0f, helpSpacing);
                    OmniControls.HelpIcon(
                        OmniLoc.Get("Feature.AutoSortItems.SaddlebagMergeButtonHelp"),
                        referenceText: saddlebagMergeButtonLabel);
                }
            }

            var rowContentHeight = MathF.Max(
                OmniTheme.CheckboxSize(),
                MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight()));
            var deleteLabel = OmniLoc.Get("Feature.AutoSortItems.DeleteRule");
            var deleteSize = OmniControls.CompactButtonSize(deleteLabel);
            var tabLabel = OmniLoc.Get("Feature.AutoSortItems.Tab");
            var tabWidth = OmniTheme.CheckboxSize() + ImGui.GetStyle().ItemInnerSpacing.X + OmniTextMeasurements.Measure(tabLabel).X;
            var rules = config.Rules!;
            var enableColumnWidth = OmniControls.MeasureCheckbox(string.Empty).X;
            var categoryWidth = MeasureRuleOptions(AutoSortItems.Categories);
            var conditionWidth = MeasureRuleOptions(AutoSortItems.Conditions);
            var orderWidth = MeasureRuleOptions(AutoSortItems.Orders);
            ReadOnlySpan<string> labels = ["##enabled", OmniLoc.Get("Feature.AutoSortItems.Column.Category"),
            OmniLoc.Get("Feature.AutoSortItems.Column.Condition"), OmniLoc.Get("Feature.AutoSortItems.Column.Actions")];
            categories.Clear();
            categoryNames.Clear();
            var hasCategories = false;
            var allCategoriesEnabled = true;
            foreach (var rule in rules)
                if (rule.Category is { } category)
                {
                    hasCategories = true;
                    allCategoriesEnabled &= rule.Enabled;
                    if (categoryNames.Add(category))
                        categories.Add(category);
                }
            var visibleRowCount = Math.Min(6, rules.Count + categories.Count);
            var tableHeight = OmniTheme.SmallButtonSize().Y +
                              rowContentHeight * visibleRowCount +
                              ImGui.GetStyle().CellPadding.Y * (visibleRowCount + 1) * 2f +
                              ImGui.GetStyle().FrameBorderSize * 2f;
            using (var table = OmniControls.DataTable(
                "##autoSortItemsRules", labels,
                [enableColumnWidth, categoryWidth, MathF.Max(conditionWidth, orderWidth), MathF.Max(deleteSize.X, tabWidth)],
                [enableColumnWidth, categoryWidth, conditionWidth + ImGui.GetStyle().ItemSpacing.X + orderWidth,
                MathF.Max(deleteSize.X, tabWidth)], out var detailLayout,
                ImGuiTableFlags.Borders |
                ImGuiTableFlags.RowBg |
                ImGuiTableFlags.ScrollY |
                ImGuiTableFlags.SizingStretchProp,
                new Vector2(ImGui.GetContentRegionAvail().X, tableHeight), stretchColumn: 1))
            {
                if (table)
                {
                    ImGui.TableSetupScrollFreeze(0, 1);
                    OmniControls.BeginTableHeaderRow();
                    ImGui.TableNextColumn();
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
                    var allEnabled = hasCategories && allCategoriesEnabled;
                    if (!detailLayout)
                        OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), OmniTheme.SmallButtonSize().Y);
                    if (OmniControls.Checkbox("##allEnabled", ref allEnabled))
                    {
                        SetAllCategoriesEnabled(config, allEnabled);
                        changed = true;
                    }
                    if (!detailLayout)
                    {
                        OmniControls.TableHeader(labels[1]);
                        OmniControls.TableHeader(labels[2]);
                        OmniControls.TableHeader(labels[3]);
                        ImGui.TableSetColumnIndex(2);
                        if (ImGui.GetContentRegionAvail().X < conditionWidth + ImGui.GetStyle().ItemSpacing.X + orderWidth)
                            rowContentHeight = rowContentHeight * 2f + ImGui.GetStyle().ItemSpacing.Y;
                    }

                    var removeIndex = -1;
                    drawnRules.Clear();
                    foreach (var category in categories)
                    {
                        DrawCategoryHeader(config, category, rowContentHeight, detailLayout, ref changed);
                        for (var index = 0; index < rules.Count; index++)
                        {
                            if (rules[index].Category == category)
                            {
                                DrawRule(config, index, rowContentHeight, deleteSize, detailLayout, ref removeIndex, ref changed);
                                drawnRules.Add(index);
                            }
                        }
                    }

                    for (var index = 0; index < rules.Count; index++)
                    {
                        if (!drawnRules.Contains(index))
                        {
                            DrawRule(config, index, rowContentHeight, deleteSize, detailLayout, ref removeIndex, ref changed);
                        }
                    }

                    if (removeIndex >= 0)
                    {
                        rules.RemoveAt(removeIndex);
                        changed = true;
                    }
                }
            }

            if (OmniControls.SmallButton(OmniLoc.Get("Feature.AutoSortItems.AddRule"), false))
            {
                config.Rules!.Add(new());
                changed = true;
            }

            return changed;
        }

        private static void DrawCategoryHeader
        (
            Settings config,
            string   category,
            float    rowContentHeight,
            bool     detailLayout,
            ref bool changed
        )
        {
            using var id = ImRaii.PushId(category);
            ImGui.TableNextRow(ImGuiTableRowFlags.None, detailLayout ? 0f : rowContentHeight);
            ImGui.TableSetColumnIndex(0);
            ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
            var categoryLabel = GetRuleOptionLabel(category, AutoSortItems.Categories);
            var enabled = IsCategoryEnabled(config, category);
            if (!detailLayout)
                OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowContentHeight);
            if (OmniControls.Checkbox($"##{category}Enabled", ref enabled))
            {
                SetCategoryEnabled(config, category, enabled);
                changed = true;
            }

            if (detailLayout)
                OmniControls.SameLineOrWrap(OmniTextMeasurements.Measure(categoryLabel).X);
            else
                ImGui.TableSetColumnIndex(1);
            ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
            if (!detailLayout)
                OmniControls.CenterTableItem(
                new Vector2(OmniTextMeasurements.Measure(categoryLabel).X, ImGui.GetFrameHeight()),
                rowContentHeight);
            ImGui.AlignTextToFramePadding();
            using (ImRaii.TextWrapPos(0f))
                ImGui.TextUnformatted(categoryLabel);

            if (!detailLayout)
            {
                ImGui.TableSetColumnIndex(2);
                ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
                ImGui.TableSetColumnIndex(3);
                ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
            }
            if (AutoSortItems.SupportsTab(category))
            {
                var tabLabel = OmniLoc.Get("Feature.AutoSortItems.Tab");
                var tab = GetCategoryHeader(config, category).Tab;
                if (detailLayout)
                    OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(tabLabel).X);
                else
                    OmniControls.CenterTableItem(
                    new Vector2(
                        OmniTheme.CheckboxSize() + ImGui.GetStyle().ItemInnerSpacing.X + OmniTextMeasurements.Measure(tabLabel).X,
                        OmniTheme.CheckboxSize()),
                    rowContentHeight);
                if (OmniControls.Checkbox($"{tabLabel}##tab", ref tab))
                {
                    SetCategoryTab(config, category, tab);
                    changed = true;
                }
            }
        }

        private static void DrawRule
        (
            Settings config,
            int      index,
            float    rowContentHeight,
            Vector2  deleteSize,
            bool     detailLayout,
            ref int  removeIndex,
            ref bool changed
        )
        {
            var rule = config.Rules![index];
            using var id = ImRaii.PushId(index);
            ImGui.TableNextRow(ImGuiTableRowFlags.None, detailLayout ? 0f : rowContentHeight);
            if (!detailLayout)
                ImGui.TableNextColumn();
            OmniControls.NextTableField(OmniLoc.Get("Feature.AutoSortItems.Column.Category"), detailLayout);
            var categoryWidth = ImGui.GetContentRegionAvail().X;
            if (!detailLayout)
                OmniControls.CenterTableItem(new Vector2(categoryWidth, ImGui.GetFrameHeight()), rowContentHeight);
            var rowChanged = DrawRuleCombo("category", rule.Category, AutoSortItems.Categories, categoryWidth, out var category);

            OmniControls.NextTableField(OmniLoc.Get("Feature.AutoSortItems.Column.Condition"), detailLayout);
            var conditionSpacing = ImGui.GetStyle().ItemSpacing.X;
            var conditionWidth = MathF.Max(1f, (ImGui.GetContentRegionAvail().X - conditionSpacing) * 0.5f);
            if (!detailLayout)
                OmniControls.CenterTableItem(
                new Vector2(conditionWidth * 2f + conditionSpacing, ImGui.GetFrameHeight()),
                rowContentHeight);
            rowChanged |= DrawRuleCombo("condition", rule.Condition, AutoSortItems.Conditions, conditionWidth, out var condition);
            var orderPreview = GetRuleOptionLabel(rule.Order, AutoSortItems.Orders);
            OmniControls.SameLineOrWrap(OmniControls.MeasureCombo(orderPreview, conditionWidth).X, conditionSpacing);
            rowChanged |= DrawRuleCombo("order", rule.Order, AutoSortItems.Orders, conditionWidth, out var order);
            if (rowChanged)
            {
                config.Rules[index] = rule with
                {
                    Enabled = string.Equals(category, rule.Category, StringComparison.Ordinal)
                        ? rule.Enabled
                        : IsCategoryEnabled(config, category),
                    Category = category,
                    Condition = condition,
                    Order = order
                };
                changed             = true;
            }

            OmniControls.NextTableField(OmniLoc.Get("Feature.AutoSortItems.Column.Actions"), detailLayout);
            if (!detailLayout)
                OmniControls.CenterTableItem(deleteSize, rowContentHeight);
            if (OmniControls.SmallButton(
                    $"{OmniLoc.Get("Feature.AutoSortItems.DeleteRule")}##delete",
                    false,
                    deleteSize))
            {
                removeIndex = index;
            }
        }

        private static Settings.CategoryHeader GetCategoryHeader
        (
            Settings config,
            string   category
        ) =>
            config.CategoryHeaders!.FirstOrDefault(header => header.Category == category) ??
            new(category, category is "inventory" or "saddlebag" or "rightsaddlebag");

        private static bool IsCategoryEnabled
        (
            Settings config,
            string?  category
        ) =>
            category is null ||
            !config.Rules!.Any(rule => string.Equals(rule.Category, category, StringComparison.Ordinal)) ||
            config.Rules!.Any(rule =>
                rule.Enabled && string.Equals(rule.Category, category, StringComparison.Ordinal));

        private static void SetCategoryEnabled
        (
            Settings config,
            string   category,
            bool     enabled
        )
        {
            for (var index = 0; index < config.Rules!.Count; index++)
            {
                if (string.Equals(config.Rules[index].Category, category, StringComparison.Ordinal))
                {
                    config.Rules[index] = config.Rules[index] with
                    {
                        Enabled = enabled
                    };
                }
            }
        }

        private static void SetAllCategoriesEnabled
        (
            Settings config,
            bool     enabled
        )
        {
            for (var index = 0; index < config.Rules!.Count; index++)
            {
                if (config.Rules[index].Category is not null)
                {
                    config.Rules[index] = config.Rules[index] with
                    {
                        Enabled = enabled
                    };
                }
            }
        }

        private static void SetCategoryTab
        (
            Settings config,
            string   category,
            bool     tab
        )
        {
            for (var index = 0; index < config.CategoryHeaders!.Count; index++)
            {
                if (config.CategoryHeaders[index].Category == category)
                {
                    config.CategoryHeaders[index] = new(category, tab);
                    return;
                }
            }

            config.CategoryHeaders.Add(new(category, tab));
        }

        private static string GetRuleOptionLabel
        (
            string?                                 category,
            IReadOnlyList<AutoSortItems.RuleOption> options
        ) =>
            options.FirstOrDefault(option => option.Key == category) is { } option
                ? OmniLoc.Get(option.LocalizationKey)
                : OmniLoc.Get("Feature.AutoSortItems.Unset");

        private static bool DrawRuleCombo
        (
            string                                  id,
            string?                                 current,
            IReadOnlyList<AutoSortItems.RuleOption> options,
            float                                   width,
            out string?                             selected
        )
        {
            selected = current;
            var preview = options.FirstOrDefault(option => option.Key == current) is { } selectedOption
                ? OmniLoc.Get(selectedOption.LocalizationKey)
                : OmniLoc.Get("Feature.AutoSortItems.Unset");
            if (!OmniControls.BeginCombo($"##{id}", preview, width))
            {
                return false;
            }

            var changed = false;
            foreach (var option in options)
            {
                if (ImGui.Selectable(OmniLoc.Get(option.LocalizationKey), current == option.Key))
                {
                    selected = option.Key;
                    changed  = true;
                }
            }

            ImGui.EndCombo();
            return changed;
        }

        private static float MeasureRuleOptions(IReadOnlyList<AutoSortItems.RuleOption> options)
        {
            var width = OmniControls.MeasureCombo(OmniLoc.Get("Feature.AutoSortItems.Unset")).X;
            foreach (var option in options)
                width = MathF.Max(width, OmniControls.MeasureCombo(OmniLoc.Get(option.LocalizationKey)).X);
            return width;
        }

    }

}
