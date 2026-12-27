using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Models;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class HighResolutionUI
{
    private const int       MAX_TRACKED_TEXT_NODES = 16384;
    private const int       MAX_ULD_RECURSION      = 16;
    private const int       MAX_ULD_OBJECT_NODES   = 4096;
    private const int       MAX_VISITED_ULD_NODES  = 32768;
    private const int       FONT_CACHE_SLOT_STRIDE = 16;
    private const string    NAMEPLATE_ADDON_NAME   = "NamePlate";
    private const ushort    COMPONENT_NODE_MIN     = 1000;

    internal readonly record struct FontCachePoolLayout(int SlotCount, int PoolOffset);

    private readonly record struct UldTraversalWorkItem(nint Pointer, int Depth, bool IsULDManager);

    private static readonly CompSig AtkTextNodeSetTextSignature        = new("E8 ?? ?? ?? ?? 33 F6 0F B7 D6");
    private static readonly CompSig AtkTextNodeSetNumberSignature      = new("E8 ?? ?? ?? ?? 8D 4E 5A");
    private static readonly CompSig AtkTextNodeBuildFontCacheSignature = new("48 85 C9 0F 84 ?? ?? ?? ?? 56 48 83 EC 20 48 89 5C 24 30 48 8B F1 0F B7 89 ?? ?? ?? ??");
    private delegate void AtkTextNodeSetTextDelegate(AtkTextNode* node, byte* text);
    private delegate void AtkTextNodeSetNumberDelegate
    (
        AtkTextNode* node,
        int          num,
        byte         showCommaDelimiters,
        byte         showPlusSign,
        byte         digits,
        byte         addZeroPadding
    );
    private delegate void AtkTextNodeBuildFontCacheDelegate(AtkTextNode* node);
    private Hook<AtkTextNodeSetTextDelegate>?        AtkTextNodeSetTextHook;
    private Hook<AtkTextNodeSetNumberDelegate>?      AtkTextNodeSetNumberHook;
    private Hook<AtkTextNodeBuildFontCacheDelegate>? AtkTextNodeBuildFontCacheHook;

    private readonly HashSet<nint>               modifiedTextNodes  = [];
    private readonly HashSet<nint>               visitedAddons      = [];
    private readonly HashSet<nint>               visitedULDManagers = [];
    private readonly HashSet<nint>               visitedULDNodes    = [];
    private readonly Stack<UldTraversalWorkItem> uldTraversalStack  = [];

    private FontCachePoolLayout? cachedFontCachePoolLayout;
    private bool                 fontCachePoolLayoutChecked;

    private void StartTextHD(bool refreshLoadedNodes = true)
    {
        modifiedTextNodes.Clear();
        EnsureAtkTextNodeHooks();
        if (refreshLoadedNodes)
        {
            RefreshAllLoadedAddonTextNodes(forceRebuildCache: false, sharpenText: true);
        }
    }

    private void StopTextHD(bool restoreNodes, bool keepBuildFontCacheGuard = false)
    {
        if (AtkTextNodeSetTextHook is not null)
        {
            AtkTextNodeSetTextHook.Dispose();
            AtkTextNodeSetTextHook = null;
        }

        if (AtkTextNodeSetNumberHook is not null)
        {
            AtkTextNodeSetNumberHook.Dispose();
            AtkTextNodeSetNumberHook = null;
        }

        if (!keepBuildFontCacheGuard)
        {
            DisposeBuildFontCacheHook();
        }

        if (restoreNodes && modifiedTextNodes.Count > 0)
        {
            RestoreModifiedTextNodes();
        }

        modifiedTextNodes.Clear();
    }

    private void DisposeBuildFontCacheHook()
    {
        if (AtkTextNodeBuildFontCacheHook is not null)
        {
            AtkTextNodeBuildFontCacheHook.Dispose();
            AtkTextNodeBuildFontCacheHook = null;
        }
    }

    private void EnsureAtkTextNodeHooks()
    {
        if (AtkTextNodeSetTextHook is null)
        {
            // 优先使用 FFXIVClientStructs 随 Dalamud 自动更新的地址，仅在缺失时回退至 CompSig。
            var targetAddr = AtkTextNode.Addresses.SetText.Value;
            if (targetAddr == 0)
            {
                targetAddr = AtkTextNodeSetTextSignature.ScanText();
            }

            if (targetAddr != 0)
            {
                var hook = DService.Instance().Hook.HookFromAddress<AtkTextNodeSetTextDelegate>(targetAddr, AtkTextNodeSetTextDetour);
                hook.Enable();
                AtkTextNodeSetTextHook = hook;
            }
        }

        if (AtkTextNodeSetNumberHook is null)
        {
            // 原生 SetNumber 不经由 SetText，需独立挂接以覆盖数值/层数/计时器类文本节点。
            var numberAddr = AtkTextNode.Addresses.SetNumber.Value;
            if (numberAddr == 0)
            {
                numberAddr = AtkTextNodeSetNumberSignature.ScanText();
            }

            if (numberAddr != 0)
            {
                var hook = DService.Instance().Hook.HookFromAddress<AtkTextNodeSetNumberDelegate>(numberAddr, AtkTextNodeSetNumberDetour);
                hook.Enable();
                AtkTextNodeSetNumberHook = hook;
            }
        }

        if (AtkTextNodeBuildFontCacheHook is null)
        {
            var buildCacheAddr = AtkTextNode.Addresses.BuildFontCache.Value;
            if (buildCacheAddr == 0)
            {
                buildCacheAddr = AtkTextNodeBuildFontCacheSignature.ScanText();
            }

            if (buildCacheAddr != 0)
            {
                var hook = DService.Instance().Hook.HookFromAddress<AtkTextNodeBuildFontCacheDelegate>(buildCacheAddr, AtkTextNodeBuildFontCacheDetour);
                hook.Enable();
                AtkTextNodeBuildFontCacheHook = hook;
            }
        }
    }

    private void AtkTextNodeBuildFontCacheDetour(AtkTextNode* node)
    {
        if (node == null)
        {
            return;
        }

        var stage = AtkStage.Instance();
        var fontMgr = stage == null ? null : (byte*)stage->AtkFontManager;
        // 字库异步重载期 FontSet+0x268 就绪位为 0 或字槽未就绪时，原生 0x655A50 提前退出且不清零 CacheBuilder+0x64 旧计数，
        // 会写入全零槽位并在同帧 0x64B560 恢复就绪位后由 NamePlate 烘焙触发 +64FC2E 空指针崩溃。
        if (ShouldSkipFontCacheBuild(
                fontMgr,
                node,
                IsFontReloadPending || postStopRefreshSubscribed,
                FontPackFiles.IsChineseFontArchitecture(),
                fontRendererLayout.StateFlagsOff))
        {
            if (node->FontCacheHandle != 0)
            {
                node->FreeFontCache();
            }

            return;
        }

        AtkTextNodeBuildFontCacheHook!.Original(node);
    }

    internal static bool ShouldSkipFontCacheBuild
    (
        byte*        fontMgr,
        AtkTextNode* node,
        bool         reloadPending,
        bool         isChineseArch,
        int          stateFlagsOffset
    )
    {
        if (reloadPending || node == null || !FontLoaderService.AreNativeFontsReadyCore(fontMgr, isChineseArch))
        {
            return true;
        }

        var fontSetsBase = *(byte**)fontMgr;
        var fontType = (node->AlignmentFontType >> 4) & 0x0F;
        if (fontSetsBase == null || fontType >= FONT_RENDERER_COUNT || !IsPlausibleFontRendererOffset(stateFlagsOffset))
        {
            return true;
        }

        var fontSet = fontSetsBase + fontType * FONT_RENDERER_STRIDE;
        return (*(fontSet + stateFlagsOffset) & FONT_RENDERER_READY_MASK) == 0;
    }

    private void AtkTextNodeSetTextDetour(AtkTextNode* node, byte* text)
    {
        // SetText 内部在排版换行、省略号裁剪与构建 FontCache 时即读取 FixedFontResolution，须在调用原函数前清除。
        TryClearFixedFontResolution(node);
        AtkTextNodeSetTextHook!.Original(node, text);
    }

    private void AtkTextNodeSetNumberDetour
    (
        AtkTextNode* node,
        int          num,
        byte         showCommaDelimiters,
        byte         showPlusSign,
        byte         digits,
        byte         addZeroPadding
    )
    {
        TryClearFixedFontResolution(node);
        AtkTextNodeSetNumberHook!.Original(node, num, showCommaDelimiters, showPlusSign, digits, addZeroPadding);
    }

    private void TryClearFixedFontResolution(AtkTextNode* node)
    {
        if (IsEnabled &&
            node != null &&
            (node->TextFlags & TextFlags.FixedFontResolution) != 0 &&
            ShouldSharpenTextNode(node))
        {
            node->TextFlags &= ~TextFlags.FixedFontResolution;
            TrackModifiedTextNode(node);
        }
    }

    // 保留头顶名牌原有的 FixedFontResolution，使其仅按基线字号经 FontSupersample 升档并烘焙，避免拉远拉近镜头跨字号档位导致粗细跳变。
    private static bool ShouldSharpenTextNode(AtkTextNode* node)
    {
        var namePlate = AddonHelper.GetByName(NAMEPLATE_ADDON_NAME);
        if (namePlate == null)
        {
            return true;
        }

        var unitManager = RaptureAtkUnitManager.Instance();
        return unitManager == null || unitManager->GetAddonByNode((AtkResNode*)node) != namePlate;
    }

    private void TrackModifiedTextNode(AtkTextNode* node)
    {
        if (modifiedTextNodes.Count >= MAX_TRACKED_TEXT_NODES)
        {
            PruneStaleTrackedTextNodes();
            if (modifiedTextNodes.Count >= MAX_TRACKED_TEXT_NODES)
            {
                return;
            }
        }

        modifiedTextNodes.Add((nint)node);
    }

    private void RefreshAllLoadedAddonTextNodes(bool forceRebuildCache, bool sharpenText = true)
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        if (unitManager == null)
        {
            return;
        }

        visitedAddons.Clear();
        try
        {
            ForEachManagedAddon(unitManager, addon =>
            {
                var allowSharpen = sharpenText && !IsNamePlateAddon(addon);
                if (!allowSharpen && !forceRebuildCache)
                {
                    return;
                }

                var mode = allowSharpen
                    ? (forceRebuildCache ? UldGraphPassMode.SharpenAndRebuildText : UldGraphPassMode.SharpenText)
                    : UldGraphPassMode.RebuildFontCacheOnly;
                RunIsolatedAddonPass(addon, mode);
            });
        }
        finally
        {
            visitedAddons.Clear();
        }

        RequestNamePlateRebake();
    }

    private static void RequestNamePlateRebake()
    {
        var namePlate = (AddonNamePlate*)AddonHelper.GetByName(NAMEPLATE_ADDON_NAME);
        if (namePlate == null || !namePlate->AtkUnitBase.IsReady)
        {
            return;
        }

        if (NamePlateNumberArray.Instance() is var numberArray && numberArray != null)
        {
            numberArray->ForceNamePlateRebake = true;
        }

        // 仅置 NeedsToBeBaked 而不清 BakeData.IsBaked，确保原生 AllocateBake 先释放旧图集槽位再重新烘焙。
        if (namePlate->NamePlateObjectArray != null)
        {
            for (var index = 0; index < AddonNamePlate.NumNamePlateObjects; index++)
            {
                ref var obj = ref namePlate->NamePlateObjectArray[index];
                if (obj.NameText != null && obj.BakeData.IsBaked)
                {
                    obj.NeedsToBeBaked = true;
                }
            }
        }

        var namePlateGUI = DService.Instance().NamePlate;
        if (namePlateGUI is not null)
        {
            namePlateGUI.RequestRedraw();
            return;
        }

        var stage = AtkStage.Instance();
        var rawNumberArray = stage == null ? null : stage->GetNumberArrayData(NumberArrayType.NamePlate);
        if (rawNumberArray != null)
        {
            rawNumberArray->UpdateState = 2;
        }
    }

    private void InvalidateAllTextFontCaches()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        if (unitManager != null)
        {
            visitedAddons.Clear();
            try
            {
                ForEachManagedAddon(unitManager, addon => RunIsolatedAddonPass(addon, UldGraphPassMode.FreeFontCache));
            }
            finally
            {
                visitedAddons.Clear();
            }
        }

        NeutralizeRemainingFontCachePoolEntries();
    }

    private enum UldGraphPassMode
    {
        SharpenText,
        SharpenAndRebuildText,
        RebuildFontCacheOnly,
        FreeFontCache,
        RestoreTextFlagsOnly,
        CollectLiveText,
        CountTextureHolders
    }

    private void ProcessAddonTextNodes(AtkUnitBase* addon, bool forceRebuildCache)
    {
        if (addon == null)
        {
            return;
        }

        var allowSharpen = !IsNamePlateAddon(addon);
        if (!allowSharpen && !forceRebuildCache)
        {
            return;
        }

        var mode = allowSharpen
            ? (forceRebuildCache ? UldGraphPassMode.SharpenAndRebuildText : UldGraphPassMode.SharpenText)
            : UldGraphPassMode.RebuildFontCacheOnly;
        RunIsolatedAddonPass(addon, mode);
    }

    private void RestoreModifiedTextNodes()
    {
        if (modifiedTextNodes.Count == 0)
        {
            return;
        }

        var unitManager = RaptureAtkUnitManager.Instance();
        if (unitManager == null)
        {
            return;
        }

        visitedAddons.Clear();
        try
        {
            ForEachManagedAddon(unitManager, addon => RunIsolatedAddonPass(addon, UldGraphPassMode.RestoreTextFlagsOnly));
        }
        finally
        {
            visitedAddons.Clear();
        }
    }

    private void RunIsolatedAddonPass(AtkUnitBase* addon, UldGraphPassMode mode, HashSet<nint>? liveNodes = null)
    {
        if (addon == null)
        {
            return;
        }

        ClearULDTraversalState();
        try
        {
            RunULDGraphPass(&addon->UldManager, mode, liveNodes);
        }
        finally
        {
            ClearULDTraversalState();
        }
    }

    private delegate void AddonVisitor(AtkUnitBase* addon);

    private void ForEachManagedAddon(RaptureAtkUnitManager* unitManager, AddonVisitor visit)
    {
        VisitUnitList(&unitManager->AllLoadedUnitsList, visit);
        VisitUnitList(&unitManager->FocusedUnitsList, visit);
        VisitUnitList(&unitManager->DepthLayerOneList, visit);
        VisitUnitList(&unitManager->DepthLayerTwoList, visit);
        VisitUnitList(&unitManager->DepthLayerThreeList, visit);
        VisitUnitList(&unitManager->DepthLayerFourList, visit);
        VisitUnitList(&unitManager->DepthLayerFiveList, visit);
        VisitUnitList(&unitManager->DepthLayerSixList, visit);
        VisitUnitList(&unitManager->DepthLayerSevenList, visit);
        VisitUnitList(&unitManager->DepthLayerEightList, visit);
        VisitUnitList(&unitManager->DepthLayerNineList, visit);
        VisitUnitList(&unitManager->DepthLayerTenList, visit);
        VisitUnitList(&unitManager->DepthLayerElevenList, visit);
        VisitUnitList(&unitManager->DepthLayerTwelveList, visit);
        VisitUnitList(&unitManager->DepthLayerThirteenList, visit);
        // 仅遍历由 AtkUnitManager 维护销毁摘除的列表；UnitList18 为原生临时工作表（销毁窗口时不摘除），不可解引用。
        VisitAddon(unitManager->FocusedAddon, visit);
        VisitAddon((AtkUnitBase*)unitManager->AddonCursor, visit);
        VisitAddon((AtkUnitBase*)unitManager->AddonOperationGuide, visit);
        VisitAddon((AtkUnitBase*)unitManager->AddonFilter, visit);
        VisitAddon((AtkUnitBase*)unitManager->AddonFilterSystem, visit);
        VisitAddon((AtkUnitBase*)unitManager->AddonDragDrop, visit);
    }

    private static Span<FFXIVClientStructs.Interop.Pointer<AtkUnitBase>> GetActiveUnitEntries(AtkUnitList* list)
    {
        if (list == null)
        {
            return default;
        }

        var entries = list->Entries;
        return entries[..Math.Min(list->Count, entries.Length)];
    }

    private void VisitUnitList(AtkUnitList* list, AddonVisitor visit)
    {
        foreach (var entry in GetActiveUnitEntries(list))
        {
            VisitAddon(entry.Value, visit);
        }
    }

    private void VisitAddon(AtkUnitBase* addon, AddonVisitor visit)
    {
        if (addon != null && visitedAddons.Add((nint)addon))
        {
            visit(addon);
        }
    }

    private void PruneStaleTrackedTextNodes()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        if (unitManager == null)
        {
            modifiedTextNodes.Clear();
            return;
        }

        HashSet<nint> liveTextNodes = [];
        ClearULDTraversalState();
        try
        {
            foreach (var addonPtr in GetActiveUnitEntries(&unitManager->AllLoadedUnitsList))
            {
                var addon = addonPtr.Value;
                if (addon != null)
                {
                    RunULDGraphPass(&addon->UldManager, UldGraphPassMode.CollectLiveText, liveTextNodes);
                }
            }
        }
        finally
        {
            ClearULDTraversalState();
        }

        modifiedTextNodes.IntersectWith(liveTextNodes);
    }

    private void RunULDGraphPass
    (
        AtkUldManager*   rootULD,
        UldGraphPassMode mode,
        HashSet<nint>?   liveNodes = null
    )
    {
        if (rootULD == null)
        {
            return;
        }

        uldTraversalStack.Push(new((nint)rootULD, 0, IsULDManager: true));
        while (uldTraversalStack.TryPop(out var item))
        {
            if (item.IsULDManager)
            {
                if (item.Pointer == 0 ||
                    item.Depth > MAX_ULD_RECURSION ||
                    !visitedULDManagers.Add(item.Pointer))
                {
                    continue;
                }

                var uld = (AtkUldManager*)item.Pointer;
                if (mode == UldGraphPassMode.CountTextureHolders && uld->Assets != null)
                {
                    var assetCount = uld->AssetCount;
                    for (ushort index = 0; index < assetCount; index++)
                    {
                        RecordAtkTextureHolder(&uld->Assets[index].AtkTexture);
                    }
                }

                // 同时遍历 RootNode 树、NodeList 与 Objects->NodeList，覆盖隐藏页签与 DuplicateObjectsList 克隆节点。
                PushNodeIfUnvisited(uld->RootNode, item.Depth);

                if (uld->NodeList != null)
                {
                    var nodeCount = uld->NodeListCount;
                    for (ushort index = 0; index < nodeCount; index++)
                    {
                        PushNodeIfUnvisited(uld->NodeList[index], item.Depth);
                    }
                }

                if (uld->ObjectCount > 0 &&
                    uld->Objects != null &&
                    uld->Objects->NodeList != null &&
                    uld->Objects->NodeCount is > 0 and <= MAX_ULD_OBJECT_NODES)
                {
                    var objectNodeCount = uld->Objects->NodeCount;
                    for (var index = 0; index < objectNodeCount; index++)
                    {
                        PushNodeIfUnvisited(uld->Objects->NodeList[index], item.Depth);
                    }
                }

                continue;
            }

            var node = (AtkResNode*)item.Pointer;
            PushNodeIfUnvisited(node->ChildNode, item.Depth);
            PushNodeIfUnvisited(node->NextSiblingNode, item.Depth);
            PushNodeIfUnvisited(node->PrevSiblingNode, item.Depth);

            var rawType = (ushort)node->Type;
            switch (mode)
            {
                case UldGraphPassMode.SharpenText:
                case UldGraphPassMode.SharpenAndRebuildText:
                    if (rawType == (ushort)NodeType.Text)
                    {
                        var textNode = (AtkTextNode*)node;
                        var clearedFlag = false;
                        if ((textNode->TextFlags & TextFlags.FixedFontResolution) != 0)
                        {
                            textNode->TextFlags &= ~TextFlags.FixedFontResolution;
                            TrackModifiedTextNode(textNode);
                            clearedFlag = true;
                        }

                        if (clearedFlag || mode == UldGraphPassMode.SharpenAndRebuildText)
                        {
                            RefreshTextNodeCacheAndSize(textNode);
                        }
                    }

                    break;

                case UldGraphPassMode.RebuildFontCacheOnly:
                    if (rawType == (ushort)NodeType.Text)
                    {
                        RefreshTextNodeCacheAndSize((AtkTextNode*)node);
                    }

                    break;

                case UldGraphPassMode.FreeFontCache:
                    if (rawType == (ushort)NodeType.Text)
                    {
                        var textNode = (AtkTextNode*)node;
                        if (textNode->FontCacheHandle != 0)
                        {
                            textNode->FreeFontCache();
                        }
                    }

                    break;

                case UldGraphPassMode.RestoreTextFlagsOnly:
                    if (rawType == (ushort)NodeType.Text && modifiedTextNodes.Remove((nint)node))
                    {
                        var textNode = (AtkTextNode*)node;
                        textNode->TextFlags |= TextFlags.FixedFontResolution;
                    }

                    break;

                case UldGraphPassMode.CollectLiveText:
                    if (rawType == (ushort)NodeType.Text)
                    {
                        liveNodes?.Add((nint)node);
                    }

                    break;

                case UldGraphPassMode.CountTextureHolders:
                    if (rawType == (ushort)NodeType.Image)
                    {
                        var partsList = ((AtkImageNode*)node)->PartsList;
                        if (partsList != null && partsList->Parts != null)
                        {
                            var partCount = partsList->PartCount;
                            for (uint partIndex = 0; partIndex < partCount; partIndex++)
                            {
                                var uldAsset = partsList->Parts[partIndex].UldAsset;
                                if (uldAsset != null)
                                {
                                    RecordAtkTextureHolder(&uldAsset->AtkTexture);
                                }
                            }
                        }
                    }

                    break;
            }

            if (rawType >= COMPONENT_NODE_MIN && item.Depth < MAX_ULD_RECURSION)
            {
                var component = ((AtkComponentNode*)node)->Component;
                if (component != null)
                {
                    uldTraversalStack.Push(new((nint)(&component->UldManager), item.Depth + 1, IsULDManager: true));
                }
            }
        }
    }

    private void PushNodeIfUnvisited(AtkResNode* node, int depth)
    {
        if (node != null &&
            visitedULDNodes.Count < MAX_VISITED_ULD_NODES &&
            visitedULDNodes.Add((nint)node))
        {
            uldTraversalStack.Push(new((nint)node, depth, IsULDManager: false));
        }
    }

    private void ClearULDTraversalState()
    {
        uldTraversalStack.Clear();
        visitedULDManagers.Clear();
        visitedULDNodes.Clear();
    }

    private void NeutralizeRemainingFontCachePoolEntries()
    {
        if (!TryGetFontCachePoolLayout(out var layout))
        {
            return;
        }

        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkFontManager == null)
        {
            return;
        }

        var pool = *(byte**)((byte*)stage->AtkFontManager + layout.PoolOffset);
        var poolAddress = (ulong)pool;
        if (poolAddress < 0x10000UL || poolAddress > 0x7FFFFFFFFFFFUL)
        {
            return;
        }

        // AtkFontManager::UnloadFonts 会释放全部 .fdt 缓冲区但保留全局 FontCache 槽位；
        // 对未挂接在 RaptureAtkUnitManager 下的零星残留槽位仅清零 GlyphCount (+0x02)，
        // 避免渲染期解引用悬空 FdtGlyphEntry*，同时保留 SlotId (+0x00) 与数组指针 (+0x08) 供原生 FreeFontCache 正常回收。
        for (var slotIndex = 1; slotIndex < layout.SlotCount; slotIndex++)
        {
            var slot = pool + slotIndex * FONT_CACHE_SLOT_STRIDE;
            if (*(ushort*)(slot + 2) != 0 && *(nint*)(slot + 8) != 0)
            {
                *(ushort*)(slot + 2) = 0;
            }
        }
    }

    private bool TryGetFontCachePoolLayout(out FontCachePoolLayout layout)
    {
        if (!fontCachePoolLayoutChecked)
        {
            fontCachePoolLayoutChecked = true;
            var freeFnAddr = AtkTextNode.Addresses.FreeFontCache.Value;
            if (freeFnAddr != 0 && TryExtractFontCachePoolLayout((byte*)freeFnAddr, 0x80, out var resolved))
            {
                cachedFontCachePoolLayout = resolved;
            }
        }

        if (cachedFontCachePoolLayout.HasValue)
        {
            layout = cachedFontCachePoolLayout.Value;
            return true;
        }

        layout = default;
        return false;
    }

    internal static bool TryExtractFontCachePoolLayout(byte* fnCode, int maxBytes, out FontCachePoolLayout layout)
    {
        layout = default;
        if (fnCode == null || maxBytes < 0x50)
        {
            return false;
        }

        var slotCount = 0;
        var poolOffset = 0;

        for (var i = 0x18; i <= maxBytes - 8; i++)
        {
            // 匹配 mov eax, <slotCount:4>; cmp cx, ax（B8 ?? ?? ?? ?? 66 3B C8）
            if (slotCount == 0 &&
                fnCode[i] == 0xB8 &&
                fnCode[i + 5] == 0x66 && fnCode[i + 6] == 0x3B && fnCode[i + 7] == 0xC8)
            {
                var candidate = *(int*)(fnCode + i + 1);
                if (candidate is >= 16 and <= 4096)
                {
                    slotCount = candidate;
                }
            }

            // 匹配 shl rbx, 4; add rbx, [r8 + disp32]（48 C1 E3 04 49 03 98 <disp32>）
            if (poolOffset == 0 && i <= maxBytes - 11 &&
                fnCode[i] == 0x48 && fnCode[i + 1] == 0xC1 && fnCode[i + 2] == 0xE3 && fnCode[i + 3] == 0x04 &&
                fnCode[i + 4] == 0x49 && fnCode[i + 5] == 0x03)
            {
                var candidate = fnCode[i + 6] switch
                {
                    0x98 => *(int*)(fnCode + i + 7),
                    0x58 => (sbyte)fnCode[i + 7],
                    _ => 0
                };
                if (candidate is >= 0x40 and <= 0x200)
                {
                    poolOffset = candidate;
                }
            }
        }

        if (slotCount == 0 || poolOffset == 0)
        {
            return false;
        }

        layout = new(slotCount, poolOffset);
        return true;
    }

    private static void RefreshTextNodeCacheAndSize(AtkTextNode* textNode)
    {
        // 仅操作归属节点自身的 NodeText，不读取可能指向已失效调用栈缓冲区的 OriginalTextPointer。
        if ((textNode->TextFlags & TextFlags.AutoAdjustNodeSize) != 0)
        {
            textNode->ResizeNodeForCurrentText();
        }

        if ((textNode->TextFlags & TextFlags.FontCache) != 0 || textNode->FontCacheHandle != 0)
        {
            if (IsFontManagerReady())
            {
                textNode->BuildFontCache();
            }
            else if (textNode->FontCacheHandle != 0)
            {
                textNode->FreeFontCache();
            }
        }
    }

    private static bool IsNamePlateAddon(AtkUnitBase* addon) =>
        addon != null && addon->NameString == NAMEPLATE_ADDON_NAME;
}
