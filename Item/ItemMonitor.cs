using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed class ItemMonitor(Func<IDisposable> acquireRuntime) : OmniModuleBase
{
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

    protected override void OnStart(FeatureLifetime activation) => activation.Add(acquireRuntime());
}
