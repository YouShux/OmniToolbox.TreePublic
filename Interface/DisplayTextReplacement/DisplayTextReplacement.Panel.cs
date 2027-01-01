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
            DrawSectionDivider();
            changed |= DrawAddRuleBar(module, config);
            OmniControls.VerticalGap(OmniTheme.Scale(8f));
            changed |= DrawRuleTable(module, config);
            return changed;
        }

        private static bool DrawScopeSection(DisplayTextReplacement module, Settings config)
        {
            var gameUILabel      = OmniLoc.Get(module, "Scope.GameUI");
            var pluginUILabel    = OmniLoc.Get(module, "Scope.PluginUI");
            var pluginUIHelp     = OmniLoc.Get(module, "Scope.PluginUI.Help");
            var interfaceLabel   = OmniLoc.Get(module, "Scope.GameInterfaceNodes");
            var namePlateLabel   = OmniLoc.Get(module, "Scope.GameNamePlates");
            var chatLabel        = OmniLoc.Get(module, "Scope.GameChatLog");
            var flyTextLabel     = OmniLoc.Get(module, "Scope.GameFlyText");
            var partyBannerLabel = OmniLoc.Get(module, "Scope.GamePartyBanner");

            var checkboxSize = OmniTheme.CheckboxSize();
            var helpSpacing  = ImGui.GetStyle().ItemInnerSpacing.X;
            var chipGap      = OmniTheme.Scale(8f);
            var chipIndent   = checkboxSize + helpSpacing;
            var columnGap    = OmniTheme.Scale(24f);

            var chipsRowWidth = MeasureScopeChipWidth(interfaceLabel) +
                                MeasureScopeChipWidth(namePlateLabel) +
                                MeasureScopeChipWidth(chatLabel) +
                                MeasureScopeChipWidth(flyTextLabel) +
                                MeasureScopeChipWidth(partyBannerLabel) +
                                chipGap * 4f;
            var leftContentWidth = MathF.Max(
                OmniControls.MeasureCheckbox(gameUILabel).X,
                chipIndent + chipsRowWidth);
            var rightContentWidth = OmniControls.MeasureCheckbox(pluginUILabel).X +
                                    helpSpacing +
                                    OmniControls.HelpIconSize().X;
            var availWidth = ImGui.GetContentRegionAvail().X;

            if (availWidth >= leftContentWidth + columnGap + rightContentWidth)
            {
                var minLeftCol = leftContentWidth + columnGap;
                var leftColWidth = MathF.Min(
                    MathF.Max(minLeftCol, availWidth * 0.5f),
                    availWidth - rightContentWidth);

                using var scopePadding = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, Vector2.Zero);
                using var scopeTable = ImRaii.Table(
                    "##displayTextReplacementScopeColumns",
                    2,
                    ImGuiTableFlags.NoPadOuterX |
                    ImGuiTableFlags.NoPadInnerX |
                    ImGuiTableFlags.NoSavedSettings,
                    new Vector2(availWidth, 0f));
                if (!scopeTable)
                {
                    return false;
                }

                ImGui.TableSetupColumn("##scopeGameCol",   ImGuiTableColumnFlags.WidthFixed,   leftColWidth);
                ImGui.TableSetupColumn("##scopePluginCol", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                var changed = DrawGameScopeBlock(
                    config,
                    gameUILabel,
                    interfaceLabel,
                    namePlateLabel,
                    chatLabel,
                    flyTextLabel,
                    partyBannerLabel,
                    checkboxSize,
                    chipGap);

                ImGui.TableNextColumn();
                changed |= DrawPluginScopeBlock(module, config, pluginUILabel, pluginUIHelp, helpSpacing);
                return changed;
            }

            var stackedChanged = DrawGameScopeBlock(
                config,
                gameUILabel,
                interfaceLabel,
                namePlateLabel,
                chatLabel,
                flyTextLabel,
                partyBannerLabel,
                checkboxSize,
                chipGap);
            OmniControls.VerticalGap(OmniTheme.Scale(10f));
            stackedChanged |= DrawPluginScopeBlock(module, config, pluginUILabel, pluginUIHelp, helpSpacing);
            return stackedChanged;
        }

        private static bool DrawGameScopeBlock
        (
            Settings config,
            string   gameUILabel,
            string   interfaceLabel,
            string   namePlateLabel,
            string   chatLabel,
            string   flyTextLabel,
            string   partyBannerLabel,
            float    checkboxSize,
            float    chipGap
        )
        {
            var changed       = false;
            var contentStartX = ImGui.GetCursorScreenPos().X;

            var replaceGameUI = config.ReplaceGameUI;
            if (OmniControls.Checkbox(gameUILabel, ref replaceGameUI))
            {
                config.ReplaceGameUI = replaceGameUI;
                changed              = true;
            }

            OmniControls.VerticalGap(OmniTheme.Scale(6f));
            changed |= DrawGameSubScopes(
                config,
                interfaceLabel,
                namePlateLabel,
                chatLabel,
                flyTextLabel,
                partyBannerLabel,
                contentStartX,
                checkboxSize,
                chipGap);
            return changed;
        }

        private static bool DrawPluginScopeBlock
        (
            DisplayTextReplacement module,
            Settings               config,
            string                 pluginUILabel,
            string                 pluginUIHelp,
            float                  helpSpacing
        )
        {
            var changed         = false;
            var replacePluginUI = config.ReplacePluginUI;
            if (OmniControls.Checkbox(pluginUILabel, ref replacePluginUI))
            {
                config.ReplacePluginUI = replacePluginUI;
                changed                = true;
            }

            OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X, helpSpacing);
            OmniControls.HelpIcon(pluginUIHelp, referenceText: pluginUILabel);

            if (config.ReplacePluginUI && module.IsEnabled && module.IsPluginUIHookUnavailable)
            {
                OmniControls.VerticalGap(OmniTheme.Scale(4f));
                ImGui.TextColored(OmniTheme.Tokens.Warning, OmniLoc.Get(module, "Scope.PluginUI.Unavailable"));
            }

            return changed;
        }

        private static bool DrawGameSubScopes
        (
            Settings config,
            string   interfaceLabel,
            string   namePlateLabel,
            string   chatLabel,
            string   flyTextLabel,
            string   partyBannerLabel,
            float    contentStartX,
            float    checkboxSize,
            float    chipGap
        )
        {
            var changed    = false;
            var chipIndent = checkboxSize + ImGui.GetStyle().ItemInnerSpacing.X;
            var guideX     = contentStartX + checkboxSize * 0.5f;
            var subStartY  = ImGui.GetCursorScreenPos().Y;

            using (ImRaii.PushIndent(chipIndent))
            using (ImRaii.Disabled(!config.ReplaceGameUI))
            using (ImRaii.Group())
            {
                var nodes = config.GameInterfaceNodes;
                if (DrawScopeChip("##subInterface", interfaceLabel, ref nodes, config.ReplaceGameUI))
                {
                    config.GameInterfaceNodes = nodes;
                    changed                   = true;
                }

                OmniControls.SameLineOrWrap(MeasureScopeChipWidth(namePlateLabel), chipGap);
                var namePlates = config.GameNamePlates;
                if (DrawScopeChip("##subNamePlate", namePlateLabel, ref namePlates, config.ReplaceGameUI))
                {
                    config.GameNamePlates = namePlates;
                    changed               = true;
                }

                OmniControls.SameLineOrWrap(MeasureScopeChipWidth(chatLabel), chipGap);
                var chatLog = config.GameChatLog;
                if (DrawScopeChip("##subChat", chatLabel, ref chatLog, config.ReplaceGameUI))
                {
                    config.GameChatLog = chatLog;
                    changed            = true;
                }

                OmniControls.SameLineOrWrap(MeasureScopeChipWidth(flyTextLabel), chipGap);
                var flyText = config.GameFlyText;
                if (DrawScopeChip("##subFlyText", flyTextLabel, ref flyText, config.ReplaceGameUI))
                {
                    config.GameFlyText = flyText;
                    changed            = true;
                }

                OmniControls.SameLineOrWrap(MeasureScopeChipWidth(partyBannerLabel), chipGap);
                var bannerParty = config.GamePartyBanner;
                if (DrawScopeChip("##subBanner", partyBannerLabel, ref bannerParty, config.ReplaceGameUI))
                {
                    config.GamePartyBanner = bannerParty;
                    changed                = true;
                }
            }

            var subEndY = ImGui.GetItemRectMax().Y;
            if (subEndY > subStartY)
            {
                var guideColor = config.ReplaceGameUI
                    ? OmniTheme.Color(OmniTheme.ControlAccent with { W = 0.50f })
                    : OmniTheme.Color(OmniTheme.Tokens.Border with { W = 0.55f });
                var padY = OmniTheme.Scale(2f);
                ImGui.GetWindowDrawList().AddLine(
                    new Vector2(guideX, subStartY + padY),
                    new Vector2(guideX, subEndY - padY),
                    guideColor,
                    OmniTheme.Scale(1.75f));
            }

            return changed;
        }

        private static float ScopeChipHeight() =>
            MathF.Max(ImGui.GetTextLineHeight() + OmniTheme.Scale(9f), OmniTheme.Scale(28f));

        private static float ScopeChipBoxSize(float chipHeight) =>
            MathF.Round(MathF.Max(OmniTheme.Scale(18f), chipHeight - OmniTheme.Scale(5.5f)));

        private static float ScopeChipPadLeft(float chipHeight, float boxSize) =>
            MathF.Max(OmniTheme.Scale(2.5f), (chipHeight - boxSize) * 0.5f);

        private static float MeasureScopeChipWidth(string label)
        {
            var chipHeight = ScopeChipHeight();
            var boxSize    = ScopeChipBoxSize(chipHeight);
            var padLeft    = ScopeChipPadLeft(chipHeight, boxSize);
            var padRight   = OmniTheme.Scale(8f);
            var boxGap     = OmniTheme.Scale(6f);
            var textWidth  = OmniTextMeasurements.Measure(label).X;
            return MathF.Ceiling(padLeft + boxSize + boxGap + textWidth + padRight);
        }

        private static bool DrawScopeChip
        (
            string   id,
            string   label,
            ref bool value,
            bool     parentEnabled
        )
        {
            var chipHeight = ScopeChipHeight();
            var boxSize    = ScopeChipBoxSize(chipHeight);
            var padLeft    = ScopeChipPadLeft(chipHeight, boxSize);
            var padRight   = OmniTheme.Scale(8f);
            var boxGap     = OmniTheme.Scale(6f);
            var textSize   = OmniTextMeasurements.Measure(label);
            var chipWidth  = MathF.Ceiling(padLeft + boxSize + boxGap + textSize.X + padRight);
            var size       = new Vector2(chipWidth, chipHeight);

            var min     = ImGui.GetCursorScreenPos();
            var max     = min + size;
            var clicked = ImGui.InvisibleButton(id, size);
            if (clicked)
            {
                value = !value;
            }

            var hovered = parentEnabled && ImGui.IsItemHovered();
            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }

            var drawList = ImGui.GetWindowDrawList();
            var radius   = OmniTheme.Scale(5f);
            var palette  = ResolveScopeChipPalette(value, parentEnabled, hovered);

            drawList.AddRectFilled(min, max, OmniTheme.Color(palette.Fill), radius);
            drawList.AddRect(min, max, OmniTheme.Color(palette.Border), radius, ImDrawFlags.RoundCornersAll, OmniTheme.Scale(1f));

            var boxMin    = new Vector2(min.X + padLeft, min.Y + (chipHeight - boxSize) * 0.5f);
            var boxMax    = boxMin + new Vector2(boxSize);
            var boxRadius = OmniTheme.Scale(3.5f);
            drawList.AddRectFilled(boxMin, boxMax, OmniTheme.Color(palette.BoxFill), boxRadius);
            drawList.AddRect(
                boxMin,
                boxMax,
                OmniTheme.Color(palette.BoxBorder),
                boxRadius,
                ImDrawFlags.RoundCornersAll,
                OmniTheme.Scale(value && parentEnabled ? 1.2f : 1.1f));
            if (value)
            {
                DrawStandardCheckMark(drawList, boxMin, boxSize, OmniTheme.Color(palette.CheckColor));
            }

            var textPos = new Vector2(
                boxMax.X + boxGap,
                min.Y + (chipHeight - textSize.Y) * 0.5f);
            drawList.AddText(textPos, OmniTheme.Color(palette.TextColor), label);

            return clicked;
        }

        private static ScopeChipPalette ResolveScopeChipPalette(bool enabled, bool parentEnabled, bool hovered)
        {
            var tokens        = OmniTheme.Tokens;
            var controlAccent = OmniTheme.ControlAccent;
            var dark          = OmniTheme.UsesDarkPalette;

            if (enabled)
            {
                if (parentEnabled)
                {
                    var fill = OmniTheme.IsGlass
                        ? tokens.Accent with { W = hovered ? 0.28f : 0.18f }
                        : dark
                            ? Vector4.Lerp(tokens.Accent, tokens.Secondary, hovered ? 0.22f : 0.14f)
                                with { W = hovered ? 0.44f : 0.32f }
                            : Vector4.Lerp(tokens.Accent, tokens.Primary, hovered ? 0.24f : 0.14f)
                                with { W = hovered ? 0.38f : 0.24f };
                    var border     = controlAccent with { W = (dark ? 0.26f : 0.34f) + (hovered ? 0.22f : 0f) };
                    var textColor  = tokens.Text with { W = hovered ? 0.92f : 0.78f };
                    var boxFill    = dark
                        ? tokens.Border with { W = hovered ? 0.14f : 0.07f }
                        : tokens.Accent with { W = hovered ? 0.50f : 0.34f };
                    var boxBorder  = controlAccent with { W = hovered ? 0.70f : 0.42f };
                    var checkColor = tokens.Text with { W = hovered ? 0.90f : 0.74f };
                    return new(fill, border, textColor, boxFill, boxBorder, checkColor);
                }

                var mutedFill = OmniTheme.IsGlass
                    ? tokens.Accent with { W = hovered ? 0.20f : 0.09f }
                    : dark
                        ? Vector4.Lerp(tokens.Border, tokens.Accent, hovered ? 0.65f : 0.40f)
                            with { W = hovered ? 0.18f : 0.10f }
                        : Vector4.Lerp(new Vector4(0f, 0f, 0f, 1f), tokens.Accent, hovered ? 0.70f : 0.45f)
                            with { W = hovered ? 0.13f : 0.07f };
                var mutedBorder = hovered
                    ? controlAccent with { W = dark ? 0.36f : 0.42f }
                    : dark
                        ? tokens.Border with { W = 0.18f }
                        : new Vector4(0f, 0f, 0f, 0.16f);
                var mutedText = tokens.Text with { W = hovered ? 0.84f : 0.60f };
                var mutedBoxFill = dark
                    ? tokens.Border with { W = hovered ? 0.12f : 0.05f }
                    : new Vector4(0f, 0f, 0f, hovered ? 0.10f : 0.045f);
                var mutedBoxBorder = hovered
                    ? controlAccent with { W = 0.58f }
                    : dark
                        ? tokens.Border with { W = 0.24f }
                        : new Vector4(0f, 0f, 0f, 0.20f);
                var mutedCheck = tokens.Text with { W = hovered ? 0.82f : 0.54f };
                return new(mutedFill, mutedBorder, mutedText, mutedBoxFill, mutedBoxBorder, mutedCheck);
            }

            var offFill = dark
                ? tokens.Border with { W = parentEnabled
                    ? hovered ? 0.08f : 0.04f
                    : hovered ? 0.06f : 0.03f }
                : new Vector4(0f, 0f, 0f, parentEnabled
                    ? hovered ? 0.06f : 0.03f
                    : hovered ? 0.05f : 0.025f);
            var offBorder = dark
                ? tokens.Border with { W = parentEnabled
                    ? hovered ? 0.28f : 0.14f
                    : hovered ? 0.24f : 0.11f }
                : new Vector4(0f, 0f, 0f, parentEnabled
                    ? hovered ? 0.24f : 0.13f
                    : hovered ? 0.20f : 0.10f);
            var offText = tokens.Text with { W = parentEnabled
                ? hovered ? 0.88f : 0.64f
                : hovered ? 0.82f : 0.52f };
            var offBoxFill = dark
                ? tokens.Border with { W = hovered ? 0.14f : 0.045f }
                : new Vector4(0f, 0f, 0f, hovered ? 0.10f : 0.03f);
            var offBoxBorder = hovered
                ? controlAccent with { W = parentEnabled ? 0.68f : 0.56f }
                : dark
                    ? tokens.Border with { W = parentEnabled ? 0.30f : 0.22f }
                    : new Vector4(0f, 0f, 0f, parentEnabled ? 0.24f : 0.18f);
            return new(offFill, offBorder, offText, offBoxFill, offBoxBorder, Vector4.Zero);
        }

        private static void DrawStandardCheckMark(ImDrawListPtr drawList, Vector2 boxMin, float boxSize, uint color)
        {
            var pad       = MathF.Max(1f, MathF.Floor(boxSize / 6f));
            var size      = MathF.Max(1f, boxSize - pad * 2f);
            var pos       = boxMin + new Vector2(pad);
            var thickness = MathF.Max(size / 5f, 1.2f);
            size -= thickness * 0.5f;
            pos  += new Vector2(thickness * 0.25f);
            var third = size / 3f;
            var bx    = pos.X + third;
            var by    = pos.Y + size - third * 0.5f;
            drawList.PathLineTo(new Vector2(bx - third, by - third));
            drawList.PathLineTo(new Vector2(bx, by));
            drawList.PathLineTo(new Vector2(bx + third * 2f, by - third * 2f));
            drawList.PathStroke(color, ImDrawFlags.None, thickness);
        }

        private readonly record struct ScopeChipPalette
        (
            Vector4 Fill,
            Vector4 Border,
            Vector4 TextColor,
            Vector4 BoxFill,
            Vector4 BoxBorder,
            Vector4 CheckColor
        );

        private static void DrawSectionDivider()
        {
            var gap = OmniTheme.Scale(8f);
            OmniControls.VerticalGap(gap);
            var start = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            ImGui.GetWindowDrawList().AddLine(
                start,
                new Vector2(start.X + width, start.Y),
                OmniTheme.Color(OmniTheme.Tokens.Border),
                OmniTheme.BorderThickness());
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + gap);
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
            var singleRowInputWidth = (availWidth - fixedWidth) * 0.5f;
            var stacked = singleRowInputWidth < OmniTheme.Scale(90f);
            var inputWidth = stacked
                ? MathF.Max(OmniTheme.Scale(80f), (availWidth - spacing) * 0.5f)
                : singleRowInputWidth;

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

            if (!stacked)
            {
                ImGui.SameLine();
            }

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
