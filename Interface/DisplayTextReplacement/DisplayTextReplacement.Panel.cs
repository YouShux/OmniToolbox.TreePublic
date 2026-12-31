using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class DisplayTextReplacement
{
    private static class Panel
    {
        private const int MAX_RULE_TEXT_LENGTH = 128;

        private static string        newSource = string.Empty;
        private static string        newTarget = string.Empty;
        private static TextMatchMode newMode   = TextMatchMode.Contains;

        public static bool Draw(DisplayTextReplacement module, Settings config)
        {
            var changed = DrawScopeSection(module, config);
            OmniControls.VerticalGap(OmniTheme.Scale(10f));
            changed |= DrawAddRuleBar(module, config);
            OmniControls.VerticalGap(OmniTheme.Scale(8f));
            changed |= DrawRuleTable(module, config);
            return changed;
        }

        private static bool DrawScopeSection(DisplayTextReplacement module, Settings config)
        {
            var changed       = false;
            var gameUILabel   = OmniLoc.Get(module, "Scope.GameUI");
            var pluginUILabel = OmniLoc.Get(module, "Scope.PluginUI");
            var pluginUIHelp  = OmniLoc.Get(module, "Scope.PluginUI.Help");
            var helpSpacing   = ImGui.GetStyle().ItemInnerSpacing.X;

            using (var mainTable = OmniControls.SettingsTable(
                       "##displayTextReplacementMainScopes",
                       [
                           OmniControls.MeasureCheckbox(gameUILabel),
                           OmniControls.MeasureGroup(
                               [OmniControls.MeasureCheckbox(pluginUILabel), OmniControls.HelpIconSize()],
                               helpSpacing)
                       ],
                       ["##scopeGameUI", "##scopePluginUI"],
                       flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
                       columnsPerRow: 2))
            {
                if (mainTable)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var replaceGameUI = config.ReplaceGameUI;
                    if (OmniControls.Checkbox(gameUILabel, ref replaceGameUI))
                    {
                        config.ReplaceGameUI = replaceGameUI;
                        changed              = true;
                    }

                    ImGui.TableNextColumn();
                    var replacePluginUI = config.ReplacePluginUI;
                    if (OmniControls.Checkbox(pluginUILabel, ref replacePluginUI))
                    {
                        config.ReplacePluginUI = replacePluginUI;
                        changed                = true;
                    }

                    OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X, helpSpacing);
                    OmniControls.HelpIcon(pluginUIHelp, referenceText: pluginUILabel);
                }
            }

            if (config.ReplaceGameUI)
            {
                var interfaceLabel   = OmniLoc.Get(module, "Scope.GameInterfaceNodes");
                var namePlateLabel   = OmniLoc.Get(module, "Scope.GameNamePlates");
                var chatLabel        = OmniLoc.Get(module, "Scope.GameChatLog");
                var flyTextLabel     = OmniLoc.Get(module, "Scope.GameFlyText");
                var partyBannerLabel = OmniLoc.Get(module, "Scope.GamePartyBanner");

                using var indent = ImRaii.PushIndent(OmniTheme.Scale(14f));
                using var subTable = OmniControls.SettingsTable(
                    "##displayTextReplacementGameSubScopes",
                    [
                        OmniControls.MeasureCheckbox(interfaceLabel),
                        OmniControls.MeasureCheckbox(namePlateLabel),
                        OmniControls.MeasureCheckbox(chatLabel),
                        OmniControls.MeasureCheckbox(flyTextLabel),
                        OmniControls.MeasureCheckbox(partyBannerLabel)
                    ],
                    ["##subInterface", "##subNamePlate", "##subChat", "##subFlyText", "##subBanner"],
                    flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
                    columnsPerRow: 5);
                if (subTable)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var nodes = config.GameInterfaceNodes;
                    if (OmniControls.Checkbox(interfaceLabel, ref nodes))
                    {
                        config.GameInterfaceNodes = nodes;
                        changed                   = true;
                    }

                    ImGui.TableNextColumn();
                    var namePlates = config.GameNamePlates;
                    if (OmniControls.Checkbox(namePlateLabel, ref namePlates))
                    {
                        config.GameNamePlates = namePlates;
                        changed               = true;
                    }

                    ImGui.TableNextColumn();
                    var chatLog = config.GameChatLog;
                    if (OmniControls.Checkbox(chatLabel, ref chatLog))
                    {
                        config.GameChatLog = chatLog;
                        changed            = true;
                    }

                    ImGui.TableNextColumn();
                    var flyText = config.GameFlyText;
                    if (OmniControls.Checkbox(flyTextLabel, ref flyText))
                    {
                        config.GameFlyText = flyText;
                        changed            = true;
                    }

                    ImGui.TableNextColumn();
                    var bannerParty = config.GamePartyBanner;
                    if (OmniControls.Checkbox(partyBannerLabel, ref bannerParty))
                    {
                        config.GamePartyBanner = bannerParty;
                        changed                = true;
                    }
                }
            }

            if (config.ReplacePluginUI && module.IsEnabled && module.IsPluginUIHookUnavailable)
            {
                ImGui.TextColored(OmniTheme.Tokens.Warning, OmniLoc.Get(module, "Scope.PluginUI.Unavailable"));
            }

            return changed;
        }

        private static bool DrawAddRuleBar(DisplayTextReplacement module, Settings config)
        {
            var sourceHint = OmniLoc.Get(module, "Rule.SourceHint");
            var targetHint = OmniLoc.Get(module, "Rule.TargetHint");
            var addLabel   = OmniLoc.Get(module, "Rule.Add");
            var modeWidth  = MeasureModeComboWidth(module);
            var addSize    = OmniControls.CompactButtonSize(addLabel);
            var spacing    = ImGui.GetStyle().ItemSpacing.X;
            var availWidth = ImGui.GetContentRegionAvail().X;
            var fixedWidth = modeWidth + addSize.X + spacing * 3f;
            var inputWidth = MathF.Max(OmniTheme.Scale(110f), (availWidth - fixedWidth) * 0.5f);

            OmniControls.InputTextWithHint(
                "##displayTextNewSource",
                sourceHint,
                ref newSource,
                MAX_RULE_TEXT_LENGTH,
                inputWidth);
            var submitted = ImGui.IsItemFocused() &&
                            (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));

            ImGui.SameLine();
            OmniControls.InputTextWithHint(
                "##displayTextNewTarget",
                targetHint,
                ref newTarget,
                MAX_RULE_TEXT_LENGTH,
                inputWidth);
            submitted |= ImGui.IsItemFocused() &&
                         (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));

            ImGui.SameLine();
            DrawModeCombo("##displayTextNewMode", module, ref newMode, modeWidth);

            ImGui.SameLine();
            var canAdd = !string.IsNullOrEmpty(newSource);
            using (ImRaii.Disabled(!canAdd))
            {
                if (OmniControls.SmallButton($"{addLabel}##displayTextAddRule", false, addSize))
                {
                    submitted = true;
                }
            }

            if (!submitted || !canAdd)
            {
                return false;
            }

            config.Rules.Add(new ReplacementRule
            {
                Enabled   = true,
                Source    = newSource,
                Target    = newTarget,
                MatchMode = newMode
            });
            newSource = string.Empty;
            newTarget = string.Empty;
            return true;
        }

        private static bool DrawRuleTable(DisplayTextReplacement module, Settings config)
        {
            if (config.Rules.Count == 0)
            {
                ImGui.TextDisabled(OmniLoc.Get(module, "Rule.Empty"));
                return false;
            }

            using var cellPadding = ImRaii.PushStyle(
                ImGuiStyleVar.CellPadding,
                new Vector2(
                    MathF.Max(ImGui.GetStyle().CellPadding.X, OmniTheme.Scale(6f)),
                    OmniTheme.Scale(4f)));

            var rowContentHeight = MathF.Max(
                OmniTheme.CheckboxSize(),
                MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight()));

            var sourceHeader = OmniLoc.Get(module, "Column.Source");
            var targetHeader = OmniLoc.Get(module, "Column.Target");
            var modeHeader   = OmniLoc.Get(module, "Column.Mode");
            var actionHeader = OmniLoc.Get(module, "Column.Action");
            var deleteLabel  = OmniLoc.Get(module, "Common.Delete");

            var checkboxWidth   = OmniControls.MeasureCheckbox(string.Empty).X;
            var enabledWidth    = MathF.Max(checkboxWidth + OmniTheme.Scale(6f), OmniTheme.Scale(36f));
            var modeWidth       = MeasureModeComboWidth(module);
            var modeColMin      = MathF.Max(modeWidth, OmniTextMeasurements.Measure(modeHeader).X);
            var deleteSize      = OmniControls.CompactButtonSize(deleteLabel);
            var actionColMin    = MathF.Max(deleteSize.X, OmniTextMeasurements.Measure(actionHeader).X);
            var textMinWidth    = MathF.Max(OmniTheme.Scale(110f), OmniTextMeasurements.Measure(sourceHeader).X);

            var rowStride    = rowContentHeight + ImGui.GetStyle().CellPadding.Y * 2f;
            var border       = ImGui.GetStyle().ChildBorderSize * 2f;
            var inlineHeight = OmniControls.AdaptiveInlineTableHeight(
                rowStride * (config.Rules.Count + 1) + border,
                rowStride * 6f + border,
                out var scroll);
            var tableHeight = scroll ? inlineHeight : 0f;

            var changed     = false;
            var deleteIndex = -1;
            var snapshot    = module.ruleSnapshot;

            using (var table = OmniControls.DataTable(
                       "##displayTextReplacementRulesTable",
                       ["##ruleEnabledCol", sourceHeader, targetHeader, modeHeader, actionHeader],
                       [checkboxWidth, textMinWidth, textMinWidth, modeColMin, actionColMin],
                       [enabledWidth, textMinWidth * 1.4f, textMinWidth * 1.4f, modeColMin + OmniTheme.Scale(8f), actionColMin + OmniTheme.Scale(8f)],
                       out var detailLayout,
                       ImGuiTableFlags.Borders |
                       ImGuiTableFlags.RowBg |
                       (scroll ? ImGuiTableFlags.ScrollY : ImGuiTableFlags.None) |
                       ImGuiTableFlags.NoSavedSettings |
                       ImGuiTableFlags.SizingStretchProp,
                       2,
                       new Vector2(ImGui.GetContentRegionAvail().X, tableHeight),
                       stretchColumn: 1))
            {
                if (!table)
                {
                    return false;
                }

                ImGui.TableSetupScrollFreeze(0, 1);
                OmniControls.BeginTableHeaderRow(rowContentHeight);
                ImGui.TableNextColumn();
                ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
                var allEnabled = config.Rules.All(static rule => rule.Enabled);
                OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowContentHeight);
                if (OmniControls.Checkbox("##displayTextRulesAllEnabled", ref allEnabled))
                {
                    for (var i = 0; i < config.Rules.Count; i++)
                    {
                        config.Rules[i].Enabled = allEnabled;
                    }

                    changed = true;
                }

                if (!detailLayout)
                {
                    OmniControls.TableHeader(sourceHeader, rowContentHeight);
                    OmniControls.TableHeader(targetHeader, rowContentHeight);
                    OmniControls.TableHeader(modeHeader,   rowContentHeight);
                    OmniControls.TableHeader(actionHeader, rowContentHeight);
                }

                for (var i = 0; i < config.Rules.Count; i++)
                {
                    var rule = config.Rules[i];
                    using var rowID = ImRaii.PushId($"displayTextRule{i}");
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowContentHeight);

                    ImGui.TableNextColumn();
                    OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowContentHeight);
                    var enabled = rule.Enabled;
                    if (OmniControls.Checkbox("##enabled", ref enabled))
                    {
                        rule.Enabled = enabled;
                        changed      = true;
                    }

                    OmniControls.NextTableField(sourceHeader, detailLayout);
                    var source = rule.Source;
                    var isInvalidRegex = snapshot.IsRuleInvalid(i);
                    using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Error, isInvalidRegex))
                    {
                        if (OmniControls.InputText("##source", ref source, MAX_RULE_TEXT_LENGTH, ImGui.GetContentRegionAvail().X))
                        {
                            rule.Source = source;
                            changed     = true;
                        }
                    }

                    if (isInvalidRegex && ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(OmniLoc.Get(module, "Rule.InvalidRegex"));
                    }

                    OmniControls.NextTableField(targetHeader, detailLayout);
                    var target = rule.Target;
                    if (OmniControls.InputText("##target", ref target, MAX_RULE_TEXT_LENGTH, ImGui.GetContentRegionAvail().X))
                    {
                        rule.Target = target;
                        changed     = true;
                    }

                    OmniControls.NextTableField(modeHeader, detailLayout);
                    var mode = rule.MatchMode;
                    if (DrawModeCombo("##mode", module, ref mode, MathF.Min(modeWidth, ImGui.GetContentRegionAvail().X)))
                    {
                        rule.MatchMode = mode;
                        changed        = true;
                    }

                    OmniControls.NextTableField(actionHeader, detailLayout);
                    OmniControls.CenterTableItem(deleteSize, detailLayout ? deleteSize.Y : rowContentHeight);
                    if (OmniControls.SmallButton($"{deleteLabel}##delete", false, deleteSize))
                    {
                        deleteIndex = i;
                    }
                }
            }

            if (deleteIndex >= 0 && deleteIndex < config.Rules.Count)
            {
                config.Rules.RemoveAt(deleteIndex);
                changed = true;
            }

            return changed;
        }

        private static float MeasureModeComboWidth(DisplayTextReplacement module) =>
            MathF.Ceiling(
                MathF.Max(
                    OmniControls.MeasureCombo(GetModeLabel(module, TextMatchMode.Contains)).X,
                    MathF.Max(
                        OmniControls.MeasureCombo(GetModeLabel(module, TextMatchMode.Exact)).X,
                        OmniControls.MeasureCombo(GetModeLabel(module, TextMatchMode.Regex)).X)));

        private static bool DrawModeCombo
        (
            string                 id,
            DisplayTextReplacement module,
            ref TextMatchMode      mode,
            float                  width
        )
        {
            var changed = false;
            using var combo = OmniControls.Combo(id, GetModeLabel(module, mode), width);
            if (!combo)
            {
                return false;
            }

            foreach (var candidate in Enum.GetValues<TextMatchMode>())
            {
                if (ImGui.Selectable(GetModeLabel(module, candidate), mode == candidate) && mode != candidate)
                {
                    mode    = candidate;
                    changed = true;
                }
            }

            return changed;
        }

        private static string GetModeLabel(DisplayTextReplacement module, TextMatchMode mode) =>
            mode switch
            {
                TextMatchMode.Exact => OmniLoc.Get(module, "Mode.Exact"),
                TextMatchMode.Regex => OmniLoc.Get(module, "Mode.Regex"),
                _                   => OmniLoc.Get(module, "Mode.Contains")
            };
    }
}
