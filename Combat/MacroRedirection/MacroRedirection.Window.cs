using System.Globalization;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaClassJob = Lumina.Excel.Sheets.ClassJob;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class MacroRedirection : IEscapeClosableWindow
{
    private readonly Dictionary<ulong, VirtualKey> selectedModifiers = [];
    private readonly HashSet<ulong>                collapsedConfiguredCards = [];
    private readonly List<ActionViewItem>          configuredItems = [];
    private readonly List<ActionViewItem>          unconfiguredItems = [];
    private readonly EscapeCloseController         escapeController = new(DalamudServices.KeyState);
    private OmniWindowSize?                        windowSize;
    private bool                                   windowOpen;
    private bool                                   windowCollapsed;
    private bool                                   windowFocused;
    private bool                                   windowFocusRequested;
    private bool                                   windowCenterRequested;
    private int                                    activeTab;
    private int                                    configuredColumnCount = 2;
    private int                                    unconfiguredColumnCount = 3;
    private bool                                   selectedRoleActions;
    private uint                                   selectedJobID;
    private bool                                   showPVPActions;
    private string                                 searchText = string.Empty;
    private string                                 presetMessage = string.Empty;
    private string                                 clipboardMessage = string.Empty;
    private ulong                                  draggedSelectionKey;
    private int                                    draggedTargetIndex = -1;

    public bool IsOpen => windowOpen;

    public bool IsFocused => windowOpen && windowFocused;

    public void Close()
    {
        windowOpen           = false;
        windowCollapsed      = false;
        windowFocused        = false;
        windowFocusRequested = false;
    }

    private void OpenConfigWindow()
    {
        EnsureCatalogLoaded();
        if (!windowOpen)
        {
            windowCenterRequested = true;
        }

        windowOpen           = true;
        windowCollapsed      = false;
        windowFocusRequested = true;
    }

    private void DrawOverlay()
    {
        DrawCrosshair();
        if (!windowOpen)
        {
            windowFocused = false;
            OmniWindowChrome.UpdateEscapeClose(escapeController, this);
            return;
        }

        DrawConfigWindow();
        OmniWindowChrome.UpdateEscapeClose(escapeController, this);
    }

    private void DrawCrosshair()
    {
        if (!config.DrawCrosshair || Activation.IsStopping)
        {
            return;
        }

        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
        {
            return;
        }

        var drawList = ImGui.GetBackgroundDrawList();
        var center = new Vector2(config.CrosshairX, config.CrosshairY);
        var halfSize = config.CrosshairSize;
        var targetSystem = TargetSystem.Instance();
        var targetAddress = targetSystem == null ? nint.Zero : (nint)targetSystem->GetMouseOverObject(config.CrosshairX, config.CrosshairY);
        var acquired = targetAddress != nint.Zero &&
                       DalamudServices.ObjectTable.CreateObjectReference(targetAddress)?.IsValid() == true;

        var colorVector = player.IsCasting
            ? config.CrosshairCastColor
            : acquired
                ? config.CrosshairValidColor
                : config.CrosshairInvalidColor;
        var color = ImGui.ColorConvertFloat4ToU32(colorVector);
        drawList.AddLine(center with { Y = center.Y - halfSize }, center with { Y = center.Y + halfSize }, color, config.CrosshairThickness);
        drawList.AddLine(center with { X = center.X - halfSize }, center with { X = center.X + halfSize }, color, config.CrosshairThickness);
    }

    private void DrawConfigWindow()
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

        var defaultSize = new Vector2(860f, 600f);
        var minSize = new Vector2(620f, 420f);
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
        {
            ImGui.SetNextWindowFocus();
        }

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
                {
                    windowFocusRequested = false;
                }
            }

            windowFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows | ImGuiFocusedFlags.NoPopupHierarchy);
            if (!windowCollapsed)
            {
                windowSize.SaveAfterResize();
            }

            var (framePos, frameSize) = OmniWindowChrome.GetFrameBounds(ImGui.GetWindowPos(), ImGui.GetWindowSize(), windowCollapsed);
            var chrome = OmniWindowChrome.Draw(
                framePos,
                frameSize,
                windowCollapsed,
                Title,
                "##collapseMacroRedirection",
                "##closeMacroRedirection");

            if (chrome.CloseClicked)
            {
                Close();
                return;
            }

            if (chrome.ApplyCollapse(ref windowCollapsed) || windowCollapsed)
            {
                return;
            }

            var (contentPos, contentSize) = OmniWindowChrome.GetContentBounds(framePos, frameSize);
            ImGui.SetCursorScreenPos(contentPos);
            OmniControls.DrawPanelBackground(contentPos, contentSize, OmniTheme.Tokens.Surface);

            using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
            using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, OmniTheme.Scale(OmniTheme.Tokens.WindowPadding));
            using var body = ImRaii.Child(
                "##macroRedirectionBody",
                contentSize,
                false,
                ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar);
            if (!body)
            {
                return;
            }

            DrawTabBar();
            OmniControls.VerticalGap(OmniTheme.Scale(8f));

            switch (activeTab)
            {
                case 0:
                    DrawActionsTab();
                    break;
                case 1:
                    DrawSettingsTab();
                    break;
            }
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawTabBar()
    {
        var exportLabel = OmniLoc.Get(this, "Feature.MacroRedirection.ExportClipboard");
        var importLabel = OmniLoc.Get(this, "Feature.MacroRedirection.ImportClipboard");
        var clearLabel = OmniLoc.Get(this, "Feature.MacroRedirection.ClearAll");
        var helpWidth = OmniControls.HelpIconSize().X;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var rightWidth =
            OmniControls.CompactButtonSize(exportLabel).X + spacing +
            OmniControls.CompactButtonSize(importLabel).X + spacing + helpWidth + spacing +
            OmniTheme.Scale(10f) + spacing +
            OmniControls.CompactButtonSize(clearLabel).X + spacing + helpWidth;
        var barStartX = ImGui.GetCursorPosX();
        var availWidth = ImGui.GetContentRegionAvail().X;

        if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.MacroRedirection.Tab.Actions"), activeTab == 0))
        {
            activeTab = 0;
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.MacroRedirection.Tab.Settings"), activeTab == 1))
        {
            activeTab = 1;
        }

        var leftEndX = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + spacing;
        var rightStartX = barStartX + availWidth - rightWidth;
        if (rightStartX > leftEndX)
        {
            ImGui.SameLine(rightStartX);
        }
        else
        {
            ImGui.SameLine();
        }

        if (OmniControls.SmallButton(exportLabel, false))
        {
            ExportClipboard();
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton(importLabel, false))
        {
            ImportClipboard();
        }

        ImGui.SameLine();
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MacroRedirection.ImportClipboard.Help"));

        ImGui.SameLine();
        var sepPos = ImGui.GetCursorScreenPos();
        var sepHeight = ImGui.GetFrameHeight();
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(sepPos.X + OmniTheme.Scale(4f), sepPos.Y + OmniTheme.Scale(3f)),
            new Vector2(sepPos.X + OmniTheme.Scale(4f), sepPos.Y + sepHeight - OmniTheme.Scale(3f)),
            OmniTheme.Color(OmniTheme.Tokens.Border),
            OmniTheme.BorderThickness());
        ImGui.Dummy(new Vector2(OmniTheme.Scale(9f), sepHeight));

        ImGui.SameLine();
        if (DrawCtrlShiftButton(clearLabel))
        {
            ClearAllRedirections();
        }

        ImGui.SameLine();
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MacroRedirection.HoldCtrlShiftHint"));
    }

    private void DrawActionsTab()
    {
        var style = ImGui.GetStyle();
        var iconSize = MathF.Max(OmniTheme.Scale(22f), ImGui.GetTextLineHeight() + OmniTheme.Scale(6f));
        var roleLabel = OmniLoc.Get(this, "Feature.MacroRedirection.RoleActions");
        var jobSheet = LuminaGetter.Get<LuminaClassJob>();
        var labelWidth = OmniTextMeasurements.Measure(roleLabel).X;
        foreach (var jobID in catalogJobs)
        {
            if (jobSheet.TryGetRow(jobID, out var job))
            {
                labelWidth = MathF.Max(labelWidth, OmniTextMeasurements.Measure(job.Name.ToString()).X);
            }
        }

        var jobColWidth = iconSize + labelWidth + style.FramePadding.X * 2f + style.ItemInnerSpacing.X + style.ScrollbarSize + style.ItemSpacing.X;
        var available = ImGui.GetContentRegionAvail();

        // 与 SpecialScenarioExplorer.Recommendations.cs 保持一致的 2 列 BordersInnerV 职业图标+名称布局。
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(style.ItemSpacing.X * 0.5f, 0f));
        using var layout = ImRaii.Table(
            "##macroRedirectionActionLayout",
            2,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX | ImGuiTableFlags.NoSavedSettings |
            ImGuiTableFlags.BordersInnerV,
            available);
        if (!layout)
        {
            return;
        }

        ImGui.TableSetupColumn("##mrJobs", ImGuiTableColumnFlags.WidthFixed, jobColWidth);
        ImGui.TableSetupColumn("##mrActions", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableNextColumn();
        DrawJobSidebar(new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), available.Y), iconSize, roleLabel, jobSheet);
        ImGui.TableNextColumn();
        using var actionPane = ImRaii.Child("##macroRedirectionActions", new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), available.Y), false);
        if (actionPane)
        {
            DrawActionPanel();
        }
    }

    private void DrawJobSidebar
    (
        Vector2                                       size,
        float                                         iconSize,
        string                                        roleLabel,
        Lumina.Excel.ExcelSheet<LuminaClassJob>       jobSheet
    )
    {
        using var child = ImRaii.Child("##macroRedirectionJobs", size, false, ImGuiWindowFlags.NoBackground);
        if (!child)
        {
            return;
        }

        var style = ImGui.GetStyle();
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(style.ItemSpacing.X, style.ItemInnerSpacing.Y));
        var rowHeight = MathF.Max(iconSize, ImGui.GetTextLineHeight()) + style.ItemInnerSpacing.Y * 2f;
        if (DrawJobRow("##mrRoleActions", ROLE_ACTIONS_ICON_ID, roleLabel, selectedRoleActions, rowHeight, iconSize))
        {
            selectedRoleActions = true;
            selectedJobID       = 0;
        }

        foreach (var group in JobRoleGroups)
        {
            var drewSeparator = false;
            foreach (var jobID in group)
            {
                if (!catalogJobs.Contains(jobID) || !jobSheet.TryGetRow(jobID, out var job))
                {
                    continue;
                }

                if (!drewSeparator)
                {
                    ImGui.Separator();
                    drewSeparator = true;
                }

                var isActive = !selectedRoleActions && selectedJobID == jobID;
                if (DrawJobRow($"##mrJob{jobID}", JOB_ICON_BASE + jobID, job.Name.ToString(), isActive, rowHeight, iconSize))
                {
                    selectedJobID       = jobID;
                    selectedRoleActions = false;
                }
            }
        }
    }

    private static bool DrawJobRow
    (
        string id,
        uint   iconID,
        string label,
        bool   isActive,
        float  rowHeight,
        float  iconSize
    )
    {
        var style = ImGui.GetStyle();
        var rowSize = new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), rowHeight);
        var clicked = OmniControls.NavButton(id, isActive, rowSize);
        var position = ImGui.GetItemRectMin();
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(position, ImGui.GetItemRectMax(), true);
        var iconPosition = position + new Vector2(style.FramePadding.X, (rowHeight - iconSize) * 0.5f);
        FramedGameIcon.Draw(iconID, iconPosition, new Vector2(iconSize), drawFrame: false);
        draw.AddText(
            position + new Vector2(
                style.FramePadding.X + iconSize + style.ItemInnerSpacing.X,
                (rowHeight - ImGui.GetTextLineHeight()) * 0.5f),
            ImGui.GetColorU32(ImGuiCol.Text),
            label);
        draw.PopClipRect();
        return clicked;
    }

    private void DrawActionPanel()
    {
        if (!selectedRoleActions && selectedJobID == 0)
        {
            var prompt = OmniLoc.Get(this, "Feature.MacroRedirection.SelectJobPrompt");
            var size = OmniTextMeasurements.Measure(prompt);
            var region = ImGui.GetContentRegionAvail();
            ImGui.SetCursorPos(ImGui.GetCursorPos() + new Vector2(
                MathF.Max(0f, (region.X - size.X) * 0.5f),
                MathF.Max(0f, (region.Y - size.Y) * 0.5f)));
            ImGui.TextUnformatted(prompt);
            return;
        }

        OmniControls.InputTextWithHint(
            "##macroRedirectionSearch",
            OmniLoc.Get(this, "Feature.MacroRedirection.SearchHint"),
            ref searchText,
            250,
            ImGui.GetContentRegionAvail().X);

        CollectVisibleActionItems();

        var style = ImGui.GetStyle();
        var barStartX = ImGui.GetCursorPosX();
        var barAvailWidth = ImGui.GetContentRegionAvail().X;

        if (OmniControls.SmallButton("PVE", !showPVPActions))
        {
            showPVPActions = false;
            searchText     = string.Empty;
            CollectVisibleActionItems();
        }

        ImGui.SameLine();
        if (OmniControls.SmallButton("PVP", showPVPActions))
        {
            showPVPActions = true;
            searchText     = string.Empty;
            CollectVisibleActionItems();
        }

        if (!string.IsNullOrEmpty(clipboardMessage))
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(clipboardMessage);
        }

        var totalVisible = configuredItems.Count + unconfiguredItems.Count;
        var statsText = string.Format(
            CultureInfo.CurrentCulture,
            OmniLoc.Get(this, "Feature.MacroRedirection.StatsSummary"),
            configuredItems.Count,
            totalVisible);
        var statsWidth = OmniTextMeasurements.Measure(statsText).X;
        var leftEndX = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + style.ItemSpacing.X;
        var statsStartX = barStartX + barAvailWidth - statsWidth;
        if (statsStartX > leftEndX)
        {
            ImGui.SameLine(statsStartX);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.65f }, statsText);
        }

        ImGui.Separator();

        using var listChild = ImRaii.Child("##macroRedirectionActionList", ImGui.GetContentRegionAvail(), false);
        if (!listChild)
        {
            return;
        }

        if (totalVisible == 0)
        {
            var emptyText = OmniLoc.Get(this, "Feature.MacroRedirection.EmptyActions");
            var emptySize = OmniTextMeasurements.Measure(emptyText);
            var region = ImGui.GetContentRegionAvail();
            ImGui.SetCursorPos(ImGui.GetCursorPos() + new Vector2(
                MathF.Max(0f, (region.X - emptySize.X) * 0.5f),
                MathF.Max(0f, (region.Y - emptySize.Y) * 0.35f)));
            ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.58f }, emptyText);
            return;
        }

        var availWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var cardGap = OmniTheme.Scale(8f);
        var cardPad = new Vector2(OmniTheme.Scale(8f), OmniTheme.Scale(8f));
        var iconSize = MathF.Max(OmniTheme.Scale(24f), OmniTheme.ActionIconSize() * FIXED_ICON_SCALE);
        var frameH = ImGui.GetFrameHeight();
        var buttonH = MathF.Ceiling(MathF.Max(OmniTheme.SmallButtonSize().Y, frameH));
        var lineH = ImGui.GetTextLineHeight();
        var hysteresis = MathF.Max(style.ScrollbarSize, OmniTheme.Scale(16f));

        if (configuredItems.Count > 0)
        {
            DrawConfiguredSection(availWidth, cardGap, cardPad, iconSize, frameH, buttonH, lineH, hysteresis);
        }

        if (unconfiguredItems.Count > 0)
        {
            if (configuredItems.Count > 0)
            {
                OmniControls.VerticalGap(OmniTheme.Scale(10f));
            }

            DrawUnconfiguredSection(availWidth, cardGap, cardPad, iconSize, frameH, lineH, hysteresis);
        }
    }

    private void CollectVisibleActionItems()
    {
        configuredItems.Clear();
        unconfiguredItems.Clear();

        var jobID = selectedRoleActions ? 0u : selectedJobID;
        var modeKey = showPVPActions ? 1UL : 0UL;
        var actions = GetActionsForSelection(selectedRoleActions, selectedJobID, showPVPActions);

        foreach (var action in actions)
        {
            if (!string.IsNullOrEmpty(searchText) &&
                !action.Name.ToString().Contains(searchText, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var selectionKey = (modeKey << 63) | ((ulong)jobID << 32) | action.RowId;
            var adjustedID = GetAdjustedActionID(action.RowId);
            var entry = ResolveSelectedEntry(action.RowId, adjustedID, jobID, selectionKey, out var currentModifier);

            if (entry is not null)
            {
                configuredItems.Add(new ActionViewItem(action, jobID, selectionKey, currentModifier, entry));
            }
            else
            {
                unconfiguredItems.Add(new ActionViewItem(action, jobID, selectionKey, currentModifier, null));
            }
        }
    }

    private RedirectionEntry? ResolveSelectedEntry
    (
        uint           actionID,
        uint           adjustedID,
        uint           jobID,
        ulong          selectionKey,
        out VirtualKey currentModifier
    )
    {
        if (!selectedModifiers.TryGetValue(selectionKey, out currentModifier))
        {
            RedirectionEntry? firstMatch = null;
            var hasDefaultModifier = false;
            foreach (var item in config.Redirections)
            {
                if (!MatchesEntry(item, actionID, adjustedID, jobID, showPVPActions))
                {
                    continue;
                }

                firstMatch ??= item;
                if (item.Modifier == VirtualKey.NO_KEY)
                {
                    hasDefaultModifier = true;
                    break;
                }
            }

            currentModifier = hasDefaultModifier
                ? VirtualKey.NO_KEY
                : firstMatch?.Modifier ?? VirtualKey.NO_KEY;
            selectedModifiers[selectionKey] = currentModifier;
        }

        RedirectionEntry? fallback = null;
        foreach (var item in config.Redirections)
        {
            if (!MatchesEntry(item, actionID, adjustedID, jobID, showPVPActions))
            {
                continue;
            }

            if (item.Modifier == currentModifier)
            {
                return item;
            }

            fallback ??= item;
        }

        if (fallback is not null)
        {
            currentModifier                 = fallback.Modifier;
            selectedModifiers[selectionKey] = currentModifier;
        }

        return fallback;
    }

    private void DrawConfiguredSection
    (
        float   availWidth,
        float   cardGap,
        Vector2 cardPad,
        float   iconSize,
        float   frameH,
        float   buttonH,
        float   lineH,
        float   hysteresis
    )
    {
        var style = ImGui.GetStyle();
        var sectionTitle = string.Format(
            CultureInfo.CurrentCulture,
            OmniLoc.Get(this, "Feature.MacroRedirection.Section.Configured"),
            configuredItems.Count);
        ImGui.TextColored(OmniTheme.Tokens.Success, sectionTitle);

        var modSample = string.Format(
            CultureInfo.CurrentCulture,
            OmniLoc.Get(this, "Feature.MacroRedirection.ModifierLabel"),
            "Shift");
        var addTargetLabel = OmniLoc.Get(this, "Feature.MacroRedirection.AddTarget");
        var deleteLabel = OmniLoc.Get(this, "Feature.MacroRedirection.Delete");
        var footerMinWidth =
            OmniControls.CompactButtonSize(modSample).X +
            OmniControls.CompactButtonSize(addTargetLabel).X +
            OmniControls.CompactButtonSize(deleteLabel).X +
            style.ItemSpacing.X * 2f;
        var priorityMinWidth = frameH * 2f + style.ItemSpacing.X * 2f + OmniTheme.Scale(140f);
        var minCardWidth = MathF.Max(footerMinWidth, priorityMinWidth) + cardPad.X * 2f;

        var columns = ResolveColumnCount(availWidth, minCardWidth, cardGap, 1, 3, hysteresis, ref configuredColumnCount);
        var cardWidth = MathF.Floor((availWidth - cardGap * (columns - 1)) / columns);
        var innerWidth = MathF.Max(1f, cardWidth - cardPad.X * 2f);
        var headerH = MathF.Max(iconSize, MathF.Max(frameH, lineH * 2f + style.ItemInnerSpacing.Y));

        for (var rowStart = 0; rowStart < configuredItems.Count; rowStart += columns)
        {
            var rowEnd = Math.Min(rowStart + columns, configuredItems.Count);
            var rowHeight = 0f;
            for (var i = rowStart; i < rowEnd; i++)
            {
                var item = configuredItems[i];
                var collapsed = collapsedConfiguredCards.Contains(item.SelectionKey);
                var height = ComputeConfiguredCardHeight(
                    item.Entry!,
                    collapsed,
                    innerWidth,
                    cardPad,
                    headerH,
                    frameH,
                    buttonH,
                    lineH,
                    addTargetLabel,
                    deleteLabel);
                rowHeight = MathF.Max(rowHeight, height);
            }

            for (var i = rowStart; i < rowEnd; i++)
            {
                if (i > rowStart)
                {
                    ImGui.SameLine(0f, cardGap);
                }

                DrawConfiguredCard(
                    configuredItems[i],
                    cardWidth,
                    rowHeight,
                    cardPad,
                    iconSize,
                    headerH,
                    frameH,
                    lineH,
                    addTargetLabel,
                    deleteLabel);
            }
        }
    }

    private float ComputeConfiguredCardHeight
    (
        RedirectionEntry entry,
        bool             collapsed,
        float            innerWidth,
        Vector2          cardPad,
        float            headerH,
        float            frameH,
        float            buttonH,
        float            lineH,
        string           addTargetLabel,
        string           deleteLabel
    )
    {
        var spacingY = ImGui.GetStyle().ItemSpacing.Y;
        var spacingX = ImGui.GetStyle().ItemSpacing.X;
        var bodyHeight = headerH + spacingY;

        if (collapsed)
        {
            bodyHeight += lineH;
        }
        else
        {
            bodyHeight += lineH;
            var targetCount = entry.TargetPriority.Count;
            if (targetCount > 0)
            {
                bodyHeight += targetCount * (spacingY + frameH);
            }

            var modLabel = string.Format(
                CultureInfo.CurrentCulture,
                OmniLoc.Get(this, "Feature.MacroRedirection.ModifierLabel"),
                GetModifierLabel(entry.Modifier));
            var totalFooterW =
                OmniControls.CompactButtonSize(modLabel).X +
                OmniControls.CompactButtonSize(addTargetLabel).X +
                OmniControls.CompactButtonSize(deleteLabel).X +
                spacingX * 2f;
            bodyHeight += totalFooterW > innerWidth
                ? spacingY + buttonH + spacingY + buttonH
                : spacingY + buttonH;
        }

        return MathF.Ceiling(bodyHeight + cardPad.Y * 2f);
    }

    private void DrawConfiguredCard
    (
        ActionViewItem item,
        float          cardWidth,
        float          cardHeight,
        Vector2        cardPad,
        float          iconSize,
        float          headerH,
        float          frameH,
        float          lineH,
        string         addTargetLabel,
        string         deleteLabel
    )
    {
        var entry = item.Entry!;
        var style = ImGui.GetStyle();
        var cardPos = ImGui.GetCursorScreenPos();
        var cardSize = new Vector2(cardWidth, cardHeight);
        var hovered = ImGui.IsMouseHoveringRect(cardPos, cardPos + cardSize, true);
        OmniControls.DrawCardBackground(cardPos, cardSize, active: true, hoverProgress: hovered ? 1f : 0f);

        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, 0u);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, cardPad);
        using var child = ImRaii.Child(
            $"##mrCfgCard_{item.SelectionKey}",
            cardSize,
            false,
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!child)
        {
            return;
        }

        var innerWidth = MathF.Max(1f, cardWidth - cardPad.X * 2f);
        var collapsed = collapsedConfiguredCards.Contains(item.SelectionKey);
        var headerStart = ImGui.GetCursorScreenPos();
        var collapseSize = new Vector2(frameH, frameH);

        ImGui.SetCursorScreenPos(headerStart + new Vector2(0f, (headerH - iconSize) * 0.5f));
        FramedGameIcon.DrawAction(item.Action, new Vector2(iconSize));

        ImGui.SetCursorScreenPos(headerStart + new Vector2(MathF.Max(0f, innerWidth - collapseSize.X), (headerH - collapseSize.Y) * 0.5f));
        var collapseTooltip = OmniLoc.Get(this, collapsed ? "Feature.MacroRedirection.ExpandCard" : "Feature.MacroRedirection.CollapseCard");
        if (OmniControls.IconButton(
                $"##mrCollapse_{item.SelectionKey}",
                collapsed ? FontAwesomeIcon.ChevronRight : FontAwesomeIcon.ChevronDown,
                false,
                collapseSize,
                collapseTooltip))
        {
            if (collapsed)
            {
                collapsedConfiguredCards.Remove(item.SelectionKey);
            }
            else
            {
                collapsedConfiguredCards.Add(item.SelectionKey);
            }
        }

        var textLeft = headerStart.X + iconSize + style.ItemSpacing.X;
        var textRight = MathF.Max(textLeft, headerStart.X + innerWidth - collapseSize.X - style.ItemSpacing.X);
        DrawActionCardHeaderText(
            item.Action,
            entry,
            textLeft,
            textRight,
            headerStart.Y,
            headerH,
            lineH,
            includeFullMeta: true);

        var drawList = ImGui.GetWindowDrawList();
        var dividerY = MathF.Floor(headerStart.Y + headerH + style.ItemSpacing.Y * 0.5f);
        drawList.AddLine(
            new Vector2(headerStart.X, dividerY),
            new Vector2(headerStart.X + innerWidth, dividerY),
            OmniTheme.Color(OmniTheme.Tokens.Border with { W = 0.30f }),
            1f);

        ImGui.SetCursorScreenPos(new Vector2(headerStart.X, headerStart.Y + headerH + style.ItemSpacing.Y));

        if (collapsed)
        {
            DrawCollapsedSummary(entry, innerWidth, lineH);
            return;
        }

        DrawRedirectionEditor(item.Action, entry, item.SelectionKey, innerWidth, frameH, addTargetLabel, deleteLabel);
    }

    private void DrawCollapsedSummary
    (
        RedirectionEntry entry,
        float            innerWidth,
        float            lineH
    )
    {
        var summary = entry.TargetPriority.Count == 0
            ? "-"
            : string.Join(" > ", entry.TargetPriority.Select((target, idx) => $"{idx + 1}. {GetTargetLabel(target)}"));
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        drawList.PushClipRect(pos, pos + new Vector2(innerWidth, lineH), true);
        drawList.AddText(pos, OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.78f }), summary);
        drawList.PopClipRect();
        ImGui.Dummy(new Vector2(innerWidth, lineH));
    }

    private void DrawUnconfiguredSection
    (
        float   availWidth,
        float   cardGap,
        Vector2 cardPad,
        float   iconSize,
        float   frameH,
        float   lineH,
        float   hysteresis
    )
    {
        var style = ImGui.GetStyle();
        var sectionTitle = string.Format(
            CultureInfo.CurrentCulture,
            OmniLoc.Get(this, "Feature.MacroRedirection.Section.Unconfigured"),
            unconfiguredItems.Count);
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.78f }, sectionTitle);

        var addLabel = OmniLoc.Get(this, "Feature.MacroRedirection.AddCompact");
        var addButtonWidth = MathF.Ceiling(OmniTextMeasurements.Measure(addLabel).X + style.FramePadding.X * 2f);
        var minTileWidth =
            iconSize +
            style.ItemInnerSpacing.X +
            OmniTextMeasurements.Measure("国国国国").X +
            style.ItemInnerSpacing.X +
            addButtonWidth +
            cardPad.X * 2f;

        var columns = ResolveColumnCount(availWidth, minTileWidth, cardGap, 2, 4, hysteresis, ref unconfiguredColumnCount);
        var tileWidth = MathF.Floor((availWidth - cardGap * (columns - 1)) / columns);
        var contentH = MathF.Max(iconSize, MathF.Max(frameH, lineH * 2f + style.ItemInnerSpacing.Y));
        var tileHeight = MathF.Ceiling(contentH + cardPad.Y * 2f);

        for (var i = 0; i < unconfiguredItems.Count; i++)
        {
            if (i % columns != 0)
            {
                ImGui.SameLine(0f, cardGap);
            }

            DrawUnconfiguredTile(
                unconfiguredItems[i],
                tileWidth,
                tileHeight,
                cardPad,
                iconSize,
                contentH,
                frameH,
                lineH,
                addLabel,
                addButtonWidth);
        }
    }

    private void DrawUnconfiguredTile
    (
        ActionViewItem item,
        float          tileWidth,
        float          tileHeight,
        Vector2        cardPad,
        float          iconSize,
        float          contentH,
        float          frameH,
        float          lineH,
        string         addLabel,
        float          addButtonWidth
    )
    {
        var style = ImGui.GetStyle();
        var tilePos = ImGui.GetCursorScreenPos();
        var tileSize = new Vector2(tileWidth, tileHeight);
        var hovered = ImGui.IsMouseHoveringRect(tilePos, tilePos + tileSize, true);
        OmniControls.DrawCardBackground(tilePos, tileSize, active: false, hoverProgress: hovered ? 1f : 0f);

        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, 0u);
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, cardPad);
        using var child = ImRaii.Child(
            $"##mrTile_{item.SelectionKey}",
            tileSize,
            false,
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!child)
        {
            return;
        }

        var innerWidth = MathF.Max(1f, tileWidth - cardPad.X * 2f);
        var startPos = ImGui.GetCursorScreenPos();

        ImGui.SetCursorScreenPos(startPos + new Vector2(0f, (contentH - iconSize) * 0.5f));
        FramedGameIcon.DrawAction(item.Action, new Vector2(iconSize));

        var buttonPos = startPos + new Vector2(MathF.Max(0f, innerWidth - addButtonWidth), (contentH - frameH) * 0.5f);
        ImGui.SetCursorScreenPos(buttonPos);
        if (OmniControls.SmallButton($"{addLabel}##{item.Action.RowId}", false, new Vector2(addButtonWidth, frameH)))
        {
            config.Redirections.Add(new RedirectionEntry
            {
                ActionID       = item.Action.RowId,
                JobID          = item.JobID,
                Modifier       = item.Modifier,
                IsPVP          = showPVPActions,
                TargetPriority = [RedirectionTarget.UIMouseover]
            });
            collapsedConfiguredCards.Remove(item.SelectionKey);
            saveConfig();
        }

        var textLeft = startPos.X + iconSize + style.ItemSpacing.X;
        var textRight = MathF.Max(textLeft, buttonPos.X - style.ItemInnerSpacing.X);
        DrawActionCardHeaderText(
            item.Action,
            entry: null,
            textLeft,
            textRight,
            startPos.Y,
            contentH,
            lineH,
            includeFullMeta: false);
    }

    private void DrawActionCardHeaderText
    (
        LuminaAction      action,
        RedirectionEntry? entry,
        float             textLeft,
        float             textRight,
        float             rowTop,
        float             rowHeight,
        float             lineH,
        bool              includeFullMeta
    )
    {
        if (textRight <= textLeft)
        {
            return;
        }

        var style = ImGui.GetStyle();
        var drawList = ImGui.GetWindowDrawList();
        var totalTextH = lineH * 2f + style.ItemInnerSpacing.Y;
        var topY = rowTop + (rowHeight - totalTextH) * 0.5f;
        var metaY = topY + lineH + style.ItemInnerSpacing.Y;

        drawList.PushClipRect(new Vector2(textLeft, rowTop), new Vector2(textRight, rowTop + rowHeight), true);

        var name = action.Name.ToString();
        drawList.AddText(new Vector2(textLeft, topY), OmniTheme.Color(OmniTheme.Tokens.Text), name);

        if (entry is not null && entry.Modifier != VirtualKey.NO_KEY)
        {
            var nameWidth = OmniTextMeasurements.Measure(name).X;
            var modText = $"[{GetModifierLabel(entry.Modifier)}]";
            var modX = textLeft + nameWidth + style.ItemInnerSpacing.X;
            if (modX < textRight)
            {
                drawList.AddText(new Vector2(modX, topY), OmniTheme.Color(OmniTheme.Tokens.Warning), modText);
            }
        }

        var cursorX = textLeft;
        var metaPrefix = FormatActionMetaPrefix(action, includeFullMeta);
        var mutedColor = OmniTheme.Color(OmniTheme.Tokens.Text with { W = 0.58f });
        if (metaPrefix.Length > 0)
        {
            drawList.AddText(new Vector2(cursorX, metaY), mutedColor, metaPrefix);
            cursorX += OmniTextMeasurements.Measure(metaPrefix).X;
        }

        var (typeLabel, typeColor) = GetActionTargetTypeBadge(action);
        if (typeLabel.Length > 0 && cursorX < textRight)
        {
            if (metaPrefix.Length > 0)
            {
                const string SEP = " · ";
                drawList.AddText(new Vector2(cursorX, metaY), mutedColor, SEP);
                cursorX += OmniTextMeasurements.Measure(SEP).X;
            }

            if (cursorX < textRight)
            {
                drawList.AddText(new Vector2(cursorX, metaY), OmniTheme.Color(typeColor), typeLabel);
            }
        }

        drawList.PopClipRect();
    }

    private static string FormatActionMetaPrefix
    (
        LuminaAction action,
        bool         includeFullMeta
    )
    {
        var rangeText = action.Range > 0
            ? $"{action.Range}m"
            : action.Range < 0
                ? "3m"
                : string.Empty;

        if (!includeFullMeta)
        {
            return rangeText;
        }

        var result = action.ClassJobLevel > 0 ? $"Lv.{action.ClassJobLevel}" : string.Empty;
        if (rangeText.Length > 0)
        {
            result = result.Length > 0 ? $"{result} · {rangeText}" : rangeText;
        }

        if (action.Recast100ms > 0)
        {
            var recastSec = action.Recast100ms / 10f;
            var recastText = OmniNumberFormatter.FormatSeconds(recastSec, recastSec % 1f == 0f ? "0" : "0.#");
            result = result.Length > 0 ? $"{result} · {recastText}" : recastText;
        }

        return result;
    }

    private (string Label, Vector4 Color) GetActionTargetTypeBadge(LuminaAction action)
    {
        if (action.TargetArea)
        {
            return (OmniLoc.Get(this, "Feature.MacroRedirection.TargetType.Ground"), OmniTheme.Tokens.Warning);
        }

        var ally = action.CanTargetParty || action.CanTargetAlly;
        var hostile = action.CanTargetHostile;
        if (ally && hostile)
        {
            return (OmniLoc.Get(this, "Feature.MacroRedirection.TargetType.Any"), OmniTheme.ControlAccent);
        }

        if (ally)
        {
            return (OmniLoc.Get(this, "Feature.MacroRedirection.TargetType.Ally"), OmniTheme.Tokens.Success);
        }

        if (hostile)
        {
            return (OmniLoc.Get(this, "Feature.MacroRedirection.TargetType.Hostile"), OmniTheme.Tokens.Error);
        }

        return (string.Empty, OmniTheme.Tokens.Text);
    }

    private static int ResolveColumnCount
    (
        float   availableWidth,
        float   minCardWidth,
        float   gap,
        int     minCols,
        int     maxCols,
        float   hysteresis,
        ref int currentCols
    )
    {
        var cols = Math.Clamp(currentCols, minCols, maxCols);
        var halfBand = hysteresis * 0.5f;

        while (cols < maxCols && availableWidth >= RequiredColumnsWidth(cols + 1, minCardWidth, gap) + halfBand)
        {
            cols++;
        }

        while (cols > minCols && availableWidth < RequiredColumnsWidth(cols, minCardWidth, gap) - halfBand)
        {
            cols--;
        }

        currentCols = cols;
        return cols;
    }

    private static float RequiredColumnsWidth
    (
        int   columns,
        float minCardWidth,
        float gap
    ) => columns * minCardWidth + Math.Max(0, columns - 1) * gap;

    private void DrawRedirectionEditor
    (
        LuminaAction     action,
        RedirectionEntry entry,
        ulong            selectionKey,
        float            innerWidth,
        float            frameH,
        string           addTargetLabel,
        string           deleteLabel
    )
    {
        var style = ImGui.GetStyle();
        var captionStartX = ImGui.GetCursorPosX();
        ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.65f }, OmniLoc.Get(this, "Feature.MacroRedirection.TargetPriority"));

        var countText = $"{entry.TargetPriority.Count}/{MAX_REDIRECTS}";
        var countWidth = OmniTextMeasurements.Measure(countText).X;
        var countX = captionStartX + innerWidth - countWidth;
        if (countX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + style.ItemSpacing.X)
        {
            ImGui.SameLine(countX);
            ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.58f }, countText);
        }

        var buttonSize = new Vector2(frameH, frameH);
        var comboWidth = MathF.Max(OmniTheme.Scale(80f), innerWidth - frameH * 2f - style.ItemSpacing.X * 2f);
        var removeIndex = -1;
        var reorderFrom = -1;
        var reorderTo = -1;

        for (var index = 0; index < entry.TargetPriority.Count; index++)
        {
            using var id = ImRaii.PushId($"tp_{action.RowId}_{index}");
            var current = entry.TargetPriority[index];

            OmniControls.IconButton(
                $"##drag_{index}",
                FontAwesomeIcon.Bars,
                false,
                buttonSize,
                OmniLoc.Get(this, "Feature.MacroRedirection.Reorder"));
            using (var source = ImRaii.DragDropSource())
            {
                if (source)
                {
                    if (ImGui.SetDragDropPayload(TARGET_REORDER_PAYLOAD, []))
                    {
                        draggedSelectionKey = selectionKey;
                        draggedTargetIndex  = index;
                    }

                    ImGui.TextUnformatted(GetTargetLabel(current));
                }
            }

            if (AcceptTargetDrop(selectionKey, index, out var fromIndex))
            {
                reorderFrom = fromIndex;
                reorderTo   = index;
            }

            ImGui.SameLine();
            using (var combo = OmniControls.Combo($"##target_{action.RowId}_{index}", GetTargetLabel(current), comboWidth))
            {
                if (combo)
                {
                    foreach (var option in AllTargets)
                    {
                        var disabled = option == RedirectionTarget.MouseLocation && !action.TargetArea;
                        using (ImRaii.Disabled(disabled))
                        {
                            if (ImGui.Selectable(GetTargetLabel(option), current == option) && !disabled)
                            {
                                entry.TargetPriority[index] = option;
                                saveConfig();
                            }
                        }
                    }
                }
            }

            if (AcceptTargetDrop(selectionKey, index, out var comboFromIndex))
            {
                reorderFrom = comboFromIndex;
                reorderTo   = index;
            }

            ImGui.SameLine();
            if (OmniControls.IconButton($"##del_{index}", FontAwesomeIcon.Times, false, buttonSize, string.Empty))
            {
                removeIndex = index;
            }
        }

        if (removeIndex >= 0)
        {
            entry.TargetPriority.RemoveAt(removeIndex);
            saveConfig();
        }
        else if (reorderFrom >= 0 && reorderTo >= 0 &&
                 reorderFrom < entry.TargetPriority.Count && reorderTo < entry.TargetPriority.Count)
        {
            var moved = entry.TargetPriority[reorderFrom];
            entry.TargetPriority.RemoveAt(reorderFrom);
            entry.TargetPriority.Insert(reorderTo, moved);
            saveConfig();
        }

        var modifierLabel = string.Format(
            CultureInfo.CurrentCulture,
            OmniLoc.Get(this, "Feature.MacroRedirection.ModifierLabel"),
            GetModifierLabel(entry.Modifier));
        var footerStartX = ImGui.GetCursorPosX();
        var modWidth = OmniControls.CompactButtonSize(modifierLabel).X;
        var addWidth = OmniControls.CompactButtonSize(addTargetLabel).X;
        var delWidth = OmniControls.CompactButtonSize(deleteLabel).X;
        var wrapsFooter = modWidth + addWidth + delWidth + style.ItemSpacing.X * 2f > innerWidth;

        var popupID = $"##modifier_{entry.JobID}_{action.RowId}";
        if (OmniControls.SmallButton($"{modifierLabel}{popupID}", false))
        {
            ImGui.OpenPopup(popupID);
        }

        if (ImGui.BeginPopup(popupID))
        {
            VirtualKey[] modifiers = [VirtualKey.NO_KEY, VirtualKey.SHIFT, VirtualKey.MENU, VirtualKey.CONTROL];
            foreach (var modifier in modifiers)
            {
                if (!ImGui.Selectable(GetModifierLabel(modifier), entry.Modifier == modifier))
                {
                    continue;
                }

                selectedModifiers[selectionKey] = modifier;
                var targetEntry = config.Redirections.FirstOrDefault(item =>
                    item.ActionID == entry.ActionID &&
                    item.JobID == entry.JobID &&
                    item.Modifier == modifier &&
                    item.IsPVP == showPVPActions);
                if (targetEntry is null)
                {
                    config.Redirections.Add(new RedirectionEntry
                    {
                        ActionID       = entry.ActionID,
                        JobID          = entry.JobID,
                        Modifier       = modifier,
                        IsPVP          = showPVPActions,
                        TargetPriority = [.. entry.TargetPriority]
                    });
                }

                saveConfig();
            }

            ImGui.EndPopup();
        }

        var canAdd = entry.TargetPriority.Count < MAX_REDIRECTS;
        ImGui.SameLine();
        using (ImRaii.Disabled(!canAdd))
        {
            if (OmniControls.SmallButton($"{addTargetLabel}##{action.RowId}", false) && canAdd)
            {
                entry.TargetPriority.Add(RedirectionTarget.UIMouseover);
                saveConfig();
            }
        }

        if (!wrapsFooter)
        {
            var rightAlignedX = footerStartX + innerWidth - delWidth;
            var currentRightX = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + style.ItemSpacing.X;
            ImGui.SameLine(MathF.Max(currentRightX, rightAlignedX));
        }

        if (DrawCtrlShiftButton($"{deleteLabel}##{action.RowId}"))
        {
            config.Redirections.Remove(entry);
            selectedModifiers.Remove(selectionKey);
            collapsedConfiguredCards.Remove(selectionKey);
            saveConfig();
        }
    }

    private readonly record struct ActionViewItem(
        LuminaAction      Action,
        uint              JobID,
        ulong             SelectionKey,
        VirtualKey        Modifier,
        RedirectionEntry? Entry);

    private bool AcceptTargetDrop
    (
        ulong   selectionKey,
        int     targetIndex,
        out int sourceIndex
    )
    {
        sourceIndex = -1;
        using var target = ImRaii.DragDropTarget();
        if (!target)
        {
            return false;
        }

        var payload = ImGui.AcceptDragDropPayload(TARGET_REORDER_PAYLOAD);
        if (payload.IsNull ||
            !payload.IsDelivery() ||
            draggedSelectionKey != selectionKey ||
            draggedTargetIndex < 0 ||
            draggedTargetIndex == targetIndex)
        {
            return false;
        }

        sourceIndex         = draggedTargetIndex;
        draggedSelectionKey = 0;
        draggedTargetIndex  = -1;
        return true;
    }

    private void DrawSettingsTab()
    {
        using var scroll = ImRaii.Child("##macroRedirectionSettingsScroll", ImGui.GetContentRegionAvail(), false);
        if (!scroll)
        {
            return;
        }

        var changed = false;
        using var cellPadding = ImRaii.PushStyle(
            ImGuiStyleVar.CellPadding,
            new Vector2(OmniTheme.Scale(10f), OmniTheme.Scale(6f)));

        using (var toggleTable = ImRaii.Table("##macroRedirectionToggleGrid", 4, ImGuiTableFlags.SizingStretchSame))
        {
            if (toggleTable)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawCheckboxWithHelp("Feature.MacroRedirection.IgnoreErrors", "Feature.MacroRedirection.IgnoreErrors.Help", config.IgnoreErrors, v => config.IgnoreErrors = v);

                ImGui.TableNextColumn();
                changed |= DrawCheckboxWithHelp("Feature.MacroRedirection.RangeCheck", "Feature.MacroRedirection.RangeCheck.Help", config.RangeCheck, v => config.RangeCheck = v);

                ImGui.TableNextColumn();
                changed |= DrawCheckboxWithHelp("Feature.MacroRedirection.DefaultCursorMouseover", "Feature.MacroRedirection.DefaultCursorMouseover.Help", config.DefaultCursorMouseover, v => config.DefaultCursorMouseover = v);

                ImGui.TableNextColumn();
                changed |= DrawCheckboxWithHelp("Feature.MacroRedirection.EnableMacroQueueing", "Feature.MacroRedirection.EnableMacroQueueing.Help", config.EnableMacroQueueing, v => config.EnableMacroQueueing = v);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawCheckboxWithHelp("Feature.MacroRedirection.Crosshair.Draw", "Feature.MacroRedirection.Crosshair.Draw.Help", config.DrawCrosshair, v => config.DrawCrosshair = v);

                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
            }
        }

        OmniControls.VerticalGap(OmniTheme.Scale(8f));
        ImGui.Separator();
        OmniControls.SectionLabel(OmniLoc.Get(this, "Feature.MacroRedirection.Crosshair.Section"));

        // 标签行与控件行分离，避免高 FramePadding 控件拉偏同行后续列标签基线。
        using (var paramTable = ImRaii.Table("##macroRedirectionParamGrid", 4, ImGuiTableFlags.SizingStretchSame))
        {
            if (paramTable)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.MacroRedirection.Crosshair.X"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.MacroRedirection.Crosshair.Y"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.MacroRedirection.Crosshair.Size"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.MacroRedirection.Crosshair.Thickness"));

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var crosshairX = config.CrosshairX;
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (OmniControls.InputInt("##mrCrosshairX", ref crosshairX))
                {
                    config.CrosshairX = crosshairX;
                }
                changed |= ImGui.IsItemDeactivatedAfterEdit();

                ImGui.TableNextColumn();
                var crosshairY = config.CrosshairY;
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (OmniControls.InputInt("##mrCrosshairY", ref crosshairY))
                {
                    config.CrosshairY = crosshairY;
                }
                changed |= ImGui.IsItemDeactivatedAfterEdit();

                ImGui.TableNextColumn();
                var crosshairSize = config.CrosshairSize;
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (OmniControls.InputFloat("##mrCrosshairSize", ref crosshairSize, 0f, 0f, "%.1f"))
                {
                    config.CrosshairSize = Math.Clamp(crosshairSize, 2f, 200f);
                }
                changed |= ImGui.IsItemDeactivatedAfterEdit();

                ImGui.TableNextColumn();
                var crosshairThickness = config.CrosshairThickness;
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (OmniControls.InputFloat("##mrCrosshairThickness", ref crosshairThickness, 0f, 0f, "%.1f"))
                {
                    config.CrosshairThickness = Math.Clamp(crosshairThickness, 1f, 32f);
                }
                changed |= ImGui.IsItemDeactivatedAfterEdit();

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.MacroRedirection.Crosshair.InvalidColor"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.MacroRedirection.Crosshair.ValidColor"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.MacroRedirection.Crosshair.CastColor"));
                ImGui.TableNextColumn();

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var invalidColor = config.CrosshairInvalidColor;
                if (DrawColorCell("invalid", ref invalidColor, ImGuiColors.DalamudRed))
                {
                    config.CrosshairInvalidColor = invalidColor;
                    changed                      = true;
                }

                ImGui.TableNextColumn();
                var validColor = config.CrosshairValidColor;
                if (DrawColorCell("valid", ref validColor, ImGuiColors.DalamudOrange))
                {
                    config.CrosshairValidColor = validColor;
                    changed                    = true;
                }

                ImGui.TableNextColumn();
                var castColor = config.CrosshairCastColor;
                if (DrawColorCell("cast", ref castColor, ImGuiColors.ParsedGreen))
                {
                    config.CrosshairCastColor = castColor;
                    changed                   = true;
                }

                ImGui.TableNextColumn();
            }
        }

        if (changed)
        {
            saveConfig();
        }

        OmniControls.VerticalGap(OmniTheme.Scale(10f));
        ImGui.Separator();
        DrawPresetsSection();
    }

    private bool DrawCheckboxWithHelp
    (
        string       labelKey,
        string       helpKey,
        bool         value,
        Action<bool> setter
    )
    {
        var changed = false;
        if (OmniControls.Checkbox(OmniLoc.Get(this, labelKey), ref value))
        {
            setter(value);
            changed = true;
        }

        OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
        OmniControls.HelpIcon(OmniLoc.Get(this, helpKey));
        return changed;
    }

    private bool DrawColorCell
    (
        string      idSuffix,
        ref Vector4 color,
        Vector4     defaultColor
    )
    {
        var changed = OmniControls.ColorEdit($"##mrColor_{idSuffix}", ref color);
        ImGui.SameLine();
        if (OmniControls.SmallButton($"{OmniLoc.Get(this, "Feature.MacroRedirection.Reset")}##mrReset_{idSuffix}", false))
        {
            color   = defaultColor;
            changed = true;
        }

        return changed;
    }

    private void DrawPresetsSection()
    {
        OmniControls.SectionLabel(OmniLoc.Get(this, "Feature.MacroRedirection.Preset.Section"));
        ImGui.SameLine();
        OmniControls.HelpIcon($"{OmniLoc.Get(this, "Feature.MacroRedirection.Preset.Description")}\n{OmniLoc.Get(this, "Feature.MacroRedirection.ImportClipboard.Help")}");

        if (!string.IsNullOrEmpty(presetMessage))
        {
            ImGui.SameLine();
            ImGui.TextUnformatted(presetMessage);
        }

        using var presetTable = ImRaii.Table("##macroRedirectionPresetsGrid", 2, ImGuiTableFlags.SizingStretchSame);
        if (presetTable)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.MacroRedirection.Preset.Movement"), false,
                    new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), OmniTheme.Scale(32f))))
            {
                var count = ApplyPresetEntries(MovementPresets);
                presetMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    OmniLoc.Get(this, "Feature.MacroRedirection.Preset.Imported"),
                    OmniLoc.Get(this, "Feature.MacroRedirection.Preset.Movement"),
                    count);
            }

            ImGui.TableNextColumn();
            if (OmniControls.SmallButton(OmniLoc.Get(this, "Feature.MacroRedirection.Preset.Healer"), false,
                    new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), OmniTheme.Scale(32f))))
            {
                var count = ApplyPresetEntries(HealerPresets);
                presetMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    OmniLoc.Get(this, "Feature.MacroRedirection.Preset.Imported"),
                    OmniLoc.Get(this, "Feature.MacroRedirection.Preset.Healer"),
                    count);
            }
        }
    }

    private void ExportClipboard()
    {
        try
        {
            var json = ExportToJSON();
            ImGui.SetClipboardText(json);
            clipboardMessage = string.Format(
                CultureInfo.CurrentCulture,
                OmniLoc.Get(this, "Feature.MacroRedirection.Clipboard.Exported"),
                config.Redirections.Count);
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Error(ex, "[MacroRedirection] Failed to export redirections to clipboard.");
            clipboardMessage = OmniLoc.Get(this, "Feature.MacroRedirection.ExportFailed");
        }
    }

    private void ImportClipboard()
    {
        try
        {
            var json = ImGui.GetClipboardText();
            if (string.IsNullOrWhiteSpace(json))
            {
                clipboardMessage = OmniLoc.Get(this, "Feature.MacroRedirection.Clipboard.Empty");
                return;
            }

            var count = ImportFromJSON(json);
            clipboardMessage = string.Format(
                CultureInfo.CurrentCulture,
                OmniLoc.Get(this, "Feature.MacroRedirection.Clipboard.Imported"),
                count);
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Error(ex, "[MacroRedirection] Failed to import redirections from clipboard.");
            clipboardMessage = OmniLoc.Get(this, "Feature.MacroRedirection.ImportFailed");
        }
    }

    private void ClearAllRedirections()
    {
        var count = config.Redirections.Count;
        if (count == 0)
        {
            clipboardMessage = OmniLoc.Get(this, "Feature.MacroRedirection.Clipboard.NoEntries");
            return;
        }

        config.Redirections.Clear();
        selectedModifiers.Clear();
        saveConfig();
        clipboardMessage = string.Format(
            CultureInfo.CurrentCulture,
            OmniLoc.Get(this, "Feature.MacroRedirection.Clipboard.Cleared"),
            count);
    }

    private string GetTargetLabel(RedirectionTarget target) => target switch
    {
        RedirectionTarget.UIMouseover => OmniLoc.Get(this, "Feature.MacroRedirection.Target.UIMouseover"),
        RedirectionTarget.FieldMouseover => OmniLoc.Get(this, "Feature.MacroRedirection.Target.FieldMouseover"),
        RedirectionTarget.Crosshair => OmniLoc.Get(this, "Feature.MacroRedirection.Target.Crosshair"),
        RedirectionTarget.MouseLocation => OmniLoc.Get(this, "Feature.MacroRedirection.Target.MouseLocation"),
        RedirectionTarget.Target => OmniLoc.Get(this, "Feature.MacroRedirection.Target.Target"),
        RedirectionTarget.FocusTarget => OmniLoc.Get(this, "Feature.MacroRedirection.Target.FocusTarget"),
        RedirectionTarget.TargetOfTarget => OmniLoc.Get(this, "Feature.MacroRedirection.Target.TargetOfTarget"),
        RedirectionTarget.Self => OmniLoc.Get(this, "Feature.MacroRedirection.Target.Self"),
        RedirectionTarget.Party2 => string.Format(CultureInfo.CurrentCulture, OmniLoc.Get(this, "Feature.MacroRedirection.Target.PartySlot"), 2),
        RedirectionTarget.Party3 => string.Format(CultureInfo.CurrentCulture, OmniLoc.Get(this, "Feature.MacroRedirection.Target.PartySlot"), 3),
        RedirectionTarget.Party4 => string.Format(CultureInfo.CurrentCulture, OmniLoc.Get(this, "Feature.MacroRedirection.Target.PartySlot"), 4),
        RedirectionTarget.Party5 => string.Format(CultureInfo.CurrentCulture, OmniLoc.Get(this, "Feature.MacroRedirection.Target.PartySlot"), 5),
        RedirectionTarget.Party6 => string.Format(CultureInfo.CurrentCulture, OmniLoc.Get(this, "Feature.MacroRedirection.Target.PartySlot"), 6),
        RedirectionTarget.Party7 => string.Format(CultureInfo.CurrentCulture, OmniLoc.Get(this, "Feature.MacroRedirection.Target.PartySlot"), 7),
        RedirectionTarget.Party8 => string.Format(CultureInfo.CurrentCulture, OmniLoc.Get(this, "Feature.MacroRedirection.Target.PartySlot"), 8),
        _ => target.ToString()
    };

    private string GetModifierLabel(VirtualKey modifier) => modifier switch
    {
        VirtualKey.NO_KEY => OmniLoc.Get(this, "Feature.MacroRedirection.Modifier.None"),
        VirtualKey.MENU => "Alt",
        VirtualKey.CONTROL => "Ctrl",
        _ => modifier.ToString()
    };

    private static bool DrawCtrlShiftButton(string label)
    {
        var io = ImGui.GetIO();
        var allowed = io.KeyCtrl && io.KeyShift;
        using (ImRaii.Disabled(!allowed))
        {
            return OmniControls.SmallButton(label, false) && allowed;
        }
    }

    private static bool MatchesEntry
    (
        RedirectionEntry entry,
        uint             actionID,
        uint             adjustedActionID,
        uint             jobID,
        bool             isPVP
    ) =>
        (entry.ActionID == actionID || entry.ActionID == adjustedActionID) &&
        entry.JobID == jobID &&
        entry.IsPVP == isPVP;

    private static uint GetAdjustedActionID(uint actionID)
    {
        var actionManager = ActionManager.Instance();
        return actionManager == null ? actionID : actionManager->GetAdjustedActionId(actionID);
    }
}
