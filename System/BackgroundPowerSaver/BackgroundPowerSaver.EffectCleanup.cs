using System.Runtime.InteropServices;
using System.Threading;
using OmenTools.Interop.Game.Models;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class BackgroundPowerSaver
{
    // 国服 ffxiv_dx11.exe 验证唯一命中：
    // ApricotStopInstance（RVA 0x379A90，内部 +0x15 调用 GetApricotCore RVA 0x3B4C90）、
    // ApricotCleanupDead（RVA 0x3B4DD0）、TargetLineManager 引用（RVA 0x3932C9）与目标连线清理函数（RVA 0x7B43E0 / 0x7B4450）。
    private static readonly CompSig ApricotStopInstanceSig = new(
        "48 89 5C 24 18 48 89 4C 24 08 56 48 83 EC 20 0F B6 F2 48 8B D9 E8 ?? ?? ?? ?? 8B 4C 24 34 81 F9 00 08 00 00");
    private delegate nint ApricotStopInstanceDelegate(ulong handle, byte clearOwner);
    private delegate nint GetApricotCoreDelegate();

    private static readonly CompSig ApricotCleanupDeadSig = new(
        "40 53 55 56 57 48 83 EC 38 4C 8B 81 ?? ?? ?? ?? 33 FF 48 8B F1 0F B7 DF 66 41 3B B8 ?? ?? ?? ??");
    private delegate void ApricotCleanupDeadDelegate(nint apricotCore);

    private static readonly CompSig TargetLineManagerRefSig = new(
        "48 8B 1D ?? ?? ?? ?? 48 8B CB E8 ?? ?? ?? ?? 48 8B CB 48 8B 5C 24 20");
    private static readonly CompSig TargetLineClearPrimarySig = new(
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48 8B F1 48 8D 99 ?? ?? ?? ?? BF 30 00 00 00 33 ED 48 39 2B 74 ?? FF 8E ?? ?? ?? ?? 48 8B 0B 48 85 C9 74 ?? BA 70 01 00 00");
    private static readonly CompSig TargetLineClearSecondarySig = new(
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48 8B F1 48 8D 99 ?? ?? ?? ?? BF 30 00 00 00 33 ED 48 39 2B 74 ?? FF 8E ?? ?? ?? ?? 48 8B 0B 48 85 C9 74 ?? BA 60 00 00 00");
    private delegate void TargetLineClearDelegate(nint targetLineManager);

    private static readonly Lock          EffectCleanupInitLock = new();
    private static          bool          effectCleanupResolved;
    private static          bool          apricotCleanupAvailable;
    private static          bool          targetLineCleanupAvailable;
    private static          GetApricotCoreDelegate?      getApricotCore;
    private static          ApricotStopInstanceDelegate? apricotStopInstance;
    private static          ApricotCleanupDeadDelegate?  apricotCleanupDead;
    private static          nint                         targetLineManagerSlot;
    private static          TargetLineClearDelegate?     targetLineClearPrimary;
    private static          TargetLineClearDelegate?     targetLineClearSecondary;

    private long? suppressed3DStartTick;
    private bool  pendingResumeEffectCleanup;
    private float pendingResumeSuppressedSeconds;

    private void ResetResumeEffectCleanupState()
    {
        suppressed3DStartTick          = null;
        pendingResumeEffectCleanup     = false;
        pendingResumeSuppressedSeconds = 0f;
    }

    private float ConsumeSuppressedDurationSeconds()
    {
        if (!suppressed3DStartTick.HasValue)
        {
            return 0f;
        }

        var elapsedMs = Math.Max(0L, Environment.TickCount64 - suppressed3DStartTick.Value);
        suppressed3DStartTick = null;
        return elapsedMs / 1000f;
    }

    private static void EnsureEffectCleanupResolved()
    {
        if (Volatile.Read(ref effectCleanupResolved))
        {
            return;
        }

        lock (EffectCleanupInitLock)
        {
            if (effectCleanupResolved)
            {
                return;
            }

            try
            {
                var stopAddr = ApricotStopInstanceSig.ScanText();
                var cleanupAddr = ApricotCleanupDeadSig.ScanText();
                if (IsValidNativePointer(stopAddr) &&
                    IsValidNativePointer(cleanupAddr) &&
                    *(byte*)(stopAddr + APRICOT_STOP_CALL_OPCODE_OFFSET) == X64_CALL_REL32_OPCODE &&
                    *(uint*)(cleanupAddr + APRICOT_CLEANUP_POOL_DISP_OFFSET) == APRICOT_CORE_POOL_OFFSET &&
                    *(uint*)(cleanupAddr + APRICOT_CLEANUP_ACTIVE_DISP_OFFSET) == APRICOT_POOL_ACTIVE_COUNT_OFFSET)
                {
                    var rel32 = *(int*)(stopAddr + APRICOT_STOP_CALL_OPCODE_OFFSET + 1);
                    var getCoreAddr = stopAddr + APRICOT_STOP_CALL_OPCODE_OFFSET + 5 + rel32;
                    if (IsValidNativePointer(getCoreAddr))
                    {
                        getApricotCore          = Marshal.GetDelegateForFunctionPointer<GetApricotCoreDelegate>(getCoreAddr);
                        apricotStopInstance     = Marshal.GetDelegateForFunctionPointer<ApricotStopInstanceDelegate>(stopAddr);
                        apricotCleanupDead      = Marshal.GetDelegateForFunctionPointer<ApricotCleanupDeadDelegate>(cleanupAddr);
                        apricotCleanupAvailable = true;
                    }
                }
            }
            catch (Exception ex)
            {
                DalamudServices.PluginLog.Warning(ex, "[BackgroundPowerSaver] Apricot effect cleanup resolver unavailable.");
            }

            try
            {
                var mgrRefAddr = TargetLineManagerRefSig.ScanText();
                var clearPrimaryAddr = TargetLineClearPrimarySig.ScanText();
                var clearSecondaryAddr = TargetLineClearSecondarySig.ScanText();
                if (IsValidNativePointer(mgrRefAddr) &&
                    IsValidNativePointer(clearPrimaryAddr) &&
                    IsValidNativePointer(clearSecondaryAddr) &&
                    *(byte*)mgrRefAddr == 0x48 &&
                    *(byte*)(mgrRefAddr + 1) == 0x8B &&
                    *(byte*)(mgrRefAddr + 2) == 0x1D)
                {
                    var rel32 = *(int*)(mgrRefAddr + 3);
                    var slotAddr = mgrRefAddr + 7 + rel32;
                    if (IsValidNativePointer(slotAddr))
                    {
                        targetLineManagerSlot      = slotAddr;
                        targetLineClearPrimary     = Marshal.GetDelegateForFunctionPointer<TargetLineClearDelegate>(clearPrimaryAddr);
                        targetLineClearSecondary   = Marshal.GetDelegateForFunctionPointer<TargetLineClearDelegate>(clearSecondaryAddr);
                        targetLineCleanupAvailable = true;
                    }
                }
            }
            catch (Exception ex)
            {
                DalamudServices.PluginLog.Warning(ex, "[BackgroundPowerSaver] TargetLine cleanup resolver unavailable.");
            }

            Volatile.Write(ref effectCleanupResolved, true);
        }
    }

    private static void ClearExpiredEffectsAfterResume(float suppressedSeconds)
    {
        if (!ShouldRunResumeEffectCleanup(suppressedSeconds))
        {
            return;
        }

        EnsureEffectCleanupResolved();

        var suppressedFrames = suppressedSeconds * APRICOT_FRAMES_PER_SECOND;
        if (apricotCleanupAvailable)
        {
            ClearExpiredApricotInstances(suppressedFrames);
        }

        if (targetLineCleanupAvailable && suppressedSeconds >= TARGET_LINE_LIFETIME_SECONDS)
        {
            ClearAccumulatedTargetLines();
        }
    }

    private static void ClearAccumulatedTargetLines()
    {
        if (!IsValidNativePointer(targetLineManagerSlot))
        {
            return;
        }

        var manager = *(nint*)targetLineManagerSlot;
        if (!IsValidNativePointer(manager))
        {
            return;
        }

        targetLineClearPrimary?.Invoke(manager);
        targetLineClearSecondary?.Invoke(manager);
    }

    private static void ClearExpiredApricotInstances(float suppressedFrames)
    {
        var getCore = getApricotCore;
        var stopInstance = apricotStopInstance;
        var cleanupDead = apricotCleanupDead;
        if (getCore is null || stopInstance is null || cleanupDead is null)
        {
            return;
        }

        var core = getCore();
        if (!IsValidNativePointer(core))
        {
            return;
        }

        var pool = *(nint*)(core + APRICOT_CORE_POOL_OFFSET);
        if (!IsValidNativePointer(pool))
        {
            return;
        }

        var activeCount = Math.Min((int)*(ushort*)(pool + APRICOT_POOL_ACTIVE_COUNT_OFFSET), APRICOT_MAX_SLOTS);
        if (activeCount <= 0)
        {
            return;
        }

        var activeIndices = (ushort*)(pool + APRICOT_POOL_ACTIVE_LIST_OFFSET);
        Span<ulong> handlesToStop = stackalloc ulong[activeCount];
        var stopCount = 0;

        for (var i = 0; i < activeCount; i++)
        {
            var slotIndex = activeIndices[i];
            if (slotIndex >= APRICOT_MAX_SLOTS)
            {
                continue;
            }

            var slot = pool + APRICOT_POOL_SLOTS_OFFSET + (nint)slotIndex * APRICOT_SLOT_STRIDE;
            var state = *(ushort*)(slot + APRICOT_SLOT_STATE_OFFSET);
            if (state != APRICOT_SLOT_STATE_PENDING && state != APRICOT_SLOT_STATE_ACTIVE)
            {
                continue;
            }

            var genID = *(uint*)(slot + APRICOT_SLOT_GEN_ID_OFFSET);
            var root = *(nint*)(slot + APRICOT_SLOT_INSTANCE_OFFSET);
            if (genID == 0U || !IsValidNativePointer(root))
            {
                continue;
            }

            if ((*(ushort*)(root + APRICOT_INSTANCE_FLAGS_OFFSET) & APRICOT_INSTANCE_FLAG_PAUSED) != 0)
            {
                continue;
            }

            if (EvaluateAndTrimApricotInstance(root, suppressedFrames))
            {
                handlesToStop[stopCount++] = ((ulong)slotIndex << 32) | genID;
            }
        }

        if (stopCount == 0)
        {
            return;
        }

        for (var i = 0; i < stopCount; i++)
        {
            stopInstance(handlesToStop[i], 0);
        }

        // Phase 2/3 遍历活跃表时仅跳过 state == 4 而不判 state == 3；在首帧渲染前立刻回收已停槽位，避免残留节点在同帧触发。
        cleanupDead(core);
    }

    private static bool EvaluateAndTrimApricotInstance
    (
        nint  root,
        float suppressedFrames
    )
    {
        var rootFlags = *(uint*)(root + APRICOT_NODE_FLAGS_OFFSET);
        var rootFadeDuration = *(float*)(root + APRICOT_NODE_FADE_DURATION_OFFSET);
        var rootFadeElapsed = *(float*)(root + APRICOT_NODE_FADE_ELAPSED_OFFSET);
        if (IsFadeOutCompleted(rootFlags, rootFadeDuration, rootFadeElapsed, suppressedFrames))
        {
            return true;
        }

        var firstChild = *(nint*)(root + APRICOT_NODE_FIRST_CHILD_OFFSET);
        if (firstChild == nint.Zero)
        {
            return (rootFlags & APRICOT_NODE_FLAG_DEAD) != 0;
        }

        var avfx = *(nint*)(root + APRICOT_NODE_AVFX_OFFSET);
        if (!IsValidNativePointer(avfx))
        {
            return false;
        }

        var allTimelinesFinished = true;
        var current = firstChild;
        var visited = 0;

        while (IsValidNativePointer(current) && visited < MAX_SIBLING_WALK)
        {
            visited++;
            var next = *(nint*)(current + APRICOT_NODE_NEXT_SIBLING_OFFSET);

            if (HasExpiredInstanceEndClipInChildren(current, 0))
            {
                return true;
            }

            if (GetApricotNodeType(current) == APRICOT_NODE_TYPE_TIMELINE)
            {
                if (!EvaluateAndTrimTimeline(current, avfx, suppressedFrames))
                {
                    allTimelinesFinished = false;
                }
            }
            else if (!IsNodeSubtreeExpired(current, avfx, suppressedFrames, 0))
            {
                allTimelinesFinished = false;
            }

            current = next;
        }

        return allTimelinesFinished;
    }

    private static bool EvaluateAndTrimTimeline
    (
        nint  timeline,
        nint  avfx,
        float suppressedFrames
    )
    {
        var flags = *(uint*)(timeline + APRICOT_NODE_FLAGS_OFFSET);
        var fadeDuration = *(float*)(timeline + APRICOT_NODE_FADE_DURATION_OFFSET);
        var fadeElapsed = *(float*)(timeline + APRICOT_NODE_FADE_ELAPSED_OFFSET);
        if (IsFadeOutCompleted(flags, fadeDuration, fadeElapsed, suppressedFrames))
        {
            return true;
        }

        var currentTime = *(float*)(timeline + APRICOT_NODE_CURRENT_TIME_OFFSET);
        var lifetime = *(float*)(timeline + APRICOT_NODE_LIFETIME_OFFSET);
        if (!float.IsFinite(currentTime) || !float.IsFinite(lifetime))
        {
            return false;
        }

        var timelineDef = *(nint*)(timeline + APRICOT_TIMELINE_DEF_OFFSET);
        var allUnfiredItemsExpired = true;

        if (IsValidNativePointer(timelineDef))
        {
            var entries = *(nint*)(timelineDef + TIMELINE_DEF_ENTRIES_OFFSET);
            var rawCount = *(sbyte*)(timelineDef + TIMELINE_DEF_COUNT_OFFSET);
            var itemCount = Math.Clamp((int)rawCount, 0, MAX_MASK_ITEMS);
            var firedMask = *(uint*)(timeline + APRICOT_TIMELINE_FIRED_MASK_OFFSET);
            var itemDefs = *(nint*)(avfx + AVFX_TIMELINE_ITEM_DEFS_OFFSET);

            if (itemCount > 0 && IsValidNativePointer(entries) && IsValidNativePointer(itemDefs))
            {
                for (var i = 0; i < itemCount; i++)
                {
                    var bit = 1U << i;
                    if ((firedMask & bit) != 0)
                    {
                        continue;
                    }

                    var entry = entries + i * TIMELINE_ENTRY_STRIDE;
                    var raw0 = *(short*)entry;
                    if ((raw0 & 3) == 0)
                    {
                        continue;
                    }

                    var itemStart = (float)(raw0 >> 2);
                    var itemIndex = *(short*)(entry + 2);
                    if (itemIndex < 0)
                    {
                        allUnfiredItemsExpired = false;
                        continue;
                    }

                    var itemDef = itemDefs + (nint)itemIndex * TIMELINE_ITEM_DEF_STRIDE;
                    if (!TryComputeTimelineItemFiniteEnd(avfx, itemDef, out var localEndFrames, out var hasControlFlowClip))
                    {
                        allUnfiredItemsExpired = false;
                        continue;
                    }

                    if (currentTime > itemStart + localEndFrames)
                    {
                        if (!hasControlFlowClip)
                        {
                            var flags2 = *(uint*)(timeline + APRICOT_NODE_FLAGS2_OFFSET);
                            var (newMask, newFlags, newFlags2) = ComputeTimelineMaskUpdate(firedMask, flags, flags2, i);
                            firedMask = newMask;
                            flags     = newFlags;
                            *(uint*)(timeline + APRICOT_TIMELINE_FIRED_MASK_OFFSET) = newMask;
                            *(uint*)(timeline + APRICOT_NODE_FLAGS_OFFSET)          = newFlags;
                            *(uint*)(timeline + APRICOT_NODE_FLAGS2_OFFSET)         = newFlags2;
                        }
                    }
                    else
                    {
                        allUnfiredItemsExpired = false;
                    }
                }
            }
        }

        var allChildrenExpired = AreChildrenExpiredAndTrimmed(timeline, avfx, suppressedFrames, 0);
        if (!allUnfiredItemsExpired || !allChildrenExpired)
        {
            return false;
        }

        // lifetime < 0 表示该时间轴存在外部触发槽（如常驻状态或等待 SoftReset 淡出），保留实例自身仅跳过已过期条目。
        return lifetime >= 0f && IsFiniteNodeExpired(currentTime, lifetime, flags);
    }

    private static bool AreChildrenExpiredAndTrimmed
    (
        nint  parent,
        nint  avfx,
        float suppressedFrames,
        int   depth
    )
    {
        if (depth >= MAX_TREE_DEPTH)
        {
            return false;
        }

        var allExpired = true;
        var child = *(nint*)(parent + APRICOT_NODE_FIRST_CHILD_OFFSET);
        var visited = 0;

        while (IsValidNativePointer(child) && visited < MAX_SIBLING_WALK)
        {
            visited++;
            var next = *(nint*)(child + APRICOT_NODE_NEXT_SIBLING_OFFSET);
            if (!IsNodeSubtreeExpired(child, avfx, suppressedFrames, depth + 1))
            {
                allExpired = false;
            }

            child = next;
        }

        return allExpired;
    }

    private static bool IsNodeSubtreeExpired
    (
        nint  node,
        nint  avfx,
        float suppressedFrames,
        int   depth
    )
    {
        if (depth >= MAX_TREE_DEPTH)
        {
            return false;
        }

        var flags = *(uint*)(node + APRICOT_NODE_FLAGS_OFFSET);
        var fadeDuration = *(float*)(node + APRICOT_NODE_FADE_DURATION_OFFSET);
        var fadeElapsed = *(float*)(node + APRICOT_NODE_FADE_ELAPSED_OFFSET);
        if (IsFadeOutCompleted(flags, fadeDuration, fadeElapsed, suppressedFrames))
        {
            return true;
        }

        var currentTime = *(float*)(node + APRICOT_NODE_CURRENT_TIME_OFFSET);
        var lifetime = *(float*)(node + APRICOT_NODE_LIFETIME_OFFSET);
        if (!float.IsFinite(currentTime) || !float.IsFinite(lifetime))
        {
            return false;
        }

        var nodeType = GetApricotNodeType(node);
        var allUnfiredSubItemsExpired = true;

        if (nodeType == APRICOT_NODE_TYPE_TIMELINE_ITEM)
        {
            allUnfiredSubItemsExpired = EvaluateAndTrimTimelineItemSubItems(node, avfx, currentTime);
        }

        var allChildrenExpired = AreChildrenExpiredAndTrimmed(node, avfx, suppressedFrames, depth);
        if (!allUnfiredSubItemsExpired || !allChildrenExpired)
        {
            return false;
        }

        if ((flags & APRICOT_NODE_FLAG_DEAD) != 0)
        {
            return true;
        }

        if ((flags & APRICOT_NODE_FLAG_LOOPING) != 0)
        {
            return false;
        }

        if (lifetime < 0f)
        {
            var firstChild = *(nint*)(node + APRICOT_NODE_FIRST_CHILD_OFFSET);
            return nodeType != APRICOT_NODE_TYPE_TIMELINE &&
                   firstChild == nint.Zero &&
                   (flags & APRICOT_NODE_UNTRIGGERED_MASK) == 0U;
        }

        return currentTime > lifetime;
    }

    private static bool EvaluateAndTrimTimelineItemSubItems
    (
        nint  item,
        nint  avfx,
        float currentTime
    )
    {
        var itemDef = *(nint*)(item + APRICOT_TIMELINE_ITEM_DEF_OFFSET);
        if (!IsValidNativePointer(itemDef))
        {
            return false;
        }

        var header = *(ulong*)itemDef;
        var subCount = Math.Min((int)(header & 0xFFUL), MAX_MASK_ITEMS);
        if (subCount <= 0)
        {
            return true;
        }

        var subItems = *(nint*)(itemDef + TIMELINE_ITEM_DEF_SUBITEMS_OFFSET);
        if (!IsValidNativePointer(subItems))
        {
            return false;
        }

        var firedMask = *(uint*)(item + APRICOT_TIMELINE_ITEM_FIRED_MASK_OFFSET);
        var allExpired = true;

        for (var i = 0; i < subCount; i++)
        {
            var bit = 1U << i;
            if ((firedMask & bit) != 0)
            {
                continue;
            }

            var sub = subItems + i * SUBITEM_STRIDE;
            var subFlags = *(byte*)sub;
            if ((subFlags & SUBITEM_FLAG_ENABLED) == 0)
            {
                continue;
            }

            if ((subFlags & SUBITEM_FLAG_INFINITE) != 0)
            {
                allExpired = false;
                continue;
            }

            var emitterIndex = *(sbyte*)(sub + SUBITEM_EMITTER_INDEX_OFFSET);
            var effectorIndex = *(sbyte*)(sub + SUBITEM_EFFECTOR_INDEX_OFFSET);
            var isClip = effectorIndex < 0 && emitterIndex < 0;
            if (!TryComputeSubItemFiniteEnd(avfx, itemDef, sub, out var subEndFrames, out var hasControlFlowClip))
            {
                allExpired = false;
                continue;
            }

            if (currentTime > subEndFrames)
            {
                if (!isClip && !hasControlFlowClip)
                {
                    firedMask |= bit;
                    *(uint*)(item + APRICOT_TIMELINE_ITEM_FIRED_MASK_OFFSET) = firedMask;
                    if (firedMask == uint.MaxValue)
                    {
                        *(uint*)(item + APRICOT_NODE_FLAGS_OFFSET)  &= ~APRICOT_NODE_UNTRIGGERED_MASK;
                        *(uint*)(item + APRICOT_NODE_FLAGS2_OFFSET) |= 1U;
                    }
                }
            }
            else
            {
                allExpired = false;
            }
        }

        return allExpired;
    }

    private static bool HasExpiredInstanceEndClipInChildren
    (
        nint parent,
        int  depth
    )
    {
        if (depth >= MAX_END_CLIP_SEARCH_DEPTH)
        {
            return false;
        }

        var child = *(nint*)(parent + APRICOT_NODE_FIRST_CHILD_OFFSET);
        var visited = 0;
        while (IsValidNativePointer(child) && visited < MAX_SIBLING_WALK)
        {
            visited++;
            var nodeType = GetApricotNodeType(child);
            if (nodeType == APRICOT_NODE_TYPE_TIMELINE_ITEM && HasExpiredInstanceEndClip(child))
            {
                return true;
            }

            if (nodeType == APRICOT_NODE_TYPE_BINDER && HasExpiredInstanceEndClipInChildren(child, depth + 1))
            {
                return true;
            }

            child = *(nint*)(child + APRICOT_NODE_NEXT_SIBLING_OFFSET);
        }

        return false;
    }

    private static bool HasExpiredInstanceEndClip(nint timelineItem)
    {
        var currentTime = *(float*)(timelineItem + APRICOT_NODE_CURRENT_TIME_OFFSET);
        if (!float.IsFinite(currentTime))
        {
            return false;
        }

        var itemDef = *(nint*)(timelineItem + APRICOT_TIMELINE_ITEM_DEF_OFFSET);
        if (!IsValidNativePointer(itemDef))
        {
            return false;
        }

        var header = *(ulong*)itemDef;
        var subCount = Math.Min((int)(header & 0xFFUL), MAX_MASK_ITEMS);
        var subItems = *(nint*)(itemDef + TIMELINE_ITEM_DEF_SUBITEMS_OFFSET);
        var clips = *(nint*)(itemDef + TIMELINE_ITEM_DEF_CLIPS_OFFSET);
        if (subCount <= 0 || !IsValidNativePointer(subItems) || !IsValidNativePointer(clips))
        {
            return false;
        }

        var firedMask = *(uint*)(timelineItem + APRICOT_TIMELINE_ITEM_FIRED_MASK_OFFSET);
        for (var i = 0; i < subCount; i++)
        {
            if ((firedMask & (1U << i)) != 0)
            {
                continue;
            }

            var sub = subItems + i * SUBITEM_STRIDE;
            var subFlags = *(byte*)sub;
            if ((subFlags & SUBITEM_FLAG_ENABLED) == 0)
            {
                continue;
            }

            var emitterIndex = *(sbyte*)(sub + SUBITEM_EMITTER_INDEX_OFFSET);
            var effectorIndex = *(sbyte*)(sub + SUBITEM_EFFECTOR_INDEX_OFFSET);
            if (effectorIndex >= 0 || emitterIndex >= 0)
            {
                continue;
            }

            var clipIndex = *(sbyte*)(sub + SUBITEM_CLIP_INDEX_OFFSET);
            if (clipIndex < 0)
            {
                continue;
            }

            var clip = clips + (nint)clipIndex * CLIP_DEF_STRIDE;
            var fourCC = *(uint*)clip;
            var subStart = (float)*(short*)(sub + SUBITEM_START_TIME_OFFSET);
            var subEnd = (float)*(short*)(sub + SUBITEM_END_TIME_OFFSET);

            if (fourCC == CLIP_FOURCC_END && currentTime >= MathF.Max(subStart, subEnd))
            {
                return true;
            }

            if (fourCC == CLIP_FOURCC_KILL && *(float*)(clip + CLIP_DEF_KILL_ALL_MARKER_OFFSET) < 0f)
            {
                var fadeFrames = Math.Clamp(*(int*)(clip + CLIP_DEF_FADE_FRAMES_OFFSET), 0, MAX_CLIP_FADE_FRAMES);
                if (currentTime >= MathF.Max(subEnd, subStart + fadeFrames))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryComputeTimelineItemFiniteEnd
    (
        nint      avfx,
        nint      itemDef,
        out float maxEndFrames,
        out bool  hasControlFlowClip
    )
    {
        maxEndFrames       = 0f;
        hasControlFlowClip = false;

        var header = *(ulong*)itemDef;
        var loopEnd = (uint)(header >> 40);
        if (loopEnd > 0U)
        {
            return false;
        }

        var subCount = Math.Min((int)(header & 0xFFUL), MAX_MASK_ITEMS);
        if (subCount <= 0)
        {
            maxEndFrames = 1f;
            return true;
        }

        var subItems = *(nint*)(itemDef + TIMELINE_ITEM_DEF_SUBITEMS_OFFSET);
        if (!IsValidNativePointer(subItems))
        {
            return false;
        }

        var endFrames = 1f;
        for (var i = 0; i < subCount; i++)
        {
            var sub = subItems + i * SUBITEM_STRIDE;
            var subFlags = *(byte*)sub;
            if ((subFlags & SUBITEM_FLAG_ENABLED) == 0)
            {
                continue;
            }

            if (!TryComputeSubItemFiniteEnd(avfx, itemDef, sub, out var subEnd, out var subControlFlow))
            {
                return false;
            }

            hasControlFlowClip |= subControlFlow;
            if (subEnd > endFrames)
            {
                endFrames = subEnd;
            }
        }

        maxEndFrames = endFrames;
        return true;
    }

    private static bool TryComputeSubItemFiniteEnd
    (
        nint      avfx,
        nint      itemDef,
        nint      sub,
        out float subEndFrames,
        out bool  hasControlFlowClip
    )
    {
        subEndFrames       = 0f;
        hasControlFlowClip = false;

        var subFlags = *(byte*)sub;
        if ((subFlags & SUBITEM_FLAG_INFINITE) != 0)
        {
            return false;
        }

        var subStart = (float)*(short*)(sub + SUBITEM_START_TIME_OFFSET);
        var subEnd = (float)*(short*)(sub + SUBITEM_END_TIME_OFFSET);
        var baseEnd = MathF.Max(subStart + 1f, subEnd);

        var effectorIndex = *(sbyte*)(sub + SUBITEM_EFFECTOR_INDEX_OFFSET);
        if (effectorIndex >= 0)
        {
            subEndFrames = baseEnd;
            return true;
        }

        var emitterIndex = *(sbyte*)(sub + SUBITEM_EMITTER_INDEX_OFFSET);
        if (emitterIndex >= 0)
        {
            var emitterDefs = *(nint*)(avfx + AVFX_EMITTER_DEFS_OFFSET);
            if (!IsValidNativePointer(emitterDefs))
            {
                return false;
            }

            var emitterDef = emitterDefs + (nint)emitterIndex * EMITTER_DEF_STRIDE;
            var emitterDuration = MathF.Max(1f, subEnd - subStart);
            if (!TryComputeEmitterMaxTailFrames(avfx, emitterDef, emitterDuration, 0, out var maxTailFrames))
            {
                return false;
            }

            subEndFrames = baseEnd + maxTailFrames;
            return true;
        }

        var clipIndex = *(sbyte*)(sub + SUBITEM_CLIP_INDEX_OFFSET);
        var clips = *(nint*)(itemDef + TIMELINE_ITEM_DEF_CLIPS_OFFSET);
        if (clipIndex < 0 || !IsValidNativePointer(clips))
        {
            subEndFrames = baseEnd;
            return true;
        }

        var fourCC = *(uint*)(clips + (nint)clipIndex * CLIP_DEF_STRIDE);
        if (fourCC is CLIP_FOURCC_REST or CLIP_FOURCC_TRG or CLIP_FOURCC_RTRG)
        {
            return false;
        }

        hasControlFlowClip = true;
        subEndFrames       = baseEnd;
        return true;
    }

    private static bool TryComputeEmitterMaxTailFrames
    (
        nint      avfx,
        nint      emitterDef,
        float     emitterDuration,
        int       depth,
        out float maxTailFrames
    )
    {
        maxTailFrames = 0f;
        if (depth >= MAX_EMITTER_DEPTH)
        {
            return false;
        }

        var loopStart = *(int*)(emitterDef + EMITTER_DEF_LOOP_START_OFFSET);
        var loopEnd = *(int*)(emitterDef + EMITTER_DEF_LOOP_END_OFFSET);
        if (IsEmitterLoopingForever(loopStart, loopEnd, emitterDuration))
        {
            return false;
        }

        var tail = 0f;

        var particleCount = Math.Clamp((int)*(sbyte*)(emitterDef + EMITTER_DEF_PARTICLE_COUNT_OFFSET), 0, MAX_SPAWN_ENTRIES);
        if (particleCount > 0)
        {
            var particleEntries = *(nint*)(emitterDef + EMITTER_DEF_PARTICLE_ENTRIES_OFFSET);
            var particleDefs = *(nint*)(avfx + AVFX_PARTICLE_DEFS_OFFSET);
            if (!IsValidNativePointer(particleEntries) || !IsValidNativePointer(particleDefs))
            {
                return false;
            }

            for (var i = 0; i < particleCount; i++)
            {
                var entry = particleEntries + (nint)i * EMITTER_SPAWN_ENTRY_STRIDE;
                if (*(byte*)(entry + SPAWN_ENTRY_ENABLED_OFFSET) == 0)
                {
                    continue;
                }

                var particleIndex = *(int*)entry;
                if (particleIndex < 0)
                {
                    return false;
                }

                var particleDef = particleDefs + (nint)particleIndex * PARTICLE_DEF_STRIDE;
                var pLoopStart = *(short*)(particleDef + PARTICLE_DEF_LOOP_START_OFFSET);
                var pLoopEnd = *(short*)(particleDef + PARTICLE_DEF_LOOP_END_OFFSET);
                if (pLoopEnd > 0 && pLoopStart < pLoopEnd)
                {
                    return false;
                }

                var defBaseLife = *(float*)(particleDef + PARTICLE_DEF_LIFE_BASE_OFFSET);
                var defRandLife = *(float*)(particleDef + PARTICLE_DEF_LIFE_RAND_OFFSET);
                var spawnFlags = *(int*)(entry + SPAWN_ENTRY_FLAGS_OFFSET);
                var lifeBase = *(int*)(entry + SPAWN_ENTRY_LIFE_BASE_OFFSET);
                var lifeRand = *(int*)(entry + SPAWN_ENTRY_LIFE_RAND_OFFSET);
                var particleMaxLife = ResolveSpawnedMaxLifetime(
                    spawnFlags,
                    emitterDuration,
                    lifeBase,
                    lifeRand,
                    defBaseLife,
                    defRandLife);
                if (particleMaxLife < 0f)
                {
                    return false;
                }

                if (particleMaxLife > tail)
                {
                    tail = particleMaxLife;
                }
            }
        }

        var subEmitterCount = Math.Clamp((int)*(sbyte*)(emitterDef + EMITTER_DEF_SUBEMITTER_COUNT_OFFSET), 0, MAX_SPAWN_ENTRIES);
        if (subEmitterCount > 0)
        {
            var subEmitterEntries = *(nint*)(emitterDef + EMITTER_DEF_SUBEMITTER_ENTRIES_OFFSET);
            var emitterDefs = *(nint*)(avfx + AVFX_EMITTER_DEFS_OFFSET);
            if (!IsValidNativePointer(subEmitterEntries) || !IsValidNativePointer(emitterDefs))
            {
                return false;
            }

            for (var i = 0; i < subEmitterCount; i++)
            {
                var entry = subEmitterEntries + (nint)i * EMITTER_SPAWN_ENTRY_STRIDE;
                if (*(byte*)(entry + SPAWN_ENTRY_ENABLED_OFFSET) == 0)
                {
                    continue;
                }

                var subEmitterIndex = *(int*)entry;
                if (subEmitterIndex < 0)
                {
                    return false;
                }

                var subEmitterDef = emitterDefs + (nint)subEmitterIndex * EMITTER_DEF_STRIDE;
                var defBaseLife = *(float*)(subEmitterDef + EMITTER_DEF_LIFE_BASE_OFFSET);
                var defRandLife = *(float*)(subEmitterDef + EMITTER_DEF_LIFE_RAND_OFFSET);
                var spawnFlags = *(int*)(entry + SPAWN_ENTRY_FLAGS_OFFSET);
                var lifeBase = *(int*)(entry + SPAWN_ENTRY_LIFE_BASE_OFFSET);
                var lifeRand = *(int*)(entry + SPAWN_ENTRY_LIFE_RAND_OFFSET);
                var subLife = ResolveSpawnedMaxLifetime(
                    spawnFlags,
                    emitterDuration,
                    lifeBase,
                    lifeRand,
                    defBaseLife,
                    defRandLife);
                if (subLife < 0f)
                {
                    return false;
                }

                if (!TryComputeEmitterMaxTailFrames(avfx, subEmitterDef, MathF.Max(1f, subLife), depth + 1, out var nestedTail))
                {
                    return false;
                }

                var combined = subLife + nestedTail;
                if (combined > tail)
                {
                    tail = combined;
                }
            }
        }

        maxTailFrames = tail;
        return true;
    }

    private static uint GetApricotNodeType(nint node)
    {
        var vtable = *(nint*)node;
        if (!IsValidNativePointer(vtable))
        {
            return 0U;
        }

        var fn = *(nint*)(vtable + APRICOT_NODE_VTBL_GET_TYPE_OFFSET);
        if (!IsValidNativePointer(fn))
        {
            return 0U;
        }

        return ((delegate* unmanaged[Stdcall]<nint, uint>)fn)(node);
    }

    internal static bool ShouldRunResumeEffectCleanup(float suppressedSeconds) =>
        float.IsFinite(suppressedSeconds) && suppressedSeconds >= MIN_CLEANUP_SUPPRESSED_SECONDS;

    internal static bool IsFadeOutCompleted
    (
        uint  flags,
        float fadeDuration,
        float fadeElapsed,
        float suppressedFrames
    )
    {
        var fadeMode = (flags >> 19) & 3U;
        if (fadeMode is not (2U or 3U))
        {
            return false;
        }

        if (!float.IsFinite(fadeDuration) || !float.IsFinite(fadeElapsed) || !float.IsFinite(suppressedFrames))
        {
            return false;
        }

        return fadeDuration <= 0f || suppressedFrames >= fadeDuration - fadeElapsed;
    }

    internal static bool IsEmitterLoopingForever
    (
        int   loopStart,
        int   loopEnd,
        float emitterDuration
    ) =>
        loopEnd > 0 && loopStart < loopEnd && loopEnd <= emitterDuration;

    internal static float ResolveSpawnedMaxLifetime
    (
        int   spawnFlags,
        float emitterDuration,
        int   lifeBase,
        int   lifeRand,
        float defBaseLife,
        float defRandLife
    )
    {
        if ((spawnFlags & SPAWN_FLAG_INHERIT_EMITTER_LIFE) != 0)
        {
            return float.IsFinite(emitterDuration) && emitterDuration >= 0f ? emitterDuration : -1f;
        }

        if ((spawnFlags & SPAWN_FLAG_USE_ENTRY_LIFE) != 0)
        {
            var maxEntryLife = (float)lifeBase + MathF.Abs(lifeRand);
            return float.IsFinite(maxEntryLife) && maxEntryLife >= 0f ? maxEntryLife : -1f;
        }

        if (!float.IsFinite(defBaseLife) || !float.IsFinite(defRandLife) || defBaseLife < 0f)
        {
            return -1f;
        }

        return defBaseLife + MathF.Abs(defRandLife);
    }

    internal static bool IsFiniteNodeExpired
    (
        float currentTime,
        float lifetime,
        uint  flags
    )
    {
        if (!float.IsFinite(currentTime) || !float.IsFinite(lifetime))
        {
            return false;
        }

        if ((flags & APRICOT_NODE_FLAG_DEAD) != 0)
        {
            return true;
        }

        if ((flags & APRICOT_NODE_FLAG_LOOPING) != 0 || lifetime < 0f)
        {
            return false;
        }

        return currentTime > lifetime;
    }

    internal static (uint FiredMask, uint Flags, uint Flags2) ComputeTimelineMaskUpdate
    (
        uint firedMask,
        uint flags,
        uint flags2,
        int  itemBitIndex
    )
    {
        var bit = 1U << itemBitIndex;
        if ((firedMask & bit) != 0)
        {
            return (firedMask, flags, flags2);
        }

        var nextMask = firedMask | bit;
        var remaining = flags & APRICOT_NODE_UNTRIGGERED_MASK;
        if (remaining > 0U)
        {
            remaining--;
        }

        var nextFlags = (flags & ~APRICOT_NODE_UNTRIGGERED_MASK) | remaining;
        var nextFlags2 = remaining == 0U ? flags2 | 1U : flags2 & ~1U;
        return (nextMask, nextFlags, nextFlags2);
    }

    private static bool IsValidNativePointer(nint ptr)
    {
        var value = (ulong)ptr;
        return value >= 0x10000UL && value <= 0x00007FFFFFFFFFFFUL;
    }

    #region 常量

    private const float MIN_CLEANUP_SUPPRESSED_SECONDS = 0.25f;
    private const float TARGET_LINE_LIFETIME_SECONDS   = 1.0f;
    private const float APRICOT_FRAMES_PER_SECOND      = 60.0f;

    private const byte X64_CALL_REL32_OPCODE              = 0xE8;
    private const int  APRICOT_STOP_CALL_OPCODE_OFFSET    = 0x15;
    private const int  APRICOT_CLEANUP_POOL_DISP_OFFSET   = 0x0C;
    private const int  APRICOT_CLEANUP_ACTIVE_DISP_OFFSET = 0x1C;

    private const int    APRICOT_CORE_POOL_OFFSET         = 0x1498;
    private const int    APRICOT_POOL_SLOTS_OFFSET        = 0x2000;
    private const int    APRICOT_POOL_ACTIVE_LIST_OFFSET  = 0x7A030;
    private const int    APRICOT_POOL_ACTIVE_COUNT_OFFSET = 0x7B030;
    private const int    APRICOT_MAX_SLOTS                = 2048;
    private const int    APRICOT_SLOT_STRIDE              = 136;
    private const int    APRICOT_SLOT_INSTANCE_OFFSET     = 0x30;
    private const int    APRICOT_SLOT_STATE_OFFSET        = 0x58;
    private const int    APRICOT_SLOT_GEN_ID_OFFSET       = 0x60;
    private const ushort APRICOT_SLOT_STATE_PENDING       = 1;
    private const ushort APRICOT_SLOT_STATE_ACTIVE        = 2;

    private const int    APRICOT_NODE_VTBL_GET_TYPE_OFFSET   = 0x58;
    private const int    APRICOT_NODE_CURRENT_TIME_OFFSET    = 0x1C8;
    private const int    APRICOT_NODE_LIFETIME_OFFSET        = 0x1D8;
    private const int    APRICOT_NODE_FADE_DURATION_OFFSET   = 0x1E8;
    private const int    APRICOT_NODE_FADE_ELAPSED_OFFSET    = 0x1EC;
    private const int    APRICOT_NODE_FLAGS_OFFSET           = 0x1F0;
    private const int    APRICOT_NODE_FLAGS2_OFFSET          = 0x1F4;
    private const int    APRICOT_NODE_AVFX_OFFSET            = 0x208;
    private const int    APRICOT_NODE_FIRST_CHILD_OFFSET     = 0x210;
    private const int    APRICOT_NODE_NEXT_SIBLING_OFFSET    = 0x220;
    private const int    APRICOT_TIMELINE_DEF_OFFSET         = 0x230;
    private const int    APRICOT_TIMELINE_FIRED_MASK_OFFSET  = 0x238;
    private const int    APRICOT_TIMELINE_ITEM_DEF_OFFSET    = 0x230;
    private const int    APRICOT_TIMELINE_ITEM_FIRED_MASK_OFFSET = 0x240;
    private const int    APRICOT_INSTANCE_FLAGS_OFFSET       = 0x4A8;
    private const ushort APRICOT_INSTANCE_FLAG_PAUSED        = 0x0400;

    private const uint APRICOT_NODE_UNTRIGGERED_MASK = 0x000001FFU;
    private const uint APRICOT_NODE_FLAG_DEAD        = 0x00040000U;
    private const uint APRICOT_NODE_FLAG_LOOPING     = 0x80000000U;

    private const uint APRICOT_NODE_TYPE_TIMELINE      = 2U;
    private const uint APRICOT_NODE_TYPE_TIMELINE_ITEM = 3U;
    private const uint APRICOT_NODE_TYPE_BINDER        = 9U;

    private const int AVFX_TIMELINE_ITEM_DEFS_OFFSET = 0x30;
    private const int AVFX_EMITTER_DEFS_OFFSET       = 0x38;
    private const int AVFX_PARTICLE_DEFS_OFFSET      = 0x40;

    private const int TIMELINE_DEF_ENTRIES_OFFSET       = 0x00;
    private const int TIMELINE_DEF_COUNT_OFFSET         = 0x10;
    private const int TIMELINE_ENTRY_STRIDE             = 4;
    private const int TIMELINE_ITEM_DEF_STRIDE          = 32;
    private const int TIMELINE_ITEM_DEF_SUBITEMS_OFFSET = 0x10;
    private const int TIMELINE_ITEM_DEF_CLIPS_OFFSET    = 0x18;

    private const int  SUBITEM_STRIDE                = 42;
    private const byte SUBITEM_FLAG_ENABLED          = 0x01;
    private const byte SUBITEM_FLAG_INFINITE         = 0x02;
    private const int  SUBITEM_EMITTER_INDEX_OFFSET  = 1;
    private const int  SUBITEM_EFFECTOR_INDEX_OFFSET = 2;
    private const int  SUBITEM_CLIP_INDEX_OFFSET     = 4;
    private const int  SUBITEM_START_TIME_OFFSET     = 6;
    private const int  SUBITEM_END_TIME_OFFSET       = 8;

    private const int EMITTER_DEF_STRIDE                    = 608;
    private const int EMITTER_DEF_PARTICLE_ENTRIES_OFFSET   = 0x00;
    private const int EMITTER_DEF_SUBEMITTER_ENTRIES_OFFSET = 0x08;
    private const int EMITTER_DEF_LOOP_START_OFFSET         = 0x10;
    private const int EMITTER_DEF_LOOP_END_OFFSET           = 0x14;
    private const int EMITTER_DEF_PARTICLE_COUNT_OFFSET     = 0x20;
    private const int EMITTER_DEF_SUBEMITTER_COUNT_OFFSET   = 0x21;
    private const int EMITTER_DEF_LIFE_BASE_OFFSET          = 0x40;
    private const int EMITTER_DEF_LIFE_RAND_OFFSET          = 0x44;

    private const int EMITTER_SPAWN_ENTRY_STRIDE    = 72;
    private const int SPAWN_ENTRY_ENABLED_OFFSET    = 0x25;
    private const int SPAWN_ENTRY_LIFE_BASE_OFFSET  = 0x38;
    private const int SPAWN_ENTRY_LIFE_RAND_OFFSET  = 0x3C;
    private const int SPAWN_ENTRY_FLAGS_OFFSET      = 0x44;
    private const int SPAWN_FLAG_INHERIT_EMITTER_LIFE = 0x40;
    private const int SPAWN_FLAG_USE_ENTRY_LIFE       = 0x80;

    private const int PARTICLE_DEF_STRIDE            = 568;
    private const int PARTICLE_DEF_LOOP_START_OFFSET = 0x14;
    private const int PARTICLE_DEF_LOOP_END_OFFSET   = 0x16;
    private const int PARTICLE_DEF_LIFE_BASE_OFFSET  = 0x2C;
    private const int PARTICLE_DEF_LIFE_RAND_OFFSET  = 0x30;

    private const int  CLIP_DEF_STRIDE                 = 164;
    private const int  CLIP_DEF_FADE_FRAMES_OFFSET     = 0x04;
    private const int  CLIP_DEF_KILL_ALL_MARKER_OFFSET = 0x14;
    private const uint CLIP_FOURCC_END                 = 0x454E4420U;
    private const uint CLIP_FOURCC_KILL                = 0x4B494C4CU;
    private const uint CLIP_FOURCC_REST                = 0x52455354U;
    private const uint CLIP_FOURCC_RTRG                = 0x52545247U;
    private const uint CLIP_FOURCC_TRG                 = 0x54524720U;

    private const int MAX_MASK_ITEMS            = 32;
    private const int MAX_SIBLING_WALK          = 128;
    private const int MAX_TREE_DEPTH            = 8;
    private const int MAX_END_CLIP_SEARCH_DEPTH = 4;
    private const int MAX_EMITTER_DEPTH         = 4;
    private const int MAX_SPAWN_ENTRIES         = 64;
    private const int MAX_CLIP_FADE_FRAMES      = 600;

    #endregion
}
