using System.Globalization;
using Dalamud.Game.Gui.Dtr;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeToolKit;
using ClientFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class BackgroundPowerSaver
{
    private IDtrBarEntry? dtrEntry;
    private bool?         lastDtrShown;
    private int           lastDisplayedFPS = -1;
    private long          nextDtrUpdateTick;
    private long          lastTooltipRevision = -1;
    private PowerSaveMode lastTooltipMode;
    private int           lastTooltipTargetFPS = -1;

    private bool    dtrPopupOpen;
    private bool    dtrPopupOpenedThisFrame;
    private bool    dtrPopupHasAnchorRect;
    private Vector2 dtrPopupAnchorMin;
    private Vector2 dtrPopupAnchorMax;
    private Vector2 dtrPopupAnchorPoint;
    private Vector2 dtrPopupLastSize;
    private int     dtrPopupClosedByFocusLossFrame = -1;

    private void InitializeDtrEntry()
    {
        dtrEntry         = DalamudServices.DTRBar.Get(DTR_ENTRY_TITLE);
        dtrEntry.OnClick = OnDtrClick;
        SyncDtrEntry(force: true);
    }

    private void DisposeDtrEntry()
    {
        CloseDtrPopup();
        dtrEntry?.Remove();
        dtrEntry             = null;
        lastDtrShown         = null;
        lastDisplayedFPS     = -1;
        nextDtrUpdateTick    = 0L;
        lastTooltipRevision  = -1;
        lastTooltipTargetFPS = -1;
    }

    private void SyncDtrEntry(bool force)
    {
        if (dtrEntry is null)
        {
            return;
        }

        var shouldShow = config.ShowDtrBar;
        var now        = Environment.TickCount64;
        if (!force && lastDtrShown == shouldShow && (!shouldShow || now < nextDtrUpdateTick))
        {
            return;
        }

        if (lastDtrShown != shouldShow || dtrEntry.Shown != shouldShow)
        {
            dtrEntry.Shown = shouldShow;
            lastDtrShown   = shouldShow;
        }

        if (!shouldShow)
        {
            CloseDtrPopup();
            return;
        }

        SyncDtrTooltip();
        nextDtrUpdateTick = now + DTR_UPDATE_INTERVAL_MS;
        var fps = ReadCurrentFPS();
        if (!force && fps == lastDisplayedFPS)
        {
            return;
        }

        lastDisplayedFPS = fps;
        dtrEntry.Text    = FormatDtrFPSText(fps);
    }

    private void SyncDtrTooltip()
    {
        if (dtrEntry is null || !config.ShowDtrBar)
        {
            return;
        }

        var targetFPS = config.ResolveTargetFPS();
        var revision = OmniLoc.Revision;
        if (lastTooltipRevision == revision &&
            lastTooltipMode == config.Mode &&
            lastTooltipTargetFPS == targetFPS)
        {
            return;
        }

        lastTooltipRevision  = revision;
        lastTooltipMode      = config.Mode;
        lastTooltipTargetFPS = targetFPS;

        var modeLabel = Text(GetModeLocalizationKey(config.Mode));
        dtrEntry.Tooltip = string.Format(CultureInfo.CurrentCulture, Text("DtrTooltip"), modeLabel, targetFPS);
    }

    private void OnDtrClick(DtrInteractionEvent interaction)
    {
        if (!IsEnabled || Activation.IsStopping || !config.ShowDtrBar ||
            interaction.ClickType != MouseClickType.Left)
        {
            return;
        }

        if (dtrPopupOpen)
        {
            CloseDtrPopup();
            return;
        }

        // 若同一帧刚因点击工具栏 DTR 导致面板失焦关闭，不立刻重开。
        if (dtrPopupClosedByFocusLossFrame == ImGui.GetFrameCount())
        {
            return;
        }

        CaptureDtrPopupAnchor(interaction);
        dtrPopupOpen            = true;
        dtrPopupOpenedThisFrame = true;
    }

    private void CloseDtrPopup()
    {
        dtrPopupOpen            = false;
        dtrPopupOpenedThisFrame = false;
        dtrPopupLastSize        = Vector2.Zero;
    }

    private void CaptureDtrPopupAnchor(DtrInteractionEvent interaction)
    {
        var mousePos = ImGui.GetMousePos();
        var anchorPoint = IsFiniteVector(mousePos) ? mousePos : interaction.Position;
        if (!IsFiniteVector(anchorPoint))
        {
            anchorPoint = ImGui.GetMainViewport().GetCenter();
        }

        if (interaction.AtkEventSource is not null &&
            TryResolveNativeDtrBounds(anchorPoint, out var boundsMin, out var boundsMax))
        {
            dtrPopupHasAnchorRect = true;
            dtrPopupAnchorMin     = boundsMin;
            dtrPopupAnchorMax     = boundsMax;
            dtrPopupAnchorPoint   = anchorPoint;
            return;
        }

        dtrPopupHasAnchorRect = false;
        dtrPopupAnchorPoint   = anchorPoint;
    }

    private bool TryResolveNativeDtrBounds
    (
        Vector2     referencePoint,
        out Vector2 min,
        out Vector2 max
    )
    {
        min = Vector2.Zero;
        max = Vector2.Zero;
        if (dtrEntry is null)
        {
            return false;
        }

        var (dtrMin, dtrMax) = dtrEntry.ScreenBounds;
        if (!IsFiniteVector(dtrMin) || !IsFiniteVector(dtrMax) ||
            dtrMax.X <= dtrMin.X || dtrMax.Y <= dtrMin.Y)
        {
            return false;
        }

        var viewportPos = ImGui.GetMainViewport().Pos;
        var shiftedMin = dtrMin + viewportPos;
        var shiftedMax = dtrMax + viewportPos;
        if (IsPointInsideRect(referencePoint, shiftedMin, shiftedMax))
        {
            min = shiftedMin;
            max = shiftedMax;
            return true;
        }

        if (IsPointInsideRect(referencePoint, dtrMin, dtrMax))
        {
            min = dtrMin;
            max = dtrMax;
            return true;
        }

        return false;
    }

    private bool IsMouseHoveringDtrAnchor()
    {
        if (!dtrPopupHasAnchorRect)
        {
            return false;
        }

        return ImGui.IsMouseHoveringRect(dtrPopupAnchorMin, dtrPopupAnchorMax, false);
    }

    private void DrawDtrPopup()
    {
        if (!IsEnabled || !config.ShowDtrBar || !dtrPopupOpen)
        {
            return;
        }

        using var placement = new OmniWindowPlacement.WindowScope(DTR_POPUP_WINDOW_ID);
        using var font = Fonts.GetUIFont().Push();
        using var theme = new OmniStyleScope();

        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();
        var popupPadding = OmniTheme.PopupPadding();
        var headerGap = OmniTheme.Scale(16f);

        var disable3DLabel = Text("Mode.Disable3DRender");
        var frameLimitLabel = Text("Mode.FrameLimitOnly");
        var modeSectionLabel = Text("ModeSection");
        var fgFPSLabel = Text("ForegroundTargetFPS");
        var fpsLabel = Text("TargetFPS");
        var delayLabel = Text("BackgroundDelay");
        var currentFPSText = FormatDtrFPSText(ReadCurrentFPS());

        var headerWidth = OmniTextMeasurements.Measure(Title).X + headerGap +
            MathF.Max(OmniTextMeasurements.Measure("999 FPS").X, OmniTextMeasurements.Measure(currentFPSText).X);
        var disable3DWidth = OmniControls.MeasureCheckbox(disable3DLabel).X + helpSpacing + helpSize.X;
        var frameLimitWidth = OmniControls.MeasureCheckbox(frameLimitLabel).X + helpSpacing + helpSize.X;
        var fgFPSHeaderWidth = OmniTextMeasurements.Measure(fgFPSLabel).X + helpSpacing + helpSize.X;
        var fpsHeaderWidth = OmniTextMeasurements.Measure(fpsLabel).X + helpSpacing + helpSize.X;
        var delayHeaderWidth = OmniTextMeasurements.Measure(delayLabel).X + helpSpacing + helpSize.X;
        var desiredContentWidth = MathF.Ceiling(MathF.Max(
            MathF.Max(OmniTheme.Scale(220f), headerWidth),
            MathF.Max(
                MathF.Max(disable3DWidth, frameLimitWidth),
                MathF.Max(MathF.Max(fgFPSHeaderWidth, fpsHeaderWidth), delayHeaderWidth))));

        var anchorQueryPoint = dtrPopupHasAnchorRect
            ? (dtrPopupAnchorMin + dtrPopupAnchorMax) * 0.5f
            : dtrPopupAnchorPoint;
        var workArea = OmniWindowPlacement.GetWorkAreaAt(anchorQueryPoint);
        var maxPopupWidth = MathF.Max(1f, MathF.Floor(workArea.Size.X - OmniTheme.Scale(16f)));
        var popupWidth = MathF.Min(maxPopupWidth, desiredContentWidth + popupPadding.X * 2f);
        var estimatedHeight = dtrPopupLastSize.Y > 1f
            ? dtrPopupLastSize.Y
            : MathF.Ceiling(
                popupPadding.Y * 2f +
                ImGui.GetTextLineHeight() * 5f +
                ImGui.GetFrameHeight() * 5f +
                ImGui.GetStyle().ItemSpacing.Y * 8f +
                OmniTheme.Scale(20f));
        var popupSize = new Vector2(popupWidth, MathF.Min(estimatedHeight, MathF.Max(1f, workArea.Size.Y)));
        var popupPos = ComputePopupPosition(
            dtrPopupAnchorMin,
            dtrPopupAnchorMax,
            dtrPopupHasAnchorRect,
            dtrPopupAnchorPoint,
            popupSize,
            workArea.Position,
            workArea.Size,
            OmniTheme.Scale(6f));

        if (!OmniWindowPlacement.IsMultiMonitorActive)
        {
            ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        }

        ImGui.SetNextWindowPos(popupPos, ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(popupWidth, 0f), ImGuiCond.Always);
        OmniControls.SetNextAutoResizeWindowSizeConstraints(
            new Vector2(popupWidth, 0f),
            new Vector2(popupWidth, MathF.Max(1f, workArea.Size.Y)));
        if (dtrPopupOpenedThisFrame)
        {
            ImGui.SetNextWindowFocus();
        }

        using var windowPadding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, popupPadding)
            .Push(ImGuiStyleVar.WindowBorderSize, 0f);
        using var windowBg = ImRaii.PushColor(ImGuiCol.WindowBg, Vector4.Zero);
        using var appearance = OmniWindowAppearance.BeginScope();

        const ImGuiWindowFlags POPUP_FLAGS =
            ImGuiWindowFlags.NoTitleBar |
            ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoResize |
            ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.AlwaysAutoResize |
            ImGuiWindowFlags.AlwaysUseWindowPadding;

        try
        {
            if (!ImGui.Begin(DTR_POPUP_WINDOW_ID, POPUP_FLAGS))
            {
                return;
            }

            dtrPopupLastSize = ImGui.GetWindowSize();
            DrawDtrPopupBackground();

            var hasFocus = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
            var isHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows);
            var anyItemActive = ImGui.IsAnyItemActive();

            if (OmniWindowChrome.ShouldCloseOnEscape())
            {
                CloseDtrPopup();
                return;
            }

            // 延迟到控件绘制后关闭，确保 Ctrl+点击滑条输入并点击外部失焦时仍能提交并保存数值。
            var closeOnBlur = !dtrPopupOpenedThisFrame && !hasFocus && !isHovered && !anyItemActive && !IsMouseHoveringDtrAnchor();

            var contentWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);

            var rowStartX = ImGui.GetCursorPosX();
            var titleWidth = OmniTextMeasurements.Measure(Title).X;
            var fpsTextWidth = OmniTextMeasurements.Measure(currentFPSText).X;
            ImGui.TextUnformatted(Title);
            ImGui.SameLine(MathF.Max(rowStartX + titleWidth + headerGap, rowStartX + contentWidth - fpsTextWidth));
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.ControlAccent))
            {
                ImGui.TextUnformatted(currentFPSText);
            }

            DrawDtrPopupDivider(contentWidth);

            ImGui.TextDisabled(modeSectionLabel);
            DrawDtrModeRadio(PowerSaveMode.Disable3DRender, "Mode.Disable3DRender", helpSpacing);
            DrawDtrModeRadio(PowerSaveMode.FrameLimitOnly, "Mode.FrameLimitOnly", helpSpacing);

            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + OmniTheme.Scale(4f));

            ImGui.TextUnformatted(fgFPSLabel);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("ForegroundTargetFPS.Help"), referenceText: fgFPSLabel);

            if (DrawForegroundTargetFPSSlider("##bgPowerSaverDtrForegroundTargetFPS", contentWidth))
            {
                SaveHostConfig?.Invoke();
            }

            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + OmniTheme.Scale(2f));

            ImGui.TextUnformatted(fpsLabel);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("TargetFPS.Help"), referenceText: fpsLabel);

            var targetFPS = config.ResolveTargetFPS();
            if (OmniControls.SliderInt("##bgPowerSaverDtrTargetFPS", ref targetFPS, MIN_TARGET_FPS, MAX_TARGET_FPS, "%d FPS", contentWidth))
            {
                ApplyTargetFPS(targetFPS);
            }

            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                SaveHostConfig?.Invoke();
            }

            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + OmniTheme.Scale(2f));

            ImGui.TextUnformatted(delayLabel);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("BackgroundDelay.Help"), referenceText: delayLabel);

            if (DrawBackgroundDelaySlider("##bgPowerSaverDtrBackgroundDelay", contentWidth))
            {
                SaveHostConfig?.Invoke();
            }

            if (closeOnBlur)
            {
                dtrPopupClosedByFocusLossFrame = ImGui.GetFrameCount();
                CloseDtrPopup();
            }
        }
        finally
        {
            ImGui.End();
            dtrPopupOpenedThisFrame = false;
        }
    }

    private static void DrawDtrPopupBackground()
    {
        var inset = OmniTheme.ChromeFrameInset();
        var position = ImGui.GetWindowPos() + new Vector2(inset);
        var size = ImGui.GetWindowSize() - new Vector2(inset * 2f);
        var drawList = ImGui.GetWindowDrawList();
        var radius = OmniTheme.Scale(OmniTheme.Tokens.BorderRadius);
        if (OmniTheme.UsesMaterial)
        {
            OmniControls.DrawGlassSurface(drawList, position, size, OmniTheme.Tokens.Background, radius);
        }

        // 不使用 DrawWindowBackground，避免在非标题栏弹出层中额外绘出占位标题线。
        OmniControls.DrawPanelBackground(position, size, OmniTheme.Tokens.Surface);
    }

    private static void DrawDtrPopupDivider(float contentWidth)
    {
        var halfGap = OmniTheme.Scale(6f);
        var spacingY = ImGui.GetStyle().ItemSpacing.Y;
        var linePos = ImGui.GetCursorScreenPos() + new Vector2(0f, halfGap - spacingY);
        ImGui.GetWindowDrawList().AddLine(
            linePos,
            linePos + new Vector2(contentWidth, 0f),
            OmniTheme.Color(OmniTheme.Tokens.Border),
            OmniTheme.BorderThickness());
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - spacingY + halfGap * 2f);
    }

    private void DrawDtrModeRadio
    (
        PowerSaveMode mode,
        string        key,
        float         helpSpacing
    )
    {
        var label = Text(key);
        using (ImRaii.Group())
        {
            if (OmniControls.RadioButton($"{label}##bgPowerSaverDtrMode_{mode}", config.Mode == mode) &&
                ApplyMode(mode))
            {
                SaveHostConfig?.Invoke();
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text($"{key}.Help"), referenceText: label);
        }
    }

    private static string GetModeLocalizationKey(PowerSaveMode mode) => mode switch
    {
        PowerSaveMode.FrameLimitOnly => "Mode.FrameLimitOnly",
        _                            => "Mode.Disable3DRender"
    };

    private static int ReadCurrentFPS()
    {
        var framework = ClientFramework.Instance();
        return framework == null ? 0 : ResolveDisplayFPS(framework->FrameRate, FrameOptimization.ActiveFrameMultiplier);
    }

    internal static int ResolveDisplayFPS
    (
        float rawFrameRate,
        int   frameMultiplier = 1
    ) => !float.IsFinite(rawFrameRate) || rawFrameRate <= 0f
        ? 0
        : Math.Clamp((int)MathF.Round(rawFrameRate * Math.Max(1, frameMultiplier)), 0, MAX_DISPLAY_FPS);

    internal static string FormatDtrFPSText(int fps) =>
        $"{Math.Clamp(fps, 0, MAX_DISPLAY_FPS)} FPS";

    internal static Vector2 ComputePopupPosition
    (
        Vector2 anchorMin,
        Vector2 anchorMax,
        bool    hasAnchorRect,
        Vector2 anchorPoint,
        Vector2 popupSize,
        Vector2 workPos,
        Vector2 workSize,
        float   gap
    )
    {
        var maxX = MathF.Max(workPos.X, workPos.X + workSize.X - popupSize.X);
        var maxY = MathF.Max(workPos.Y, workPos.Y + workSize.Y - popupSize.Y);

        var centerX = hasAnchorRect ? (anchorMin.X + anchorMax.X) * 0.5f : anchorPoint.X;
        var preferredX = centerX - popupSize.X * 0.5f;

        var belowY = (hasAnchorRect ? anchorMax.Y : anchorPoint.Y) + gap;
        var aboveY = (hasAnchorRect ? anchorMin.Y : anchorPoint.Y) - gap - popupSize.Y;
        var preferredY = belowY + popupSize.Y <= workPos.Y + workSize.Y || aboveY < workPos.Y
            ? belowY
            : aboveY;

        return new Vector2(
            Math.Clamp(MathF.Floor(preferredX), workPos.X, maxX),
            Math.Clamp(MathF.Floor(preferredY), workPos.Y, maxY));
    }

    private static bool IsFiniteVector(Vector2 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y);

    private static bool IsPointInsideRect
    (
        Vector2 point,
        Vector2 min,
        Vector2 max
    ) =>
        point.X >= min.X && point.X <= max.X &&
        point.Y >= min.Y && point.Y <= max.Y;

    #region 常量

    private const string DTR_ENTRY_TITLE        = "OmniToolbox-BackgroundPowerSaver";
    private const string DTR_POPUP_WINDOW_ID    = "###OmniBackgroundPowerSaverDtrPopup";
    private const long   DTR_UPDATE_INTERVAL_MS = 500L;
    private const int    MAX_DISPLAY_FPS        = 9999;

    #endregion
}
