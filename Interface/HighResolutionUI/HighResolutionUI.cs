using System.IO;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools;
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
            ["Feature.HighResolutionUI.StatusSummary"] = "Feature.HighResolutionUI.StatusSummary",
            ["Feature.HighResolutionUI.StatusOff"] = "Feature.HighResolutionUI.StatusOff",
            ["Feature.HighResolutionUI.StatusTextDetail"] = "Feature.HighResolutionUI.StatusTextDetail",
            ["Feature.HighResolutionUI.StatusIconDetail"] = "Feature.HighResolutionUI.StatusIconDetail",
            ["Feature.HighResolutionUI.StatusFontDefault"] = "Feature.HighResolutionUI.StatusFontDefault",
            ["Feature.HighResolutionUI.StatusFontActive"] = "Feature.HighResolutionUI.StatusFontActive",
            ["Feature.HighResolutionUI.StatusFontReloading"] = "Feature.HighResolutionUI.StatusFontReloading",
            ["Feature.HighResolutionUI.StatusFontMissing"] = "Feature.HighResolutionUI.StatusFontMissing",
            ["Feature.HighResolutionUI.StatusPenumbraConflict"] = "Feature.HighResolutionUI.StatusPenumbraConflict",
            ["Feature.HighResolutionUI.ExcludeNamePlate"] = "Feature.HighResolutionUI.ExcludeNamePlate",
            ["Feature.HighResolutionUI.ExcludeNamePlate.Help"] = "Feature.HighResolutionUI.ExcludeNamePlate.Help",
            ["Feature.HighResolutionUI.SectionFont"] = "Feature.HighResolutionUI.SectionFont",
            ["Feature.HighResolutionUI.EnableCustomFont"] = "Feature.HighResolutionUI.EnableCustomFont",
            ["Feature.HighResolutionUI.EnableCustomFont.Help"] = "Feature.HighResolutionUI.EnableCustomFont.Help",
            ["Feature.HighResolutionUI.ImportLocalPack"] = "Feature.HighResolutionUI.ImportLocalPack",
            ["Feature.HighResolutionUI.ImportLocalPack.Help"] = "Feature.HighResolutionUI.ImportLocalPack.Help",
            ["Feature.HighResolutionUI.ImportDialogTitle"] = "Feature.HighResolutionUI.ImportDialogTitle",
            ["Feature.HighResolutionUI.OpenFontRepo"] = "Feature.HighResolutionUI.OpenFontRepo",
            ["Feature.HighResolutionUI.OpenFontRepo.Help"] = "Feature.HighResolutionUI.OpenFontRepo.Help",
            ["Feature.HighResolutionUI.RestoreDefaultFont"] = "Feature.HighResolutionUI.RestoreDefaultFont",
            ["Feature.HighResolutionUI.RestoreDefaultFont.Help"] = "Feature.HighResolutionUI.RestoreDefaultFont.Help",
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
            });
    }

    public override bool HasSettings => true;

    public override bool ResetSettings()
    {
        config.ResetToDefaults();
        lastFontOperationError = string.Empty;
        if (IsEnabled)
        {
            ApplyTextHDSettings();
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

        if (fontStore.PurgeStalePresetPacks(fontLoader.WasPackServedInSession, config.SelectedFontPackID))
        {
            config.SelectedFontPackID = string.Empty;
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
        fontLoader.NotifyStartupScaleState(originalDefaultTextureScale == TEXTURE_SCALE_2X);
        if (!SyncFontState(triggerReload: true))
        {
            InvalidateAllTextFontCaches();
            RefreshAllLoadedAddonTextNodes(forceRebuildCache: true, sharpenText: true);
        }
    }

    protected override void OnStop()
    {
        var unloading = DalamudServices.Framework.IsFrameworkUnloading;
        StopSamplerCrisp();
        StopFontSupersample();
        StopTextHD(restoreNodes: !unloading);
        StopIconHD(restoreSystemConfig: !unloading);
        var fontReloadTriggered = fontLoader.Deactivate(triggerVanillaReload: !unloading);
        if (!unloading)
        {
            if (fontReloadTriggered)
            {
                StartPostStopFontRefresh();
            }
            else
            {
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
        CancelActiveFontDownload();
        StopSamplerCrisp();
        fontLoader.Dispose();
    }

    private void OnAddonLifecycleChanged(AddonEvent type, AddonArgs args)
    {
        if (!IsEnabled || Activation.IsStopping || args.Addon.IsNull)
        {
            return;
        }

        var addon = (AtkUnitBase*)args.Addon.Address;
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

            if (fontLoader.HasAnyFontSlotFailed() ||
                (fontLoader.AppliedPackID.Length > 0 && nowUTC > pendingFontReloadDeadlineUTC))
            {
                pendingFontCacheRefresh = false;
                sawFontReloadInProgress = false;
                if (fontLoader.AppliedPackID.Length > 0)
                {
                    lastFontOperationError = Text("Error.FontLoadFailed");
                    fontLoader.RollbackFailedCustomFont(ShouldUseHighResChineseFontTable(), keepDefaultScale2x: true);
                }
            }
            else if (fontReady && (sawFontReloadInProgress || nowUTC >= pendingFontReloadMinReadyUTC))
            {
                pendingFontCacheRefresh = false;
                sawFontReloadInProgress = false;
                InvalidateAllFontRendererCaches();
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
    }

    private void OnPostStopFontReloadUpdate(IFramework _)
    {
        if (IsEnabled || DalamudServices.Framework.IsFrameworkUnloading)
        {
            CancelPostStopFontRefresh();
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
            return;
        }

        if (fontReady && (postStopSawReloadInProgress || nowUTC >= postStopMinReadyUTC))
        {
            CancelPostStopFontRefresh();
            InvalidateAllFontRendererCaches();
            RefreshAllLoadedAddonTextNodes(forceRebuildCache: true, sharpenText: false);
        }
    }

    private void PrepareForNativeFontReload()
    {
        InvalidateAllFontRendererCaches();
        InvalidateAllTextFontCaches();
    }

    private bool SyncFontState(bool triggerReload)
    {
        var errorKey = fontLoader.ApplyConfiguration(
            enableCustomFont: config.EnableCustomFont,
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

    private static bool IsFontManagerReady()
    {
        var stage = AtkStage.Instance();
        return stage != null && stage->AtkFontManager != null && stage->AtkFontManager->SetupState == 2U;
    }

    private string Text(string suffix) => OmniLoc.Get(this, $"Feature.HighResolutionUI.{suffix}");
}
