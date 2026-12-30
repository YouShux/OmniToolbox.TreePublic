using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.Text;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class CustomMountRoulette
{
    private static MountEntry[]? MountCatalog;

    private readonly List<MountEntry> visibleMounts = [];
    private bool                      editingPVP;
    private string                    search = string.Empty;
    private bool                      ownedOnly = true;
    private bool                      selectedOnly;

    public override bool DrawSettings()
    {
        var changed = false;
        var style = ImGui.GetStyle();
        var spacing = style.ItemSpacing.X;
        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();

        var normalLabel = $"{string.Format(OmniLoc.Get(this, "Mode.Normal"), config.PVEMounts.Count)}##customMountRouletteNormal";
        var pvpLabel = $"{string.Format(OmniLoc.Get(this, "Mode.PVP"), config.PVPMounts.Count)}##customMountRoulettePVP";
        var normalSize = OmniControls.NavButtonSize(normalLabel);
        var pvpSize = OmniControls.NavButtonSize(pvpLabel);
        var tabSize = new Vector2(MathF.Max(normalSize.X, pvpSize.X), MathF.Max(normalSize.Y, pvpSize.Y));

        if (OmniControls.NavButton(normalLabel, !editingPVP, tabSize))
            editingPVP = false;

        OmniControls.SameLineOrWrap(tabSize.X + helpSpacing + helpSize.X, spacing);
        using (ImRaii.Group())
        {
            if (OmniControls.NavButton(pvpLabel, editingPVP, tabSize))
                editingPVP = true;

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(OmniLoc.Get(this, "Help"));
        }

        var activeMounts = editingPVP ? config.PVPMounts : config.PVEMounts;
        var targetMounts = editingPVP ? config.PVEMounts : config.PVPMounts;
        var clearLabel = $"{OmniLoc.Get(this, "Clear")}##customMountRouletteClear";
        var clearSize = OmniControls.CompactButtonSize(clearLabel);
        OmniControls.SameLineOrWrap(clearSize.X, spacing);
        using (ImRaii.Disabled(activeMounts.Count == 0))
        {
            if (OmniControls.SmallButton(clearLabel, false, clearSize))
            {
                activeMounts.Clear();
                changed = true;
            }
        }

        var syncLabel = $"{OmniLoc.Get(this, editingPVP ? "SyncToNormal" : "SyncToPVP")}##customMountRouletteSync";
        var syncSize = OmniControls.CompactButtonSize(syncLabel);
        OmniControls.SameLineOrWrap(syncSize.X, spacing);
        using (ImRaii.Disabled(activeMounts.SetEquals(targetMounts)))
        {
            if (OmniControls.SmallButton(syncLabel, false, syncSize))
            {
                targetMounts.Clear();
                targetMounts.UnionWith(activeMounts);
                changed = true;
            }
        }

        var playerState = DalamudServices.ClientState.IsLoggedIn ? PlayerState.Instance() : null;
        var hasPlayerState = playerState != null;

        ImGui.Spacing();

        var ownedOnlyLabel = OmniLoc.Get(this, "OwnedOnly");
        var selectedOnlyLabel = OmniLoc.Get(this, "SelectedOnly");
        var ownedCheckWidth = OmniControls.MeasureCheckbox(ownedOnlyLabel).X;
        var selectedCheckWidth = OmniControls.MeasureCheckbox(selectedOnlyLabel).X;
        var filterWidth = ownedCheckWidth + spacing + selectedCheckWidth;
        var availWidth = ImGui.GetContentRegionAvail().X;
        var inlineSearchWidth = availWidth - filterWidth - spacing;
        var searchWidth = inlineSearchWidth >= OmniTheme.Scale(180f) ? inlineSearchWidth : availWidth;

        OmniControls.InputTextWithHint(
            "##customMountRouletteSearch",
            OmniLoc.Get(this, "SearchHint"),
            ref search,
            128,
            searchWidth);

        OmniControls.SameLineOrWrap(ownedCheckWidth, spacing);
        using (ImRaii.Disabled(!hasPlayerState))
            OmniControls.Checkbox($"{ownedOnlyLabel}##customMountRouletteOwnedOnly", ref ownedOnly);

        OmniControls.SameLineOrWrap(selectedCheckWidth, spacing);
        OmniControls.Checkbox($"{selectedOnlyLabel}##customMountRouletteSelectedOnly", ref selectedOnly);

        ImGui.Spacing();

        var catalog = EnsureMountCatalog();
        var query = search.Trim();
        visibleMounts.Clear();
        foreach (var mount in catalog)
        {
            if (hasPlayerState && ownedOnly && !playerState->IsMountUnlocked(mount.ID))
                continue;
            if (selectedOnly && !activeMounts.Contains(mount.ID))
                continue;
            if (query.Length > 0 && !mount.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            visibleMounts.Add(mount);
        }

        if (visibleMounts.Count == 0)
        {
            ImGui.TextDisabled(OmniLoc.Get(this, "NoMatches"));
            return changed;
        }

        var rowHeight = MathF.Max(OmniTheme.CheckboxSize(), ImGui.GetFrameHeight());
        var checkWidth = OmniControls.MeasureCheckbox(string.Empty).X;
        var minColumnWidth = checkWidth + rowHeight + spacing * 2f + ImGui.GetFontSize() * 8f;
        var tableWidth = ImGui.GetContentRegionAvail().X;
        var columnCount = Math.Clamp(
            (int)((tableWidth - style.ScrollbarSize) / (minColumnWidth + style.CellPadding.X * 2f)),
            1,
            3);
        var rowCount = (visibleMounts.Count + columnCount - 1) / columnCount;
        var rowStride = rowHeight + style.CellPadding.Y * 2f;
        var tableHeight = OmniControls.AdaptiveInlineTableHeight(
            rowStride * Math.Max(rowCount, 1) + OmniTheme.BorderThickness() * 2f,
            rowStride * 4f + OmniTheme.BorderThickness() * 2f);

        using var table = ImRaii.Table(
            "##customMountRouletteTable",
            columnCount,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.SizingStretchSame,
            new Vector2(tableWidth, tableHeight));
        if (!table)
            return changed;

        for (var column = 0; column < columnCount; column++)
            ImGui.TableSetupColumn($"##mountColumn{column}", ImGuiTableColumnFlags.WidthStretch);

        var iconSize = new Vector2(rowHeight);
        var disabledColor = style.Colors[(int)ImGuiCol.TextDisabled];
        var clipper = ImGui.ImGuiListClipper();
        clipper.Begin(rowCount, rowStride);
        while (clipper.Step())
        {
            for (var row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
            {
                ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
                for (var column = 0; column < columnCount; column++)
                {
                    var index = row * columnCount + column;
                    if (index >= visibleMounts.Count)
                        break;

                    ImGui.TableNextColumn();
                    var mount = visibleMounts[index];
                    using var rowID = ImRaii.PushId((int)mount.ID);
                    var unlocked = !hasPlayerState || playerState->IsMountUnlocked(mount.ID);
                    var selected = activeMounts.Contains(mount.ID);
                    var toggled = OmniControls.Checkbox("##selected", ref selected);

                    ImGui.SameLine();
                    FramedGameIcon.Draw(mount.Icon, ImGui.GetCursorScreenPos(), iconSize, dimmed: hasPlayerState && !unlocked);
                    ImGui.Dummy(iconSize);
                    if (ImGui.IsItemClicked())
                    {
                        selected ^= true;
                        toggled  =  true;
                    }

                    ImGui.SameLine();
                    var selectableWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
                    using (ImRaii.PushColor(ImGuiCol.Text, disabledColor, hasPlayerState && !unlocked))
                    {
                        if (OmniControls.RoundedSelectable(
                                mount.Name,
                                selected,
                                ImGuiSelectableFlags.None,
                                new Vector2(selectableWidth, rowHeight),
                                false))
                        {
                            selected ^= true;
                            toggled  =  true;
                        }
                    }

                    if (OmniTextMeasurements.Measure(mount.Name).X > selectableWidth - style.FramePadding.X * 2f)
                        OmniControls.HelpTooltip(mount.Name);

                    if (toggled)
                        changed |= selected ? activeMounts.Add(mount.ID) : activeMounts.Remove(mount.ID);
                }
            }
        }

        clipper.End();
        clipper.Destroy();
        return changed;
    }

    private static MountEntry[] EnsureMountCatalog()
    {
        if (MountCatalog is { } cached)
            return cached;

        var entries = new List<MountEntry>();
        foreach (var mount in LuminaGetter.Get<Mount>())
        {
            if (mount.UIPriority == 0 || mount.Icon == 0 || mount.Singular.IsEmpty)
                continue;

            var name = mount.Singular.ToString().Trim();
            if (name.Length == 0)
                continue;

            entries.Add(new(
                mount.RowId,
                mount.Icon,
                mount.UIPriority,
                name,
                SearchText.Build(mount.RowId.ToString(), name)));
        }

        entries.Sort(static (left, right) =>
        {
            var priority = left.UIPriority.CompareTo(right.UIPriority);
            return priority != 0 ? priority : left.ID.CompareTo(right.ID);
        });

        MountCatalog = [.. entries];
        return MountCatalog;
    }

    private readonly record struct MountEntry
    (
        uint   ID,
        uint   Icon,
        ushort UIPriority,
        string Name,
        string SearchText
    );
}
