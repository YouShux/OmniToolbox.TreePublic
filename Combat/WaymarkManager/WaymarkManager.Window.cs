using System.Globalization;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Textures;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager : IEscapeClosableWindow
{
    private static readonly string[] SlotLabels = ["A", "B", "C", "D", "1", "2", "3", "4"];

    // FieldMarker 官表 UiIcon（A, B, C, D, 1, 2, 3, 4），运行期自动遵循客户端高清与材质替换
    private static readonly uint[] WaymarkIconIDs = [61241u, 61242u, 61243u, 61247u, 61244u, 61245u, 61246u, 61248u];

    // 分类筛选顺序与官表图标：全部 / 绝境战 / 大型 / 讨伐 / 异闻 / 其他
    private static readonly (WaymarkCategory? Category, uint IconID)[] CategoryFilters =
    [
        (null,                      61807u),
        (WaymarkCategory.Ultimate,  61832u),
        (WaymarkCategory.Raid,      61802u),
        (WaymarkCategory.Extreme,   61804u),
        (WaymarkCategory.Criterion, 61846u),
        (WaymarkCategory.Other,     61801u)
    ];

    private readonly EscapeCloseController escapeController  = new(DalamudServices.KeyState);
    private readonly FileDialogManager     fileDialogManager = new();
    private OmniWindowSize?                windowSize;
    private bool                           windowOpen;
    private bool                           windowCollapsed;
    private bool                           windowFocused;
    private bool                           windowFocusRequested;
    private bool                           windowCenterRequested;

    private WindowTab activeTab              = WindowTab.All;
    private string    searchText             = string.Empty;
    private int       categoryFilterIndex;
    private Guid      selectedPresetID;
    private string    editNameBuffer         = string.Empty;
    private string    editTagsBuffer         = string.Empty;
    private string    editChatPatternBuffer  = string.Empty;
    private Guid      syncedEditPresetID;
    private string    zoneComboSearch        = string.Empty;
    private int       hoveredSlotIndex        = -1;
    private int       swapSourceSlotIndex     = -1;
    private int       nativePageIndex;
    private int       selectedNativeSlotIndex;
    private int       hoveredNativeSlotMarker = -1;
    private int       pendingNativeWriteSlot  = -1;
    private Guid      pendingDeletePresetID;
    private bool      importPopupRequested;
    private Vector2   importPopupCenter;
    private string    importTextBuffer       = string.Empty;
    private bool      importEnableTriggers;
    private string    statusMessage          = string.Empty;
    private StatusSeverity statusSeverity    = StatusSeverity.Normal;

    public bool IsOpen => windowOpen;

    public bool IsFocused => windowOpen && windowFocused;

    public void Close()
    {
        windowOpen             = false;
        windowCollapsed        = false;
        windowFocused          = false;
        windowFocusRequested   = false;
        swapSourceSlotIndex    = -1;
        pendingDeletePresetID  = Guid.Empty;
        pendingNativeWriteSlot = -1;
        fileDialogManager.Reset();
    }

    internal void OpenWindow()
    {
        EnsureStorageLoaded();
        if (!windowOpen)
            windowCenterRequested = true;

        windowOpen           = true;
        windowCollapsed      = false;
        windowFocusRequested = true;
    }

    internal void ToggleWindow()
    {
        if (windowOpen)
            Close();
        else
            OpenWindow();
    }

    private void SetStatusMessage(string message, StatusSeverity severity)
    {
        statusMessage  = message;
        statusSeverity = severity;
    }

    private void DrawOverlay()
    {
        fileDialogManager.Draw();
        if (!windowOpen)
        {
            windowFocused = false;
            OmniWindowChrome.UpdateEscapeClose(escapeController, this);
            return;
        }

        DrawManagerWindow();
        OmniWindowChrome.UpdateEscapeClose(escapeController, this);
    }

    private void DrawManagerWindow()
    {
        using var font = Fonts.GetUIFont().Push();
        using var placement = new OmniWindowPlacement.WindowScope(WINDOW_ID);
        using var style = new OmniStyleScope();
        using var scale = new OmniTheme.ScaleScope(OmniTheme.ConfiguredScaleValue);

        windowSize ??= new(WINDOW_ID, () => config.WindowSize, size =>
        {
            config.WindowSize = size;
            saveConfig();
        });

        var defaultSize = new Vector2(980f, 680f);
        var minSize = new Vector2(740f, 480f);
        windowSize.ApplyCollapsible(defaultSize, minSize, windowCollapsed, OmniTheme.Scale(defaultSize.X));

        if (windowCenterRequested)
        {
            OmniWindowChrome.CenterNextWindow(WINDOW_ID, OmniTheme.Scale(windowSize.GetExpandedSize(defaultSize)));
            windowCenterRequested = false;
        }
        else
        {
            OmniWindowChrome.SetNextWindowPosition(WINDOW_ID);
        }

        if (windowFocusRequested)
            ImGui.SetNextWindowFocus();

        const ImGuiWindowFlags FLAGS = ImGuiWindowFlags.NoTitleBar |
                                       ImGuiWindowFlags.NoCollapse |
                                       ImGuiWindowFlags.NoScrollbar |
                                       ImGuiWindowFlags.NoBackground;

        using var appearance = OmniWindowAppearance.BeginScope();
        if (!OmniWindowChrome.Begin(WINDOW_ID, FLAGS, windowCollapsed))
        {
            ImGui.End();
            windowFocused = false;
            return;
        }

        try
        {
            if (windowFocusRequested)
            {
                ImGuiP.BringWindowToDisplayFront(ImGuiP.GetCurrentWindowRead());
                if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    windowFocusRequested = false;
            }

            windowFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows | ImGuiFocusedFlags.NoPopupHierarchy);
            if (!windowCollapsed)
                windowSize.SaveAfterResize();

            var (framePos, frameSize) = OmniWindowChrome.GetFrameBounds(ImGui.GetWindowPos(), ImGui.GetWindowSize(), windowCollapsed);
            var chrome = OmniWindowChrome.Draw(
                framePos,
                frameSize,
                windowCollapsed,
                Title,
                "##collapseWaymarkManager",
                "##closeWaymarkManager");

            if (chrome.CloseClicked)
            {
                Close();
                return;
            }

            if (chrome.ApplyCollapse(ref windowCollapsed) || windowCollapsed)
                return;

            var (contentPos, contentSize) = OmniWindowChrome.GetContentBounds(framePos, frameSize);
            ImGui.SetCursorScreenPos(contentPos);
            OmniControls.DrawPanelBackground(contentPos, contentSize, OmniTheme.Tokens.Surface);

            using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
            using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, OmniTheme.Scale(OmniTheme.Tokens.WindowPadding));
            using var body = ImRaii.Child(
                "##waymarkManagerBody",
                contentSize,
                false,
                ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar);
            if (!body)
                return;

            EnsureStorageLoaded();
            var currentZone = zoneCatalog.GetCurrentZone();
            var supportsNative = IsCurrentZoneSupportingNativePresets();

            DrawTopToolbar(currentZone, framePos + frameSize * 0.5f);
            OmniControls.VerticalGap(OmniTheme.Scale(6f));

            var statusBarHeight = MathF.Max(ImGui.GetFrameHeight(), OmniTheme.Scale(30f));
            var workspaceHeight = MathF.Max(OmniTheme.Scale(220f), ImGui.GetContentRegionAvail().Y - statusBarHeight - ImGui.GetStyle().ItemSpacing.Y);

            switch (activeTab)
            {
                case WindowTab.All:
                case WindowTab.Seen:
                    DrawSplitWorkspace(workspaceHeight, currentZone, supportsNative);
                    break;
                case WindowTab.NativeSlots:
                    DrawNativeSlotsView(workspaceHeight, supportsNative);
                    break;
                case WindowTab.Settings:
                    DrawSettingsView(workspaceHeight);
                    break;
            }

            DrawStatusBar(currentZone, supportsNative, statusBarHeight);
            DrawImportModal();
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawTopToolbar(ZoneOption currentZone, Vector2 windowCenter)
    {
        var allLabel = $"{OmniLoc.Get(this, "Feature.WaymarkManager.Tab.All")} ({libraryPresets.Count})";
        var seenLabel = $"{OmniLoc.Get(this, "Feature.WaymarkManager.Tab.Seen")} ({seenPresets.Count})";
        var nativeLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Tab.Native");
        var settingsLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Tab.Settings");

        var newLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.NewPreset");
        var collectLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.CollectCurrent");
        var importLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.Import");
        var exportLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.Export");
        var clearLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.ClearField");
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var helpWidth = OmniControls.HelpIconSize().X;

        var rightWidth =
            OmniControls.CompactButtonSize(newLabel).X + spacing +
            OmniControls.CompactButtonSize(collectLabel).X + spacing +
            OmniControls.CompactButtonSize(importLabel).X + spacing +
            OmniControls.CompactButtonSize(exportLabel).X + spacing +
            OmniControls.CompactButtonSize(clearLabel).X + spacing +
            helpWidth;

        var startX = ImGui.GetCursorPosX();
        var availWidth = ImGui.GetContentRegionAvail().X;

        if (OmniControls.SmallButton(allLabel, activeTab == WindowTab.All))
            SwitchTab(WindowTab.All);
        ImGui.SameLine();
        if (OmniControls.SmallButton(seenLabel, activeTab == WindowTab.Seen))
            SwitchTab(WindowTab.Seen);
        ImGui.SameLine();
        if (OmniControls.SmallButton(nativeLabel, activeTab == WindowTab.NativeSlots))
            SwitchTab(WindowTab.NativeSlots);
        ImGui.SameLine();
        if (OmniControls.SmallButton(settingsLabel, activeTab == WindowTab.Settings))
            SwitchTab(WindowTab.Settings);

        var leftEndX = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + spacing;
        var rightStartX = startX + availWidth - rightWidth;
        if (rightStartX > leftEndX)
            ImGui.SameLine(rightStartX);
        else
            ImGui.SameLine();

        if (OmniControls.SmallButton(newLabel, false))
        {
            var created = CreateBlankPresetForZone(currentZone);
            selectedPresetID   = created.ID;
            syncedEditPresetID = Guid.Empty;
            if (activeTab is WindowTab.Seen or WindowTab.NativeSlots or WindowTab.Settings)
                activeTab = WindowTab.All;
            SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.CreatedPreset"), created.Name), StatusSeverity.Success);
        }

        ImGui.SameLine();
        var hasFieldMarkers = HasActiveFieldMarkers();
        using (ImRaii.Disabled(!hasFieldMarkers))
        {
            if (OmniControls.SmallButton(collectLabel, false))
            {
                if (TryCaptureCurrentToLibrary(null, out var captured) && captured is not null)
                {
                    selectedPresetID   = captured.ID;
                    syncedEditPresetID = Guid.Empty;
                    if (activeTab is WindowTab.Seen or WindowTab.NativeSlots or WindowTab.Settings)
                        activeTab = WindowTab.All;
                    SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.Collected"), captured.Name), StatusSeverity.Success);
                }
            }
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton(importLabel, false))
        {
            importPopupCenter    = windowCenter;
            importPopupRequested = true;
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(libraryPresets.Count == 0))
        {
            if (OmniControls.SmallButton(exportLabel, false))
            {
                if (TryExportLibraryToFile(out var path))
                    SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.Exported"), path), StatusSeverity.Success);
                else
                    SetStatusMessage(OmniLoc.Get("Transfer.ExportFailed"), StatusSeverity.Error);
            }
        }

        ImGui.SameLine();
        var holdConfirm = ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift;
        using (ImRaii.Disabled(!holdConfirm))
        {
            if (OmniControls.SmallButton(clearLabel, false, OmniControls.CompactButtonSize(clearLabel), OmniTheme.Tokens.Error))
            {
                var clearResult = ClearCurrentFieldMarkers();
                ReportPlaceResult(OmniLoc.Get(this, "Feature.WaymarkManager.Action.ClearField"), clearResult);
            }
        }

        ImGui.SameLine();
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Toolbar.Help"));
    }

    private void SwitchTab(WindowTab tab)
    {
        activeTab              = tab;
        swapSourceSlotIndex    = -1;
        pendingDeletePresetID  = Guid.Empty;
        pendingNativeWriteSlot = -1;
    }

    private void DrawSplitWorkspace(float height, ZoneOption currentZone, bool supportsNative)
    {
        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var gap = OmniTheme.Scale(8f);
        var leftWidth = Math.Clamp(MathF.Floor(availWidth * 0.37f), OmniTheme.Scale(290f), OmniTheme.Scale(395f));
        var rightWidth = MathF.Max(OmniTheme.Scale(360f), availWidth - leftWidth - gap);
        var pad = OmniTheme.Scale(new Vector2(8f, 8f));

        // 左侧预设列表面板
        var leftPos = ImGui.GetCursorScreenPos();
        OmniControls.DrawPanelBackground(leftPos, new Vector2(leftWidth, height), OmniTheme.Tokens.Background);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, pad))
        using (var leftPane = ImRaii.Child("##wmLeftPane", new Vector2(leftWidth, height), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            if (leftPane)
                DrawPresetListPane(currentZone);
        }

        ImGui.SameLine(0f, gap);

        // 右侧详情与 2D 示意面板
        var rightPos = ImGui.GetCursorScreenPos();
        OmniControls.DrawPanelBackground(rightPos, new Vector2(rightWidth, height), OmniTheme.Tokens.Background);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, pad))
        using (var rightPane = ImRaii.Child("##wmRightPane", new Vector2(rightWidth, height), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            if (rightPane)
                DrawDetailPane(currentZone, supportsNative);
        }
    }

    private void DrawPresetListPane(ZoneOption currentZone)
    {
        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var sourceList = activeTab == WindowTab.Seen ? seenPresets : libraryPresets;

        OmniControls.InputTextWithHint(
            "##wmSearch",
            OmniLoc.Get(this, "Feature.WaymarkManager.SearchHint"),
            ref searchText,
            128,
            availWidth);

        if (activeTab == WindowTab.All)
        {
            DrawCategoryIconFilterBar(sourceList);
        }
        else if (activeTab == WindowTab.Seen)
        {
            using var hintColor = ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Text with { W = 0.65f });
            ImGui.TextWrapped(OmniLoc.Get(this, "Feature.WaymarkManager.SeenHint"));
        }

        ImGui.Separator();

        using var scroll = ImRaii.Child("##wmPresetScroll", ImGui.GetContentRegionAvail(), false);
        if (!scroll)
            return;

        var isSearching = searchText.Trim().Length > 0;
        if (activeTab == WindowTab.All &&
            !isSearching &&
            categoryFilterIndex == 0 &&
            currentZone.SupportsPresets &&
            !HasAnyPresetForZone(currentZone.ContentFinderConditionID, currentZone.TerritoryTypeID))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Warning with { W = 0.90f }))
                ImGui.TextWrapped(OmniLoc.Get(this, "Feature.WaymarkManager.EmptyCurrentZone"));
            OmniControls.VerticalGap(OmniTheme.Scale(4f));
        }

        var filtered = FilterPresets(sourceList);
        if (filtered.Count == 0)
        {
            using var muted = ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Text with { W = 0.62f });
            ImGui.TextWrapped(OmniLoc.Get(this, activeTab == WindowTab.Seen
                ? "Feature.WaymarkManager.EmptySeen"
                : "Feature.WaymarkManager.EmptyList"));
            return;
        }

        var groups = GroupByZone(filtered, currentZone);
        foreach (var group in groups)
        {
            var isCurrent = IsCurrentZoneKey(group.ZoneKey, currentZone);
            var headerLabel = $"[{GetCategoryLabel(group.Category)}] {group.ZoneName}";
            if (isCurrent)
                headerLabel += $" · {OmniLoc.Get(this, "Feature.WaymarkManager.CurrentBadge")}";

            var hasSelected = group.Items.Any(item => item.ID == selectedPresetID);
            var defaultOpen = isCurrent || isSearching || hasSelected || groups.Count <= 3;

            using var groupID = ImRaii.PushId((int)group.ZoneKey);
            if (isSearching)
                ImGui.SetNextItemOpen(true, ImGuiCond.Always);

            bool opened;
            if (isCurrent)
            {
                using var currentColor = ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Success);
                opened = OmniControls.CollapsingHeader(
                    $"{headerLabel}##zoneHeader",
                    (defaultOpen ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None) | ImGuiTreeNodeFlags.SpanAvailWidth);
            }
            else
            {
                opened = OmniControls.CollapsingHeader(
                    $"{headerLabel}##zoneHeader",
                    (defaultOpen ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None) | ImGuiTreeNodeFlags.SpanAvailWidth);
            }

            if (!opened)
                continue;

            foreach (var preset in group.Items)
                DrawPresetRow(preset);
        }
    }

    private void DrawCategoryIconFilterBar(List<WaymarkPresetEntry> source)
    {
        Span<int> counts = stackalloc int[CategoryFilters.Length];
        counts[0] = source.Count;
        for (var index = 0; index < source.Count; index++)
        {
            var filterIndex = GetCategoryFilterIndex(source[index].Category);
            if ((uint)filterIndex < (uint)counts.Length)
                counts[filterIndex]++;
        }

        var gap = OmniTheme.Scale(4f);
        var maxSide = MathF.Floor((MathF.Max(1f, ImGui.GetContentRegionAvail().X) - gap * (CategoryFilters.Length - 1)) / CategoryFilters.Length);
        var buttonSide = MathF.Max(OmniTheme.Scale(24f), MathF.Min(OmniTheme.ActionIconSize(), maxSide));
        var buttonSize = new Vector2(buttonSide);
        var iconInset = OmniTheme.Scale(4f);

        for (var idx = 0; idx < CategoryFilters.Length; idx++)
        {
            if (idx > 0)
                ImGui.SameLine(0f, gap);

            var selected = categoryFilterIndex == idx;
            var tooltip = $"{GetCategoryFilterLabel(idx)} ({counts[idx]})";
            if (DrawGameIconFilterButton($"##wmCatIcon_{idx}", CategoryFilters[idx].IconID, selected, buttonSize, iconInset, tooltip))
                categoryFilterIndex = idx;
        }
    }

    private static bool DrawGameIconFilterButton
    (
        string  id,
        uint    iconID,
        bool    selected,
        Vector2 size,
        float   iconInset,
        string  tooltip
    )
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        OmniControls.DrawCardBackground(pos, size, active: selected, hoverProgress: hovered ? 1f : 0f, framedBorder: true);

        if (DalamudServices.TextureProvider.GetFromGameIcon(new GameIconLookup(iconID)).GetWrapOrDefault() is { } wrap)
        {
            var drawList = ImGui.GetWindowDrawList();
            var iconMin = pos + new Vector2(iconInset);
            var iconMax = pos + size - new Vector2(iconInset);
            var tint = selected || hovered ? 0xFFFFFFFFu : 0xD8FFFFFFu;
            drawList.AddImage(wrap.Handle, iconMin, iconMax, Vector2.Zero, Vector2.One, tint);
        }

        if (hovered && tooltip.Length > 0)
            OmniControls.HelpTooltip(tooltip);

        return clicked;
    }

    private void DrawPresetRow(WaymarkPresetEntry preset)
    {
        using var rowID = ImRaii.PushId(preset.ID.GetHashCode());
        var selected = preset.ID == selectedPresetID;
        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var isSeen = activeTab == WindowTab.Seen;
        var promoteLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.Promote");
        var iconSide = OmniTheme.ActionIconSize();
        var actionSize = isSeen ? OmniControls.CompactButtonSize(promoteLabel) : new Vector2(iconSide);
        var rowPadX = OmniTheme.Scale(8f);
        var rowPadY = OmniTheme.Scale(6f);
        var rowHeight = MathF.Ceiling(MathF.Max(actionSize.Y, ImGui.GetTextLineHeight() * 2f + OmniTheme.Scale(2f)) + rowPadY * 2f);

        var rowPos = ImGui.GetCursorScreenPos();
        var rowSize = new Vector2(availWidth, rowHeight);
        var actionPos = new Vector2(rowPos.X + availWidth - rowPadX - actionSize.X, rowPos.Y + (rowHeight - actionSize.Y) * 0.5f);
        var selectableWidth = MathF.Max(OmniTheme.Scale(60f), actionPos.X - rowPos.X - OmniTheme.Scale(6f));

        var hovered = ImGui.IsMouseHoveringRect(rowPos, rowPos + rowSize, true);
        OmniControls.DrawCardBackground(rowPos, rowSize, active: selected, hoverProgress: hovered ? 1f : 0f, framedBorder: selected);

        ImGui.SetCursorScreenPos(rowPos);
        if (ImGui.InvisibleButton("##rowSelect", new Vector2(selectableWidth, rowHeight)))
        {
            selectedPresetID      = preset.ID;
            swapSourceSlotIndex   = -1;
            pendingDeletePresetID = Guid.Empty;
        }

        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && !isSeen)
        {
            var result = PlacePreset(preset, forceLocalPreview: false, respectSkipExisting: false);
            ReportPlaceResult(preset.Name, result);
        }

        var drawList = ImGui.GetWindowDrawList();
        var textMaxX = actionPos.X - OmniTheme.Scale(6f);
        drawList.PushClipRect(rowPos + new Vector2(rowPadX, 2f), new Vector2(textMaxX, rowPos.Y + rowHeight - 2f), true);

        var textBlockH = ImGui.GetTextLineHeight() * 2f + OmniTheme.Scale(2f);
        var titlePos = rowPos + new Vector2(rowPadX, (rowHeight - textBlockH) * 0.5f);
        drawList.AddText(titlePos, OmniTheme.Color(OmniTheme.Tokens.Text), preset.Name);

        var metaY = titlePos.Y + ImGui.GetTextLineHeight() + OmniTheme.Scale(2f);
        var metaX = titlePos.X;
        if (!isSeen)
        {
            if (IsEffectiveDutyStartPreset(preset))
            {
                var badge = OmniLoc.Get(this, "Feature.WaymarkManager.Badge.AutoSelected");
                drawList.AddText(new Vector2(metaX, metaY), OmniTheme.Color(OmniTheme.Tokens.Success), badge);
                metaX += OmniTextMeasurements.Measure(badge).X + OmniTheme.Scale(6f);
            }
            else if (preset.Trigger.Kind == WaymarkTriggerKind.OnChatRegex && preset.Trigger.Enabled)
            {
                var badge = OmniLoc.Get(this, "Feature.WaymarkManager.Badge.Chat");
                drawList.AddText(new Vector2(metaX, metaY), OmniTheme.Color(OmniTheme.Tokens.Warning), badge);
                metaX += OmniTextMeasurements.Measure(badge).X + OmniTheme.Scale(6f);
            }
        }

        var countText = $"{preset.ActiveCount}/{WAYMARK_COUNT}";
        var metaText = preset.Tags.Count > 0
            ? $"{string.Join(" · ", preset.Tags.Take(2))} · {countText}"
            : countText;
        drawList.AddText(new Vector2(metaX, metaY), OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.58f }), metaText);

        drawList.PopClipRect();

        ImGui.SetCursorScreenPos(actionPos);
        if (isSeen)
        {
            if (OmniControls.SmallButton(promoteLabel, false, actionSize, OmniTheme.Tokens.Success))
            {
                var promoted = PromoteSeenPreset(preset.ID);
                if (promoted is not null)
                {
                    selectedPresetID   = promoted.ID;
                    syncedEditPresetID = Guid.Empty;
                    SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.Promoted"), promoted.Name), StatusSeverity.Success);
                }
            }
        }
        else
        {
            if (OmniControls.IconButton("##quickApply", FontAwesomeIcon.Play, false, actionSize,
                    OmniLoc.Get(this, "Feature.WaymarkManager.Action.Apply")))
            {
                var result = PlacePreset(preset, forceLocalPreview: false, respectSkipExisting: false);
                ReportPlaceResult(preset.Name, result);
            }
        }

        ImGui.SetCursorScreenPos(new Vector2(rowPos.X, rowPos.Y + rowHeight + ImGui.GetStyle().ItemSpacing.Y));
    }

    private void DrawDetailPane(ZoneOption currentZone, bool supportsNative)
    {
        var sourceList = activeTab == WindowTab.Seen ? seenPresets : libraryPresets;
        var preset = sourceList.FirstOrDefault(entry => entry.ID == selectedPresetID)
                     ?? FilterPresets(sourceList).FirstOrDefault();

        if (preset is null)
        {
            var emptyText = OmniLoc.Get(this, "Feature.WaymarkManager.SelectPrompt");
            var size = OmniTextMeasurements.Measure(emptyText);
            var region = ImGui.GetContentRegionAvail();
            ImGui.SetCursorPos(ImGui.GetCursorPos() + new Vector2(
                MathF.Max(0f, (region.X - size.X) * 0.5f),
                MathF.Max(0f, (region.Y - size.Y) * 0.4f)));
            ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.55f }, emptyText);
            return;
        }

        selectedPresetID = preset.ID;
        if (syncedEditPresetID != preset.ID)
        {
            syncedEditPresetID    = preset.ID;
            editNameBuffer        = preset.Name;
            editTagsBuffer        = string.Join(", ", preset.Tags);
            editChatPatternBuffer = preset.Trigger.ChatPattern;
        }

        var isSeen = activeTab == WindowTab.Seen;
        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var zoneComboWidth = MathF.Min(OmniTheme.Scale(210f), availWidth * 0.42f);
        var nameWidth = MathF.Max(OmniTheme.Scale(120f), availWidth - zoneComboWidth - spacing);

        // 第一行：名称 + 副本归属下拉
        OmniControls.InputTextWithHint(
            "##wmEditName",
            OmniLoc.Get(this, "Feature.WaymarkManager.PresetNameHint"),
            ref editNameBuffer,
            96,
            nameWidth);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            var trimmed = editNameBuffer.Trim();
            if (trimmed.Length > 0 && !string.Equals(trimmed, preset.Name, StringComparison.Ordinal))
            {
                preset.Name         = trimmed;
                preset.UpdatedAtUTC = DateTimeOffset.UtcNow;
                SaveCurrentPool(isSeen);
            }
            else
            {
                editNameBuffer = preset.Name;
            }
        }

        ImGui.SameLine();
        DrawZoneSelectorCombo(preset, zoneComboWidth, isSeen);

        // 第二行：标签 + 核心动作按钮组
        var applyLabel = OmniLoc.Get(this, supportsNative
            ? "Feature.WaymarkManager.Action.Apply"
            : "Feature.WaymarkManager.Action.LocalPreview");
        var previewLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.LocalPreview");
        var copyLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.CopyJSON");
        var writeNativeLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.WriteNative");
        var isConfirmingDelete = pendingDeletePresetID == preset.ID;
        var deleteLabel = OmniLoc.Get(this, isConfirmingDelete
            ? "Feature.WaymarkManager.Action.ConfirmDelete"
            : "Feature.WaymarkManager.Action.Delete");

        var actionsWidth =
            OmniControls.CompactButtonSize(applyLabel).X + spacing +
            (supportsNative ? OmniControls.CompactButtonSize(previewLabel).X + spacing : 0f) +
            OmniControls.CompactButtonSize(copyLabel).X + spacing +
            OmniControls.CompactButtonSize(writeNativeLabel).X + spacing +
            OmniControls.CompactButtonSize(deleteLabel).X;

        var tagsWidth = MathF.Max(OmniTheme.Scale(100f), availWidth - actionsWidth - spacing);
        OmniControls.InputTextWithHint(
            "##wmEditTags",
            OmniLoc.Get(this, "Feature.WaymarkManager.TagsHint"),
            ref editTagsBuffer,
            96,
            tagsWidth);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            preset.Tags = editTagsBuffer
                .Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            preset.UpdatedAtUTC = DateTimeOffset.UtcNow;
            editTagsBuffer      = string.Join(", ", preset.Tags);
            SaveCurrentPool(isSeen);
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton(applyLabel, true))
        {
            var result = PlacePreset(preset, forceLocalPreview: !supportsNative, respectSkipExisting: false);
            ReportPlaceResult(preset.Name, result);
        }

        if (supportsNative)
        {
            ImGui.SameLine();
            if (OmniControls.SmallButton(previewLabel, false))
            {
                var result = PlacePreset(preset, forceLocalPreview: true, respectSkipExisting: false);
                ReportPlaceResult(preset.Name, result);
            }
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton(copyLabel, false))
        {
            ImGui.SetClipboardText(ExportSinglePresetJSON(preset));
            SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.CopiedJSON"), preset.Name), StatusSeverity.Success);
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton(writeNativeLabel, false))
        {
            activeTab = WindowTab.NativeSlots;
            SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.SelectNativeSlot"), StatusSeverity.Normal);
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton(deleteLabel, isConfirmingDelete, OmniControls.CompactButtonSize(deleteLabel), OmniTheme.Tokens.Error))
        {
            if (isConfirmingDelete)
            {
                var deletedName = preset.Name;
                RemovePreset(preset.ID, isSeen);
                pendingDeletePresetID = Guid.Empty;
                selectedPresetID      = Guid.Empty;
                syncedEditPresetID    = Guid.Empty;
                SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.Deleted"), deletedName), StatusSeverity.Warning);
                return;
            }

            pendingDeletePresetID = preset.ID;
        }

        ImGui.Separator();

        // 中区等高双卡 + 底区自动标点规则卡
        var ruleCardHeight = preset.Trigger.Kind == WaymarkTriggerKind.OnChatRegex
            ? ImGui.GetFrameHeight() * 2f + ImGui.GetStyle().ItemSpacing.Y + OmniTheme.Scale(20f)
            : ImGui.GetFrameHeight() + OmniTheme.Scale(20f);
        var splitHeight = MathF.Max(OmniTheme.Scale(220f), ImGui.GetContentRegionAvail().Y - ruleCardHeight - OmniTheme.Scale(8f));
        var cardGap = OmniTheme.Scale(8f);
        var coordCardWidth = MathF.Floor((availWidth - cardGap) * 0.56f);
        var arenaCardWidth = MathF.Max(OmniTheme.Scale(150f), availWidth - cardGap - coordCardWidth);
        var cardPad = OmniTheme.Scale(new Vector2(8f, 8f));

        var coordCardPos = ImGui.GetCursorScreenPos();
        OmniControls.DrawCardBackground(coordCardPos, new Vector2(coordCardWidth, splitHeight), active: false, hoverProgress: 0f, framedBorder: true);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, cardPad))
        using (var coordCard = ImRaii.Child("##wmCoordCard", new Vector2(coordCardWidth, splitHeight), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            if (coordCard)
                DrawCoordinateTableCard(preset, isSeen);
        }

        ImGui.SameLine(0f, cardGap);

        var arenaCardPos = ImGui.GetCursorScreenPos();
        OmniControls.DrawCardBackground(arenaCardPos, new Vector2(arenaCardWidth, splitHeight), active: false, hoverProgress: 0f, framedBorder: true);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, cardPad))
        using (var arenaCard = ImRaii.Child("##wmArenaCard", new Vector2(arenaCardWidth, splitHeight), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            if (arenaCard)
                DrawArenaPreviewCard(preset);
        }

        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        // 底部自动标点规则卡
        var rulePos = ImGui.GetCursorScreenPos();
        var ruleSize = new Vector2(availWidth, ruleCardHeight);
        OmniControls.DrawCardBackground(rulePos, ruleSize, active: false, hoverProgress: 0f, framedBorder: true);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, cardPad))
        using (var ruleCard = ImRaii.Child("##wmRuleCard", ruleSize, false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            if (ruleCard)
                DrawAutoRuleCard(preset, isSeen);
        }
    }

    private void DrawZoneSelectorCombo(WaymarkPresetEntry preset, float width, bool isSeen)
    {
        var resolved = zoneCatalog.Resolve(preset.ContentFinderConditionID, preset.TerritoryTypeID);
        var previewText = resolved.DutyName.Length > 0
            ? $"{resolved.DutyName} ({resolved.ContentFinderConditionID})"
            : OmniLoc.Get(this, "Feature.WaymarkManager.NonPresetZone");
        var fitted = ZoneProfilePanel.FitComboPreview(previewText, width);

        using var combo = OmniControls.Combo("##wmZoneCombo", fitted, width);
        if (!combo)
        {
            zoneComboSearch = string.Empty;
            return;
        }

        OmniControls.InputTextWithHint(
            "##wmZoneSearch",
            OmniLoc.Get(this, "Feature.WaymarkManager.ZoneSearchHint"),
            ref zoneComboSearch,
            64,
            MathF.Max(OmniTheme.Scale(140f), ImGui.GetContentRegionAvail().X));

        var trimmed = zoneComboSearch.Trim();
        if (trimmed.Length == 0 &&
            OmniControls.RoundedSelectable(OmniLoc.Get(this, "Feature.WaymarkManager.NonPresetZone"), preset.ContentFinderConditionID == 0))
        {
            preset.ContentFinderConditionID = 0;
            preset.TerritoryTypeID          = 0;
            preset.Category                 = WaymarkCategory.Other;
            preset.UpdatedAtUTC             = DateTimeOffset.UtcNow;
            SaveCurrentPool(isSeen);
        }

        var options = zoneCatalog.Options;
        var shown = 0;
        for (var index = 0; index < options.Count && shown < 80; index++)
        {
            var option = options[index];
            if (trimmed.Length > 0 && !option.SearchText.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                continue;

            shown++;
            var label = $"{option.DutyName} ({option.ContentFinderConditionID})";
            if (OmniControls.RoundedSelectable(label, option.ContentFinderConditionID == preset.ContentFinderConditionID))
            {
                preset.ContentFinderConditionID = option.ContentFinderConditionID;
                preset.TerritoryTypeID          = option.TerritoryTypeID;
                preset.Category                 = option.Category;
                preset.UpdatedAtUTC             = DateTimeOffset.UtcNow;
                SaveCurrentPool(isSeen);
            }
        }
    }

    private void DrawCoordinateTableCard(WaymarkPresetEntry preset, bool isSeen)
    {
        var title = OmniLoc.Get(this, "Feature.WaymarkManager.Card.Coordinates");
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.78f }, title);

        var hintText = swapSourceSlotIndex >= 0
            ? string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.SwapSelected"), SlotLabels[swapSourceSlotIndex])
            : OmniLoc.Get(this, "Feature.WaymarkManager.SwapHint");
        var helpWidth = OmniControls.HelpIconSize().X;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var rightOffset = ImGui.GetWindowContentRegionMax().X - OmniTextMeasurements.Measure(hintText).X - helpWidth - spacing;
        if (rightOffset > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + spacing)
            ImGui.SameLine(rightOffset);
        else
            ImGui.SameLine();

        ImGui.TextColored(swapSourceSlotIndex >= 0 ? OmniTheme.Tokens.Warning : OmniTheme.Tokens.Text with { W = 0.50f }, hintText);
        ImGui.SameLine();
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Coordinates.Help"));

        var activeColLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Column.Active");
        var slotColLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Column.Slot");
        var pickColLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Column.Pick");
        var headerPad = OmniTheme.Scale(14f);
        var iconSide = OmniTheme.ActionIconSize();
        var checkColW = MathF.Max(OmniTheme.CheckboxSize() + OmniTheme.Scale(10f), OmniTextMeasurements.Measure(activeColLabel).X + headerPad);
        var slotColW = MathF.Max(iconSide + OmniTheme.Scale(8f), OmniTextMeasurements.Measure(slotColLabel).X + headerPad);
        var pickColW = MathF.Max(iconSide + OmniTheme.Scale(10f), OmniTextMeasurements.Measure(pickColLabel).X + headerPad);
        var headerH = MathF.Ceiling(ImGui.GetTextLineHeight() + OmniTheme.Scale(6f));
        var rowH = MathF.Max(ImGui.GetFrameHeight(), iconSide);

        using var cellPad = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(OmniTheme.Scale(3f), OmniTheme.Scale(2f)));
        using var table = ImRaii.Table(
            "##wmCoordTable",
            6,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings,
            ImGui.GetContentRegionAvail());
        if (!table)
            return;

        ImGui.TableSetupColumn("##enable", ImGuiTableColumnFlags.WidthFixed, checkColW);
        ImGui.TableSetupColumn("##slot", ImGuiTableColumnFlags.WidthFixed, slotColW);
        ImGui.TableSetupColumn("X", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Y", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Z", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("##pick", ImGuiTableColumnFlags.WidthFixed, pickColW);
        ImGui.TableSetupScrollFreeze(0, 1);

        OmniControls.BeginTableHeaderRow(headerH);
        OmniControls.TableHeader(activeColLabel, headerH);
        OmniControls.TableHeader(slotColLabel, headerH);
        OmniControls.TableHeader("X", headerH);
        OmniControls.TableHeader("Y", headerH);
        OmniControls.TableHeader("Z", headerH);
        OmniControls.TableHeader(pickColLabel, headerH);

        var newHoveredSlot = -1;
        var anyModified = false;
        var pickSize = new Vector2(iconSide);
        var badgeSize = new Vector2(iconSide);
        var inputOffsetY = MathF.Max(0f, (rowH - ImGui.GetFrameHeight()) * 0.5f);

        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var point = preset.Points[index];
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowH);
            using var rowID = ImRaii.PushId(index);

            if (hoveredSlotIndex == index)
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, OmniTheme.Color(OmniTheme.ControlAccent with { W = 0.16f }));

            ImGui.TableNextColumn();
            var active = point.Active;
            var checkSize = OmniControls.MeasureCheckbox(string.Empty);
            OmniControls.CenterTableItem(checkSize, rowH);
            if (OmniControls.Checkbox("##active", ref active))
            {
                point.Active = active;
                anyModified  = true;
            }
            if (ImGui.IsItemHovered())
                newHoveredSlot = index;

            ImGui.TableNextColumn();
            OmniControls.CenterTableItem(badgeSize, rowH);
            if (DrawSlotBadgeButton(index, badgeSize, point.Active, swapSourceSlotIndex == index))
            {
                if (swapSourceSlotIndex < 0)
                    swapSourceSlotIndex = index;
                else if (swapSourceSlotIndex == index)
                    swapSourceSlotIndex = -1;
                else
                {
                    (preset.Points[swapSourceSlotIndex], preset.Points[index]) = (preset.Points[index], preset.Points[swapSourceSlotIndex]);
                    SetStatusMessage(string.Format(
                        OmniLoc.Get(this, "Feature.WaymarkManager.Status.Swapped"),
                        SlotLabels[swapSourceSlotIndex],
                        SlotLabels[index]), StatusSeverity.Info);
                    swapSourceSlotIndex = -1;
                    anyModified         = true;
                }
            }
            if (ImGui.IsItemHovered())
                newHoveredSlot = index;

            using (ImRaii.Disabled(!point.Active))
            {
                ImGui.TableNextColumn();
                if (inputOffsetY > 0f)
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() + inputOffsetY);
                var x = point.X;
                if (OmniControls.InputFloat("##x", ref x, MathF.Max(1f, ImGui.GetContentRegionAvail().X), 0f, 0f, "%.2f") && float.IsFinite(x))
                    point.X = x;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    anyModified = true;
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    newHoveredSlot = index;

                ImGui.TableNextColumn();
                if (inputOffsetY > 0f)
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() + inputOffsetY);
                var y = point.Y;
                if (OmniControls.InputFloat("##y", ref y, MathF.Max(1f, ImGui.GetContentRegionAvail().X), 0f, 0f, "%.2f") && float.IsFinite(y))
                    point.Y = y;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    anyModified = true;
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    newHoveredSlot = index;

                ImGui.TableNextColumn();
                if (inputOffsetY > 0f)
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() + inputOffsetY);
                var z = point.Z;
                if (OmniControls.InputFloat("##z", ref z, MathF.Max(1f, ImGui.GetContentRegionAvail().X), 0f, 0f, "%.2f") && float.IsFinite(z))
                    point.Z = z;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    anyModified = true;
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    newHoveredSlot = index;
            }

            ImGui.TableNextColumn();
            OmniControls.CenterTableItem(pickSize, rowH);
            if (OmniControls.IconButton("##pickPos", FontAwesomeIcon.Crosshairs, false, pickSize,
                    OmniLoc.Get(this, "Feature.WaymarkManager.Action.PickPlayerPosition")))
            {
                if (TryGetLocalPlayerPosition(out var playerPos))
                {
                    point.X      = MathF.Round(playerPos.X, 2);
                    point.Y      = MathF.Round(playerPos.Y, 2);
                    point.Z      = MathF.Round(playerPos.Z, 2);
                    point.Active = true;
                    anyModified  = true;
                    SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.PickedPos"), SlotLabels[index]), StatusSeverity.Success);
                }
            }
            if (ImGui.IsItemHovered())
                newHoveredSlot = index;
        }

        if (newHoveredSlot >= 0)
            hoveredSlotIndex = newHoveredSlot;
        else if (!ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows))
            hoveredSlotIndex = -1;

        if (anyModified)
        {
            preset.UpdatedAtUTC = DateTimeOffset.UtcNow;
            SaveCurrentPool(isSeen);
        }
    }

    private void DrawArenaPreviewCard(WaymarkPresetEntry preset) =>
        DrawArenaCanvas("##wmArenaCanvas", preset.Points, ref hoveredSlotIndex);

    private void DrawArenaCanvas(string canvasID, WaymarkPoint[] points, ref int hoveredSlot)
    {
        ComputeArenaBounds(points, out var centerX, out var centerZ, out var halfSpan);

        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.78f }, OmniLoc.Get(this, "Feature.WaymarkManager.Card.Arena"));
        var centerLabel = $"({centerX:0}, {centerZ:0})";
        var rightX = ImGui.GetWindowContentRegionMax().X - OmniTextMeasurements.Measure(centerLabel).X;
        if (rightX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + OmniTheme.Scale(6f))
            ImGui.SameLine(rightX);
        else
            ImGui.SameLine();
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.50f }, centerLabel);

        var avail = ImGui.GetContentRegionAvail();
        var canvasSize = new Vector2(MathF.Max(OmniTheme.Scale(120f), avail.X), MathF.Max(OmniTheme.Scale(120f), avail.Y));
        var canvasPos = ImGui.GetCursorScreenPos();

        ImGui.InvisibleButton(canvasID, canvasSize);
        var drawList = ImGui.GetWindowDrawList();
        var radius = OmniTheme.Scale(6f);
        var canvasBg = OmniTheme.UsesDarkPalette
            ? Vector4.Lerp(OmniTheme.Tokens.Background, OmniTheme.Tokens.Surface, 0.25f) with { W = 1f }
            : Vector4.Lerp(OmniTheme.Tokens.Background, OmniTheme.Tokens.Surface, 0.35f) with { W = 1f };

        drawList.AddRectFilled(canvasPos, canvasPos + canvasSize, OmniTheme.Color(canvasBg), radius);
        drawList.AddRect(canvasPos, canvasPos + canvasSize, OmniTheme.Color(OmniTheme.Tokens.Border), radius, ImDrawFlags.RoundCornersAll, OmniTheme.BorderThickness());

        var inset = OmniTheme.Scale(18f);
        var plotSide = MathF.Max(OmniTheme.Scale(60f), MathF.Min(canvasSize.X, canvasSize.Y) - inset * 2f);
        var plotCenter = canvasPos + canvasSize * 0.5f;
        var plotHalf = plotSide * 0.5f;
        var plotMin = plotCenter - new Vector2(plotHalf);
        var plotMax = plotCenter + new Vector2(plotHalf);

        var gridColor = OmniTheme.Color(OmniTheme.Tokens.Border with { W = OmniTheme.UsesDarkPalette ? 0.14f : 0.26f });
        var axisColor = OmniTheme.Color(OmniTheme.Tokens.Border with { W = OmniTheme.UsesDarkPalette ? 0.32f : 0.48f });

        drawList.AddRect(plotMin, plotMax, axisColor, OmniTheme.Scale(6f));
        drawList.AddCircle(plotCenter, plotHalf * 0.82f, gridColor, 48, 1f);

        for (var step = 1; step <= 3; step++)
        {
            var offset = plotSide * (step / 4f);
            var lineColor = step == 2 ? axisColor : gridColor;
            drawList.AddLine(new Vector2(plotMin.X + offset, plotMin.Y), new Vector2(plotMin.X + offset, plotMax.Y), lineColor, 1f);
            drawList.AddLine(new Vector2(plotMin.X, plotMin.Y + offset), new Vector2(plotMax.X, plotMin.Y + offset), lineColor, 1f);
        }

        var northText = "N";
        var northSize = OmniTextMeasurements.Measure(northText);
        drawList.AddText(new Vector2(plotCenter.X - northSize.X * 0.5f, plotMin.Y - northSize.Y - OmniTheme.Scale(1f)),
            OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.72f }), northText);

        var mousePos = ImGui.GetMousePos();
        var canvasHovered = ImGui.IsItemHovered();
        var arenaHoverSlot = -1;
        var closestDistSq = float.MaxValue;
        var markerRadius = OmniTheme.Scale(14f);
        var hitRadiusSq = (markerRadius + OmniTheme.Scale(4f)) * (markerRadius + OmniTheme.Scale(4f));

        Span<Vector2> screenPositions = stackalloc Vector2[WAYMARK_COUNT];
        for (var index = 0; index < WAYMARK_COUNT && index < points.Length; index++)
        {
            var pt = points[index];
            if (!pt.Active)
                continue;

            var nx = Math.Clamp((pt.X - centerX) / halfSpan, -0.95f, 0.95f);
            var nz = Math.Clamp((pt.Z - centerZ) / halfSpan, -0.95f, 0.95f);
            var pos = plotCenter + new Vector2(nx * plotHalf * 0.92f, nz * plotHalf * 0.92f);
            screenPositions[index] = pos;

            if (canvasHovered)
            {
                var dSq = Vector2.DistanceSquared(mousePos, pos);
                if (dSq <= hitRadiusSq && dSq < closestDistSq)
                {
                    closestDistSq  = dSq;
                    arenaHoverSlot = index;
                }
            }
        }

        if (canvasHovered)
            hoveredSlot = arenaHoverSlot;

        for (var index = 0; index < WAYMARK_COUNT && index < points.Length; index++)
        {
            var pt = points[index];
            if (!pt.Active)
                continue;

            var pos = screenPositions[index];
            var isHovered = hoveredSlot == index;
            var r = isHovered ? markerRadius + OmniTheme.Scale(3f) : markerRadius;
            var color = GetWaymarkColor(index);

            if (isHovered)
            {
                drawList.AddCircleFilled(pos, r + OmniTheme.Scale(3f), OmniTheme.Color(color with { W = 0.20f }), 24);
                drawList.AddCircle(pos, r + OmniTheme.Scale(3f), OmniTheme.Color(color with { W = 0.80f }), 24, OmniTheme.Scale(1.6f));
            }

            if (DalamudServices.TextureProvider.GetFromGameIcon(new GameIconLookup(WaymarkIconIDs[index])).GetWrapOrDefault() is { } wrap)
            {
                var halfIcon = new Vector2(r);
                drawList.AddImage(wrap.Handle, pos - halfIcon, pos + halfIcon);
            }
            else
            {
                var fillU32 = OmniTheme.Color(OmniTheme.Tokens.Background with { W = 0.90f });
                var strokeU32 = OmniTheme.Color(color);
                drawList.AddCircleFilled(pos, r * 0.85f, fillU32, 24);
                drawList.AddCircle(pos, r * 0.85f, strokeU32, 24, OmniTheme.Scale(1.6f));
                var label = SlotLabels[index];
                var textSize = OmniTextMeasurements.Measure(label);
                drawList.AddText(pos - textSize * 0.5f, strokeU32, label);
            }
        }

        if (canvasHovered && arenaHoverSlot >= 0 && arenaHoverSlot < points.Length && points[arenaHoverSlot].Active)
        {
            var pt = points[arenaHoverSlot];
            OmniControls.HelpTooltip($"{SlotLabels[arenaHoverSlot]}: ({pt.X:0.00}, {pt.Y:0.00}, {pt.Z:0.00})", requireItemHover: false);
        }
    }

    private void DrawAutoRuleCard(WaymarkPresetEntry preset, bool isSeen)
    {
        var trigger = preset.Trigger;
        var changed = false;

        var kindWidth = OmniTheme.Scale(124f);
        var kindLabel = GetTriggerKindLabel(trigger.Kind);
        using (var combo = OmniControls.Combo("##wmTriggerKind", kindLabel, kindWidth))
        {
            if (combo)
            {
                if (OmniControls.RoundedSelectable(GetTriggerKindLabel(WaymarkTriggerKind.OnDutyStart), trigger.Kind == WaymarkTriggerKind.OnDutyStart))
                {
                    trigger.Kind = WaymarkTriggerKind.OnDutyStart;
                    changed      = true;
                }

                if (OmniControls.RoundedSelectable(GetTriggerKindLabel(WaymarkTriggerKind.OnChatRegex), trigger.Kind == WaymarkTriggerKind.OnChatRegex))
                {
                    trigger.Kind = WaymarkTriggerKind.OnChatRegex;
                    changed      = true;
                }
            }
        }

        ImGui.SameLine();
        if (trigger.Kind == WaymarkTriggerKind.OnDutyStart)
        {
            var hasZone = !isSeen && (preset.ContentFinderConditionID != 0 || preset.TerritoryTypeID != 0);
            var isSelectedScheme = hasZone && IsEffectiveDutyStartPreset(preset);
            using (ImRaii.Disabled(!hasZone))
            {
                if (isSelectedScheme)
                {
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(OmniTheme.Tokens.Success, OmniLoc.Get(this, "Feature.WaymarkManager.AutoScheme.CurrentActive"));
                    ImGui.SameLine();
                    if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.WaymarkManager.AutoScheme.DisableZone"), false))
                    {
                        SetZoneAutoPreset(preset.ContentFinderConditionID, preset.TerritoryTypeID, Guid.Empty);
                        SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.AutoSchemeDisabled"), StatusSeverity.Warning);
                    }
                }
                else
                {
                    if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.WaymarkManager.AutoScheme.SetAsActive"), false))
                    {
                        SetZoneAutoPreset(preset.ContentFinderConditionID, preset.TerritoryTypeID, preset.ID);
                        SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.AutoSchemeSelected"), preset.Name), StatusSeverity.Success);
                    }
                }
            }
        }
        else
        {
            var enabled = trigger.Enabled;
            if (OmniControls.Checkbox(OmniLoc.Get(this, "Feature.WaymarkManager.Rule.Enable"), ref enabled))
            {
                trigger.Enabled = enabled;
                changed         = true;
            }
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.WaymarkManager.Rule.Delay"));
        ImGui.SameLine();
        var delay = trigger.DelayMilliseconds;
        var delayWidth = OmniTheme.Scale(72f);
        if (OmniControls.InputInt("##wmTriggerDelay", ref delay, delayWidth, centerText: true))
            trigger.DelayMilliseconds = Math.Clamp(delay, 0, MAX_TRIGGER_DELAY_MS);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            trigger.DelayMilliseconds = Math.Clamp(trigger.DelayMilliseconds, 0, MAX_TRIGGER_DELAY_MS);
            changed                   = true;
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.72f }, OmniNumberFormatter.MillisecondsUnit);

        ImGui.SameLine();
        var skipExisting = trigger.SkipWhenMarkersExist;
        if (OmniControls.Checkbox(OmniLoc.Get(this, "Feature.WaymarkManager.Rule.SkipExisting"), ref skipExisting))
        {
            trigger.SkipWhenMarkersExist = skipExisting;
            changed                      = true;
        }

        ImGui.SameLine();
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Rule.Help"));

        if (trigger.Kind == WaymarkTriggerKind.OnChatRegex)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.WaymarkManager.Rule.ChatPattern"));
            ImGui.SameLine();
            var patternWidth = MathF.Max(OmniTheme.Scale(140f), ImGui.GetContentRegionAvail().X);
            OmniControls.InputTextWithHint(
                "##wmChatPattern",
                OmniLoc.Get(this, "Feature.WaymarkManager.Rule.ChatPatternHint"),
                ref editChatPatternBuffer,
                160,
                patternWidth);
            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                trigger.ChatPattern = editChatPatternBuffer.Trim();
                changed             = true;
            }
        }

        if (changed)
        {
            preset.UpdatedAtUTC = DateTimeOffset.UtcNow;
            SaveCurrentPool(isSeen);
        }
    }

    private void DrawNativeSlotsView(float height, bool supportsNative)
    {
        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var gap = OmniTheme.Scale(8f);
        var leftWidth = MathF.Floor((availWidth - gap) * 0.56f);
        var rightWidth = MathF.Max(OmniTheme.Scale(260f), availWidth - leftWidth - gap);
        var pad = OmniTheme.Scale(new Vector2(10f, 10f));

        // 左侧原生 30 格存档列表 + 翻页
        var leftPos = ImGui.GetCursorScreenPos();
        OmniControls.DrawPanelBackground(leftPos, new Vector2(leftWidth, height), OmniTheme.Tokens.Background);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, pad))
        using (var leftPane = ImRaii.Child("##wmNativePane", new Vector2(leftWidth, height), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            if (leftPane)
                DrawNativeSlotListPane();
        }

        ImGui.SameLine(0f, gap);

        // 右侧点击存档对应的 2D 俯视预览
        var rightPos = ImGui.GetCursorScreenPos();
        OmniControls.DrawPanelBackground(rightPos, new Vector2(rightWidth, height), OmniTheme.Tokens.Background);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, pad))
        using (var rightPane = ImRaii.Child("##wmNativePreviewPane", new Vector2(rightWidth, height), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            if (rightPane)
                DrawNativeSlotPreviewPane(supportsNative);
        }
    }

    private void DrawNativeSlotListPane()
    {
        ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.WaymarkManager.Native.Title"));
        ImGui.SameLine();
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Native.Help"));
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        var selectedForWrite = libraryPresets.FirstOrDefault(p => p.ID == selectedPresetID) ?? libraryPresets.FirstOrDefault();
        var startSlot = nativePageIndex * NATIVE_SLOTS_PER_PAGE;
        var pagerButtonSide = OmniTheme.ActionIconSize();
        var listHeight = MathF.Max(OmniTheme.Scale(180f), ImGui.GetContentRegionAvail().Y - pagerButtonSide - OmniTheme.Scale(8f));

        using (var listChild = ImRaii.Child("##wmNativeSlotList", new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), listHeight), false))
        {
            if (listChild)
            {
                var rowAvailW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
                var rowH = MathF.Max(OmniTheme.Scale(50f), ImGui.GetFrameHeight() + OmniTheme.Scale(16f));
                var importBtnLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Native.ImportToLibrary");
                var writeBtnLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Native.WriteSelected");
                var confirmWriteLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Native.ConfirmWrite");
                var spacing = ImGui.GetStyle().ItemSpacing.X;

                for (var offset = 0; offset < NATIVE_SLOTS_PER_PAGE; offset++)
                {
                    var slotIndex = startSlot + offset;
                    var snapshot = ReadNativeSlot(slotIndex);
                    var isSelected = selectedNativeSlotIndex == slotIndex;
                    using var idScope = ImRaii.PushId(slotIndex);

                    var rowPos = ImGui.GetCursorScreenPos();
                    var rowSize = new Vector2(rowAvailW, rowH);
                    var isConfirming = pendingNativeWriteSlot == slotIndex;
                    var effectiveWriteLabel = isConfirming ? confirmWriteLabel : writeBtnLabel;
                    var writeBtnSize = OmniControls.CompactButtonSize(effectiveWriteLabel);
                    var importBtnSize = OmniControls.CompactButtonSize(importBtnLabel);
                    var btnY = rowPos.Y + (rowH - writeBtnSize.Y) * 0.5f;
                    var writeX = rowPos.X + rowAvailW - OmniTheme.Scale(8f) - writeBtnSize.X;
                    var importX = writeX - spacing - importBtnSize.X;
                    var selectableW = MathF.Max(OmniTheme.Scale(80f), importX - rowPos.X - OmniTheme.Scale(6f));

                    var hovered = ImGui.IsMouseHoveringRect(rowPos, rowPos + rowSize, true);
                    OmniControls.DrawCardBackground(rowPos, rowSize, active: isSelected, hoverProgress: hovered ? 1f : 0f, framedBorder: isSelected);

                    ImGui.SetCursorScreenPos(rowPos);
                    if (ImGui.InvisibleButton("##nativeSlotSelect", new Vector2(selectableW, rowH)))
                    {
                        selectedNativeSlotIndex = slotIndex;
                        hoveredNativeSlotMarker = -1;
                        pendingNativeWriteSlot  = -1;
                    }

                    var drawList = ImGui.GetWindowDrawList();
                    var numText = (slotIndex + 1).ToString(CultureInfo.InvariantCulture);
                    var numSize = OmniTextMeasurements.Measure(numText);
                    drawList.AddText(rowPos + new Vector2(OmniTheme.Scale(16f) - numSize.X * 0.5f, (rowH - numSize.Y) * 0.5f),
                        OmniTheme.Color(isSelected ? OmniTheme.ControlAccent : OmniTheme.Tokens.Text with { W = 0.72f }), numText);

                    var textX = rowPos.X + OmniTheme.Scale(34f);
                    drawList.PushClipRect(new Vector2(textX, rowPos.Y + 2f), new Vector2(importX - OmniTheme.Scale(6f), rowPos.Y + rowH - 2f), true);
                    if (snapshot.IsEmpty)
                    {
                        drawList.AddText(new Vector2(textX, rowPos.Y + (rowH - ImGui.GetTextLineHeight()) * 0.5f),
                            OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.45f }),
                            OmniLoc.Get(this, "Feature.WaymarkManager.Native.EmptySlot"));
                    }
                    else
                    {
                        var activeCount = CountActivePoints(snapshot.Points);
                        var topY = rowPos.Y + (rowH - ImGui.GetTextLineHeight() * 2f - OmniTheme.Scale(2f)) * 0.5f;
                        drawList.AddText(new Vector2(textX, topY), OmniTheme.Color(OmniTheme.Tokens.Text), snapshot.ZoneName);
                        drawList.AddText(new Vector2(textX, topY + ImGui.GetTextLineHeight() + OmniTheme.Scale(2f)),
                            OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.55f }),
                            $"CFC {snapshot.ContentFinderConditionID} · {activeCount}/{WAYMARK_COUNT}");
                    }
                    drawList.PopClipRect();

                    ImGui.SetCursorScreenPos(new Vector2(importX, btnY));
                    using (ImRaii.Disabled(snapshot.IsEmpty))
                    {
                        if (OmniControls.SmallButton(importBtnLabel, false, importBtnSize, OmniTheme.Tokens.Success))
                        {
                            selectedNativeSlotIndex = slotIndex;
                            ImportNativeSlotToLibrary(snapshot);
                        }
                    }

                    ImGui.SetCursorScreenPos(new Vector2(writeX, btnY));
                    var canWrite = selectedForWrite is { ContentFinderConditionID: > 0 };
                    using (ImRaii.Disabled(!canWrite))
                    {
                        if (OmniControls.SmallButton(effectiveWriteLabel, isConfirming, writeBtnSize,
                                isConfirming ? OmniTheme.Tokens.Warning : OmniTheme.Tokens.Text))
                        {
                            selectedNativeSlotIndex = slotIndex;
                            if (!snapshot.IsEmpty && !isConfirming)
                            {
                                pendingNativeWriteSlot = slotIndex;
                            }
                            else
                            {
                                pendingNativeWriteSlot = -1;
                                if (TryWriteNativeSlot(slotIndex, selectedForWrite!))
                                    SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.WrittenNative"), selectedForWrite!.Name, slotIndex + 1), StatusSeverity.Success);
                                else
                                    SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.WriteNativeFailed"), StatusSeverity.Error);
                            }
                        }
                    }

                    ImGui.SetCursorScreenPos(new Vector2(rowPos.X, rowPos.Y + rowH + ImGui.GetStyle().ItemSpacing.Y));
                }
            }
        }

        // 底部 6 页方正翻页条（使用主题标准图标按钮尺寸）
        var square = new Vector2(pagerButtonSide);
        using (ImRaii.Disabled(nativePageIndex <= 0))
        {
            if (OmniControls.IconButton("##nativePrev", FontAwesomeIcon.ChevronLeft, false, square, string.Empty))
                SelectNativePage(nativePageIndex - 1);
        }

        for (var page = 0; page < NATIVE_PAGE_COUNT; page++)
        {
            ImGui.SameLine();
            if (OmniControls.SmallButton((page + 1).ToString(CultureInfo.InvariantCulture), nativePageIndex == page, square))
                SelectNativePage(page);
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(nativePageIndex >= NATIVE_PAGE_COUNT - 1))
        {
            if (OmniControls.IconButton("##nativeNext", FontAwesomeIcon.ChevronRight, false, square, string.Empty))
                SelectNativePage(nativePageIndex + 1);
        }

        var pageInfo = string.Format(
            OmniLoc.Get(this, "Feature.WaymarkManager.Native.PageSummary"),
            nativePageIndex + 1,
            NATIVE_PAGE_COUNT,
            startSlot + 1,
            startSlot + NATIVE_SLOTS_PER_PAGE);
        var infoX = ImGui.GetWindowContentRegionMax().X - OmniTextMeasurements.Measure(pageInfo).X;
        if (infoX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + OmniTheme.Scale(8f))
            ImGui.SameLine(infoX);
        else
            ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.68f }, pageInfo);
    }

    private void SelectNativePage(int page)
    {
        nativePageIndex         = Math.Clamp(page, 0, NATIVE_PAGE_COUNT - 1);
        selectedNativeSlotIndex = nativePageIndex * NATIVE_SLOTS_PER_PAGE;
        hoveredNativeSlotMarker = -1;
        pendingNativeWriteSlot  = -1;
    }

    private void ImportNativeSlotToLibrary(NativeSlotSnapshot snapshot)
    {
        if (snapshot.IsEmpty)
            return;

        var imported = AddPreset(new WaymarkPresetEntry
        {
            Name                     = $"{snapshot.ZoneName} (#{snapshot.SlotIndex + 1})",
            ContentFinderConditionID = snapshot.ContentFinderConditionID,
            TerritoryTypeID          = snapshot.TerritoryTypeID,
            Category                 = zoneCatalog.Resolve(snapshot.ContentFinderConditionID, snapshot.TerritoryTypeID).Category,
            Points                   = ClonePoints(snapshot.Points),
            Source                   = WaymarkSourceKind.NativeSlot,
            UpdatedAtUTC             = DateTimeOffset.UtcNow
        });
        selectedPresetID   = imported.ID;
        syncedEditPresetID = Guid.Empty;
        SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.ImportedNative"), snapshot.SlotIndex + 1, imported.Name), StatusSeverity.Success);
    }

    private void DrawNativeSlotPreviewPane(bool supportsNative)
    {
        var slotIndex = Math.Clamp(selectedNativeSlotIndex, 0, NATIVE_PRESET_SLOT_COUNT - 1);
        var snapshot = ReadNativeSlot(slotIndex);

        var title = string.Format(
            OmniLoc.Get(this, "Feature.WaymarkManager.Native.PreviewTitle"),
            slotIndex + 1,
            snapshot.IsEmpty ? OmniLoc.Get(this, "Feature.WaymarkManager.Native.EmptySlot") : snapshot.ZoneName);
        ImGui.TextUnformatted(title);

        if (snapshot.IsEmpty)
        {
            OmniControls.VerticalGap(OmniTheme.Scale(12f));
            using var muted = ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Text with { W = 0.58f });
            ImGui.TextWrapped(OmniLoc.Get(this, "Feature.WaymarkManager.Native.EmptyPreview"));
            return;
        }

        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.60f }, $"CFC {snapshot.ContentFinderConditionID}");
        OmniControls.VerticalGap(OmniTheme.Scale(4f));

        var applyLabel = OmniLoc.Get(this, supportsNative
            ? "Feature.WaymarkManager.Action.Apply"
            : "Feature.WaymarkManager.Action.LocalPreview");
        if (OmniControls.SmallButton(applyLabel, true))
        {
            var tempEntry = new WaymarkPresetEntry
            {
                Name                     = snapshot.ZoneName,
                ContentFinderConditionID = snapshot.ContentFinderConditionID,
                TerritoryTypeID          = snapshot.TerritoryTypeID,
                Points                   = snapshot.Points
            };
            var result = PlacePreset(tempEntry, forceLocalPreview: !supportsNative, respectSkipExisting: false);
            ReportPlaceResult(snapshot.ZoneName, result);
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.WaymarkManager.Native.ImportToLibrary"), false))
            ImportNativeSlotToLibrary(snapshot);

        ImGui.Separator();

        DrawArenaCanvas("##wmNativeArenaCanvas", snapshot.Points, ref hoveredNativeSlotMarker);
    }

    private static int CountActivePoints(WaymarkPoint[] points)
    {
        var count = 0;
        for (var index = 0; index < WAYMARK_COUNT && index < points.Length; index++)
        {
            if (points[index] is { Active: true })
                count++;
        }

        return count;
    }

    private void DrawSettingsView(float height)
    {
        var changed = false;
        if (hotkey is { IsCapturing: true } && hotkey.TryCapture())
            changed = true;

        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var pos = ImGui.GetCursorScreenPos();
        OmniControls.DrawPanelBackground(pos, new Vector2(availWidth, height), OmniTheme.Tokens.Background);

        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, OmniTheme.Scale(new Vector2(12f, 12f)));
        using var pane = ImRaii.Child("##wmSettingsPane", new Vector2(availWidth, height), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!pane)
            return;

        var innerWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var cardPad = OmniTheme.Scale(new Vector2(12f, 10f));
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var helpSize = OmniControls.HelpIconSize();

        // 卡片 1：常规与自动化配置
        var generalRows = innerWidth >= OmniTheme.Scale(700f) ? 2 : 3;
        var generalCardH = ImGui.GetTextLineHeight() + ImGui.GetFrameHeight() * generalRows + OmniTheme.Scale(36f + (generalRows - 1) * 6f);
        var generalPos = ImGui.GetCursorScreenPos();
        OmniControls.DrawCardBackground(generalPos, new Vector2(innerWidth, generalCardH), active: false, hoverProgress: 0f, framedBorder: true);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, cardPad))
        using (var generalChild = ImRaii.Child("##wmSettingsGeneral", new Vector2(innerWidth, generalCardH), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding))
        {
            if (generalChild)
            {
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.WaymarkManager.Settings.GeneralTitle"));
                OmniControls.VerticalGap(OmniTheme.Scale(6f));

                var autoPlaceLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.AutoPlace");
                var skipExistingLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.SkipExisting");
                var autoCaptureLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.AutoCapture");
                var notifyNoPresetLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.NotifyNoPreset");
                var safetyLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.SafetyChecks");
                var hotkeyLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey");

                using var table = OmniControls.SettingsTable(
                    "##wmWindowSettingsTable",
                    [
                        OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(autoPlaceLabel), helpSize], spacing),
                        OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(skipExistingLabel), helpSize], spacing),
                        OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(autoCaptureLabel), helpSize], spacing),
                        OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(notifyNoPresetLabel), helpSize], spacing),
                        OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(safetyLabel), helpSize], spacing),
                        OmniControls.MeasureGroup([OmniTextMeasurements.Measure(hotkeyLabel), OmniControls.CompactButtonSize("Ctrl + Shift + W"), helpSize], spacing)
                    ],
                    ["##wmSetC1", "##wmSetC2", "##wmSetC3"],
                    columnsPerRow: 3,
                    flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
                if (table)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var autoPlace = config.AutoPlaceEnabled;
                    if (OmniControls.Checkbox(autoPlaceLabel, ref autoPlace))
                    {
                        config.AutoPlaceEnabled = autoPlace;
                        changed                 = true;
                    }
                    OmniControls.SameLineOrWrap(helpSize.X, spacing);
                    OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.AutoPlace.Help"), referenceText: autoPlaceLabel);

                    ImGui.TableNextColumn();
                    var skipExisting = config.SkipWhenMarkersExist;
                    if (OmniControls.Checkbox(skipExistingLabel, ref skipExisting))
                    {
                        config.SkipWhenMarkersExist = skipExisting;
                        changed                     = true;
                    }
                    OmniControls.SameLineOrWrap(helpSize.X, spacing);
                    OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.SkipExisting.Help"), referenceText: skipExistingLabel);

                    ImGui.TableNextColumn();
                    var autoCapture = config.AutoCaptureSeen;
                    if (OmniControls.Checkbox(autoCaptureLabel, ref autoCapture))
                    {
                        config.AutoCaptureSeen = autoCapture;
                        changed                = true;
                    }
                    OmniControls.SameLineOrWrap(helpSize.X, spacing);
                    OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.AutoCapture.Help"), referenceText: autoCaptureLabel);

                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var notifyNoPreset = config.NotifyWhenNoPreset;
                    if (OmniControls.Checkbox(notifyNoPresetLabel, ref notifyNoPreset))
                    {
                        config.NotifyWhenNoPreset = notifyNoPreset;
                        changed                   = true;
                    }
                    OmniControls.SameLineOrWrap(helpSize.X, spacing);
                    OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.NotifyNoPreset.Help"), referenceText: notifyNoPresetLabel);

                    ImGui.TableNextColumn();
                    var safetyChecks = config.SafetyChecksEnabled;
                    if (OmniControls.Checkbox(safetyLabel, ref safetyChecks))
                    {
                        config.SafetyChecksEnabled = safetyChecks;
                        changed                    = true;
                    }
                    OmniControls.SameLineOrWrap(helpSize.X, spacing);
                    OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.SafetyChecks.Help"), referenceText: safetyLabel);

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(hotkeyLabel);
                    ImGui.SameLine();
                    var hotkeyText = hotkey is { IsCapturing: true }
                        ? OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey.Capturing")
                        : hotkey?.FormatDisplay(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey.Unbound"))
                          ?? OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey.Unbound");
                    if (OmniControls.SmallButton($"{hotkeyText}##wmHotkeyBtn", hotkey is { IsCapturing: true }))
                        hotkey?.StartCapture();
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && config.ToggleWindowHotkey != 0)
                    {
                        hotkey?.Clear();
                        changed = true;
                    }
                    OmniControls.SameLineOrWrap(helpSize.X, spacing);
                    OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Setting.Hotkey.Help"), referenceText: hotkeyLabel);
                }
            }
        }

        OmniControls.VerticalGap(OmniTheme.Scale(10f));

        // 卡片 2：内置预设库与重置
        var builtinSummaryText = string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Settings.BuiltinSummary"), builtinPackCount);
        var builtinSummaryH = OmniTextMeasurements.MeasureWrapped(builtinSummaryText, MathF.Max(1f, innerWidth - cardPad.X * 2f)).Y;
        var builtinCardH = ImGui.GetTextLineHeight() + builtinSummaryH + ImGui.GetFrameHeight() + cardPad.Y * 2f + OmniTheme.Scale(18f);
        var builtinPos = ImGui.GetCursorScreenPos();
        OmniControls.DrawCardBackground(builtinPos, new Vector2(innerWidth, builtinCardH), active: false, hoverProgress: 0f, framedBorder: true);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, cardPad))
        using (var builtinChild = ImRaii.Child("##wmSettingsBuiltin", new Vector2(innerWidth, builtinCardH), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            if (builtinChild)
            {
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.WaymarkManager.Settings.BuiltinTitle"));
                OmniControls.VerticalGap(OmniTheme.Scale(4f));

                using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Text with { W = 0.72f }))
                    ImGui.TextWrapped(builtinSummaryText);

                OmniControls.VerticalGap(OmniTheme.Scale(6f));
                var restoreLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Settings.RestoreBuiltin");
                if (OmniControls.SmallButton(restoreLabel, false))
                {
                    var restored = RestoreBuiltinPresets();
                    SetStatusMessage(
                        restored > 0
                            ? string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.RestoredBuiltin"), restored)
                            : OmniLoc.Get(this, "Feature.WaymarkManager.Status.BuiltinUpToDate"),
                        restored > 0 ? StatusSeverity.Success : StatusSeverity.Normal);
                }
                ImGui.SameLine();
                OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Settings.RestoreBuiltin.Help"), referenceText: restoreLabel);

                ImGui.SameLine();
                if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.WaymarkManager.Settings.ResetDefaults"), false))
                {
                    ResetSettings();
                    changed = true;
                    SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.SettingsReset"), StatusSeverity.Normal);
                }
            }
        }

        if (changed)
            saveConfig();
    }

    private void DrawStatusBar(ZoneOption currentZone, bool supportsNative, float barHeight)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), barHeight);
        OmniControls.DrawPanelBackground(pos, size, OmniTheme.Tokens.Background);

        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(OmniTheme.Scale(10f), 0f));
        using var bar = ImRaii.Child("##wmStatusBar", size, false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!bar)
            return;

        var textY = MathF.Floor(MathF.Max(0f, (barHeight - ImGui.GetTextLineHeight()) * 0.5f));
        ImGui.SetCursorPosY(textY);

        var modeText = OmniLoc.Get(this, supportsNative
            ? "Feature.WaymarkManager.ZoneMode.Synced"
            : "Feature.WaymarkManager.ZoneMode.LocalOnly");
        ImGui.TextColored(supportsNative ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Warning, $"[{modeText}]");

        ImGui.SameLine();
        ImGui.SetCursorPosY(textY);
        var zoneLabel = currentZone.DutyName.Length > 0
            ? currentZone.ContentFinderConditionID != 0
                ? $"{currentZone.DutyName} (CFC {currentZone.ContentFinderConditionID})"
                : currentZone.DutyName
            : OmniLoc.Get(this, "Feature.WaymarkManager.UnknownZone");
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.72f }, zoneLabel);

        var rightText = statusMessage.Length > 0
            ? statusMessage
            : OmniLoc.Get(this, config.AutoPlaceEnabled
                ? "Feature.WaymarkManager.StatusBar.AutoOn"
                : "Feature.WaymarkManager.StatusBar.AutoOff");
        var rightColor = statusMessage.Length > 0
            ? statusSeverity switch
            {
                StatusSeverity.Success => OmniTheme.Tokens.Success,
                StatusSeverity.Warning => OmniTheme.Tokens.Warning,
                StatusSeverity.Error   => OmniTheme.Tokens.Error,
                _                      => OmniTheme.Tokens.Text with { W = 0.72f }
            }
            : config.AutoPlaceEnabled
                ? OmniTheme.Tokens.Success
                : OmniTheme.Tokens.Text with { W = 0.58f };

        var leftEndX = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + OmniTheme.Scale(12f);
        var maxRightX = ImGui.GetWindowContentRegionMax().X;
        var msgWidth = OmniTextMeasurements.Measure(rightText).X;
        var rightX = MathF.Max(leftEndX, maxRightX - msgWidth);
        ImGui.SetCursorPos(new Vector2(rightX, textY));
        ImGui.TextColored(rightColor, rightText);
        if (msgWidth > maxRightX - leftEndX && ImGui.IsItemHovered())
            OmniControls.HelpTooltip(rightText);
    }

    private void DrawImportModal()
    {
        if (importPopupRequested)
        {
            importPopupRequested = false;
            ImGui.OpenPopup(IMPORT_POPUP_ID);
        }

        using var popupStyle = new OmniStyleScope();
        using var popupPadding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, OmniTheme.PopupPadding());
        var workArea = OmniWindowPlacement.GetWorkArea();
        var popupWidth = MathF.Min(MathF.Floor(workArea.Size.X - OmniTheme.Scale(40f)), OmniTheme.Scale(560f));
        ImGui.SetNextWindowSize(new Vector2(popupWidth, 0f), ImGuiCond.Always);
        OmniControls.SetNextAutoResizeWindowSizeConstraints(
            new Vector2(popupWidth, 0f),
            new Vector2(popupWidth, workArea.Size.Y));
        if (importPopupCenter != Vector2.Zero)
            ImGui.SetNextWindowPos(importPopupCenter, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));

        using var popup = ImRaii.Popup(IMPORT_POPUP_ID, ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysAutoResize);
        if (!popup)
            return;

        OmniControls.DrawEditorPopupBackground(OmniLoc.Get(this, "Feature.WaymarkManager.Import.Title"));

        ImGui.TextWrapped(OmniLoc.Get(this, "Feature.WaymarkManager.Import.Prompt"));
        using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Text with { W = 0.68f }))
            ImGui.TextWrapped(OmniLoc.Get(this, "Feature.WaymarkManager.Import.Formats"));
        OmniControls.VerticalGap(OmniTheme.Scale(4f));

        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();

        var inputHeight = OmniTheme.Scale(150f);
        OmniControls.InputTextMultiline(
            "##wmImportInput",
            ref importTextBuffer,
            MAX_IMPORT_TEXT_LENGTH,
            new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), inputHeight));

        OmniControls.VerticalGap(OmniTheme.Scale(4f));
        OmniControls.Checkbox(OmniLoc.Get(this, "Feature.WaymarkManager.Import.EnableTriggers"), ref importEnableTriggers);
        ImGui.SameLine();
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Import.EnableTriggers.Help"));

        OmniControls.VerticalGap(OmniTheme.Scale(6f));
        if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.WaymarkManager.Import.FromFile"), false))
        {
            var enableTriggers = importEnableTriggers;
            fileDialogManager.OpenFileDialog(
                OmniLoc.Get(this, "Feature.WaymarkManager.Import.FileDialogTitle"),
                ".xml,.json",
                (selected, path) =>
                {
                    if (!selected || string.IsNullOrWhiteSpace(path))
                        return;

                    var result = ImportFromFile(path, enableTriggers);
                    HandleImportResult(result);
                });
            ImGui.CloseCurrentPopup();
        }

        var confirmLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Import.Confirm");
        var cancelLabel = OmniLoc.Get("Common.Cancel");
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var buttonsW = OmniControls.CompactButtonSize(confirmLabel).X + spacing + OmniControls.CompactButtonSize(cancelLabel).X;
        var rightX = ImGui.GetWindowContentRegionMax().X - buttonsW;
        if (rightX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + spacing)
            ImGui.SameLine(rightX);
        else
            ImGui.SameLine();

        if (OmniControls.SmallButton(cancelLabel, false))
            ImGui.CloseCurrentPopup();

        ImGui.SameLine();
        if (OmniControls.SmallButton(confirmLabel, true))
        {
            var result = ImportFromText(importTextBuffer, importEnableTriggers);
            HandleImportResult(result);
            if (result.ImportedCount > 0)
            {
                importTextBuffer = string.Empty;
                ImGui.CloseCurrentPopup();
            }
        }
    }

    private void HandleImportResult(ImportResult result)
    {
        if (result.ErrorMessage.Length > 0)
        {
            SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.ImportFailed"), result.ErrorMessage), StatusSeverity.Error);
            return;
        }

        if (result.ImportedCount > 0 && libraryPresets.Count > 0)
        {
            selectedPresetID   = libraryPresets[0].ID;
            syncedEditPresetID = Guid.Empty;
            activeTab          = WindowTab.All;
        }

        SetStatusMessage(
            string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.Imported"), result.ImportedCount, result.SkippedCount),
            result.ImportedCount > 0 ? StatusSeverity.Success : StatusSeverity.Warning);
    }

    private void SaveCurrentPool(bool isSeen)
    {
        if (isSeen)
            SaveSeen();
        else
            SaveLibrary();
    }

    private void ReportPlaceResult(string presetName, WaymarkPlaceResult result)
    {
        switch (result.Status)
        {
            case WaymarkPlaceStatus.SuccessSynced:
                SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.PlacedSynced"), presetName), StatusSeverity.Success);
                break;
            case WaymarkPlaceStatus.SuccessLocalPreview:
                SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.PlacedLocal"), presetName), StatusSeverity.Warning);
                break;
            case WaymarkPlaceStatus.SkippedExistingMarkers:
                SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.SkippedExisting"), presetName), StatusSeverity.Normal);
                break;
            case WaymarkPlaceStatus.BlockedInCombat:
                SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.BlockedInCombat"), StatusSeverity.Warning);
                break;
            case WaymarkPlaceStatus.BlockedCooldown:
                SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.BlockedCooldown"), StatusSeverity.Warning);
                break;
            case WaymarkPlaceStatus.BlockedOutOfRange:
                SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.BlockedOutOfRange"), StatusSeverity.Error);
                break;
            case WaymarkPlaceStatus.BlockedInvalidCoordinates:
                SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.BlockedInvalid"), StatusSeverity.Error);
                break;
            case WaymarkPlaceStatus.BlockedEmptyPreset:
                SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.BlockedEmpty"), StatusSeverity.Warning);
                break;
            case WaymarkPlaceStatus.BlockedOccupied:
                SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.BlockedOccupied"), StatusSeverity.Warning);
                break;
            case WaymarkPlaceStatus.BlockedNotLoggedIn:
                SetStatusMessage(OmniLoc.Get(this, "Feature.WaymarkManager.Status.NotLoggedIn"), StatusSeverity.Warning);
                break;
            default:
                SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.NativeError"), result.NativeCode), StatusSeverity.Error);
                break;
        }
    }

    private List<WaymarkPresetEntry> FilterPresets(List<WaymarkPresetEntry> source)
    {
        var trimmed = searchText.Trim();
        var result = new List<WaymarkPresetEntry>(source.Count);
        for (var index = 0; index < source.Count; index++)
        {
            var preset = source[index];
            if (activeTab == WindowTab.All &&
                categoryFilterIndex > 0 &&
                categoryFilterIndex < CategoryFilters.Length &&
                CategoryFilters[categoryFilterIndex].Category is { } selectedCategory &&
                preset.Category != selectedCategory)
                continue;

            if (trimmed.Length > 0)
            {
                var zone = zoneCatalog.Resolve(preset.ContentFinderConditionID, preset.TerritoryTypeID);
                var matched = preset.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                              zone.DutyName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                              preset.ContentFinderConditionID.ToString(CultureInfo.InvariantCulture).Contains(trimmed, StringComparison.Ordinal) ||
                              preset.Tags.Any(tag => tag.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
                if (!matched)
                    continue;
            }

            result.Add(preset);
        }

        return result;
    }

    private List<ZonePresetGroup> GroupByZone(List<WaymarkPresetEntry> items, ZoneOption currentZone)
    {
        var map = new Dictionary<uint, ZonePresetGroup>();
        foreach (var item in items)
        {
            var key = GetZoneKey(item.ContentFinderConditionID, item.TerritoryTypeID);
            if (!map.TryGetValue(key, out var group))
            {
                var zone = zoneCatalog.Resolve(item.ContentFinderConditionID, item.TerritoryTypeID);
                var zoneName = zone.DutyName.Length > 0
                    ? zone.DutyName
                    : item.ContentFinderConditionID != 0
                        ? $"CFC {item.ContentFinderConditionID}"
                        : OmniLoc.Get(this, "Feature.WaymarkManager.NonPresetZone");
                var territoryID = zone.TerritoryTypeID != 0 ? zone.TerritoryTypeID : item.TerritoryTypeID;
                var conditionID = zone.ContentFinderConditionID != 0 ? zone.ContentFinderConditionID : item.ContentFinderConditionID;
                group = new ZonePresetGroup(
                    key,
                    zoneName,
                    zone.Category != WaymarkCategory.Other ? zone.Category : item.Category,
                    zone.ExVersion,
                    territoryID,
                    conditionID,
                    []);
                map.Add(key, group);
            }

            group.Items.Add(item);
        }

        var groups = map.Values.ToList();
        groups.Sort((left, right) =>
        {
            var leftCurrent = IsCurrentZoneKey(left.ZoneKey, currentZone);
            var rightCurrent = IsCurrentZoneKey(right.ZoneKey, currentZone);
            if (leftCurrent != rightCurrent)
                return leftCurrent ? -1 : 1;

            var cmp = right.ExVersion.CompareTo(left.ExVersion);
            if (cmp != 0)
                return cmp;
            cmp = right.TerritoryTypeID.CompareTo(left.TerritoryTypeID);
            if (cmp != 0)
                return cmp;
            return right.ConditionID.CompareTo(left.ConditionID);
        });
        return groups;
    }

    private static bool IsCurrentZoneKey(uint zoneKey, ZoneOption currentZone)
    {
        if (currentZone.ContentFinderConditionID != 0)
            return zoneKey == currentZone.ContentFinderConditionID;
        if (currentZone.TerritoryTypeID != 0)
            return zoneKey == (0x8000_0000u | currentZone.TerritoryTypeID);
        return false;
    }

    private static bool DrawSlotBadgeButton(int slotIndex, Vector2 size, bool active, bool selectedForSwap)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##slotBadge_{slotIndex}", size);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        OmniControls.DrawCardBackground(pos, size, active: selectedForSwap, hoverProgress: hovered ? 1f : 0f, framedBorder: true);

        if (selectedForSwap)
            drawList.AddRect(pos, pos + size, OmniTheme.Color(OmniTheme.Tokens.Warning), OmniTheme.Scale(4f), ImDrawFlags.RoundCornersAll, OmniTheme.Scale(1.8f));

        if (DalamudServices.TextureProvider.GetFromGameIcon(new GameIconLookup(WaymarkIconIDs[slotIndex])).GetWrapOrDefault() is { } wrap)
        {
            var inset = OmniTheme.Scale(2f);
            var tint = active || selectedForSwap || hovered ? 0xFFFFFFFFu : 0x66FFFFFFu;
            drawList.AddImage(wrap.Handle, pos + new Vector2(inset), pos + size - new Vector2(inset), Vector2.Zero, Vector2.One, tint);
        }
        else
        {
            var color = GetWaymarkColor(slotIndex);
            var label = SlotLabels[slotIndex];
            var textSize = OmniTextMeasurements.Measure(label);
            drawList.AddText(pos + (size - textSize) * 0.5f, OmniTheme.Color(active ? color : color with { W = 0.45f }), label);
        }

        return clicked;
    }

    private static void ComputeArenaBounds(WaymarkPoint[] points, out float centerX, out float centerZ, out float halfSpan)
    {
        centerX  = 100f;
        centerZ  = 100f;
        halfSpan = 22f;

        var minX = float.MaxValue;
        var maxX = float.MinValue;
        var minZ = float.MaxValue;
        var maxZ = float.MinValue;
        var found = false;

        for (var index = 0; index < WAYMARK_COUNT && index < points.Length; index++)
        {
            var pt = points[index];
            if (!pt.Active || !pt.IsFinite())
                continue;

            minX  = MathF.Min(minX, pt.X);
            maxX  = MathF.Max(maxX, pt.X);
            minZ  = MathF.Min(minZ, pt.Z);
            maxZ  = MathF.Max(maxZ, pt.Z);
            found = true;
        }

        if (!found)
            return;

        centerX = (minX + maxX) * 0.5f;
        centerZ = (minZ + maxZ) * 0.5f;
        if (MathF.Abs(centerX - 100f) < 6f && MathF.Abs(centerZ - 100f) < 6f)
        {
            centerX = 100f;
            centerZ = 100f;
        }
        else if (MathF.Abs(centerX) < 4f && MathF.Abs(centerZ) < 4f)
        {
            centerX = 0f;
            centerZ = 0f;
        }

        var spanX = MathF.Max(MathF.Abs(maxX - centerX), MathF.Abs(minX - centerX));
        var spanZ = MathF.Max(MathF.Abs(maxZ - centerZ), MathF.Abs(minZ - centerZ));
        halfSpan = MathF.Max(16f, MathF.Max(spanX, spanZ) * 1.28f);
    }

    private static Vector4 GetWaymarkColor(int slotIndex)
    {
        // 游戏原生标点色：A/1 红、B/2 黄、C/3 蓝、D/4 紫，浅色主题降低明度保证对比度。
        var dark = OmniTheme.UsesDarkPalette;
        return (slotIndex % 4) switch
        {
            0 => dark ? new(0.941f, 0.431f, 0.471f, 1f) : new(0.788f, 0.275f, 0.318f, 1f),
            1 => dark ? new(0.922f, 0.839f, 0.424f, 1f) : new(0.659f, 0.529f, 0.094f, 1f),
            2 => dark ? new(0.424f, 0.788f, 0.941f, 1f) : new(0.133f, 0.494f, 0.651f, 1f),
            _ => dark ? new(0.741f, 0.533f, 0.949f, 1f) : new(0.490f, 0.278f, 0.710f, 1f)
        };
    }

    private static int GetCategoryFilterIndex(WaymarkCategory category) => category switch
    {
        WaymarkCategory.Ultimate  => 1,
        WaymarkCategory.Raid      => 2,
        WaymarkCategory.Extreme   => 3,
        WaymarkCategory.Criterion => 4,
        _                         => 5
    };

    private string GetCategoryFilterLabel(int filterIndex) =>
        (uint)filterIndex < (uint)CategoryFilters.Length && CategoryFilters[filterIndex].Category is { } category
            ? GetCategoryLabel(category)
            : OmniLoc.Get(this, "Feature.WaymarkManager.Category.All");

    private string GetCategoryLabel(WaymarkCategory category) => OmniLoc.Get(this, category switch
    {
        WaymarkCategory.Ultimate  => "Feature.WaymarkManager.Category.Ultimate",
        WaymarkCategory.Raid      => "Feature.WaymarkManager.Category.Raid",
        WaymarkCategory.Extreme   => "Feature.WaymarkManager.Category.Extreme",
        WaymarkCategory.Criterion => "Feature.WaymarkManager.Category.Criterion",
        _                         => "Feature.WaymarkManager.Category.Other"
    });

    private string GetTriggerKindLabel(WaymarkTriggerKind kind) => OmniLoc.Get(this, kind switch
    {
        WaymarkTriggerKind.OnChatRegex => "Feature.WaymarkManager.TriggerKind.ChatRegex",
        _                              => "Feature.WaymarkManager.TriggerKind.DutyStart"
    });

    private enum WindowTab
    {
        All,
        Seen,
        NativeSlots,
        Settings
    }

    private enum StatusSeverity
    {
        Normal,
        Info,
        Success,
        Warning,
        Error
    }

    private sealed record ZonePresetGroup
    (
        uint                     ZoneKey,
        string                   ZoneName,
        WaymarkCategory          Category,
        byte                     ExVersion,
        uint                     TerritoryTypeID,
        ushort                   ConditionID,
        List<WaymarkPresetEntry> Items
    );
}
