using System.Globalization;
using OmniToolbox.Config;
using OmniToolbox.UI.Theme;
using TreeTools.UI;

namespace OmniToolbox.TreePublic;

public sealed partial class TimeCardGuard
{
    private sealed class ConfirmationWindow(TimeCardGuard feature) : IEscapeClosableWindow, IDisposable
    {
        private readonly EscapeCloseController escape = new(DalamudServices.KeyState);
        private bool                           open;
        private bool                           collapsed;
        private bool                           focused;
        private bool                           focusRequested;
        private bool                           centerRequested;
        private bool                           drawRegistered;
        private float                          measuredContentHeight;
        private float                          measuredContentWidth;
        private float                          measuredScale;
        private long                           measuredLocRevision;
        private IdleExitAction                 measuredAction;
        private NumberDisplayMode              measuredNumberMode;

        public bool IsOpen => open;

        public bool IsFocused => open && focused;

        public void Open()
        {
            open                  = true;
            collapsed             = false;
            focusRequested        = true;
            centerRequested       = true;
            measuredContentHeight = 0f;
            measuredContentWidth  = 0f;
            EnsureDrawRegistered();
        }

        public void Close()
        {
            open                  = false;
            collapsed             = false;
            focused               = false;
            focusRequested        = false;
            centerRequested       = false;
            measuredContentHeight = 0f;
            measuredContentWidth  = 0f;
            if (!escape.IsSuppressingEscape)
                UnregisterDraw();
        }

        public void Dispose()
        {
            open    = false;
            focused = false;
            UnregisterDraw();
        }

        private void EnsureDrawRegistered()
        {
            if (drawRegistered)
                return;
            drawRegistered = true;
            DalamudServices.PluginInterface.UiBuilder.Draw += Draw;
        }

        private void UnregisterDraw()
        {
            if (!drawRegistered)
                return;
            drawRegistered = false;
            DalamudServices.PluginInterface.UiBuilder.Draw -= Draw;
        }

        public void Draw()
        {
            if (!open || !feature.IsConfirmationOpen)
            {
                open    = false;
                focused = false;
                OmniWindowChrome.UpdateEscapeClose(escape, this);
                if (!escape.IsSuppressingEscape)
                    UnregisterDraw();
                return;
            }

            using var placement = new OmniWindowPlacement.WindowScope(WINDOW_ID);
            using var font = Fonts.GetUIFont().Push();
            using var theme = new OmniStyleScope();
            using var scale = new OmniTheme.ScaleScope(OmniTheme.ConfiguredScaleValue);

            var title = OmniLoc.Get(feature, "Feature.TimeCardGuard.WindowTitle");
            var activeAction = feature.ActiveAction;
            var actionText = feature.FormatActionLabel(activeAction);
            var (remainingSeconds, progress) = feature.GetConfirmationCountdown();
            var displaySeconds = Math.Max(0, (int)Math.Ceiling(remainingSeconds));
            var formattedIdleMinutes = OmniNumberFormatter.FormatMinutes(feature.ConfiguredIdleMinutes);
            var formattedSeconds = OmniNumberFormatter.FormatSeconds(displaySeconds);
            var promptTemplate = OmniLoc.Get(feature, "Feature.TimeCardGuard.PromptMessage");
            var message = string.Format(
                CultureInfo.CurrentCulture,
                promptTemplate,
                formattedIdleMinutes,
                formattedSeconds,
                actionText);
            var sizingMessage = string.Format(
                CultureInfo.CurrentCulture,
                promptTemplate,
                formattedIdleMinutes,
                OmniNumberFormatter.FormatSeconds(MAX_CONFIRM_SECONDS),
                actionText);
            var actionNote = activeAction switch
            {
                IdleExitAction.ReturnToTitle => OmniLoc.Get(feature, "Feature.TimeCardGuard.PromptNote.ReturnToTitle"),
                IdleExitAction.ShutdownComputer => string.Format(
                    CultureInfo.CurrentCulture,
                    OmniLoc.Get(feature, "Feature.TimeCardGuard.PromptNote.ShutdownComputer"),
                    OmniNumberFormatter.FormatSeconds(SYSTEM_SHUTDOWN_DELAY_SECONDS)),
                _ => string.Empty
            };

            var stayLabel = OmniLoc.Get(feature, "Feature.TimeCardGuard.StayOnline");
            var executeLabel = string.Format(
                CultureInfo.CurrentCulture,
                OmniLoc.Get(feature, "Feature.TimeCardGuard.ExecuteNow"),
                actionText);
            var staySize = OmniControls.CompactButtonSize(stayLabel);
            var executeSize = OmniControls.CompactButtonSize(executeLabel);
            var buttonGap = OmniTheme.Scale(10f);
            var buttonsWidth = staySize.X + buttonGap + executeSize.X;
            var buttonRowHeight = MathF.Max(staySize.Y, executeSize.Y);

            var contentInset = OmniTheme.WindowInset();
            var chromeInset = OmniTheme.ChromeFrameInset();
            var titleHeight = OmniTheme.TitleBarHeight();
            var bodyPad = OmniTheme.Scale(OmniTheme.Tokens.WindowPadding);
            var barHeight = OmniTheme.Scale(8f);
            var sectionGap = OmniTheme.Scale(12f);
            var outerInsetX = (chromeInset + contentInset + bodyPad.X) * 2f;
            var outerInsetY = (chromeInset * 2f) + titleHeight + (contentInset + bodyPad.Y) * 2f;

            var workArea = OmniWindowPlacement.GetWorkArea(WINDOW_ID).Size;
            var maxWindowWidth = MathF.Max(OmniTheme.Scale(320f), MathF.Min(OmniTheme.Scale(520f), workArea.X - OmniTheme.Scale(32f)));
            var maxContentWidth = MathF.Max(1f, maxWindowWidth - outerInsetX);
            var titleMinWidth = ImGui.CalcTextSize(title).X + OmniTheme.TitleExpandIconRight() + OmniTheme.Scale(28f);
            var singleLineTextWidth = MathF.Max(
                MathF.Max(ImGui.CalcTextSize(message).X, ImGui.CalcTextSize(sizingMessage).X),
                actionNote.Length > 0 ? ImGui.CalcTextSize(actionNote).X : 0f) + OmniTheme.Scale(8f);
            var desiredContentWidth = MathF.Max(
                buttonsWidth,
                MathF.Max(titleMinWidth, MathF.Min(singleLineTextWidth, maxContentWidth)));
            var targetWidth = MathF.Ceiling(MathF.Min(maxWindowWidth, MathF.Max(OmniTheme.Scale(340f), desiredContentWidth + outerInsetX)));
            var wrapWidth = MathF.Max(1f, targetWidth - outerInsetX);

            if (MathF.Abs(measuredContentWidth - wrapWidth) > 0.5f ||
                MathF.Abs(measuredScale - OmniTheme.ScaleValue) > 0.001f ||
                measuredLocRevision != OmniLoc.Revision ||
                measuredAction != activeAction ||
                measuredNumberMode != OmniNumberFormatter.Mode)
            {
                measuredContentHeight = 0f;
                measuredContentWidth  = wrapWidth;
                measuredScale         = OmniTheme.ScaleValue;
                measuredLocRevision   = OmniLoc.Revision;
                measuredAction        = activeAction;
                measuredNumberMode    = OmniNumberFormatter.Mode;
            }

            var buttonsStack = buttonsWidth > wrapWidth;
            var buttonsHeight = buttonsStack
                ? staySize.Y + OmniTheme.Scale(8f) + executeSize.Y
                : buttonRowHeight;
            var noteGap = OmniTheme.Scale(6f);
            var predictedTextHeight = MathF.Ceiling(MathF.Max(
                ImGui.CalcTextSize(message, false, wrapWidth).Y,
                ImGui.CalcTextSize(sizingMessage, false, wrapWidth).Y));
            var predictedNoteHeight = actionNote.Length > 0
                ? noteGap + MathF.Ceiling(ImGui.CalcTextSize(actionNote, false, wrapWidth).Y)
                : 0f;
            var predictedContentHeight = MathF.Ceiling(
                predictedTextHeight +
                predictedNoteHeight +
                sectionGap +
                barHeight +
                sectionGap +
                buttonsHeight +
                OmniTheme.Scale(4f));
            var contentHeight = MathF.Max(predictedContentHeight, measuredContentHeight);
            var targetHeight = MathF.Ceiling(outerInsetY + contentHeight);

            var expandedSize = new Vector2(targetWidth, MathF.Min(targetHeight, MathF.Max(1f, workArea.Y - OmniTheme.Scale(32f))));
            var windowSize = collapsed ? OmniTheme.CollapsedWindowSize(targetWidth) : expandedSize;
            ImGui.SetNextWindowSize(windowSize, ImGuiCond.Always);
            if (centerRequested)
            {
                OmniWindowChrome.CenterNextWindow(WINDOW_ID, expandedSize);
                centerRequested = false;
            }
            else
            {
                OmniWindowChrome.SetNextWindowPosition(WINDOW_ID);
            }

            if (focusRequested)
            {
                ImGui.SetNextWindowFocus();
                focusRequested = false;
            }

            using var styles = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero)
                .Push(ImGuiStyleVar.WindowBorderSize, 0f)
                .Push(ImGuiStyleVar.WindowRounding, 0f);
            using var colors = ImRaii.PushColor(ImGuiCol.WindowBg, Vector4.Zero);

            const ImGuiWindowFlags FLAGS = ImGuiWindowFlags.NoTitleBar |
                                           ImGuiWindowFlags.NoCollapse |
                                           ImGuiWindowFlags.NoResize |
                                           ImGuiWindowFlags.NoScrollbar |
                                           ImGuiWindowFlags.NoSavedSettings;

            var windowOpen = open;
            using var appearance = OmniWindowAppearance.BeginScope();
            if (!OmniWindowChrome.Begin(WINDOW_ID, ref windowOpen, FLAGS, collapsed: collapsed, allowMouseInput: true))
            {
                ImGui.End();
                focused = false;
                if (!windowOpen)
                {
                    feature.CancelConfirmation();
                }

                return;
            }

            focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows | ImGuiFocusedFlags.NoPopupHierarchy);

            var windowPos = ImGui.GetWindowPos();
            var actualSize = ImGui.GetWindowSize();
            var (framePos, frameSize) = OmniWindowChrome.GetFrameBounds(windowPos, actualSize, isCollapsed: collapsed);
            var (contentPos, contentSize) = OmniWindowChrome.GetContentBounds(framePos, frameSize);

            var chrome = OmniWindowChrome.Draw(
                framePos,
                frameSize,
                isCollapsed: collapsed,
                title,
                COLLAPSE_ID,
                CLOSE_ID,
                drawTitle: true);

            if (chrome.CollapseClicked || chrome.TitleDoubleClicked)
            {
                collapsed ^= true;
            }

            if (chrome.CloseClicked || !windowOpen)
            {
                ImGui.End();
                feature.CancelConfirmation();
                return;
            }

            if (!collapsed)
            {
                ImGui.SetCursorScreenPos(contentPos);
                OmniControls.DrawPanelBackground(contentPos, contentSize, OmniTheme.Tokens.Surface);
                using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, bodyPad))
                using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
                using (var child = ImRaii.Child("##timeCardGuardConfirmBody", contentSize, false,
                           ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
                {
                    if (child)
                    {
                        var innerOrigin = contentPos + bodyPad;
                        var bodyWidth = MathF.Max(1f, contentSize.X - bodyPad.X * 2f);
                        using (ImRaii.TextWrapPos(bodyPad.X + bodyWidth))
                            ImGui.TextUnformatted(message);

                        var textBottomY = MathF.Max(predictedTextHeight, ImGui.GetItemRectMax().Y - innerOrigin.Y);
                        if (actionNote.Length > 0)
                        {
                            ImGui.SetCursorPos(new Vector2(bodyPad.X, bodyPad.Y + textBottomY + noteGap));
                            using (ImRaii.TextWrapPos(bodyPad.X + bodyWidth))
                            {
                                if (activeAction == IdleExitAction.ShutdownComputer)
                                {
                                    using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Warning))
                                        ImGui.TextUnformatted(actionNote);
                                }
                                else
                                {
                                    ImGui.TextDisabled(actionNote);
                                }
                            }

                            textBottomY = MathF.Max(predictedTextHeight + predictedNoteHeight, ImGui.GetItemRectMax().Y - innerOrigin.Y);
                        }

                        var barTopY = textBottomY + sectionGap;
                        var barStart = new Vector2(innerOrigin.X, innerOrigin.Y + barTopY);
                        var barEnd = barStart + new Vector2(bodyWidth, barHeight);
                        var drawList = ImGui.GetWindowDrawList();
                        var radius = barHeight * 0.5f;
                        drawList.AddRectFilled(barStart, barEnd, OmniTheme.Color(OmniTheme.Tokens.Border with { W = 0.45f }), radius);
                        var fillWidth = bodyWidth * progress;
                        if (fillWidth > 0.5f)
                        {
                            var fillColor = progress <= 0.25f ? OmniTheme.Tokens.Error : OmniTheme.Tokens.Warning;
                            drawList.AddRectFilled(barStart, barStart + new Vector2(fillWidth, barHeight), OmniTheme.Color(fillColor), radius);
                        }

                        var buttonsTopY = barTopY + barHeight + sectionGap;
                        var stackButtons = buttonsWidth > bodyWidth;
                        ImGui.SetCursorPos(new Vector2(
                            bodyPad.X + MathF.Max(0f, (bodyWidth - (stackButtons ? staySize.X : buttonsWidth)) * 0.5f),
                            bodyPad.Y + buttonsTopY));
                        if (OmniControls.SmallButton(stayLabel, true, staySize))
                        {
                            feature.CancelConfirmation();
                        }

                        var maxBottomY = ImGui.GetItemRectMax().Y - innerOrigin.Y;

                        if (stackButtons)
                        {
                            ImGui.SetCursorPos(new Vector2(
                                bodyPad.X + MathF.Max(0f, (bodyWidth - executeSize.X) * 0.5f),
                                bodyPad.Y + buttonsTopY + staySize.Y + OmniTheme.Scale(8f)));
                        }
                        else
                        {
                            ImGui.SetCursorPos(new Vector2(
                                bodyPad.X + MathF.Max(0f, (bodyWidth - buttonsWidth) * 0.5f) + staySize.X + buttonGap,
                                bodyPad.Y + buttonsTopY));
                        }

                        if (OmniControls.SmallButton(executeLabel, false, executeSize))
                        {
                            feature.ExecuteConfirmationNow();
                        }

                        maxBottomY = MathF.Max(maxBottomY, ImGui.GetItemRectMax().Y - innerOrigin.Y);
                        var requiredHeight = MathF.Ceiling(maxBottomY + OmniTheme.Scale(4f));
                        if (requiredHeight > measuredContentHeight)
                        {
                            measuredContentHeight = requiredHeight;
                        }
                    }
                }
            }

            OmniWindowChrome.DragBackground();
            OmniWindowChrome.UpdateEscapeClose(escape, this);
            ImGui.End();

            if (!open)
            {
                feature.CancelConfirmation();
            }
        }

        #region 常量

        private const string WINDOW_ID = "##OmniTimeCardGuardConfirm";
        private const string COLLAPSE_ID = "##OmniTimeCardGuardCollapse";
        private const string CLOSE_ID = "##OmniTimeCardGuardClose";

        #endregion
    }
}
