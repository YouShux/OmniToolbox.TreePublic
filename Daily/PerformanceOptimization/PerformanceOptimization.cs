using System.Diagnostics;
using System.Threading;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class PerformanceOptimization : OmniModuleBase
{
    private const int FRAME_WINDOW_SIZE = 120;

    public override string ModuleName => nameof(PerformanceOptimization);

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Daily
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]                                                   = "PerformanceOptimizationTitle",
            ["Description"]                                             = "PerformanceOptimizationDescription",
            ["Feature.PerformanceOptimization.StatusPerformance"]       = "Feature.PerformanceOptimization.StatusPerformance",
            ["Feature.PerformanceOptimization.StatusPerformanceWaiting"] = "Feature.PerformanceOptimization.StatusPerformanceWaiting",
            ["Feature.PerformanceOptimization.StatusInactive"]          = "Feature.PerformanceOptimization.StatusInactive",
            ["Feature.PerformanceOptimization.StatusNativeConflict"]    = "Feature.PerformanceOptimization.StatusNativeConflict"
        });

    private readonly double[] frameTimeWindowMS = new double[FRAME_WINDOW_SIZE];
    private readonly double[] sortedFrameTimes  = new double[FRAME_WINDOW_SIZE];

    private ResolvedEngineLayout?   nativeLayout;
    private NativeEngineController? nativeController;
    private string?                 nativeConflictPlugin;
    private int                     pluginConflictDirty;
    private long                    lastFrameTimestamp;
    private int                     frameSampleIndex;
    private int                     frameSampleCount;
    private DateTime                nextMetricRolloverUTC;
    private int                     framesThisSecond;
    private int                     currentFPS;
    private float                   frameTimeP50MS;
    private float                   onePercentLowFPS;
    private bool                    mainThreadIDSynced;
#if DEBUG
    private readonly Settings       config;
    private DateTime                nextDebugLogUTC;
#endif

    public PerformanceOptimization(Settings config)
    {
#if DEBUG
        this.config = config;
#else
        _ = config;
#endif
    }

    public override bool HasSettings => true;

    protected override void OnStart(FeatureLifetime activation)
    {
        lastFrameTimestamp    = 0;
        frameSampleIndex      = 0;
        frameSampleCount      = 0;
        framesThisSecond      = 0;
        currentFPS            = 0;
        frameTimeP50MS        = 0f;
        onePercentLowFPS      = 0f;
        mainThreadIDSynced    = false;
        pluginConflictDirty   = 0;
        nextMetricRolloverUTC = DateTime.UtcNow.AddSeconds(1d);
#if DEBUG
        nextDebugLogUTC       = DateTime.UtcNow.AddSeconds(10d);
#endif

        try
        {
            nativeConflictPlugin = FindNativeConflictingPlugin();
            if (nativeConflictPlugin is null)
            {
                StartNativeController();
            }

            LogStartupState();

            activation.OnStopping(() => DalamudServices.PluginInterface.ActivePluginsChanged -= OnActivePluginsChanged);
            DalamudServices.PluginInterface.ActivePluginsChanged += OnActivePluginsChanged;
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
        currentFPS           = 0;
        frameTimeP50MS       = 0f;
        onePercentLowFPS     = 0f;
        frameSampleCount     = 0;
        mainThreadIDSynced   = false;
        pluginConflictDirty  = 0;
        nativeConflictPlugin = null;
    }

#if DEBUG
    public override bool ResetSettings()
    {
        config.ResetToDefaults();
        ApplyDebugLoggingState();
        return true;
    }
#endif

    private void OnUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        if (!mainThreadIDSynced && nativeController is not null)
        {
            nativeController.UpdateMainThreadID(NativeMemoryHelper.GetCurrentThreadID());
            mainThreadIDSynced = true;
        }

        var nowTicks = Stopwatch.GetTimestamp();
        if (lastFrameTimestamp != 0)
        {
            var dtMS = (nowTicks - lastFrameTimestamp) * 1000.0 / Stopwatch.Frequency;
            if (dtMS is > 0.1 and < 1000.0)
            {
                frameTimeWindowMS[frameSampleIndex] = dtMS;
                frameSampleIndex = (frameSampleIndex + 1) % FRAME_WINDOW_SIZE;
                if (frameSampleCount < FRAME_WINDOW_SIZE)
                {
                    frameSampleCount++;
                }
            }
        }

        lastFrameTimestamp = nowTicks;
        framesThisSecond++;

        if (Interlocked.Exchange(ref pluginConflictDirty, 0) != 0)
        {
            var detectedConflict = FindNativeConflictingPlugin();
            if (detectedConflict != nativeConflictPlugin)
            {
                nativeConflictPlugin = detectedConflict;
                LogDebug($"Native conflict state changed: {detectedConflict ?? "none"}");
                if (detectedConflict is not null)
                {
                    DisposeNativeController();
                    mainThreadIDSynced = false;
                }
                else if (!Activation.IsStopping)
                {
                    StartNativeController();
                    LogStartupState();
                }
            }
        }

        var nowUTC = DateTime.UtcNow;
        if (nowUTC >= nextMetricRolloverUTC)
        {
            nextMetricRolloverUTC = nowUTC.AddSeconds(1d);
            currentFPS            = framesThisSecond;
            framesThisSecond      = 0;
            RecomputeFrameMetrics();
            LogPeriodicTelemetry(nowUTC);
        }
    }

    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs _) =>
        Interlocked.Exchange(ref pluginConflictDirty, 1);

    private void StartNativeController()
    {
        nativeLayout ??= EngineLayoutResolver.ResolveForCurrentProcess();
        var mainTID = DalamudServices.Framework.IsInFrameworkUpdateThread
            ? NativeMemoryHelper.GetCurrentThreadID()
            : 0U;
        mainThreadIDSynced = mainTID != 0U;
        nativeController   = new(nativeLayout, mainTID);
    }

    private void RecomputeFrameMetrics()
    {
        if (frameSampleCount < 10)
        {
            return;
        }

        Array.Copy(frameTimeWindowMS, sortedFrameTimes, frameSampleCount);
        Array.Sort(sortedFrameTimes, 0, frameSampleCount);

        frameTimeP50MS = (float)sortedFrameTimes[frameSampleCount / 2];
        var p99Index = Math.Clamp((int)(frameSampleCount * 0.99), 0, frameSampleCount - 1);
        var p99MS    = sortedFrameTimes[p99Index];
        onePercentLowFPS = p99MS > 0.05 ? (float)(1000.0 / p99MS) : 0f;
    }

#if DEBUG
    private void ApplyDebugLoggingState()
    {
        if (config.DebugLogging)
        {
            nextDebugLogUTC = DateTime.UtcNow;
            LogStartupState();
        }
    }
#endif

    [Conditional("DEBUG")]
    private void LogDebug(string message)
    {
#if DEBUG
        if (config.DebugLogging && !string.IsNullOrWhiteSpace(message))
        {
            DalamudServices.PluginLog.Information("[PerformanceOptimization] {Message}", message);
        }
#endif
    }

    [Conditional("DEBUG")]
    private void LogStartupState()
    {
#if DEBUG
        if (!config.DebugLogging)
        {
            return;
        }

        var nativeStats = nativeController?.GetTelemetry() ?? default;
        LogDebug(
            $"Start: conflict={nativeConflictPlugin ?? "none"} wake={nativeStats.WakeActive}/{nativeStats.WakeAvailable} " +
            $"spin={nativeStats.SpinActive}/{nativeStats.SpinAvailable}(barrier={nativeStats.BarrierActive}) " +
            $"render={nativeStats.RenderActive}/{nativeStats.RenderAvailable} " +
            $"font={nativeStats.FontActive}(mode={nativeStats.FontActiveMode},flat={nativeStats.FontFlatAvailable},direct={nativeStats.FontDirectAvailable},glyph={nativeStats.FontGlyphDirectActive}) " +
            $"kerning={nativeStats.KerningActive}/{nativeStats.KerningAvailable}(cache={nativeStats.KerningCacheActive}) " +
            $"addonID={nativeStats.AddonByIDActive}/{nativeStats.AddonByIDAvailable} " +
            $"addonName={nativeStats.AddonByNameActive}/{nativeStats.AddonByNameAvailable} " +
            $"nodeID={nativeStats.NodeByIDActiveCount}/{nativeStats.NodeByIDAvailable} " +
            $"textResize={nativeStats.TextResizeActive}/{nativeStats.TextResizeAvailable}");
#endif
    }

    [Conditional("DEBUG")]
    private void LogPeriodicTelemetry(DateTime nowUTC)
    {
#if DEBUG
        if (!config.DebugLogging || nowUTC < nextDebugLogUTC)
        {
            return;
        }

        nextDebugLogUTC    = nowUTC.AddSeconds(10d);
        var nativeStats    = nativeController?.GetTelemetry() ?? default;
        var avgWake        = nativeStats.WakeCalls > 0 ? (double)nativeStats.WakeSetEvents / nativeStats.WakeCalls : 0.0;
        var spinRate       = nativeStats.SpinTotal > 0 ? 100.0 * nativeStats.SpinHits / nativeStats.SpinTotal : 0.0;
        var fontRate       = nativeStats.FontTotal > 0 ? 100.0 * nativeStats.FontHits / nativeStats.FontTotal : 0.0;
        var kerningRate    = nativeStats.KerningTotal > 0 ? 100.0 * nativeStats.KerningHits / nativeStats.KerningTotal : 0.0;
        var addonIDRate    = nativeStats.AddonByIDTotal > 0 ? 100.0 * nativeStats.AddonByIDHits / nativeStats.AddonByIDTotal : 0.0;
        var nodeIDRate     = nativeStats.NodeByIDTotal > 0 ? 100.0 * nativeStats.NodeByIDHits / nativeStats.NodeByIDTotal : 0.0;
        var textResizeRate = nativeStats.TextResizeTotal > 0 ? 100.0 * nativeStats.TextResizeHits / nativeStats.TextResizeTotal : 0.0;
        LogDebug(
            $"Telemetry: fps={currentFPS} p50={frameTimeP50MS:0.0}ms low1%={onePercentLowFPS:0} " +
            $"wake={nativeStats.WakeCalls}({avgWake:0.00}/call) " +
            $"spin={nativeStats.SpinHits}/{nativeStats.SpinTotal}({spinRate:0.0}%,barrier={nativeStats.BarrierCalls}) " +
            $"render={nativeStats.RenderLoop1Active}/{nativeStats.RenderLoop2Active}/{nativeStats.RenderTotalNodes}(rebuilds={nativeStats.RenderRebuilds}) " +
            $"font=mode{nativeStats.FontActiveMode} {nativeStats.FontHits}/{nativeStats.FontTotal}({fontRate:0.00}%,glyph={nativeStats.FontGlyphDirectHits},gen={nativeStats.FontGeneration}) " +
            $"kerning={nativeStats.KerningHits}/{nativeStats.KerningTotal}({kerningRate:0.00}%,range={nativeStats.KerningRangeSkips}) " +
            $"addonID={nativeStats.AddonByIDHits}/{nativeStats.AddonByIDTotal}({addonIDRate:0.0}%) " +
            $"addonName={nativeStats.AddonByNameHits}/{nativeStats.AddonByNameTotal} " +
            $"nodeID={nativeStats.NodeByIDHits}/{nativeStats.NodeByIDTotal}({nodeIDRate:0.0}%) " +
            $"textResize={nativeStats.TextResizeHits}/{nativeStats.TextResizeTotal}({textResizeRate:0.0}%)");
#endif
    }

    private void DisposeNativeController()
    {
        nativeController?.Dispose();
        nativeController = null;
    }

    private static string? FindNativeConflictingPlugin()
    {
        foreach (var plugin in DalamudServices.PluginInterface.InstalledPlugins)
        {
            if (plugin.IsLoaded &&
                string.Equals(plugin.InternalName, "LithiumXIV", StringComparison.OrdinalIgnoreCase))
            {
                return plugin.InternalName;
            }
        }

        return null;
    }

    private string Text(string suffix) => OmniLoc.Get(this, $"Feature.PerformanceOptimization.{suffix}");
}