using System.Diagnostics;
using System.Drawing;
using Dalamud.Interface.ManagedFontAtlas;
using FFXIVClientStructs.FFXIV.Client.UI;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace OmniToolbox.TreePublic;

public sealed partial class DotReminder
{
    private sealed unsafe class Overlay
    {
        private readonly Dictionary<string, SpringSlotState> animSlots       = new(StringComparer.Ordinal);
        private readonly List<string>                        staleAnimKeys   = [];
        private readonly List<FloatingAlertItem>             previewAlerts   = new(4);
        private readonly List<PartyDotItem>                  previewParty    = new(2);
        private          PreviewSkillState[]?                previewSkills;
        private          PreviewPartyState[]?                previewMates;
        private          Vector2                             lastWindowSize;
        private          Vector2                             resizeAnchorTopLeft;
        private          Vector2                             resizeStartMouse;
        private          float                               resizeStartCardWidth;
        private          float                               resizeStartRowHeight;
        private          float                               resizeStartCompactSize;
        private          float                               resizeHeightUnits = 1f;
        private          long                                lastFrameTicks;
        private          double                              elapsedSeconds;
        private          bool                                syncUnlockedPosition = true;
        private          bool                                wasUnlocked;
        private          bool                                wasDraggingFloating;
        private          bool                                isResizingFloating;
        private          bool                                interactivePreviewActive;

        public bool IsInteractivePreviewActive => interactivePreviewActive;

        public void RequestPositionSync() =>
            syncUnlockedPosition = true;

        public void SetInteractivePreview(bool active)
        {
            interactivePreviewActive = active;
            if (active)
            {
                InitializePreviewSimulation();
            }
            else
            {
                previewSkills = null;
                previewMates  = null;
            }
        }

        public void ResetVisualState()
        {
            animSlots.Clear();
            staleAnimKeys.Clear();
            previewAlerts.Clear();
            previewParty.Clear();
            previewSkills            = null;
            previewMates             = null;
            interactivePreviewActive = false;
            wasUnlocked              = false;
            wasDraggingFloating      = false;
            isResizingFloating       = false;
            syncUnlockedPosition     = true;
            lastFrameTicks           = 0;
            elapsedSeconds           = 0;
        }

        public bool Draw
        (
            DotReminder                      module,
            Settings                         config,
            IReadOnlyList<FloatingAlertItem> liveAlerts,
            IReadOnlyList<PartyDotItem>      livePartyDots
        )
        {
            if (!DalamudServices.ClientState.IsLoggedIn ||
                DalamudServices.Condition.IsBetweenAreas ||
                !UIModule.IsScreenReady())
            {
                return false;
            }

            var unitManager = RaptureAtkUnitManager.Instance();
            var isEditingHud = unitManager != null && unitManager->IsEditingHudLayout;
            if (isEditingHud || !config.IsOverlayEnabled())
            {
                wasUnlocked         = false;
                wasDraggingFloating = false;
                isResizingFloating  = false;
                return false;
            }

            var nowTicks = Stopwatch.GetTimestamp();
            var dt = lastFrameTicks == 0
                ? 0.016f
                : Math.Clamp((float)Stopwatch.GetElapsedTime(lastFrameTicks, nowTicks).TotalSeconds, 0.001f, 0.05f);
            lastFrameTicks = nowTicks;
            elapsedSeconds += dt;

            // 预览模式强制播放双技能（及可选队友）模拟，不受木人或战斗残留状态抢占。
            var isUnlocked = interactivePreviewActive;
            IReadOnlyList<FloatingAlertItem> alerts;
            IReadOnlyList<PartyDotItem> partyDots;
            if (isUnlocked)
            {
                StepPreviewSimulation(dt, config);
                alerts    = previewAlerts;
                partyDots = config.MonitorPartyDots ? previewParty : [];
            }
            else
            {
                alerts    = liveAlerts;
                partyDots = config.MonitorPartyDots ? livePartyDots : [];
            }

            if (!isUnlocked && alerts.Count == 0 && partyDots.Count == 0)
            {
                wasUnlocked         = false;
                wasDraggingFloating = false;
                isResizingFloating  = false;
                return false;
            }

            return DrawFloatingWindow(module, config, alerts, partyDots, dt, isUnlocked);
        }

        private bool DrawFloatingWindow
        (
            DotReminder                      module,
            Settings                         config,
            IReadOnlyList<FloatingAlertItem> alerts,
            IReadOnlyList<PartyDotItem>      partyDots,
            float                            dt,
            bool                             isUnlocked
        )
        {
            var offsetChanged = false;
            using var uiFontScope = Fonts.GetUIFont().Push();
            var viewport = ImGui.GetMainViewport();
            var viewportCenter = viewport.Pos + viewport.Size * 0.5f;
            var globalScale = MathF.Max(0.5f, ImGuiHelpers.GlobalScale);

            if (!isUnlocked)
            {
                isResizingFloating = false;
            }
            else if (isResizingFloating)
            {
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    var delta = (ImGui.GetMousePos() - resizeStartMouse) / globalScale;
                    if (config.OverlayStyle == OverlayDisplayStyle.Detailed)
                    {
                        config.DetailedCardWidth = Math.Clamp(resizeStartCardWidth + delta.X, MIN_DETAILED_CARD_WIDTH, MAX_DETAILED_CARD_WIDTH);
                        config.DetailedRowHeight = Math.Clamp(resizeStartRowHeight + delta.Y / MathF.Max(1f, resizeHeightUnits), MIN_DETAILED_ROW_HEIGHT, MAX_DETAILED_ROW_HEIGHT);
                    }
                    else
                    {
                        var tailCount = Math.Max(0, alerts.Count - 1);
                        var vertical = config.IsCompactVertical();
                        var widthFactor = vertical ? 1.35f : 1f + tailCount * (COMPACT_MINI_RATIO + 0.16f);
                        var heightFactor = vertical ? 1.55f + tailCount * (COMPACT_MINI_RATIO + 0.28f) : 1.55f;
                        var sizeDelta = (delta.X / widthFactor + delta.Y / heightFactor) * 0.5f;
                        config.CompactIconSize = Math.Clamp(resizeStartCompactSize + sizeDelta, MIN_COMPACT_ICON_SIZE, MAX_COMPACT_ICON_SIZE);
                    }
                }
                else
                {
                    isResizingFloating = false;
                    offsetChanged      = true;
                }
            }

            var partyScale = ResolvePartyScale(config, globalScale);
            var mainSize = MeasureMainContent(config, alerts, globalScale);
            var preferredPartyWidth = config.OverlayStyle == OverlayDisplayStyle.Detailed ? mainSize.X : 0f;
            var partySize = MeasurePartyStrip(partyDots, partyScale, preferredPartyWidth);
            var partyGap = partyDots.Count > 0 && alerts.Count > 0 ? 10f * globalScale : 0f;
            var contentWidth = MathF.Max(mainSize.X, partySize.X);
            var contentHeight = mainSize.Y + partyGap + partySize.Y;
            if (contentWidth < 120f * globalScale)
            {
                contentWidth = 220f * globalScale;
            }

            if (contentHeight < 44f * globalScale)
            {
                contentHeight = 60f * globalScale;
            }

            var pad = new Vector2(MathF.Round(10f * globalScale), MathF.Round(10f * globalScale));
            var dragFooter = isUnlocked ? MathF.Ceiling(MathF.Max(22f * globalScale, ImGui.GetFontSize() + 6f * globalScale)) : 0f;
            var rawWindowSize = new Vector2(contentWidth, contentHeight + dragFooter) + pad * 2f;
            var windowSize = new Vector2(MathF.Ceiling(rawWindowSize.X), MathF.Ceiling(rawWindowSize.Y));

            if (isResizingFloating)
            {
                var maxSize = Vector2.Max(new Vector2(120f, 60f), viewport.Pos + viewport.Size - resizeAnchorTopLeft);
                windowSize = new Vector2(MathF.Floor(MathF.Min(windowSize.X, maxSize.X)), MathF.Floor(MathF.Min(windowSize.Y, maxSize.Y)));
                var anchoredPos = new Vector2(MathF.Floor(resizeAnchorTopLeft.X), MathF.Floor(resizeAnchorTopLeft.Y));
                ImGui.SetNextWindowPos(anchoredPos, ImGuiCond.Always);
                config.FloatingAlertOffset = anchoredPos + windowSize * 0.5f - viewportCenter;
                lastWindowSize             = windowSize;
            }
            else
            {
                var referenceSize = lastWindowSize.X > 1f && lastWindowSize.Y > 1f ? lastWindowSize : windowSize;
                var clampedPos = ClampToViewport(
                    viewportCenter + config.FloatingAlertOffset - referenceSize * 0.5f,
                    referenceSize,
                    viewport);
                var desiredPos = new Vector2(MathF.Floor(clampedPos.X), MathF.Floor(clampedPos.Y));

                if (isUnlocked && (!wasUnlocked || syncUnlockedPosition))
                {
                    ImGui.SetNextWindowPos(desiredPos, ImGuiCond.Always);
                    syncUnlockedPosition = false;
                }
                else if (!isUnlocked)
                {
                    ImGui.SetNextWindowPos(desiredPos, ImGuiCond.Always);
                }
            }

            wasUnlocked = isUnlocked;
            ImGui.SetNextWindowSize(windowSize, ImGuiCond.Always);

            var flags =
                ImGuiWindowFlags.NoDecoration |
                ImGuiWindowFlags.NoSavedSettings |
                ImGuiWindowFlags.NoFocusOnAppearing |
                ImGuiWindowFlags.NoNav |
                ImGuiWindowFlags.NoScrollbar |
                ImGuiWindowFlags.NoScrollWithMouse |
                ImGuiWindowFlags.NoBackground;
            if (!isUnlocked)
            {
                flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoInputs;
            }

            ImGuiHelpers.ForceNextWindowMainViewport();
            ImGui.SetNextWindowViewport(viewport.ID);
            using var paddingScope = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);

            var opened = ImGui.Begin("##omniDotReminderTimeline", flags);
            try
            {
                if (!opened)
                {
                    return offsetChanged;
                }

                var winPos = ImGui.GetWindowPos();
                var drawList = ImGui.GetWindowDrawList();
                var origin = winPos + pad;

                if (alerts.Count > 0)
                {
                    var mainOffsetX = (contentWidth - mainSize.X) * 0.5f;
                    var mainOrigin = new Vector2(origin.X + mainOffsetX, origin.Y);
                    if (config.OverlayStyle == OverlayDisplayStyle.Detailed)
                    {
                        DrawDetailedLayout(module, drawList, mainOrigin, mainSize.X, config, alerts, globalScale, dt);
                    }
                    else
                    {
                        DrawCompactLayout(module, drawList, mainOrigin, mainSize, config, alerts, globalScale, dt);
                    }
                }

                if (partyDots.Count > 0)
                {
                    var partyOrigin = new Vector2(
                        origin.X + (contentWidth - partySize.X) * 0.5f,
                        origin.Y + mainSize.Y + partyGap);
                    DrawPartyStrip(module, drawList, partyOrigin, partyDots, partyScale, preferredPartyWidth);
                }

                var gripHovered = false;
                var gripActive = false;
                if (isUnlocked)
                {
                    var gripSize = MathF.Max(22f * globalScale, 20f);
                    ImGui.SetCursorPos(new Vector2(MathF.Max(0f, windowSize.X - gripSize), MathF.Max(0f, windowSize.Y - gripSize)));
                    ImGui.InvisibleButton("##drResizeGrip", new Vector2(gripSize, gripSize));
                    gripHovered = ImGui.IsItemHovered();
                    gripActive  = ImGui.IsItemActive();

                    if (gripHovered || gripActive || isResizingFloating)
                    {
                        ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNwse);
                    }

                    if (ImGui.IsItemActivated())
                    {
                        isResizingFloating     = true;
                        wasDraggingFloating    = false;
                        resizeAnchorTopLeft    = winPos;
                        resizeStartMouse       = ImGui.GetMousePos();
                        resizeStartCardWidth   = config.DetailedCardWidth;
                        resizeStartRowHeight   = config.DetailedRowHeight;
                        resizeStartCompactSize = config.CompactIconSize;
                        resizeHeightUnits      = ComputeDetailedHeightUnits(alerts);
                    }

                    DrawUnlockFrame(module, drawList, winPos, windowSize, globalScale, gripHovered || gripActive || isResizingFloating);
                }

                PruneStaleAnimations(dt);

                var currentSize = ImGui.GetWindowSize();
                lastWindowSize = currentSize;

                if (isUnlocked && !isResizingFloating && !gripActive)
                {
                    if (ImGui.IsWindowFocused() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                    {
                        wasDraggingFloating = true;
                    }
                    else if (wasDraggingFloating && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    {
                        wasDraggingFloating = false;
                        var currentOffset = winPos + currentSize * 0.5f - viewportCenter;
                        if (Vector2.DistanceSquared(currentOffset, config.FloatingAlertOffset) > 1f)
                        {
                            config.FloatingAlertOffset = currentOffset;
                            offsetChanged              = true;
                        }
                    }
                }
                else if (!isUnlocked)
                {
                    wasDraggingFloating = false;
                }
            }
            finally
            {
                ImGui.End();
            }

            return offsetChanged;
        }

        private static Vector2 MeasureMainContent
        (
            Settings                         config,
            IReadOnlyList<FloatingAlertItem> alerts,
            float                            globalScale
        )
        {
            if (alerts.Count == 0)
            {
                return Vector2.Zero;
            }

            if (config.OverlayStyle == OverlayDisplayStyle.Detailed)
            {
                var width = config.DetailedCardWidth * globalScale;
                var expandedH = config.DetailedRowHeight * globalScale;
                var compactH = ResolveDetailedCompactHeight(expandedH, globalScale);
                var gap = ResolveDetailedGap(expandedH, globalScale);
                var totalH = 0f;
                for (var index = 0; index < alerts.Count; index++)
                {
                    totalH += IsDetailedExpanded(alerts[index], index) ? expandedH : compactH;
                    if (index > 0)
                    {
                        totalH += gap;
                    }
                }

                return new Vector2(width, totalH);
            }

            var leadSize = config.CompactIconSize * globalScale;
            var miniSize = leadSize * COMPACT_MINI_RATIO;
            var tailCount = Math.Max(0, alerts.Count - 1);
            var leadLabelH = MathF.Max(22f * globalScale, leadSize * 0.38f);
            var leadTopPad = MathF.Max(18f * globalScale, leadSize * 0.28f);
            var miniGap = Math.Clamp(leadSize * 0.16f, 7f * globalScale, 20f * globalScale);

            if (!config.IsCompactVertical())
            {
                var connectorW = tailCount > 0 ? MathF.Max(18f * globalScale, leadSize * 0.30f) : 0f;
                var tailW = tailCount > 0 ? tailCount * miniSize + (tailCount - 1) * miniGap : 0f;
                var width = leadSize + connectorW + tailW + 14f * globalScale;
                var height = leadTopPad + leadSize + leadLabelH + 4f * globalScale;
                return new Vector2(width, height);
            }
            else
            {
                var connectorH = tailCount > 0 ? MathF.Max(18f * globalScale, leadSize * 0.28f) : 0f;
                var miniRowH = miniSize + 8f * globalScale;
                var tailH = tailCount > 0 ? tailCount * miniRowH + (tailCount - 1) * miniGap : 0f;
                var width = MathF.Max(leadSize + 28f * globalScale, miniSize + 28f * globalScale);
                var height = leadTopPad + leadSize + leadLabelH + connectorH + tailH + 4f * globalScale;
                return new Vector2(width, height);
            }
        }

        private static Vector2 MeasurePartyStrip
        (
            IReadOnlyList<PartyDotItem> partyDots,
            float                       partyScale,
            float                       preferredStripWidth
        )
        {
            if (partyDots.Count == 0)
            {
                return Vector2.Zero;
            }

            var cols = Math.Min(partyDots.Count, MAX_PARTY_CHIPS_PER_ROW);
            var rows = (partyDots.Count + MAX_PARTY_CHIPS_PER_ROW - 1) / MAX_PARTY_CHIPS_PER_ROW;
            var gap = MathF.Round(PARTY_CHIP_GAP * partyScale);
            var chipW = ResolvePartyChipWidth(cols, partyScale, gap, preferredStripWidth);
            var chipH = MathF.Round(PARTY_CHIP_HEIGHT * partyScale);
            var width = cols * chipW + Math.Max(0, cols - 1) * gap;
            var height = rows * chipH + Math.Max(0, rows - 1) * gap;
            return new Vector2(width, height);
        }

        private static float ResolvePartyChipWidth
        (
            int   cols,
            float partyScale,
            float gap,
            float preferredStripWidth
        )
        {
            var baseW = MathF.Round(PARTY_CHIP_WIDTH * partyScale);
            if (cols <= 1 || preferredStripWidth <= 0f)
            {
                return baseW;
            }

            var stretched = MathF.Round((preferredStripWidth - gap * (cols - 1)) / cols);
            return MathF.Max(baseW, stretched);
        }

        private void DrawDetailedLayout
        (
            DotReminder                      module,
            ImDrawListPtr                    drawList,
            Vector2                          origin,
            float                            cardWidth,
            Settings                         config,
            IReadOnlyList<FloatingAlertItem> alerts,
            float                            globalScale,
            float                            dt
        )
        {
            var expandedH = config.DetailedRowHeight * globalScale;
            var compactH = ResolveDetailedCompactHeight(expandedH, globalScale);
            var gap = ResolveDetailedGap(expandedH, globalScale);
            var smooth = isResizingFloating ? 1f : 1f - MathF.Exp(-SPRING_SPEED * dt);
            var pulse = 0.5f + 0.5f * MathF.Sin((float)(elapsedSeconds * Math.Tau * PULSE_FREQUENCY_HZ));
            var baseFontSize = ImGui.GetFontSize();
            var curY = 0f;

            for (var index = 0; index < alerts.Count; index++)
            {
                var item = alerts[index];
                var expanded = IsDetailedExpanded(item, index);
                var targetH = expanded ? expandedH : compactH;
                var targetRel = new Vector2(0f, curY);
                curY += targetH + gap;

                var anim = StepSlotAnim($"D:{item.Key}", targetRel, targetH, smooth);
                var pos = SnapPixel(origin + anim.Pos);
                var rowH = MathF.Round(anim.Size);
                var max = new Vector2(MathF.Round(pos.X + cardWidth), pos.Y + rowH);
                var rounding = Math.Clamp(rowH * 0.14f, 6f * globalScale, 12f * globalScale);
                var accent = ResolveStateColor(item.AlertKind, item.RemainingSeconds, item.ThresholdSeconds);
                var alpha = item.AlertKind == RuleAlertKind.ActiveHealthy && index > 0 ? 0.94f : 1.0f;

                var bgColor = item.AlertKind switch
                {
                    RuleAlertKind.Expired or RuleAlertKind.Missing => new Vector4(0.22f, 0.06f, 0.09f, (0.88f + pulse * 0.08f) * alpha),
                    RuleAlertKind.Expiring                         => new Vector4(0.16f, 0.12f, 0.07f, 0.90f * alpha),
                    RuleAlertKind.Refreshed                        => new Vector4(0.06f, 0.17f, 0.13f, 0.92f),
                    _                                              => new Vector4(0.06f, 0.08f, 0.12f, 0.86f * alpha)
                };
                drawList.AddRectFilled(pos, max, OmniTheme.Color(bgColor), rounding);

                if (item.AlertKind == RuleAlertKind.Refreshed)
                {
                    drawList.PushClipRect(pos, max, true);
                    var p = EaseOutCubic(item.RefreshProgress);
                    var sweepX = Lerp(pos.X - 52f * globalScale, max.X + 52f * globalScale, p);
                    var sweepW = 38f * globalScale;
                    var slant = 16f * globalScale;
                    var glintAlpha = (1f - p) * 0.44f;
                    var glintCol = OmniTheme.Color(ColorEmerald with { W = glintAlpha });
                    drawList.AddQuadFilled(
                        new Vector2(sweepX - sweepW * 0.5f + slant, pos.Y),
                        new Vector2(sweepX + sweepW * 0.5f + slant, pos.Y),
                        new Vector2(sweepX + sweepW * 0.5f - slant, max.Y),
                        new Vector2(sweepX - sweepW * 0.5f - slant, max.Y),
                        glintCol);
                    drawList.PopClipRect();
                }

                var borderAlpha = item.AlertKind == RuleAlertKind.ActiveHealthy
                    ? 0.20f * alpha
                    : (0.62f + pulse * 0.34f) * alpha;
                var borderThick = item.AlertKind == RuleAlertKind.ActiveHealthy ? 1.1f * globalScale : 1.7f * globalScale;
                drawList.AddRect(pos, max, OmniTheme.Color(accent with { W = borderAlpha }), rounding, ImDrawFlags.None, borderThick);

                var pad = MathF.Round(Math.Clamp(rowH * 0.11f, 4.5f * globalScale, 9f * globalScale));
                var iconPixels = MathF.Round(MathF.Max(20f * globalScale, rowH - pad * 2f));
                var iconPos = new Vector2(pos.X + pad, MathF.Round(pos.Y + (rowH - iconPixels) * 0.5f));
                var iconSize = new Vector2(iconPixels);
                var iconID = ResolveActionIconID(item.ActionID);
                FramedGameIcon.Draw(
                    drawList,
                    iconID,
                    iconPos,
                    iconSize,
                    dimmed: item.AlertKind is RuleAlertKind.Expired or RuleAlertKind.Missing,
                    active: false,
                    drawFrame: true);

                var textLeft = MathF.Round(iconPos.X + iconPixels + 10f * globalScale);
                var textRight = MathF.Round(max.X - 11f * globalScale);
                var availTextW = MathF.Max(40f * globalScale, textRight - textLeft);
                var titleText = BuildDetailedTitle(module, item);
                var valueText = BuildValueReadout(module, item);
                var valueColor = OmniTheme.Color(accent with { W = alpha });
                var titleColor = OmniTheme.Color(new Vector4(0.96f, 0.97f, 1.0f, alpha));

                if (expanded)
                {
                    var titleFont = ResolveCrispFont(rowH * 0.35f, baseFontSize);
                    var valueFont = ResolveCrispFont(rowH * 0.39f, baseFontSize);
                    var valSize = MeasureFontText(valueFont, valueText);
                    if (valSize.X > availTextW * 0.52f)
                    {
                        valueFont = Fonts.GetUIFont();
                        valSize   = MeasureFontText(valueFont, valueText);
                    }

                    var maxTitleW = MathF.Max(28f * globalScale, availTextW - valSize.X - 8f * globalScale);
                    var clippedTitle = TrimToFontWidth(titleFont, titleText, maxTitleW);
                    var titleSize = MeasureFontText(titleFont, clippedTitle);
                    var topMidY = pos.Y + rowH * 0.36f;
                    DrawCrispText(drawList, titleFont, clippedTitle, new Vector2(textLeft, topMidY - titleSize.Y * 0.5f), titleColor, outlined: false);
                    DrawCrispText(drawList, valueFont, valueText, new Vector2(textRight - valSize.X, topMidY - valSize.Y * 0.5f), valueColor, outlined: false);

                    var barH = MathF.Round(Math.Clamp(rowH * 0.11f, 5f * globalScale, 11f * globalScale));
                    var barMin = new Vector2(textLeft, MathF.Round(pos.Y + rowH * 0.78f - barH * 0.5f));
                    var barMax = new Vector2(textRight, barMin.Y + barH);
                    var barRounding = barH * 0.5f;
                    drawList.AddRectFilled(barMin, barMax, OmniTheme.Color(new Vector4(1f, 1f, 1f, 0.13f)), barRounding);

                    var ratio = ComputeProgressRatio(item);
                    if (ratio > 0.01f)
                    {
                        var fillW = MathF.Max(barH, (barMax.X - barMin.X) * ratio);
                        drawList.AddRectFilled(
                            barMin,
                            new Vector2(barMin.X + fillW, barMax.Y),
                            OmniTheme.Color(accent with { W = 0.96f * alpha }),
                            barRounding);
                    }
                    else if (item.AlertKind is RuleAlertKind.Expired or RuleAlertKind.Missing)
                    {
                        drawList.AddRectFilled(
                            barMin,
                            barMax,
                            OmniTheme.Color(ColorCrimson with { W = 0.26f + pulse * 0.34f }),
                            barRounding);
                    }
                }
                else
                {
                    var titleFont = ResolveCrispFont(rowH * 0.40f, baseFontSize);
                    var valueFont = ResolveCrispFont(rowH * 0.42f, baseFontSize);
                    var valSize = MeasureFontText(valueFont, valueText);
                    if (valSize.X > availTextW * 0.50f)
                    {
                        valueFont = Fonts.GetUIFont();
                        valSize   = MeasureFontText(valueFont, valueText);
                    }

                    var maxTitleW = MathF.Max(26f * globalScale, availTextW - valSize.X - 8f * globalScale);
                    var clippedTitle = TrimToFontWidth(titleFont, titleText, maxTitleW);
                    var titleSize = MeasureFontText(titleFont, clippedTitle);
                    var midY = pos.Y + rowH * 0.5f;
                    DrawCrispText(drawList, titleFont, clippedTitle, new Vector2(textLeft, midY - titleSize.Y * 0.5f), titleColor, outlined: false);
                    DrawCrispText(drawList, valueFont, valueText, new Vector2(textRight - valSize.X, midY - valSize.Y * 0.5f), OmniTheme.Color(new Vector4(0.84f, 0.91f, 0.99f, alpha)), outlined: false);
                }
            }
        }

        private void DrawCompactLayout
        (
            DotReminder                      module,
            ImDrawListPtr                    drawList,
            Vector2                          origin,
            Vector2                          areaSize,
            Settings                         config,
            IReadOnlyList<FloatingAlertItem> alerts,
            float                            globalScale,
            float                            dt
        )
        {
            var vertical = config.IsCompactVertical();
            var leadSize = config.CompactIconSize * globalScale;
            var miniSize = leadSize * COMPACT_MINI_RATIO;
            var leadTopPad = MathF.Max(18f * globalScale, leadSize * 0.28f);
            var leadLabelH = MathF.Max(22f * globalScale, leadSize * 0.38f);
            var miniGap = Math.Clamp(leadSize * 0.16f, 7f * globalScale, 20f * globalScale);
            var connectorSpan = MathF.Max(18f * globalScale, leadSize * 0.30f);
            var smooth = isResizingFloating ? 1f : 1f - MathF.Exp(-SPRING_SPEED * dt);
            var baseFontSize = ImGui.GetFontSize();

            Vector2 leadCenter;
            if (!vertical)
            {
                leadCenter = new Vector2(origin.X + 7f * globalScale + leadSize * 0.5f, origin.Y + leadTopPad + leadSize * 0.5f);
            }
            else
            {
                leadCenter = new Vector2(origin.X + areaSize.X * 0.5f, origin.Y + leadTopPad + leadSize * 0.5f);
            }

            if (alerts.Count > 1)
            {
                var arrowCol = OmniTheme.Color(new Vector4(1f, 1f, 1f, 0.34f));
                var arrowR = MathF.Max(4f * globalScale, leadSize * 0.07f);
                if (!vertical)
                {
                    var ax = leadCenter.X + leadSize * 0.5f + connectorSpan * 0.5f;
                    var ay = leadCenter.Y;
                    drawList.AddLine(new Vector2(ax + arrowR * 0.7f, ay - arrowR), new Vector2(ax - arrowR * 0.3f, ay), arrowCol, 1.6f * globalScale);
                    drawList.AddLine(new Vector2(ax - arrowR * 0.3f, ay), new Vector2(ax + arrowR * 0.7f, ay + arrowR), arrowCol, 1.6f * globalScale);
                }
                else
                {
                    var ax = leadCenter.X;
                    var ay = leadCenter.Y + leadSize * 0.5f + leadLabelH + connectorSpan * 0.38f;
                    drawList.AddLine(new Vector2(ax - arrowR, ay + arrowR * 0.7f), new Vector2(ax, ay - arrowR * 0.3f), arrowCol, 1.6f * globalScale);
                    drawList.AddLine(new Vector2(ax, ay - arrowR * 0.3f), new Vector2(ax + arrowR, ay + arrowR * 0.7f), arrowCol, 1.6f * globalScale);
                }
            }

            // 逆序绘制确保最急 #0 主焦图标始终处于最顶层。
            for (var index = alerts.Count - 1; index >= 0; index--)
            {
                var item = alerts[index];
                var isLead = index == 0;
                var targetSize = isLead ? leadSize : miniSize;
                Vector2 targetCenter;
                if (isLead)
                {
                    targetCenter = leadCenter;
                }
                else if (!vertical)
                {
                    var miniStartX = leadCenter.X + leadSize * 0.5f + connectorSpan + miniSize * 0.5f;
                    targetCenter = new Vector2(miniStartX + (index - 1) * (miniSize + miniGap), leadCenter.Y + 2f * globalScale);
                }
                else
                {
                    var miniStartY = leadCenter.Y + leadSize * 0.5f + leadLabelH + connectorSpan + miniSize * 0.5f;
                    targetCenter = new Vector2(leadCenter.X, miniStartY + (index - 1) * (miniSize + miniGap + 8f * globalScale));
                }

                var anim = StepSlotAnim($"C:{item.Key}", targetCenter - origin, targetSize, smooth);
                var center = SnapPixel(origin + anim.Pos);
                var sz = MathF.Round(anim.Size);
                var iconPos = SnapPixel(center - new Vector2(sz * 0.5f));
                var iconSize = new Vector2(sz);
                var accent = ResolveStateColor(item.AlertKind, item.RemainingSeconds, item.ThresholdSeconds);
                var iconID = ResolveActionIconID(item.ActionID);

                if (isLead)
                {
                    if (item.AlertKind == RuleAlertKind.Refreshed)
                    {
                        var p = EaseOutCubic(item.RefreshProgress);
                        drawList.AddCircle(
                            center,
                            sz * 0.55f + p * 20f * globalScale,
                            OmniTheme.Color(ColorEmerald with { W = (1f - p) * 0.85f }),
                            28,
                            MathF.Max(1.4f, 2.4f * (1f - p * 0.5f) * globalScale));
                    }

                    FramedGameIcon.Draw(
                        drawList,
                        iconID,
                        iconPos,
                        iconSize,
                        dimmed: item.AlertKind is RuleAlertKind.Expired or RuleAlertKind.Missing,
                        active: false,
                        drawFrame: true);

                    var framePad = new Vector2(2.2f * globalScale);
                    var frameAlpha = item.AlertKind == RuleAlertKind.ActiveHealthy ? 0.42f : 0.92f;
                    var frameThick = item.AlertKind == RuleAlertKind.ActiveHealthy ? 1.5f * globalScale : 2.4f * globalScale;
                    drawList.AddRect(iconPos - framePad, iconPos + iconSize + framePad, OmniTheme.Color(accent with { W = frameAlpha }), 7f * globalScale, ImDrawFlags.None, frameThick);

                    if (item.IsFocusTarget || !string.IsNullOrEmpty(item.TargetName))
                    {
                        var topTag = item.IsFocusTarget
                            ? OmniLoc.Get(module, "Feature.DotReminder.Badge.Focus")
                            : item.TargetName;
                        var tagFont = Fonts.GetUIFont();
                        var tagSize = MeasureFontText(tagFont, topTag);
                        DrawCrispText(
                            drawList,
                            tagFont,
                            topTag,
                            new Vector2(center.X - tagSize.X * 0.5f, iconPos.Y - tagSize.Y - 3f * globalScale),
                            OmniTheme.Color(new Vector4(0.92f, 0.95f, 1f, 0.98f)),
                            outlined: true);
                    }

                    var readout = BuildValueReadout(module, item);
                    var readoutFont = ResolveCrispFont(sz * 0.34f, baseFontSize);
                    var rSize = MeasureFontText(readoutFont, readout);
                    DrawCrispText(
                        drawList,
                        readoutFont,
                        readout,
                        new Vector2(center.X - rSize.X * 0.5f, iconPos.Y + sz + 4f * globalScale),
                        OmniTheme.Color(accent),
                        outlined: true);
                }
                else
                {
                    FramedGameIcon.Draw(
                        drawList,
                        iconID,
                        iconPos,
                        iconSize,
                        dimmed: item.AlertKind is RuleAlertKind.Expired or RuleAlertKind.Missing,
                        active: false,
                        drawFrame: true);

                    if (item.AlertKind is RuleAlertKind.Expiring or RuleAlertKind.Expired or RuleAlertKind.Missing)
                    {
                        var pad = new Vector2(1.8f * globalScale);
                        drawList.AddRect(iconPos - pad, iconPos + iconSize + pad, OmniTheme.Color(accent with { W = 0.85f }), 5f * globalScale, ImDrawFlags.None, 1.8f * globalScale);
                    }

                    var barMin = new Vector2(iconPos.X, iconPos.Y + sz + 3f * globalScale);
                    var barMax = new Vector2(iconPos.X + sz, barMin.Y + 3.5f * globalScale);
                    drawList.AddRectFilled(barMin, barMax, OmniTheme.Color(new Vector4(1f, 1f, 1f, 0.16f)), 1.8f * globalScale);
                    var ratio = ComputeProgressRatio(item);
                    if (ratio > 0.02f)
                    {
                        drawList.AddRectFilled(barMin, new Vector2(barMin.X + sz * ratio, barMax.Y), OmniTheme.Color(accent with { W = 0.94f }), 1.8f * globalScale);
                    }

                    if (item.AlertKind == RuleAlertKind.Refreshed)
                    {
                        DrawVectorCheckmark(drawList, center, MathF.Max(7f * globalScale, sz * 0.24f), ColorEmerald, globalScale);
                    }
                    else
                    {
                        var miniText = item.AlertKind switch
                        {
                            RuleAlertKind.Expired  => OmniLoc.Get(module, "Feature.DotReminder.Status.Expired"),
                            RuleAlertKind.Missing  => OmniLoc.Get(module, "Feature.DotReminder.Status.Missing"),
                            RuleAlertKind.Expiring => item.RemainingSeconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                            _                      => ((int)MathF.Ceiling(item.RemainingSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        };
                        var miniFont = sz >= 56f * globalScale ? Fonts.GetUIFont(1.22f) : Fonts.GetUIFont();
                        var miniSizeText = MeasureFontText(miniFont, miniText);
                        var miniCol = item.AlertKind == RuleAlertKind.ActiveHealthy
                            ? OmniTheme.Color(new Vector4(0.97f, 0.98f, 1f, 0.98f))
                            : OmniTheme.Color(accent);
                        DrawCrispText(
                            drawList,
                            miniFont,
                            miniText,
                            new Vector2(center.X - miniSizeText.X * 0.5f, center.Y - miniSizeText.Y * 0.5f),
                            miniCol,
                            outlined: true);
                    }
                }
            }
        }

        private void DrawPartyStrip
        (
            DotReminder                 module,
            ImDrawListPtr               drawList,
            Vector2                     origin,
            IReadOnlyList<PartyDotItem> partyDots,
            float                       partyScale,
            float                       preferredStripWidth
        )
        {
            var cols = Math.Min(partyDots.Count, MAX_PARTY_CHIPS_PER_ROW);
            var gap = MathF.Round(PARTY_CHIP_GAP * partyScale);
            var chipW = ResolvePartyChipWidth(cols, partyScale, gap, preferredStripWidth);
            var chipH = MathF.Round(PARTY_CHIP_HEIGHT * partyScale);
            var chipFont = ResolveCrispFont(chipH * 0.56f, ImGui.GetFontSize());
            var iconS = MathF.Round(MathF.Max(14f, chipH - 8f * partyScale));

            for (var index = 0; index < partyDots.Count; index++)
            {
                var colIdx = index % MAX_PARTY_CHIPS_PER_ROW;
                var rowIdx = index / MAX_PARTY_CHIPS_PER_ROW;
                var pos = SnapPixel(new Vector2(origin.X + colIdx * (chipW + gap), origin.Y + rowIdx * (chipH + gap)));
                var max = pos + new Vector2(chipW, chipH);
                var item = partyDots[index];

                var accent = ResolveStateColor(item.AlertKind, item.RemainingSeconds, DEFAULT_THRESHOLD_SECONDS);
                var urgent = item.AlertKind is RuleAlertKind.Expired or RuleAlertKind.Expiring;

                var bg = urgent
                    ? new Vector4(0.20f, 0.07f, 0.11f, 0.90f)
                    : new Vector4(0.06f, 0.08f, 0.12f, 0.84f);
                drawList.AddRectFilled(pos, max, OmniTheme.Color(bg), 6f * partyScale);
                drawList.AddRect(pos, max, OmniTheme.Color(accent with { W = urgent ? 0.82f : 0.30f }), 6f * partyScale, ImDrawFlags.None, 1.2f);

                var jobPos = new Vector2(MathF.Round(pos.X + 6f * partyScale), MathF.Round(pos.Y + (chipH - iconS) * 0.5f));
                FramedGameIcon.Draw(drawList, CLASS_JOB_ICON_BASE + item.ClassJobID, jobPos, new Vector2(iconS), drawFrame: false);

                var skillPos = new Vector2(MathF.Round(jobPos.X + iconS + 4f * partyScale), jobPos.Y);
                FramedGameIcon.Draw(drawList, ResolveActionIconID(item.ActionID), skillPos, new Vector2(iconS), drawFrame: false);

                var timerText = item.AlertKind switch
                {
                    RuleAlertKind.Refreshed => OmniLoc.Get(module, "Feature.DotReminder.Status.Refreshed"),
                    RuleAlertKind.Expired   => $"{OmniLoc.Get(module, "Feature.DotReminder.Status.Expired")}+{OmniNumberFormatter.FormatSeconds(item.ExpiredElapsedSeconds, "F1")}",
                    RuleAlertKind.Expiring  => OmniNumberFormatter.FormatSeconds(MathF.Max(0.1f, item.RemainingSeconds), "F1"),
                    _                       => OmniNumberFormatter.FormatSeconds(MathF.Ceiling(item.RemainingSeconds), "F0")
                };
                var timerSize = MeasureFontText(chipFont, timerText);
                var nameX = MathF.Round(skillPos.X + iconS + 6f * partyScale);
                var maxNameW = MathF.Max(22f * partyScale, max.X - 7f * partyScale - timerSize.X - nameX - 5f * partyScale);
                var nameText = TrimToFontWidth(chipFont, item.MemberName, maxNameW);
                var nameSize = MeasureFontText(chipFont, nameText);
                var textMidY = pos.Y + chipH * 0.5f;
                DrawCrispText(drawList, chipFont, nameText, new Vector2(nameX, textMidY - nameSize.Y * 0.5f), OmniTheme.Color(new Vector4(0.92f, 0.95f, 1.0f, 0.97f)), outlined: false);
                DrawCrispText(drawList, chipFont, timerText, new Vector2(max.X - 7f * partyScale - timerSize.X, textMidY - timerSize.Y * 0.5f), OmniTheme.Color(accent), outlined: false);
            }
        }

        private static void DrawUnlockFrame
        (
            DotReminder   module,
            ImDrawListPtr drawList,
            Vector2       winPos,
            Vector2       winSize,
            float         globalScale,
            bool          gripHighlighted
        )
        {
            // 边框与窗口尺寸均取整并向内缩进，避免 ImGui 窗口裁剪区切掉边缘像素导致四边粗细不一。
            var stroke = MathF.Max(1f, MathF.Round(globalScale));
            var inset = MathF.Max(2f, stroke + 1f);
            var min = new Vector2(MathF.Floor(winPos.X) + inset, MathF.Floor(winPos.Y) + inset);
            var max = new Vector2(MathF.Floor(winPos.X + winSize.X) - inset, MathF.Floor(winPos.Y + winSize.Y) - inset);
            var rounding = MathF.Round(8f * globalScale);
            var borderCol = OmniTheme.Color(ColorCyan with { W = gripHighlighted ? 0.94f : 0.78f });
            drawList.AddRect(min, max, borderCol, rounding, ImDrawFlags.RoundCornersAll, stroke);

            // 右下角宽高拖拽手柄（三条斜纹 + 悬停高亮）。
            var gripCol = OmniTheme.Color((gripHighlighted ? new Vector4(0.78f, 0.96f, 1f, 1f) : ColorCyan) with { W = gripHighlighted ? 1f : 0.78f });
            var gripThick = gripHighlighted ? MathF.Max(2f, stroke + 1f) : stroke;
            var corner = max - new Vector2(MathF.Round(4f * globalScale), MathF.Round(4f * globalScale));
            var step1 = MathF.Round(12f * globalScale);
            var step2 = MathF.Round(8f * globalScale);
            var step3 = MathF.Round(4f * globalScale);
            drawList.AddLine(new Vector2(corner.X - step1, corner.Y), new Vector2(corner.X, corner.Y - step1), gripCol, gripThick);
            drawList.AddLine(new Vector2(corner.X - step2, corner.Y), new Vector2(corner.X, corner.Y - step2), gripCol, gripThick);
            drawList.AddLine(new Vector2(corner.X - step3, corner.Y), new Vector2(corner.X, corner.Y - step3), gripCol, gripThick);

            var label = OmniLoc.Get(module, "Feature.DotReminder.Preview.DragShort");
            var hintFont = Fonts.GetUIFont();
            var maxLabelW = MathF.Max(40f * globalScale, (max.X - min.X) - 40f * globalScale);
            var clipped = TrimToFontWidth(hintFont, label, maxLabelW);
            var textSize = MeasureFontText(hintFont, clipped);
            var pos = new Vector2(min.X + ((max.X - min.X) - textSize.X) * 0.5f, max.Y - textSize.Y - MathF.Round(4f * globalScale));
            DrawCrispText(drawList, hintFont, clipped, pos, OmniTheme.Color(ColorCyan with { W = 0.96f }), outlined: true);
        }

        private static void DrawVectorCheckmark
        (
            ImDrawListPtr drawList,
            Vector2       center,
            float         radius,
            Vector4       color,
            float         globalScale
        )
        {
            var p0 = SnapPixel(new Vector2(center.X - radius * 0.85f, center.Y + radius * 0.05f));
            var p1 = SnapPixel(new Vector2(center.X - radius * 0.20f, center.Y + radius * 0.72f));
            var p2 = SnapPixel(new Vector2(center.X + radius * 0.95f, center.Y - radius * 0.65f));
            var stroke = MathF.Max(2f, MathF.Round(2.6f * globalScale));
            var shadow = OmniTheme.Color(KnownColor.Black.ToVector4() with { W = 0.90f });
            var fill = OmniTheme.Color(color);
            drawList.AddLine(p0, p1, shadow, stroke + 2f);
            drawList.AddLine(p1, p2, shadow, stroke + 2f);
            drawList.AddLine(p0, p1, fill, stroke);
            drawList.AddLine(p1, p2, fill, stroke);
        }

        private static float ResolveDetailedCompactHeight
        (
            float expandedH,
            float globalScale
        ) =>
            MathF.Max(34f * globalScale, expandedH * DETAILED_COMPACT_RATIO);

        private static float ResolveDetailedGap
        (
            float expandedH,
            float globalScale
        ) =>
            Math.Clamp(expandedH * DETAILED_GAP_RATIO, 5f * globalScale, 14f * globalScale);

        private static float ComputeDetailedHeightUnits(IReadOnlyList<FloatingAlertItem> alerts)
        {
            var units = 0f;
            for (var index = 0; index < alerts.Count; index++)
            {
                units += IsDetailedExpanded(alerts[index], index) ? 1f : DETAILED_COMPACT_RATIO;
                if (index > 0)
                {
                    units += DETAILED_GAP_RATIO;
                }
            }

            return MathF.Max(1f, units);
        }

        private static float ResolvePartyScale
        (
            Settings config,
            float    globalScale
        )
        {
            var factor = config.OverlayStyle == OverlayDisplayStyle.Detailed
                ? config.DetailedRowHeight / DEFAULT_DETAILED_ROW_HEIGHT
                : config.CompactIconSize / DEFAULT_COMPACT_ICON_SIZE;
            return Math.Clamp(factor, 0.85f, 1.65f) * globalScale;
        }

        private SpringSlotState StepSlotAnim
        (
            string  key,
            Vector2 targetPos,
            float   targetSize,
            float   smooth
        )
        {
            if (!animSlots.TryGetValue(key, out var slot))
            {
                slot = new SpringSlotState
                {
                    Pos  = targetPos,
                    Size = targetSize
                };
            }
            else
            {
                slot.Pos  = Vector2.Lerp(slot.Pos, targetPos, smooth);
                slot.Size = Lerp(slot.Size, targetSize, smooth);
            }

            slot.AgeSeconds = 0f;
            animSlots[key]  = slot;
            return slot;
        }

        private void PruneStaleAnimations(float dt)
        {
            if (animSlots.Count == 0)
            {
                return;
            }

            staleAnimKeys.Clear();
            foreach (var (key, value) in animSlots)
            {
                var updated = value;
                updated.AgeSeconds += dt;
                if (updated.AgeSeconds > 2.5f)
                {
                    staleAnimKeys.Add(key);
                }
                else
                {
                    animSlots[key] = updated;
                }
            }

            for (var index = 0; index < staleAnimKeys.Count; index++)
            {
                animSlots.Remove(staleAnimKeys[index]);
            }
        }

        private void InitializePreviewSimulation()
        {
            previewSkills =
            [
                new("prev:1", PREVIEW_ACTION_1, PREVIEW_STATUS_1, 10f, 2.8f, 3.0f, autoRefreshBeforeBreak: true),
                new("prev:2", PREVIEW_ACTION_2, PREVIEW_STATUS_2, 12f, 6.4f, 3.0f, autoRefreshBeforeBreak: false)
            ];
            previewMates =
            [
                new(1001, 40, ACTION_EUKRASIAN_DOSIS_III, "H2", 5.2f, 2.4f),
                new(1002, 23, 7407, "D3", 5.8f, 0f) { ExpiredElapsed = 1.2f }
            ];
        }

        private void StepPreviewSimulation
        (
            float    dt,
            Settings config
        )
        {
            if (previewSkills is null || previewMates is null)
            {
                InitializePreviewSimulation();
            }

            previewAlerts.Clear();
            for (var index = 0; index < previewSkills!.Length; index++)
            {
                ref var sk = ref previewSkills[index];
                var loopDuration = config.OnlyShowUrgent ? 3.2f : sk.Duration;
                if (sk.RefreshedRemaining > 0f)
                {
                    sk.RefreshedRemaining = MathF.Max(0f, sk.RefreshedRemaining - dt);
                }
                else if (sk.Remaining > 0f)
                {
                    sk.Remaining = MathF.Max(0f, sk.Remaining - dt);
                    if (config.OnlyShowUrgent && sk.Remaining > loopDuration)
                    {
                        sk.Remaining = loopDuration;
                    }

                    if (sk.AutoRefreshBeforeBreak && sk.Remaining <= 0.35f)
                    {
                        sk.Remaining          = loopDuration;
                        sk.ExpiredElapsed     = 0f;
                        sk.RefreshedRemaining = REFRESH_FEEDBACK_SECONDS;
                    }
                }
                else
                {
                    sk.ExpiredElapsed += dt;
                    if (sk.ExpiredElapsed >= 2.4f)
                    {
                        sk.Remaining          = loopDuration;
                        sk.ExpiredElapsed     = 0f;
                        sk.RefreshedRemaining = REFRESH_FEEDBACK_SECONDS;
                    }
                }

                var state = sk.RefreshedRemaining > 0f
                    ? RuleAlertKind.Refreshed
                    : sk.Remaining <= 0f
                        ? RuleAlertKind.Expired
                        : sk.Remaining <= sk.Threshold
                            ? RuleAlertKind.Expiring
                            : RuleAlertKind.ActiveHealthy;

                var refreshProg = sk.RefreshedRemaining > 0f
                    ? Math.Clamp(1f - sk.RefreshedRemaining / REFRESH_FEEDBACK_SECONDS, 0f, 1f)
                    : 0f;

                previewAlerts.Add(new(
                    sk.Key,
                    sk.ActionID,
                    sk.StatusID,
                    ResolveAlertObjectName(sk.ActionID, sk.StatusID),
                    string.Empty,
                    state,
                    sk.Remaining,
                    sk.Threshold,
                    sk.Duration,
                    sk.ExpiredElapsed,
                    refreshProg,
                    false));
            }

            previewAlerts.Sort(static (left, right) => ComputeAlertSortKey(left).CompareTo(ComputeAlertSortKey(right)));

            previewParty.Clear();
            if (config.MonitorPartyDots)
            {
                for (var index = 0; index < previewMates!.Length; index++)
                {
                    ref var mate = ref previewMates[index];
                    if (mate.RefreshedRemaining > 0f)
                    {
                        mate.RefreshedRemaining = MathF.Max(0f, mate.RefreshedRemaining - dt);
                    }
                    else if (mate.Remaining > 0f)
                    {
                        mate.Remaining = MathF.Max(0f, mate.Remaining - dt);
                    }
                    else
                    {
                        mate.ExpiredElapsed += dt;
                        if (mate.ExpiredElapsed >= 2.6f)
                        {
                            mate.Remaining          = mate.Duration;
                            mate.ExpiredElapsed     = 0f;
                            mate.RefreshedRemaining = REFRESH_FEEDBACK_SECONDS;
                        }
                    }

                    var state = mate.RefreshedRemaining > 0f
                        ? RuleAlertKind.Refreshed
                        : mate.Remaining <= 0f
                            ? RuleAlertKind.Expired
                            : mate.Remaining <= DEFAULT_THRESHOLD_SECONDS
                                ? RuleAlertKind.Expiring
                                : RuleAlertKind.ActiveHealthy;

                    previewParty.Add(new(
                        mate.EntityID,
                        mate.ClassJobID,
                        mate.ActionID,
                        mate.Name,
                        state,
                        mate.Remaining,
                        mate.ExpiredElapsed));
                }

                previewParty.Sort(ComparePartyDots);
            }
        }

        private static bool IsDetailedExpanded
        (
            FloatingAlertItem item,
            int               rank
        ) =>
            rank == 0 || item.AlertKind != RuleAlertKind.ActiveHealthy;

        private static string BuildDetailedTitle
        (
            DotReminder       module,
            FloatingAlertItem item
        )
        {
            if (item.IsFocusTarget)
            {
                var focus = OmniLoc.Get(module, "Feature.DotReminder.Badge.Focus");
                return string.IsNullOrEmpty(item.TargetName)
                    ? $"[{focus}] {item.Label}"
                    : $"{item.Label} · {focus}";
            }

            return string.IsNullOrEmpty(item.TargetName)
                ? item.Label
                : $"{item.Label} · {item.TargetName}";
        }

        private static string BuildValueReadout
        (
            DotReminder       module,
            FloatingAlertItem item
        ) =>
            item.AlertKind switch
            {
                RuleAlertKind.Expiring  => OmniNumberFormatter.FormatSeconds(MathF.Max(0.1f, item.RemainingSeconds), "F1"),
                RuleAlertKind.Expired   => item.ExpiredElapsedSeconds >= 0.1f
                    ? $"{OmniLoc.Get(module, "Feature.DotReminder.Status.Expired")} +{OmniNumberFormatter.FormatSeconds(item.ExpiredElapsedSeconds, "F1")}"
                    : OmniLoc.Get(module, "Feature.DotReminder.Status.Expired"),
                RuleAlertKind.Missing   => OmniLoc.Get(module, "Feature.DotReminder.Status.Missing"),
                RuleAlertKind.Refreshed => OmniLoc.Get(module, "Feature.DotReminder.Status.Refreshed"),
                _                       => OmniNumberFormatter.FormatSeconds(MathF.Ceiling(item.RemainingSeconds), "F0")
            };

        private static float ComputeProgressRatio(FloatingAlertItem item) =>
            item.AlertKind switch
            {
                RuleAlertKind.Refreshed => 1f,
                RuleAlertKind.Expired or RuleAlertKind.Missing => 0f,
                RuleAlertKind.Expiring => Math.Clamp(item.RemainingSeconds / MathF.Max(0.1f, item.ThresholdSeconds), 0f, 1f),
                _ => Math.Clamp(item.RemainingSeconds / MathF.Max(1f, item.MaxDurationSeconds), 0f, 1f)
            };

        private static Vector4 ResolveStateColor
        (
            RuleAlertKind kind,
            float         remainingSeconds,
            float         thresholdSeconds
        ) =>
            kind switch
            {
                RuleAlertKind.Refreshed => ColorEmerald,
                RuleAlertKind.Expired or RuleAlertKind.Missing => ColorCrimson,
                RuleAlertKind.Expiring => Vector4.Lerp(
                    ColorGold,
                    ColorEmber,
                    Math.Clamp((thresholdSeconds - remainingSeconds) / MathF.Max(0.5f, thresholdSeconds * 0.72f), 0f, 1f)),
                _ => ColorCyan
            };

        // 固定三档离散字号复用 TreeTools 独立字体图集，保证 1:1 栅格化清晰度且不因拖拽产生图集暴涨。
        private static IFontHandle ResolveCrispFont
        (
            float targetPixels,
            float baseFontSize
        )
        {
            var ratio = targetPixels / MathF.Max(1f, baseFontSize);
            if (ratio <= 1.11f)
            {
                return Fonts.GetUIFont();
            }

            return ratio <= 1.35f
                ? Fonts.GetUIFont(1.22f)
                : Fonts.GetUIFont(1.48f);
        }

        private static Vector2 MeasureFontText
        (
            IFontHandle fontHandle,
            string      text
        )
        {
            using var pushed = fontHandle.Push();
            return ImGui.CalcTextSize(text);
        }

        private static string TrimToFontWidth
        (
            IFontHandle fontHandle,
            string      text,
            float       maxWidth
        )
        {
            using var pushed = fontHandle.Push();
            if (string.IsNullOrEmpty(text) || ImGui.CalcTextSize(text).X <= maxWidth)
            {
                return text;
            }

            for (var len = text.Length - 1; len > 1; len--)
            {
                var candidate = text[..len] + "…";
                if (ImGui.CalcTextSize(candidate).X <= maxWidth)
                {
                    return candidate;
                }
            }

            return text[..1] + "…";
        }

        private static void DrawCrispText
        (
            ImDrawListPtr drawList,
            IFontHandle   fontHandle,
            string        text,
            Vector2       position,
            uint          color,
            bool          outlined
        )
        {
            using var pushed = fontHandle.Push();
            var snapped = SnapPixel(position);
            if (outlined)
            {
                var outline = OmniTheme.Color(KnownColor.Black.ToVector4() with { W = 0.90f });
                drawList.AddText(snapped + new Vector2(-1f, 0f), outline, text);
                drawList.AddText(snapped + new Vector2(1f, 0f), outline, text);
                drawList.AddText(snapped + new Vector2(0f, -1f), outline, text);
                drawList.AddText(snapped + new Vector2(0f, 1f), outline, text);
            }

            drawList.AddText(snapped, color, text);
        }

        private static Vector2 SnapPixel(Vector2 value) =>
            new(MathF.Round(value.X), MathF.Round(value.Y));

        private static uint ResolveActionIconID(uint actionID) =>
            actionID != 0 && LuminaGetter.TryGetRow<LuminaAction>(actionID, out var row)
                ? row.Icon
                : 0u;

        private static Vector2 ClampToViewport
        (
            Vector2          position,
            Vector2          size,
            ImGuiViewportPtr viewport
        )
        {
            var min = viewport.Pos;
            var max = viewport.Pos + Vector2.Max(Vector2.Zero, viewport.Size - size);
            return Vector2.Clamp(position, min, max);
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * t;

        private static float EaseOutCubic(float t)
        {
            var inv = 1f - Math.Clamp(t, 0f, 1f);
            return 1f - inv * inv * inv;
        }

        private struct SpringSlotState
        {
            public Vector2 Pos;
            public float   Size;
            public float   AgeSeconds;
        }

        private struct PreviewSkillState
        (
            string key,
            uint   actionID,
            uint   statusID,
            float  duration,
            float  remaining,
            float  threshold,
            bool   autoRefreshBeforeBreak
        )
        {
            public readonly string Key                    = key;
            public readonly uint   ActionID               = actionID;
            public readonly uint   StatusID               = statusID;
            public readonly float  Duration               = duration;
            public readonly float  Threshold              = threshold;
            public readonly bool   AutoRefreshBeforeBreak = autoRefreshBeforeBreak;
            public          float  Remaining              = remaining;
            public          float  ExpiredElapsed;
            public          float  RefreshedRemaining;
        }

        private struct PreviewPartyState
        (
            uint   entityID,
            uint   classJobID,
            uint   actionID,
            string name,
            float  duration,
            float  remaining
        )
        {
            public readonly uint   EntityID   = entityID;
            public readonly uint   ClassJobID = classJobID;
            public readonly uint   ActionID   = actionID;
            public readonly string Name       = name;
            public readonly float  Duration   = duration;
            public          float  Remaining  = remaining;
            public          float  ExpiredElapsed;
            public          float  RefreshedRemaining;
        }

        #region 常量

        private const float  DETAILED_COMPACT_RATIO   = 0.74f;
        private const float  DETAILED_GAP_RATIO       = 0.14f;
        private const float  COMPACT_MINI_RATIO       = 0.66f;
        private const float  PARTY_CHIP_WIDTH         = 168f;
        private const float  PARTY_CHIP_HEIGHT        = 30f;
        private const float  PARTY_CHIP_GAP           = 7f;
        private const int    MAX_PARTY_CHIPS_PER_ROW  = 2;
        private const uint   CLASS_JOB_ICON_BASE      = 62100u;
        private const float  SPRING_SPEED             = 12f;
        private const double PULSE_FREQUENCY_HZ       = 2.2d;
        private const uint   PREVIEW_ACTION_1         = 16532;
        private const uint   PREVIEW_STATUS_1         = 1871;
        private const uint   PREVIEW_ACTION_2         = 7406;
        private const uint   PREVIEW_STATUS_2         = 1200;

        private static readonly Vector4 ColorGold    = new(0.96f, 0.77f, 0.33f, 1.0f);
        private static readonly Vector4 ColorEmber   = new(1.00f, 0.44f, 0.27f, 1.0f);
        private static readonly Vector4 ColorCrimson = new(0.96f, 0.26f, 0.33f, 1.0f);
        private static readonly Vector4 ColorEmerald = new(0.20f, 0.88f, 0.63f, 1.0f);
        private static readonly Vector4 ColorCyan    = new(0.36f, 0.78f, 1.00f, 1.0f);

        #endregion
    }
}
