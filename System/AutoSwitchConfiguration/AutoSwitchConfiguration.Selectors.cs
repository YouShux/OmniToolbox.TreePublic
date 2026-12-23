using Lumina.Excel;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.ImGuiOm.Widgets.Combos;
using OmenTools.Info.Game.Enums;
using OmenTools.Interop.Game.Lumina.Searcher;
using OmniToolbox.UI.Theme;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoSwitchConfiguration
{
    private static uint? DrawSelectionButton<T>
    (
        string                           id,
        string                           preview,
        ref string                       search,
        LuminaSearcher<T>                searcher,
        uint                             selectedID,
        int                              columnCount,
        System.Action                    setupColumns,
        System.Action                    drawHeaders,
        Func<T, bool, float, float, bool>         drawColumns,
        Func<IReadOnlyList<T>, IReadOnlyList<T>>? orderResults = null
    ) where T : struct, IExcelRow<T>
    {
        using var scope = ImRaii.PushId(id);
        if (OmniControls.SmallButton($"{preview}###select", false))
            ImGui.OpenPopup("##selection");

        using var popupStyles = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, OmniTheme.PopupPadding())
            .Push(ImGuiStyleVar.PopupRounding, OmniTheme.Scale(OmniTheme.Tokens.BorderRadius))
            .Push(ImGuiStyleVar.PopupBorderSize, 0f);
        var viewport = OmniWindowPlacement.GetWorkArea().Size;
        ImGui.SetNextWindowSize(Vector2.Min(new Vector2(ImGui.GetFontSize() * 36f, ImGui.GetFontSize() * 22f),
            Vector2.Max(Vector2.One, viewport - ImGui.GetStyle().WindowPadding * 2f)));
        using var background = ImRaii.PushColor(ImGuiCol.PopupBg, OmniTheme.Tokens.Surface);
        using var popup = ImRaii.Popup("##selection", ImGuiWindowFlags.NoSavedSettings);
        if (!popup)
            return null;

        OmniControls.DrawPopupBackground();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        if (OmniControls.InputTextWithHint("##search", OmniLoc.Get("Feature.AutoSwitchConfiguration.Search"),
                ref search, 128, ImGui.GetContentRegionAvail().X))
            searcher.Search(search);

        var results = orderResults is null ? searcher.SearchResult : orderResults(searcher.SearchResult);
        if (results.Count == 0)
        {
            ImGui.TextDisabled(OmniLoc.Get("Feature.AutoSwitchConfiguration.NoMatches"));
            return null;
        }

        using var framePadding = ImRaii.PushStyle(ImGuiStyleVar.FramePadding,
            new Vector2(ImGui.GetStyle().FramePadding.X, 0f));
        using var table = ImRaii.Table("##options", columnCount,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY,
            ImGui.GetContentRegionAvail());
        if (!table)
            return null;

        var tableMinX = ImGui.GetCursorScreenPos().X;
        var tableMaxX = tableMinX + ImGui.GetContentRegionAvail().X;
        setupColumns();
        ImGui.TableSetupScrollFreeze(0, 1);
        drawHeaders();
        foreach (var item in results)
        {
            if (item.RowId == 0)
                continue;

            using var rowID = ImRaii.PushId((int)item.RowId);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var selected = item.RowId == selectedID;
            var clicked = drawColumns(item, selected, tableMinX, tableMaxX);
            if (!clicked)
                continue;

            ImGui.CloseCurrentPopup();
            return item.RowId;
        }
        return null;
    }

    private sealed class ZoneSelectionButton(string id) : ZoneSelectCombo(id)
    {
        private string searchWord = string.Empty;

        public bool DrawButton(string preview)
        {
            var selected = DrawSelectionButton(ID, preview, ref searchWord, Searcher, SelectedID,
                Columns.Count + 1, SetupButtonColumns, ImGui.TableHeadersRow, DrawButtonRow);
            if (selected is not { } selectedID)
                return false;

            SelectedID = selectedID;
            return true;
        }

        private void SetupButtonColumns()
        {
            ImGui.TableSetupColumn("###Selected", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
            for (var index = 0; index < Columns.Count; index++)
            {
                var column = Columns[index];
                var label = string.IsNullOrEmpty(column.Header) ? $"###Col_{index}" : $"{column.Header}###Col_{index}";
                ImGui.TableSetupColumn(label, column.Flags, column.WidthProvider());
            }
        }

        private bool DrawButtonRow
        (
            TerritoryType item,
            bool          selected,
            float         tableMinX,
            float         tableMaxX
        )
        {
            var style = ImGui.GetStyle();
            var cellPaddingY = style.CellPadding.Y;
            var rowTopY = ImGui.GetCursorScreenPos().Y - cellPaddingY;
            var clicked = ImGui.RadioButton("##selected", selected);
            var rowBottomY = ImGui.GetItemRectMax().Y + cellPaddingY;
            foreach (var column in Columns)
            {
                ImGui.TableNextColumn();
                column.DrawCell(item);
                rowBottomY = MathF.Max(rowBottomY,
                    MathF.Max(ImGui.GetItemRectMax().Y, ImGui.GetCursorScreenPos().Y - style.ItemSpacing.Y) + cellPaddingY);
            }

            var drawList = ImGui.GetWindowDrawList();
            var hitMin = new Vector2(tableMinX, MathF.Max(rowTopY, drawList.GetClipRectMin().Y));
            var hitMax = new Vector2(tableMaxX, MathF.Min(rowBottomY, drawList.GetClipRectMax().Y));
            var isHovered = hitMax.X > hitMin.X && hitMax.Y > hitMin.Y &&
                            ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(hitMin, hitMax, false);
            if (isHovered)
            {
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1,
                    ImGui.GetColorU32(ImGui.IsMouseDown(ImGuiMouseButton.Left) ? ImGuiCol.HeaderActive : ImGuiCol.HeaderHovered));
                DrawTooltip(item, ComboSelectionMode.Radio);
            }
            else if (selected)
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(ImGuiCol.Header));

            return clicked || (isHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left));
        }
    }

    private sealed class JobSelectionButton(string id) : JobSelectCombo(id)
    {
        private string                   searchWord = string.Empty;
        private IReadOnlyList<ClassJob>? searchResults;
        private List<ClassJob>           orderedResults = [];

        public bool DrawButton(string preview)
        {
            var selected = DrawSelectionButton(ID, preview, ref searchWord, Searcher, SelectedID,
                Columns.Count + 1, SetupButtonColumns, ImGui.TableHeadersRow, DrawButtonRow, OrderResults);
            if (selected is not { } selectedID)
                return false;

            SelectedID = selectedID;
            return true;
        }

        private void SetupButtonColumns()
        {
            ImGui.TableSetupColumn("###Selected", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
            for (var index = 0; index < Columns.Count; index++)
            {
                var column = Columns[index];
                var label = string.IsNullOrEmpty(column.Header) ? $"###Col_{index}" : $"{column.Header}###Col_{index}";
                ImGui.TableSetupColumn(label, column.Flags, column.WidthProvider());
            }
        }

        private bool DrawButtonRow
        (
            ClassJob item,
            bool     selected,
            float    tableMinX,
            float    tableMaxX
        )
        {
            var style = ImGui.GetStyle();
            var cellPaddingY = style.CellPadding.Y;
            var rowTopY = ImGui.GetCursorScreenPos().Y - cellPaddingY;
            var clicked = ImGui.RadioButton("##selected", selected);
            var rowBottomY = ImGui.GetItemRectMax().Y + cellPaddingY;
            foreach (var column in Columns)
            {
                ImGui.TableNextColumn();
                column.DrawCell(item);
                rowBottomY = MathF.Max(rowBottomY,
                    MathF.Max(ImGui.GetItemRectMax().Y, ImGui.GetCursorScreenPos().Y - style.ItemSpacing.Y) + cellPaddingY);
            }

            var drawList = ImGui.GetWindowDrawList();
            var hitMin = new Vector2(tableMinX, MathF.Max(rowTopY, drawList.GetClipRectMin().Y));
            var hitMax = new Vector2(tableMaxX, MathF.Min(rowBottomY, drawList.GetClipRectMax().Y));
            var isHovered = hitMax.X > hitMin.X && hitMax.Y > hitMin.Y &&
                            ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(hitMin, hitMax, false);
            if (isHovered)
            {
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1,
                    ImGui.GetColorU32(ImGui.IsMouseDown(ImGuiMouseButton.Left) ? ImGuiCol.HeaderActive : ImGuiCol.HeaderHovered));
                DrawTooltip(item, ComboSelectionMode.Radio);
            }
            else if (selected)
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(ImGuiCol.Header));

            return clicked || (isHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left));
        }

        private IReadOnlyList<ClassJob> OrderResults(IReadOnlyList<ClassJob> results)
        {
            if (ReferenceEquals(searchResults, results))
                return orderedResults;

            searchResults  = results;
            orderedResults = new(results);
            orderedResults.Sort(static (left, right) =>
            {
                var order = GetRoleOrder(left).CompareTo(GetRoleOrder(right));
                return order != 0 ? order : left.RowId.CompareTo(right.RowId);
            });
            return orderedResults;
        }

        private static int GetRoleOrder(ClassJob job)
        {
            if (job.JobIndex == 0 && job.DohDolJobIndex == -1)
                return job.Role switch
                {
                    1 => 7,
                    4 => 8,
                    _ => 9
                };

            return job.ToJobType() switch
            {
                ClassJobType.Tank => 0,
                ClassJobType.PureHealer or ClassJobType.ShieldHealer => 1,
                ClassJobType.Melee => 2,
                ClassJobType.PhysicalRanged => 3,
                ClassJobType.MagicalRanged => 4,
                ClassJobType.Crafter => 5,
                ClassJobType.Gatherer => 6,
                _ => 10
            };
        }
    }
}
