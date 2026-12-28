using System.Drawing;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.NativeUI;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace OmniToolbox.TreePublic;

public sealed partial class DotReminder
{
    private sealed unsafe class Overlay
    {
        private readonly List<ResolvedStatusRect> statusRects = new(16);
        private readonly HashSet<int>             usedMarks   = [];
        private          Vector2                  lastFloatingSize;
        private          bool                     syncUnlockedPosition = true;
        private          bool                     wasUnlocked;
        private          bool                     wasDraggingFloating;

        public void RequestPositionSync() =>
            syncUnlockedPosition = true;

        public bool Draw
        (
            DotReminder                          module,
            Settings                             config,
            IReadOnlyList<TargetStatusHighlight> primaryMarks,
            IReadOnlyList<TargetStatusHighlight> focusMarks,
            IReadOnlyList<FloatingAlertItem>     alerts,
            double                               elapsedSeconds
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
            var pulse = 0.5f + 0.5f * MathF.Sin((float)(elapsedSeconds * Math.Tau * PULSE_FREQUENCY_HZ));

            if (!isEditingHud && config.HighlightTargetStatus && (primaryMarks.Count > 0 || focusMarks.Count > 0))
            {
                DrawTargetStatusHighlights(config, primaryMarks, focusMarks, pulse);
            }

            if (isEditingHud || !config.ShowFloatingAlert)
            {
                wasUnlocked         = false;
                wasDraggingFloating = false;
                return false;
            }

            var isPreviewMode = !config.LockFloatingAlert;
            if (!isPreviewMode && alerts.Count == 0)
            {
                wasUnlocked         = false;
                wasDraggingFloating = false;
                return false;
            }

            return DrawFloatingAlert(module, config, alerts, pulse, isPreviewMode);
        }

        private void DrawTargetStatusHighlights
        (
            Settings                             config,
            IReadOnlyList<TargetStatusHighlight> primaryMarks,
            IReadOnlyList<TargetStatusHighlight> focusMarks,
            float                                pulse
        )
        {
            statusRects.Clear();
            var viewportPos = ImGui.GetMainViewport().Pos;

            if (primaryMarks.Count > 0)
            {
                CollectAddonStatusRects(TARGET_INFO_ADDON_NAME, TARGET_INFO_FIRST_SLOT_ID, TARGET_INFO_LAST_SLOT_ID, primaryMarks, viewportPos);
                CollectAddonStatusRects(TARGET_BUFF_ADDON_NAME, TARGET_BUFF_FIRST_SLOT_ID, TARGET_BUFF_LAST_SLOT_ID, primaryMarks, viewportPos);
            }

            if (focusMarks.Count > 0)
            {
                CollectAddonStatusRects(FOCUS_TARGET_ADDON_NAME, FOCUS_FIRST_SLOT_ID, FOCUS_LAST_SLOT_ID, focusMarks, viewportPos);
            }

            if (statusRects.Count == 0)
            {
                return;
            }

            var drawList = ImGui.GetBackgroundDrawList();
            foreach (var clip in GameWindowClip.GetVisibleRegions())
            {
                drawList.PushClipRect(clip.Min, clip.Max, true);
                for (var index = 0; index < statusRects.Count; index++)
                {
                    var rect = statusRects[index];
                    if (rect.Max.X < clip.Min.X || rect.Max.Y < clip.Min.Y ||
                        rect.Min.X > clip.Max.X || rect.Min.Y > clip.Max.Y)
                    {
                        continue;
                    }

                    DrawStatusIconBorder(drawList, rect, config, pulse);
                }

                drawList.PopClipRect();
            }
        }

        private void CollectAddonStatusRects
        (
            string                               addonName,
            uint                                 firstSlotNodeID,
            uint                                 lastSlotNodeID,
            IReadOnlyList<TargetStatusHighlight> marks,
            Vector2                              viewportPos
        )
        {
            if (!AddonHelper.TryGetByName(addonName, out AtkUnitBase* addon) || !IsAddonVisible(addon))
            {
                return;
            }

            usedMarks.Clear();
            for (var nodeID = firstSlotNodeID; nodeID <= lastSlotNodeID; nodeID++)
            {
                var node = addon->UldManager.SearchNodeById(nodeID);
                if (node == null || node->GetNodeType() != NodeType.Component || !node->GetVisibility())
                {
                    continue;
                }

                var componentNode = (AtkComponentNode*)node;
                var component = componentNode->Component;
                if (component == null || component->UldManager.NodeList == null)
                {
                    continue;
                }

                var iconNode = component->UldManager.SearchNodeById(SLOT_ICON_NODE_ID);
                if (iconNode == null || iconNode->Type != NodeType.Image || !iconNode->IsVisible())
                {
                    continue;
                }

                var timerNode = component->UldManager.SearchNodeById(SLOT_TIMER_NODE_ID);
                var shownSeconds = float.NaN;
                if (timerNode != null && timerNode->Type == NodeType.Text && timerNode->IsVisible())
                {
                    var textNode = (AtkTextNode*)timerNode;
                    // 游戏固定将本地玩家施加在目标上的状态倒计时渲染为绿色，借此避免误标同职业队友的相同图标。
                    if (textNode->TextColor.G <= textNode->TextColor.R ||
                        textNode->TextColor.G <= textNode->TextColor.B)
                    {
                        continue;
                    }

                    shownSeconds = TryReadTextTimer(textNode);
                }

                var slotIconID = TryReadImageIconID((AtkImageNode*)iconNode);
                if (slotIconID == 0)
                {
                    continue;
                }

                var matchedIndex = FindBestMarkIndex(marks, slotIconID, shownSeconds);
                if (matchedIndex < 0)
                {
                    continue;
                }

                if (!TryGetIconScreenRect(componentNode, iconNode, viewportPos, out var min, out var max))
                {
                    continue;
                }

                usedMarks.Add(matchedIndex);
                statusRects.Add(new(min, max, marks[matchedIndex].IsUrgent));
                if (usedMarks.Count >= marks.Count)
                {
                    break;
                }
            }
        }

        private int FindBestMarkIndex
        (
            IReadOnlyList<TargetStatusHighlight> marks,
            uint                                 slotIconID,
            float                                shownSeconds
        )
        {
            var bestIndex = -1;
            var bestCost = float.PositiveInfinity;
            var hasShown = !float.IsNaN(shownSeconds);

            for (var index = 0; index < marks.Count; index++)
            {
                if (usedMarks.Contains(index))
                {
                    continue;
                }

                var mark = marks[index];
                float cost;
                if (mark.IconID == slotIconID)
                {
                    cost = 0f;
                }
                else if (slotIconID >= mark.BaseIconID && slotIconID < mark.BaseIconID + mark.IconSpan)
                {
                    cost = 100f;
                }
                else
                {
                    continue;
                }

                if (hasShown)
                {
                    cost += MathF.Abs(mark.RemainingSeconds - shownSeconds);
                }

                if (cost < bestCost)
                {
                    bestCost  = cost;
                    bestIndex = index;
                }
            }

            return bestIndex;
        }

        private static void DrawStatusIconBorder
        (
            ImDrawListPtr      drawList,
            ResolvedStatusRect rect,
            Settings           config,
            float              pulse
        )
        {
            var scale = MathF.Max(0.75f, (rect.Max.X - rect.Min.X) / 24f);
            var rounding = 3f * scale;

            if (!rect.IsUrgent)
            {
                var activeColor = OmniTheme.Color(config.TargetStatusActiveColor);
                var pad = new Vector2(1f * scale);
                drawList.AddRect(rect.Min - pad, rect.Max + pad, activeColor, rounding, ImDrawFlags.None, 1.5f * scale);
                return;
            }

            var baseColor = config.TargetStatusUrgentColor;
            var outerPad = new Vector2((2.0f + pulse * 2.5f) * scale);
            var haloColor = OmniTheme.Color(baseColor with
            {
                W = Math.Clamp(baseColor.W * (0.28f + 0.34f * pulse), 0f, 1f)
            });
            var borderColor = OmniTheme.Color(baseColor with
            {
                W = Math.Clamp(baseColor.W * (0.72f + 0.28f * pulse), 0f, 1f)
            });
            var fillColor = OmniTheme.Color(baseColor with
            {
                W = Math.Clamp(baseColor.W * (0.08f + 0.14f * pulse), 0f, 1f)
            });

            drawList.AddRectFilled(rect.Min, rect.Max, fillColor, rounding);
            drawList.AddRect(rect.Min - outerPad, rect.Max + outerPad, haloColor, rounding + 1.5f * scale, ImDrawFlags.None, 2.5f * scale);
            drawList.AddRect(rect.Min - new Vector2(1f * scale), rect.Max + new Vector2(1f * scale), borderColor, rounding, ImDrawFlags.None, 2.2f * scale);
        }

        private bool DrawFloatingAlert
        (
            DotReminder                      module,
            Settings                         config,
            IReadOnlyList<FloatingAlertItem> alerts,
            float                            pulse,
            bool                             isPreviewMode
        )
        {
            var offsetChanged = false;
            var viewport = ImGui.GetMainViewport();
            var viewportCenter = viewport.Pos + viewport.Size * 0.5f;
            var scale = Math.Clamp(config.FloatingAlertScale, MIN_FLOATING_ALERT_SCALE, MAX_FLOATING_ALERT_SCALE);
            var iconPixels = MathF.Round(BASE_FLOATING_ICON_SIZE * scale * ImGuiHelpers.GlobalScale);
            var iconSize = new Vector2(iconPixels);
            var itemGap = MathF.Round(10f * scale * ImGuiHelpers.GlobalScale);
            var labelHeight = MathF.Round(18f * scale * ImGuiHelpers.GlobalScale);

            var showPreviewSample = isPreviewMode && alerts.Count == 0;
            var displayCount = showPreviewSample ? 1 : alerts.Count;
            var padding = isPreviewMode ? new Vector2(12f, 10f) * ImGuiHelpers.GlobalScale : new Vector2(6f, 6f) * ImGuiHelpers.GlobalScale;
            var estimatedContentWidth = displayCount * iconSize.X + Math.Max(0, displayCount - 1) * itemGap;
            var estimatedContentHeight = iconSize.Y + labelHeight + (isPreviewMode ? ImGui.GetTextLineHeightWithSpacing() : 0f);
            var estimatedSize = new Vector2(estimatedContentWidth, estimatedContentHeight) + padding * 2f;
            var referenceSize = lastFloatingSize.X > 1f && lastFloatingSize.Y > 1f ? lastFloatingSize : estimatedSize;

            var desiredPos = ClampToViewport(
                viewportCenter + config.FloatingAlertOffset - referenceSize * 0.5f,
                referenceSize,
                viewport);

            if (isPreviewMode && (!wasUnlocked || syncUnlockedPosition))
            {
                ImGui.SetNextWindowPos(desiredPos, ImGuiCond.Always);
                syncUnlockedPosition = false;
            }
            else if (!isPreviewMode)
            {
                ImGui.SetNextWindowPos(desiredPos, ImGuiCond.Always);
            }

            wasUnlocked = isPreviewMode;

            var flags =
                ImGuiWindowFlags.NoDecoration |
                ImGuiWindowFlags.NoSavedSettings |
                ImGuiWindowFlags.NoFocusOnAppearing |
                ImGuiWindowFlags.NoNav |
                ImGuiWindowFlags.AlwaysAutoResize;
            if (!isPreviewMode)
            {
                flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoBackground;
            }

            ImGuiHelpers.ForceNextWindowMainViewport();
            ImGui.SetNextWindowViewport(viewport.ID);
            using var paddingScope = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, padding);
            using var bgScope = ImRaii.PushColor(
                ImGuiCol.WindowBg,
                isPreviewMode ? new Vector4(0.08f, 0.09f, 0.12f, 0.82f) : Vector4.Zero);
            using var borderScope = ImRaii.PushColor(
                ImGuiCol.Border,
                isPreviewMode ? config.TargetStatusUrgentColor with { W = 0.85f } : Vector4.Zero);
            using var borderSizeScope = ImRaii.PushStyle(ImGuiStyleVar.WindowBorderSize, isPreviewMode ? 1.5f : 0f);
            using var roundingScope = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, 8f * ImGuiHelpers.GlobalScale);

            var opened = ImGui.Begin("##omniDotReminderFloatingAlert", flags);
            try
            {
                if (!opened)
                {
                    return false;
                }

                var drawList = ImGui.GetWindowDrawList();
                var urgentBase = config.TargetStatusUrgentColor;

                if (showPreviewSample)
                {
                    DrawAlertSlot(
                        module,
                        drawList,
                        new(PREVIEW_SAMPLE_ACTION_ID, PREVIEW_SAMPLE_STATUS_ID, RuleAlertKind.Expiring, config.DefaultThresholdSeconds, false),
                        iconSize,
                        labelHeight,
                        urgentBase,
                        pulse);
                }
                else
                {
                    for (var index = 0; index < alerts.Count; index++)
                    {
                        if (index > 0)
                        {
                            ImGui.SameLine(0f, itemGap);
                        }

                        DrawAlertSlot(
                            module,
                            drawList,
                            alerts[index],
                            iconSize,
                            labelHeight,
                            urgentBase,
                            pulse);
                    }
                }

                if (isPreviewMode)
                {
                    var hint = OmniLoc.Get(module, "Feature.DotReminder.Preview.DragHint");
                    var hintWidth = OmniTextMeasurements.Measure(hint).X;
                    var availX = ImGui.GetContentRegionAvail().X;
                    if (availX > hintWidth)
                    {
                        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (availX - hintWidth) * 0.5f);
                    }

                    using var hintColor = ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Warning);
                    ImGui.TextUnformatted(hint);
                }

                var currentPos = ImGui.GetWindowPos();
                var currentSize = ImGui.GetWindowSize();
                lastFloatingSize = currentSize;

                if (isPreviewMode)
                {
                    if (ImGui.IsWindowFocused() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                    {
                        wasDraggingFloating = true;
                    }
                    else if (wasDraggingFloating && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    {
                        wasDraggingFloating = false;
                        var currentOffset = currentPos + currentSize * 0.5f - viewportCenter;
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

        private static void DrawAlertSlot
        (
            DotReminder       module,
            ImDrawListPtr     drawList,
            FloatingAlertItem alert,
            Vector2           iconSize,
            float             labelHeight,
            Vector4           urgentColor,
            float             pulse
        )
        {
            using var group = ImRaii.Group();
            var iconPos = ImGui.GetCursorScreenPos();
            var iconID = ResolveActionIconID(alert.ActionID);
            ImGui.Dummy(new Vector2(iconSize.X, iconSize.Y + labelHeight));

            var glowPad = new Vector2(2f + pulse * 3f);
            var halo = OmniTheme.Color(urgentColor with
            {
                W = Math.Clamp(urgentColor.W * (0.30f + 0.38f * pulse), 0f, 1f)
            });
            var border = OmniTheme.Color(urgentColor with
            {
                W = Math.Clamp(urgentColor.W * (0.78f + 0.22f * pulse), 0f, 1f)
            });

            drawList.AddRect(iconPos - glowPad, iconPos + iconSize + glowPad, halo, 7f, ImDrawFlags.None, 3f);
            FramedGameIcon.Draw(drawList, iconID, iconPos, iconSize, active: true, drawFrame: true);
            drawList.AddRect(iconPos - Vector2.One, iconPos + iconSize + Vector2.One, border, 5f, ImDrawFlags.None, 2.2f);

            if (alert.IsFocusTarget)
            {
                var badge = OmniLoc.Get(module, "Feature.DotReminder.Badge.Focus");
                var badgeFontSize = MathF.Max(11f, iconSize.Y * 0.24f);
                var badgeSize = OmniTextMeasurements.Measure(badge) * (badgeFontSize / ImGui.GetFontSize());
                var badgePad = new Vector2(4f, 1f);
                var badgeMin = new Vector2(iconPos.X + (iconSize.X - badgeSize.X) * 0.5f - badgePad.X, iconPos.Y - badgeSize.Y * 0.35f);
                var badgeMax = badgeMin + badgeSize + badgePad * 2f;
                drawList.AddRectFilled(badgeMin, badgeMax, OmniTheme.Color(new Vector4(0.10f, 0.12f, 0.18f, 0.92f)), 4f);
                drawList.AddRect(badgeMin, badgeMax, border, 4f, ImDrawFlags.None, 1f);
                DrawOutlinedText(drawList, badge, badgeMin + badgePad, OmniTheme.Color(Vector4.One), badgeFontSize);
            }

            var labelText = alert.AlertKind switch
            {
                RuleAlertKind.Expiring => OmniNumberFormatter.FormatSeconds(MathF.Max(0.1f, alert.RemainingSeconds), "F1"),
                RuleAlertKind.Expired => OmniLoc.Get(module, "Feature.DotReminder.Status.Expired"),
                _ => OmniLoc.Get(module, "Feature.DotReminder.Status.Missing")
            };

            var textFontSize = MathF.Max(13f, labelHeight * 0.92f);
            var textSize = OmniTextMeasurements.Measure(labelText) * (textFontSize / ImGui.GetFontSize());
            var textPos = new Vector2(
                iconPos.X + (iconSize.X - textSize.X) * 0.5f,
                iconPos.Y + iconSize.Y + MathF.Max(0f, (labelHeight - textSize.Y) * 0.5f));
            var textColor = alert.AlertKind == RuleAlertKind.Expiring
                ? OmniTheme.Color(new Vector4(1f, 0.92f, 0.45f, 1f))
                : OmniTheme.Color(urgentColor);
            DrawOutlinedText(drawList, labelText, textPos, textColor, textFontSize);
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
            var outline = OmniTheme.Color(KnownColor.Black.ToVector4() with { W = 0.95f });
            var font = ImGui.GetFont();
            const float OFFSET = 1.2f;
            drawList.AddText(font, fontSize, position + new Vector2(-OFFSET, 0f), outline, text);
            drawList.AddText(font, fontSize, position + new Vector2(OFFSET, 0f), outline, text);
            drawList.AddText(font, fontSize, position + new Vector2(0f, -OFFSET), outline, text);
            drawList.AddText(font, fontSize, position + new Vector2(0f, OFFSET), outline, text);
            drawList.AddText(font, fontSize, position, color, text);
        }

        private static bool TryGetIconScreenRect
        (
            AtkComponentNode* slotNode,
            AtkResNode*       iconNode,
            Vector2           viewportPos,
            out Vector2       min,
            out Vector2       max
        )
        {
            min = Vector2.Zero;
            max = Vector2.Zero;

            var slotPos = slotNode->AtkResNode.GetPosition();
            var slotScale = slotNode->AtkResNode.GetScale();
            var iconPos = iconNode->GetPosition();
            var iconScale = iconNode->GetScale();
            var size = new Vector2(iconNode->Width, iconNode->Height) * slotScale * iconScale;
            if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X <= 1f || size.Y <= 1f)
            {
                return false;
            }

            min = viewportPos + slotPos + iconPos * slotScale;
            max = min + size;
            return float.IsFinite(min.X) && float.IsFinite(min.Y);
        }

        private static uint TryReadImageIconID(AtkImageNode* imageNode)
        {
            if (imageNode == null ||
                imageNode->PartsList == null ||
                imageNode->PartsList->Parts == null ||
                imageNode->PartId >= imageNode->PartsList->PartCount)
            {
                return 0;
            }

            var asset = imageNode->PartsList->Parts[imageNode->PartId].UldAsset;
            if (asset == null ||
                asset->AtkTexture.TextureType != TextureType.Resource ||
                asset->AtkTexture.Resource == null)
            {
                return 0;
            }

            var resource = asset->AtkTexture.Resource;
            if (resource->IconId != 0 && resource->IconId != uint.MaxValue)
            {
                return resource->IconId % ICON_HIGH_RES_OFFSET;
            }

            return resource->TexFileResourceHandle == null
                ? 0
                : StatusOrder.ParseIconIDFromPath(resource->TexFileResourceHandle->ResourceHandle.FileName.ToString());
        }

        private static float TryReadTextTimer(AtkTextNode* textNode)
        {
            var pointer = textNode->NodeText.StringPtr;
            if (!pointer.HasValue || *pointer.Value == 0)
            {
                return float.NaN;
            }

            var text = MemoryHelper.ReadSeStringNullTerminated((nint)pointer.Value).TextValue;
            return StatusOrder.ParseTimer(text);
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

        private static bool IsAddonVisible(AtkUnitBase* addon) =>
            addon != null &&
            addon->IsVisible &&
            addon->UldManager.LoadedState == AtkLoadState.Loaded &&
            addon->UldManager.NodeList != null &&
            addon->RootNode != null &&
            addon->RootNode->IsVisible() &&
            (addon->VisibilityFlags & 5) == 0;

        private readonly record struct ResolvedStatusRect
        (
            Vector2 Min,
            Vector2 Max,
            bool    IsUrgent
        );

        #region 常量

        // 稳定状态槽位 NodeId 均据 TargetInfo.uld / TargetInfoBuffDebuff.uld / FocusTargetInfo.uld 核实。
        private const string TARGET_INFO_ADDON_NAME    = "_TargetInfo";
        private const string TARGET_BUFF_ADDON_NAME    = "_TargetInfoBuffDebuff";
        private const string FOCUS_TARGET_ADDON_NAME   = "_FocusTargetInfo";
        private const uint   TARGET_INFO_FIRST_SLOT_ID = 24;
        private const uint   TARGET_INFO_LAST_SLOT_ID  = 53;
        private const uint   TARGET_BUFF_FIRST_SLOT_ID = 3;
        private const uint   TARGET_BUFF_LAST_SLOT_ID  = 32;
        private const uint   FOCUS_FIRST_SLOT_ID       = 13;
        private const uint   FOCUS_LAST_SLOT_ID        = 17;
        private const uint   SLOT_TIMER_NODE_ID        = 2;
        private const uint   SLOT_ICON_NODE_ID         = 3;
        private const uint   ICON_HIGH_RES_OFFSET      = 1_000_000;
        private const float  BASE_FLOATING_ICON_SIZE   = 52f;
        private const double PULSE_FREQUENCY_HZ        = 2.2d;
        private const uint   PREVIEW_SAMPLE_ACTION_ID  = 16532;
        private const uint   PREVIEW_SAMPLE_STATUS_ID  = 1871;

        #endregion
    }
}
