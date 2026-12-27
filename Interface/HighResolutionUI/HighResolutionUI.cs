using System.IO;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class HighResolutionUI : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "HighResolutionUITitle",
            ["Description"] = "HighResolutionUIDescription",
            ["Feature.HighResolutionUI.StatusFontReloading"] = "Feature.HighResolutionUI.StatusFontReloading",
            ["Feature.HighResolutionUI.StatusPenumbraConflict"] = "Feature.HighResolutionUI.StatusPenumbraConflict",
            ["Feature.HighResolutionUI.SectionFont"] = "Feature.HighResolutionUI.SectionFont",
            ["Feature.HighResolutionUI.ImportLocalPack"] = "Feature.HighResolutionUI.ImportLocalPack",
            ["Feature.HighResolutionUI.ImportLocalPack.Help"] = "Feature.HighResolutionUI.ImportLocalPack.Help",
            ["Feature.HighResolutionUI.ImportDialogTitle"] = "Feature.HighResolutionUI.ImportDialogTitle",
            ["Feature.HighResolutionUI.OpenFontRepo"] = "Feature.HighResolutionUI.OpenFontRepo",
            ["Feature.HighResolutionUI.OpenFontRepo.Help"] = "Feature.HighResolutionUI.OpenFontRepo.Help",
            ["Feature.HighResolutionUI.Column.Name"] = "Feature.HighResolutionUI.Column.Name",
            ["Feature.HighResolutionUI.Column.Source"] = "Feature.HighResolutionUI.Column.Source",
            ["Feature.HighResolutionUI.Column.Status"] = "Feature.HighResolutionUI.Column.Status",
            ["Feature.HighResolutionUI.Column.Actions"] = "Feature.HighResolutionUI.Column.Actions",
            ["Feature.HighResolutionUI.Source.Preset"] = "Feature.HighResolutionUI.Source.Preset",
            ["Feature.HighResolutionUI.Source.Local"] = "Feature.HighResolutionUI.Source.Local",
            ["Feature.HighResolutionUI.PackStatus.NotDownloaded"] = "Feature.HighResolutionUI.PackStatus.NotDownloaded",
            ["Feature.HighResolutionUI.PackStatus.Downloading"] = "Feature.HighResolutionUI.PackStatus.Downloading",
            ["Feature.HighResolutionUI.PackStatus.Extracting"] = "Feature.HighResolutionUI.PackStatus.Extracting",
            ["Feature.HighResolutionUI.PackStatus.Downloaded"] = "Feature.HighResolutionUI.PackStatus.Downloaded",
            ["Feature.HighResolutionUI.PackStatus.Selected"] = "Feature.HighResolutionUI.PackStatus.Selected",
            ["Feature.HighResolutionUI.PackStatus.Active"] = "Feature.HighResolutionUI.PackStatus.Active",
            ["Feature.HighResolutionUI.Action.Download"] = "Feature.HighResolutionUI.Action.Download",
            ["Feature.HighResolutionUI.Action.Cancel"] = "Feature.HighResolutionUI.Action.Cancel",
            ["Feature.HighResolutionUI.Action.Apply"] = "Feature.HighResolutionUI.Action.Apply",
            ["Feature.HighResolutionUI.Action.Restore"] = "Feature.HighResolutionUI.Action.Restore",
            ["Feature.HighResolutionUI.Action.Delete"] = "Feature.HighResolutionUI.Action.Delete",
            ["Feature.HighResolutionUI.Preset.HarmonyOSSansSC"] = "Feature.HighResolutionUI.Preset.HarmonyOSSansSC",
            ["Feature.HighResolutionUI.Preset.SourceHanSansSCBold"] = "Feature.HighResolutionUI.Preset.SourceHanSansSCBold",
            ["Feature.HighResolutionUI.Preset.SarasaMonoSCBold"] = "Feature.HighResolutionUI.Preset.SarasaMonoSCBold",
            ["Feature.HighResolutionUI.Preset.MapleMonoCN"] = "Feature.HighResolutionUI.Preset.MapleMonoCN",
            ["Feature.HighResolutionUI.Preset.FangZhengHeiTiBold"] = "Feature.HighResolutionUI.Preset.FangZhengHeiTiBold",
            ["Feature.HighResolutionUI.Preset.SimHeiBold"] = "Feature.HighResolutionUI.Preset.SimHeiBold",
            ["Feature.HighResolutionUI.Error.DownloadFailed"] = "Feature.HighResolutionUI.Error.DownloadFailed",
            ["Feature.HighResolutionUI.Error.InvalidTtmp2"] = "Feature.HighResolutionUI.Error.InvalidTtmp2",
            ["Feature.HighResolutionUI.Error.IncompatibleArch"] = "Feature.HighResolutionUI.Error.IncompatibleArch",
            ["Feature.HighResolutionUI.Error.AtlasLimitExceeded"] = "Feature.HighResolutionUI.Error.AtlasLimitExceeded",
            ["Feature.HighResolutionUI.Error.PathTooLong"] = "Feature.HighResolutionUI.Error.PathTooLong",
            ["Feature.HighResolutionUI.Error.HookFailed"] = "Feature.HighResolutionUI.Error.HookFailed",
            ["Feature.HighResolutionUI.Error.FontLoadFailed"] = "Feature.HighResolutionUI.Error.FontLoadFailed"
        });

    private readonly Settings          config;
    private readonly Action            saveConfig;
    private readonly HookRegistry      hookRegistry;
    private readonly FontPackStore     fontStore;
    private readonly FontLoaderService fontLoader;
    private readonly FileDialogManager fileDialogManager = new();

    private string   lastFontOperationError = string.Empty;
    private bool     pendingFontCacheRefresh;
    private bool     sawFontReloadInProgress;
    private DateTime pendingFontReloadMinReadyUTC = DateTime.MinValue;
    private DateTime pendingFontReloadDeadlineUTC = DateTime.MinValue;
    private bool     postStopRefreshSubscribed;
    private bool     postStopSawReloadInProgress;
    private DateTime postStopMinReadyUTC = DateTime.MinValue;
    private DateTime postStopDeadlineUTC = DateTime.MinValue;

    private bool IsFontReloadPending => fontLoader.IsReloading || pendingFontCacheRefresh;

    public HighResolutionUI
    (
        Settings     config,
        Action       saveConfig,
        HookRegistry hookRegistry
    )
    {
        this.config       = config;
        this.saveConfig   = saveConfig;
        this.hookRegistry = hookRegistry;

        // 缩短解压目录层级以严格低于原生 FileDescriptor._filePath 的 260 字符缓冲区上限。
        var fontsDirectory = Path.Combine(DalamudServices.PluginInterface.GetPluginConfigDirectory(), "Fonts");
        fontStore = new(fontsDirectory);
        fontLoader = new(
            fontStore,
            beforeFontReload: PrepareForNativeFontReload,
            onFontReloadDispatched: () =>
            {
                var now = DateTime.UtcNow;
                pendingFontCacheRefresh      = true;
                sawFontReloadInProgress      = !IsFontManagerReady();
                pendingFontReloadMinReadyUTC = now.AddMilliseconds(300d);
                pendingFontReloadDeadlineUTC = now.AddSeconds(20d);
            },
            onFontReloadFailed: RestoreFontRendererDrawing);
    }

    public override bool HasSettings => true;

    public override bool ResetSettings()
    {
        config.ResetToDefaults();
        lastFontOperationError = string.Empty;
        if (IsEnabled)
        {
            SyncFontState(triggerReload: true);
        }

        return true;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        CancelPostStopFontRefresh();
        lastFontOperationError  = string.Empty;
        pendingFontCacheRefresh = false;
        sawFontReloadInProgress = false;

        var textureMgr = GetTextureResourceManager();
        var startupScaleWas2x = textureMgr != null && textureMgr->DefaultTextureScale == TEXTURE_SCALE_2X;
        var hadSaved1xUIAssetType = config.SavedUIAssetType.HasValue && config.SavedUIAssetType.Value != VALUE_UI_ASSET_4K;
        fontLoader.SyncLiveStartupState(startupScaleWas2x, hadSaved1xUIAssetType);

        var configDirty = NormalizeLegacyFontConfig();
        if (fontStore.PurgeStalePresetPacks(fontLoader.WasPackServedInSession, config.SelectedFontPackID))
        {
            config.SelectedFontPackID = string.Empty;
            config.EnableCustomFont   = false;
            configDirty               = true;
        }

        if (configDirty)
        {
            saveConfig();
        }

        activation.OnStopping(() =>
        {
            DalamudServices.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, OnAddonLifecycleChanged);
            DalamudServices.AddonLifecycle.UnregisterListener(AddonEvent.PostRefresh, OnAddonLifecycleChanged);
        });
        DalamudServices.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, OnAddonLifecycleChanged);
        DalamudServices.AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, OnAddonLifecycleChanged);

        activation.OnStopping(() => DalamudServices.Framework.Update -= OnFrameworkUpdate);
        DalamudServices.Framework.Update += OnFrameworkUpdate;

        StartTextHD(refreshLoadedNodes: false);
        StartFontSupersample();
        StartIconHD();
        StartSamplerCrisp();
        if (!SyncFontState(triggerReload: true))
        {
            if (!IsFontManagerReady())
            {
                var now = DateTime.UtcNow;
                pendingFontCacheRefresh      = true;
                sawFontReloadInProgress      = true;
                pendingFontReloadMinReadyUTC = now.AddMilliseconds(300d);
                pendingFontReloadDeadlineUTC = now.AddSeconds(20d);
            }
            else
            {
                RestoreFontRendererDrawing();
                InvalidateAllTextFontCaches();
                RefreshAllLoadedAddonTextNodes(forceRebuildCache: true, sharpenText: true);
            }
        }
    }

    protected override void OnStop()
    {
        var unloading = DalamudServices.Framework.IsFrameworkUnloading;
        // 插件整体卸载或卫月热重载时 OnDestroy 会立即解绑 Framework.Update，不能再发起无人看护的异步字库重载。
        var skipVanillaFontReload = unloading || IsDisposing;
        StopSamplerCrisp();
        StopFontSupersample();
        var fontReloadTriggered = fontLoader.Deactivate(triggerVanillaReload: !skipVanillaFontReload);
        StopTextHD(
            restoreNodes: !unloading,
            keepBuildFontCacheGuard: !unloading && fontReloadTriggered);
        StopIconHD(
            restoreTextureScale: !skipVanillaFontReload,
            restoreSystemConfig: !unloading);
        if (!unloading)
        {
            if (fontReloadTriggered)
            {
                StartPostStopFontRefresh();
            }
            else if (IsFontManagerReady())
            {
                RestoreFontRendererDrawing();
                InvalidateAllTextFontCaches();
                RefreshAllLoadedAddonTextNodes(forceRebuildCache: true, sharpenText: false);
            }
        }

        pendingFontCacheRefresh = false;
        sawFontReloadInProgress = false;
    }

    protected override void OnDestroy()
    {
        CancelPostStopFontRefresh();
        DisposeBuildFontCacheHook();
        RestoreFontRendererDrawing();
        CancelActiveFontDownload();
        StopSamplerCrisp();
        fontLoader.Dispose();
    }

    private readonly Dictionary<nint, (long LastTick, ushort NodeCount)> lastAddonRefreshState = [];
    private readonly List<nint>                                          staleAddonRefreshKeys = [];

    private void OnAddonLifecycleChanged(AddonEvent type, AddonArgs args)
    {
        if (!IsEnabled || Activation.IsStopping || IsFontReloadPending || args.Addon.IsNull)
        {
            return;
        }

        if (args.AddonName is NAMEPLATE_ADDON_NAME or "_FlyText" or "_PopUpText")
        {
            return;
        }

        var addon = (AtkUnitBase*)args.Addon.Address;
        var nodeCount = addon->UldManager.NodeListCount;
        var nowTick = Environment.TickCount64;
        if (type == AddonEvent.PostRefresh)
        {
            if (lastAddonRefreshState.TryGetValue(args.Addon.Address, out var prev) &&
                nowTick - prev.LastTick < (prev.NodeCount == nodeCount ? 2_000 : 250))
            {
                return;
            }

            if (lastAddonRefreshState.Count > 256)
            {
                staleAddonRefreshKeys.Clear();
                foreach (var (key, entry) in lastAddonRefreshState)
                {
                    if (nowTick - entry.LastTick > 30_000)
                        staleAddonRefreshKeys.Add(key);
                }

                for (var i = 0; i < staleAddonRefreshKeys.Count; i++)
                    lastAddonRefreshState.Remove(staleAddonRefreshKeys[i]);
            }
        }

        lastAddonRefreshState[args.Addon.Address] = (nowTick, nodeCount);
        ProcessAddonTextNodes(addon, forceRebuildCache: false);
        if (type == AddonEvent.PostSetup)
        {
            nextIconScanUTC = DateTime.MinValue;
        }
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
        {
            return;
        }

        var nowUTC = DateTime.UtcNow;
        TickIconHD(nowUTC);
        fontLoader.TickPenumbraWatch(nowUTC, ShouldUseHighResChineseFontTable());

        if (pendingFontCacheRefresh)
        {
            var fontReady = IsFontManagerReady();
            if (!fontReady)
            {
                sawFontReloadInProgress = true;
            }

            if (fontLoader.HasAnyFontSlotFailed() || nowUTC > pendingFontReloadDeadlineUTC)
            {
                pendingFontCacheRefresh = false;
                sawFontReloadInProgress = false;
                if (fontLoader.AppliedPackID.Length > 0)
                {
                    lastFontOperationError = Text("Error.FontLoadFailed");
                    if (!fontLoader.RollbackFailedCustomFont(ShouldUseHighResChineseFontTable(), keepDefaultScale2x: true))
                    {
                        RestoreFontRendererDrawing();
                    }
                }
                else
                {
                    RestoreFontRendererDrawing();
                }
            }
            else if (fontReady && (sawFontReloadInProgress || nowUTC >= pendingFontReloadMinReadyUTC))
            {
                pendingFontCacheRefresh = false;
                sawFontReloadInProgress = false;
                RestoreFontRendererDrawing();
                InvalidateAllFontRendererCaches();
                InvalidateAllTextFontCaches();
                RefreshAllLoadedAddonTextNodes(forceRebuildCache: true, sharpenText: true);
            }
        }
    }

    private void StartPostStopFontRefresh()
    {
        var now = DateTime.UtcNow;
        postStopSawReloadInProgress = !IsFontManagerReady();
        postStopMinReadyUTC         = now.AddMilliseconds(300d);
        postStopDeadlineUTC         = now.AddSeconds(20d);
        if (!postStopRefreshSubscribed)
        {
            DalamudServices.Framework.Update += OnPostStopFontReloadUpdate;
            postStopRefreshSubscribed = true;
        }
    }

    private void CancelPostStopFontRefresh()
    {
        if (postStopRefreshSubscribed)
        {
            DalamudServices.Framework.Update -= OnPostStopFontReloadUpdate;
            postStopRefreshSubscribed = false;
        }

        postStopSawReloadInProgress = false;
        if (!IsEnabled)
        {
            DisposeBuildFontCacheHook();
        }
    }

    private void OnPostStopFontReloadUpdate(IFramework _)
    {
        if (IsEnabled || DalamudServices.Framework.IsFrameworkUnloading)
        {
            CancelPostStopFontRefresh();
            if (DalamudServices.Framework.IsFrameworkUnloading)
            {
                RestoreFontRendererDrawing();
            }

            return;
        }

        var nowUTC = DateTime.UtcNow;
        var fontReady = IsFontManagerReady();
        if (!fontReady)
        {
            postStopSawReloadInProgress = true;
        }

        if (nowUTC > postStopDeadlineUTC)
        {
            CancelPostStopFontRefresh();
            RestoreFontRendererDrawing();
            return;
        }

        if (fontReady && (postStopSawReloadInProgress || nowUTC >= postStopMinReadyUTC))
        {
            CancelPostStopFontRefresh();
            RestoreFontRendererDrawing();
            InvalidateAllFontRendererCaches();
            InvalidateAllTextFontCaches();
            RefreshAllLoadedAddonTextNodes(forceRebuildCache: true, sharpenText: false);
        }
    }

    private void PrepareForNativeFontReload()
    {
        SuspendFontRendererDrawing();
        InvalidateAllFontRendererCaches();
        InvalidateAllTextFontCaches();
    }

    private bool NormalizeLegacyFontConfig()
    {
        if (!config.EnableCustomFont && config.SelectedFontPackID.Length > 0)
        {
            config.SelectedFontPackID = string.Empty;
            return true;
        }

        var shouldEnable = config.SelectedFontPackID.Length > 0;
        if (config.EnableCustomFont != shouldEnable)
        {
            config.EnableCustomFont = shouldEnable;
            return true;
        }

        return false;
    }

    private bool SyncFontState(bool triggerReload)
    {
        var errorKey = fontLoader.ApplyConfiguration(
            enableCustomFont: config.SelectedFontPackID.Length > 0,
            selectedPackID: config.SelectedFontPackID,
            useHighResChineseTable: ShouldUseHighResChineseFontTable(),
            keepDefaultScale2x: true,
            triggerReload: triggerReload,
            formatError: FormatFontError,
            out var reloadTriggered);
        if (errorKey.Length > 0)
        {
            lastFontOperationError = errorKey;
        }

        return reloadTriggered;
    }

    private static bool ShouldUseHighResChineseFontTable() =>
        FontPackFiles.IsChineseFontArchitecture();

    private static bool IsFontManagerReady() => FontLoaderService.AreNativeFontsReady();

    private string Text(string suffix) => OmniLoc.Get(this, $"Feature.HighResolutionUI.{suffix}");
}
