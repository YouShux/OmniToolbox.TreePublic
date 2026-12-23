using System.Diagnostics;
using Dalamud.Interface.ManagedFontAtlas;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;

namespace OmniToolbox.TreePublic;

public sealed partial class BackgroundPowerSaver
{
    private readonly float[]                    microHudGraphBuffer  = new float[GRAPH_CAPACITY];
    private readonly Vector2[]                  microHudLinePoints   = new Vector2[GRAPH_CAPACITY + 1];
    private readonly (string Text, Vector4 Color)[] microHudFooterParts = new (string, Vector4)[8];
    private Vector2                             microHudLastPosition = new(-1f, -1f);
    private bool                                microHudWasDragging;
    private float                               microHudSmoothTopMS;
    private long                                microHudLastDrawQPC;

    private void DrawMicroHud()
    {
        if (!IsEnabled || !config.ShowMicroHud)
        {
            microHudWasDragging = false;
            microHudSmoothTopMS = 0f;
            microHudLastDrawQPC = 0L;
            return;
        }

        var sampler = telemetry;
        if (sampler is null)
        {
            return;
        }

        using var placement = new OmniWindowPlacement.WindowScope(MICRO_HUD_WINDOW_ID);
        using var uiFont = Fonts.GetUIFont().Push();
        using var style = new OmniStyleScope();

        var nowQPC = Stopwatch.GetTimestamp();
        var drawDeltaSec = microHudLastDrawQPC != 0L && nowQPC > microHudLastDrawQPC
            ? (float)((nowQPC - microHudLastDrawQPC) / (double)Stopwatch.Frequency)
            : 0f;
        microHudLastDrawQPC = nowQPC;

        var stats = sampler.LatestFrameStats;
        var hw = sampler.LatestHardware;
        var pipeline = FrameOptimization.CurrentTelemetry;
        var sampleCount = sampler.CopyLiveGraph(
            microHudGraphBuffer,
            nowQPC,
            out var subBucketProgress,
            out var liveTipMS,
            out var livePeakMS);
        var baselineMedianMS = stats.GraphMedianMS > 0.1f ? stats.GraphMedianMS : stats.AverageFrameTimeMS;
        var targetTopMS = ComputeOscilloscopeTargetTopMS(baselineMedianMS, livePeakMS);
        microHudSmoothTopMS = sampleCount == 0
            ? targetTopMS
            : StepSmoothOscilloscopeTopMS(microHudSmoothTopMS, targetTopMS, drawDeltaSec);

        var hasFrameGen = stats.FrameMultiplier > 1;
        var padX = OmniTheme.Scale(13f);
        var padY = OmniTheme.Scale(10f);
        var rowGap = OmniTheme.Scale(4f);
        var chartGap = OmniTheme.Scale(6f);
        var chartHeight = OmniTheme.Scale(hasFrameGen ? 30f : 24f);
        var lineHeight = ImGui.GetTextLineHeight();
        var heroFontHandle = Fonts.GetUIFont(1.22f);
        var heroHeight = lineHeight * 1.22f;

        var topLeftWidth = MeasureMicroHudHeroWidth(in stats, hasFrameGen, heroFontHandle);
        var topRightText = BuildMicroHudTopRightText(in stats, hasFrameGen, pipeline, out var msText, out var p99Text);
        var topRowMinWidth = topLeftWidth + OmniTheme.Scale(18f) + OmniTextMeasurements.Measure(topRightText).X;

        var subLeftText = hasFrameGen ? BuildMicroHudPipelineText(in stats, pipeline) : string.Empty;
        var subRightText = hasFrameGen && stats.HasLows ? $"1% Low {stats.OnePercentLowFPS:0}" : string.Empty;
        var subRowMinWidth = hasFrameGen
            ? OmniTextMeasurements.Measure(subLeftText).X + OmniTheme.Scale(16f) + OmniTextMeasurements.Measure(subRightText).X
            : 0f;

        var footerLeftText = BuildMicroHudFooterLeft(hasFrameGen, in hw, pipeline);
        var footerRightWidth = MeasureMicroHudFooterRight(in hw);
        var footerMinWidth = OmniTextMeasurements.Measure(footerLeftText).X + OmniTheme.Scale(16f) + footerRightWidth;

        var innerWidth = MathF.Ceiling(MathF.Max(
            OmniTheme.Scale(392f),
            MathF.Max(topRowMinWidth, MathF.Max(subRowMinWidth, footerMinWidth))));

        var totalHeight = MathF.Ceiling(
            padY * 2f +
            heroHeight +
            (hasFrameGen ? rowGap + lineHeight : 0f) +
            chartGap + chartHeight + chartGap +
            lineHeight);

        var hudSize = new Vector2(innerWidth + padX * 2f, totalHeight);
        var viewport = ImGui.GetMainViewport();
        var savedPos = config.MicroHudPosition;
        var hasSavedPos = IsFiniteVector(savedPos) && savedPos.X >= 0f && savedPos.Y >= 0f;
        var initialPos = hasSavedPos
            ? savedPos
            : viewport.WorkPos + OmniTheme.Scale(new Vector2(18f, 44f));

        var workArea = OmniWindowPlacement.GetWorkAreaAt(initialPos);
        var clampedPos = new Vector2(
            Math.Clamp(MathF.Floor(initialPos.X), workArea.Position.X, MathF.Max(workArea.Position.X, workArea.Position.X + workArea.Size.X - hudSize.X)),
            Math.Clamp(MathF.Floor(initialPos.Y), workArea.Position.Y, MathF.Max(workArea.Position.Y, workArea.Position.Y + workArea.Size.Y - hudSize.Y)));

        if (!OmniWindowPlacement.IsMultiMonitorActive)
        {
            ImGui.SetNextWindowViewport(viewport.ID);
        }

        // 锁定状态固定位置；未锁定状态首次出现时定位，随后允许用户自由拖拽。
        ImGui.SetNextWindowPos(clampedPos, config.LockMicroHud ? ImGuiCond.Always : ImGuiCond.Appearing);
        ImGui.SetNextWindowSize(hudSize, ImGuiCond.Always);

        using var padStyle = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero)
            .Push(ImGuiStyleVar.WindowBorderSize, 0f);
        using var bgColor = ImRaii.PushColor(ImGuiCol.WindowBg, Vector4.Zero);
        using var appearance = OmniWindowAppearance.BeginScope();

        var flags =
            ImGuiWindowFlags.NoDecoration |
            ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoFocusOnAppearing |
            ImGuiWindowFlags.NoNav |
            ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoBackground;
        if (config.LockMicroHud)
        {
            flags |= ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoMove;
        }

        try
        {
            if (!ImGui.Begin(MICRO_HUD_WINDOW_ID, flags))
            {
                return;
            }

            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            TrackMicroHudDrag(winPos);

            var drawList = ImGui.GetWindowDrawList();
            var cornerRadius = OmniTheme.Scale(OmniTheme.Tokens.BorderRadius);

            if (OmniTheme.UsesMaterial)
            {
                OmniControls.DrawGlassSurface(drawList, winPos, winSize, OmniTheme.Tokens.Background, cornerRadius);
                OmniControls.DrawBorderedPanelBackground(winPos, winSize, OmniTheme.Tokens.Surface);
            }
            else
            {
                drawList.AddRectFilled(
                    winPos,
                    winPos + winSize,
                    OmniTheme.Color(OmniTheme.Tokens.Background with { W = 0.92f }),
                    cornerRadius,
                    ImDrawFlags.RoundCornersAll);
                drawList.AddRect(
                    winPos,
                    winPos + winSize,
                    OmniTheme.Color(OmniTheme.Tokens.Border),
                    cornerRadius,
                    ImDrawFlags.RoundCornersAll,
                    OmniTheme.BorderThickness());
            }

            var leftX = winPos.X + padX;
            var rightX = winPos.X + winSize.X - padX;
            var y = winPos.Y + padY;

            // Row 1：原生 / 补帧大字焦点 + 右侧帧时间与 P99
            DrawMicroHudHeroRow(drawList, leftX, rightX, y, heroHeight, lineHeight, in stats, hasFrameGen, pipeline, heroFontHandle, msText, p99Text);
            y += heroHeight;

            // Row 2（补帧态）：超分分辨率与每秒补帧数 + 右侧 1% Low
            if (hasFrameGen)
            {
                y += rowGap;
                drawList.AddText(new Vector2(leftX, y), OmniTheme.Color(HudMutedColor), subLeftText);
                if (subRightText.Length > 0)
                {
                    var w = OmniTextMeasurements.Measure(subRightText).X;
                    drawList.AddText(new Vector2(rightX - w, y), OmniTheme.Color(HudSecondaryColor), subRightText);
                }

                y += lineHeight;
            }

            // Row 3：示波帧时间曲线 + 卡顿毛刺针
            y += chartGap;
            DrawOscilloscopeChart(
                drawList,
                new Vector2(leftX, y),
                new Vector2(innerWidth, chartHeight),
                microHudGraphBuffer.AsSpan(0, sampleCount),
                subBucketProgress,
                liveTipMS,
                baselineMedianMS,
                microHudSmoothTopMS);
            y += chartHeight + chartGap;

            // Row 4：同步/渲染摘要 + 硬件负载（GPU / 最忙线程 / VRAM）
            drawList.AddText(new Vector2(leftX, y), OmniTheme.Color(HudSecondaryColor), footerLeftText);
            DrawMicroHudFooterRight(drawList, rightX, y, in hw);
        }
        finally
        {
            ImGui.End();
        }
    }

    private void TrackMicroHudDrag(Vector2 currentPos)
    {
        if (config.LockMicroHud)
        {
            microHudWasDragging = false;
            return;
        }

        if (IsFiniteVector(microHudLastPosition) &&
            microHudLastPosition.X >= 0f &&
            Vector2.DistanceSquared(currentPos, microHudLastPosition) > 0.25f)
        {
            microHudWasDragging = true;
        }

        microHudLastPosition = currentPos;

        if (microHudWasDragging && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            microHudWasDragging     = false;
            config.MicroHudPosition = currentPos;
            SaveHostConfig?.Invoke();
        }
    }

    private void DrawMicroHudHeroRow
    (
        ImDrawListPtr                                drawList,
        float                                        leftX,
        float                                        rightX,
        float                                        y,
        float                                        heroHeight,
        float                                        lineHeight,
        in FrameStatsSnapshot                        stats,
        bool                                         hasFrameGen,
        FrameOptimization.PipelineTelemetrySnapshot? pipeline,
        IFontHandle                                  heroFontHandle,
        string                                       msText,
        string                                       p99Text
    )
    {
        var baselineOffset = heroHeight - lineHeight;
        var normalY = y + baselineOffset * 0.82f;
        var gap = OmniTheme.Scale(5f);
        var x = leftX;

        var useMeasured = hasFrameGen && pipeline is { HasMeasuredPresentStats: true, MeasuredPresentedFPS: > 0.5f };
        var nativeFPSInt = useMeasured && pipeline!.MeasuredNativeFPS > 0.5f
            ? (int)MathF.Round(pipeline.MeasuredNativeFPS)
            : stats.NativeFPS > 0.5f ? (int)MathF.Round(stats.NativeFPS) : ReadNativeFPS();
        var nativeStr = nativeFPSInt > 0 ? nativeFPSInt.ToString() : "-";

        if (hasFrameGen)
        {
            var nativeTag = Text("Telemetry.NativeTag");
            drawList.AddText(new Vector2(x, normalY), OmniTheme.Color(HudMutedColor), nativeTag);
            x += OmniTextMeasurements.Measure(nativeTag).X + gap;

            x = DrawHeroDigits(drawList, heroFontHandle, nativeStr, x, y, HudSuccessColor) + gap;

            drawList.AddText(new Vector2(x, normalY), OmniTheme.Color(HudSeparatorColor), "·");
            x += OmniTextMeasurements.Measure("·").X + gap;

            var fgTag = Text("Telemetry.FrameGenTag");
            drawList.AddText(new Vector2(x, normalY), OmniTheme.Color(HudMutedColor), fgTag);
            x += OmniTextMeasurements.Measure(fgTag).X + gap;

            var fgStr = useMeasured
                ? ((int)MathF.Round(pipeline!.MeasuredPresentedFPS)).ToString()
                : stats.PresentedFPS > 0.5f
                    ? ((int)MathF.Round(stats.PresentedFPS)).ToString()
                    : (nativeFPSInt * stats.FrameMultiplier).ToString();
            x = DrawHeroDigits(drawList, heroFontHandle, fgStr, x, y, HudAccentColor) + gap;

            drawList.AddText(new Vector2(x, normalY), OmniTheme.Color(HudMutedColor), "FPS");
            x += OmniTextMeasurements.Measure("FPS").X + gap;

            var multText = $"×{stats.FrameMultiplier}";
            var multPadX = OmniTheme.Scale(5f);
            var multPadY = OmniTheme.Scale(1f);
            var multW = OmniTextMeasurements.Measure(multText).X + multPadX * 2f;
            var multH = lineHeight + multPadY * 2f;
            var multMin = new Vector2(x, normalY - multPadY);
            var multMax = new Vector2(x + multW, multMin.Y + multH);
            var multRadius = OmniTheme.Scale(4f);
            drawList.AddRectFilled(multMin, multMax, OmniTheme.Color(HudAccentColor with { W = 0.16f }), multRadius, ImDrawFlags.RoundCornersAll);
            drawList.AddRect(multMin, multMax, OmniTheme.Color(HudAccentColor with { W = 0.42f }), multRadius, ImDrawFlags.RoundCornersAll, OmniTheme.BorderThickness());
            drawList.AddText(new Vector2(x + multPadX, normalY), OmniTheme.Color(HudAccentColor), multText);
        }
        else
        {
            x = DrawHeroDigits(drawList, heroFontHandle, nativeStr, x, y, HudSuccessColor) + gap;
            drawList.AddText(new Vector2(x, normalY), OmniTheme.Color(HudMutedColor), "FPS");
            x += OmniTextMeasurements.Measure("FPS").X + gap;

            if (stats.HasLows)
            {
                drawList.AddText(new Vector2(x, normalY), OmniTheme.Color(HudSeparatorColor), "·");
                x += OmniTextMeasurements.Measure("·").X + gap;
                var lowLabel = "1% Low ";
                drawList.AddText(new Vector2(x, normalY), OmniTheme.Color(HudMutedColor), lowLabel);
                x += OmniTextMeasurements.Measure(lowLabel).X;
                drawList.AddText(new Vector2(x, normalY), OmniTheme.Color(HudPrimaryColor), $"{stats.OnePercentLowFPS:0}");
            }
        }

        // 右侧：当前帧时间 + P99
        var p99Width = p99Text.Length > 0 ? OmniTextMeasurements.Measure(p99Text).X : 0f;
        var msGap = p99Width > 0f ? OmniTheme.Scale(7f) : 0f;
        var msWidth = OmniTextMeasurements.Measure(msText).X;
        var msX = rightX - p99Width - msGap - msWidth;
        drawList.AddText(new Vector2(msX, normalY), OmniTheme.Color(HudPrimaryColor), msText);
        if (p99Text.Length > 0)
        {
            drawList.AddText(new Vector2(rightX - p99Width, normalY), OmniTheme.Color(HudMutedColor), p99Text);
        }
    }

    private static float DrawHeroDigits
    (
        ImDrawListPtr drawList,
        IFontHandle   heroFontHandle,
        string        text,
        float         x,
        float         y,
        Vector4       color
    )
    {
        using var pushed = heroFontHandle.Push();
        var size = ImGui.CalcTextSize(text);
        drawList.AddText(new Vector2(x, y), OmniTheme.Color(color), text);
        return x + size.X;
    }

    private float MeasureMicroHudHeroWidth
    (
        in FrameStatsSnapshot stats,
        bool                  hasFrameGen,
        IFontHandle           heroFontHandle
    )
    {
        var gap = OmniTheme.Scale(5f);
        float heroWidth;
        using (heroFontHandle.Push())
        {
            heroWidth = hasFrameGen
                ? ImGui.CalcTextSize("999").X * 2f
                : ImGui.CalcTextSize("999").X;
        }

        if (hasFrameGen)
        {
            return OmniTextMeasurements.Measure(Text("Telemetry.NativeTag")).X +
                   OmniTextMeasurements.Measure(Text("Telemetry.FrameGenTag")).X +
                   OmniTextMeasurements.Measure("·FPS×6").X +
                   heroWidth +
                   gap * 6f +
                   OmniTheme.Scale(10f);
        }

        return heroWidth +
               OmniTextMeasurements.Measure("FPS · 1% Low 999").X +
               gap * 3f;
    }

    private static string BuildMicroHudTopRightText
    (
        in FrameStatsSnapshot                        stats,
        bool                                         hasFrameGen,
        FrameOptimization.PipelineTelemetrySnapshot? pipeline,
        out string                                   msText,
        out string                                   p99Text
    )
    {
        if (hasFrameGen && pipeline is { HasMeasuredPresentStats: true, PresentedP50MS: > 0.01f })
        {
            msText  = OmniNumberFormatter.FormatMilliseconds(pipeline.PresentedP50MS, "0.0");
            p99Text = pipeline.PresentedP99MS > 0.01f ? $"P99 {pipeline.PresentedP99MS:0.0}" : string.Empty;
            return p99Text.Length > 0 ? $"{msText}  {p99Text}" : msText;
        }

        msText = stats.AverageFrameTimeMS > 0.01f
            ? OmniNumberFormatter.FormatMilliseconds(stats.AverageFrameTimeMS, "0.0")
            : "-";
        p99Text = stats.HasLows
            ? $"P99 {stats.FrameTimeP99MS:0.0}"
            : string.Empty;
        return p99Text.Length > 0 ? $"{msText}  {p99Text}" : msText;
    }

    private string BuildMicroHudPipelineText
    (
        in FrameStatsSnapshot                        stats,
        FrameOptimization.PipelineTelemetrySnapshot? pipeline
    )
    {
        var genPerSec = pipeline is { HasMeasuredPresentStats: true, MeasuredPresentedFPS: > 0.5f }
            ? pipeline.MeasuredGeneratedPerSec
            : stats.GeneratedPerSecond;
        var genText = genPerSec > 0.5f ? $"+{genPerSec:0}/s" : string.Empty;
        if (pipeline is { OutputHeight: > 0U, RenderHeight: > 0U })
        {
            var pct = (int)Math.Round(100.0 * pipeline.RenderHeight / pipeline.OutputHeight);
            var outShort = FormatCompactOutputResolution(pipeline.OutputWidth, pipeline.OutputHeight);
            var core = $"{pipeline.UpscalerShortName} {pipeline.RenderWidth}×{pipeline.RenderHeight} → {outShort} ({pct}%)";
            return genText.Length > 0 ? $"{core} · {genText}" : core;
        }

        var fgName = pipeline is { FrameGenLabel.Length: > 0 } ? pipeline.FrameGenLabel : "FG";
        return genText.Length > 0 ? $"{fgName} ×{stats.FrameMultiplier} · {genText}" : $"{fgName} ×{stats.FrameMultiplier}";
    }

    private string BuildMicroHudFooterLeft
    (
        bool                                         hasFrameGen,
        in HardwareTelemetrySnapshot                 hw,
        FrameOptimization.PipelineTelemetrySnapshot? pipeline
    )
    {
        var hz = pipeline is { RefreshHz: >= 24.0 } ? (int)Math.Round(pipeline.RefreshHz) : GetMonitorRefreshHz();
        var hzText = hz > 0 ? $"{hz}Hz" : string.Empty;

        if (hasFrameGen)
        {
            var latency = FormatLatencyShort(pipeline);
            return hzText.Length > 0 ? $"{latency} · {hzText}" : latency;
        }

        if (pipeline is { OutputHeight: > 0U, RenderHeight: > 0U })
        {
            var pct = (int)Math.Round(100.0 * pipeline.RenderHeight / pipeline.OutputHeight);
            var core = $"{pipeline.UpscalerShortName} {pct}%";
            return hzText.Length > 0 ? $"{core} · {hzText}" : core;
        }

        if (hw.OutputWidth > 0U && hw.OutputHeight > 0U)
        {
            var core = $"{hw.OutputWidth}×{hw.OutputHeight} {Text("Telemetry.NativeTag")}";
            return hzText.Length > 0 ? $"{core} · {hzText}" : core;
        }

        return hzText;
    }

    private float MeasureMicroHudFooterRight(in HardwareTelemetrySnapshot hw)
    {
        var sample = hw.HasGPUUtilization
            ? $"GPU 100% · {Text("Telemetry.ThreadTag")} 100% · VRAM 24.0/24.0G"
            : $"{Text("Telemetry.ThreadTag")} 100% · VRAM 24.0/24.0G";
        return OmniTextMeasurements.Measure(sample).X;
    }

    private void DrawMicroHudFooterRight
    (
        ImDrawListPtr                drawList,
        float                        rightX,
        float                        y,
        in HardwareTelemetrySnapshot hw
    )
    {
        var parts = microHudFooterParts;
        var count = 0;

        if (hw.HasGPUUtilization)
        {
            parts[count++] = ($"GPU {hw.GPUUtilizationPercent:0}%", HudSecondaryColor);
        }

        if (hw.HasBusiestThread)
        {
            if (count > 0)
            {
                parts[count++] = (" · ", HudSeparatorColor);
            }

            parts[count++] = ($"{Text("Telemetry.ThreadTag")} ", HudSecondaryColor);
            var threadColor = hw.BusiestThreadPercent >= BUSIEST_THREAD_WARN_PCT ? HudWarningColor : HudSecondaryColor;
            parts[count++] = ($"{hw.BusiestThreadPercent:0}%", threadColor);
        }

        if (hw.HasVRAM)
        {
            if (count > 0)
            {
                parts[count++] = (" · ", HudSeparatorColor);
            }

            var vramStr = hw.LocalVRAMBudgetBytes > 0UL
                ? $"VRAM {FormatCompactGB(hw.LocalVRAMUsageBytes)}/{FormatCompactGB(hw.LocalVRAMBudgetBytes)}"
                : $"VRAM {FormatCompactGB(hw.LocalVRAMUsageBytes)}";
            var over = hw.LocalVRAMBudgetBytes > 0UL && hw.LocalVRAMUsageBytes > hw.LocalVRAMBudgetBytes;
            parts[count++] = (vramStr, over ? HudErrorColor : HudSecondaryColor);
        }

        if (count == 0)
        {
            return;
        }

        var totalW = 0f;
        for (var i = 0; i < count; i++)
        {
            totalW += OmniTextMeasurements.Measure(parts[i].Text).X;
        }

        var cursorX = rightX - totalW;
        for (var i = 0; i < count; i++)
        {
            drawList.AddText(new Vector2(cursorX, y), OmniTheme.Color(parts[i].Color), parts[i].Text);
            cursorX += OmniTextMeasurements.Measure(parts[i].Text).X;
        }
    }

    private void DrawOscilloscopeChart
    (
        ImDrawListPtr       drawList,
        Vector2             pos,
        Vector2             size,
        ReadOnlySpan<float> samples,
        float               subBucketProgress,
        float               liveTipMS,
        float               medianMS,
        float               topMS
    )
    {
        var boxRadius = OmniTheme.Scale(5f);
        var tokens = OmniTheme.Tokens;
        var chartBg = OmniTheme.InputBackground with { W = OmniTheme.UsesMaterial ? 0.25f : 0.65f };
        drawList.AddRectFilled(pos, pos + size, OmniTheme.Color(chartBg), boxRadius, ImDrawFlags.RoundCornersAll);
        drawList.AddRect(pos, pos + size, OmniTheme.Color(tokens.Border), boxRadius, ImDrawFlags.RoundCornersAll, OmniTheme.BorderThickness());

        var insetX = OmniTheme.Scale(3f);
        var insetTop = OmniTheme.Scale(3f);
        var insetBottom = OmniTheme.Scale(2f);
        var plotMin = pos + new Vector2(insetX, insetTop);
        var plotW = MathF.Max(1f, size.X - insetX * 2f);
        var plotH = MathF.Max(1f, size.Y - insetTop - insetBottom);
        var plotMaxX = plotMin.X + plotW;
        var baseY = plotMin.Y + plotH;

        var effectiveTopMS = float.IsFinite(topMS) && topMS >= GRAPH_MIN_TOP_MS ? topMS : GRAPH_MIN_TOP_MS;

        // 按当前纵轴量程选用 30 / 60 / 120 FPS 参考虚线
        var refMS = effectiveTopMS > 42f ? 33.33f : effectiveTopMS > 22f ? 16.67f : 8.33f;
        var refY = baseY - Math.Clamp(refMS / effectiveTopMS, 0f, 1f) * plotH;
        var dashColor = OmniTheme.Color(tokens.Border with { W = MathF.Max(tokens.Border.W, 0.32f) });
        var dashStep = OmniTheme.Scale(5f);
        var dashLen = OmniTheme.Scale(2.5f);
        for (var dx = plotMin.X; dx < plotMaxX; dx += dashStep)
        {
            drawList.AddLine(new Vector2(dx, refY), new Vector2(MathF.Min(dx + dashLen, plotMaxX), refY), dashColor, 1f);
        }

        // 基线
        drawList.AddLine(
            new Vector2(plotMin.X, baseY),
            new Vector2(plotMaxX, baseY),
            OmniTheme.Color(tokens.Border with { W = MathF.Max(tokens.Border.W, 0.50f) }),
            1f);

        if (samples.Length >= 2)
        {
            var scaleStr = OmniNumberFormatter.FormatMilliseconds(MathF.Ceiling(effectiveTopMS), "0");
            var sw = OmniTextMeasurements.Measure(scaleStr).X;
            drawList.AddText(
                new Vector2(pos.X + size.X - sw - OmniTheme.Scale(5f), pos.Y + OmniTheme.Scale(1f)),
                OmniTheme.Color(HudMutedColor),
                scaleStr);

            var count = Math.Min(samples.Length, GRAPH_CAPACITY);
            var stepX = plotW / Math.Max(1, GRAPH_CAPACITY - 1);
            var frac = Math.Clamp(subBucketProgress, 0f, 1f);
            var fillColorTop = OmniTheme.Color(HudSuccessColor with { W = 0.16f });
            var hitchColor = OmniTheme.Color(HudWarningColor);
            var hitchThreshold = medianMS > 0.1f
                ? MathF.Max(medianMS * HITCH_MEDIAN_MULTIPLIER, medianMS + HITCH_MIN_EXCESS_MS)
                : float.MaxValue;
            var needleThickness = MathF.Max(1.5f, OmniTheme.Scale(1.8f));

            for (var i = 0; i < count; i++)
            {
                var ms = samples[i];
                var norm = float.IsFinite(ms) && ms > 0f ? Math.Clamp(ms / effectiveTopMS, 0f, 1f) : 0f;
                var x = plotMaxX - (count - 1 - i + frac) * stepX;
                microHudLinePoints[i] = new Vector2(x, baseY - norm * plotH);
            }

            var pointCount = count;
            if (frac > 0.001f && float.IsFinite(liveTipMS) && liveTipMS > 0f)
            {
                var tipNorm = Math.Clamp(liveTipMS / effectiveTopMS, 0f, 1f);
                microHudLinePoints[count] = new Vector2(plotMaxX, baseY - tipNorm * plotH);
                pointCount                = count + 1;
            }

            drawList.PushClipRect(plotMin, new Vector2(plotMaxX, baseY + 1f), true);
            try
            {
                for (var i = 0; i < pointCount - 1; i++)
                {
                    var p0 = microHudLinePoints[i];
                    var p1 = microHudLinePoints[i + 1];
                    drawList.AddQuadFilled(
                        p0,
                        p1,
                        new Vector2(p1.X, baseY),
                        new Vector2(p0.X, baseY),
                        fillColorTop);
                }

                var lineColor = OmniTheme.Color(HudSuccessColor);
                var lineThickness = MathF.Max(1.3f, OmniTheme.Scale(1.5f));
                for (var i = 0; i < pointCount - 1; i++)
                {
                    drawList.AddLine(microHudLinePoints[i], microHudLinePoints[i + 1], lineColor, lineThickness);
                }

                // 超中位数卡顿阈值的毛刺针（琥珀黄竖线）
                for (var i = 0; i < count; i++)
                {
                    if (samples[i] > hitchThreshold)
                    {
                        var p = microHudLinePoints[i];
                        drawList.AddLine(new Vector2(p.X, p.Y), new Vector2(p.X, baseY), hitchColor, needleThickness);
                    }
                }

                if (pointCount > count && liveTipMS > hitchThreshold)
                {
                    var p = microHudLinePoints[count];
                    drawList.AddLine(new Vector2(p.X, p.Y), new Vector2(p.X, baseY), hitchColor, needleThickness);
                }
            }
            finally
            {
                drawList.PopClipRect();
            }
        }
    }

    #region 微 HUD 常量与主题色派生

    private const string MICRO_HUD_WINDOW_ID = "###OmniBackgroundPowerSaverMicroHud";

    private static Vector4 HudPrimaryColor   => OmniTheme.Tokens.Text;
    private static Vector4 HudSecondaryColor => OmniTheme.Tokens.Text with { W = 0.84f };
    private static Vector4 HudMutedColor     => OmniTheme.Tokens.Text with { W = 0.62f };
    private static Vector4 HudSeparatorColor => OmniTheme.Tokens.Text with { W = 0.45f };
    private static Vector4 HudSuccessColor   => OmniTheme.Tokens.Success;
    private static Vector4 HudAccentColor    => OmniTheme.ControlAccent;
    private static Vector4 HudWarningColor   => OmniTheme.Tokens.Warning;
    private static Vector4 HudErrorColor     => OmniTheme.Tokens.Error;

    #endregion
}
