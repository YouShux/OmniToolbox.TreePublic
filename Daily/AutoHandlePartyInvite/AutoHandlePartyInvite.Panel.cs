using OmenTools.Interop.Game.Lumina;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoHandlePartyInvite
{
    private static class Panel
    {
        public static bool Draw
        (
            AutoHandlePartyInvite module,
            Settings              config
        )
        {
            if (!TryGetCurrentCharacterID(out var contentID))
            {
                ImGui.TextDisabled(OmniLoc.Get(module, "NotLoggedIn"));
                return false;
            }

            if (!config.Characters.TryGetValue(contentID, out var rules) || rules.Count == 0)
            {
                ImGui.TextDisabled(OmniLoc.Get(module, "Empty"));
                return false;
            }

            using var cellPadding = ImRaii.PushStyle(
                ImGuiStyleVar.CellPadding,
                new Vector2(
                    MathF.Max(ImGui.GetStyle().CellPadding.X, OmniTheme.Scale(8f)),
                    OmniTheme.Scale(5f)));
            var rowContentHeight = MathF.Max(
                OmniTheme.CheckboxSize(),
                MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight()));

            var characterHeader = OmniLoc.Get(module, "Column.CharacterName");
            var worldHeader = OmniLoc.Get(module, "Column.World");
            var partyHeader = OmniLoc.Get(module, "Column.Party");
            var teleportHeader = OmniLoc.Get(module, "Column.Teleport");
            var actionHeader = OmniLoc.Get(module, "Common.Action");
            var acceptText = OmniLoc.Get(module, "Action.Accept");
            var declineText = OmniLoc.Get(module, "Action.Decline");
            var deleteLabel = OmniLoc.Get(module, "Common.Delete");

            var checkboxWidth = OmniControls.MeasureCheckbox(string.Empty).X;
            var enabledDesiredWidth = MathF.Max(checkboxWidth + OmniTheme.Scale(8f), OmniTheme.Scale(40f));
            var toggleMinWidth = MathF.Max(
                checkboxWidth,
                MathF.Max(
                    OmniTextMeasurements.Measure(partyHeader).X,
                    OmniTextMeasurements.Measure(teleportHeader).X)) + OmniTheme.Scale(8f);
            var toggleDesiredWidth = MathF.Max(toggleMinWidth + OmniTheme.Scale(24f), OmniTheme.Scale(84f));
            var modeWidth = MathF.Ceiling(
                MathF.Max(
                    OmniControls.MeasureCombo(acceptText).X,
                    OmniControls.MeasureCombo(declineText).X));
            var deleteSize = OmniControls.CompactButtonSize(deleteLabel);
            var actionGap = MathF.Max(ImGui.GetStyle().ItemSpacing.X, OmniTheme.Scale(8f));
            var actionGroupWidth = modeWidth + actionGap + deleteSize.X;
            var actionMinWidth = MathF.Max(OmniTextMeasurements.Measure(actionHeader).X, actionGroupWidth);
            var actionDesiredWidth = MathF.Max(actionMinWidth, actionGroupWidth + OmniTheme.Scale(20f));

            var nameWidth = MathF.Max(ImGui.GetFontSize() * 6f, OmniTextMeasurements.Measure(characterHeader).X);
            var worldWidth = MathF.Max(ImGui.GetFontSize() * 6f, OmniTextMeasurements.Measure(worldHeader).X);
            for (var index = 0; index < rules.Count; index++)
            {
                var rule = rules[index];
                nameWidth = MathF.Max(nameWidth, OmniTextMeasurements.Measure(rule.PlayerName).X);
                var worldName = LuminaWrapper.GetWorldName(rule.WorldID);
                worldWidth = MathF.Max(
                    worldWidth,
                    string.IsNullOrWhiteSpace(worldName)
                        ? OmniTextMeasurements.Measure($"#{rule.WorldID}").X
                        : OmniTextMeasurements.Measure(worldName).X + ImGui.GetTextLineHeight());
            }

            var rowStride = rowContentHeight + ImGui.GetStyle().CellPadding.Y * 2f;
            var border = ImGui.GetStyle().ChildBorderSize * 2f;
            var inlineHeight = OmniControls.AdaptiveInlineTableHeight(
                rowStride * (rules.Count + 1) + border,
                rowStride * 5f + border,
                out var scroll);
            var tableHeight = scroll ? inlineHeight : 0f;

            var changed = false;
            var deleteIndex = -1;
            using (var table = OmniControls.DataTable(
                       "##autoHandlePartyInviteRules",
                       ["##autoHandlePartyInviteEnabled", characterHeader, worldHeader, partyHeader, teleportHeader, actionHeader],
                       [checkboxWidth, nameWidth, worldWidth, toggleMinWidth, toggleMinWidth, actionMinWidth],
                       [enabledDesiredWidth, nameWidth, worldWidth, toggleDesiredWidth, toggleDesiredWidth, actionDesiredWidth],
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
                var allEnabled = rules.All(static rule => rule.Enabled);
                OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowContentHeight);
                if (OmniControls.Checkbox("##autoHandlePartyInviteAllEnabled", ref allEnabled))
                {
                    for (var index = 0; index < rules.Count; index++)
                    {
                        rules[index].Enabled = allEnabled;
                    }

                    changed = true;
                }

                if (!detailLayout)
                {
                    OmniControls.TableHeader(characterHeader, rowContentHeight);
                    OmniControls.TableHeader(worldHeader, rowContentHeight);
                    OmniControls.TableHeader(partyHeader, rowContentHeight);
                    OmniControls.TableHeader(teleportHeader, rowContentHeight);
                    OmniControls.TableHeader(actionHeader, rowContentHeight);
                }

                for (var index = 0; index < rules.Count; index++)
                {
                    var rule = rules[index];
                    using var rowID = ImRaii.PushId($"autoHandlePartyInviteRule{index}");
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowContentHeight);

                    ImGui.TableNextColumn();
                    OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowContentHeight);
                    var enabled = rule.Enabled;
                    if (OmniControls.Checkbox("##enabled", ref enabled))
                    {
                        rule.Enabled = enabled;
                        changed      = true;
                    }

                    OmniControls.NextTableField(characterHeader, detailLayout);
                    if (detailLayout)
                    {
                        OmniControls.TableTextWrappedCentered(rule.PlayerName);
                    }
                    else
                    {
                        OmniControls.TableTextCentered(rule.PlayerName, rowContentHeight);
                    }

                    OmniControls.NextTableField(worldHeader, detailLayout);
                    var worldName = LuminaWrapper.GetWorldName(rule.WorldID);
                    if (string.IsNullOrWhiteSpace(worldName))
                    {
                        OmniControls.TableTextCentered($"#{rule.WorldID}", rowContentHeight);
                    }
                    else
                    {
                        OmniControls.TableWorldNameCentered(worldName, rowContentHeight);
                    }

                    var checkboxHeight = detailLayout ? OmniTheme.CheckboxSize() : rowContentHeight;
                    OmniControls.NextTableField(partyHeader, detailLayout);
                    OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), checkboxHeight);
                    var partyInvite = rule.PartyInvite;
                    if (OmniControls.Checkbox("##partyInvite", ref partyInvite))
                    {
                        rule.PartyInvite = partyInvite;
                        changed          = true;
                    }

                    OmniControls.NextTableField(teleportHeader, detailLayout);
                    OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), checkboxHeight);
                    var teleportOffer = rule.TeleportOffer;
                    if (OmniControls.Checkbox("##teleportOffer", ref teleportOffer))
                    {
                        rule.TeleportOffer = teleportOffer;
                        changed            = true;
                    }

                    OmniControls.NextTableField(actionHeader, detailLayout);
                    var cellTop = ImGui.GetCursorPosY();
                    var groupLeft = ImGui.GetCursorPosX() +
                                    MathF.Max(0f, (ImGui.GetContentRegionAvail().X - actionGroupWidth) * 0.5f);
                    var currentText = rule.Action == HandleAction.Accept ? acceptText : declineText;
                    ImGui.SetCursorPos(
                        new Vector2(
                            groupLeft,
                            cellTop + MathF.Max(0f, (rowContentHeight - ImGui.GetFrameHeight()) * 0.5f)));
                    using (var combo = OmniControls.Combo("##mode", currentText, modeWidth))
                    {
                        if (combo)
                        {
                            if (ImGui.Selectable(acceptText, rule.Action == HandleAction.Accept) &&
                                rule.Action != HandleAction.Accept)
                            {
                                rule.Action = HandleAction.Accept;
                                changed     = true;
                            }

                            if (ImGui.Selectable(declineText, rule.Action == HandleAction.Decline) &&
                                rule.Action != HandleAction.Decline)
                            {
                                rule.Action = HandleAction.Decline;
                                changed     = true;
                            }
                        }
                    }

                    ImGui.SetCursorPos(
                        new Vector2(
                            groupLeft + modeWidth + actionGap,
                            cellTop + MathF.Max(0f, (rowContentHeight - deleteSize.Y) * 0.5f)));
                    if (OmniControls.SmallButton($"{deleteLabel}##delete", false, deleteSize))
                    {
                        deleteIndex = index;
                    }
                }
            }

            if (deleteIndex >= 0 && deleteIndex < rules.Count)
            {
                rules.RemoveAt(deleteIndex);
                if (rules.Count == 0)
                {
                    config.Characters.Remove(contentID);
                }

                changed = true;
            }

            if (changed)
            {
                module.ReevaluatePendingInvites();
            }

            return changed;
        }
    }
}
