using System;
using System.Linq;
using System.Numerics;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class AutoRepair
{
    private static class Panel
    {
        public static bool Draw
        (
            AutoRepair module,
            Settings   config
        )
        {
            var changed = false;
            using (ImRaii.Disabled(module.IsBusy))
            {
                changed |= DrawTargetTable(module, config);
                ImGui.Spacing();
                changed |= DrawModeAndThreshold(module, config);
            }

            return changed;
        }

        private static bool DrawTargetTable
        (
            AutoRepair module,
            Settings   config
        )
        {
            if (!TryGetCurrentCharacterID(out var contentID))
            {
                ImGui.TextDisabled(OmniLoc.Get(module, "NotLoggedIn"));
                return false;
            }

            if (!config.Characters.TryGetValue(contentID, out var targets) || targets.Count == 0)
            {
                ImGui.TextDisabled(OmniLoc.Get(module, "Empty"));
                return false;
            }

            using var cellPadding = ImRaii.PushStyle(
                ImGuiStyleVar.CellPadding,
                new Vector2(ImGui.GetStyle().CellPadding.X, OmniTheme.Scale(2f)));
            var rowContentHeight = MathF.Max(
                OmniTheme.CheckboxSize(),
                MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight()));

            var characterHeader = OmniLoc.Get(module, "Column.CharacterName");
            var worldHeader = OmniLoc.Get(module, "Column.World");
            var actionHeader = OmniLoc.Get(module, "Common.Action");
            var deleteLabel = OmniLoc.Get(module, "Common.Delete");

            var deleteSize = OmniControls.CompactButtonSize(deleteLabel);
            var actionWidth = MathF.Max(OmniTextMeasurements.Measure(actionHeader).X, deleteSize.X);

            var nameWidth = MathF.Max(ImGui.GetFontSize() * 6f, OmniTextMeasurements.Measure(characterHeader).X);
            var worldWidth = MathF.Max(ImGui.GetFontSize() * 6f, OmniTextMeasurements.Measure(worldHeader).X);
            for (var index = 0; index < targets.Count; index++)
            {
                var target = targets[index];
                nameWidth = MathF.Max(nameWidth, OmniTextMeasurements.Measure(target.PlayerName).X);
                var worldName = LuminaWrapper.GetWorldName(target.WorldID);
                worldWidth = MathF.Max(
                    worldWidth,
                    string.IsNullOrWhiteSpace(worldName)
                        ? OmniTextMeasurements.Measure($"#{target.WorldID}").X
                        : OmniTextMeasurements.Measure(worldName).X + ImGui.GetTextLineHeight());
            }

            var scroll = targets.Count > 5;
            var tableHeight = scroll
                ? (rowContentHeight + ImGui.GetStyle().CellPadding.Y * 2f) * 6f +
                  ImGui.GetStyle().ChildBorderSize * 2f
                : 0f;

            var changed = false;
            var deleteIndex = -1;
            using (var table = OmniControls.DataTable(
                       "##autoRepairTargets",
                       ["##autoRepairEnabled", characterHeader, worldHeader, actionHeader],
                       [OmniControls.MeasureCheckbox(string.Empty).X, nameWidth, worldWidth, actionWidth],
                       [OmniControls.MeasureCheckbox(string.Empty).X, nameWidth, worldWidth, actionWidth],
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
                var allEnabled = targets.All(static target => target.Enabled);
                OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowContentHeight);
                if (OmniControls.Checkbox("##autoRepairAllEnabled", ref allEnabled))
                {
                    for (var index = 0; index < targets.Count; index++)
                    {
                        targets[index].Enabled = allEnabled;
                    }

                    changed = true;
                }

                if (!detailLayout)
                {
                    OmniControls.TableHeader(characterHeader, rowContentHeight);
                    OmniControls.TableHeader(worldHeader, rowContentHeight);
                    OmniControls.TableHeader(actionHeader, rowContentHeight);
                }

                for (var index = 0; index < targets.Count; index++)
                {
                    var target = targets[index];
                    using var rowID = ImRaii.PushId($"autoRepairTarget{index}");
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowContentHeight);

                    ImGui.TableNextColumn();
                    OmniControls.CenterTableItem(new Vector2(OmniTheme.CheckboxSize()), rowContentHeight);
                    var enabled = target.Enabled;
                    if (OmniControls.Checkbox("##enabled", ref enabled))
                    {
                        target.Enabled = enabled;
                        changed        = true;
                    }

                    OmniControls.NextTableField(characterHeader, detailLayout);
                    if (detailLayout)
                    {
                        OmniControls.TableTextWrappedCentered(target.PlayerName);
                    }
                    else
                    {
                        OmniControls.TableTextCentered(target.PlayerName, rowContentHeight);
                    }

                    OmniControls.NextTableField(worldHeader, detailLayout);
                    var worldName = LuminaWrapper.GetWorldName(target.WorldID);
                    if (string.IsNullOrWhiteSpace(worldName))
                    {
                        OmniControls.TableTextCentered($"#{target.WorldID}", rowContentHeight);
                    }
                    else
                    {
                        OmniControls.TableWorldNameCentered(worldName, rowContentHeight);
                    }

                    OmniControls.NextTableField(actionHeader, detailLayout);
                    OmniControls.CenterTableItem(deleteSize, rowContentHeight);
                    if (OmniControls.SmallButton($"{deleteLabel}##delete", false, deleteSize))
                    {
                        deleteIndex = index;
                    }
                }
            }

            if (deleteIndex >= 0 && deleteIndex < targets.Count)
            {
                targets.RemoveAt(deleteIndex);
                if (targets.Count == 0)
                {
                    config.Characters.Remove(contentID);
                }

                changed = true;
            }

            return changed;
        }

        private static bool DrawModeAndThreshold
        (
            AutoRepair module,
            Settings   config
        )
        {
            var changed = false;
            var spacing = OmniTheme.Scale(10f);
            var helpSpacing = OmniTheme.Scale(4f);
            var modeLabel = OmniLoc.Get(module, "Mode");
            var selfLabel = OmniLoc.Get(module, "Self");
            var npcLabel = OmniLoc.Get(module, "NearbyNPC");
            var autoLabel = OmniLoc.Get(module, "Auto");
            var playerRequestLabel = OmniLoc.Get(module, "PlayerRequest");
            var thresholdLabel = OmniLoc.Get(module, "Threshold");
            var sliderWidth = OmniControls.MeasureIntInput(100, "%d%%", ImGui.GetFontSize() * 14f).X;

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(modeLabel);

            OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(selfLabel).X, spacing);
            if (OmniControls.RadioButton($"{selfLabel}##autoRepairSelf", config.Mode == MODE_SELF))
            {
                config.Mode = MODE_SELF;
                changed     = true;
            }

            OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(npcLabel).X, spacing);
            if (OmniControls.RadioButton($"{npcLabel}##autoRepairNpc", config.Mode == MODE_NEARBY_NPC))
            {
                config.Mode = MODE_NEARBY_NPC;
                changed     = true;
            }

            OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(autoLabel).X, spacing);
            if (OmniControls.RadioButton($"{autoLabel}##autoRepairAuto", config.Mode == MODE_AUTO))
            {
                config.Mode = MODE_AUTO;
                changed     = true;
            }

            var playerRequestGroupWidth = OmniControls.MeasureGroup(
                [OmniControls.MeasureCheckbox(playerRequestLabel), OmniControls.HelpIconSize()], helpSpacing).X;
            OmniControls.SameLineOrWrap(playerRequestGroupWidth, spacing);
            using (ImRaii.Group())
            {
                if (OmniControls.RadioButton($"{playerRequestLabel}##autoRepairPlayerRequest", config.Mode == MODE_PLAYER_REQUEST))
                {
                    config.Mode = MODE_PLAYER_REQUEST;
                    changed     = true;
                }

                ImGui.SameLine(0f, helpSpacing);
                OmniControls.HelpIcon(OmniLoc.Get(module, "ModeHelp"), referenceText: playerRequestLabel);
            }

            var thresholdGroupWidth = OmniControls.MeasureGroup(
                [OmniTextMeasurements.Measure(thresholdLabel), new(sliderWidth, ImGui.GetFrameHeight())], helpSpacing).X;
            OmniControls.SameLineOrWrap(thresholdGroupWidth, spacing);
            using (ImRaii.Group())
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(thresholdLabel);
                ImGui.SameLine(0f, helpSpacing);
                if (OmniControls.SliderInt(
                        "##autoRepairThreshold",
                        ref config.ThresholdPercent,
                        1,
                        100,
                        "%d%%",
                        MathF.Min(sliderWidth, MathF.Max(1f, ImGui.GetContentRegionAvail().X))))
                {
                    config.ThresholdPercent = Math.Clamp(config.ThresholdPercent, 1, 100);
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
            }

            return changed;
        }
    }
}
