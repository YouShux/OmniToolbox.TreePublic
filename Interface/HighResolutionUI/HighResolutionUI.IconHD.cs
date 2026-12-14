using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools;
using OmenTools.Interop.Game.Helpers;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class HighResolutionUI
{
    [StructLayout(LayoutKind.Explicit, Size = 0x18)]
    private struct TextureResourceLinkNode
    {
        [FieldOffset(0x00)] public AtkTextureResource*      Resource;
        [FieldOffset(0x08)] public TextureResourceLinkNode* Previous;
        [FieldOffset(0x10)] public TextureResourceLinkNode* Next;
    }
    private const string KEY_UI_ASSET_TYPE       = "UiAssetType";
    private const uint   VALUE_UI_ASSET_4K       = 1U;
    private const int    TEXTURE_SCALE_1X        = 1;
    private const int    TEXTURE_SCALE_2X        = 2;
    private const ushort TEXTURE_STATUS_READY    = 2;
    private const ushort TEXTURE_STATUS_FAILED   = 3;
    private const int    MAX_INFLIGHT_ICON_LOADS = 12;
    private const int    MAX_ICON_HOLDERS        = 64;
    private const int    MAX_TEXTURE_LIST_SCAN   = 16384;

    private readonly Dictionary<uint, PendingIconUpgrade> pendingIconUpgrades = [];
    private readonly HashSet<uint>                        unupgradableIcons   = [];
    private readonly Dictionary<nint, int>                holderCountsByRes   = [];
    private readonly HashSet<nint>                        countedAtkTextures  = [];

    private int      originalDefaultTextureScale;
    private DateTime nextIconScanUTC      = DateTime.MinValue;
    private DateTime nextUIAssetTickUTC   = DateTime.MinValue;
    private int      loadedHighResIconCount;
    private int      hotUpgradedIconCount;

    public int LoadedHighResIconCount => loadedHighResIconCount;
    public int HotUpgradedIconCount   => hotUpgradedIconCount;

    private readonly record struct PendingIconUpgrade
    (
        uint                   IconID,
        nint                   TargetResourcePtr,
        nint                   OldHandlePtr,
        nint                   StagedResourcePtr,
        nint                   StagedHandlePtr
    );

    private void StartIconHD()
    {
        pendingIconUpgrades.Clear();
        unupgradableIcons.Clear();
        loadedHighResIconCount = 0;
        hotUpgradedIconCount   = 0;
        nextIconScanUTC        = DateTime.MinValue;
        nextUIAssetTickUTC     = DateTime.MinValue;

        var textureMgr = GetTextureResourceManager();
        originalDefaultTextureScale = textureMgr != null ? textureMgr->DefaultTextureScale : 0;

        if (textureMgr != null)
        {
            textureMgr->DefaultTextureScale = TEXTURE_SCALE_2X;
            RefreshLoadedHighResIconCount(textureMgr);
        }
    }

    private void StopIconHD(bool restoreSystemConfig)
    {
        CancelPendingIconUpgrades();
        unupgradableIcons.Clear();
        loadedHighResIconCount = 0;

        var textureMgr = GetTextureResourceManager();
        if (textureMgr != null && originalDefaultTextureScale == TEXTURE_SCALE_1X)
        {
            textureMgr->DefaultTextureScale = TEXTURE_SCALE_1X;
        }

        originalDefaultTextureScale = 0;
        if (restoreSystemConfig)
        {
            RestoreSavedUIAssetType();
        }
    }

    private void TickIconHD(DateTime nowUTC)
    {
        TickUIAssetSystemSetting(nowUTC);

        var textureMgr = GetTextureResourceManager();
        if (textureMgr == null)
        {
            return;
        }

        if (textureMgr->DefaultTextureScale != TEXTURE_SCALE_2X)
        {
            textureMgr->DefaultTextureScale = TEXTURE_SCALE_2X;
        }

        if (pendingIconUpgrades.Count > 0)
        {
            CompleteReadyIconUpgrades(textureMgr);
        }

        if (nowUTC < nextIconScanUTC)
        {
            return;
        }

        nextIconScanUTC = nowUTC.AddSeconds(1.5d);
        RefreshLoadedHighResIconCount(textureMgr);
        if (pendingIconUpgrades.Count < MAX_INFLIGHT_ICON_LOADS)
        {
            EnqueueLowResLoadedIcons(textureMgr);
        }
    }

    private void EnqueueLowResLoadedIcons(AtkTextureResourceManager* textureMgr)
    {
        BuildLoadedResourceHolderCounts();

        // 原生链表头指针位于 AtkTextureResourceManager +0x00，节点 +0x10 为 Next（FFCS StdLinkedList 首尾字段命名相反）。
        var scanned = 0;
        for (var node = *(TextureResourceLinkNode**)textureMgr;
             node != null && scanned < MAX_TEXTURE_LIST_SCAN && pendingIconUpgrades.Count < MAX_INFLIGHT_ICON_LOADS;
             node = node->Next, scanned++)
        {
            var res = node->Resource;
            if (res == null ||
                (int)res->IconId <= 0 ||
                res->Version != TEXTURE_SCALE_1X ||
                res->Count != TEXTURE_STATUS_READY ||
                pendingIconUpgrades.ContainsKey(res->IconId) ||
                unupgradableIcons.Contains(res->IconId))
            {
                continue;
            }

            var oldHandle = res->TexFileResourceHandle;
            if (!TryResolveUpgradableHolderCount(res, oldHandle, out _))
            {
                continue;
            }

            var loadedPath = oldHandle->ResourceHandle.FileName.ToString();
            if (!loadedPath.StartsWith("ui/icon/", StringComparison.OrdinalIgnoreCase) ||
                !loadedPath.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) ||
                loadedPath.EndsWith("_hr1.tex", StringComparison.OrdinalIgnoreCase))
            {
                unupgradableIcons.Add(res->IconId);
                continue;
            }

            var hrPath = string.Concat(loadedPath.AsSpan(0, loadedPath.Length - 4), "_hr1.tex");
            if (!DalamudServices.DataManager.FileExists(hrPath))
            {
                unupgradableIcons.Add(res->IconId);
                continue;
            }

            // LoadTexture(path, 2) 自动拼接 _hr1.tex 并交由原生文件线程异步加载，不阻塞渲染帧。
            var stagedRes = textureMgr->LoadTexture(loadedPath, TEXTURE_SCALE_2X);
            if (stagedRes == null || stagedRes == res || stagedRes->TexFileResourceHandle == null)
            {
                unupgradableIcons.Add(res->IconId);
                continue;
            }

            pendingIconUpgrades[res->IconId] = new(
                res->IconId,
                (nint)res,
                (nint)oldHandle,
                (nint)stagedRes,
                (nint)stagedRes->TexFileResourceHandle);
        }

        holderCountsByRes.Clear();
    }

    private void CompleteReadyIconUpgrades(AtkTextureResourceManager* textureMgr)
    {
        var anyReady = false;
        foreach (var (_, pending) in pendingIconUpgrades)
        {
            if (!IsResourcePresent(textureMgr, (AtkTextureResource*)pending.StagedResourcePtr))
            {
                anyReady = true;
                break;
            }

            var staged = (AtkTextureResource*)pending.StagedResourcePtr;
            if (staged->Count is TEXTURE_STATUS_READY or TEXTURE_STATUS_FAILED)
            {
                anyReady = true;
                break;
            }
        }

        if (!anyReady)
        {
            return;
        }

        BuildLoadedResourceHolderCounts();
        List<uint>? completedIDs = null;
        var upgradedAny = false;

        foreach (var (iconID, pending) in pendingIconUpgrades)
        {
            var stagedRes = (AtkTextureResource*)pending.StagedResourcePtr;
            var stagedHandle = (TextureResourceHandle*)pending.StagedHandlePtr;
            if (!IsResourcePresent(textureMgr, stagedRes))
            {
                (completedIDs ??= []).Add(iconID);
                continue;
            }

            if (stagedRes->Count < TEXTURE_STATUS_READY)
            {
                continue;
            }

            (completedIDs ??= []).Add(iconID);

            var targetRes = (AtkTextureResource*)pending.TargetResourcePtr;
            var oldHandle = (TextureResourceHandle*)pending.OldHandlePtr;
            var holders = 0;
            var canSwap = stagedRes->Count == TEXTURE_STATUS_READY &&
                          stagedRes->TexFileResourceHandle == stagedHandle &&
                          stagedHandle->Texture != null &&
                          IsResourcePresent(textureMgr, targetRes) &&
                          targetRes->IconId == iconID &&
                          targetRes->Version == TEXTURE_SCALE_1X &&
                          targetRes->TexFileResourceHandle == oldHandle &&
                          TryResolveUpgradableHolderCount(targetRes, oldHandle, out holders);

            if (!canSwap)
            {
                ReleaseStagedResource(textureMgr, stagedRes, stagedHandle);
                continue;
            }

            var stagedHash = stagedRes->TexPathHash;
            for (var index = 0; index < holders; index++)
            {
                stagedHandle->ResourceHandle.IncRef();
            }

            // 将临时节点标记为单次共享后交由原生 UnloadTexture 摘链释放，仅减掉临时节点自身的 1 次引用。
            ReleaseStagedResource(textureMgr, stagedRes, stagedHandle);

            targetRes->TexPathHash           = stagedHash;
            targetRes->TexFileResourceHandle = stagedHandle;
            targetRes->KernelTextureObject   = stagedHandle->Texture;
            targetRes->Count                 = TEXTURE_STATUS_READY;
            targetRes->Version               = (byte)TEXTURE_SCALE_2X;
            targetRes->ShareCount            = stagedHandle->ResourceHandle.RefCount > (uint)holders
                ? (byte)holders
                : (byte)0;

            for (var index = 0; index < holders; index++)
            {
                oldHandle->ResourceHandle.DecRef();
            }

            hotUpgradedIconCount++;
            upgradedAny = true;
        }

        holderCountsByRes.Clear();
        if (upgradedAny)
        {
            RefreshLoadedHighResIconCount(textureMgr);
        }

        if (completedIDs is not null)
        {
            foreach (var id in completedIDs)
            {
                pendingIconUpgrades.Remove(id);
            }

            if (pendingIconUpgrades.Count == 0)
            {
                // 若仍有下一批待升级图标，立即在下一帧继续推进分批升级。
                nextIconScanUTC = DateTime.UtcNow.AddMilliseconds(100d);
            }
        }
    }

    private void RefreshLoadedHighResIconCount(AtkTextureResourceManager* textureMgr)
    {
        if (textureMgr == null)
        {
            loadedHighResIconCount = 0;
            return;
        }

        var count = 0;
        var scanned = 0;
        for (var node = *(TextureResourceLinkNode**)textureMgr;
             node != null && scanned < MAX_TEXTURE_LIST_SCAN;
             node = node->Next, scanned++)
        {
            var res = node->Resource;
            if (res != null &&
                (int)res->IconId > 0 &&
                res->Version == TEXTURE_SCALE_2X &&
                res->Count != TEXTURE_STATUS_FAILED)
            {
                count++;
            }
        }

        loadedHighResIconCount = count;
    }

    private bool TryResolveUpgradableHolderCount
    (
        AtkTextureResource*    res,
        TextureResourceHandle* handle,
        out int                holders
    )
    {
        holders = 0;
        if (res == null || handle == null)
        {
            return false;
        }

        var uiHolders = holderCountsByRes.GetValueOrDefault((nint)res);
        if (uiHolders > MAX_ICON_HOLDERS)
        {
            return false;
        }

        // ShareCount > 0 时原生 LoadIconTexture/UnloadTexture 精确记录该资源节点的 AtkTexture 持有数，其余引用属于插件或外部句柄。
        if (res->ShareCount > 0)
        {
            holders = res->ShareCount;
            return holders <= MAX_ICON_HOLDERS &&
                   holders >= uiHolders &&
                   handle->ResourceHandle.RefCount >= (uint)holders;
        }

        holders = uiHolders;
        return holders > 0 && handle->ResourceHandle.RefCount == (uint)holders;
    }

    private void CancelPendingIconUpgrades()
    {
        if (pendingIconUpgrades.Count == 0)
        {
            return;
        }

        var textureMgr = GetTextureResourceManager();
        if (textureMgr != null)
        {
            foreach (var (_, pending) in pendingIconUpgrades)
            {
                var stagedRes = (AtkTextureResource*)pending.StagedResourcePtr;
                var stagedHandle = (TextureResourceHandle*)pending.StagedHandlePtr;
                if (IsResourcePresent(textureMgr, stagedRes) && stagedRes->TexFileResourceHandle == stagedHandle)
                {
                    ReleaseStagedResource(textureMgr, stagedRes, stagedHandle);
                }
            }
        }

        pendingIconUpgrades.Clear();
    }

    private static void ReleaseStagedResource
    (
        AtkTextureResourceManager* textureMgr,
        AtkTextureResource*        stagedRes,
        TextureResourceHandle*     stagedHandle
    )
    {
        stagedRes->ShareCount = 1;
        textureMgr->UnloadTexture(stagedHandle);
    }

    private static bool IsResourcePresent(AtkTextureResourceManager* textureMgr, AtkTextureResource* target)
    {
        if (textureMgr == null || target == null)
        {
            return false;
        }

        var scanned = 0;
        for (var node = *(TextureResourceLinkNode**)textureMgr;
             node != null && scanned < MAX_TEXTURE_LIST_SCAN;
             node = node->Next, scanned++)
        {
            if (node->Resource == target)
            {
                return true;
            }
        }

        return false;
    }

    private void BuildLoadedResourceHolderCounts()
    {
        holderCountsByRes.Clear();
        countedAtkTextures.Clear();

        var unitManager = RaptureAtkUnitManager.Instance();
        if (unitManager == null)
        {
            return;
        }

        ClearUldTraversalState();
        try
        {
            foreach (var addonPtr in GetActiveUnitEntries(&unitManager->AllLoadedUnitsList))
            {
                CountAddonTextureHolders(addonPtr.Value);
            }

            CountAddonTextureHolders((AtkUnitBase*)unitManager->AddonCursor);
            CountAddonTextureHolders((AtkUnitBase*)unitManager->AddonOperationGuide);
            CountAddonTextureHolders((AtkUnitBase*)unitManager->AddonFilter);
            CountAddonTextureHolders((AtkUnitBase*)unitManager->AddonFilterSystem);
            CountAddonTextureHolders((AtkUnitBase*)unitManager->AddonDragDrop);
        }
        finally
        {
            countedAtkTextures.Clear();
            ClearUldTraversalState();
        }
    }

    private void CountAddonTextureHolders(AtkUnitBase* addon)
    {
        if (addon != null)
        {
            RunUldGraphPass(&addon->UldManager, UldGraphPassMode.CountTextureHolders);
        }
    }

    private void RecordAtkTextureHolder(AtkTexture* atkTexture)
    {
        if (atkTexture == null ||
            atkTexture->TextureType != TextureType.Resource ||
            atkTexture->Resource == null ||
            !countedAtkTextures.Add((nint)atkTexture))
        {
            return;
        }

        var resKey = (nint)atkTexture->Resource;
        holderCountsByRes[resKey] = holderCountsByRes.TryGetValue(resKey, out var count) ? count + 1 : 1;
    }

    private void TickUIAssetSystemSetting(DateTime nowUTC)
    {
        if (nowUTC < nextUIAssetTickUTC)
        {
            return;
        }

        nextUIAssetTickUTC = nowUTC.AddSeconds(1d);

        var configSystem = AddonHelper.GetByName("ConfigSystem");
        if (configSystem != null && configSystem->IsVisible)
        {
            nextUIAssetTickUTC = nowUTC.AddMilliseconds(250d);
            return;
        }

        if (!TryReadUIAssetType(out var current) || current == VALUE_UI_ASSET_4K)
        {
            return;
        }

        var hadBackup = config.SavedUIAssetType.HasValue;
        if (TryWriteUIAssetType(VALUE_UI_ASSET_4K) && !hadBackup)
        {
            config.SavedUIAssetType = current;
            saveConfig();
        }
    }

    private void RestoreSavedUIAssetType()
    {
        if (!config.SavedUIAssetType.HasValue)
        {
            return;
        }

        var backup = config.SavedUIAssetType.Value;
        if (!TryReadUIAssetType(out var current))
        {
            return;
        }

        if (current == backup || TryWriteUIAssetType(backup))
        {
            config.SavedUIAssetType = null;
            saveConfig();
        }
    }

    private static bool TryReadUIAssetType(out uint value)
    {
        try
        {
            return DalamudServices.GameConfig.System.TryGetUInt(KEY_UI_ASSET_TYPE, out value);
        }
        catch
        {
            value = 0U;
            return false;
        }
    }

    private static bool TryWriteUIAssetType(uint value)
    {
        try
        {
            DalamudServices.GameConfig.System.Set(KEY_UI_ASSET_TYPE, value);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static AtkTextureResourceManager* GetTextureResourceManager()
    {
        var stage = AtkStage.Instance();
        return stage != null ? stage->AtkTextureResourceManager : null;
    }
}
