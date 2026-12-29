using System.Diagnostics;
using System.Drawing;
using FFXIVClientStructs.FFXIV.Client.UI;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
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
        private          long                                lastFrameTicks;
        private          double                              elapsedSeconds;
        private          bool                                syncUnlockedPosition = true;
        private          bool                                wasUnlocked;
        private          bool                                wasDraggingFloating;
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
            if (isEditingHud || !config.ShowFloatingAlert)
            {
                wasUnlocked         = false;
                wasDraggingFloating = false;
                return false;
            }

            var nowTicks = Stopwatch.GetTimestamp();
            var dt = lastFrameTicks == 0
                ? 0.016f
                : Math.Clamp((float)Stopwatch.GetElapsedTime(lastFrameTicks, nowTicks).TotalSeconds, 0.001f, 0.05f);
            lastFrameTicks = nowTicks;
            elapsedSeconds += dt;

            var isUnlocked = !config.LockFloatingAlert;
            var usePreview = (interactivePreviewActive || isUnlocked) && liveAlerts.Count == 0 && livePartyDots.Count == 0;

            IReadOnlyList<FloatingAlertItem> alerts;
            IReadOnlyList<PartyDotItem> partyDots;
            if (usePreview)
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
            var viewport = ImGui.GetMainViewport();
            var viewportCenter = viewport.Pos + viewport.Size * 0.5f;
            var scale = Math.Clamp(config.FloatingAlertScale, MIN_FLOATING_ALERT_SCALE, MAX_FLOATING_ALERT_SCALE) * ImGuiHelpers.GlobalScale;

            var mainSize = MeasureMainContent(config, alerts, scale);
            var partySize = MeasurePartyStrip(partyDots, scale);
            var partyGap = partyDots.Count > 0 && alerts.Count > 0 ? 10f * scale : 0f;
            var contentWidth = MathF.Max(mainSize.X, partySize.X);
            var contentHeight = mainSize.Y + partyGap + partySize.Y;
            if (contentWidth < 60f * scale)
            {
                contentWidth = 180f * scale;
            }

            if (contentHeight < 40f * scale)
            {
                contentHeight = 56f * scale;
            }

            var pad = new Vector2(10f, 10f) * scale;
            var dragFooter = isUnlocked ? 16f * scale : 0f;
            var windowSize = new Vector2(contentWidth, contentHeight + dragFooter) + pad * 2f;
            var referenceSize = lastWindowSize.X > 1f && lastWindowSize.Y > 1f ? lastWindowSize : windowSize;

            var desiredPos = ClampToViewport(
                viewportCenter + config.FloatingAlertOffset - referenceSize * 0.5f,
                referenceSize,
                viewport);

            if (isUnlocked && (!wasUnlocked || syncUnlockedPosition))
            {
                ImGui.SetNextWindowPos(desiredPos, ImGuiCond.Always);
                syncUnlockedPosition = false;
            }
            else if (!isUnlocked)
            {
                ImGui.SetNextWindowPos(desiredPos, ImGuiCond.Always);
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
                    return false;
                }

                var winPos = ImGui.GetWindowPos();
                var drawList = ImGui.GetWindowDrawList();
                var origin = winPos + pad;

                if (alerts.Count > 0)
                {
                    var mainOffsetX = (contentWidth - mainSize.X) * 0.5f;
                    var mainOrigin = new Vector2(origin.X + mainOffsetX, origin.Y);
                    if (config.LayoutStyle == AlertLayoutStyle.Detailed)
                    {
                        DrawDetailedLayout(module, drawList, mainOrigin, mainSize.X, alerts, scale, dt);
                    }
                    else
                    {
                        DrawCompactLayout(module, drawList, mainOrigin, mainSize, alerts, config.CompactVertical, scale, dt);
                    }
                }

                if (partyDots.Count > 0)
                {
                    var partyOrigin = new Vector2(
                        origin.X + (contentWidth - partySize.X) * 0.5f,
                        origin.Y + mainSize.Y + partyGap);
                    DrawPartyStrip(module, drawList, partyOrigin, partyDots, scale);
                }

                if (isUnlocked)
                {
                    DrawUnlockFrame(module, drawList, winPos, windowSize, scale);
                }

                PruneStaleAnimations(dt);

                var currentSize = ImGui.GetWindowSize();
                lastWindowSize = currentSize;

                if (isUnlocked)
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
                else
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
            float                            scale
        )
        {
            if (alerts.Count == 0)
            {
                return Vector2.Zero;
            }

            if (config.LayoutStyle == AlertLayoutStyle.Detailed)
            {
                var width = DETAILED_CARD_WIDTH * scale;
                var gap = DETAILED_ROW_GAP * scale;
                var totalH = 0f;
                for (var index = 0; index < alerts.Count; index++)
                {
                    var expanded = IsDetailedExpanded(alerts[index], index);
                    totalH += (expanded ? DETAILED_EXPANDED_HEIGHT : DETAILED_COMPACT_HEIGHT) * scale;
                    if (index > 0)
                    {
                        totalH += gap;
                    }
                }

                return new Vector2(width, totalH);
            }

            var leadSize = COMPACT_LEAD_ICON * scale;
            var miniSize = COMPACT_MINI_ICON * scale;
            var tailCount = Math.Max(0, alerts.Count - 1);
            var leadLabelH = 18f * scale;
            var leadTopPad = 14f * scale;

            if (!config.CompactVertical)
            {
                var connectorW = tailCount > 0 ? 18f * scale : 0f;
                var miniGap = 9f * scale;
                var tailW = tailCount > 0 ? tailCount * miniSize + (tailCount - 1) * miniGap : 0f;
                var width = leadSize + connectorW + tailW + 12f * scale;
                var height = leadTopPad + leadSize + leadLabelH + 4f * scale;
                return new Vector2(width, height);
            }
            else
            {
                var connectorH = tailCount > 0 ? 16f * scale : 0f;
                var miniGap = 10f * scale;
                var miniRowH = miniSize + 6f * scale;
                var tailH = tailCount > 0 ? tailCount * miniRowH + (tailCount - 1) * miniGap : 0f;
                var width = MathF.Max(leadSize + 24f * scale, miniSize + 24f * scale);
                var height = leadTopPad + leadSize + leadLabelH + connectorH + tailH + 4f * scale;
                return new Vector2(width, height);
            }
        }

        private static Vector2 MeasurePartyStrip
        (
            IReadOnlyList<PartyDotItem> partyDots,
            float                       scale
        )
        {
            if (partyDots.Count == 0)
            {
                return Vector2.Zero;
            }

            var chipW = PARTY_CHIP_WIDTH * scale;
            var chipH = PARTY_CHIP_HEIGHT * scale;
            var gap = PARTY_CHIP_GAP * scale;
            var cols = Math.Min(partyDots.Count, MAX_PARTY_CHIPS_PER_ROW);
            var rows = (partyDots.Count + MAX_PARTY_CHIPS_PER_ROW - 1) / MAX_PARTY_CHIPS_PER_ROW;
            var width = cols * chipW + Math.Max(0, cols - 1) * gap;
            var height = rows * chipH + Math.Max(0, rows - 1) * gap;
            return new Vector2(width, height);
        }

        private void DrawDetailedLayout
        (
            DotReminder                      module,
            ImDrawListPtr                    drawList,
            Vector2                          origin,
            float                            cardWidth,
            IReadOnlyList<FloatingAlertItem> alerts,
            float                            scale,
            float                            dt
        )
        {
            var gap = DETAILED_ROW_GAP * scale;
            var smooth = 1f - MathF.Exp(-SPRING_SPEED * dt);
            var pulse = 0.5f + 0.5f * MathF.Sin((float)(elapsedSeconds * Math.Tau * PULSE_FREQUENCY_HZ));
            var curY = 0f;

            for (var index = 0; index < alerts.Count; index++)
            {
                var item = alerts[index];
                var expanded = IsDetailedExpanded(item, index);
                var targetH = (expanded ? DETAILED_EXPANDED_HEIGHT : DETAILED_COMPACT_HEIGHT) * scale;
                var targetRel = new Vector2(0f, curY);
                curY += targetH + gap;

                var anim = StepSlotAnim($"D:{item.Key}", targetRel, targetH, smooth);
                var pos = origin + anim.Pos;
                var rowH = anim.Size;
                var max = new Vector2(pos.X + cardWidth, pos.Y + rowH);
                var rounding = 7f * scale;
                var accent = ResolveStateColor(item.AlertKind, item.RemainingSeconds, item.ThresholdSeconds);
                var alpha = item.AlertKind == RuleAlertKind.ActiveHealthy && index > 0 ? 0.80f : 1.0f;

                var bgColor = item.AlertKind switch
                {
                    RuleAlertKind.Expired or RuleAlertKind.Missing => new Vector4(0.22f, 0.06f, 0.09f, (0.86f + pulse * 0.08f) * alpha),
                    RuleAlertKind.Expiring                         => new Vector4(0.16f, 0.12f, 0.07f, 0.88f * alpha),
                    RuleAlertKind.Refreshed                        => new Vector4(0.06f, 0.17f, 0.13f, 0.90f),
                    _                                              => new Vector4(0.06f, 0.08f, 0.12f, 0.84f * alpha)
                };
                drawList.AddRectFilled(pos, max, OmniTheme.Color(bgColor), rounding);

                // 左侧状态竖条与续毒 45° 青翠扫光裁剪在圆角卡片内。
                drawList.PushClipRect(pos, max, true);
                var barColor = accent with { W = (item.AlertKind == RuleAlertKind.ActiveHealthy ? 0.48f : 0.96f) * alpha };
                drawList.AddRectFilled(pos, new Vector2(pos.X + 3.5f * scale, max.Y), OmniTheme.Color(barColor));

                if (item.AlertKind == RuleAlertKind.Refreshed)
                {
                    var p = EaseOutCubic(item.RefreshProgress);
                    var sweepX = Lerp(pos.X - 48f * scale, max.X + 48f * scale, p);
                    var sweepW = 34f * scale;
                    var slant = 14f * scale;
                    var glintAlpha = (1f - p) * 0.44f;
                    var glintCol = OmniTheme.Color(ColorEmerald with { W = glintAlpha });
                    drawList.AddQuadFilled(
                        new Vector2(sweepX - sweepW * 0.5f + slant, pos.Y),
                        new Vector2(sweepX + sweepW * 0.5f + slant, pos.Y),
                        new Vector2(sweepX + sweepW * 0.5f - slant, max.Y),
                        new Vector2(sweepX - sweepW * 0.5f - slant, max.Y),
                        glintCol);
                }

                drawList.PopClipRect();

                var borderAlpha = item.AlertKind == RuleAlertKind.ActiveHealthy
                    ? 0.14f * alpha
                    : (0.58f + pulse * 0.36f) * alpha;
                var borderThick = item.AlertKind == RuleAlertKind.ActiveHealthy ? 1f : 1.5f * scale;
                drawList.AddRect(pos, max, OmniTheme.Color(accent with { W = borderAlpha }), rounding, ImDrawFlags.None, borderThick);

                var pad = 5.5f * scale;
                var iconPixels = MathF.Max(16f, rowH - pad * 2f);
                var iconPos = new Vector2(pos.X + pad + 4f * scale, pos.Y + pad);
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

                var textLeft = iconPos.X + iconPixels + 8f * scale;
                var textRight = max.X - 9f * scale;
                var titleText = BuildDetailedTitle(module, item);
                var valueText = BuildValueReadout(module, item);
                var valueColor = OmniTheme.Color(accent with { W = alpha });
                var titleColor = OmniTheme.Color(new Vector4(0.93f, 0.95f, 0.99f, alpha));

                if (expanded)
                {
                    var titleFont = MathF.Max(11f, 12.5f * scale);
                    var valueFont = MathF.Max(12f, 13.5f * scale);
                    var valWidth = MeasureScaledText(valueText, valueFont).X;
                    var maxTitleW = MathF.Max(32f * scale, textRight - textLeft - valWidth - 8f * scale);
                    var clippedTitle = TrimToWidth(titleText, titleFont, maxTitleW);
                    var topMidY = pos.Y + rowH * 0.34f;
                    DrawOutlinedText(drawList, clippedTitle, new Vector2(textLeft, topMidY - titleFont * 0.5f), titleColor, titleFont);
                    DrawOutlinedText(drawList, valueText, new Vector2(textRight - valWidth, topMidY - valueFont * 0.5f), valueColor, valueFont);

                    var barH = MathF.Max(3.5f, 4.5f * scale);
                    var barMin = new Vector2(textLeft, pos.Y + rowH * 0.74f - barH * 0.5f);
                    var barMax = new Vector2(textRight, barMin.Y + barH);
                    var barRounding = barH * 0.5f;
                    drawList.AddRectFilled(barMin, barMax, OmniTheme.Color(new Vector4(1f, 1f, 1f, 0.11f)), barRounding);

                    var ratio = ComputeProgressRatio(item);
                    if (ratio > 0.01f)
                    {
                        var fillW = MathF.Max(barH, (barMax.X - barMin.X) * ratio);
                        drawList.AddRectFilled(
                            barMin,
                            new Vector2(barMin.X + fillW, barMax.Y),
                            OmniTheme.Color(accent with { W = 0.95f * alpha }),
                            barRounding);
                    }
                    else if (item.AlertKind is RuleAlertKind.Expired or RuleAlertKind.Missing)
                    {
                        drawList.AddRectFilled(
                            barMin,
                            barMax,
                            OmniTheme.Color(ColorCrimson with { W = 0.24f + pulse * 0.34f }),
                            barRounding);
                    }
                }
                else
                {
                    var titleFont = MathF.Max(10.5f, 11.5f * scale);
                    var valueFont = MathF.Max(11f, 12f * scale);
                    var valWidth = MeasureScaledText(valueText, valueFont).X;
                    var maxTitleW = MathF.Max(28f * scale, textRight - textLeft - valWidth - 8f * scale);
                    var clippedTitle = TrimToWidth(titleText, titleFont, maxTitleW);
                    var midY = pos.Y + rowH * 0.5f;
                    DrawOutlinedText(drawList, clippedTitle, new Vector2(textLeft, midY - titleFont * 0.5f), titleColor, titleFont);
                    DrawOutlinedText(drawList, valueText, new Vector2(textRight - valWidth, midY - valueFont * 0.5f), OmniTheme.Color(new Vector4(0.68f, 0.80f, 0.94f, alpha)), valueFont);
                }
            }
        }

        private void DrawCompactLayout
        (
            DotReminder                      module,
            ImDrawListPtr                    drawList,
            Vector2                          origin,
            Vector2                          areaSize,
            IReadOnlyList<FloatingAlertItem> alerts,
            bool                             vertical,
            float                            scale,
            float                            dt
        )
        {
            var leadSize = COMPACT_LEAD_ICON * scale;
            var miniSize = COMPACT_MINI_ICON * scale;
            var leadTopPad = 14f * scale;
            var smooth = 1f - MathF.Exp(-SPRING_SPEED * dt);
            var pulse = 0.5f + 0.5f * MathF.Sin((float)(elapsedSeconds * Math.Tau * PULSE_FREQUENCY_HZ));

            Vector2 leadCenter;
            if (!vertical)
            {
                leadCenter = new Vector2(origin.X + 6f * scale + leadSize * 0.5f, origin.Y + leadTopPad + leadSize * 0.5f);
            }
            else
            {
                leadCenter = new Vector2(origin.X + areaSize.X * 0.5f, origin.Y + leadTopPad + leadSize * 0.5f);
            }

            if (alerts.Count > 1)
            {
                var arrowCol = OmniTheme.Color(new Vector4(1f, 1f, 1f, 0.28f));
                if (!vertical)
                {
                    var ax = leadCenter.X + leadSize * 0.5f + 9f * scale;
                    var ay = leadCenter.Y;
                    drawList.AddLine(new Vector2(ax + 3f * scale, ay - 4f * scale), new Vector2(ax - 1f * scale, ay), arrowCol, 1.4f * scale);
                    drawList.AddLine(new Vector2(ax - 1f * scale, ay), new Vector2(ax + 3f * scale, ay + 4f * scale), arrowCol, 1.4f * scale);
                }
                else
                {
                    var ax = leadCenter.X;
                    var ay = leadCenter.Y + leadSize * 0.5f + 24f * scale;
                    drawList.AddLine(new Vector2(ax - 4f * scale, ay + 3f * scale), new Vector2(ax, ay - 1f * scale), arrowCol, 1.4f * scale);
                    drawList.AddLine(new Vector2(ax, ay - 1f * scale), new Vector2(ax + 4f * scale, ay + 3f * scale), arrowCol, 1.4f * scale);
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
                    var miniStartX = leadCenter.X + leadSize * 0.5f + 18f * scale + miniSize * 0.5f;
                    targetCenter = new Vector2(miniStartX + (index - 1) * (miniSize + 9f * scale), leadCenter.Y + 3f * scale);
                }
                else
                {
                    var miniStartY = leadCenter.Y + leadSize * 0.5f + 34f * scale + miniSize * 0.5f;
                    targetCenter = new Vector2(leadCenter.X, miniStartY + (index - 1) * (miniSize + 16f * scale));
                }

                var anim = StepSlotAnim($"C:{item.Key}", targetCenter - origin, targetSize, smooth);
                var center = origin + anim.Pos;
                var sz = anim.Size;
                var iconPos = center - new Vector2(sz * 0.5f);
                var iconSize = new Vector2(sz);
                var accent = ResolveStateColor(item.AlertKind, item.RemainingSeconds, item.ThresholdSeconds);
                var iconID = ResolveActionIconID(item.ActionID);

                if (isLead)
                {
                    if (item.AlertKind != RuleAlertKind.ActiveHealthy)
                    {
                        var haloRadius = sz * (0.68f + pulse * 0.08f);
                        drawList.AddCircleFilled(center, haloRadius, OmniTheme.Color(accent with { W = 0.14f + pulse * 0.08f }), 28);
                    }

                    if (item.AlertKind == RuleAlertKind.Refreshed)
                    {
                        var p = EaseOutCubic(item.RefreshProgress);
                        drawList.AddCircle(
                            center,
                            sz * 0.55f + p * 22f * scale,
                            OmniTheme.Color(ColorEmerald with { W = (1f - p) * 0.90f }),
                            28,
                            MathF.Max(1.2f, 2.5f * (1f - p * 0.5f) * scale));
                    }

                    FramedGameIcon.Draw(
                        drawList,
                        iconID,
                        iconPos,
                        iconSize,
                        dimmed: item.AlertKind is RuleAlertKind.Expired or RuleAlertKind.Missing,
                        active: false,
                        drawFrame: true);

                    var framePad = new Vector2(2.5f * scale);
                    var frameAlpha = item.AlertKind == RuleAlertKind.ActiveHealthy ? 0.38f : 0.68f + pulse * 0.32f;
                    var frameThick = item.AlertKind == RuleAlertKind.ActiveHealthy ? 1.5f * scale : 2.5f * scale;
                    drawList.AddRect(iconPos - framePad, iconPos + iconSize + framePad, OmniTheme.Color(accent with { W = frameAlpha }), 7f * scale, ImDrawFlags.None, frameThick);

                    if (item.IsFocusTarget || !string.IsNullOrEmpty(item.TargetName))
                    {
                        var topTag = item.IsFocusTarget
                            ? OmniLoc.Get(module, "Feature.DotReminder.Badge.Focus")
                            : item.TargetName;
                        var tagFont = MathF.Max(10f, 10.5f * scale);
                        var tagSize = MeasureScaledText(topTag, tagFont);
                        DrawOutlinedText(
                            drawList,
                            topTag,
                            new Vector2(center.X - tagSize.X * 0.5f, iconPos.Y - tagSize.Y - 3f * scale),
                            OmniTheme.Color(new Vector4(0.88f, 0.92f, 1f, 0.96f)),
                            tagFont);
                    }

                    var readout = BuildValueReadout(module, item);
                    var font = MathF.Max(12f, 13.5f * scale);
                    var rSize = MeasureScaledText(readout, font);
                    DrawOutlinedText(
                        drawList,
                        readout,
                        new Vector2(center.X - rSize.X * 0.5f, iconPos.Y + sz + 4f * scale),
                        OmniTheme.Color(accent),
                        font);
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
                        var pad = new Vector2(1.8f * scale);
                        drawList.AddRect(iconPos - pad, iconPos + iconSize + pad, OmniTheme.Color(accent with { W = 0.85f }), 5f * scale, ImDrawFlags.None, 1.8f * scale);
                    }

                    var barMin = new Vector2(iconPos.X, iconPos.Y + sz + 2.5f * scale);
                    var barMax = new Vector2(iconPos.X + sz, barMin.Y + 3f * scale);
                    drawList.AddRectFilled(barMin, barMax, OmniTheme.Color(new Vector4(1f, 1f, 1f, 0.14f)), 1.5f * scale);
                    var ratio = ComputeProgressRatio(item);
                    if (ratio > 0.02f)
                    {
                        drawList.AddRectFilled(barMin, new Vector2(barMin.X + sz * ratio, barMax.Y), OmniTheme.Color(accent with { W = 0.92f }), 1.5f * scale);
                    }

                    var miniText = item.AlertKind switch
                    {
                        RuleAlertKind.Expired   => OmniLoc.Get(module, "Feature.DotReminder.Status.Expired"),
                        RuleAlertKind.Missing   => OmniLoc.Get(module, "Feature.DotReminder.Status.Missing"),
                        RuleAlertKind.Refreshed => "✓",
                        RuleAlertKind.Expiring  => item.RemainingSeconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                        _                       => ((int)MathF.Ceiling(item.RemainingSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    };
                    var miniFont = MathF.Max(10.5f, sz * 0.36f);
                    var miniSizeText = MeasureScaledText(miniText, miniFont);
                    var miniCol = item.AlertKind == RuleAlertKind.ActiveHealthy
                        ? OmniTheme.Color(new Vector4(0.95f, 0.97f, 1f, 0.96f))
                        : OmniTheme.Color(accent);
                    DrawOutlinedText(
                        drawList,
                        miniText,
                        new Vector2(center.X - miniSizeText.X * 0.5f, center.Y - miniSizeText.Y * 0.5f),
                        miniCol,
                        miniFont);
                }
            }
        }

        private void DrawPartyStrip
        (
            DotReminder                 module,
            ImDrawListPtr               drawList,
            Vector2                     origin,
            IReadOnlyList<PartyDotItem> partyDots,
            float                       scale
        )
        {
            var chipW = PARTY_CHIP_WIDTH * scale;
            var chipH = PARTY_CHIP_HEIGHT * scale;
            var gap = PARTY_CHIP_GAP * scale;
            var font = MathF.Max(10f, 11f * scale);
            var iconS = MathF.Max(12f, chipH - 8f * scale);

            for (var index = 0; index < partyDots.Count; index++)
            {
                var colIdx = index % MAX_PARTY_CHIPS_PER_ROW;
                var rowIdx = index / MAX_PARTY_CHIPS_PER_ROW;
                var pos = new Vector2(origin.X + colIdx * (chipW + gap), origin.Y + rowIdx * (chipH + gap));
                var max = pos + new Vector2(chipW, chipH);
                var item = partyDots[index];

                var accent = item.IsOffTarget
                    ? new Vector4(0.55f, 0.62f, 0.74f, 0.85f)
                    : ResolveStateColor(item.AlertKind, item.RemainingSeconds, DEFAULT_THRESHOLD_SECONDS);
                var urgent = !item.IsOffTarget && item.AlertKind is RuleAlertKind.Expired or RuleAlertKind.Expiring;

                var bg = urgent
                    ? new Vector4(0.20f, 0.07f, 0.11f, 0.88f)
                    : new Vector4(0.06f, 0.08f, 0.12f, 0.80f);
                drawList.AddRectFilled(pos, max, OmniTheme.Color(bg), 6f * scale);
                drawList.AddRect(pos, max, OmniTheme.Color(accent with { W = urgent ? 0.80f : 0.28f }), 6f * scale, ImDrawFlags.None, 1.1f);

                var jobPos = new Vector2(pos.X + 5f * scale, pos.Y + (chipH - iconS) * 0.5f);
                FramedGameIcon.Draw(drawList, CLASS_JOB_ICON_BASE + item.ClassJobID, jobPos, new Vector2(iconS), drawFrame: false);

                var skillPos = new Vector2(jobPos.X + iconS + 3f * scale, jobPos.Y);
                FramedGameIcon.Draw(drawList, ResolveActionIconID(item.ActionID), skillPos, new Vector2(iconS), drawFrame: false);

                var namePos = new Vector2(skillPos.X + iconS + 5f * scale, pos.Y + (chipH - font) * 0.5f);
                var timerText = item.IsOffTarget
                    ? OmniLoc.Get(module, "Feature.DotReminder.Status.OffTarget")
                    : item.AlertKind switch
                    {
                        RuleAlertKind.Refreshed => OmniLoc.Get(module, "Feature.DotReminder.Status.Refreshed"),
                        RuleAlertKind.Expired   => $"{OmniLoc.Get(module, "Feature.DotReminder.Status.Expired")}+{OmniNumberFormatter.FormatSeconds(item.ExpiredElapsedSeconds, "F1")}",
                        RuleAlertKind.Expiring  => OmniNumberFormatter.FormatSeconds(MathF.Max(0.1f, item.RemainingSeconds), "F1"),
                        _                       => OmniNumberFormatter.FormatSeconds(MathF.Ceiling(item.RemainingSeconds), "F0")
                    };
                var timerW = MeasureScaledText(timerText, font).X;
                var maxNameW = MathF.Max(20f * scale, max.X - 6f * scale - timerW - namePos.X - 4f * scale);
                var nameText = TrimToWidth(item.MemberName, font, maxNameW);
                DrawOutlinedText(drawList, nameText, namePos, OmniTheme.Color(new Vector4(0.86f, 0.90f, 0.97f, 0.95f)), font);
                DrawOutlinedText(drawList, timerText, new Vector2(max.X - 6f * scale - timerW, namePos.Y), OmniTheme.Color(accent), font);
            }
        }

        private static void DrawUnlockFrame
        (
            DotReminder   module,
            ImDrawListPtr drawList,
            Vector2       winPos,
            Vector2       winSize,
            float         scale
        )
        {
            var max = winPos + winSize;
            var col = OmniTheme.Color(ColorCyan with { W = 0.72f });
            drawList.AddRect(winPos + Vector2.One, max - Vector2.One, col, 8f * scale, ImDrawFlags.None, 1.4f);

            var label = OmniLoc.Get(module, "Feature.DotReminder.Preview.DragShort");
            var font = MathF.Max(10f, 10.5f * scale);
            var textSize = MeasureScaledText(label, font);
            var pos = new Vector2(winPos.X + (winSize.X - textSize.X) * 0.5f, max.Y - textSize.Y - 3f * scale);
            DrawOutlinedText(drawList, label, pos, OmniTheme.Color(ColorCyan with { W = 0.92f }), font);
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
                new("prev:1", PREVIEW_ACTION_1, PREVIEW_STATUS_1, 30f, 2.8f, 3.0f, autoRefreshBeforeBreak: true),
                new("prev:2", PREVIEW_ACTION_2, PREVIEW_STATUS_2, 45f, 6.2f, 3.0f, autoRefreshBeforeBreak: false),
                new("prev:3", PREVIEW_ACTION_3, PREVIEW_STATUS_3, 45f, 16.5f, 3.0f, autoRefreshBeforeBreak: true)
            ];
            previewMates =
            [
                new(1001, 40, ACTION_EUKRASIAN_DOSIS_III, "H2", 30f, 2.5f),
                new(1002, 23, 7407, "D3", 45f, 11.4f)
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
                if (sk.RefreshedRemaining > 0f)
                {
                    sk.RefreshedRemaining = MathF.Max(0f, sk.RefreshedRemaining - dt);
                }
                else if (sk.Remaining > 0f)
                {
                    sk.Remaining = MathF.Max(0f, sk.Remaining - dt);
                    if (sk.AutoRefreshBeforeBreak && sk.Remaining <= 0.35f)
                    {
                        sk.Remaining          = sk.Duration;
                        sk.ExpiredElapsed     = 0f;
                        sk.RefreshedRemaining = REFRESH_FEEDBACK_SECONDS;
                    }
                }
                else
                {
                    sk.ExpiredElapsed += dt;
                    if (sk.ExpiredElapsed >= 2.4f)
                    {
                        sk.Remaining          = sk.Duration;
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

                if (!config.AlwaysShowTimelineInCombat && state == RuleAlertKind.ActiveHealthy)
                {
                    continue;
                }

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

            if (previewAlerts.Count == 0 && previewSkills.Length > 0)
            {
                ref var first = ref previewSkills[0];
                first.Remaining      = 2.6f;
                first.ExpiredElapsed = 0f;
                previewAlerts.Add(new(
                    first.Key,
                    first.ActionID,
                    first.StatusID,
                    ResolveAlertObjectName(first.ActionID, first.StatusID),
                    string.Empty,
                    RuleAlertKind.Expiring,
                    first.Remaining,
                    first.Threshold,
                    first.Duration,
                    0f,
                    0f,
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
                        if (mate.ExpiredElapsed >= 2.8f)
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

                    if (!config.PartyAlwaysShow && state == RuleAlertKind.ActiveHealthy)
                    {
                        continue;
                    }

                    previewParty.Add(new(
                        mate.EntityID,
                        mate.ClassJobID,
                        mate.ActionID,
                        mate.Name,
                        state,
                        mate.Remaining,
                        mate.ExpiredElapsed,
                        false));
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
                RuleAlertKind.Refreshed => $"{OmniLoc.Get(module, "Feature.DotReminder.Status.Refreshed")} ✓",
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

        private static Vector2 MeasureScaledText
        (
            string text,
            float  fontSize
        ) =>
            OmniTextMeasurements.Measure(text) * (fontSize / MathF.Max(1f, ImGui.GetFontSize()));

        private static string TrimToWidth
        (
            string text,
            float  fontSize,
            float  maxWidth
        )
        {
            if (string.IsNullOrEmpty(text) || MeasureScaledText(text, fontSize).X <= maxWidth)
            {
                return text;
            }

            for (var len = text.Length - 1; len > 1; len--)
            {
                var candidate = text[..len] + "…";
                if (MeasureScaledText(candidate, fontSize).X <= maxWidth)
                {
                    return candidate;
                }
            }

            return text[..1] + "…";
        }

        private static void DrawOutlinedText
        (
            ImDrawListPtr drawList,
            string        text,
            Vector2       position,
            uint          color,
            float         fontSize
        )
        {
            var outline = OmniTheme.Color(KnownColor.Black.ToVector4() with { W = 0.94f });
            var font = ImGui.GetFont();
            const float OFFSET = 1.2f;
            drawList.AddText(font, fontSize, position + new Vector2(-OFFSET, 0f), outline, text);
            drawList.AddText(font, fontSize, position + new Vector2(OFFSET, 0f), outline, text);
            drawList.AddText(font, fontSize, position + new Vector2(0f, -OFFSET), outline, text);
            drawList.AddText(font, fontSize, position + new Vector2(0f, OFFSET), outline, text);
            drawList.AddText(font, fontSize, position, color, text);
        }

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

        private const float  DETAILED_CARD_WIDTH      = 252f;
        private const float  DETAILED_EXPANDED_HEIGHT = 46f;
        private const float  DETAILED_COMPACT_HEIGHT  = 32f;
        private const float  DETAILED_ROW_GAP         = 7f;
        private const float  COMPACT_LEAD_ICON        = 54f;
        private const float  COMPACT_MINI_ICON        = 34f;
        private const float  PARTY_CHIP_WIDTH         = 132f;
        private const float  PARTY_CHIP_HEIGHT        = 24f;
        private const float  PARTY_CHIP_GAP           = 6f;
        private const int    MAX_PARTY_CHIPS_PER_ROW  = 3;
        private const uint   CLASS_JOB_ICON_BASE      = 62100u;
        private const float  SPRING_SPEED             = 12f;
        private const double PULSE_FREQUENCY_HZ       = 2.2d;
        private const uint   PREVIEW_ACTION_1         = 16532;
        private const uint   PREVIEW_STATUS_1         = 1871;
        private const uint   PREVIEW_ACTION_2         = 7406;
        private const uint   PREVIEW_STATUS_2         = 1200;
        private const uint   PREVIEW_ACTION_3         = 7407;
        private const uint   PREVIEW_STATUS_3         = 1201;

        private static readonly Vector4 ColorGold    = new(0.96f, 0.77f, 0.33f, 1.0f);
        private static readonly Vector4 ColorEmber   = new(1.00f, 0.44f, 0.27f, 1.0f);
        private static readonly Vector4 ColorCrimson = new(0.96f, 0.26f, 0.33f, 1.0f);
        private static readonly Vector4 ColorEmerald = new(0.20f, 0.88f, 0.63f, 1.0f);
        private static readonly Vector4 ColorCyan    = new(0.36f, 0.78f, 1.00f, 1.0f);

        #endregion
    }
}
