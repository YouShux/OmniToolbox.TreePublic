using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class StatusOrder
{
    public enum SortMode
    {
        Default       = 0,
        ShortestFirst = 1,
        LongestFirst  = 2
    }

    private static readonly SortMode[] SupportedModes =
    [
        SortMode.Default,
        SortMode.ShortestFirst,
        SortMode.LongestFirst
    ];

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = false;
        var innerSpacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();
        var buffLabel = Text("BuffOrder");
        var debuffLabel = Text("DebuffOrder");
        var comboWidth = MeasureMaxModeComboWidth();

        changed |= DrawModeSelector(
            buffLabel,
            "##statusOrderBuffCombo",
            Text("BuffOrder.Help"),
            ref config.BuffOrder,
            comboWidth,
            innerSpacing,
            helpSpacing,
            helpSize);

        var debuffGroupWidth = OmniTextMeasurements.Measure(debuffLabel).X +
                               innerSpacing +
                               comboWidth +
                               helpSpacing +
                               helpSize.X;
        OmniControls.SameLineOrWrap(debuffGroupWidth, OmniTheme.ContentGap());

        changed |= DrawModeSelector(
            debuffLabel,
            "##statusOrderDebuffCombo",
            Text("DebuffOrder.Help"),
            ref config.DebuffOrder,
            comboWidth,
            innerSpacing,
            helpSpacing,
            helpSize);

        if (changed)
        {
            config.Normalize();
            OnSettingsChanged();
        }

        return changed;
    }

    public override bool ResetSettings()
    {
        if (!config.ResetToDefaults())
        {
            return false;
        }

        OnSettingsChanged();
        return true;
    }

    private bool DrawModeSelector
    (
        string       label,
        string       comboID,
        string       helpText,
        ref SortMode mode,
        float        comboWidth,
        float        innerSpacing,
        float        helpSpacing,
        Vector2      helpSize
    )
    {
        var changed = false;
        var currentName = GetModeName(mode);

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        OmniControls.SameLineOrWrap(OmniControls.MeasureCombo(currentName).X + helpSpacing + helpSize.X, innerSpacing);

        var width = MathF.Min(comboWidth, MathF.Max(1f, ImGui.GetContentRegionAvail().X - helpSpacing - helpSize.X));
        using (var combo = OmniControls.Combo(comboID, currentName, width))
        {
            if (combo)
            {
                foreach (var option in SupportedModes)
                {
                    if (!ImGui.Selectable(GetModeName(option), mode == option) || mode == option)
                    {
                        continue;
                    }

                    mode    = option;
                    changed = true;
                }
            }
        }

        OmniControls.SameLineOrWrap(helpSize.X, helpSpacing);
        OmniControls.HelpIcon(helpText, referenceText: currentName);
        return changed;
    }

    private float MeasureMaxModeComboWidth()
    {
        var width = OmniTheme.Scale(140f);
        foreach (var mode in SupportedModes)
        {
            width = MathF.Max(width, OmniControls.MeasureCombo(GetModeName(mode)).X);
        }

        return width;
    }

    private string GetModeName(SortMode mode) => Text(mode switch
    {
        SortMode.ShortestFirst => "Mode.ShortestFirst",
        SortMode.LongestFirst  => "Mode.LongestFirst",
        _                      => "Mode.Default"
    });

    public sealed class Settings
    {
        public SortMode BuffOrder   = SortMode.ShortestFirst;
        public SortMode DebuffOrder = SortMode.ShortestFirst;

        public void Normalize()
        {
            if (!Enum.IsDefined(BuffOrder))
            {
                BuffOrder = SortMode.ShortestFirst;
            }

            if (!Enum.IsDefined(DebuffOrder))
            {
                DebuffOrder = SortMode.ShortestFirst;
            }
        }

        internal bool ResetToDefaults()
        {
            var defaults = new Settings();
            if (BuffOrder == defaults.BuffOrder && DebuffOrder == defaults.DebuffOrder)
            {
                return false;
            }

            BuffOrder   = defaults.BuffOrder;
            DebuffOrder = defaults.DebuffOrder;
            return true;
        }
    }
}
