using System.Globalization;
using Dalamud.Game.Gui.Dtr;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;
using ClientFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class BackgroundPowerSaver
{
    private IDtrBarEntry? dtrEntry;
    private bool?         lastDtrShown;
    private string        lastDisplayedDtrText = string.Empty;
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
        lastDisplayedDtrText = string.Empty;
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
        var nativeFPS = ReadNativeFPS();
        var multiplier = FrameOptimization.ActiveFrameMultiplier;
        var pipeline = FrameOptimization.CurrentTelemetry;
        var text = multiplier > 1 && pipeline is { HasMeasuredPresentStats: true, MeasuredPresentedFPS: > 0.5f }
            ? FormatDtrFPSText(
                (int)MathF.Round(pipeline.MeasuredNativeFPS > 0.5f ? pipeline.MeasuredNativeFPS : nativeFPS),
                multiplier,
                (int)MathF.Round(pipeline.MeasuredPresentedFPS))
            : FormatDtrFPSText(nativeFPS, multiplier);
        if (!force && string.Equals(text, lastDisplayedDtrText, StringComparison.Ordinal))
        {
            return;
        }

        lastDisplayedDtrText = text;
        dtrEntry.Text        = text;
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
        if (!IsEnabled || Activation.IsStopping || !config.ShowDtrBar)
        {
            return;
        }

        if (interaction.ClickType == MouseClickType.Right)
        {
            config.ShowMicroHud = !config.ShowMicroHud;
            if (config.ShowMicroHud && telemetry is { } sampler)
            {
                sampler.RefreshIfNeeded(
                    Environment.TickCount64,
                    true,
                    FrameOptimization.ActiveFrameMultiplier,
                    Activation);
            }

            SaveHostConfig?.Invoke();
            return;
        }

        if (interaction.ClickType != MouseClickType.Left)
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
        telemetry?.RefreshIfNeeded(
            Environment.TickCount64,
            true,
            FrameOptimization.ActiveFrameMultiplier,
            Activation);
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

        var tokens = OmniTheme.Tokens;
        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();
        var popupPadding = OmniTheme.PopupPadding();
        var columnGap = OmniTheme.Scale(10f);
        var cardPadX = OmniTheme.Scale(11f);
        var cardPadY = OmniTheme.Scale(9f);

        var stats = telemetry?.LatestFrameStats ?? default;
        var hw = telemetry?.LatestHardware ?? default;
        var pipeline = FrameOptimization.CurrentTelemetry;

        var disable3DLabel = Text("Mode.Disable3DRender");
        var frameLimitLabel = Text("Mode.FrameLimitOnly");
        var fgFPSLabel = Text("ForegroundTargetFPS");
        var fpsLabel = Text("TargetFPS");
        var delayLabel = Text("BackgroundDelay");
        var lockHudLabel = Text("LockMicroHud");

        var rightInnerWidth = MathF.Ceiling(MathF.Max(
            OmniTheme.Scale(210f),
            MathF.Max(
                MathF.Max(
                    OmniControls.MeasureCheckbox(disable3DLabel).X + helpSpacing + helpSize.X,
                    OmniControls.MeasureCheckbox(frameLimitLabel).X + helpSpacing + helpSize.X),
                MathF.Max(
                    OmniControls.MeasureCheckbox(lockHudLabel).X + helpSpacing + helpSize.X,
                    MathF.Max(
                        OmniTextMeasurements.Measure(fgFPSLabel).X + helpSpacing + helpSize.X,
                        MathF.Max(
                            OmniTextMeasurements.Measure(fpsLabel).X + helpSpacing + helpSize.X,
                            OmniTextMeasurements.Measure(delayLabel).X + helpSpacing + helpSize.X))))));

        var leftInnerWidth = MathF.Ceiling(MathF.Max(
            OmniTheme.Scale(272f),
            MeasureTelemetryCardMinWidth(in stats, in hw, pipeline)));

        var leftCardWidth = leftInnerWidth + cardPadX * 2f;
        var rightCardWidth = rightInnerWidth + cardPadX * 2f;
        var desiredContentWidth = leftCardWidth + columnGap + rightCardWidth;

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
                ImGui.GetTextLineHeight() * 14f +
                ImGui.GetStyle().ItemSpacing.Y * 14f +
                OmniTheme.Scale(42f));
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
            DrawDtrPopupHeader(contentWidth, in stats, in hw, pipeline, in tokens);
            DrawDtrPopupDivider(contentWidth);

            // 若窄屏幕放不下双栏，按比例收敛两栏宽度确保不溢出窗口边界。
            var actualLeftCardWidth = leftCardWidth;
            var actualRightCardWidth = rightCardWidth;
            if (actualLeftCardWidth + columnGap + actualRightCardWidth > contentWidth)
            {
                var usable = MathF.Max(1f, contentWidth - columnGap);
                var ratio = leftCardWidth / MathF.Max(1f, leftCardWidth + rightCardWidth);
                actualLeftCardWidth  = MathF.Floor(usable * ratio);
                actualRightCardWidth = MathF.Max(1f, usable - actualLeftCardWidth);
            }

            var cardsOrigin = ImGui.GetCursorScreenPos();
            var drawList = ImGui.GetWindowDrawList();
            drawList.ChannelsSplit(2);
            drawList.ChannelsSetCurrent(1);

            // 左栏：完整性能与硬件遥测
            var leftContentPos = cardsOrigin + new Vector2(cardPadX, cardPadY);
            var leftBottomY = DrawTelemetryColumn(
                leftContentPos,
                MathF.Max(1f, actualLeftCardWidth - cardPadX * 2f),
                in stats,
                in hw,
                pipeline,
                in tokens);

            // 右栏：后台省电快控与微 HUD 穿透锁
            var rightCardX = cardsOrigin.X + actualLeftCardWidth + columnGap;
            var rightContentPos = new Vector2(rightCardX + cardPadX, cardsOrigin.Y + cardPadY);
            var rightBottomY = DrawPowerSaverControlColumn(
                rightContentPos,
                MathF.Max(1f, actualRightCardWidth - cardPadX * 2f),
                helpSpacing);

            var cardHeight = MathF.Ceiling(MathF.Max(leftBottomY, rightBottomY) - cardsOrigin.Y + cardPadY);

            drawList.ChannelsSetCurrent(0);
            DrawInsetCardSurface(drawList, cardsOrigin, new Vector2(actualLeftCardWidth, cardHeight), in tokens);
            DrawInsetCardSurface(drawList, new Vector2(rightCardX, cardsOrigin.Y), new Vector2(actualRightCardWidth, cardHeight), in tokens);
            drawList.ChannelsMerge();

            ImGui.SetCursorScreenPos(cardsOrigin);
            ImGui.Dummy(new Vector2(contentWidth, cardHeight));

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

    private void DrawDtrPopupHeader
    (
        float                                     contentWidth,
        in FrameStatsSnapshot                     stats,
        in HardwareTelemetrySnapshot              hw,
        FrameOptimization.PipelineTelemetrySnapshot? pipeline,
        in ThemeTokens                            tokens
    )
    {
        var drawList = ImGui.GetWindowDrawList();
        var startScreen = ImGui.GetCursorScreenPos();
        var lineHeight = ImGui.GetTextLineHeight();
        var chipPadX = OmniTheme.Scale(7f);
        var chipPadY = OmniTheme.Scale(2f);
        var chipGap = OmniTheme.Scale(6f);
        var chipRadius = OmniTheme.Scale(MathF.Min(tokens.ButtonRadius, 5f));
        var rowHeight = MathF.Max(lineHeight, lineHeight + chipPadY * 2f);

        var syncBadgeText = FormatRefreshBadge(pipeline);
        var syncBadgeWidth = syncBadgeText.Length > 0
            ? OmniTextMeasurements.Measure(syncBadgeText).X + chipPadX * 2f
            : 0f;
        var rightEdge = startScreen.X + contentWidth;
        var leftLimit = syncBadgeWidth > 0f ? rightEdge - syncBadgeWidth - chipGap : rightEdge;

        var titleText = Text("Telemetry.PopupTitle");
        var titleSize = OmniTextMeasurements.Measure(titleText);
        var cursorX = startScreen.X;
        var textY = startScreen.Y + (rowHeight - lineHeight) * 0.5f;
        drawList.AddText(new Vector2(cursorX, textY), OmniTheme.Color(tokens.Text), titleText);
        cursorX += titleSize.X + chipGap * 1.3f;

        if (stats.FrameMultiplier > 1)
        {
            var fgName = pipeline is { FrameGenLabel.Length: > 0 } ? pipeline.FrameGenLabel : "FG";
            var fgBadge = $"{fgName} ×{stats.FrameMultiplier}";
            var fgColor = pipeline is { FrameGenKeepingUp: false } ? tokens.Warning : tokens.Success;
            var fgFill = fgColor with { W = OmniTheme.UsesDarkPalette ? 0.14f : 0.18f };
            var fgBorder = fgColor with { W = 0.42f };
            cursorX = TryDrawHeaderChip(
                drawList,
                fgBadge,
                cursorX,
                startScreen.Y,
                rowHeight,
                chipPadX,
                chipRadius,
                leftLimit,
                fgFill,
                fgBorder,
                fgColor) + chipGap;
        }

        var gpuName = !string.IsNullOrEmpty(pipeline?.GPUName) ? pipeline.GPUName : hw.GPUName;
        var shortGpu = FormatShortGPUName(gpuName);
        if (shortGpu.Length > 0)
        {
            _ = TryDrawHeaderChip(
                drawList,
                shortGpu,
                cursorX,
                startScreen.Y,
                rowHeight,
                chipPadX,
                chipRadius,
                leftLimit,
                OmniTheme.InputBackground,
                tokens.Border,
                tokens.Text with { W = 0.82f });
        }

        if (syncBadgeText.Length > 0)
        {
            var syncX = rightEdge - syncBadgeWidth;
            DrawHeaderChipUnchecked(
                drawList,
                syncBadgeText,
                syncX,
                startScreen.Y,
                syncBadgeWidth,
                rowHeight,
                chipPadX,
                chipRadius,
                OmniTheme.InputBackground,
                tokens.Border,
                tokens.Text with { W = 0.82f });
        }

        ImGui.Dummy(new Vector2(contentWidth, rowHeight));
    }

    private float DrawTelemetryColumn
    (
        Vector2                                   origin,
        float                                     width,
        in FrameStatsSnapshot                     stats,
        in HardwareTelemetrySnapshot              hw,
        FrameOptimization.PipelineTelemetrySnapshot? pipeline,
        in ThemeTokens                            tokens
    )
    {
        var drawList = ImGui.GetWindowDrawList();
        var mutedColor = tokens.Text with { W = 0.58f };
        var valueColor = tokens.Text;
        var accentValue = OmniTheme.ControlAccent;
        var lineHeight = ImGui.GetTextLineHeight();
        var rowStep = lineHeight + OmniTheme.Scale(3.5f);
        var sectionGap = OmniTheme.Scale(5f);
        var y = origin.Y;

        // 1. 帧率与帧时间
        var hasMeasuredFG = stats.FrameMultiplier > 1 &&
            pipeline is { HasMeasuredPresentStats: true, MeasuredPresentedFPS: > 0.5f };
        if (stats.FrameMultiplier > 1)
        {
            var dispNative = hasMeasuredFG && pipeline!.MeasuredNativeFPS > 0.5f ? pipeline.MeasuredNativeFPS : stats.NativeFPS;
            var dispPresented = hasMeasuredFG ? pipeline!.MeasuredPresentedFPS : stats.PresentedFPS;
            var dispGen = hasMeasuredFG ? pipeline!.MeasuredGeneratedPerSec : stats.GeneratedPerSecond;
            var nativeVal = dispNative > 0.5f ? $"{dispNative:0}" : "-";
            var presentedVal = dispPresented > 0.5f ? $"{dispPresented:0} FPS" : "-";
            var genSuffix = dispGen > 0.5f ? $" (+{dispGen:0}/s)" : string.Empty;
            DrawTelemetrySegmentsRow(
                drawList,
                origin.X,
                y,
                width,
                Text("Telemetry.NativeAndFrameGen"),
                mutedColor,
                [
                    (nativeVal, tokens.Success),
                    (" → ", mutedColor),
                    (presentedVal, accentValue),
                    (genSuffix, mutedColor)
                ]);
        }
        else
        {
            var fpsVal = stats.NativeFPS > 0.5f ? $"{stats.NativeFPS:0} FPS" : $"{ReadNativeFPS()} FPS";
            DrawTelemetryRow(drawList, origin.X, y, width, Text("Telemetry.NativeFPS"), mutedColor, fpsVal, tokens.Success);
        }

        y += rowStep;

        var useMeasuredFrameTime = hasMeasuredFG && pipeline!.PresentedP50MS > 0.01f;
        var frameTimeText = useMeasuredFrameTime
            ? $"{pipeline!.PresentedP50MS:0.0} / {OmniNumberFormatter.FormatMilliseconds(pipeline.PresentedP99MS, "0.0")}"
            : stats.AverageFrameTimeMS > 0.01f
                ? stats.HasLows
                    ? $"{stats.FrameTimeP50MS:0.0} / {OmniNumberFormatter.FormatMilliseconds(stats.FrameTimeP99MS, "0.0")}"
                    : OmniNumberFormatter.FormatMilliseconds(stats.AverageFrameTimeMS, "0.0")
                : "-";
        DrawTelemetryRow(drawList, origin.X, y, width, Text("Telemetry.FrameTime"), mutedColor, frameTimeText, valueColor);
        y += rowStep;

        var lowsText = stats.HasLows
            ? $"{stats.OnePercentLowFPS:0} / {stats.PointOnePercentLowFPS:0} FPS"
            : "-";
        DrawTelemetryRow(drawList, origin.X, y, width, Text("Telemetry.Lows"), mutedColor, lowsText, valueColor);
        y += rowStep;

        var longestText = stats.HasLows
            ? $"{OmniNumberFormatter.FormatMilliseconds(stats.LongestMS, "0.0")} ({stats.LongestFPS:0} FPS)"
            : "-";
        var longestWarn = stats.HasLows && stats.LongestMS > MathF.Max(40f, stats.FrameTimeP50MS * 2f);
        DrawTelemetryRow(
            drawList,
            origin.X,
            y,
            width,
            Text("Telemetry.LongestFrame"),
            mutedColor,
            longestText,
            longestWarn ? tokens.Warning : valueColor);
        y += rowStep;

        // 2. 渲染与同步管线
        y = DrawInsetDivider(drawList, origin.X, y, width, sectionGap, in tokens);

        var hasUpscaler = pipeline is { OutputHeight: > 0U, RenderHeight: > 0U };
        string resLabel;
        string resValue;
        if (hasUpscaler)
        {
            resLabel = Text("Telemetry.UpscalerResolution");
            resValue = $"{pipeline!.RenderWidth}×{pipeline.RenderHeight} → {pipeline.OutputWidth}×{pipeline.OutputHeight}";
        }
        else
        {
            resLabel = Text("Telemetry.NativeResolution");
            resValue = hw.OutputWidth > 0U && hw.OutputHeight > 0U
                ? $"{hw.OutputWidth}×{hw.OutputHeight} {Text("Telemetry.NativeTag")}"
                : "-";
        }

        DrawTelemetryRow(drawList, origin.X, y, width, resLabel, mutedColor, resValue, valueColor);
        y += rowStep;

        var latencySyncText = FormatLatencyAndCapSummary(pipeline);
        DrawTelemetryRow(drawList, origin.X, y, width, Text("Telemetry.LatencyAndSync"), mutedColor, latencySyncText, valueColor);
        y += rowStep;

        // 3. 硬件负载与显存
        y = DrawInsetDivider(drawList, origin.X, y, width, sectionGap, in tokens);

        var gpuLabel = hw.HasGPUTemperature ? Text("Telemetry.Gpu3DAndTemp") : Text("Telemetry.Gpu3D");
        var gpuValue = hw.HasGPUUtilization
            ? hw.HasGPUTemperature
                ? $"{hw.GPUUtilizationPercent:0}% · {hw.GPUTemperatureC}°C"
                : $"{hw.GPUUtilizationPercent:0}%"
            : "-";
        DrawTelemetryRow(drawList, origin.X, y, width, gpuLabel, mutedColor, gpuValue, valueColor);
        y += rowStep;

        if (hw.HasCPU)
        {
            var cpuPrefix = $"{hw.ProcessCPUPercent:0}% ({Text("Telemetry.PcTotal")} {hw.TotalCPUPercent:0}%)";
            if (hw.HasBusiestThread)
            {
                var threadColor = hw.BusiestThreadPercent >= BUSIEST_THREAD_WARN_PCT ? tokens.Warning : valueColor;
                DrawTelemetrySegmentsRow(
                    drawList,
                    origin.X,
                    y,
                    width,
                    Text("Telemetry.CpuAndThread"),
                    mutedColor,
                    [
                        (cpuPrefix, valueColor),
                        (" · ", mutedColor),
                        ($"{hw.BusiestThreadPercent:0}%", threadColor)
                    ]);
            }
            else
            {
                DrawTelemetryRow(drawList, origin.X, y, width, Text("Telemetry.CpuAndThread"), mutedColor, cpuPrefix, valueColor);
            }
        }
        else
        {
            DrawTelemetryRow(drawList, origin.X, y, width, Text("Telemetry.CpuAndThread"), mutedColor, "-", mutedColor);
        }

        y += rowStep;

        var ramText = hw.HasRAM
            ? $"{FormatGB(hw.ProcessWorkingSetBytes)} · {FormatGB(hw.ManagedHeapBytes)}"
            : "-";
        DrawTelemetryRow(drawList, origin.X, y, width, Text("Telemetry.Ram"), mutedColor, ramText, valueColor);
        y += rowStep;

        var vramOverBudget = hw.HasVRAM && hw.LocalVRAMBudgetBytes > 0UL && hw.LocalVRAMUsageBytes > hw.LocalVRAMBudgetBytes;
        var vramText = hw.HasVRAM
            ? hw.LocalVRAMBudgetBytes > 0UL
                ? $"{FormatGB(hw.LocalVRAMUsageBytes)} / {FormatGB(hw.LocalVRAMBudgetBytes)}"
                : FormatGB(hw.LocalVRAMUsageBytes)
            : "-";
        DrawTelemetryRow(
            drawList,
            origin.X,
            y,
            width,
            Text("Telemetry.VramBudget"),
            mutedColor,
            vramText,
            vramOverBudget ? tokens.Error : valueColor);
        y += lineHeight + OmniTheme.Scale(4f);

        // DXGI 显存分段条（本地 + 共享 + 预算刻度线）
        var barHeight = OmniTheme.Scale(5f);
        DrawVramBudgetBar(drawList, new Vector2(origin.X, y), width, barHeight, in hw, in tokens);
        y += barHeight + OmniTheme.Scale(6f);

        var sharedOver = hw.HasVRAM && hw.SharedVRAMBudgetBytes > 0UL && hw.SharedVRAMUsageBytes > hw.SharedVRAMBudgetBytes;
        var sharedText = hw.HasVRAM
            ? hw.SharedVRAMBudgetBytes > 0UL
                ? $"{FormatGB(hw.SharedVRAMUsageBytes)} / {FormatGB(hw.SharedVRAMBudgetBytes)}"
                : FormatGB(hw.SharedVRAMUsageBytes)
            : "-";
        DrawTelemetryRow(
            drawList,
            origin.X,
            y,
            width,
            Text("Telemetry.SharedVram"),
            mutedColor,
            sharedText,
            sharedOver ? tokens.Warning : valueColor);
        y += lineHeight;

        return y;
    }

    private float DrawPowerSaverControlColumn
    (
        Vector2 origin,
        float   width,
        float   helpSpacing
    )
    {
        var savedCursor = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(origin);
        using (ImRaii.Group())
        {
            ImGui.TextDisabled(Text("ModeSection"));
            DrawDtrModeRadio(PowerSaveMode.Disable3DRender, "Mode.Disable3DRender", helpSpacing);
            DrawDtrModeRadio(PowerSaveMode.FrameLimitOnly, "Mode.FrameLimitOnly", helpSpacing);

            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + OmniTheme.Scale(4f));

            var fgFPSLabel = Text("ForegroundTargetFPS");
            ImGui.TextUnformatted(fgFPSLabel);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("ForegroundTargetFPS.Help"), referenceText: fgFPSLabel);
            if (DrawForegroundTargetFPSSlider("##bgPowerSaverDtrForegroundTargetFPS", width))
            {
                SaveHostConfig?.Invoke();
            }

            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + OmniTheme.Scale(2f));

            var fpsLabel = Text("TargetFPS");
            ImGui.TextUnformatted(fpsLabel);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("TargetFPS.Help"), referenceText: fpsLabel);
            var targetFPS = config.ResolveTargetFPS();
            if (OmniControls.SliderInt("##bgPowerSaverDtrTargetFPS", ref targetFPS, MIN_TARGET_FPS, MAX_TARGET_FPS, "%d FPS", width))
            {
                ApplyTargetFPS(targetFPS);
            }

            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                SaveHostConfig?.Invoke();
            }

            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + OmniTheme.Scale(2f));

            var delayLabel = Text("BackgroundDelay");
            ImGui.TextUnformatted(delayLabel);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("BackgroundDelay.Help"), referenceText: delayLabel);
            if (DrawBackgroundDelaySlider("##bgPowerSaverDtrBackgroundDelay", width))
            {
                SaveHostConfig?.Invoke();
            }

            // 仅保留微 HUD 锁定穿透项；显隐由右键 DTR 切换并在悬停提示中说明。
            var divY = ImGui.GetCursorScreenPos().Y + OmniTheme.Scale(4f);
            ImGui.GetWindowDrawList().AddLine(
                new Vector2(origin.X, divY),
                new Vector2(origin.X + width, divY),
                OmniTheme.Color(OmniTheme.Tokens.Border),
                OmniTheme.BorderThickness());
            ImGui.SetCursorScreenPos(new Vector2(origin.X, divY + OmniTheme.Scale(7f)));

            var lockHudLabel = Text("LockMicroHud");
            if (OmniControls.Checkbox($"{lockHudLabel}##bgPowerSaverDtrLockMicroHud", ref config.LockMicroHud))
            {
                SaveHostConfig?.Invoke();
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("LockMicroHud.Help"), referenceText: lockHudLabel);
        }

        var bottomY = ImGui.GetItemRectMax().Y;
        ImGui.SetCursorScreenPos(savedCursor);
        return bottomY;
    }

    private float MeasureTelemetryCardMinWidth
    (
        in FrameStatsSnapshot                     stats,
        in HardwareTelemetrySnapshot              hw,
        FrameOptimization.PipelineTelemetrySnapshot? pipeline
    )
    {
        var gap = OmniTheme.Scale(14f);
        var minW = 0f;

        void Consider(string label, string sampleValue) =>
            minW = MathF.Max(minW, OmniTextMeasurements.Measure(label).X + gap + OmniTextMeasurements.Measure(sampleValue).X);

        Consider(Text("Telemetry.NativeAndFrameGen"), "144 → 432 FPS (+288/s)");
        Consider(Text("Telemetry.LongestFrame"), $"{OmniNumberFormatter.FormatMilliseconds(52.6f, "0.0")} (19 FPS)");
        Consider(Text("Telemetry.UpscalerResolution"), "2560×1440 → 3840×2160");
        Consider(Text("Telemetry.LatencyAndSync"), FormatLatencyAndCapSummary(pipeline));
        Consider(Text("Telemetry.CpuAndThread"), $"100% ({Text("Telemetry.PcTotal")} 100%) · 100%");
        Consider(Text("Telemetry.Ram"), "16.0 GB · 1.5 GB");
        Consider(Text("Telemetry.VramBudget"), "16.0 GB / 24.0 GB");
        if (hw.HasGPUTemperature)
        {
            Consider(Text("Telemetry.Gpu3DAndTemp"), "100% · 85°C");
        }

        if (stats.FrameMultiplier > 1)
        {
            Consider(Text("Telemetry.FrameTime"), $"19.9 / {OmniNumberFormatter.FormatMilliseconds(23.4f, "0.0")}");
        }

        return minW;
    }

    private string FormatRefreshBadge(FrameOptimization.PipelineTelemetrySnapshot? pipeline)
    {
        var hz = pipeline is { RefreshHz: >= 24.0 } ? pipeline.RefreshHz : GetMonitorRefreshHz();
        var hzText = hz > 0.0 ? $"{Math.Round(hz):0} Hz" : string.Empty;
        if (hzText.Length == 0 || pipeline is null)
        {
            return hzText;
        }

        return pipeline.SyncKind switch
        {
            FrameOptimization.TelemetrySyncKind.GSync        => $"{hzText} G-Sync",
            FrameOptimization.TelemetrySyncKind.FreeSync     => $"{hzText} FreeSync",
            FrameOptimization.TelemetrySyncKind.AdaptiveSync => $"{hzText} VRR",
            FrameOptimization.TelemetrySyncKind.RefreshLock  => $"{hzText} {Text("Telemetry.SyncRefreshLock")}",
            _                                                => hzText
        };
    }

    private string FormatLatencyAndCapSummary(FrameOptimization.PipelineTelemetrySnapshot? pipeline)
    {
        var latency = FormatLatencyShort(pipeline);
        var cap = pipeline is { CapShownFPS: > 0f }
            ? string.Format(CultureInfo.CurrentCulture, Text("Telemetry.CapFormat"), pipeline.CapShownFPS)
            : config.ResolveEffectiveForegroundFPS(GetMonitorRefreshHz()) is > 0 and var fgCap
                ? string.Format(CultureInfo.CurrentCulture, Text("Telemetry.CapFormat"), fgCap)
                : Text("Telemetry.CapUnlimited");

        return $"{latency} · {cap}";
    }

    private string FormatLatencyShort(FrameOptimization.PipelineTelemetrySnapshot? pipeline) => pipeline?.LatencyKind switch
    {
        FrameOptimization.TelemetryLatencyKind.ReflexBoost => "Reflex Boost",
        FrameOptimization.TelemetryLatencyKind.ReflexOn    => "Reflex",
        FrameOptimization.TelemetryLatencyKind.AntiLag2    => Text("Telemetry.LatencyAntiLag"),
        FrameOptimization.TelemetryLatencyKind.GenericCap  => Text("Telemetry.LatencyGeneric"),
        _                                                  => Text("Telemetry.LatencyOff")
    };

    private static void DrawInsetCardSurface
    (
        ImDrawListPtr  drawList,
        Vector2        pos,
        Vector2        size,
        in ThemeTokens tokens
    )
    {
        var radius = OmniTheme.Scale(MathF.Max(4f, tokens.BorderRadius - 2f));
        var fill = OmniTheme.IsGlass
            ? tokens.Background with { W = MathF.Min(0.45f, tokens.Background.W) }
            : OmniTheme.UsesDarkPalette
                ? Vector4.Lerp(tokens.Background, tokens.Surface, 0.72f) with { W = 1f }
                : Vector4.Lerp(tokens.Background, tokens.Surface, 0.55f) with { W = 1f };

        drawList.AddRectFilled(pos, pos + size, OmniTheme.Color(fill), radius, ImDrawFlags.RoundCornersAll);
        drawList.AddRect(pos, pos + size, OmniTheme.Color(tokens.Border), radius, ImDrawFlags.RoundCornersAll, OmniTheme.BorderThickness());
    }

    private static float DrawInsetDivider
    (
        ImDrawListPtr  drawList,
        float          x,
        float          y,
        float          width,
        float          gap,
        in ThemeTokens tokens
    )
    {
        var lineY = y + gap * 0.4f;
        drawList.AddLine(
            new Vector2(x, lineY),
            new Vector2(x + width, lineY),
            OmniTheme.Color(tokens.Border),
            OmniTheme.BorderThickness());
        return y + gap * 1.6f;
    }

    private static void DrawTelemetryRow
    (
        ImDrawListPtr drawList,
        float         x,
        float         y,
        float         width,
        string        label,
        Vector4       labelColor,
        string        value,
        Vector4       valueColor
    )
    {
        drawList.AddText(new Vector2(x, y), OmniTheme.Color(labelColor), label);
        var valWidth = OmniTextMeasurements.Measure(value).X;
        drawList.AddText(new Vector2(x + MathF.Max(0f, width - valWidth), y), OmniTheme.Color(valueColor), value);
    }

    private static void DrawTelemetrySegmentsRow
    (
        ImDrawListPtr                                 drawList,
        float                                         x,
        float                                         y,
        float                                         width,
        string                                        label,
        Vector4                                       labelColor,
        ReadOnlySpan<(string Text, Vector4 Color)>    segments
    )
    {
        drawList.AddText(new Vector2(x, y), OmniTheme.Color(labelColor), label);
        var totalValueWidth = 0f;
        for (var i = 0; i < segments.Length; i++)
        {
            if (segments[i].Text.Length > 0)
            {
                totalValueWidth += OmniTextMeasurements.Measure(segments[i].Text).X;
            }
        }

        var cursorX = x + MathF.Max(0f, width - totalValueWidth);
        for (var i = 0; i < segments.Length; i++)
        {
            if (segments[i].Text.Length == 0)
            {
                continue;
            }

            drawList.AddText(new Vector2(cursorX, y), OmniTheme.Color(segments[i].Color), segments[i].Text);
            cursorX += OmniTextMeasurements.Measure(segments[i].Text).X;
        }
    }

    private static void DrawVramBudgetBar
    (
        ImDrawListPtr                drawList,
        Vector2                      pos,
        float                        width,
        float                        height,
        in HardwareTelemetrySnapshot hw,
        in ThemeTokens               tokens
    )
    {
        var radius = height * 0.5f;
        var trackColor = OmniTheme.UsesDarkPalette
            ? tokens.Background with { W = 0.92f }
            : tokens.Border with { W = 0.25f };
        drawList.AddRectFilled(pos, pos + new Vector2(width, height), OmniTheme.Color(trackColor), radius, ImDrawFlags.RoundCornersAll);

        if (!hw.HasVRAM)
        {
            return;
        }

        var totalUsed = hw.LocalVRAMUsageBytes + hw.SharedVRAMUsageBytes;
        var scaleMax = Math.Max(1UL, Math.Max(hw.LocalVRAMBudgetBytes, totalUsed));
        // 若显存尚在预算内，预留 18% 空间让白色预算刻度线清晰可见。
        if (hw.LocalVRAMBudgetBytes > 0UL && scaleMax == hw.LocalVRAMBudgetBytes)
        {
            scaleMax = (ulong)(hw.LocalVRAMBudgetBytes * 1.18);
        }

        var localRatio = Math.Clamp((float)((double)hw.LocalVRAMUsageBytes / scaleMax), 0f, 1f);
        var sharedRatio = Math.Clamp((float)((double)hw.SharedVRAMUsageBytes / scaleMax), 0f, 1f - localRatio);
        var overBudget = hw.LocalVRAMBudgetBytes > 0UL && hw.LocalVRAMUsageBytes > hw.LocalVRAMBudgetBytes;

        var localWidth = width * localRatio;
        if (localWidth >= 1f)
        {
            var localColor = overBudget ? tokens.Error : tokens.Success;
            drawList.AddRectFilled(
                pos,
                pos + new Vector2(localWidth, height),
                OmniTheme.Color(localColor),
                radius,
                sharedRatio > 0.005f ? ImDrawFlags.RoundCornersLeft : ImDrawFlags.RoundCornersAll);
        }

        var sharedWidth = width * sharedRatio;
        if (sharedWidth >= 1f)
        {
            drawList.AddRectFilled(
                pos + new Vector2(localWidth, 0f),
                pos + new Vector2(MathF.Min(width, localWidth + sharedWidth), height),
                OmniTheme.Color(OmniTheme.ControlAccent),
                radius,
                localWidth >= 1f ? ImDrawFlags.RoundCornersRight : ImDrawFlags.RoundCornersAll);
        }

        if (hw.LocalVRAMBudgetBytes > 0UL)
        {
            var tickX = pos.X + width * Math.Clamp((float)((double)hw.LocalVRAMBudgetBytes / scaleMax), 0f, 1f);
            var tickExtend = OmniTheme.Scale(1.5f);
            drawList.AddLine(
                new Vector2(tickX, pos.Y - tickExtend),
                new Vector2(tickX, pos.Y + height + tickExtend),
                OmniTheme.Color(tokens.Text),
                MathF.Max(1.5f, OmniTheme.Scale(1.5f)));
        }
    }

    private static float TryDrawHeaderChip
    (
        ImDrawListPtr drawList,
        string        text,
        float         x,
        float         y,
        float         height,
        float         padX,
        float         radius,
        float         maxRightX,
        Vector4       fill,
        Vector4       border,
        Vector4       textColor
    )
    {
        var width = OmniTextMeasurements.Measure(text).X + padX * 2f;
        if (x + width > maxRightX)
        {
            return x;
        }

        DrawHeaderChipUnchecked(drawList, text, x, y, width, height, padX, radius, fill, border, textColor);
        return x + width;
    }

    private static void DrawHeaderChipUnchecked
    (
        ImDrawListPtr drawList,
        string        text,
        float         x,
        float         y,
        float         width,
        float         height,
        float         padX,
        float         radius,
        Vector4       fill,
        Vector4       border,
        Vector4       textColor
    )
    {
        var min = new Vector2(x, y);
        var max = new Vector2(x + width, y + height);
        drawList.AddRectFilled(min, max, OmniTheme.Color(fill), radius, ImDrawFlags.RoundCornersAll);
        drawList.AddRect(min, max, OmniTheme.Color(border), radius, ImDrawFlags.RoundCornersAll, OmniTheme.BorderThickness());
        var textY = y + (height - ImGui.GetTextLineHeight()) * 0.5f;
        drawList.AddText(new Vector2(x + padX, textY), OmniTheme.Color(textColor), text);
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

    private int ReadNativeFPS()
    {
        var sampled = telemetry?.ReadQuickNativeFPS() ?? 0;
        if (sampled > 0)
        {
            return Math.Clamp(sampled, 0, MAX_DISPLAY_FPS);
        }

        var framework = ClientFramework.Instance();
        return framework == null ? 0 : ResolveDisplayFPS(framework->FrameRate);
    }

    internal static int ResolveDisplayFPS
    (
        float rawFrameRate,
        int   frameMultiplier = 1
    ) => !float.IsFinite(rawFrameRate) || rawFrameRate <= 0f
        ? 0
        : Math.Clamp((int)MathF.Round(rawFrameRate * Math.Max(1, frameMultiplier)), 0, MAX_DISPLAY_FPS);

    internal static string FormatDtrFPSText
    (
        int nativeFPS,
        int frameMultiplier = 1,
        int measuredPresentedFPS = 0
    )
    {
        var safeNative = Math.Clamp(nativeFPS, 0, MAX_DISPLAY_FPS);
        var safeMult = Math.Max(1, frameMultiplier);
        if (safeMult > 1 && safeNative > 0)
        {
            var presented = measuredPresentedFPS > 0
                ? Math.Clamp(measuredPresentedFPS, 0, MAX_DISPLAY_FPS)
                : Math.Clamp(safeNative * safeMult, 0, MAX_DISPLAY_FPS);
            return $"{safeNative} ({presented}) FPS";
        }

        return $"{safeNative} FPS";
    }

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
