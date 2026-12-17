using Dalamud.Plugin.Services;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class PerformanceOptimization : OmniModuleBase
{
    public override string ModuleName => nameof(PerformanceOptimization);

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]       = "PerformanceOptimizationTitle",
            ["Description"] = "PerformanceOptimizationDescription"
        });

    private ResolvedEngineLayout?   nativeLayout;
    private NativeEngineController? nativeController;
    private EngineHookController?   engineHooks;
    private bool                    mainThreadIDSynced;

    protected override void OnStart(FeatureLifetime activation)
    {
        mainThreadIDSynced = false;

        try
        {
            StartNativeController();

            activation.OnStopping(() => DalamudServices.Framework.Update -= OnUpdate);
            DalamudServices.Framework.Update += OnUpdate;
        }
        catch (Exception ex)
        {
            DisposeNativeController();
            DalamudServices.PluginLog.Error(ex, "[PerformanceOptimization] Failed to start module.");
            throw;
        }
    }

    protected override void OnStop()
    {
        DisposeNativeController();
        mainThreadIDSynced = false;
    }

    private void OnUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        if (!mainThreadIDSynced)
        {
            var mainTID = NativeMemoryHelper.GetCurrentThreadID();
            nativeController?.UpdateMainThreadID(mainTID);
            engineHooks?.UpdateMainThreadID(mainTID);
            mainThreadIDSynced = true;
        }

        engineHooks?.Update();
    }

    private void StartNativeController()
    {
        nativeLayout ??= EngineLayoutResolver.ResolveForCurrentProcess();
        var mainTID = DalamudServices.Framework.IsInFrameworkUpdateThread
            ? NativeMemoryHelper.GetCurrentThreadID()
            : 0U;
        mainThreadIDSynced = mainTID != 0U;
        nativeController   = new(nativeLayout, mainTID);
        engineHooks        = new(nativeLayout, mainTID);
    }

    private void DisposeNativeController()
    {
        engineHooks?.Dispose();
        engineHooks = null;
        nativeController?.Dispose();
        nativeController = null;
    }
}
