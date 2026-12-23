using System.Globalization;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class TimeCardGuard
{
    private static class Panel
    {
        public static bool Draw
        (
            Settings      config,
            TimeCardGuard feature
        )
        {
            DrawStatusRow(config, feature);
            ImGui.Spacing();
            var changed = DrawActionRow(config, feature);
            ImGui.Spacing();
            changed |= DrawTimingRow(config, feature);
            return changed;
        }

        private static void DrawStatusRow
        (
            Settings      config,
            TimeCardGuard feature
        )
        {
            var snapshot = feature.GetBillingSnapshot();
            var statusLabel = OmniLoc.Get(feature, "Feature.TimeCardGuard.StatusLabel");
            string statusText;
            Vector4 statusColor;

            switch (snapshot.State)
            {
                case BillingState.PointCard:
                    statusText = string.Format(
                        CultureInfo.CurrentCulture,
                        OmniLoc.Get(feature, "Feature.TimeCardGuard.Status.PointCard"),
                        feature.FormatDuration(snapshot.Remaining));
                    statusColor = OmniTheme.Tokens.Warning;
                    break;

                case BillingState.MonthlyCard:
                    statusText = string.Format(
                        CultureInfo.CurrentCulture,
                        OmniLoc.Get(feature, "Feature.TimeCardGuard.Status.MonthlyCard"),
                        feature.FormatDuration(snapshot.Remaining));
                    statusColor = OmniTheme.Tokens.Success;
                    break;

                case BillingState.NoPaidTime:
                    statusText  = OmniLoc.Get(feature, "Feature.TimeCardGuard.Status.NoPaidTime");
                    statusColor = OmniTheme.Tokens.Text;
                    break;

                default:
                    statusText  = OmniLoc.Get(feature, "Feature.TimeCardGuard.Status.Unknown");
                    statusColor = OmniTheme.Tokens.Warning;
                    break;
            }

            using var wrap = ImRaii.TextWrapPos(0f);
            ImGui.TextUnformatted(statusLabel);
            ImGui.SameLine(0f, OmniTheme.Scale(4f));
            using (ImRaii.PushColor(ImGuiCol.Text, statusColor))
                ImGui.TextUnformatted(statusText);

            var detail = GetRuntimeStatusDetail(config, feature);
            if (detail is null)
            {
                return;
            }

            var detailText = $" · {detail.Value.Text}";
            OmniControls.SameLineOrWrap(OmniTextMeasurements.Measure(detailText).X, 0f);
            if (detail.Value.Color is { } color)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, color))
                    ImGui.TextUnformatted(detailText);
            }
            else
            {
                ImGui.TextDisabled(detailText);
            }
        }

        private static (string Text, Vector4? Color)? GetRuntimeStatusDetail
        (
            Settings      config,
            TimeCardGuard feature
        )
        {
            if (!feature.IsEnabled || !DalamudServices.ClientState.IsLoggedIn)
            {
                return null;
            }

            if (feature.IsExecutingExit)
            {
                return (
                    string.Format(
                        CultureInfo.CurrentCulture,
                        OmniLoc.Get(feature, "Feature.TimeCardGuard.Executing"),
                        feature.FormatActionLabel(feature.ActiveAction)),
                    OmniTheme.Tokens.Warning);
            }

            if (!feature.ShouldProtectCurrentSession())
            {
                return null;
            }

            if (feature.IsProtectionSuppressed())
            {
                return (OmniLoc.Get(feature, "Feature.TimeCardGuard.Suppressed"), null);
            }

            var elapsed = feature.GetCurrentIdleElapsed();
            var elapsedText = OmniNumberFormatter.FormatMinutesSeconds((long)elapsed.TotalMinutes, elapsed.Seconds);
            var thresholdText = OmniNumberFormatter.FormatMinutes(NormalizeIdleMinutes(config.IdleMinutes));

            return (
                string.Format(
                    CultureInfo.CurrentCulture,
                    OmniLoc.Get(feature, "Feature.TimeCardGuard.IdleProgress"),
                    elapsedText,
                    thresholdText),
                null);
        }

        private static bool DrawActionRow
        (
            Settings      config,
            TimeCardGuard feature
        )
        {
            var changed = false;
            var actionLabel = OmniLoc.Get(feature, "Feature.TimeCardGuard.Action");
            var returnLabel = OmniLoc.Get(feature, "Feature.TimeCardGuard.Action.ReturnToTitle");
            var exitLabel = OmniLoc.Get(feature, "Feature.TimeCardGuard.Action.ExitGame");
            var shutdownLabel = OmniLoc.Get(feature, "Feature.TimeCardGuard.Action.ShutdownComputer");

            var radioHeight = MathF.Max(ImGui.GetTextLineHeight(), OmniTheme.CheckboxSize());
            var returnWidth = OmniTextMeasurements.Measure(returnLabel).X + radioHeight + ImGui.GetStyle().ItemInnerSpacing.X;
            var exitWidth = OmniTextMeasurements.Measure(exitLabel).X + radioHeight + ImGui.GetStyle().ItemInnerSpacing.X;
            var shutdownWidth = OmniTextMeasurements.Measure(shutdownLabel).X + radioHeight + ImGui.GetStyle().ItemInnerSpacing.X;

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(actionLabel);

            OmniControls.SameLineOrWrap(returnWidth);
            if (OmniControls.RadioButton(returnLabel, config.TimeoutAction == IdleExitAction.ReturnToTitle) &&
                config.TimeoutAction != IdleExitAction.ReturnToTitle)
            {
                config.TimeoutAction = IdleExitAction.ReturnToTitle;
                changed              = true;
            }

            OmniControls.SameLineOrWrap(exitWidth);
            if (OmniControls.RadioButton(exitLabel, config.TimeoutAction == IdleExitAction.ExitGame) &&
                config.TimeoutAction != IdleExitAction.ExitGame)
            {
                config.TimeoutAction = IdleExitAction.ExitGame;
                changed              = true;
            }

            OmniControls.SameLineOrWrap(shutdownWidth);
            if (OmniControls.RadioButton(shutdownLabel, config.TimeoutAction == IdleExitAction.ShutdownComputer) &&
                config.TimeoutAction != IdleExitAction.ShutdownComputer)
            {
                config.TimeoutAction = IdleExitAction.ShutdownComputer;
                changed              = true;
            }

            return changed;
        }

        private static bool DrawTimingRow
        (
            Settings      config,
            TimeCardGuard feature
        )
        {
            var changed = false;
            var idleLabel = OmniLoc.Get(feature, "Feature.TimeCardGuard.IdleMinutes");
            var idleHelp = OmniLoc.Get(feature, "Feature.TimeCardGuard.IdleMinutes.Help");
            var confirmLabel = OmniLoc.Get(feature, "Feature.TimeCardGuard.ConfirmSeconds");
            var confirmHelp = OmniLoc.Get(feature, "Feature.TimeCardGuard.ConfirmSeconds.Help");
            var previewLabel = OmniLoc.Get(feature, "Feature.TimeCardGuard.Preview");

            var idleFormat = OmniNumberFormatter.MinutesFormat("%d");
            var confirmFormat = OmniNumberFormatter.SecondsFormat("%d");

            var sliderHeight = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
            var idleSliderWidth = MathF.Max(
                OmniTheme.Scale(116f),
                OmniControls.MeasureIntInput(MAX_IDLE_MINUTES, idleFormat).X + OmniTheme.Scale(28f));
            var confirmSliderWidth = MathF.Max(
                OmniTheme.Scale(116f),
                OmniControls.MeasureIntInput(MAX_CONFIRM_SECONDS, confirmFormat).X + OmniTheme.Scale(28f));
            var previewSize = OmniControls.CompactButtonSize(previewLabel);

            using var table = OmniControls.SettingsTable(
                "##timeCardGuardTiming",
                [
                    OmniControls.MeasureGroup(
                        [OmniTextMeasurements.Measure(idleLabel), new(idleSliderWidth, sliderHeight), OmniControls.HelpIconSize()]),
                    OmniControls.MeasureGroup(
                        [OmniTextMeasurements.Measure(confirmLabel), new(confirmSliderWidth, sliderHeight), OmniControls.HelpIconSize()]),
                    previewSize
                ],
                ["##timeCardGuardIdle", "##timeCardGuardConfirm", "##timeCardGuardPreview"],
                flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
                columnsPerRow: 3);
            if (!table)
            {
                return false;
            }

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(idleLabel);
            OmniControls.SameLineOrWrap(idleSliderWidth);
            var idleMinutes = NormalizeIdleMinutes(config.IdleMinutes);
            if (OmniControls.SliderInt(
                    "##timeCardGuardIdleMinutes",
                    ref idleMinutes,
                    MIN_IDLE_MINUTES,
                    MAX_IDLE_MINUTES,
                    idleFormat,
                    idleSliderWidth))
            {
                config.IdleMinutes = Math.Clamp(idleMinutes, MIN_IDLE_MINUTES, MAX_IDLE_MINUTES);
            }

            changed |= ImGui.IsItemDeactivatedAfterEdit();
            ImGui.SameLine(0f, OmniTheme.Scale(4f));
            OmniControls.HelpIcon(idleHelp, idleLabel);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(confirmLabel);
            OmniControls.SameLineOrWrap(confirmSliderWidth);
            var confirmSeconds = NormalizeConfirmSeconds(config.ConfirmSeconds);
            if (OmniControls.SliderInt(
                    "##timeCardGuardConfirmSeconds",
                    ref confirmSeconds,
                    MIN_CONFIRM_SECONDS,
                    MAX_CONFIRM_SECONDS,
                    confirmFormat,
                    confirmSliderWidth))
            {
                config.ConfirmSeconds = Math.Clamp(confirmSeconds, MIN_CONFIRM_SECONDS, MAX_CONFIRM_SECONDS);
            }

            changed |= ImGui.IsItemDeactivatedAfterEdit();
            ImGui.SameLine(0f, OmniTheme.Scale(4f));
            OmniControls.HelpIcon(confirmHelp, confirmLabel);

            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!feature.IsEnabled || feature.IsExecutingExit))
            {
                if (OmniControls.SmallButton(previewLabel, false, previewSize))
                {
                    feature.OpenPreviewConfirmation();
                }
            }

            return changed;
        }
    }
}
