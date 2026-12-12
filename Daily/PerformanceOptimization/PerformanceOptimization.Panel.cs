using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class PerformanceOptimization
{
    public override bool DrawSettings()
    {
        var textColor  = OmniTheme.Tokens.Text;
        var subtleText = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.78f);

        if (nativeConflictPlugin is not null)
        {
            OmniControls.TextWrapped(
                OmniTheme.Tokens.Warning,
                string.Format(Text("StatusNativeConflict"), nativeConflictPlugin));
            ImGui.Spacing();
        }

        var statusColor = IsEnabled ? textColor : subtleText;
        var statusText = !IsEnabled
            ? Text("StatusInactive")
            : currentFPS > 0 && frameTimeP50MS > 0f
                ? string.Format(
                    Text("StatusPerformance"),
                    currentFPS,
                    OmniNumberFormatter.FormatMilliseconds(frameTimeP50MS, "0.0"),
                    onePercentLowFPS.ToString("0"))
                : Text("StatusPerformanceWaiting");

#if DEBUG
        var debugLabel = OmniLoc.Get("Common.DebugLogging");
        var changed    = false;
        using (var table = OmniControls.SettingsTable(
            "##perfOptStatusTable",
            [OmniTextMeasurements.Measure(statusText), OmniControls.MeasureCheckbox(debugLabel)],
            ["##perf", "##debug"],
            columnsPerRow: 2,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            if (table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                OmniControls.TextWrapped(statusColor, statusText);
                ImGui.TableNextColumn();
                changed = OmniControls.Checkbox(debugLabel, ref config.DebugLogging);
            }
        }

        if (changed)
        {
            ApplyDebugLoggingState();
        }

        return changed;
#else
        OmniControls.TextWrapped(statusColor, statusText);
        return false;
#endif
    }
}