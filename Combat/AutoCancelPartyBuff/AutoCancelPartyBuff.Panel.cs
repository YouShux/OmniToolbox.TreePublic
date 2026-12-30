using System.Globalization;
using Dalamud.Interface;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.UI.Theme;
using LuminaClassJob = Lumina.Excel.Sheets.ClassJob;
using LuminaStatus = Lumina.Excel.Sheets.Status;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoCancelPartyBuff
{
    private static class Panel
    {
        private static readonly ZoneProfilePanel<CancelProfile> SharedPanel = new(
            FIRST_PROFILE_ID,
            "##autoCancelPartyBuffProfile",
            "##autoCancelPartyBuffProfileRename",
            "##autoCancelPartyBuffZoneSearch",
            "##autoCancelPartyBuffTerritorySelection",
            static profile => profile.ID,
            static profile => profile.Name,
            static (profile, name) => profile.Name = name,
            static (id, name) => new CancelProfile { ID = id, Name = name });

        private static int customStatusIDInput;
        private static bool showInvalidCustomStatus;

        public static bool Draw
        (
            AutoCancelPartyBuff module,
            Settings            config
        )
        {
            var changed = false;
            var profileLabel = OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Row.Profile");
            var optionsLabel = OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Row.Options");
            var labelWidth = ZoneProfilePanel.MeasureLabelWidth(profileLabel, optionsLabel);
            var profileNameFormat = OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Profile.NameFormat");
            var defaultProfileName = OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Profile.DefaultName");

            changed |= ZoneProfilePanel.DrawSettingRow(
                "##autoCancelPartyBuffProfileRow",
                profileLabel,
                labelWidth,
                () => DrawProfileSelector(module, config, profileNameFormat, defaultProfileName),
                "##profileLabel",
                "##profileControls");

            var activeProfile = config.GetActiveProfile();
            var isLocked = activeProfile.IsLockedDefault;
            if (isLocked)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Warning))
                    ImGui.TextWrapped(OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Profile.DefaultLockedHint"));
            }

            ImGui.Separator();

            changed |= ZoneProfilePanel.DrawSettingRow(
                "##autoCancelPartyBuffOptionsRow",
                optionsLabel,
                labelWidth,
                () => DrawOptions(module, activeProfile, isLocked),
                "##optionsLabel",
                "##optionsControls");

            ImGui.Spacing();
            changed |= DrawBuffSelection(module, activeProfile, isLocked);

            ImGui.Spacing();
            changed |= SharedPanel.DrawZones(
                config.Profiles,
                config.ZoneProfiles,
                config.ZoneOrder,
                config.ActiveProfileID,
                profileNameFormat,
                OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Zone.Profile"),
                defaultProfileName);

            return changed;
        }

        private static bool DrawProfileSelector
        (
            AutoCancelPartyBuff module,
            Settings            config,
            string              nameFormat,
            string              defaultProfileName
        )
        {
            var actionSize = new Vector2(ImGui.GetFrameHeight());
            var reservedActions = (actionSize.X + ImGui.GetStyle().ItemSpacing.X) * 3f;
            var comboWidth = MathF.Min(
                OmniTheme.Scale(220f),
                MathF.Max(OmniTheme.Scale(120f), ImGui.GetContentRegionAvail().X - reservedActions));
            return SharedPanel.DrawProfileSelector(
                config.Profiles,
                config.ZoneProfiles,
                ref config.ActiveProfileID,
                comboWidth,
                nameFormat,
                OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Profile.RenameTitle"),
                OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Profile.Name"),
                defaultProfileName,
                lockDefaultProfile: true);
        }

        private static bool DrawOptions
        (
            AutoCancelPartyBuff module,
            CancelProfile       profile,
            bool                isLocked
        )
        {
            using var disabled = ImRaii.Disabled(isLocked);
            var otherLabel = OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.OnlyOtherPlayers");
            var changed = OmniControls.Checkbox(otherLabel, ref profile.OnlyOtherPlayers);
            ImGui.SameLine();
            OmniControls.HelpIcon(
                OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.OnlyOtherPlayers.Help"),
                referenceText: otherLabel);

            var combatLabel = OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.OnlyInCombat");
            OmniControls.SameLineOrWrap(
                OmniControls.MeasureCheckbox(combatLabel).X + ImGui.GetStyle().ItemSpacing.X +
                OmniControls.HelpIconSize().X);
            changed |= OmniControls.Checkbox(combatLabel, ref profile.OnlyInCombat);
            ImGui.SameLine();
            OmniControls.HelpIcon(
                OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.OnlyInCombat.Help"),
                referenceText: combatLabel);

            return !isLocked && changed;
        }

        private static bool DrawBuffSelection
        (
            AutoCancelPartyBuff module,
            CancelProfile       profile,
            bool                isLocked
        )
        {
            var changed = false;
            var headerTitle = string.Format(
                OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.BuffsTitle"),
                profile.SelectedStatusIDs.Count);
            if (!OmniControls.CollapsingHeader(
                    headerTitle,
                    ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth))
                return false;

            using var disabled = ImRaii.Disabled(isLocked);

            var inputWidth = OmniTheme.Scale(140f);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.CustomStatusId"));
            ImGui.SameLine(0f, ImGui.GetStyle().ItemInnerSpacing.X);
            ImGui.SetNextItemWidth(inputWidth);
            if (OmniControls.InputInt("##customStatusId", ref customStatusIDInput))
                showInvalidCustomStatus = false;

            ImGui.SameLine();
            if (OmniControls.SmallButton(OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.AddCustom"), false) && !isLocked)
            {
                var statusID = customStatusIDInput > 0 ? (uint)customStatusIDInput : 0u;
                if (statusID != 0 && LuminaGetter.TryGetRow<LuminaStatus>(statusID, out _))
                {
                    if (PresetBuffs.All(preset => preset.StatusID != statusID) &&
                        !profile.CustomStatusIDs.Contains(statusID))
                    {
                        profile.CustomStatusIDs.Add(statusID);
                    }

                    profile.SelectedStatusIDs.Add(statusID);
                    customStatusIDInput = 0;
                    showInvalidCustomStatus = false;
                    changed = true;
                }
                else
                {
                    showInvalidCustomStatus = true;
                }
            }

            if (showInvalidCustomStatus)
            {
                ImGui.SameLine();
                ImGui.TextColored(
                    OmniTheme.Tokens.Warning,
                    OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.InvalidStatusId"));
            }

            var totalCount = PresetBuffs.Length + profile.CustomStatusIDs.Count;
            var checkWidth = OmniControls.MeasureCheckbox(string.Empty).X;
            var jobColumnTitle = OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Column.Job");
            var customLabel = OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.CustomTag");
            var jobWidth = MeasureJobColumnWidth(jobColumnTitle, customLabel);
            var idWidth = OmniControls.MeasureInput("65535", OmniTheme.Scale(72f)).X;
            var actionWidth = OmniTheme.Scale(42f);
            var iconSize = OmniTheme.StatusIconSize(MathF.Max(OmniTheme.Scale(22f), ImGui.GetFrameHeight()));
            var rowHeight = MathF.Max(ImGui.GetFrameHeight(), iconSize.Y);
            var headerHeight = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
            var rowStride = rowHeight + ImGui.GetStyle().CellPadding.Y * 2f;
            var headerBlock = headerHeight + ImGui.GetStyle().CellPadding.Y * 2f + OmniTheme.BorderThickness() * 2f;
            var tableHeight = OmniControls.AdaptiveInlineTableHeight(
                headerBlock + rowStride * Math.Max(totalCount, 1),
                headerBlock + rowStride * 4f);

            using var table = ImRaii.Table(
                "##autoCancelPartyBuffTable",
                5,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
                ImGuiTableFlags.SizingStretchProp,
                new Vector2(0f, tableHeight));
            if (!table)
                return changed;

            ImGui.TableSetupColumn("##select", ImGuiTableColumnFlags.WidthFixed, checkWidth);
            ImGui.TableSetupColumn(jobColumnTitle, ImGuiTableColumnFlags.WidthFixed, jobWidth);
            ImGui.TableSetupColumn(OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Column.Status"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Column.Id"), ImGuiTableColumnFlags.WidthFixed, idWidth);
            ImGui.TableSetupColumn(OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Column.Action"), ImGuiTableColumnFlags.WidthFixed, actionWidth);
            ImGui.TableSetupScrollFreeze(0, 1);
            OmniControls.BeginTableHeaderRow();

            ImGui.TableNextColumn();
            OmniControls.CenterTableItem(new Vector2(checkWidth), headerHeight);
            var allSelected = totalCount > 0 &&
                              PresetBuffs.All(preset => profile.SelectedStatusIDs.Contains(preset.StatusID)) &&
                              profile.CustomStatusIDs.All(id => profile.SelectedStatusIDs.Contains(id));
            if (OmniControls.Checkbox("##selectAllBuffs", ref allSelected) && !isLocked)
            {
                foreach (var preset in PresetBuffs)
                {
                    if (allSelected)
                        profile.SelectedStatusIDs.Add(preset.StatusID);
                    else
                        profile.SelectedStatusIDs.Remove(preset.StatusID);
                }

                foreach (var customID in profile.CustomStatusIDs)
                {
                    if (allSelected)
                        profile.SelectedStatusIDs.Add(customID);
                    else
                        profile.SelectedStatusIDs.Remove(customID);
                }

                changed = true;
            }

            OmniControls.TableHeader(jobColumnTitle);
            OmniControls.TableHeader(OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Column.Status"));
            OmniControls.TableHeader(OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Column.Id"));
            OmniControls.TableHeader(OmniLoc.Get(module, "Feature.AutoCancelPartyBuff.Column.Action"));

            for (var i = 0; i < PresetBuffs.Length; i++)
            {
                var preset = PresetBuffs[i];
                changed |= DrawBuffRow(
                    profile,
                    preset.StatusID,
                    GetJobDisplayName(preset.ClassJobID),
                    isCustom: false,
                    isLocked,
                    checkWidth,
                    iconSize,
                    rowHeight,
                    out _);
            }

            for (var i = profile.CustomStatusIDs.Count - 1; i >= 0; i--)
            {
                var customID = profile.CustomStatusIDs[i];
                changed |= DrawBuffRow(
                    profile,
                    customID,
                    customLabel,
                    isCustom: true,
                    isLocked,
                    checkWidth,
                    iconSize,
                    rowHeight,
                    out var removed);
                if (removed && !isLocked)
                {
                    profile.CustomStatusIDs.RemoveAt(i);
                    profile.SelectedStatusIDs.Remove(customID);
                    changed = true;
                }
            }

            return changed;
        }

        private static float MeasureJobColumnWidth
        (
            string headerTitle,
            string customLabel
        )
        {
            var maxWidth = MathF.Max(ImGui.CalcTextSize(headerTitle).X, ImGui.CalcTextSize(customLabel).X);

            for (var i = 0; i < PresetBuffs.Length; i++)
            {
                var label = GetJobDisplayName(PresetBuffs[i].ClassJobID);
                maxWidth = MathF.Max(maxWidth, ImGui.CalcTextSize(label).X);
            }

            return maxWidth + ImGui.GetStyle().CellPadding.X * 2f + OmniTheme.Scale(8f);
        }

        private static string GetJobDisplayName(uint classJobID) =>
            LuminaGetter.TryGetRow<LuminaClassJob>(classJobID, out var job) && !job.Name.IsEmpty
                ? job.Name.ToString()
                : $"#{classJobID}";

        private static bool DrawBuffRow
        (
            CancelProfile profile,
            uint          statusID,
            string        jobTag,
            bool          isCustom,
            bool          isLocked,
            float         checkWidth,
            Vector2       iconSize,
            float         rowHeight,
            out bool      removed
        )
        {
            removed = false;
            var changed = false;

            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
            using var idScope = ImRaii.PushId((int)statusID);

            ImGui.TableNextColumn();
            OmniControls.CenterTableItem(new Vector2(checkWidth), rowHeight);
            var selected = profile.SelectedStatusIDs.Contains(statusID);
            if (OmniControls.Checkbox("##selected", ref selected) && !isLocked)
            {
                if (selected)
                    profile.SelectedStatusIDs.Add(statusID);
                else
                    profile.SelectedStatusIDs.Remove(statusID);
                changed = true;
            }

            ImGui.TableNextColumn();
            OmniControls.TableTextCentered(
                jobTag,
                rowHeight,
                ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);

            ImGui.TableNextColumn();
            var startPos = ImGui.GetCursorScreenPos();
            var textHeight = ImGui.GetTextLineHeight();
            var hasRow = LuminaGetter.TryGetRow<LuminaStatus>(statusID, out var statusRow);
            var textX = startPos.X;
            if (hasRow && ImageHelper.GetGameIcon(statusRow.Icon) is { } icon)
            {
                ImGui.SetCursorScreenPos(new Vector2(startPos.X, startPos.Y + MathF.Max(0f, (rowHeight - iconSize.Y) * 0.5f)));
                ImGui.Image(icon.Handle, iconSize);
                textX += iconSize.X + ImGui.GetStyle().ItemInnerSpacing.X;
            }

            var displayName = hasRow && !statusRow.Name.IsEmpty
                ? statusRow.Name.ToString()
                : $"#{statusID}";
            ImGui.SetCursorScreenPos(new Vector2(textX, startPos.Y + MathF.Max(0f, (rowHeight - textHeight) * 0.5f)));
            ImGui.TextUnformatted(displayName);
            ImGui.SetCursorScreenPos(new Vector2(startPos.X, startPos.Y));
            ImGui.Dummy(new Vector2(0f, rowHeight));

            ImGui.TableNextColumn();
            OmniControls.TableTextCentered(statusID.ToString(CultureInfo.InvariantCulture), rowHeight);

            ImGui.TableNextColumn();
            if (isCustom)
            {
                var buttonSize = new Vector2(MathF.Min(ImGui.GetFrameHeight(), rowHeight));
                OmniControls.CenterTableItem(buttonSize, rowHeight);
                if (OmniControls.IconButton("##removeCustom", FontAwesomeIcon.TrashAlt, false, buttonSize,
                        OmniLoc.Get("Common.Delete")) && !isLocked)
                    removed = true;
            }
            else
            {
                OmniControls.TableTextCentered("-", rowHeight, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
            }

            return changed;
        }
    }
}
