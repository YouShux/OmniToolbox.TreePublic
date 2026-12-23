using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed class ItemMonitor
(
    Func<IDisposable> acquireRuntime,
    Func<bool>?       drawSettings = null,
    Func<bool>?       resetSettings = null
) : OmniModuleBase
{
    public event Action? EntrySettingsChanged;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "ItemMonitorTitle",
            ["Description"] = "ItemMonitorDescription"
        });

    public override bool HasSettings => drawSettings is not null;

    public override bool DrawSettings() => drawSettings?.Invoke() == true;

    public override bool ResetSettings() => resetSettings?.Invoke() == true;

    public void NotifyEntrySettingsChanged() => EntrySettingsChanged?.Invoke();

    protected override void OnStart(FeatureLifetime activation)
    {
        activation.Add(acquireRuntime());
        EntrySettingsChanged?.Invoke();
    }

    protected override void OnStop() => EntrySettingsChanged?.Invoke();
}
