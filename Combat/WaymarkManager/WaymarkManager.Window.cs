using System.Globalization;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class WaymarkManager : IEscapeClosableWindow
{
    private static readonly string[] SlotLabels = ["A", "B", "C", "D", "1", "2", "3", "4"];

    private readonly EscapeCloseController escapeController  = new(DalamudServices.KeyState);
    private readonly FileDialogManager     fileDialogManager = new();
    private readonly HashSet<uint>         collapsedZones    = [];
    private OmniWindowSize?                windowSize;
    private bool                           windowOpen;
    private bool                           windowCollapsed;
    private bool                           windowFocused;
    private bool                           windowFocusRequested;
    private bool                           windowCenterRequested;

    private WindowTab activeTab              = WindowTab.All;
    private string    searchText             = string.Empty;
    private int       categoryFilterIndex;
    private bool      onlyCurrentZone;
    private Guid      selectedPresetID;
    private string    editNameBuffer         = string.Empty;
    private string    editTagsBuffer         = string.Empty;
    private string    editChatPatternBuffer  = string.Empty;
    private Guid      syncedEditPresetID;
    private string    zoneComboSearch        = string.Empty;
    private int       hoveredSlotIndex       = -1;
    private int       swapSourceSlotIndex    = -1;
    private int       nativePageIndex;
    private int       pendingNativeWriteSlot = -1;
    private Guid      pendingDeletePresetID;
    private bool      importPopupRequested;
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

        var defaultSize = new Vector2(960f, 640f);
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

            DrawTopToolbar(currentZone);
            OmniControls.VerticalGap(OmniTheme.Scale(6f));

            var statusBarHeight = ImGui.GetFrameHeight() + OmniTheme.Scale(6f);
            var workspaceHeight = MathF.Max(OmniTheme.Scale(220f), ImGui.GetContentRegionAvail().Y - statusBarHeight - ImGui.GetStyle().ItemSpacing.Y);

            switch (activeTab)
            {
                case WindowTab.All:
                case WindowTab.CurrentZone:
                case WindowTab.Seen:
                    DrawSplitWorkspace(workspaceHeight, currentZone, supportsNative);
                    break;
                case WindowTab.NativeSlots:
                    DrawNativeSlotsView(workspaceHeight);
                    break;
                case WindowTab.AutoRules:
                    DrawAutoRulesView(workspaceHeight);
                    break;
            }

            DrawStatusBar(currentZone, supportsNative);
            DrawImportModal();
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawTopToolbar(ZoneOption currentZone)
    {
        var currentCount = CountPresetsForZone(currentZone);
        var rulesCount = CountEnabledRules();

        var allLabel = $"{OmniLoc.Get(this, "Feature.WaymarkManager.Tab.All")} ({libraryPresets.Count})";
        var currentLabel = $"{OmniLoc.Get(this, "Feature.WaymarkManager.Tab.Current")} ({currentCount})";
        var seenLabel = $"{OmniLoc.Get(this, "Feature.WaymarkManager.Tab.Seen")} ({seenPresets.Count})";
        var nativeLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Tab.Native");
        var rulesLabel = $"{OmniLoc.Get(this, "Feature.WaymarkManager.Tab.Rules")} ({rulesCount})";

        var collectLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.CollectCurrent");
        var importLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.Import");
        var exportLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.Export");
        var clearLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.ClearField");
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var helpWidth = OmniControls.HelpIconSize().X;

        var rightWidth =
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
        if (OmniControls.SmallButton(currentLabel, activeTab == WindowTab.CurrentZone))
            SwitchTab(WindowTab.CurrentZone);
        ImGui.SameLine();
        if (OmniControls.SmallButton(seenLabel, activeTab == WindowTab.Seen))
            SwitchTab(WindowTab.Seen);
        ImGui.SameLine();
        if (OmniControls.SmallButton(nativeLabel, activeTab == WindowTab.NativeSlots))
            SwitchTab(WindowTab.NativeSlots);
        ImGui.SameLine();
        if (OmniControls.SmallButton(rulesLabel, activeTab == WindowTab.AutoRules))
            SwitchTab(WindowTab.AutoRules);

        var leftEndX = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + spacing;
        var rightStartX = startX + availWidth - rightWidth;
        if (rightStartX > leftEndX)
            ImGui.SameLine(rightStartX);
        else
            ImGui.SameLine();

        var hasFieldMarkers = HasActiveFieldMarkers();
        using (ImRaii.Disabled(!hasFieldMarkers))
        {
            if (OmniControls.SmallButton(collectLabel, false, OmniControls.CompactButtonSize(collectLabel), OmniTheme.Tokens.Success))
            {
                if (TryCaptureCurrentToLibrary(null, out var captured) && captured is not null)
                {
                    selectedPresetID = captured.ID;
                    syncedEditPresetID = Guid.Empty;
                    activeTab = WindowTab.All;
                    SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.Collected"), captured.Name), StatusSeverity.Success);
                }
            }
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton(importLabel, false))
            importPopupRequested = true;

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
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var catWidth = OmniTheme.Scale(106f);
        var searchWidth = MathF.Max(OmniTheme.Scale(80f), availWidth - catWidth - spacing);

        OmniControls.InputTextWithHint(
            "##wmSearch",
            OmniLoc.Get(this, "Feature.WaymarkManager.SearchHint"),
            ref searchText,
            128,
            searchWidth);

        ImGui.SameLine();
        var catPreview = GetCategoryFilterLabel(categoryFilterIndex);
        using (var combo = OmniControls.Combo("##wmCategoryFilter", catPreview, catWidth))
        {
            if (combo)
            {
                for (var idx = 0; idx <= 6; idx++)
                {
                    if (OmniControls.RoundedSelectable(GetCategoryFilterLabel(idx), categoryFilterIndex == idx))
                        categoryFilterIndex = idx;
                }
            }
        }

        if (activeTab == WindowTab.All)
            OmniControls.Checkbox(OmniLoc.Get(this, "Feature.WaymarkManager.Filter.OnlyCurrent"), ref onlyCurrentZone);
        else
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.65f },
                activeTab == WindowTab.Seen
                    ? OmniLoc.Get(this, "Feature.WaymarkManager.SeenHint")
                    : currentZone.DutyName.Length > 0 ? currentZone.DutyName : OmniLoc.Get(this, "Feature.WaymarkManager.UnknownZone"));
        }

        var autoLabel = OmniLoc.Get(this, config.AutoPlaceEnabled
            ? "Feature.WaymarkManager.AutoStatus.On"
            : "Feature.WaymarkManager.AutoStatus.Off");
        var autoSize = OmniControls.CompactButtonSize(autoLabel);
        var rightX = ImGui.GetWindowContentRegionMax().X - autoSize.X;
        if (rightX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + spacing)
            ImGui.SameLine(rightX);
        else
            ImGui.SameLine();
        if (OmniControls.SmallButton(autoLabel, config.AutoPlaceEnabled, autoSize,
                config.AutoPlaceEnabled ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Text with { W = 0.65f }))
        {
            config.AutoPlaceEnabled = !config.AutoPlaceEnabled;
            saveConfig();
            SetStatusMessage(OmniLoc.Get(this, config.AutoPlaceEnabled
                ? "Feature.WaymarkManager.Status.AutoEnabled"
                : "Feature.WaymarkManager.Status.AutoDisabled"),
                config.AutoPlaceEnabled ? StatusSeverity.Success : StatusSeverity.Warning);
        }

        ImGui.Separator();

        using var scroll = ImRaii.Child("##wmPresetScroll", ImGui.GetContentRegionAvail(), false);
        if (!scroll)
            return;

        var sourceList = activeTab == WindowTab.Seen ? seenPresets : libraryPresets;
        var filtered = FilterPresets(sourceList, currentZone);
        if (filtered.Count == 0)
        {
            ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.55f },
                OmniLoc.Get(this, activeTab == WindowTab.Seen
                    ? "Feature.WaymarkManager.EmptySeen"
                    : "Feature.WaymarkManager.EmptyList"));
            return;
        }

        var groups = GroupByZone(filtered, currentZone);
        foreach (var group in groups)
        {
            var isCurrent = IsCurrentZoneKey(group.ZoneKey, currentZone);
            var collapsed = collapsedZones.Contains(group.ZoneKey);
            var headerLabel = $"{(collapsed ? "▸" : "▾")} [{GetCategoryLabel(group.Category)}] {group.ZoneName}";
            if (isCurrent)
                headerLabel += $" · {OmniLoc.Get(this, "Feature.WaymarkManager.CurrentBadge")}";

            using var groupID = ImRaii.PushId((int)group.ZoneKey);
            var headerColor = isCurrent ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Text;
            var headerSize = new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), ImGui.GetFrameHeight());
            if (OmniControls.SmallButton($"{headerLabel}##zoneHeader", isCurrent, headerSize, headerColor))
            {
                if (!collapsedZones.Add(group.ZoneKey))
                    collapsedZones.Remove(group.ZoneKey);
            }

            if (collapsed)
                continue;

            foreach (var preset in group.Items)
                DrawPresetRow(preset);
        }
    }

    private void DrawPresetRow(WaymarkPresetEntry preset)
    {
        using var rowID = ImRaii.PushId(preset.ID.GetHashCode());
        var selected = preset.ID == selectedPresetID;
        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var pipSize = OmniTheme.Scale(14f);
        var pipGap = OmniTheme.Scale(2f);
        var matrixWidth = pipSize * 4f + pipGap * 3f;
        var matrixHeight = pipSize * 2f + pipGap;
        var isSeen = activeTab == WindowTab.Seen;
        var promoteLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.Promote");
        var actionWidth = isSeen ? OmniControls.CompactButtonSize(promoteLabel).X : OmniTheme.Scale(26f);
        var actionHeight = OmniTheme.Scale(26f);
        var rowPadX = OmniTheme.Scale(7f);
        var rowPadY = OmniTheme.Scale(5f);
        var rowHeight = MathF.Ceiling(MathF.Max(matrixHeight, ImGui.GetTextLineHeight() * 1.9f) + rowPadY * 2f);

        var rowPos = ImGui.GetCursorScreenPos();
        var rowSize = new Vector2(availWidth, rowHeight);
        var actionPos = new Vector2(rowPos.X + availWidth - rowPadX - actionWidth, rowPos.Y + (rowHeight - actionHeight) * 0.5f);
        var matrixPos = new Vector2(actionPos.X - OmniTheme.Scale(6f) - matrixWidth, rowPos.Y + (rowHeight - matrixHeight) * 0.5f);
        var selectableWidth = MathF.Max(OmniTheme.Scale(60f), matrixPos.X - rowPos.X - OmniTheme.Scale(4f));

        var hovered = ImGui.IsMouseHoveringRect(rowPos, rowPos + rowSize, true);
        OmniControls.DrawCardBackground(rowPos, rowSize, active: selected, hoverProgress: hovered ? 1f : 0f, framedBorder: selected);

        ImGui.SetCursorScreenPos(rowPos);
        if (ImGui.InvisibleButton("##rowSelect", new Vector2(selectableWidth + matrixWidth + OmniTheme.Scale(4f), rowHeight)))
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
        var textMaxX = matrixPos.X - OmniTheme.Scale(6f);
        drawList.PushClipRect(rowPos + new Vector2(rowPadX, 2f), new Vector2(textMaxX, rowPos.Y + rowHeight - 2f), true);

        var titlePos = rowPos + new Vector2(rowPadX, rowPadY);
        drawList.AddText(titlePos, OmniTheme.Color(OmniTheme.Tokens.Text), preset.Name);

        var metaY = titlePos.Y + ImGui.GetTextLineHeight() + OmniTheme.Scale(1f);
        var metaX = titlePos.X;
        if (preset.Trigger.Enabled)
        {
            var badge = preset.Trigger.Kind == WaymarkTriggerKind.OnChatRegex
                ? OmniLoc.Get(this, "Feature.WaymarkManager.Badge.Chat")
                : OmniLoc.Get(this, "Feature.WaymarkManager.Badge.Start");
            drawList.AddText(new Vector2(metaX, metaY), OmniTheme.Color(OmniTheme.Tokens.Warning), badge);
            metaX += OmniTextMeasurements.Measure(badge).X + OmniTheme.Scale(6f);
        }

        if (preset.Tags.Count > 0)
        {
            var tagText = string.Join(" · ", preset.Tags.Take(2));
            drawList.AddText(new Vector2(metaX, metaY), OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.62f }), tagText);
        }

        drawList.PopClipRect();

        DrawWaymarkMicroMatrix(drawList, matrixPos, pipSize, pipGap, preset.Points);

        ImGui.SetCursorScreenPos(actionPos);
        if (isSeen)
        {
            if (OmniControls.SmallButton(promoteLabel, false, new Vector2(actionWidth, actionHeight), OmniTheme.Tokens.Success))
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
            if (OmniControls.IconButton("##quickApply", FontAwesomeIcon.Play, false, new Vector2(actionWidth, actionHeight),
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
                     ?? FilterPresets(sourceList, currentZone).FirstOrDefault();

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

        var checkColW = OmniTheme.Scale(32f);
        var slotColW = OmniTheme.Scale(34f);
        var pickColW = OmniTheme.Scale(30f);
        var headerH = MathF.Ceiling(ImGui.GetTextLineHeight() + OmniTheme.Scale(6f));
        var rowH = MathF.Max(ImGui.GetFrameHeight(), OmniTheme.Scale(24f));

        using var cellPad = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(OmniTheme.Scale(3f), OmniTheme.Scale(2f)));
        using var table = ImRaii.Table(
            "##wmCoordTable",
            6,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings,
            ImGui.GetContentRegionAvail());
        if (!table)
            return;

        ImGui.TableSetupColumn("##enable", ImGuiTableColumnFlags.WidthFixed, checkColW);
        ImGui.TableSetupColumn("##slot", ImGuiTableColumnFlags.WidthFixed, slotColW);
        ImGui.TableSetupColumn("X", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Y", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Z", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("##pick", ImGuiTableColumnFlags.WidthFixed, pickColW);

        OmniControls.BeginTableHeaderRow(headerH);
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.Active"), headerH);
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.Slot"), headerH);
        OmniControls.TableHeader("X", headerH);
        OmniControls.TableHeader("Y", headerH);
        OmniControls.TableHeader("Z", headerH);
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.Pick"), headerH);

        var newHoveredSlot = -1;
        var anyModified = false;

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
            var badgeSize = new Vector2(OmniTheme.Scale(24f), OmniTheme.Scale(22f));
            OmniControls.CenterTableItem(badgeSize, rowH);
            if (DrawSlotBadgeButton(index, badgeSize, swapSourceSlotIndex == index))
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
                var x = point.X;
                if (OmniControls.InputFloat("##x", ref x, MathF.Max(1f, ImGui.GetContentRegionAvail().X), 0f, 0f, "%.2f") && float.IsFinite(x))
                    point.X = x;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    anyModified = true;
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    newHoveredSlot = index;

                ImGui.TableNextColumn();
                var y = point.Y;
                if (OmniControls.InputFloat("##y", ref y, MathF.Max(1f, ImGui.GetContentRegionAvail().X), 0f, 0f, "%.2f") && float.IsFinite(y))
                    point.Y = y;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    anyModified = true;
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    newHoveredSlot = index;

                ImGui.TableNextColumn();
                var z = point.Z;
                if (OmniControls.InputFloat("##z", ref z, MathF.Max(1f, ImGui.GetContentRegionAvail().X), 0f, 0f, "%.2f") && float.IsFinite(z))
                    point.Z = z;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    anyModified = true;
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    newHoveredSlot = index;
            }

            ImGui.TableNextColumn();
            var pickSize = new Vector2(OmniTheme.Scale(22f), OmniTheme.Scale(22f));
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

    private void DrawArenaPreviewCard(WaymarkPresetEntry preset)
    {
        var activeCount = preset.ActiveCount;
        ComputeArenaBounds(preset.Points, out var centerX, out var centerZ, out var halfSpan);

        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.78f }, OmniLoc.Get(this, "Feature.WaymarkManager.Card.Arena"));
        var centerLabel = $"({centerX:0}, {centerZ:0})";
        var rightX = ImGui.GetWindowContentRegionMax().X - OmniTextMeasurements.Measure(centerLabel).X;
        if (rightX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + OmniTheme.Scale(6f))
            ImGui.SameLine(rightX);
        else
            ImGui.SameLine();
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.50f }, centerLabel);

        var footerHeight = ImGui.GetTextLineHeight() + OmniTheme.Scale(4f);
        var avail = ImGui.GetContentRegionAvail();
        var canvasHeight = MathF.Max(OmniTheme.Scale(120f), avail.Y - footerHeight - ImGui.GetStyle().ItemSpacing.Y);
        var canvasPos = ImGui.GetCursorScreenPos();
        var canvasSize = new Vector2(MathF.Max(OmniTheme.Scale(120f), avail.X), canvasHeight);

        ImGui.InvisibleButton("##wmArenaCanvas", canvasSize);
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
        var markerRadius = OmniTheme.Scale(11f);
        var hitRadiusSq = (markerRadius + OmniTheme.Scale(4f)) * (markerRadius + OmniTheme.Scale(4f));

        Span<Vector2> screenPositions = stackalloc Vector2[WAYMARK_COUNT];
        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var pt = preset.Points[index];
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
            hoveredSlotIndex = arenaHoverSlot;

        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var pt = preset.Points[index];
            if (!pt.Active)
                continue;

            var pos = screenPositions[index];
            var isHovered = hoveredSlotIndex == index;
            var r = isHovered ? markerRadius + OmniTheme.Scale(2f) : markerRadius;
            var color = GetWaymarkColor(index);
            var fillU32 = OmniTheme.Color(OmniTheme.Tokens.Background with { W = 0.90f });
            var strokeU32 = OmniTheme.Color(color);
            var thickness = isHovered ? OmniTheme.Scale(2.2f) : OmniTheme.Scale(1.6f);

            if (isHovered)
                drawList.AddCircle(pos, r + OmniTheme.Scale(4f), OmniTheme.Color(color with { W = 0.45f }), 24, OmniTheme.Scale(1.4f));

            if (index < 4)
            {
                drawList.AddCircleFilled(pos, r, fillU32, 24);
                drawList.AddCircle(pos, r, strokeU32, 24, thickness);
            }
            else
            {
                var halfBox = new Vector2(r * 0.92f);
                drawList.AddRectFilled(pos - halfBox, pos + halfBox, fillU32, OmniTheme.Scale(4f));
                drawList.AddRect(pos - halfBox, pos + halfBox, strokeU32, OmniTheme.Scale(4f), ImDrawFlags.RoundCornersAll, thickness);
            }

            var label = SlotLabels[index];
            var textSize = OmniTextMeasurements.Measure(label);
            drawList.AddText(pos - textSize * 0.5f, strokeU32, label);
        }

        var footerLeft = hoveredSlotIndex >= 0 && preset.Points[hoveredSlotIndex].Active
            ? $"{SlotLabels[hoveredSlotIndex]}: ({preset.Points[hoveredSlotIndex].X:0.00}, {preset.Points[hoveredSlotIndex].Y:0.00}, {preset.Points[hoveredSlotIndex].Z:0.00})"
            : OmniLoc.Get(this, "Feature.WaymarkManager.ArenaHoverHint");
        var footerRight = string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.ActiveCount"), activeCount, WAYMARK_COUNT);

        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.60f }, footerLeft);
        var countX = ImGui.GetWindowContentRegionMax().X - OmniTextMeasurements.Measure(footerRight).X;
        if (countX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + OmniTheme.Scale(6f))
            ImGui.SameLine(countX);
        else
            ImGui.SameLine();
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.60f }, footerRight);
    }

    private void DrawAutoRuleCard(WaymarkPresetEntry preset, bool isSeen)
    {
        var trigger = preset.Trigger;
        var changed = false;

        var enabled = trigger.Enabled;
        if (OmniControls.Checkbox(OmniLoc.Get(this, "Feature.WaymarkManager.Rule.Enable"), ref enabled))
        {
            trigger.Enabled = enabled;
            changed         = true;
        }

        ImGui.SameLine();
        var kindWidth = OmniTheme.Scale(136f);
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
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.WaymarkManager.Rule.Delay"));
        ImGui.SameLine();
        var delay = trigger.DelayMilliseconds;
        var delayWidth = OmniTheme.Scale(76f);
        if (OmniControls.InputInt("##wmTriggerDelay", ref delay, delayWidth, centerText: true))
            trigger.DelayMilliseconds = Math.Clamp(delay, 0, MAX_TRIGGER_DELAY_MS);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            trigger.DelayMilliseconds = Math.Clamp(trigger.DelayMilliseconds, 0, MAX_TRIGGER_DELAY_MS);
            changed                   = true;
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.72f }, OmniNumberFormatter.FormatMilliseconds(trigger.DelayMilliseconds));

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

    private void DrawNativeSlotsView(float height)
    {
        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var pos = ImGui.GetCursorScreenPos();
        OmniControls.DrawPanelBackground(pos, new Vector2(availWidth, height), OmniTheme.Tokens.Background);

        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, OmniTheme.Scale(new Vector2(10f, 10f)));
        using var pane = ImRaii.Child("##wmNativePane", new Vector2(availWidth, height), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar);
        if (!pane)
            return;

        ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.WaymarkManager.Native.Title"));
        ImGui.SameLine();
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Native.Help"));
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        var selectedForWrite = libraryPresets.FirstOrDefault(p => p.ID == selectedPresetID) ?? libraryPresets.FirstOrDefault();
        var startSlot = nativePageIndex * NATIVE_SLOTS_PER_PAGE;
        var pagerHeight = OmniTheme.Scale(34f);
        var listHeight = MathF.Max(OmniTheme.Scale(180f), ImGui.GetContentRegionAvail().Y - pagerHeight - OmniTheme.Scale(6f));

        using (var listChild = ImRaii.Child("##wmNativeSlotList", new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), listHeight), false))
        {
            if (listChild)
            {
                var rowAvailW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
                var rowH = OmniTheme.Scale(48f);
                var pipSize = OmniTheme.Scale(15f);
                var pipGap = OmniTheme.Scale(2f);
                var matrixW = pipSize * 4f + pipGap * 3f;
                var matrixH = pipSize * 2f + pipGap;
                var importBtnLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Native.ImportToLibrary");
                var writeBtnLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Native.WriteSelected");
                var confirmWriteLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Native.ConfirmWrite");
                var spacing = ImGui.GetStyle().ItemSpacing.X;

                for (var offset = 0; offset < NATIVE_SLOTS_PER_PAGE; offset++)
                {
                    var slotIndex = startSlot + offset;
                    var snapshot = ReadNativeSlot(slotIndex);
                    using var idScope = ImRaii.PushId(slotIndex);

                    var rowPos = ImGui.GetCursorScreenPos();
                    var rowSize = new Vector2(rowAvailW, rowH);
                    OmniControls.DrawCardBackground(rowPos, rowSize, active: false, hoverProgress: 0f, framedBorder: true);

                    var drawList = ImGui.GetWindowDrawList();
                    var numText = (slotIndex + 1).ToString(CultureInfo.InvariantCulture);
                    var numSize = OmniTextMeasurements.Measure(numText);
                    drawList.AddText(rowPos + new Vector2(OmniTheme.Scale(16f) - numSize.X * 0.5f, (rowH - numSize.Y) * 0.5f),
                        OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.72f }), numText);

                    var textX = rowPos.X + OmniTheme.Scale(38f);
                    if (snapshot.IsEmpty)
                    {
                        drawList.AddText(new Vector2(textX, rowPos.Y + (rowH - ImGui.GetTextLineHeight()) * 0.5f),
                            OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.45f }),
                            OmniLoc.Get(this, "Feature.WaymarkManager.Native.EmptySlot"));
                    }
                    else
                    {
                        var topY = rowPos.Y + (rowH - ImGui.GetTextLineHeight() * 2f - OmniTheme.Scale(2f)) * 0.5f;
                        drawList.AddText(new Vector2(textX, topY), OmniTheme.Color(OmniTheme.Tokens.Text), snapshot.ZoneName);
                        drawList.AddText(new Vector2(textX, topY + ImGui.GetTextLineHeight() + OmniTheme.Scale(2f)),
                            OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.55f }),
                            $"CFC {snapshot.ContentFinderConditionID}");
                    }

                    var isConfirming = pendingNativeWriteSlot == slotIndex;
                    var effectiveWriteLabel = isConfirming ? confirmWriteLabel : writeBtnLabel;
                    var writeBtnSize = OmniControls.CompactButtonSize(effectiveWriteLabel);
                    var importBtnSize = OmniControls.CompactButtonSize(importBtnLabel);
                    var btnY = rowPos.Y + (rowH - writeBtnSize.Y) * 0.5f;
                    var writeX = rowPos.X + rowAvailW - OmniTheme.Scale(10f) - writeBtnSize.X;
                    var importX = writeX - spacing - importBtnSize.X;
                    var matrixX = importX - OmniTheme.Scale(12f) - matrixW;

                    DrawWaymarkMicroMatrix(drawList, new Vector2(matrixX, rowPos.Y + (rowH - matrixH) * 0.5f), pipSize, pipGap, snapshot.Points);

                    ImGui.SetCursorScreenPos(new Vector2(importX, btnY));
                    using (ImRaii.Disabled(snapshot.IsEmpty))
                    {
                        if (OmniControls.SmallButton(importBtnLabel, false, importBtnSize, OmniTheme.Tokens.Success))
                        {
                            var imported = AddPreset(new WaymarkPresetEntry
                            {
                                Name                     = $"{snapshot.ZoneName} (#{slotIndex + 1})",
                                ContentFinderConditionID = snapshot.ContentFinderConditionID,
                                TerritoryTypeID          = snapshot.TerritoryTypeID,
                                Category                 = zoneCatalog.Resolve(snapshot.ContentFinderConditionID, snapshot.TerritoryTypeID).Category,
                                Points                   = ClonePoints(snapshot.Points),
                                Source                   = WaymarkSourceKind.NativeSlot,
                                UpdatedAtUTC             = DateTimeOffset.UtcNow
                            });
                            selectedPresetID   = imported.ID;
                            syncedEditPresetID = Guid.Empty;
                            SetStatusMessage(string.Format(OmniLoc.Get(this, "Feature.WaymarkManager.Status.ImportedNative"), slotIndex + 1, imported.Name), StatusSeverity.Success);
                        }
                    }

                    ImGui.SetCursorScreenPos(new Vector2(writeX, btnY));
                    var canWrite = selectedForWrite is { ContentFinderConditionID: > 0 };
                    using (ImRaii.Disabled(!canWrite))
                    {
                        if (OmniControls.SmallButton(effectiveWriteLabel, isConfirming, writeBtnSize,
                                isConfirming ? OmniTheme.Tokens.Warning : OmniTheme.Tokens.Text))
                        {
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

        // 底部 6 页方正翻页条
        var square = new Vector2(OmniTheme.Scale(28f), OmniTheme.Scale(28f));
        using (ImRaii.Disabled(nativePageIndex <= 0))
        {
            if (OmniControls.IconButton("##nativePrev", FontAwesomeIcon.ChevronLeft, false, square, string.Empty))
            {
                nativePageIndex--;
                pendingNativeWriteSlot = -1;
            }
        }

        for (var page = 0; page < NATIVE_PAGE_COUNT; page++)
        {
            ImGui.SameLine();
            if (OmniControls.SmallButton((page + 1).ToString(CultureInfo.InvariantCulture), nativePageIndex == page, square))
            {
                nativePageIndex        = page;
                pendingNativeWriteSlot = -1;
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(nativePageIndex >= NATIVE_PAGE_COUNT - 1))
        {
            if (OmniControls.IconButton("##nativeNext", FontAwesomeIcon.ChevronRight, false, square, string.Empty))
            {
                nativePageIndex++;
                pendingNativeWriteSlot = -1;
            }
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

    private void DrawAutoRulesView(float height)
    {
        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var pos = ImGui.GetCursorScreenPos();
        OmniControls.DrawPanelBackground(pos, new Vector2(availWidth, height), OmniTheme.Tokens.Background);

        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, OmniTheme.Scale(new Vector2(10f, 10f)));
        using var pane = ImRaii.Child("##wmRulesPane", new Vector2(availWidth, height), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!pane)
            return;

        ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.WaymarkManager.Rules.Title"));
        OmniControls.VerticalGap(OmniTheme.Scale(6f));

        var rulePresets = libraryPresets.Where(static p => p.Trigger.Enabled || p.Trigger.ChatPattern.Length > 0).ToList();
        if (rulePresets.Count == 0)
        {
            ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.55f }, OmniLoc.Get(this, "Feature.WaymarkManager.Rules.Empty"));
            return;
        }

        var rowH = MathF.Max(ImGui.GetFrameHeight(), OmniTheme.Scale(28f));
        using var table = ImRaii.Table(
            "##wmRulesTable",
            7,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings,
            ImGui.GetContentRegionAvail());
        if (!table)
            return;

        ImGui.TableSetupColumn("##ruleEnable", ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(46f));
        ImGui.TableSetupColumn("##ruleZone", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("##ruleName", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("##ruleKind", ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(116f));
        ImGui.TableSetupColumn("##rulePattern", ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn("##ruleDelay", ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(78f));
        ImGui.TableSetupColumn("##ruleEdit", ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(64f));
        ImGui.TableSetupScrollFreeze(0, 1);

        OmniControls.BeginTableHeaderRow();
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.Active"));
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.Zone"));
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.Preset"));
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.TriggerKind"));
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.Condition"));
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.Delay"));
        OmniControls.TableHeader(OmniLoc.Get(this, "Feature.WaymarkManager.Column.Operation"));

        var editLabel = OmniLoc.Get(this, "Feature.WaymarkManager.Action.Edit");
        var checkSize = OmniControls.MeasureCheckbox(string.Empty);
        var editBtnSize = OmniControls.CompactButtonSize(editLabel);
        var anyChanged = false;

        foreach (var preset in rulePresets)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowH);
            using var rowID = ImRaii.PushId(preset.ID.GetHashCode());

            ImGui.TableNextColumn();
            OmniControls.CenterTableItem(checkSize, rowH);
            var enabled = preset.Trigger.Enabled;
            if (OmniControls.Checkbox("##enabled", ref enabled))
            {
                preset.Trigger.Enabled = enabled;
                anyChanged             = true;
            }

            var zone = zoneCatalog.Resolve(preset.ContentFinderConditionID, preset.TerritoryTypeID);
            ImGui.TableNextColumn();
            OmniControls.TableTextCentered(zone.DutyName.Length > 0 ? zone.DutyName : OmniLoc.Get(this, "Feature.WaymarkManager.NonPresetZone"), rowH, null, false);

            ImGui.TableNextColumn();
            OmniControls.TableTextCentered(preset.Name, rowH, null, false);

            ImGui.TableNextColumn();
            OmniControls.TableTextCentered(GetTriggerKindLabel(preset.Trigger.Kind), rowH);

            ImGui.TableNextColumn();
            var conditionText = preset.Trigger.Kind == WaymarkTriggerKind.OnChatRegex
                ? preset.Trigger.ChatPattern
                : OmniLoc.Get(this, "Feature.WaymarkManager.Rule.DutyStartCondition");
            OmniControls.TableTextCentered(conditionText, rowH, OmniTheme.Tokens.Text with { W = 0.72f }, centerHorizontally: false);

            ImGui.TableNextColumn();
            OmniControls.TableTextCentered(OmniNumberFormatter.FormatMilliseconds(preset.Trigger.DelayMilliseconds), rowH);

            ImGui.TableNextColumn();
            OmniControls.CenterTableItem(editBtnSize, rowH);
            if (OmniControls.SmallButton(editLabel, false, editBtnSize))
            {
                selectedPresetID   = preset.ID;
                syncedEditPresetID = Guid.Empty;
                activeTab          = WindowTab.All;
            }
        }

        if (anyChanged)
            SaveLibrary();
    }

    private void DrawStatusBar(ZoneOption currentZone, bool supportsNative)
    {
        var barHeight = ImGui.GetFrameHeight() + OmniTheme.Scale(6f);
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), barHeight);
        OmniControls.DrawPanelBackground(pos, size, OmniTheme.Tokens.Background);

        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(OmniTheme.Scale(8f), OmniTheme.Scale(3f)));
        using var bar = ImRaii.Child("##wmStatusBar", size, false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!bar)
            return;

        var modeText = OmniLoc.Get(this, supportsNative
            ? "Feature.WaymarkManager.ZoneMode.Synced"
            : "Feature.WaymarkManager.ZoneMode.LocalOnly");
        ImGui.TextColored(supportsNative ? OmniTheme.Tokens.Success : OmniTheme.Tokens.Warning, $"[{modeText}]");

        ImGui.SameLine();
        var zoneLabel = currentZone.DutyName.Length > 0
            ? currentZone.ContentFinderConditionID != 0
                ? $"{currentZone.DutyName} (CFC {currentZone.ContentFinderConditionID})"
                : currentZone.DutyName
            : OmniLoc.Get(this, "Feature.WaymarkManager.UnknownZone");
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.72f }, zoneLabel);

        if (statusMessage.Length > 0)
        {
            var msgColor = statusSeverity switch
            {
                StatusSeverity.Success => OmniTheme.Tokens.Success,
                StatusSeverity.Warning => OmniTheme.Tokens.Warning,
                StatusSeverity.Error   => OmniTheme.Tokens.Error,
                _                      => OmniTheme.Tokens.Text with { W = 0.72f }
            };
            var msgWidth = OmniTextMeasurements.Measure(statusMessage).X;
            var rightX = ImGui.GetWindowContentRegionMax().X - msgWidth;
            if (rightX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + OmniTheme.Scale(12f))
                ImGui.SameLine(rightX);
            else
                ImGui.SameLine();
            ImGui.TextColored(msgColor, statusMessage);
        }
    }

    private void DrawImportModal()
    {
        if (importPopupRequested)
        {
            importPopupRequested = false;
            ImGui.OpenPopup(IMPORT_POPUP_ID);
        }

        var modalSize = OmniTheme.Scale(new Vector2(540f, 310f));
        ImGui.SetNextWindowSize(modalSize, ImGuiCond.Appearing);
        using var modal = ImRaii.PopupModal(IMPORT_POPUP_ID, ImGuiWindowFlags.NoSavedSettings);
        if (!modal)
            return;

        ImGui.TextWrapped(OmniLoc.Get(this, "Feature.WaymarkManager.Import.Prompt"));
        OmniControls.VerticalGap(OmniTheme.Scale(4f));

        var inputHeight = MathF.Max(OmniTheme.Scale(130f), ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeight() * 2f - OmniTheme.Scale(22f));
        OmniControls.InputTextMultiline(
            "##wmImportInput",
            ref importTextBuffer,
            MAX_IMPORT_TEXT_LENGTH,
            new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), inputHeight));

        OmniControls.Checkbox(OmniLoc.Get(this, "Feature.WaymarkManager.Import.EnableTriggers"), ref importEnableTriggers);
        ImGui.SameLine();
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.WaymarkManager.Import.EnableTriggers.Help"));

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

    private List<WaymarkPresetEntry> FilterPresets(List<WaymarkPresetEntry> source, ZoneOption currentZone)
    {
        var trimmed = searchText.Trim();
        var result = new List<WaymarkPresetEntry>(source.Count);
        for (var index = 0; index < source.Count; index++)
        {
            var preset = source[index];
            if ((activeTab == WindowTab.CurrentZone || (activeTab == WindowTab.All && onlyCurrentZone)) &&
                !MatchesZone(preset, currentZone.ContentFinderConditionID, currentZone.TerritoryTypeID))
                continue;

            if (categoryFilterIndex > 0 && (int)preset.Category != categoryFilterIndex - 1)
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
            var key = item.ContentFinderConditionID != 0
                ? item.ContentFinderConditionID
                : 0x8000_0000u | item.TerritoryTypeID;
            if (!map.TryGetValue(key, out var group))
            {
                var zone = zoneCatalog.Resolve(item.ContentFinderConditionID, item.TerritoryTypeID);
                var zoneName = zone.DutyName.Length > 0
                    ? zone.DutyName
                    : item.ContentFinderConditionID != 0
                        ? $"CFC {item.ContentFinderConditionID}"
                        : OmniLoc.Get(this, "Feature.WaymarkManager.NonPresetZone");
                group = new ZonePresetGroup(key, zoneName, zone.Category != WaymarkCategory.Other ? zone.Category : item.Category, []);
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
            return right.ZoneKey.CompareTo(left.ZoneKey);
        });
        return groups;
    }

    private int CountPresetsForZone(ZoneOption zone)
    {
        var count = 0;
        for (var index = 0; index < libraryPresets.Count; index++)
        {
            if (MatchesZone(libraryPresets[index], zone.ContentFinderConditionID, zone.TerritoryTypeID))
                count++;
        }

        return count;
    }

    private int CountEnabledRules()
    {
        var count = 0;
        for (var index = 0; index < libraryPresets.Count; index++)
        {
            if (libraryPresets[index].Trigger.Enabled)
                count++;
        }

        return count;
    }

    private static bool IsCurrentZoneKey(uint zoneKey, ZoneOption currentZone)
    {
        if (currentZone.ContentFinderConditionID != 0)
            return zoneKey == currentZone.ContentFinderConditionID;
        if (currentZone.TerritoryTypeID != 0)
            return zoneKey == (0x8000_0000u | currentZone.TerritoryTypeID);
        return false;
    }

    private static void DrawWaymarkMicroMatrix
    (
        ImDrawListPtr  drawList,
        Vector2        origin,
        float          pipSize,
        float          pipGap,
        WaymarkPoint[] points
    )
    {
        var radius = OmniTheme.Scale(3f);
        for (var index = 0; index < WAYMARK_COUNT; index++)
        {
            var col = index % 4;
            var row = index / 4;
            var min = origin + new Vector2(col * (pipSize + pipGap), row * (pipSize + pipGap));
            var max = min + new Vector2(pipSize);
            var active = index < points.Length && points[index] is { Active: true };

            if (active)
            {
                var color = GetWaymarkColor(index);
                drawList.AddRectFilled(min, max, OmniTheme.Color(color with { W = 0.20f }), radius);
                drawList.AddRect(min, max, OmniTheme.Color(color with { W = 0.65f }), radius, ImDrawFlags.RoundCornersAll, 1f);
                var label = SlotLabels[index];
                var textSize = OmniTextMeasurements.Measure(label);
                drawList.AddText(min + (new Vector2(pipSize) - textSize) * 0.5f, OmniTheme.Color(color), label);
            }
            else
            {
                drawList.AddRect(min, max, OmniTheme.Color(OmniTheme.Tokens.Border with { W = 0.22f }), radius, ImDrawFlags.RoundCornersAll, 1f);
                var label = SlotLabels[index];
                var textSize = OmniTextMeasurements.Measure(label);
                drawList.AddText(min + (new Vector2(pipSize) - textSize) * 0.5f, OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.20f }), label);
            }
        }
    }

    private static bool DrawSlotBadgeButton(int slotIndex, Vector2 size, bool selectedForSwap)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##slotBadge_{slotIndex}", size);
        var drawList = ImGui.GetWindowDrawList();
        var color = GetWaymarkColor(slotIndex);
        var radius = OmniTheme.Scale(4f);
        drawList.AddRectFilled(pos, pos + size, OmniTheme.Color(color with { W = selectedForSwap ? 0.34f : 0.18f }), radius);
        drawList.AddRect(
            pos,
            pos + size,
            OmniTheme.Color(selectedForSwap ? OmniTheme.Tokens.Text : color with { W = 0.68f }),
            radius,
            ImDrawFlags.RoundCornersAll,
            selectedForSwap ? OmniTheme.Scale(1.8f) : 1f);

        var label = SlotLabels[slotIndex];
        var textSize = OmniTextMeasurements.Measure(label);
        drawList.AddText(pos + (size - textSize) * 0.5f, OmniTheme.Color(color), label);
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

    private string GetCategoryFilterLabel(int filterIndex) => filterIndex switch
    {
        1 => GetCategoryLabel(WaymarkCategory.Ultimate),
        2 => GetCategoryLabel(WaymarkCategory.Savage),
        3 => GetCategoryLabel(WaymarkCategory.Extreme),
        4 => GetCategoryLabel(WaymarkCategory.Criterion),
        5 => GetCategoryLabel(WaymarkCategory.Raid),
        6 => GetCategoryLabel(WaymarkCategory.Other),
        _ => OmniLoc.Get(this, "Feature.WaymarkManager.Category.All")
    };

    private string GetCategoryLabel(WaymarkCategory category) => OmniLoc.Get(this, category switch
    {
        WaymarkCategory.Ultimate  => "Feature.WaymarkManager.Category.Ultimate",
        WaymarkCategory.Savage    => "Feature.WaymarkManager.Category.Savage",
        WaymarkCategory.Extreme   => "Feature.WaymarkManager.Category.Extreme",
        WaymarkCategory.Criterion => "Feature.WaymarkManager.Category.Criterion",
        WaymarkCategory.Raid      => "Feature.WaymarkManager.Category.Raid",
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
        CurrentZone,
        Seen,
        NativeSlots,
        AutoRules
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
        List<WaymarkPresetEntry> Items
    );
}
