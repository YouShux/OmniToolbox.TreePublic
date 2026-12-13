using System.Runtime.InteropServices;
using System.Threading;

namespace OmniToolbox.TreePublic;

public sealed partial class PerformanceOptimization
{
    internal readonly record struct NativeTelemetrySnapshot
    (
        bool WakeAvailable,
        bool WakeActive,
        long WakeCalls,
        long WakeSetEvents,
        bool SpinAvailable,
        bool SpinActive,
        bool BarrierActive,
        long SpinTotal,
        long SpinHits,
        long BarrierCalls,
        bool RenderAvailable,
        bool RenderActive,
        int  RenderTotalNodes,
        int  RenderLoop1Active,
        int  RenderLoop2Active,
        long RenderRebuilds,
        bool FontDirectAvailable,
        bool FontFlatAvailable,
        bool FontActive,
        int  FontActiveMode,
        long FontTotal,
        long FontHits,
        long FontChainHits,
        long FontGlyphDirectHits,
        long FontGeneration,
        bool FontGlyphDirectActive,
        bool KerningAvailable,
        bool KerningActive,
        bool KerningCacheActive,
        long KerningTotal,
        long KerningHits,
        long KerningRangeSkips,
        bool AddonByIDAvailable,
        bool AddonByIDActive,
        long AddonByIDTotal,
        long AddonByIDHits,
        bool AddonByNameAvailable,
        bool AddonByNameActive,
        long AddonByNameTotal,
        long AddonByNameHits,
        bool NodeByIDAvailable,
        int  NodeByIDActiveCount,
        long NodeByIDTotal,
        long NodeByIDHits,
        bool TextResizeAvailable,
        bool TextResizeActive,
        long TextResizeTotal,
        long TextResizeHits
    );

    internal enum NodeFilterKind : byte
    {
        Any                  = 0,
        Text                 = 1,
        Image                = 2,
        ComponentObject      = 3,
        InteractiveComponent = 4
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x380)]
    internal struct NativeEngineState
    {
        // Cache line 0 (0x000): Read-mostly runtime configuration.
        [FieldOffset(0x000)] public int  WakeEnabled;
        [FieldOffset(0x004)] public int  WakeMaxActive;
        [FieldOffset(0x008)] public int  SpinEnabled;
        [FieldOffset(0x00C)] public int  SpinIters;
        [FieldOffset(0x010)] public int  RenderEnabled;
        [FieldOffset(0x014)] public int  RenderFilterFlags;
        [FieldOffset(0x018)] public int  FontMode;             // 0=Off, 1=DirectBucket, 2=FlatCache
        [FieldOffset(0x01C)] public uint MainThreadID;
        [FieldOffset(0x020)] public int  KerningEnabled;
        [FieldOffset(0x024)] public int  KerningCacheEnabled;
        [FieldOffset(0x028)] public int  AddonEnabled;
        [FieldOffset(0x02C)] public int  NodeByIDEnabled;
        [FieldOffset(0x030)] public int  TextResizeEnabled;

        // Cache line 1 (0x040): 1A ThreadPool wake throttling.
        [FieldOffset(0x040)] public long WakeInFlight;
        [FieldOffset(0x048)] public long WakeCallCount;
        [FieldOffset(0x050)] public long WakeSetEventCount;
        [FieldOffset(0x058)] public nint SetEventFn;
        [FieldOffset(0x060)] public nint QueueReadIdxPtr;
        [FieldOffset(0x068)] public nint QueueWriteIdxPtr;
        [FieldOffset(0x070)] public nint QueueSlotsBase;

        // Cache line 2 (0x080): 1B Worker short spin & 1C idle barrier release.
        [FieldOffset(0x080)] public long SpinInFlight;
        [FieldOffset(0x088)] public long SpinTotalCount;
        [FieldOffset(0x090)] public long SpinHitCount;
        [FieldOffset(0x098)] public int  ForceExitSpin;
        [FieldOffset(0x0A0)] public long BarrierCallCount;
        [FieldOffset(0x0A8)] public long BarrierInFlight;
        [FieldOffset(0x0B0)] public nint BarrierTargetFn;

        // Cache line 3 (0x0C0): 2 Render compact arrays (protected by game's stru_1429009C0).
        [FieldOffset(0x0C0)] public long RenderInFlight;
        [FieldOffset(0x0C8)] public int  RenderDirty;
        [FieldOffset(0x0CC)] public int  RenderWalking;
        [FieldOffset(0x0D0)] public nint RenderLastHead;
        [FieldOffset(0x0D8)] public nint RenderListHeadPtr;
        [FieldOffset(0x0E0)] public nint Loop1ArrayPtr;
        [FieldOffset(0x0E8)] public int  Loop1Count;
        [FieldOffset(0x0EC)] public int  Loop1Capacity;
        [FieldOffset(0x0F0)] public nint Loop2ArrayPtr;
        [FieldOffset(0x0F8)] public int  Loop2Count;
        [FieldOffset(0x0FC)] public int  Loop2Capacity;

        // Cache line 4 (0x100): 2 Render filter function pointers & rebuild stats.
        [FieldOffset(0x100)] public long RenderRebuildCount;
        [FieldOffset(0x108)] public int  RenderTotalNodes;
        [FieldOffset(0x110)] public nint TexLoop1Fn;
        [FieldOffset(0x118)] public nint TexLoop2Fn;
        [FieldOffset(0x120)] public nint Buf1ALoop1Fn;
        [FieldOffset(0x128)] public nint Buf1ALoop2Fn;
        [FieldOffset(0x130)] public nint Buf1BLoop1Fn;
        [FieldOffset(0x138)] public nint Buf1BLoop2Fn;
        [FieldOffset(0x140)] public nint Buf2Loop1Fn;
        [FieldOffset(0x148)] public nint Buf2Loop2Fn;
        [FieldOffset(0x150)] public nint CBufLoop1Fn;

        // Cache line 6 (0x180): 3 Chinese font fast paths & stats.
        [FieldOffset(0x180)] public long FontInFlight;
        [FieldOffset(0x188)] public long FontTotalCount;
        [FieldOffset(0x190)] public long FontHitCount;
        [FieldOffset(0x198)] public long FontGeneration;
        [FieldOffset(0x1A0)] public nint FontTablePtr;
        [FieldOffset(0x1A8)] public nint FontOrigTrampoline;
        [FieldOffset(0x1B0)] public long FontDestroyInFlight;
        [FieldOffset(0x1B8)] public nint FontPrefixTablePtr;
        [FieldOffset(0x1C0)] public long FontChainHitCount;
        [FieldOffset(0x1C8)] public nint FontGlyphTargetFn;
        [FieldOffset(0x1D0)] public long FontGlyphHitCount;

        // Cache line 8 (0x200): 4 Font kerning range-reject & flat cache.
        [FieldOffset(0x200)] public long KerningInFlight;
        [FieldOffset(0x208)] public long KerningTotalCount;
        [FieldOffset(0x210)] public long KerningHitCount;
        [FieldOffset(0x218)] public long KerningRangeSkipCount;
        [FieldOffset(0x220)] public nint KerningTablePtr;
        [FieldOffset(0x228)] public nint KerningOrigTrampoline;

        // Cache line 9 (0x240): 5 UI addon lookup fast paths (GetAddonById & GetAddonByName).
        [FieldOffset(0x240)] public long AddonByIDTotalCount;
        [FieldOffset(0x248)] public long AddonByIDHitCount;
        [FieldOffset(0x250)] public nint AddonIDHintPtr;
        [FieldOffset(0x258)] public nint AddonByIDOrigTrampoline;
        [FieldOffset(0x260)] public long AddonByNameInFlight;
        [FieldOffset(0x268)] public long AddonByNameTotalCount;
        [FieldOffset(0x270)] public long AddonByNameHitCount;
        [FieldOffset(0x278)] public nint AddonByNameAOrigTrampoline;
        [FieldOffset(0x280)] public nint AddonByNameBOrigTrampoline;

        // Cache line 11 (0x2C0): 6 UI node lookup fast paths (Get*NodeById & GetComponent*ById).
        [FieldOffset(0x2C0)] public long NodeByIDTotalCount;
        [FieldOffset(0x2C8)] public long NodeByIDHitCount;
        [FieldOffset(0x2D0)] public nint NodeHintTablePtr;
        [FieldOffset(0x2D8)] public nint NodeByIDOrigTrampoline;
        [FieldOffset(0x2E0)] public nint TextNodeByIDOrigTrampoline;
        [FieldOffset(0x2E8)] public nint ImageNodeByIDOrigTrampoline;
        [FieldOffset(0x2F0)] public nint CompObjByIDOrigTrampoline;
        [FieldOffset(0x2F8)] public nint CompByNodeIDAOrigTrampoline;
        [FieldOffset(0x300)] public nint CompByNodeIDBOrigTrampoline;

        // Cache line 13 (0x340): 7 AtkTextNode::SetText redundant ResizeNodeToText skip.
        [FieldOffset(0x340)] public long TextResizeTotalCount;
        [FieldOffset(0x348)] public long TextResizeHitCount;
        [FieldOffset(0x350)] public nint TextResizeTablePtr;
        [FieldOffset(0x358)] public nint TextResizeTargetFn;
        [FieldOffset(0x360)] public nint TextResizeGlobalScalePtr;
    }

    internal sealed unsafe class NativeEngineController : IDisposable
    {
        public const int FONT_MODE_OFF                  = 0;
        public const int FONT_MODE_DIRECT_BUCKET        = 1;
        public const int FONT_MODE_FLAT_CACHE           = 2;
        public const int DEFAULT_WORKER_SPIN_ITERATIONS = 4000;

        // 8c/16t+ CPUs benefit from 8 active workers for parallel culling and skeleton passes without triggering JobQueue lock convoy.
        private static readonly int DefaultMaxActiveWorkers = Math.Clamp(Environment.ProcessorCount / 2, 6, 8);

        private const int DEFAULT_RENDER_FILTER_FLAGS   = 1;

        private const ulong FNV_OFFSET            = 0xCBF29CE484222325UL;
        private const ulong FNV_PRIME             = 0x00000100000001B3UL;
        private const int   FNV_PREFIX_BYTES      = 256 * sizeof(ulong);
        private const int   RENDER_ARRAY_CAPACITY = 65536;
        private const int   FONT_TABLE_SLOTS      = 65536;
        private const int   FONT_SLOT_SIZE        = 32;
        private const int   KERNING_TABLE_SLOTS    = 32768;
        private const int   KERNING_SLOT_SIZE      = 32;
        private const int   ADDON_ID_HINT_SLOTS    = 65536;
        private const int   NODE_HINT_TABLE_SLOTS  = 32768;
        private const int   NODE_HINT_SLOT_SIZE    = 16;
        private const int   TEXT_RESIZE_SLOTS      = 16384;
        private const int   TEXT_RESIZE_SLOT_SIZE  = 16;
        private const int   TEXT_RESIZE_MAX_STRING = 256;
        private const nuint CODE_PAGE_SIZE         = 65536;
        private const nuint STATE_PAGE_SIZE       = 4096;
        private const int   DRAIN_TIMEOUT_MS      = 500;
        private const int   GRACE_WAIT_MS         = 50;

        private const int OFF_WAKE_ENABLED          = 0x000;
        private const int OFF_WAKE_MAX_ACTIVE       = 0x004;
        private const int OFF_SPIN_ENABLED          = 0x008;
        private const int OFF_SPIN_ITERS            = 0x00C;
        private const int OFF_RENDER_ENABLED        = 0x010;
        private const int OFF_RENDER_FILTER_FLAGS   = 0x014;
        private const int OFF_FONT_MODE             = 0x018;
        private const int OFF_MAIN_THREAD_ID        = 0x01C;
        private const int OFF_KERNING_ENABLED       = 0x020;
        private const int OFF_KERNING_CACHE_ENABLED = 0x024;
        private const int OFF_ADDON_ENABLED         = 0x028;
        private const int OFF_NODE_BY_ID_ENABLED    = 0x02C;
        private const int OFF_TEXT_RESIZE_ENABLED   = 0x030;

        private const int OFF_WAKE_IN_FLIGHT        = 0x040;
        private const int OFF_WAKE_CALL_COUNT       = 0x048;
        private const int OFF_WAKE_SET_EVENT_COUNT  = 0x050;
        private const int OFF_SET_EVENT_FN          = 0x058;
        private const int OFF_QUEUE_READ_IDX_PTR    = 0x060;
        private const int OFF_QUEUE_WRITE_IDX_PTR   = 0x068;
        private const int OFF_QUEUE_SLOTS_BASE      = 0x070;

        private const int OFF_SPIN_IN_FLIGHT        = 0x080;
        private const int OFF_SPIN_TOTAL_COUNT      = 0x088;
        private const int OFF_SPIN_HIT_COUNT        = 0x090;
        private const int OFF_FORCE_EXIT_SPIN       = 0x098;
        private const int OFF_BARRIER_CALL_COUNT    = 0x0A0;
        private const int OFF_BARRIER_IN_FLIGHT     = 0x0A8;
        private const int OFF_BARRIER_TARGET_FN     = 0x0B0;

        private const int OFF_RENDER_IN_FLIGHT      = 0x0C0;
        private const int OFF_RENDER_DIRTY          = 0x0C8;
        private const int OFF_RENDER_WALKING        = 0x0CC;
        private const int OFF_RENDER_LAST_HEAD      = 0x0D0;
        private const int OFF_RENDER_LIST_HEAD_PTR  = 0x0D8;
        private const int OFF_LOOP1_ARRAY_PTR       = 0x0E0;
        private const int OFF_LOOP1_COUNT           = 0x0E8;
        private const int OFF_LOOP1_CAPACITY        = 0x0EC;
        private const int OFF_LOOP2_ARRAY_PTR       = 0x0F0;
        private const int OFF_LOOP2_COUNT           = 0x0F8;
        private const int OFF_LOOP2_CAPACITY        = 0x0FC;

        private const int OFF_RENDER_REBUILD_COUNT  = 0x100;
        private const int OFF_RENDER_TOTAL_NODES    = 0x108;
        private const int OFF_TEX_LOOP1_FN          = 0x110;
        private const int OFF_TEX_LOOP2_FN          = 0x118;
        private const int OFF_BUF1A_LOOP1_FN        = 0x120;
        private const int OFF_BUF1A_LOOP2_FN        = 0x128;
        private const int OFF_BUF1B_LOOP1_FN        = 0x130;
        private const int OFF_BUF1B_LOOP2_FN        = 0x138;
        private const int OFF_BUF2_LOOP1_FN         = 0x140;
        private const int OFF_BUF2_LOOP2_FN         = 0x148;
        private const int OFF_CBUF_LOOP1_FN         = 0x150;

        private const int OFF_FONT_IN_FLIGHT        = 0x180;
        private const int OFF_FONT_TOTAL_COUNT      = 0x188;
        private const int OFF_FONT_HIT_COUNT        = 0x190;
        private const int OFF_FONT_GENERATION       = 0x198;
        private const int OFF_FONT_TABLE_PTR        = 0x1A0;
        private const int OFF_FONT_ORIG_TRAMPOLINE  = 0x1A8;
        private const int OFF_FONT_DESTROY_INFLIGHT = 0x1B0;
        private const int OFF_FONT_PREFIX_TABLE_PTR = 0x1B8;
        private const int OFF_FONT_CHAIN_HIT_COUNT  = 0x1C0;
        private const int OFF_FONT_GLYPH_TARGET_FN  = 0x1C8;
        private const int OFF_FONT_GLYPH_HIT_COUNT  = 0x1D0;

        private const int OFF_KERNING_IN_FLIGHT         = 0x200;
        private const int OFF_KERNING_TOTAL_COUNT       = 0x208;
        private const int OFF_KERNING_HIT_COUNT         = 0x210;
        private const int OFF_KERNING_RANGE_SKIP_COUNT  = 0x218;
        private const int OFF_KERNING_TABLE_PTR         = 0x220;
        private const int OFF_KERNING_ORIG_TRAMPOLINE   = 0x228;

        private const int OFF_ADDON_BY_ID_TOTAL_COUNT      = 0x240;
        private const int OFF_ADDON_BY_ID_HIT_COUNT        = 0x248;
        private const int OFF_ADDON_ID_HINT_PTR            = 0x250;
        private const int OFF_ADDON_BY_ID_ORIG_TRAMPOLINE  = 0x258;
        private const int OFF_ADDON_BY_NAME_IN_FLIGHT      = 0x260;
        private const int OFF_ADDON_BY_NAME_TOTAL_COUNT    = 0x268;
        private const int OFF_ADDON_BY_NAME_HIT_COUNT      = 0x270;
        private const int OFF_ADDON_BY_NAME_A_TRAMPOLINE   = 0x278;
        private const int OFF_ADDON_BY_NAME_B_TRAMPOLINE   = 0x280;

        private const int OFF_NODE_BY_ID_TOTAL_COUNT          = 0x2C0;
        private const int OFF_NODE_BY_ID_HIT_COUNT            = 0x2C8;
        private const int OFF_NODE_HINT_TABLE_PTR             = 0x2D0;
        private const int OFF_NODE_BY_ID_ORIG_TRAMPOLINE      = 0x2D8;
        private const int OFF_TEXT_NODE_BY_ID_ORIG_TRAMPOLINE = 0x2E0;
        private const int OFF_IMAGE_NODE_BY_ID_TRAMPOLINE     = 0x2E8;
        private const int OFF_COMP_OBJ_BY_ID_ORIG_TRAMPOLINE  = 0x2F0;
        private const int OFF_COMP_BY_NODE_ID_A_TRAMPOLINE    = 0x2F8;
        private const int OFF_COMP_BY_NODE_ID_B_TRAMPOLINE    = 0x300;

        private const int OFF_TEXT_RESIZE_TOTAL_COUNT      = 0x340;
        private const int OFF_TEXT_RESIZE_HIT_COUNT        = 0x348;
        private const int OFF_TEXT_RESIZE_TABLE_PTR        = 0x350;
        private const int OFF_TEXT_RESIZE_TARGET_FN        = 0x358;
        private const int OFF_TEXT_RESIZE_GLOBAL_SCALE_PTR = 0x360;

        private readonly ResolvedEngineLayout layout;
        private nint                          stateMem;
        private nint                          dataMem;
        private nint                          codeMem;
        private NativeEngineState*            state;

        private AtomicCodePatch?   wakePatch;
        private AtomicCodePatch?   spinPatch;
        private AtomicCodePatch?   barrierPatch;
        private AtomicCodePatch?   renderLoop1APatch;
        private AtomicCodePatch?   renderLoop1BPatch;
        private AtomicCodePatch?   renderLoop2Patch;
        private AtomicCodePatch?   renderUnregPatch;
        private AtomicCodePatch?   fontEmplacePatch;
        private AtomicCodePatch?   fontDestroyPatch;
        private AtomicCodePatch?   fontGlyphPatch;
        private AtomicCodePatch?   kerningPatch;
        private HotpatchJumpPatch? addonByIDPatch;
        private AtomicCodePatch?   addonByNameAPatch;
        private AtomicCodePatch?   addonByNameBPatch;
        private AtomicCodePatch?   nodeByIDPatch;
        private AtomicCodePatch?   textNodeByIDPatch;
        private AtomicCodePatch?   imageNodeByIDPatch;
        private HotpatchJumpPatch? compObjByIDPatch;
        private AtomicCodePatch?   compByNodeIDAPatch;
        private AtomicCodePatch?   compByNodeIDBPatch;
        private AtomicCodePatch?   textResizePatch;

        private bool wakeReady;
        private bool spinReady;
        private bool barrierReady;
        private bool renderReady;
        private bool fontDirectReady;
        private bool fontFlatReady;
        private bool fontGlyphReady;
        private bool kerningReady;
        private bool addonByIDReady;
        private bool addonByNameReady;
        private bool nodeByIDReady;
        private bool textResizeReady;
        private bool disposed;

        public NativeEngineController
        (
            ResolvedEngineLayout layout,
            uint                 mainThreadID
        )
        {
            this.layout = layout;
            Initialize(mainThreadID);
        }

        public static void FillFontHashPrefixTable(nint dst)
        {
            var table = (ulong*)dst;
            for (ulong i = 0; i < 256; i++)
            {
                table[i] = unchecked((FNV_OFFSET ^ i) * FNV_PRIME);
            }
        }

        public void UpdateMainThreadID(uint mainThreadID)
        {
            if (disposed || state == null || mainThreadID == 0U)
            {
                return;
            }

            Volatile.Write(ref state->MainThreadID, mainThreadID);
        }

        private void EnableAll()
        {
            if (disposed || state == null)
            {
                return;
            }

            Volatile.Write(ref state->WakeMaxActive, DefaultMaxActiveWorkers);
            Volatile.Write(ref state->SpinIters, DEFAULT_WORKER_SPIN_ITERATIONS);

            EnableAtomicPatch(ref state->WakeEnabled, wakeReady, wakePatch);
            EnableSpinAndBarrier();
            EnableRenderPatches();
            EnableFontPatches();
            EnableKerningPatches();
            EnableAddonPatches();
            EnableNodeByIDPatches();
            EnableAtomicPatch(ref state->TextResizeEnabled, textResizeReady, textResizePatch);
        }

        public NativeTelemetrySnapshot GetTelemetry()
        {
            if (disposed || state == null)
            {
                return default;
            }

            var nodeActiveCount = 0;
            if (Volatile.Read(ref state->NodeByIDEnabled) != 0)
            {
                if (nodeByIDPatch is { IsEnabled: true })      nodeActiveCount++;
                if (textNodeByIDPatch is { IsEnabled: true })  nodeActiveCount++;
                if (imageNodeByIDPatch is { IsEnabled: true }) nodeActiveCount++;
                if (compObjByIDPatch is { IsEnabled: true })   nodeActiveCount++;
                if (compByNodeIDAPatch is { IsEnabled: true }) nodeActiveCount++;
            }

            return new(
                WakeAvailable: wakeReady,
                WakeActive: wakePatch is { IsEnabled: true },
                WakeCalls: Volatile.Read(ref state->WakeCallCount),
                WakeSetEvents: Volatile.Read(ref state->WakeSetEventCount),
                SpinAvailable: spinReady,
                SpinActive: spinPatch is { IsEnabled: true },
                BarrierActive: barrierPatch is { IsEnabled: true },
                SpinTotal: Volatile.Read(ref state->SpinTotalCount),
                SpinHits: Volatile.Read(ref state->SpinHitCount),
                BarrierCalls: Volatile.Read(ref state->BarrierCallCount),
                RenderAvailable: renderReady,
                RenderActive: renderLoop1APatch is { IsEnabled: true },
                RenderTotalNodes: Volatile.Read(ref state->RenderTotalNodes),
                RenderLoop1Active: Math.Max(0, Volatile.Read(ref state->Loop1Count)),
                RenderLoop2Active: Math.Max(0, Volatile.Read(ref state->Loop2Count)),
                RenderRebuilds: Volatile.Read(ref state->RenderRebuildCount),
                FontDirectAvailable: fontDirectReady,
                FontFlatAvailable: fontFlatReady,
                FontActive: fontEmplacePatch is { IsEnabled: true } && Volatile.Read(ref state->FontMode) != FONT_MODE_OFF,
                FontActiveMode: Volatile.Read(ref state->FontMode),
                FontTotal: Volatile.Read(ref state->FontTotalCount),
                FontHits: Volatile.Read(ref state->FontHitCount),
                FontChainHits: Volatile.Read(ref state->FontChainHitCount),
                FontGlyphDirectHits: Volatile.Read(ref state->FontGlyphHitCount),
                FontGeneration: Volatile.Read(ref state->FontGeneration),
                FontGlyphDirectActive: fontGlyphPatch is { IsEnabled: true } && Volatile.Read(ref state->FontMode) == FONT_MODE_FLAT_CACHE,
                KerningAvailable: kerningReady,
                KerningActive: kerningPatch is { IsEnabled: true } && Volatile.Read(ref state->KerningEnabled) != 0,
                KerningCacheActive: kerningPatch is { IsEnabled: true } && Volatile.Read(ref state->KerningCacheEnabled) != 0,
                KerningTotal: Volatile.Read(ref state->KerningTotalCount),
                KerningHits: Volatile.Read(ref state->KerningHitCount),
                KerningRangeSkips: Volatile.Read(ref state->KerningRangeSkipCount),
                AddonByIDAvailable: addonByIDReady,
                AddonByIDActive: addonByIDPatch is { IsEnabled: true } && Volatile.Read(ref state->AddonEnabled) != 0,
                AddonByIDTotal: Volatile.Read(ref state->AddonByIDTotalCount),
                AddonByIDHits: Volatile.Read(ref state->AddonByIDHitCount),
                AddonByNameAvailable: addonByNameReady,
                AddonByNameActive: addonByNameAPatch is { IsEnabled: true } && Volatile.Read(ref state->AddonEnabled) != 0,
                AddonByNameTotal: Volatile.Read(ref state->AddonByNameTotalCount),
                AddonByNameHits: Volatile.Read(ref state->AddonByNameHitCount),
                NodeByIDAvailable: nodeByIDReady,
                NodeByIDActiveCount: nodeActiveCount,
                NodeByIDTotal: Volatile.Read(ref state->NodeByIDTotalCount),
                NodeByIDHits: Volatile.Read(ref state->NodeByIDHitCount),
                TextResizeAvailable: textResizeReady,
                TextResizeActive: textResizePatch is { IsEnabled: true } && Volatile.Read(ref state->TextResizeEnabled) != 0,
                TextResizeTotal: Volatile.Read(ref state->TextResizeTotalCount),
                TextResizeHits: Volatile.Read(ref state->TextResizeHitCount));
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;

            if (state != null)
            {
                Volatile.Write(ref state->WakeEnabled, 0);
                Volatile.Write(ref state->SpinEnabled, 0);
                Volatile.Write(ref state->ForceExitSpin, 1);
                Volatile.Write(ref state->RenderEnabled, 0);
                Volatile.Write(ref state->FontMode, FONT_MODE_OFF);
                Volatile.Write(ref state->KerningCacheEnabled, 0);
                Volatile.Write(ref state->KerningEnabled, 0);
                Volatile.Write(ref state->AddonEnabled, 0);
                Volatile.Write(ref state->NodeByIDEnabled, 0);
                Volatile.Write(ref state->TextResizeEnabled, 0);
            }

            var allRestored = true;
            allRestored &= DisableAndDisposePatch(ref wakePatch);
            allRestored &= DisableAndDisposePatch(ref spinPatch);
            allRestored &= DisableAndDisposePatch(ref barrierPatch);

            if (layout.RenderListLockAddress != nint.Zero &&
                (renderLoop1APatch is not null || renderLoop1BPatch is not null ||
                 renderLoop2Patch is not null || renderUnregPatch is not null))
            {
                NativeMemoryHelper.EnterCriticalSection(layout.RenderListLockAddress);
                try
                {
                    allRestored &= DisableAndDisposePatch(ref renderLoop1APatch);
                    allRestored &= DisableAndDisposePatch(ref renderLoop1BPatch);
                    allRestored &= DisableAndDisposePatch(ref renderLoop2Patch);
                    allRestored &= DisableAndDisposePatch(ref renderUnregPatch);
                }
                finally
                {
                    NativeMemoryHelper.LeaveCriticalSection(layout.RenderListLockAddress);
                }
            }

            allRestored &= DisableAndDisposePatch(ref fontGlyphPatch);
            allRestored &= DisableAndDisposePatch(ref fontEmplacePatch);
            allRestored &= DisableAndDisposePatch(ref fontDestroyPatch);
            allRestored &= DisableAndDisposePatch(ref kerningPatch);
            if (addonByIDPatch is not null)
            {
                allRestored &= addonByIDPatch.DisableEntry();
            }

            allRestored &= DisableAndDisposePatch(ref addonByNameAPatch);
            allRestored &= DisableAndDisposePatch(ref addonByNameBPatch);
            allRestored &= DisableAndDisposePatch(ref nodeByIDPatch);
            allRestored &= DisableAndDisposePatch(ref textNodeByIDPatch);
            allRestored &= DisableAndDisposePatch(ref imageNodeByIDPatch);
            if (compObjByIDPatch is not null)
            {
                allRestored &= compObjByIDPatch.DisableEntry();
            }

            allRestored &= DisableAndDisposePatch(ref compByNodeIDAPatch);
            allRestored &= DisableAndDisposePatch(ref compByNodeIDBPatch);
            allRestored &= DisableAndDisposePatch(ref textResizePatch);

            var drained = allRestored && WaitForInFlightDrain();
            Thread.Sleep(GRACE_WAIT_MS);

            if (addonByIDPatch is not null)
            {
                drained &= addonByIDPatch.RestorePadding();
                addonByIDPatch = null;
            }

            if (compObjByIDPatch is not null)
            {
                drained &= compObjByIDPatch.RestorePadding();
                compObjByIDPatch = null;
            }

            if (drained)
            {
                NativeMemoryHelper.Free(codeMem);
                NativeMemoryHelper.Free(dataMem);
                NativeMemoryHelper.Free(stateMem);
            }
            else
            {
                // Intentionally retain pages if any patch failed to restore or threads remain in-flight to prevent process crash.
                DalamudServices.PluginLog.Warning(
                    "[PerformanceOptimization] Retained native stub pages on unload because restore/drain did not fully complete.");
            }

            codeMem  = nint.Zero;
            dataMem  = nint.Zero;
            stateMem = nint.Zero;
            state    = null;
        }

        private void Initialize(uint mainThreadID)
        {
            if (!layout.IsWakeReady && !layout.IsSpinReady && !layout.IsRenderReady &&
                !layout.IsFontDirectReady && !layout.IsFontFlatCacheReady &&
                !layout.IsFontKerningReady && !layout.IsAddonByIDReady && !layout.IsAddonByNameReady &&
                !layout.IsNodeByIDReady && !layout.IsSetTextResizeReady)
            {
                return;
            }

            stateMem = NativeMemoryHelper.AllocateReadWrite(STATE_PAGE_SIZE);
            var loopArrayBytes    = (nuint)(RENDER_ARRAY_CAPACITY * sizeof(nint));
            var fontTableBytes    = (nuint)((FONT_TABLE_SLOTS + 2) * FONT_SLOT_SIZE);
            var kerningTableBytes = (nuint)((KERNING_TABLE_SLOTS + 2) * KERNING_SLOT_SIZE);
            var addonIDHintBytes  = (nuint)(ADDON_ID_HINT_SLOTS * sizeof(ushort));
            var nodeHintBytes     = (nuint)(NODE_HINT_TABLE_SLOTS * NODE_HINT_SLOT_SIZE);
            var textResizeBytes   = (nuint)(TEXT_RESIZE_SLOTS * TEXT_RESIZE_SLOT_SIZE);
            var totalDataBytes    = loopArrayBytes * 2 + fontTableBytes + FNV_PREFIX_BYTES + kerningTableBytes + addonIDHintBytes + nodeHintBytes + textResizeBytes;
            dataMem = NativeMemoryHelper.AllocateReadWrite(totalDataBytes);
            codeMem = NativeMemoryHelper.AllocateNearReadWrite(
                layout.ModuleBase,
                layout.ModuleBase + layout.ModuleSize,
                CODE_PAGE_SIZE,
                out var isNear);

            if (stateMem == nint.Zero || dataMem == nint.Zero || codeMem == nint.Zero || !isNear)
            {
                if (!isNear && codeMem != nint.Zero)
                {
                    DalamudServices.PluginLog.Warning(
                        "[PerformanceOptimization] Could not allocate executable page within +-2GiB of ffxiv_dx11.exe; native patches disabled.");
                }

                NativeMemoryHelper.Free(codeMem);
                NativeMemoryHelper.Free(dataMem);
                NativeMemoryHelper.Free(stateMem);
                codeMem = dataMem = stateMem = nint.Zero;
                return;
            }

            var fontTablePtr    = dataMem + (nint)(loopArrayBytes * 2);
            var fontPrefixPtr   = fontTablePtr + (nint)fontTableBytes;
            var kerningTablePtr = fontPrefixPtr + FNV_PREFIX_BYTES;
            var addonIDHintPtr  = kerningTablePtr + (nint)kerningTableBytes;
            var nodeHintPtr     = addonIDHintPtr + (nint)addonIDHintBytes;
            var textResizePtr   = nodeHintPtr + (nint)nodeHintBytes;
            FillFontHashPrefixTable(fontPrefixPtr);

            state = (NativeEngineState*)stateMem;
            state->MainThreadID       = mainThreadID;
            state->WakeMaxActive      = DefaultMaxActiveWorkers;
            state->SpinIters          = DEFAULT_WORKER_SPIN_ITERATIONS;
            state->RenderFilterFlags  = DEFAULT_RENDER_FILTER_FLAGS;
            state->SetEventFn         = layout.SetEventAddress;
            state->QueueReadIdxPtr    = layout.QueueReadIdxAddress;
            state->QueueWriteIdxPtr   = layout.QueueWriteIdxAddress;
            state->QueueSlotsBase     = layout.QueueSlotsBaseAddress;
            state->BarrierTargetFn    = layout.BarrierTargetAddress;

            state->RenderDirty        = 1;
            state->RenderListHeadPtr  = layout.RenderListHeadAddress;
            state->Loop1ArrayPtr      = dataMem;
            state->Loop1Capacity      = RENDER_ARRAY_CAPACITY;
            state->Loop2ArrayPtr      = dataMem + (nint)loopArrayBytes;
            state->Loop2Capacity      = RENDER_ARRAY_CAPACITY;
            state->TexLoop1Fn         = layout.TexLoop1Address;
            state->TexLoop2Fn         = layout.TexLoop2Address;
            state->Buf1ALoop1Fn       = layout.Buf1ALoop1Address;
            state->Buf1ALoop2Fn       = layout.Buf1ALoop2Address;
            state->Buf1BLoop1Fn       = layout.Buf1BLoop1Address;
            state->Buf1BLoop2Fn       = layout.Buf1BLoop2Address;
            state->Buf2Loop1Fn        = layout.Buf2Loop1Address;
            state->Buf2Loop2Fn        = layout.Buf2Loop2Address;
            state->CBufLoop1Fn        = layout.CBufLoop1Address;

            state->FontGeneration     = 1;
            state->FontTablePtr       = fontTablePtr;
            state->FontPrefixTablePtr = layout.IsFontDirectReady ? fontPrefixPtr : nint.Zero;
            state->FontGlyphTargetFn  = layout.FontGlyphTargetAddress;
            state->KerningTablePtr          = kerningTablePtr;
            state->AddonIDHintPtr           = addonIDHintPtr;
            state->NodeHintTablePtr         = nodeHintPtr;
            state->TextResizeTablePtr       = textResizePtr;
            state->TextResizeTargetFn       = layout.SetTextResizeTargetAddress;
            state->TextResizeGlobalScalePtr = layout.SetTextGlobalScaleAddress;

            var emitter = new X64Emitter();

            var wakeStubOff        = -1;
            var spinStubOff        = -1;
            var barrierStubOff     = -1;
            var renderRebuildOff   = -1;
            var renderLoop1AOff    = -1;
            var renderLoop1BOff    = -1;
            var renderLoop2Off     = -1;
            var renderUnregOff     = -1;
            var fontEmplaceOff     = -1;
            var fontDestroyOff     = -1;
            var fontGlyphOff       = -1;
            var kerningStubOff     = -1;
            var addonByIDStubOff   = -1;
            var addonByNameAOff    = -1;
            var addonByNameBOff    = -1;
            var nodeByIDOff        = -1;
            var textNodeByIDOff    = -1;
            var imageNodeByIDOff   = -1;
            var compObjByIDOff     = -1;
            var compByNodeIDAOff   = -1;
            var compByNodeIDBOff   = -1;
            var textResizeStubOff  = -1;

            if (layout.IsWakeReady)
            {
                emitter.Align16();
                var wakeOrigOff = emitter.Position;
                // First instruction at 0x610B0 is 5 bytes (mov [rsp+8], rbx), position-independent.
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.WakeAddress, 5));
                emitter.JmpAbs(layout.WakeAddress + 5);

                emitter.Align16();
                wakeStubOff = emitter.Position;
                EmitWakeThrottleStub(emitter, stateMem, codeMem + wakeOrigOff);
            }

            if (layout.IsSpinReady)
            {
                emitter.Align16();
                spinStubOff = emitter.Position;
                EmitWorkerSpinStub(emitter, stateMem, layout.WorkerWaitAddress);
            }

            if (layout.IsBarrierReady)
            {
                emitter.Align16();
                barrierStubOff = emitter.Position;
                EmitBarrierReleaseStub(emitter, stateMem);
            }

            if (layout.IsRenderReady)
            {
                emitter.Align16();
                var rebuildLabel = emitter.DefineLabel();
                emitter.Bind(rebuildLabel);
                renderRebuildOff = emitter.Position;
                EmitRenderRebuildRoutine(emitter);

                emitter.Align16();
                var deltaLabel = emitter.DefineLabel();
                emitter.Bind(deltaLabel);
                EmitRenderDeltaRoutine(emitter);

                emitter.Align16();
                renderLoop1AOff = emitter.Position;
                EmitRenderLoopStub(emitter, stateMem, rebuildLabel, deltaLabel, slotOffset: 0x10, returnAddr: layout.RenderLoop1AAddress + 30);

                emitter.Align16();
                renderLoop1BOff = emitter.Position;
                EmitRenderLoopStub(emitter, stateMem, rebuildLabel, deltaLabel, slotOffset: 0x10, returnAddr: layout.RenderLoop1BAddress + 38);

                emitter.Align16();
                renderLoop2Off = emitter.Position;
                EmitRenderLoopStub(emitter, stateMem, rebuildLabel, deltaLabel, slotOffset: 0x08, returnAddr: layout.RenderLoop2Address + 32);

                emitter.Align16();
                renderUnregOff = emitter.Position;
                EmitRenderUnregExitStub(emitter, stateMem, layout.RenderListLockAddress, layout.RenderUnregExitAddress + 7);
            }

            if (layout.IsFontDirectReady || layout.IsFontFlatCacheReady)
            {
                emitter.Align16();
                var fontOrigOff = emitter.Position;
                // First instruction at 0x6E8A60 is 5 bytes (mov [rsp+10h], rbx), position-independent.
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.FontMapEmplaceAddress, 5));
                emitter.JmpAbs(layout.FontMapEmplaceAddress + 5);
                state->FontOrigTrampoline = codeMem + fontOrigOff;

                emitter.Align16();
                fontEmplaceOff = emitter.Position;
                EmitFontFastPathStub(emitter, stateMem);

                if (layout.IsFontFlatCacheReady)
                {
                    emitter.Align16();
                    fontDestroyOff = emitter.Position;
                    EmitFontDestroyStub(emitter, stateMem, layout.FontMapDestroyAddress);
                }

                if (layout.IsFontGlyphDirectReady)
                {
                    emitter.Align16();
                    fontGlyphOff = emitter.Position;
                    EmitFontGlyphLookupStub(emitter, stateMem);
                }
            }

            if (layout.IsFontKerningReady)
            {
                emitter.Align16();
                var kerningOrigOff = emitter.Position;
                // First instruction at 0x64F150 is 5 bytes (mov [rsp+8], rbx), position-independent.
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.FontKerningAddress, 5));
                emitter.JmpAbs(layout.FontKerningAddress + 5);
                state->KerningOrigTrampoline = codeMem + kerningOrigOff;

                emitter.Align16();
                kerningStubOff = emitter.Position;
                EmitFontKerningStub(emitter, stateMem);
            }

            if (layout.IsAddonByIDReady)
            {
                emitter.Align16();
                var addonByIDOrigOff = emitter.Position;
                // First instruction at 0x67D860 is 4 bytes (movzx r9d, dx), position-independent; hotpatched via EB F9 -> [entry - 5].
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.AddonByIDAddress, 4));
                emitter.JmpAbs(layout.AddonByIDAddress + 4);
                state->AddonByIDOrigTrampoline = codeMem + addonByIDOrigOff;

                emitter.Align16();
                addonByIDStubOff = emitter.Position;
                EmitAddonByIDStub(emitter, stateMem);
            }

            if (layout.IsAddonByNameReady)
            {
                emitter.Align16();
                var addonByNameAOrigOff = emitter.Position;
                // First instruction at 0x67D8C0 is 5 bytes (mov [rsp+8], rbx), position-independent.
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.AddonByNameAAddress, 5));
                emitter.JmpAbs(layout.AddonByNameAAddress + 5);
                state->AddonByNameAOrigTrampoline = codeMem + addonByNameAOrigOff;

                emitter.Align16();
                addonByNameAOff = emitter.Position;
                EmitAddonByNameStub(emitter, stateMem, OFF_ADDON_BY_NAME_A_TRAMPOLINE);

                if (layout.AddonByNameBAddress != nint.Zero)
                {
                    emitter.Align16();
                    var addonByNameBOrigOff = emitter.Position;
                    emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.AddonByNameBAddress, 5));
                    emitter.JmpAbs(layout.AddonByNameBAddress + 5);
                    state->AddonByNameBOrigTrampoline = codeMem + addonByNameBOrigOff;

                    emitter.Align16();
                    addonByNameBOff = emitter.Position;
                    EmitAddonByNameStub(emitter, stateMem, OFF_ADDON_BY_NAME_B_TRAMPOLINE);
                }
            }

            if (layout.NodeByIDAddress != nint.Zero)
            {
                emitter.Align16();
                var origOff = emitter.Position;
                // First instruction at 0x673940 is 7 bytes (test byte ptr [rcx+0AEh], 1) at qword offset 0.
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.NodeByIDAddress, 7));
                emitter.JmpAbs(layout.NodeByIDAddress + 7);
                state->NodeByIDOrigTrampoline = codeMem + origOff;

                emitter.Align16();
                nodeByIDOff = emitter.Position;
                EmitNodeByIDStub(emitter, stateMem, NodeFilterKind.Any, OFF_NODE_BY_ID_ORIG_TRAMPOLINE);
            }

            if (layout.TextNodeByIDAddress != nint.Zero)
            {
                emitter.Align16();
                var origOff = emitter.Position;
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.TextNodeByIDAddress, 7));
                emitter.JmpAbs(layout.TextNodeByIDAddress + 7);
                state->TextNodeByIDOrigTrampoline = codeMem + origOff;

                emitter.Align16();
                textNodeByIDOff = emitter.Position;
                EmitNodeByIDStub(emitter, stateMem, NodeFilterKind.Text, OFF_TEXT_NODE_BY_ID_ORIG_TRAMPOLINE);
            }

            if (layout.ImageNodeByIDAddress != nint.Zero)
            {
                emitter.Align16();
                var origOff = emitter.Position;
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.ImageNodeByIDAddress, 7));
                emitter.JmpAbs(layout.ImageNodeByIDAddress + 7);
                state->ImageNodeByIDOrigTrampoline = codeMem + origOff;

                emitter.Align16();
                imageNodeByIDOff = emitter.Position;
                EmitNodeByIDStub(emitter, stateMem, NodeFilterKind.Image, OFF_IMAGE_NODE_BY_ID_TRAMPOLINE);
            }

            if (layout.CompObjByIDAddress != nint.Zero)
            {
                emitter.Align16();
                var origOff = emitter.Position;
                // First instruction at 0x673A60 is 4 bytes (sub rsp, 8), hotpatched via EB F9 -> [entry - 5].
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.CompObjByIDAddress, 4));
                emitter.JmpAbs(layout.CompObjByIDAddress + 4);
                state->CompObjByIDOrigTrampoline = codeMem + origOff;

                emitter.Align16();
                compObjByIDOff = emitter.Position;
                EmitNodeByIDStub(emitter, stateMem, NodeFilterKind.ComponentObject, OFF_COMP_OBJ_BY_ID_ORIG_TRAMPOLINE);
            }

            if (layout.CompByNodeIDAAddress != nint.Zero)
            {
                emitter.Align16();
                var origOff = emitter.Position;
                emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.CompByNodeIDAAddress, 7));
                emitter.JmpAbs(layout.CompByNodeIDAAddress + 7);
                state->CompByNodeIDAOrigTrampoline = codeMem + origOff;

                emitter.Align16();
                compByNodeIDAOff = emitter.Position;
                EmitNodeByIDStub(emitter, stateMem, NodeFilterKind.InteractiveComponent, OFF_COMP_BY_NODE_ID_A_TRAMPOLINE);

                if (layout.CompByNodeIDBAddress != nint.Zero)
                {
                    emitter.Align16();
                    var origBOff = emitter.Position;
                    emitter.EmitRaw(new ReadOnlySpan<byte>((void*)layout.CompByNodeIDBAddress, 7));
                    emitter.JmpAbs(layout.CompByNodeIDBAddress + 7);
                    state->CompByNodeIDBOrigTrampoline = codeMem + origBOff;

                    emitter.Align16();
                    compByNodeIDBOff = emitter.Position;
                    EmitNodeByIDStub(emitter, stateMem, NodeFilterKind.InteractiveComponent, OFF_COMP_BY_NODE_ID_B_TRAMPOLINE);
                }
            }

            if (layout.IsSetTextResizeReady)
            {
                emitter.Align16();
                textResizeStubOff = emitter.Position;
                EmitSetTextResizeStub(emitter, stateMem);
            }

            var codeBytes = emitter.Build();
            if ((nuint)codeBytes.Length > CODE_PAGE_SIZE)
            {
                DalamudServices.PluginLog.Error(
                    $"[PerformanceOptimization] Generated native stub size {codeBytes.Length} exceeds code page capacity.");
                return;
            }

            Marshal.Copy(codeBytes, 0, codeMem, codeBytes.Length);
            if (!NativeMemoryHelper.SealExecuteRead(codeMem, CODE_PAGE_SIZE))
            {
                DalamudServices.PluginLog.Error("[PerformanceOptimization] Failed to seal executable code page (PAGE_EXECUTE_READ).");
                return;
            }

            if (wakeStubOff >= 0)
            {
                wakePatch = CreateRel32JumpPatch(layout.WakeAddress, codeMem + wakeStubOff, requireAtomicQword: true);
                wakeReady = wakePatch is { IsValid: true };
            }

            if (spinStubOff >= 0)
            {
                spinPatch = CreateRel32JumpPatch(layout.WorkerWaitAddress, codeMem + spinStubOff, requireAtomicQword: true);
                spinReady = spinPatch is { IsValid: true };
            }

            if (barrierStubOff >= 0 &&
                NativeMemoryHelper.TryBuildRel32Disp(layout.BarrierCallAddress, codeMem + barrierStubOff, out var dispBytes))
            {
                var origDisp = new ReadOnlySpan<byte>((void*)(layout.BarrierCallAddress + 1), 4).ToArray();
                barrierPatch = new AtomicCodePatch(layout.BarrierCallAddress + 1, origDisp, dispBytes, requireAtomicQword: true);
                barrierReady = barrierPatch.IsValid;
            }

            if (renderRebuildOff >= 0)
            {
                renderLoop1APatch = CreateRel32JumpPatch(layout.RenderLoop1AAddress, codeMem + renderLoop1AOff, requireAtomicQword: true);
                // Loop1B at +0x226F0C starts at qword offset 4; installed/removed exclusively under RenderListLockAddress.
                renderLoop1BPatch = CreateRel32JumpPatch(layout.RenderLoop1BAddress, codeMem + renderLoop1BOff, requireAtomicQword: false);
                renderLoop2Patch  = CreateRel32JumpPatch(layout.RenderLoop2Address, codeMem + renderLoop2Off, requireAtomicQword: true);
                renderUnregPatch  = CreateRel32JumpPatch(layout.RenderUnregExitAddress, codeMem + renderUnregOff, requireAtomicQword: true);
                renderReady =
                    renderLoop1APatch is { IsValid: true } &&
                    renderLoop1BPatch is { IsValid: true } &&
                    renderLoop2Patch is { IsValid: true } &&
                    renderUnregPatch is { IsValid: true };
            }

            if (fontEmplaceOff >= 0)
            {
                fontEmplacePatch = CreateRel32JumpPatch(layout.FontMapEmplaceAddress, codeMem + fontEmplaceOff, requireAtomicQword: true);
                if (fontDestroyOff >= 0 &&
                    NativeMemoryHelper.TryBuildRel32Jump(layout.FontMapDestroyAddress, codeMem + fontDestroyOff, out var jmp5))
                {
                    // 0x6E9F70 first two instructions are 6 bytes (push rdi; sub rsp, 20h) at qword offset 0 -> single-qword atomic CAS.
                    var patched6 = new byte[6];
                    jmp5.CopyTo(patched6, 0);
                    patched6[5] = 0x90;
                    var orig6 = new ReadOnlySpan<byte>((void*)layout.FontMapDestroyAddress, 6).ToArray();
                    fontDestroyPatch = new AtomicCodePatch(layout.FontMapDestroyAddress, orig6, patched6, requireAtomicQword: true);
                }

                fontDirectReady = layout.IsFontDirectReady && fontEmplacePatch is { IsValid: true };
                fontFlatReady   = layout.IsFontFlatCacheReady && fontEmplacePatch is { IsValid: true } && fontDestroyPatch is { IsValid: true };

                if (fontFlatReady && fontGlyphOff >= 0 &&
                    NativeMemoryHelper.TryBuildRel32Disp(layout.FontGlyphCallAddress, codeMem + fontGlyphOff, out var glyphDispBytes))
                {
                    var origGlyphDisp = new ReadOnlySpan<byte>((void*)(layout.FontGlyphCallAddress + 1), 4).ToArray();
                    fontGlyphPatch = new AtomicCodePatch(layout.FontGlyphCallAddress + 1, origGlyphDisp, glyphDispBytes, requireAtomicQword: true);
                    fontGlyphReady = fontGlyphPatch.IsValid;
                }
            }

            if (kerningStubOff >= 0)
            {
                kerningPatch = CreateRel32JumpPatch(layout.FontKerningAddress, codeMem + kerningStubOff, requireAtomicQword: true);
                kerningReady = kerningPatch is { IsValid: true };
            }

            if (addonByIDStubOff >= 0)
            {
                addonByIDPatch = new HotpatchJumpPatch(layout.AddonByIDAddress, codeMem + addonByIDStubOff);
                addonByIDReady = addonByIDPatch.IsValid;
            }

            if (addonByNameAOff >= 0)
            {
                addonByNameAPatch = CreateRel32JumpPatch(layout.AddonByNameAAddress, codeMem + addonByNameAOff, requireAtomicQword: true);
                if (addonByNameBOff >= 0 && layout.AddonByNameBAddress != nint.Zero)
                {
                    addonByNameBPatch = CreateRel32JumpPatch(layout.AddonByNameBAddress, codeMem + addonByNameBOff, requireAtomicQword: true);
                }

                addonByNameReady =
                    addonByNameAPatch is { IsValid: true } &&
                    (layout.AddonByNameBAddress == nint.Zero || addonByNameBPatch is { IsValid: true });
            }

            if (nodeByIDOff >= 0)
            {
                nodeByIDPatch = CreateRel32Jump7Patch(layout.NodeByIDAddress, codeMem + nodeByIDOff);
            }

            if (textNodeByIDOff >= 0)
            {
                textNodeByIDPatch = CreateRel32Jump7Patch(layout.TextNodeByIDAddress, codeMem + textNodeByIDOff);
            }

            if (imageNodeByIDOff >= 0)
            {
                imageNodeByIDPatch = CreateRel32Jump7Patch(layout.ImageNodeByIDAddress, codeMem + imageNodeByIDOff);
            }

            if (compObjByIDOff >= 0)
            {
                compObjByIDPatch = new HotpatchJumpPatch(layout.CompObjByIDAddress, codeMem + compObjByIDOff);
            }

            if (compByNodeIDAOff >= 0)
            {
                compByNodeIDAPatch = CreateRel32Jump7Patch(layout.CompByNodeIDAAddress, codeMem + compByNodeIDAOff);
                if (compByNodeIDBOff >= 0 && layout.CompByNodeIDBAddress != nint.Zero)
                {
                    compByNodeIDBPatch = CreateRel32Jump7Patch(layout.CompByNodeIDBAddress, codeMem + compByNodeIDBOff);
                }
            }

            nodeByIDReady =
                nodeByIDPatch is { IsValid: true } ||
                textNodeByIDPatch is { IsValid: true } ||
                imageNodeByIDPatch is { IsValid: true } ||
                compObjByIDPatch is { IsValid: true } ||
                compByNodeIDAPatch is { IsValid: true };

            if (textResizeStubOff >= 0 &&
                NativeMemoryHelper.TryBuildRel32Disp(layout.SetTextResizeCallAddress, codeMem + textResizeStubOff, out var resizeDispBytes))
            {
                // 0x6610B2 is E8 rel32 (qword offset 2); its 4-byte disp32 at +1 sits at qword offset 3..6 -> single-qword atomic CAS.
                var origResizeDisp = new ReadOnlySpan<byte>((void*)(layout.SetTextResizeCallAddress + 1), 4).ToArray();
                textResizePatch = new AtomicCodePatch(layout.SetTextResizeCallAddress + 1, origResizeDisp, resizeDispBytes, requireAtomicQword: true);
                textResizeReady = textResizePatch.IsValid;
            }

            EnableAll();
        }

        private static AtomicCodePatch? CreateRel32Jump7Patch(nint site, nint stub)
        {
            if (((long)site & 7L) != 0L || !NativeMemoryHelper.TryBuildRel32Jump(site, stub, out var jmp5))
            {
                return null;
            }

            var patched7 = new byte[7];
            jmp5.CopyTo(patched7, 0);
            patched7[5] = 0x90;
            patched7[6] = 0x90;
            var orig7 = new ReadOnlySpan<byte>((void*)site, 7).ToArray();
            return new AtomicCodePatch(site, orig7, patched7, requireAtomicQword: true);
        }

        private static AtomicCodePatch? CreateRel32JumpPatch(nint site, nint stub, bool requireAtomicQword)
        {
            if (!NativeMemoryHelper.TryBuildRel32Jump(site, stub, out var jmpBytes))
            {
                return null;
            }

            var origBytes = new ReadOnlySpan<byte>((void*)site, 5).ToArray();
            return new AtomicCodePatch(site, origBytes, jmpBytes, requireAtomicQword);
        }

        private static void EnableAtomicPatch(ref int flag, bool ready, AtomicCodePatch? patch)
        {
            if (!ready || patch is null)
            {
                Volatile.Write(ref flag, 0);
                return;
            }

            Volatile.Write(ref flag, 1);
            if (!patch.Enable())
            {
                Volatile.Write(ref flag, 0);
            }
        }

        private void EnableSpinAndBarrier()
        {
            if (state == null || !spinReady)
            {
                return;
            }

            Volatile.Write(ref state->ForceExitSpin, 0);
            if (barrierReady && barrierPatch is not null)
            {
                barrierPatch.Enable();
            }

            Volatile.Write(ref state->SpinEnabled, 1);
            if (spinPatch is null || !spinPatch.Enable())
            {
                Volatile.Write(ref state->SpinEnabled, 0);
                barrierPatch?.Disable();
            }
        }

        private void EnableRenderPatches()
        {
            if (state == null || layout.RenderListLockAddress == nint.Zero)
            {
                return;
            }

            if (!renderReady)
            {
                Volatile.Write(ref state->RenderEnabled, 0);
                return;
            }

            NativeMemoryHelper.EnterCriticalSection(layout.RenderListLockAddress);
            try
            {
                Volatile.Write(ref state->RenderFilterFlags, DEFAULT_RENDER_FILTER_FLAGS);
                Volatile.Write(ref state->RenderDirty, 1);
                Volatile.Write(ref state->RenderEnabled, 1);
                var ok =
                    renderUnregPatch!.Enable() &&
                    renderLoop1APatch!.Enable() &&
                    renderLoop1BPatch!.Enable() &&
                    renderLoop2Patch!.Enable();
                if (!ok)
                {
                    Volatile.Write(ref state->RenderEnabled, 0);
                    renderLoop2Patch!.Disable();
                    renderLoop1BPatch!.Disable();
                    renderLoop1APatch!.Disable();
                    renderUnregPatch!.Disable();
                }
            }
            finally
            {
                NativeMemoryHelper.LeaveCriticalSection(layout.RenderListLockAddress);
            }
        }

        private void EnableFontPatches()
        {
            if (state == null)
            {
                return;
            }

            if (!fontDirectReady && !fontFlatReady)
            {
                Volatile.Write(ref state->FontMode, FONT_MODE_OFF);
                fontEmplacePatch?.Disable();
                fontDestroyPatch?.Disable();
                return;
            }

            var targetMode = fontFlatReady ? FONT_MODE_FLAT_CACHE : FONT_MODE_DIRECT_BUCKET;

            if (targetMode == FONT_MODE_FLAT_CACHE)
            {
                Interlocked.Increment(ref state->FontGeneration);
                if (fontDestroyPatch is null || !fontDestroyPatch.Enable())
                {
                    if (!fontDirectReady)
                    {
                        Volatile.Write(ref state->FontMode, FONT_MODE_OFF);
                        fontEmplacePatch?.Disable();
                        return;
                    }

                    targetMode = FONT_MODE_DIRECT_BUCKET;
                }
            }

            Volatile.Write(ref state->FontMode, targetMode);
            if (targetMode != FONT_MODE_FLAT_CACHE)
            {
                fontDestroyPatch?.Disable();
            }

            if (fontEmplacePatch is null || !fontEmplacePatch.Enable())
            {
                Volatile.Write(ref state->FontMode, FONT_MODE_OFF);
                fontDestroyPatch?.Disable();
                fontGlyphPatch?.Disable();
                return;
            }

            if (targetMode == FONT_MODE_FLAT_CACHE && fontGlyphReady && fontGlyphPatch is not null)
            {
                fontGlyphPatch.Enable();
            }
            else
            {
                fontGlyphPatch?.Disable();
            }
        }

        private void EnableKerningPatches()
        {
            if (state == null || !kerningReady || kerningPatch is null)
            {
                if (state != null)
                {
                    Volatile.Write(ref state->KerningCacheEnabled, 0);
                    Volatile.Write(ref state->KerningEnabled, 0);
                }

                return;
            }

            // Tier-2 flat cache shares FontGeneration invalidation from fontDestroyPatch; Tier-1 sorted bounds check needs no invalidation.
            var cacheOk = fontDestroyPatch is { IsEnabled: true } ? 1 : 0;
            Volatile.Write(ref state->KerningCacheEnabled, cacheOk);
            Volatile.Write(ref state->KerningEnabled, 1);
            if (!kerningPatch.Enable())
            {
                Volatile.Write(ref state->KerningCacheEnabled, 0);
                Volatile.Write(ref state->KerningEnabled, 0);
            }
        }

        private void EnableAddonPatches()
        {
            if (state == null || (!addonByIDReady && !addonByNameReady))
            {
                if (state != null)
                {
                    Volatile.Write(ref state->AddonEnabled, 0);
                }

                return;
            }

            Volatile.Write(ref state->AddonEnabled, 1);
            var anyActive = false;

            if (addonByIDReady && addonByIDPatch is not null)
            {
                anyActive |= addonByIDPatch.Enable();
            }

            if (addonByNameReady && addonByNameAPatch is not null && addonByNameAPatch.Enable())
            {
                anyActive = true;
                if (addonByNameBPatch is not null && !addonByNameBPatch.Enable())
                {
                    addonByNameAPatch.Disable();
                    anyActive = addonByIDPatch is { IsEnabled: true };
                }
            }

            if (!anyActive)
            {
                Volatile.Write(ref state->AddonEnabled, 0);
            }
        }

        private void EnableNodeByIDPatches()
        {
            if (state == null || !nodeByIDReady)
            {
                if (state != null)
                {
                    Volatile.Write(ref state->NodeByIDEnabled, 0);
                }

                return;
            }

            Volatile.Write(ref state->NodeByIDEnabled, 1);
            var anyActive = false;

            if (nodeByIDPatch is { IsValid: true })
            {
                anyActive |= nodeByIDPatch.Enable();
            }

            if (textNodeByIDPatch is { IsValid: true })
            {
                anyActive |= textNodeByIDPatch.Enable();
            }

            if (imageNodeByIDPatch is { IsValid: true })
            {
                anyActive |= imageNodeByIDPatch.Enable();
            }

            if (compObjByIDPatch is { IsValid: true })
            {
                anyActive |= compObjByIDPatch.Enable();
            }

            if (compByNodeIDAPatch is { IsValid: true } && compByNodeIDAPatch.Enable())
            {
                if (compByNodeIDBPatch is { IsValid: true } && !compByNodeIDBPatch.Enable())
                {
                    compByNodeIDAPatch.Disable();
                }
                else
                {
                    anyActive = true;
                }
            }

            if (!anyActive)
            {
                Volatile.Write(ref state->NodeByIDEnabled, 0);
            }
        }

        private static bool DisableAndDisposePatch(ref AtomicCodePatch? patch)
        {
            if (patch is null)
            {
                return true;
            }

            var ok = patch.Disable();
            patch.Dispose();
            patch = null;
            return ok;
        }

        private bool WaitForInFlightDrain()
        {
            if (state == null)
            {
                return true;
            }

            var deadline = Environment.TickCount64 + DRAIN_TIMEOUT_MS;
            while (true)
            {
                var active =
                    Volatile.Read(ref state->WakeInFlight) +
                    Volatile.Read(ref state->SpinInFlight) +
                    Volatile.Read(ref state->BarrierInFlight) +
                    Volatile.Read(ref state->RenderInFlight) +
                    Volatile.Read(ref state->FontInFlight) +
                    Volatile.Read(ref state->FontDestroyInFlight) +
                    Volatile.Read(ref state->KerningInFlight) +
                    Volatile.Read(ref state->AddonByNameInFlight);

                if (active <= 0)
                {
                    return true;
                }

                if (Environment.TickCount64 >= deadline)
                {
                    return false;
                }

                Thread.Sleep(5);
            }
        }

        // 1A: ThreadPool wake throttle (replaces sub_1400610B0).
        // Always resets ForceExitSpin = 0 so workers resume spinning for the new batch.
        internal static void EmitWakeThrottleStub(X64Emitter e, nint statePtr, nint origTrampoline)
        {
            var lblFallback   = e.DefineLabel();
            var lblDone       = e.DefineLabel();
            var lblCapReady   = e.DefineLabel();
            var lblUseCap     = e.DefineLabel();
            var lblPass1Loop  = e.DefineLabel();
            var lblPass1Next  = e.DefineLabel();
            var lblPass1Spend = e.DefineLabel();
            var lblPass2Loop  = e.DefineLabel();
            var lblPass2Next  = e.DefineLabel();
            var lblPass2Spend = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.Store32Imm(Reg64.R10, OFF_FORCE_EXIT_SPIN, 0);
            e.Cmp32MemImm(Reg64.R10, OFF_WAKE_ENABLED, 0);
            e.Jcc(CondCode.E, lblFallback);

            e.LockInc64Mem(Reg64.R10, OFF_WAKE_IN_FLIGHT);
            e.LockInc64Mem(Reg64.R10, OFF_WAKE_CALL_COUNT);

            // Save 7 callee-saved regs (56B) + 8B return addr = 64B (16B aligned); sub rsp, 0x20 for shadow space.
            e.Push(Reg64.Rbx);
            e.Push(Reg64.Rdi);
            e.Push(Reg64.Rsi);
            e.Push(Reg64.R12);
            e.Push(Reg64.R13);
            e.Push(Reg64.R14);
            e.Push(Reg64.R15);
            e.SubImm64(Reg64.Rsp, 0x20);

            e.Mov64(Reg64.R12, Reg64.R10);        // r12 = statePtr
            e.Mov64(Reg64.Rdi, Reg64.Rcx);        // rdi = ThreadPool*
            e.Load32(Reg64.R13, Reg64.Rdi, 0x10); // r13d = workerCount
            e.Test32(Reg64.R13, Reg64.R13);
            e.Jcc(CondCode.E, lblDone);

            // r14d = cap = clamp(WakeMaxActive, 1, workerCount)
            e.Load32(Reg64.R14, Reg64.R12, OFF_WAKE_MAX_ACTIVE);
            e.Cmp32Imm(Reg64.R14, 1);
            var lblCapMinOk = e.DefineLabel();
            e.Jcc(CondCode.Ge, lblCapMinOk);
            e.MovImm32(Reg64.R14, 1);
            e.Bind(lblCapMinOk);
            e.Cmp32(Reg64.R14, Reg64.R13);
            var lblCapMaxOk = e.DefineLabel();
            e.Jcc(CondCode.Le, lblCapMaxOk);
            e.Mov32(Reg64.R14, Reg64.R13);
            e.Bind(lblCapMaxOk);

            // Peek queue depth and head slot[+0x40] (non-zero => parallel batch descriptor).
            e.Load64(Reg64.Rax, Reg64.R12, OFF_QUEUE_READ_IDX_PTR);
            e.Load32(Reg64.Rcx, Reg64.Rax, 0);
            e.Load64(Reg64.Rdx, Reg64.R12, OFF_QUEUE_WRITE_IDX_PTR);
            e.Load32(Reg64.Rdx, Reg64.Rdx, 0);
            e.Sub32(Reg64.Rdx, Reg64.Rcx);
            e.And32Imm(Reg64.Rdx, 0x7F);

            e.Test32(Reg64.Rdx, Reg64.Rdx);
            var lblHasPending = e.DefineLabel();
            e.Jcc(CondCode.Ne, lblHasPending);
            e.MovImm32(Reg64.R15, 1);
            e.Jmp(lblCapReady);

            e.Bind(lblHasPending);
            e.And32Imm(Reg64.Rcx, 0x7F);
            e.Imul32Imm(Reg64.Rcx, Reg64.Rcx, 152);
            e.Load64(Reg64.R8, Reg64.R12, OFF_QUEUE_SLOTS_BASE);
            e.Add64(Reg64.R8, Reg64.Rcx);
            e.Load64(Reg64.Rax, Reg64.R8, 0x40);
            e.Test64(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.Ne, lblUseCap);

            e.Mov32(Reg64.R15, Reg64.Rdx);
            e.Cmp32(Reg64.R15, Reg64.R14);
            e.Jcc(CondCode.Le, lblCapReady);

            e.Bind(lblUseCap);
            e.Mov32(Reg64.R15, Reg64.R14);

            e.Bind(lblCapReady);
            // Pass 1: reuse already-awake/spinning workers (wakeCount >= 1) first to avoid SetEvent.
            e.Xor32(Reg64.Rbx, Reg64.Rbx);
            e.Load64(Reg64.Rsi, Reg64.Rdi, 0x08);

            e.Bind(lblPass1Loop);
            e.Load64Indexed8(Reg64.Rcx, Reg64.Rsi, Reg64.Rbx);
            e.Cmp8MemImm(Reg64.Rcx, 0x35, 0);
            e.Jcc(CondCode.Ne, lblPass1Next);

            e.Load32(Reg64.Rax, Reg64.Rcx, 0x38);
            e.Test32(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.E, lblPass1Next);
            e.Cmp32Imm(Reg64.Rax, 2);
            e.Jcc(CondCode.Ae, lblPass1Spend);

            e.MovImm32(Reg64.Rax, 1);
            e.LockXadd32Mem(Reg64.Rcx, 0x38, Reg64.Rax);
            e.Test32(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.Ne, lblPass1Spend);

            e.LockInc64Mem(Reg64.R12, OFF_WAKE_SET_EVENT_COUNT);
            e.Load64(Reg64.Rcx, Reg64.Rcx, 0x40);
            e.CallMem64(Reg64.R12, OFF_SET_EVENT_FN);

            e.Bind(lblPass1Spend);
            e.Dec32(Reg64.R15);
            e.Jcc(CondCode.E, lblDone);

            e.Bind(lblPass1Next);
            e.Inc32(Reg64.Rbx);
            e.Cmp32(Reg64.Rbx, Reg64.R13);
            e.Jcc(CondCode.B, lblPass1Loop);

            // Pass 2: wake sleeping workers until budget reaches 0.
            e.Xor32(Reg64.Rbx, Reg64.Rbx);

            e.Bind(lblPass2Loop);
            e.Load64Indexed8(Reg64.Rcx, Reg64.Rsi, Reg64.Rbx);
            e.Cmp8MemImm(Reg64.Rcx, 0x35, 0);
            e.Jcc(CondCode.Ne, lblPass2Next);

            e.Xor32(Reg64.Rax, Reg64.Rax);
            e.LockXadd32Mem(Reg64.Rcx, 0x38, Reg64.Rax);
            e.Cmp32Imm(Reg64.Rax, 2);
            e.Jcc(CondCode.Ae, lblPass2Next);

            e.MovImm32(Reg64.Rax, 1);
            e.LockXadd32Mem(Reg64.Rcx, 0x38, Reg64.Rax);
            e.Test32(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.Ne, lblPass2Spend);

            e.LockInc64Mem(Reg64.R12, OFF_WAKE_SET_EVENT_COUNT);
            e.Load64(Reg64.Rcx, Reg64.Rcx, 0x40);
            e.CallMem64(Reg64.R12, OFF_SET_EVENT_FN);

            e.Bind(lblPass2Spend);
            e.Dec32(Reg64.R15);
            e.Jcc(CondCode.E, lblDone);

            e.Bind(lblPass2Next);
            e.Inc32(Reg64.Rbx);
            e.Cmp32(Reg64.Rbx, Reg64.R13);
            e.Jcc(CondCode.B, lblPass2Loop);

            e.Bind(lblDone);
            e.Mov64(Reg64.R10, Reg64.R12);
            e.AddImm64(Reg64.Rsp, 0x20);
            e.Pop(Reg64.R15);
            e.Pop(Reg64.R14);
            e.Pop(Reg64.R13);
            e.Pop(Reg64.R12);
            e.Pop(Reg64.Rsi);
            e.Pop(Reg64.Rdi);
            e.Pop(Reg64.Rbx);
            e.LockDec64Mem(Reg64.R10, OFF_WAKE_IN_FLIGHT);
            e.Xor32(Reg64.Rax, Reg64.Rax);
            e.Ret();

            e.Bind(lblFallback);
            e.JmpAbs(origTrampoline);
        }

        // 1B: Worker short spin before kernel WaitForSingleObject (mid-function 5B patch at 0x60230).
        // Leaves stub completely BEFORE WaitForSingleObject at +0x0F so unload drain never blocks on sleeping workers.
        internal static void EmitWorkerSpinStub(X64Emitter e, nint statePtr, nint workerWaitAddr)
        {
            var lblOrigWait    = e.DefineLabel();
            var lblEnterSpin   = e.DefineLabel();
            var lblSpinLoop    = e.DefineLabel();
            var lblWakeBumpHit = e.DefineLabel();
            var lblSpinHit     = e.DefineLabel();
            var lblGoSleep     = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.LockInc64Mem(Reg64.R10, OFF_SPIN_IN_FLIGHT);

            e.Cmp32MemImm(Reg64.R10, OFF_SPIN_ENABLED, 0);
            e.Jcc(CondCode.E, lblOrigWait);

            e.Load32(Reg64.Rcx, Reg64.R10, OFF_SPIN_ITERS);
            e.Test32(Reg64.Rcx, Reg64.Rcx);
            e.Jcc(CondCode.Le, lblOrigWait);

            // Extra wake tokens (wakeCount > 1) must be consumed via lock xadd -1 (lblOrigWait -> +0x20 without sleeping);
            // skipping the decrement leaves wakeCount stuck at 2 and livelocks WaitAllWorkersIdle.
            e.Cmp32MemImm(Reg64.Rsi, 0x38, 1);
            e.Jcc(CondCode.G, lblOrigWait);

            e.Load64(Reg64.R8, Reg64.R10, OFF_QUEUE_READ_IDX_PTR);
            e.Load64(Reg64.R9, Reg64.R10, OFF_QUEUE_WRITE_IDX_PTR);

            // When barrier release is already signaled and queue is empty, drop straight to sleep without spinning.
            e.Cmp32MemImm(Reg64.R10, OFF_FORCE_EXIT_SPIN, 0);
            e.Jcc(CondCode.E, lblEnterSpin);
            e.Load32(Reg64.Rax, Reg64.R8, 0);
            e.Cmp32Mem(Reg64.Rax, Reg64.R9, 0);
            e.Jcc(CondCode.E, lblOrigWait);

            e.Bind(lblEnterSpin);
            e.LockInc64Mem(Reg64.R10, OFF_SPIN_TOTAL_COUNT);

            e.Bind(lblSpinLoop);
            // Check new work first so a fresh batch automatically clears ForceExitSpin even when 1A is disabled.
            e.Load32(Reg64.Rax, Reg64.R8, 0);
            e.Cmp32Mem(Reg64.Rax, Reg64.R9, 0);
            e.Jcc(CondCode.Ne, lblSpinHit);

            // Mid-spin wakeCount bump (1 -> 2) must consume the extra token before jumping back to the queue loop.
            e.Cmp32MemImm(Reg64.Rsi, 0x38, 1);
            e.Jcc(CondCode.G, lblWakeBumpHit);

            // Exit spin immediately when main thread enters WaitAllWorkersIdle barrier (1C).
            e.Cmp32MemImm(Reg64.R10, OFF_FORCE_EXIT_SPIN, 0);
            e.Jcc(CondCode.Ne, lblOrigWait);

            e.Cmp32MemImm(Reg64.R10, OFF_SPIN_ENABLED, 0);
            e.Jcc(CondCode.E, lblOrigWait);

            e.Cmp8MemImm(Reg64.Rsi, 0x34, 0);
            e.Jcc(CondCode.Ne, lblOrigWait);

            e.Pause();
            e.Dec32(Reg64.Rcx);
            e.Jcc(CondCode.Ne, lblSpinLoop);

            e.Bind(lblOrigWait);
            e.MovImm32(Reg64.Rax, -1);
            e.LockXadd32Mem(Reg64.Rsi, 0x38, Reg64.Rax);
            e.Cmp32Imm(Reg64.Rax, 1);
            e.Sete(Reg64.Rcx);
            e.LockDec64Mem(Reg64.R10, OFF_SPIN_IN_FLIGHT);
            e.And32Imm(Reg64.Rcx, 1);
            e.Test32(Reg64.Rcx, Reg64.Rcx);
            e.Jcc(CondCode.Ne, lblGoSleep);
            e.JmpAbs(workerWaitAddr + 0x20); // 0x60250: queue loop

            e.Bind(lblGoSleep);
            e.JmpAbs(workerWaitAddr + 0x0F); // 0x6023F: original WaitForSingleObject

            e.Bind(lblWakeBumpHit);
            e.MovImm32(Reg64.Rax, -1);
            e.LockXadd32Mem(Reg64.Rsi, 0x38, Reg64.Rax);
            e.Cmp32Imm(Reg64.Rax, 1);
            e.Jcc(CondCode.Ne, lblSpinHit);
            e.LockDec64Mem(Reg64.R10, OFF_SPIN_IN_FLIGHT);
            e.JmpAbs(workerWaitAddr + 0x0F); // 0x6023F: original WaitForSingleObject

            e.Bind(lblSpinHit);
            e.Store32Imm(Reg64.R10, OFF_FORCE_EXIT_SPIN, 0);
            e.LockInc64Mem(Reg64.R10, OFF_SPIN_HIT_COUNT);
            e.LockDec64Mem(Reg64.R10, OFF_SPIN_IN_FLIGHT);
            e.JmpAbs(workerWaitAddr + 0x20); // 0x60250: queue loop
        }

        // 1C: Replaces rel32 target of "call _Thrd_yield" inside sub_140061650 WaitAllWorkersIdle loop.
        // Signals spinning workers to drop wakeCount to 0 immediately, then tail-jumps to original _Thrd_yield.
        internal static void EmitBarrierReleaseStub(X64Emitter e, nint statePtr)
        {
            e.MovImm64(Reg64.R10, statePtr);
            e.LockInc64Mem(Reg64.R10, OFF_BARRIER_IN_FLIGHT);
            e.Store32Imm(Reg64.R10, OFF_FORCE_EXIT_SPIN, 1);
            e.LockInc64Mem(Reg64.R10, OFF_BARRIER_CALL_COUNT);
            e.Load64(Reg64.Rax, Reg64.R10, OFF_BARRIER_TARGET_FN);
            e.LockDec64Mem(Reg64.R10, OFF_BARRIER_IN_FLIGHT);
            e.JmpReg(Reg64.Rax);
        }

        // 2: Unregister exit stub at 0x2166F2 (qword_off=2, single-qword atomic CAS, inside stru_1429009C0 lock).
        // Removes rbx in-place from the tiny active arrays (O(active) ~15ns) to avoid full 17K+ node rebuilds;
        // falls back to RenderDirty=1 only during an active walk or when the saved head anchor itself is removed.
        internal static void EmitRenderUnregExitStub(X64Emitter e, nint statePtr, nint lockAddr, nint returnAddr)
        {
            var lblCheckLoop2 = e.DefineLabel();
            var lblMarkDirty  = e.DefineLabel();
            var lblDone       = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.Cmp32MemImm(Reg64.R10, OFF_RENDER_ENABLED, 0);
            e.Jcc(CondCode.E, lblDone);
            e.Cmp32MemImm(Reg64.R10, OFF_RENDER_DIRTY, 0);
            e.Jcc(CondCode.Ne, lblDone);

            e.Cmp32MemImm(Reg64.R10, OFF_RENDER_WALKING, 0);
            e.Jcc(CondCode.Ne, lblMarkDirty);

            e.Cmp64Mem(Reg64.Rbx, Reg64.R10, OFF_RENDER_LAST_HEAD);
            e.Jcc(CondCode.E, lblMarkDirty);

            EmitUnregRemoveFromArray(e, OFF_LOOP1_ARRAY_PTR, OFF_LOOP1_COUNT, lblCheckLoop2);
            e.Bind(lblCheckLoop2);
            EmitUnregRemoveFromArray(e, OFF_LOOP2_ARRAY_PTR, OFF_LOOP2_COUNT, lblDone);
            e.Jmp(lblDone);

            e.Bind(lblMarkDirty);
            e.Store32Imm(Reg64.R10, OFF_RENDER_DIRTY, 1);

            e.Bind(lblDone);
            // Replay original "lea rcx, stru_1429009C0" and resume at add rsp, 20h; pop rbx; jmp LeaveCriticalSection.
            e.MovImm64(Reg64.Rcx, lockAddr);
            e.JmpAbs(returnAddr);
        }

        private static void EmitUnregRemoveFromArray(X64Emitter e, int arrayPtrOff, int countOff, AsmLabel lblDone)
        {
            var lblScan   = e.DefineLabel();
            var lblRemove = e.DefineLabel();
            var lblShift  = e.DefineLabel();

            e.Load32(Reg64.Rcx, Reg64.R10, countOff);
            e.Cmp32Imm(Reg64.Rcx, 0);
            e.Jcc(CondCode.Le, lblDone);
            e.Load64(Reg64.R8, Reg64.R10, arrayPtrOff);
            e.Xor32(Reg64.Rax, Reg64.Rax);

            e.Bind(lblScan);
            e.Load64Indexed8(Reg64.Rdx, Reg64.R8, Reg64.Rax);
            e.Cmp64(Reg64.Rdx, Reg64.Rbx);
            e.Jcc(CondCode.E, lblRemove);
            e.Inc32(Reg64.Rax);
            e.Cmp32(Reg64.Rax, Reg64.Rcx);
            e.Jcc(CondCode.B, lblScan);
            e.Jmp(lblDone);

            e.Bind(lblRemove);
            e.Dec32(Reg64.Rcx);
            e.Store32(Reg64.R10, countOff, Reg64.Rcx);

            e.Bind(lblShift);
            e.Cmp32(Reg64.Rax, Reg64.Rcx);
            e.Jcc(CondCode.Ae, lblDone);
            e.Load64Indexed8Disp8(Reg64.R9, Reg64.R8, Reg64.Rax, 8);
            e.Store64Indexed8(Reg64.R8, Reg64.Rax, Reg64.R9);
            e.Inc32(Reg64.Rax);
            e.Jmp(lblShift);
        }

        // Shared Loop1 (vtable + 0x10) classifier.
        // Inputs: r12 = statePtr, rbx = node, r8 = vtable, r14d = filterFlags. Clobbers rax, r9.
        private static void EmitClassifyLoop1(X64Emitter e, AsmLabel lblSkip)
        {
            var lblKeep = e.DefineLabel();

            e.Load64(Reg64.R9, Reg64.R8, 0x10);
            e.Test64(Reg64.R9, Reg64.R9);
            e.Jcc(CondCode.E, lblSkip);
            e.Load8ZeroExtend(Reg64.Rax, Reg64.R9, 0);
            e.Cmp32Imm(Reg64.Rax, 0xC3);
            e.Jcc(CondCode.E, lblSkip);
            var lblNotRet0 = e.DefineLabel();
            e.Cmp32Imm(Reg64.Rax, 0xC2);
            e.Jcc(CondCode.Ne, lblNotRet0);
            e.Cmp8MemImm(Reg64.R9, 1, 0);
            e.Jcc(CondCode.Ne, lblNotRet0);
            e.Cmp8MemImm(Reg64.R9, 2, 0);
            e.Jcc(CondCode.E, lblSkip);
            e.Bind(lblNotRet0);

            e.Test32(Reg64.R14, Reg64.R14);
            e.Jcc(CondCode.E, lblKeep);

            // Standard mode: TexLoop1 (sub_14021A5F0) is active when ((flags & 0x100010) == 0x100010) || ((flags & 0x2000) != 0).
            var lblNotTex1 = e.DefineLabel();
            e.Cmp64Mem(Reg64.R9, Reg64.R12, OFF_TEX_LOOP1_FN);
            e.Jcc(CondCode.Ne, lblNotTex1);
            e.Load32(Reg64.Rax, Reg64.Rbx, 0x3C);
            e.Test32Imm(Reg64.Rax, 0x2000);
            e.Jcc(CondCode.Ne, lblKeep);
            e.And32Imm(Reg64.Rax, 0x100010);
            e.Cmp32Imm(Reg64.Rax, 0x100010);
            e.Jcc(CondCode.Ne, lblSkip);
            e.Jmp(lblKeep);

            e.Bind(lblNotTex1);
            var lblBuf1Check = e.DefineLabel();
            var lblNotBuf1   = e.DefineLabel();
            e.Cmp64Mem(Reg64.R9, Reg64.R12, OFF_BUF1A_LOOP1_FN);
            e.Jcc(CondCode.E, lblBuf1Check);
            e.Cmp64Mem(Reg64.R9, Reg64.R12, OFF_BUF1B_LOOP1_FN);
            e.Jcc(CondCode.Ne, lblNotBuf1);
            e.Bind(lblBuf1Check);
            e.Load32(Reg64.Rax, Reg64.Rbx, 0x1C);
            e.Test32Imm(Reg64.Rax, 0x11);
            e.Jcc(CondCode.E, lblSkip);
            e.Jmp(lblKeep);

            e.Bind(lblNotBuf1);
            var lblNotBuf2 = e.DefineLabel();
            e.Cmp64Mem(Reg64.R9, Reg64.R12, OFF_BUF2_LOOP1_FN);
            e.Jcc(CondCode.Ne, lblNotBuf2);
            e.Load32(Reg64.Rax, Reg64.Rbx, 0x20);
            e.Test32Imm(Reg64.Rax, 0x11);
            e.Jcc(CondCode.E, lblSkip);
            e.Test32Imm(Reg64.Rax, 0x40);
            e.Jcc(CondCode.Ne, lblSkip);
            e.Jmp(lblKeep);

            e.Bind(lblNotBuf2);
            e.Cmp64Mem(Reg64.R9, Reg64.R12, OFF_CBUF_LOOP1_FN);
            e.Jcc(CondCode.Ne, lblKeep);
            e.Load32(Reg64.Rax, Reg64.Rbx, -0x14);
            e.Test32Imm(Reg64.Rax, 0x4000);
            e.Jcc(CondCode.E, lblSkip);

            e.Bind(lblKeep);
        }

        // Shared Loop2 (vtable + 0x08) classifier.
        // Inputs: r12 = statePtr, rbx = node, r8 = vtable, r14d = filterFlags. Clobbers rax, r9.
        private static void EmitClassifyLoop2(X64Emitter e, AsmLabel lblSkip)
        {
            var lblKeep = e.DefineLabel();

            e.Load64(Reg64.R9, Reg64.R8, 0x08);
            e.Test64(Reg64.R9, Reg64.R9);
            e.Jcc(CondCode.E, lblSkip);
            e.Load8ZeroExtend(Reg64.Rax, Reg64.R9, 0);
            e.Cmp32Imm(Reg64.Rax, 0xC3);
            e.Jcc(CondCode.E, lblSkip);
            var lblNotRet0 = e.DefineLabel();
            e.Cmp32Imm(Reg64.Rax, 0xC2);
            e.Jcc(CondCode.Ne, lblNotRet0);
            e.Cmp8MemImm(Reg64.R9, 1, 0);
            e.Jcc(CondCode.Ne, lblNotRet0);
            e.Cmp8MemImm(Reg64.R9, 2, 0);
            e.Jcc(CondCode.E, lblSkip);
            e.Bind(lblNotRet0);

            e.Test32(Reg64.R14, Reg64.R14);
            e.Jcc(CondCode.E, lblKeep);

            var lblNotTex2 = e.DefineLabel();
            e.Cmp64Mem(Reg64.R9, Reg64.R12, OFF_TEX_LOOP2_FN);
            e.Jcc(CondCode.Ne, lblNotTex2);
            e.Load32(Reg64.Rax, Reg64.Rbx, 0x3C);
            e.And32Imm(Reg64.Rax, 0x100010);
            e.Cmp32Imm(Reg64.Rax, 0x100010);
            e.Jcc(CondCode.Ne, lblSkip);
            e.Jmp(lblKeep);

            e.Bind(lblNotTex2);
            var lblBuf1Check = e.DefineLabel();
            var lblNotBuf1   = e.DefineLabel();
            e.Cmp64Mem(Reg64.R9, Reg64.R12, OFF_BUF1A_LOOP2_FN);
            e.Jcc(CondCode.E, lblBuf1Check);
            e.Cmp64Mem(Reg64.R9, Reg64.R12, OFF_BUF1B_LOOP2_FN);
            e.Jcc(CondCode.Ne, lblNotBuf1);
            e.Bind(lblBuf1Check);
            e.Load32(Reg64.Rax, Reg64.Rbx, 0x1C);
            e.Test32Imm(Reg64.Rax, 0x11);
            e.Jcc(CondCode.E, lblSkip);
            e.Jmp(lblKeep);

            e.Bind(lblNotBuf1);
            e.Cmp64Mem(Reg64.R9, Reg64.R12, OFF_BUF2_LOOP2_FN);
            e.Jcc(CondCode.Ne, lblKeep);
            e.Load32(Reg64.Rax, Reg64.Rbx, 0x20);
            e.Test32Imm(Reg64.Rax, 0x11);
            e.Jcc(CondCode.E, lblSkip);
            e.Test32Imm(Reg64.Rax, 0x40);
            e.Jcc(CondCode.Ne, lblSkip);

            e.Bind(lblKeep);
        }

        // 2: Pure-native compact-array full rebuild routine, invoked under game's stru_1429009C0 lock.
        // Calling convention: RCX = statePtr. Preserves all callee-saved registers.
        internal static void EmitRenderRebuildRoutine(X64Emitter e)
        {
            var lblLoop       = e.DefineLabel();
            var lblCheckLoop2 = e.DefineLabel();
            var lblNextNode   = e.DefineLabel();
            var lblOverflow   = e.DefineLabel();
            var lblCommit     = e.DefineLabel();
            var lblReturn     = e.DefineLabel();

            e.Push(Reg64.Rbx);
            e.Push(Reg64.Rsi);
            e.Push(Reg64.Rdi);
            e.Push(Reg64.R12);
            e.Push(Reg64.R13);
            e.Push(Reg64.R14);
            e.Push(Reg64.R15);

            e.Mov64(Reg64.R12, Reg64.Rcx);
            e.Load64(Reg64.Rax, Reg64.R12, OFF_RENDER_LIST_HEAD_PTR);
            e.Load64(Reg64.R15, Reg64.Rax, 0);
            e.Mov64(Reg64.Rbx, Reg64.R15);
            e.Xor32(Reg64.Rsi, Reg64.Rsi);
            e.Xor32(Reg64.Rdi, Reg64.Rdi);
            e.Xor32(Reg64.R13, Reg64.R13);
            e.Load32(Reg64.R14, Reg64.R12, OFF_RENDER_FILTER_FLAGS);

            e.Bind(lblLoop);
            e.Test64(Reg64.Rbx, Reg64.Rbx);
            e.Jcc(CondCode.E, lblCommit);

            e.Inc32(Reg64.Rsi);
            e.Load64(Reg64.R8, Reg64.Rbx, 0);

            EmitClassifyLoop1(e, lblCheckLoop2);
            e.Cmp32Mem(Reg64.Rdi, Reg64.R12, OFF_LOOP1_CAPACITY);
            e.Jcc(CondCode.Ae, lblOverflow);
            e.Load64(Reg64.R10, Reg64.R12, OFF_LOOP1_ARRAY_PTR);
            e.Store64Indexed8(Reg64.R10, Reg64.Rdi, Reg64.Rbx);
            e.Inc32(Reg64.Rdi);

            e.Bind(lblCheckLoop2);
            EmitClassifyLoop2(e, lblNextNode);
            e.Cmp32Mem(Reg64.R13, Reg64.R12, OFF_LOOP2_CAPACITY);
            e.Jcc(CondCode.Ae, lblOverflow);
            e.Load64(Reg64.R10, Reg64.R12, OFF_LOOP2_ARRAY_PTR);
            e.Store64Indexed8(Reg64.R10, Reg64.R13, Reg64.Rbx);
            e.Inc32(Reg64.R13);

            e.Bind(lblNextNode);
            e.Load64(Reg64.Rbx, Reg64.Rbx, 0x10);
            e.Jmp(lblLoop);

            e.Bind(lblOverflow);
            e.Store32Imm(Reg64.R12, OFF_LOOP1_COUNT, -1);
            e.Store32Imm(Reg64.R12, OFF_LOOP2_COUNT, -1);
            e.Store32(Reg64.R12, OFF_RENDER_TOTAL_NODES, Reg64.Rsi);
            e.Store64(Reg64.R12, OFF_RENDER_LAST_HEAD, Reg64.R15);
            e.Store32Imm(Reg64.R12, OFF_RENDER_DIRTY, 0);
            e.Inc64Mem(Reg64.R12, OFF_RENDER_REBUILD_COUNT);
            e.Jmp(lblReturn);

            e.Bind(lblCommit);
            e.Store32(Reg64.R12, OFF_RENDER_TOTAL_NODES, Reg64.Rsi);
            e.Store32(Reg64.R12, OFF_LOOP1_COUNT, Reg64.Rdi);
            e.Store32(Reg64.R12, OFF_LOOP2_COUNT, Reg64.R13);
            e.Store64(Reg64.R12, OFF_RENDER_LAST_HEAD, Reg64.R15);
            e.Store32Imm(Reg64.R12, OFF_RENDER_DIRTY, 0);
            e.Inc64Mem(Reg64.R12, OFF_RENDER_REBUILD_COUNT);

            e.Bind(lblReturn);
            e.Pop(Reg64.R15);
            e.Pop(Reg64.R14);
            e.Pop(Reg64.R13);
            e.Pop(Reg64.R12);
            e.Pop(Reg64.Rdi);
            e.Pop(Reg64.Rsi);
            e.Pop(Reg64.Rbx);
            e.Ret();
        }

        // 2: Incremental head-delta scanner under stru_1429009C0 lock (all 5 game insertion sites are head-prepend only).
        // Walks only newly prepended nodes up to RenderLastHead, preserving strict head-to-tail array order for 0 or 1 active additions.
        // Returns EAX = 1 on success, EAX = 0 to request a full rebuild.
        internal static void EmitRenderDeltaRoutine(X64Emitter e)
        {
            var lblLoop         = e.DefineLabel();
            var lblCheckLoop2   = e.DefineLabel();
            var lblNextNode     = e.DefineLabel();
            var lblCommit       = e.DefineLabel();
            var lblApplyLoop2   = e.DefineLabel();
            var lblFinishCommit = e.DefineLabel();
            var lblFallbackFull = e.DefineLabel();
            var lblReturn       = e.DefineLabel();

            e.Push(Reg64.Rbx);
            e.Push(Reg64.Rbp);
            e.Push(Reg64.Rsi);
            e.Push(Reg64.Rdi);
            e.Push(Reg64.R12);
            e.Push(Reg64.R13);
            e.Push(Reg64.R14);
            e.Push(Reg64.R15);

            e.Mov64(Reg64.R12, Reg64.Rcx);
            e.Load64(Reg64.R15, Reg64.R12, OFF_RENDER_LAST_HEAD);
            e.Test64(Reg64.R15, Reg64.R15);
            e.Jcc(CondCode.E, lblFallbackFull);

            e.Cmp32MemImm(Reg64.R12, OFF_LOOP1_COUNT, 0);
            e.Jcc(CondCode.L, lblFallbackFull);
            e.Cmp32MemImm(Reg64.R12, OFF_LOOP2_COUNT, 0);
            e.Jcc(CondCode.L, lblFallbackFull);

            e.Load64(Reg64.Rax, Reg64.R12, OFF_RENDER_LIST_HEAD_PTR);
            e.Load64(Reg64.Rbx, Reg64.Rax, 0);
            e.Xor32(Reg64.Rcx, Reg64.Rcx); // deltaNodes
            e.Xor32(Reg64.Rdi, Reg64.Rdi); // newL1Count (0 or 1)
            e.Xor32(Reg64.R13, Reg64.R13); // newL2Count (0 or 1)
            e.Xor32(Reg64.Rbp, Reg64.Rbp); // newL1Node
            e.Xor32(Reg64.Rsi, Reg64.Rsi); // newL2Node
            e.Load32(Reg64.R14, Reg64.R12, OFF_RENDER_FILTER_FLAGS);

            e.Bind(lblLoop);
            e.Cmp64(Reg64.Rbx, Reg64.R15);
            e.Jcc(CondCode.E, lblCommit);
            e.Test64(Reg64.Rbx, Reg64.Rbx);
            e.Jcc(CondCode.E, lblFallbackFull);
            e.Cmp32Imm(Reg64.Rcx, 512);
            e.Jcc(CondCode.Ae, lblFallbackFull);

            e.Inc32(Reg64.Rcx);
            e.Load64(Reg64.R8, Reg64.Rbx, 0);

            EmitClassifyLoop1(e, lblCheckLoop2);
            e.Test32(Reg64.Rdi, Reg64.Rdi);
            e.Jcc(CondCode.Ne, lblFallbackFull);
            e.Mov64(Reg64.Rbp, Reg64.Rbx);
            e.MovImm32(Reg64.Rdi, 1);

            e.Bind(lblCheckLoop2);
            EmitClassifyLoop2(e, lblNextNode);
            e.Test32(Reg64.R13, Reg64.R13);
            e.Jcc(CondCode.Ne, lblFallbackFull);
            e.Mov64(Reg64.Rsi, Reg64.Rbx);
            e.MovImm32(Reg64.R13, 1);

            e.Bind(lblNextNode);
            e.Load64(Reg64.Rbx, Reg64.Rbx, 0x10);
            e.Jmp(lblLoop);

            e.Bind(lblCommit);
            // Validate capacity for both arrays before mutating either so fallback remains clean.
            e.Test32(Reg64.Rdi, Reg64.Rdi);
            var lblCap1Ok = e.DefineLabel();
            e.Jcc(CondCode.E, lblCap1Ok);
            e.Load32(Reg64.Rax, Reg64.R12, OFF_LOOP1_COUNT);
            e.Cmp32Mem(Reg64.Rax, Reg64.R12, OFF_LOOP1_CAPACITY);
            e.Jcc(CondCode.Ae, lblFallbackFull);
            e.Bind(lblCap1Ok);

            e.Test32(Reg64.R13, Reg64.R13);
            var lblCap2Ok = e.DefineLabel();
            e.Jcc(CondCode.E, lblCap2Ok);
            e.Load32(Reg64.Rax, Reg64.R12, OFF_LOOP2_COUNT);
            e.Cmp32Mem(Reg64.Rax, Reg64.R12, OFF_LOOP2_CAPACITY);
            e.Jcc(CondCode.Ae, lblFallbackFull);
            e.Bind(lblCap2Ok);

            e.Test32(Reg64.Rdi, Reg64.Rdi);
            e.Jcc(CondCode.E, lblApplyLoop2);
            EmitDeltaPrependToArray(e, OFF_LOOP1_ARRAY_PTR, OFF_LOOP1_COUNT, Reg64.Rbp);

            e.Bind(lblApplyLoop2);
            e.Test32(Reg64.R13, Reg64.R13);
            e.Jcc(CondCode.E, lblFinishCommit);
            EmitDeltaPrependToArray(e, OFF_LOOP2_ARRAY_PTR, OFF_LOOP2_COUNT, Reg64.Rsi);

            e.Bind(lblFinishCommit);
            e.Load64(Reg64.Rax, Reg64.R12, OFF_RENDER_LIST_HEAD_PTR);
            e.Load64(Reg64.Rax, Reg64.Rax, 0);
            e.Store64(Reg64.R12, OFF_RENDER_LAST_HEAD, Reg64.Rax);
            e.MovImm32(Reg64.Rax, 1);
            e.Jmp(lblReturn);

            e.Bind(lblFallbackFull);
            e.Xor32(Reg64.Rax, Reg64.Rax);

            e.Bind(lblReturn);
            e.Pop(Reg64.R15);
            e.Pop(Reg64.R14);
            e.Pop(Reg64.R13);
            e.Pop(Reg64.R12);
            e.Pop(Reg64.Rdi);
            e.Pop(Reg64.Rsi);
            e.Pop(Reg64.Rbp);
            e.Pop(Reg64.Rbx);
            e.Ret();
        }

        private static void EmitDeltaPrependToArray(X64Emitter e, int arrayPtrOff, int countOff, Reg64 nodeReg)
        {
            var lblShift = e.DefineLabel();
            var lblWrite = e.DefineLabel();

            e.Load32(Reg64.Rdx, Reg64.R12, countOff);
            e.Mov32(Reg64.Rax, Reg64.Rdx);
            e.Inc32(Reg64.Rax);
            e.Store32(Reg64.R12, countOff, Reg64.Rax);
            e.Load64(Reg64.R8, Reg64.R12, arrayPtrOff);

            e.Bind(lblShift);
            e.Test32(Reg64.Rdx, Reg64.Rdx);
            e.Jcc(CondCode.E, lblWrite);
            e.Mov32(Reg64.R10, Reg64.Rdx);
            e.Dec32(Reg64.R10);
            e.Load64Indexed8(Reg64.R9, Reg64.R8, Reg64.R10);
            e.Store64Indexed8(Reg64.R8, Reg64.Rdx, Reg64.R9);
            e.Dec32(Reg64.Rdx);
            e.Jmp(lblShift);

            e.Bind(lblWrite);
            e.Store64(Reg64.R8, 0, nodeReg);
        }

        // 2: Compact-array traversal stub replacing each loop inside sub_1402267E0.
        // Guards recursive re-entry via RenderWalking and seamlessly resumes walking the live list if a vfunc mutates it.
        internal static void EmitRenderLoopStub
        (
            X64Emitter e,
            nint       statePtr,
            AsmLabel   rebuildLabel,
            AsmLabel   deltaLabel,
            int        slotOffset,
            nint       returnAddr
        )
        {
            var isLoop1       = slotOffset == 0x10;
            var arrayPtrOff   = isLoop1 ? OFF_LOOP1_ARRAY_PTR : OFF_LOOP2_ARRAY_PTR;
            var arrayCountOff = isLoop1 ? OFF_LOOP1_COUNT : OFF_LOOP2_COUNT;

            var lblFallback    = e.DefineLabel();
            var lblCheckNode   = e.DefineLabel();
            var lblRebuild     = e.DefineLabel();
            var lblRunCompact  = e.DefineLabel();
            var lblCompactLoop = e.DefineLabel();
            var lblResumeList  = e.DefineLabel();
            var lblOrigLoop    = e.DefineLabel();
            var lblExit        = e.DefineLabel();

            // 6 pushes (48B) + sub rsp, 0x20 (32B) = 80B => preserves 16B alignment + 32B shadow space.
            e.Push(Reg64.Rsi);
            e.Push(Reg64.Rdi);
            e.Push(Reg64.R12);
            e.Push(Reg64.R13);
            e.Push(Reg64.R14);
            e.Push(Reg64.R15);
            e.SubImm64(Reg64.Rsp, 0x20);

            e.MovImm64(Reg64.R12, statePtr);
            e.LockInc64Mem(Reg64.R12, OFF_RENDER_IN_FLIGHT);

            e.Cmp32MemImm(Reg64.R12, OFF_RENDER_ENABLED, 0);
            e.Jcc(CondCode.E, lblFallback);

            // Recursive traversal must not disturb an outer active snapshot.
            e.Cmp32MemImm(Reg64.R12, OFF_RENDER_WALKING, 0);
            e.Jcc(CondCode.Ne, lblFallback);

            e.Cmp32MemImm(Reg64.R12, OFF_RENDER_DIRTY, 0);
            e.Jcc(CondCode.Ne, lblRebuild);

            e.Load64(Reg64.Rax, Reg64.R12, OFF_RENDER_LIST_HEAD_PTR);
            e.Load64(Reg64.Rax, Reg64.Rax, 0);
            e.Cmp64Mem(Reg64.Rax, Reg64.R12, OFF_RENDER_LAST_HEAD);
            e.Jcc(CondCode.E, lblRunCompact);

            // Head moved while RenderDirty == 0: try fast incremental delta scan before falling back to full rebuild.
            e.Mov64(Reg64.Rcx, Reg64.R12);
            e.CallLabel(deltaLabel);
            e.Test32(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.Ne, lblRunCompact);

            e.Bind(lblRebuild);
            e.Mov64(Reg64.Rcx, Reg64.R12);
            e.CallLabel(rebuildLabel);

            e.Bind(lblRunCompact);
            e.Load32(Reg64.R14, Reg64.R12, arrayCountOff);
            e.Cmp32Imm(Reg64.R14, 0);
            e.Jcc(CondCode.L, lblFallback);
            e.Jcc(CondCode.E, lblExit);

            e.Load64(Reg64.R13, Reg64.R12, arrayPtrOff);
            e.Store32Imm(Reg64.R12, OFF_RENDER_WALKING, 1);
            e.Xor32(Reg64.R15, Reg64.R15);

            e.Bind(lblCompactLoop);
            e.Load64Indexed8(Reg64.Rdi, Reg64.R13, Reg64.R15);
            e.Load64(Reg64.Rax, Reg64.Rdi, 0);
            e.Mov64(Reg64.Rcx, Reg64.Rdi);
            e.CallMem64(Reg64.Rax, slotOffset);

            // If the callback mutated the notifier list, immediately continue from the live next pointer.
            e.Cmp32MemImm(Reg64.R12, OFF_RENDER_DIRTY, 0);
            e.Jcc(CondCode.Ne, lblResumeList);

            e.Inc32(Reg64.R15);
            e.Cmp32(Reg64.R15, Reg64.R14);
            e.Jcc(CondCode.B, lblCompactLoop);

            e.Store32Imm(Reg64.R12, OFF_RENDER_WALKING, 0);
            e.Jmp(lblExit);

            e.Bind(lblResumeList);
            e.Store32Imm(Reg64.R12, OFF_RENDER_WALKING, 0);
            e.Load64(Reg64.Rbx, Reg64.Rdi, 0x10);
            e.Jmp(lblCheckNode);

            e.Bind(lblFallback);
            e.Load64(Reg64.Rax, Reg64.R12, OFF_RENDER_LIST_HEAD_PTR);
            e.Load64(Reg64.Rbx, Reg64.Rax, 0);

            e.Bind(lblCheckNode);
            e.Test64(Reg64.Rbx, Reg64.Rbx);
            e.Jcc(CondCode.E, lblExit);

            e.Bind(lblOrigLoop);
            e.Load64(Reg64.Rax, Reg64.Rbx, 0);
            e.Mov64(Reg64.Rcx, Reg64.Rbx);
            e.CallMem64(Reg64.Rax, slotOffset);
            e.Load64(Reg64.Rbx, Reg64.Rbx, 0x10);
            e.Test64(Reg64.Rbx, Reg64.Rbx);
            e.Jcc(CondCode.Ne, lblOrigLoop);

            e.Bind(lblExit);
            e.Xor32(Reg64.Rbx, Reg64.Rbx); // match original post-loop rbx == 0 invariant
            e.LockDec64Mem(Reg64.R12, OFF_RENDER_IN_FLIGHT);
            e.AddImm64(Reg64.Rsp, 0x20);
            e.Pop(Reg64.R15);
            e.Pop(Reg64.R14);
            e.Pop(Reg64.R13);
            e.Pop(Reg64.R12);
            e.Pop(Reg64.Rdi);
            e.Pop(Reg64.Rsi);
            e.JmpAbs(returnAddr);
        }

        // 3: Unified font lookup fast path for sub_1406E8A60(UnorderedMap* rcx, Pair* rdx, uint32* r8).
        // Mode 1 (DirectBucket, default): zero-cache live bucket probe using 2KB FNV prefix table; thread-safe, zero stale risk.
        // Mode 2 (FlatCache): 64K 2-probe direct cache on main thread (with generation invalidation), falling back to Mode 1 off main thread.
        // Main-thread calls skip LOCK FontInFlight barriers because OnStop/Dispose always runs on MainThreadID.
        internal static void EmitFontFastPathStub(X64Emitter e, nint statePtr)
        {
            var lblJumpOrig          = e.DefineLabel();
            var lblDirectBucket      = e.DefineLabel();
            var lblDirectMainEntered = e.DefineLabel();
            var lblDirectAbove16     = e.DefineLabel();
            var lblDirect32Bit       = e.DefineLabel();
            var lblDirectLookup      = e.DefineLabel();
            var lblDirectChain       = e.DefineLabel();
            var lblDirectChainLp     = e.DefineLabel();
            var lblDirectHit         = e.DefineLabel();
            var lblDirectHitRet      = e.DefineLabel();
            var lblDirectMissRest    = e.DefineLabel();
            var lblDirectMiss        = e.DefineLabel();
            var lblFlatCache         = e.DefineLabel();
            var lblFlatSlot1         = e.DefineLabel();
            var lblFlatHitStore      = e.DefineLabel();
            var lblFlatMiss          = e.DefineLabel();
            var lblFlatWrite1        = e.DefineLabel();
            var lblFlatMissDone      = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.Load32(Reg64.Rax, Reg64.R10, OFF_FONT_MODE);
            e.Cmp32Imm(Reg64.Rax, FONT_MODE_DIRECT_BUCKET);
            e.Jcc(CondCode.E, lblDirectBucket);
            e.Cmp32Imm(Reg64.Rax, FONT_MODE_FLAT_CACHE);
            e.Jcc(CondCode.E, lblFlatCache);

            e.Bind(lblJumpOrig);
            e.JmpMem64(Reg64.R10, OFF_FONT_ORIG_TRAMPOLINE);

            // =========================================================================
            // Mode 1: Direct live-bucket probe (zero shadow cache, all threads safe)
            // =========================================================================
            e.Bind(lblDirectBucket);
            e.Load64(Reg64.Rax, Reg64.R10, OFF_FONT_PREFIX_TABLE_PTR);
            e.Test64(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.E, lblJumpOrig);

            e.LoadGs32(Reg64.R9, 0x48);
            e.Cmp32Mem(Reg64.R9, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.E, lblDirectMainEntered);
            e.LockInc64Mem(Reg64.R10, OFF_FONT_IN_FLIGHT);

            e.Bind(lblDirectMainEntered);
            e.Inc64Mem(Reg64.R10, OFF_FONT_TOTAL_COUNT);

            // r9d = key32 (single memory read; remaining bytes extracted via register shifts).
            e.Load32(Reg64.R9, Reg64.R8, 0);
            e.Mov32(Reg64.R11, Reg64.R9);
            e.And32Imm(Reg64.R11, 0xFF);
            e.Load64Indexed8(Reg64.Rax, Reg64.Rax, Reg64.R11); // rax = (FnvOffset ^ b0) * FnvPrime

            e.Cmp32Imm(Reg64.R9, 0xFFFF);
            e.Jcc(CondCode.A, lblDirectAbove16);

            // 16-bit key fast fold: (hash1 ^ b1) * FnvPrime^3 covers b1 and two zero high bytes in one multiply.
            e.Mov32(Reg64.R11, Reg64.R9);
            e.Shr32(Reg64.R11, 8);
            e.Xor64(Reg64.Rax, Reg64.R11);
            e.MovImm64(Reg64.R11, unchecked((long)(FNV_PRIME * FNV_PRIME * FNV_PRIME)));
            e.Imul64(Reg64.Rax, Reg64.R11);
            e.Jmp(lblDirectLookup);

            // 24/32-bit key (CJK UTF-8 packed uint32): byte 1, then P^2 fold for 24-bit keys (b3 == 0).
            e.Bind(lblDirectAbove16);
            e.Mov32(Reg64.R11, Reg64.R9);
            e.Shr32(Reg64.R11, 8);
            e.And32Imm(Reg64.R11, 0xFF);
            e.Xor64(Reg64.Rax, Reg64.R11);
            e.MovImm64(Reg64.R11, unchecked((long)FNV_PRIME));
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Cmp32Imm(Reg64.R9, 0xFFFFFF);
            e.Jcc(CondCode.A, lblDirect32Bit);

            e.Mov32(Reg64.R11, Reg64.R9);
            e.Shr32(Reg64.R11, 16);
            e.Xor64(Reg64.Rax, Reg64.R11);
            e.MovImm64(Reg64.R11, unchecked((long)(FNV_PRIME * FNV_PRIME)));
            e.Imul64(Reg64.Rax, Reg64.R11);
            e.Jmp(lblDirectLookup);

            e.Bind(lblDirect32Bit);
            e.Mov32(Reg64.R11, Reg64.R9);
            e.Shr32(Reg64.R11, 16);
            e.And32Imm(Reg64.R11, 0xFF);
            e.Xor64(Reg64.Rax, Reg64.R11);
            e.MovImm64(Reg64.R11, unchecked((long)FNV_PRIME));
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Mov32(Reg64.R11, Reg64.R9);
            e.Shr32(Reg64.R11, 24);
            e.Xor64(Reg64.Rax, Reg64.R11);
            e.MovImm64(Reg64.R11, unchecked((long)FNV_PRIME));
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Bind(lblDirectLookup);
            e.And64Mem(Reg64.Rax, Reg64.Rcx, 0x30); // rax = hash & mask
            e.Add64(Reg64.Rax, Reg64.Rax);          // * 2 pointers per bucket (head, tail)
            e.Load64(Reg64.R11, Reg64.Rcx, 0x18);   // r11 = buckets
            e.Test64(Reg64.R11, Reg64.R11);
            e.Jcc(CondCode.E, lblDirectMiss);
            e.Load64Indexed8Disp8(Reg64.R11, Reg64.R11, Reg64.Rax, 8); // r11 = bucket.tail
            e.Cmp64Mem(Reg64.R11, Reg64.Rcx, 0x08); // compare against end sentinel
            e.Jcc(CondCode.E, lblDirectMiss);
            e.Cmp32Mem(Reg64.R9, Reg64.R11, 0x10);  // compare key at tail node
            e.Jcc(CondCode.Ne, lblDirectChain);

            e.Bind(lblDirectHit);
            e.Inc64Mem(Reg64.R10, OFF_FONT_HIT_COUNT);
            e.Store64(Reg64.Rdx, 0, Reg64.R11);
            e.Store8Imm(Reg64.Rdx, 8, 0);
            e.Mov64(Reg64.Rax, Reg64.Rdx);
            e.LoadGs32(Reg64.R9, 0x48);
            e.Cmp32Mem(Reg64.R9, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.E, lblDirectHitRet);
            e.LockDec64Mem(Reg64.R10, OFF_FONT_IN_FLIGHT);
            e.Bind(lblDirectHitRet);
            e.Ret();

            e.Bind(lblDirectChain);
            // Walk backward within this bucket only: stop when r11 reaches bucket.head (rax).
            e.Load64(Reg64.R10, Reg64.Rcx, 0x18);
            e.Load64Indexed8(Reg64.Rax, Reg64.R10, Reg64.Rax); // rax = bucket.head

            e.Bind(lblDirectChainLp);
            e.Cmp64(Reg64.R11, Reg64.Rax);
            e.Jcc(CondCode.E, lblDirectMissRest);
            e.Load64(Reg64.R11, Reg64.R11, 0x08);
            e.Cmp32Mem(Reg64.R9, Reg64.R11, 0x10);
            e.Jcc(CondCode.Ne, lblDirectChainLp);

            e.MovImm64(Reg64.R10, statePtr);
            e.Inc64Mem(Reg64.R10, OFF_FONT_CHAIN_HIT_COUNT);
            e.Jmp(lblDirectHit);

            e.Bind(lblDirectMissRest);
            e.MovImm64(Reg64.R10, statePtr);

            e.Bind(lblDirectMiss);
            e.LoadGs32(Reg64.R9, 0x48);
            e.Cmp32Mem(Reg64.R9, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.E, lblJumpOrig);
            e.LockDec64Mem(Reg64.R10, OFF_FONT_IN_FLIGHT);
            e.JmpMem64(Reg64.R10, OFF_FONT_ORIG_TRAMPOLINE);

            // =========================================================================
            // Mode 2: 64K 2-probe flat direct cache (main thread only, zero LOCK barriers)
            // =========================================================================
            e.Bind(lblFlatCache);
            e.LoadGs32(Reg64.Rax, 0x48);
            e.Cmp32Mem(Reg64.Rax, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.Ne, lblDirectBucket);

            e.Inc64Mem(Reg64.R10, OFF_FONT_TOTAL_COUNT);

            e.Load32(Reg64.R9, Reg64.R8, 0);
            e.Mov32(Reg64.Rax, Reg64.R9);
            e.Shl64(Reg64.Rax, 32);
            e.Xor64(Reg64.Rax, Reg64.Rcx);
            e.MovImm64(Reg64.R11, unchecked((long)0x9E3779B97F4A7C15UL));
            e.Imul64(Reg64.Rax, Reg64.R11);
            e.Shr64(Reg64.Rax, 48);
            e.Shl64(Reg64.Rax, 5);
            e.Load64(Reg64.R11, Reg64.R10, OFF_FONT_TABLE_PTR);
            e.Add64(Reg64.Rax, Reg64.R11);
            e.Load32(Reg64.R11, Reg64.R10, OFF_FONT_GENERATION);

            e.Cmp64Mem(Reg64.Rcx, Reg64.Rax, 0);
            e.Jcc(CondCode.Ne, lblFlatSlot1);
            e.Cmp32Mem(Reg64.R9, Reg64.Rax, 8);
            e.Jcc(CondCode.Ne, lblFlatSlot1);
            e.Cmp32Mem(Reg64.R11, Reg64.Rax, 12);
            e.Jcc(CondCode.Ne, lblFlatSlot1);
            e.Load64(Reg64.Rax, Reg64.Rax, 16);
            e.Jmp(lblFlatHitStore);

            e.Bind(lblFlatSlot1);
            e.Cmp64Mem(Reg64.Rcx, Reg64.Rax, 32);
            e.Jcc(CondCode.Ne, lblFlatMiss);
            e.Cmp32Mem(Reg64.R9, Reg64.Rax, 40);
            e.Jcc(CondCode.Ne, lblFlatMiss);
            e.Cmp32Mem(Reg64.R11, Reg64.Rax, 44);
            e.Jcc(CondCode.Ne, lblFlatMiss);
            e.Load64(Reg64.Rax, Reg64.Rax, 48);

            e.Bind(lblFlatHitStore);
            e.Inc64Mem(Reg64.R10, OFF_FONT_HIT_COUNT);
            e.Store64(Reg64.Rdx, 0, Reg64.Rax);
            e.Store8Imm(Reg64.Rdx, 8, 0);
            e.Mov64(Reg64.Rax, Reg64.Rdx);
            e.Ret();

            e.Bind(lblFlatMiss);
            e.Push(Reg64.Rbx);
            e.Push(Reg64.Rsi);
            e.Push(Reg64.Rdi);
            e.Push(Reg64.R12);
            e.Push(Reg64.R13);
            e.Push(Reg64.R14);
            e.Push(Reg64.R15);
            e.SubImm64(Reg64.Rsp, 0x20);

            e.Mov64(Reg64.Rbx, Reg64.Rax);
            e.Mov64(Reg64.R12, Reg64.R10);
            e.Mov64(Reg64.R13, Reg64.Rcx);
            e.Mov32(Reg64.R14, Reg64.R9);
            e.Mov32(Reg64.R15, Reg64.R11);

            e.CallMem64(Reg64.R12, OFF_FONT_ORIG_TRAMPOLINE);

            e.Load64(Reg64.Rsi, Reg64.Rax, 0);
            e.Test64(Reg64.Rsi, Reg64.Rsi);
            e.Jcc(CondCode.E, lblFlatMissDone);

            e.Cmp32Mem(Reg64.R15, Reg64.R12, OFF_FONT_GENERATION);
            e.Jcc(CondCode.Ne, lblFlatMissDone);

            e.Load64(Reg64.Rdi, Reg64.Rsi, 0x18);

            e.Cmp32Mem(Reg64.R15, Reg64.Rbx, 12);
            e.Jcc(CondCode.E, lblFlatWrite1);

            e.Store64(Reg64.Rbx, 0, Reg64.R13);
            e.Store32(Reg64.Rbx, 8, Reg64.R14);
            e.Store64(Reg64.Rbx, 16, Reg64.Rsi);
            e.Store64(Reg64.Rbx, 24, Reg64.Rdi);
            e.Store32(Reg64.Rbx, 12, Reg64.R15);
            e.Jmp(lblFlatMissDone);

            e.Bind(lblFlatWrite1);
            e.Store64(Reg64.Rbx, 32, Reg64.R13);
            e.Store32(Reg64.Rbx, 40, Reg64.R14);
            e.Store64(Reg64.Rbx, 48, Reg64.Rsi);
            e.Store64(Reg64.Rbx, 56, Reg64.Rdi);
            e.Store32(Reg64.Rbx, 44, Reg64.R15);

            e.Bind(lblFlatMissDone);
            e.AddImm64(Reg64.Rsp, 0x20);
            e.Pop(Reg64.R15);
            e.Pop(Reg64.R14);
            e.Pop(Reg64.R13);
            e.Pop(Reg64.R12);
            e.Pop(Reg64.Rdi);
            e.Pop(Reg64.Rsi);
            e.Pop(Reg64.Rbx);
            e.Ret();
        }

        // 3: Single-point font unordered_map teardown hook (sub_1406E9F70, 6B atomic QWORD patch at offset 0).
        internal static void EmitFontDestroyStub(X64Emitter e, nint statePtr, nint fontDestroyAddr)
        {
            e.MovImm64(Reg64.R10, statePtr);
            e.LockInc64Mem(Reg64.R10, OFF_FONT_DESTROY_INFLIGHT);
            e.LockInc64Mem(Reg64.R10, OFF_FONT_GENERATION);
            var lblNonZero = e.DefineLabel();
            e.Cmp32MemImm(Reg64.R10, OFF_FONT_GENERATION, 0);
            e.Jcc(CondCode.Ne, lblNonZero);
            e.LockInc64Mem(Reg64.R10, OFF_FONT_GENERATION);
            e.Bind(lblNonZero);
            e.LockDec64Mem(Reg64.R10, OFF_FONT_DESTROY_INFLIGHT);

            // Replay original 6 bytes at 0x6E9F70..0x6E9F76 (push rdi; sub rsp, 20h).
            e.EmitRaw(new ReadOnlySpan<byte>((void*)fontDestroyAddr, 6));
            e.JmpAbs(fontDestroyAddr + 6);
        }

        // 3B: Direct glyph pointer cache for sub_14064F090(FontMgr* rcx, uint32 charCode edx, FontEntry* r8).
        // Bypasses sub_14064F090 stack frame, Pair spill, sub_1406E8A60 call, and scattered *(nodePtr + 0x18) heap chase
        // by reading glyphPtr directly from [slot + 24] of the 64K FontTable on MainThreadID.
        internal static void EmitFontGlyphLookupStub(X64Emitter e, nint statePtr)
        {
            var lblFallback   = e.DefineLabel();
            var lblProbeCache = e.DefineLabel();
            var lblSlot1      = e.DefineLabel();
            var lblSlotHit    = e.DefineLabel();
            var lblReturnRcx  = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.Cmp32MemImm(Reg64.R10, OFF_FONT_MODE, FONT_MODE_FLAT_CACHE);
            e.Jcc(CondCode.Ne, lblFallback);

            e.LoadGs32(Reg64.Rax, 0x48);
            e.Cmp32Mem(Reg64.Rax, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.Ne, lblFallback);

            // Require loaded font bit (Flags & 2 != 0); let ASCII direct-array fonts (Flags & 4 != 0 && edx <= 0xFF) use original O(1) indexing.
            e.Load8ZeroExtend(Reg64.Rax, Reg64.R8, 0x1A2);
            e.Test32Imm(Reg64.Rax, 0x02);
            e.Jcc(CondCode.E, lblFallback);
            e.Test32Imm(Reg64.Rax, 0x04);
            e.Jcc(CondCode.E, lblProbeCache);
            e.Cmp32Imm(Reg64.Rdx, 0xFF);
            e.Jcc(CondCode.Be, lblFallback);

            e.Bind(lblProbeCache);
            e.Load64(Reg64.R9, Reg64.R8, 0x180); // r9 = mapPtr
            e.Test64(Reg64.R9, Reg64.R9);
            e.Jcc(CondCode.E, lblFallback);

            e.Mov32(Reg64.Rax, Reg64.Rdx);
            e.Shl64(Reg64.Rax, 32);
            e.Xor64(Reg64.Rax, Reg64.R9);
            e.MovImm64(Reg64.R11, unchecked((long)0x9E3779B97F4A7C15UL));
            e.Imul64(Reg64.Rax, Reg64.R11);
            e.Shr64(Reg64.Rax, 48);
            e.Shl64(Reg64.Rax, 5);
            e.Load64(Reg64.R11, Reg64.R10, OFF_FONT_TABLE_PTR);
            e.Add64(Reg64.Rax, Reg64.R11);
            e.Load32(Reg64.R11, Reg64.R10, OFF_FONT_GENERATION);

            e.Cmp64Mem(Reg64.R9, Reg64.Rax, 0);
            e.Jcc(CondCode.Ne, lblSlot1);
            e.Cmp32Mem(Reg64.Rdx, Reg64.Rax, 8);
            e.Jcc(CondCode.Ne, lblSlot1);
            e.Cmp32Mem(Reg64.R11, Reg64.Rax, 12);
            e.Jcc(CondCode.Ne, lblSlot1);
            e.Jmp(lblSlotHit);

            e.Bind(lblSlot1);
            e.Cmp64Mem(Reg64.R9, Reg64.Rax, 32);
            e.Jcc(CondCode.Ne, lblFallback);
            e.Cmp32Mem(Reg64.Rdx, Reg64.Rax, 40);
            e.Jcc(CondCode.Ne, lblFallback);
            e.Cmp32Mem(Reg64.R11, Reg64.Rax, 44);
            e.Jcc(CondCode.Ne, lblFallback);
            e.AddImm64(Reg64.Rax, 32);

            e.Bind(lblSlotHit);
            e.Inc64Mem(Reg64.R10, OFF_FONT_TOTAL_COUNT);
            e.Inc64Mem(Reg64.R10, OFF_FONT_HIT_COUNT);
            e.Inc64Mem(Reg64.R10, OFF_FONT_GLYPH_HIT_COUNT);
            e.Load64(Reg64.Rcx, Reg64.Rax, 24);
            e.Test64(Reg64.Rcx, Reg64.Rcx);
            e.Jcc(CondCode.Ne, lblReturnRcx);

            e.Load64(Reg64.R9, Reg64.Rax, 16);
            e.Load64(Reg64.Rcx, Reg64.R9, 0x18);
            e.Store64(Reg64.Rax, 24, Reg64.Rcx);

            e.Bind(lblReturnRcx);
            e.Mov64(Reg64.Rax, Reg64.Rcx);
            e.Ret();

            e.Bind(lblFallback);
            e.JmpMem64(Reg64.R10, OFF_FONT_GLYPH_TARGET_FN);
        }

        // 4: Font kerning lookup fast path for sub_14064F150(FontMgr* rcx, uint32 prev edx, uint32 cur r8d, FontEntry* r9, KerningEntry* [rsp+0x28]).
        // Tier 1 (all threads): dynamic O(1) sorted-table first/last char1 bounds reject (eliminates 100% of CJK/Kana/Fullwidth 15-step binary searches).
        // Tier 2 (main thread): 32K 2-probe self-validating flat cache for ASCII/Latin/digit/mixed pairs (caches both hits and misses).
        internal static void EmitFontKerningStub(X64Emitter e, nint statePtr)
        {
            var lblJumpOrig         = e.DefineLabel();
            var lblMainThread       = e.DefineLabel();
            var lblWorkerZero       = e.DefineLabel();
            var lblMainRangeZero    = e.DefineLabel();
            var lblSlot1ReloadCount = e.DefineLabel();
            var lblSlot1            = e.DefineLabel();
            var lblValidateHit      = e.DefineLabel();
            var lblCachedMissRet    = e.DefineLabel();
            var lblCacheMissCall    = e.DefineLabel();
            var lblOffsetReady      = e.DefineLabel();
            var lblWriteSlot1       = e.DefineLabel();
            var lblMissDone         = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.Cmp32MemImm(Reg64.R10, OFF_KERNING_ENABLED, 0);
            e.Jcc(CondCode.E, lblJumpOrig);

            e.LoadGs32(Reg64.Rax, 0x48);
            e.Cmp32Mem(Reg64.Rax, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.E, lblMainThread);

            // Off-main-thread path: Tier-1 dynamic sorted-table bounds check only (zero shared mutable cache).
            e.LockInc64Mem(Reg64.R10, OFF_KERNING_IN_FLIGHT);
            e.Inc64Mem(Reg64.R10, OFF_KERNING_TOTAL_COUNT);
            e.Load32(Reg64.Rax, Reg64.R9, 0x15C);
            e.Cmp32Imm(Reg64.Rax, 0);
            e.Jcc(CondCode.Le, lblWorkerZero);
            e.Load64(Reg64.R11, Reg64.Rsp, 0x28);
            e.Test64(Reg64.R11, Reg64.R11);
            e.Jcc(CondCode.E, lblWorkerZero);
            e.Cmp32Mem(Reg64.Rdx, Reg64.R11, 0);
            e.Jcc(CondCode.B, lblWorkerZero);
            e.Dec32(Reg64.Rax);
            e.Imul32Imm(Reg64.Rax, Reg64.Rax, 12);
            e.Add64(Reg64.R11, Reg64.Rax);
            e.Cmp32Mem(Reg64.Rdx, Reg64.R11, 0);
            e.Jcc(CondCode.A, lblWorkerZero);
            e.LockDec64Mem(Reg64.R10, OFF_KERNING_IN_FLIGHT);
            e.JmpMem64(Reg64.R10, OFF_KERNING_ORIG_TRAMPOLINE);

            e.Bind(lblWorkerZero);
            e.Inc64Mem(Reg64.R10, OFF_KERNING_HIT_COUNT);
            e.Inc64Mem(Reg64.R10, OFF_KERNING_RANGE_SKIP_COUNT);
            e.LockDec64Mem(Reg64.R10, OFF_KERNING_IN_FLIGHT);
            e.Xor32(Reg64.Rax, Reg64.Rax);
            e.Ret();

            // Main-thread path: Tier-1 bounds check -> Tier-2 32K 2-probe flat cache.
            e.Bind(lblMainThread);
            e.Inc64Mem(Reg64.R10, OFF_KERNING_TOTAL_COUNT);
            e.Load32(Reg64.Rax, Reg64.R9, 0x15C);
            e.Cmp32Imm(Reg64.Rax, 0);
            e.Jcc(CondCode.Le, lblMainRangeZero);
            e.Load64(Reg64.R11, Reg64.Rsp, 0x28);
            e.Test64(Reg64.R11, Reg64.R11);
            e.Jcc(CondCode.E, lblMainRangeZero);

            e.Cmp32Mem(Reg64.Rdx, Reg64.R11, 0);
            e.Jcc(CondCode.B, lblMainRangeZero);
            e.Dec32(Reg64.Rax);
            e.Imul32Imm(Reg64.Rax, Reg64.Rax, 12);
            e.Add64(Reg64.Rax, Reg64.R11);
            e.Cmp32Mem(Reg64.Rdx, Reg64.Rax, 0);
            e.Jcc(CondCode.A, lblMainRangeZero);

            e.Cmp32MemImm(Reg64.R10, OFF_KERNING_CACHE_ENABLED, 0);
            e.Jcc(CondCode.E, lblJumpOrig);

            // Spill original rcx into caller home slot [rsp+0x08]; pack rawPairLE = ((ulong)r8d << 32) | edx into rcx.
            e.Store64(Reg64.Rsp, 0x08, Reg64.Rcx);
            e.Mov32(Reg64.Rcx, Reg64.R8);
            e.Shl64(Reg64.Rcx, 32);
            e.Mov32(Reg64.Rax, Reg64.Rdx);
            e.Or64(Reg64.Rcx, Reg64.Rax);

            // Hash (r11 = kerningTable, rcx = rawPairLE) into 32,768 32-byte slots (>> 49 << 5).
            e.Mov64(Reg64.Rax, Reg64.Rcx);
            e.Xor64(Reg64.Rax, Reg64.R11);
            e.MovImm64(Reg64.Rdx, unchecked((long)0x9E3779B97F4A7C15UL));
            e.Imul64(Reg64.Rax, Reg64.Rdx);
            e.Shr64(Reg64.Rax, 49);
            e.Shl64(Reg64.Rax, 5);
            e.Load64(Reg64.Rdx, Reg64.R10, OFF_KERNING_TABLE_PTR);
            e.Add64(Reg64.Rax, Reg64.Rdx); // rax = slot0Ptr

            e.Load32(Reg64.Rdx, Reg64.R9, 0x15C); // edx = tableCount
            e.Cmp64Mem(Reg64.R11, Reg64.Rax, 0);
            e.Jcc(CondCode.Ne, lblSlot1);
            e.Cmp64Mem(Reg64.Rcx, Reg64.Rax, 8);
            e.Jcc(CondCode.Ne, lblSlot1);
            e.Cmp32Mem(Reg64.Rdx, Reg64.Rax, 16);
            e.Jcc(CondCode.Ne, lblSlot1);
            e.Load32(Reg64.Rdx, Reg64.R10, OFF_FONT_GENERATION);
            e.Cmp32Mem(Reg64.Rdx, Reg64.Rax, 20);
            e.Jcc(CondCode.Ne, lblSlot1ReloadCount);
            e.Load32(Reg64.Rdx, Reg64.Rax, 24);
            e.Jmp(lblValidateHit);

            e.Bind(lblSlot1ReloadCount);
            e.Load32(Reg64.Rdx, Reg64.R9, 0x15C);

            e.Bind(lblSlot1);
            e.Cmp64Mem(Reg64.R11, Reg64.Rax, 32);
            e.Jcc(CondCode.Ne, lblCacheMissCall);
            e.Cmp64Mem(Reg64.Rcx, Reg64.Rax, 40);
            e.Jcc(CondCode.Ne, lblCacheMissCall);
            e.Cmp32Mem(Reg64.Rdx, Reg64.Rax, 48);
            e.Jcc(CondCode.Ne, lblCacheMissCall);
            e.Load32(Reg64.Rdx, Reg64.R10, OFF_FONT_GENERATION);
            e.Cmp32Mem(Reg64.Rdx, Reg64.Rax, 52);
            e.Jcc(CondCode.Ne, lblCacheMissCall);
            e.Load32(Reg64.Rdx, Reg64.Rax, 56);

            e.Bind(lblValidateHit);
            e.Cmp32Imm(Reg64.Rdx, -1);
            e.Jcc(CondCode.E, lblCachedMissRet);
            e.Cmp32Imm(Reg64.Rdx, 0);
            e.Jcc(CondCode.L, lblCacheMissCall);
            e.Add64(Reg64.Rdx, Reg64.R11);
            e.Cmp64Mem(Reg64.Rcx, Reg64.Rdx, 0);
            e.Jcc(CondCode.Ne, lblCacheMissCall);
            e.Inc64Mem(Reg64.R10, OFF_KERNING_HIT_COUNT);
            e.Mov64(Reg64.Rax, Reg64.Rdx);
            e.Ret();

            e.Bind(lblCachedMissRet);
            e.Inc64Mem(Reg64.R10, OFF_KERNING_HIT_COUNT);
            e.Xor32(Reg64.Rax, Reg64.Rax);
            e.Ret();

            e.Bind(lblMainRangeZero);
            e.Inc64Mem(Reg64.R10, OFF_KERNING_HIT_COUNT);
            e.Inc64Mem(Reg64.R10, OFF_KERNING_RANGE_SKIP_COUNT);
            e.Xor32(Reg64.Rax, Reg64.Rax);
            e.Ret();

            // Cold pair miss: 7 pushes (56B) + sub rsp, 0x30 (48B) = 104B => 16B aligned before call, [rsp+0x20] = 5th arg.
            e.Bind(lblCacheMissCall);
            e.Push(Reg64.Rbx);
            e.Push(Reg64.Rsi);
            e.Push(Reg64.Rdi);
            e.Push(Reg64.R12);
            e.Push(Reg64.R13);
            e.Push(Reg64.R14);
            e.Push(Reg64.R15);
            e.SubImm64(Reg64.Rsp, 0x30);

            e.Mov64(Reg64.Rbx, Reg64.Rax);                     // rbx = slot0Ptr
            e.Mov64(Reg64.R12, Reg64.R10);                     // r12 = statePtr
            e.Mov64(Reg64.R13, Reg64.R11);                     // r13 = kerningTable
            e.Mov64(Reg64.R14, Reg64.Rcx);                     // r14 = rawPairLE
            e.Load32(Reg64.R15, Reg64.R9, 0x15C);              // r15d = tableCount
            e.Load32(Reg64.Rdi, Reg64.R10, OFF_FONT_GENERATION); // edi = generation

            e.Load64(Reg64.Rcx, Reg64.Rsp, 0x70);              // restore original rcx from [orig_rsp + 0x08]
            e.Mov32(Reg64.Rdx, Reg64.R14);                     // edx = prevChar (low 32 bits of rawPairLE)
            e.Store64(Reg64.Rsp, 0x20, Reg64.R13);             // 5th arg [callee_rsp + 0x28] = kerningTable
            e.CallMem64(Reg64.R12, OFF_KERNING_ORIG_TRAMPOLINE);

            e.Cmp32Mem(Reg64.Rdi, Reg64.R12, OFF_FONT_GENERATION);
            e.Jcc(CondCode.Ne, lblMissDone);

            e.MovImm32(Reg64.Rsi, -1);
            e.Test64(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.E, lblOffsetReady);
            e.Mov64(Reg64.Rsi, Reg64.Rax);
            e.Sub64(Reg64.Rsi, Reg64.R13);

            e.Bind(lblOffsetReady);
            e.Cmp32Mem(Reg64.Rdi, Reg64.Rbx, 20);
            e.Jcc(CondCode.E, lblWriteSlot1);

            e.Store64(Reg64.Rbx, 0, Reg64.R13);
            e.Store64(Reg64.Rbx, 8, Reg64.R14);
            e.Store32(Reg64.Rbx, 16, Reg64.R15);
            e.Store32(Reg64.Rbx, 24, Reg64.Rsi);
            e.Store32(Reg64.Rbx, 20, Reg64.Rdi);
            e.Jmp(lblMissDone);

            e.Bind(lblWriteSlot1);
            e.Store64(Reg64.Rbx, 32, Reg64.R13);
            e.Store64(Reg64.Rbx, 40, Reg64.R14);
            e.Store32(Reg64.Rbx, 48, Reg64.R15);
            e.Store32(Reg64.Rbx, 56, Reg64.Rsi);
            e.Store32(Reg64.Rbx, 52, Reg64.Rdi);

            e.Bind(lblMissDone);
            e.AddImm64(Reg64.Rsp, 0x30);
            e.Pop(Reg64.R15);
            e.Pop(Reg64.R14);
            e.Pop(Reg64.R13);
            e.Pop(Reg64.R12);
            e.Pop(Reg64.Rdi);
            e.Pop(Reg64.Rsi);
            e.Pop(Reg64.Rbx);
            e.Ret();

            e.Bind(lblJumpOrig);
            e.JmpMem64(Reg64.R10, OFF_KERNING_ORIG_TRAMPOLINE);
        }

        // 5A: O(1) live-validated slot hint fast path for AtkUnitManager::GetAddonById(AtkUnitManager* rcx, uint16 id dx).
        // Addon IDs (+0x1E4) are strictly unique in AllLoadedUnitsList (+0x6908, count at +0x7108); hint slot is verified live against list[idx]->Id.
        internal static void EmitAddonByIDStub(X64Emitter e, nint statePtr)
        {
            var lblFallback     = e.DefineLabel();
            var lblCountClamped = e.DefineLabel();
            var lblLinearScan   = e.DefineLabel();
            var lblScanLoop     = e.DefineLabel();
            var lblScanNext     = e.DefineLabel();
            var lblScanFound    = e.DefineLabel();
            var lblRetZero      = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.Cmp32MemImm(Reg64.R10, OFF_ADDON_ENABLED, 0);
            e.Jcc(CondCode.E, lblFallback);

            e.LoadGs32(Reg64.Rax, 0x48);
            e.Cmp32Mem(Reg64.Rax, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.Ne, lblFallback);

            e.Inc64Mem(Reg64.R10, OFF_ADDON_BY_ID_TOTAL_COUNT);

            e.Mov32(Reg64.R9, Reg64.Rdx);
            e.And32Imm(Reg64.R9, 0xFFFF);
            e.Test32(Reg64.R9, Reg64.R9);
            e.Jcc(CondCode.E, lblRetZero);

            e.Load16SignExtend(Reg64.R8, Reg64.Rcx, 0x7108);
            e.Cmp32Imm(Reg64.R8, 0);
            e.Jcc(CondCode.Le, lblRetZero);
            e.Cmp32Imm(Reg64.R8, 0x100);
            e.Jcc(CondCode.Le, lblCountClamped);
            e.MovImm32(Reg64.R8, 0x100);

            e.Bind(lblCountClamped);
            e.AddImm64(Reg64.Rcx, 0x6908);
            e.Load64(Reg64.R11, Reg64.R10, OFF_ADDON_ID_HINT_PTR);
            e.Load16ZeroExtendIndexed2(Reg64.Rax, Reg64.R11, Reg64.R9);
            e.Cmp32(Reg64.Rax, Reg64.R8);
            e.Jcc(CondCode.Ae, lblLinearScan);

            e.Load64Indexed8(Reg64.Rdx, Reg64.Rcx, Reg64.Rax);
            e.Test64(Reg64.Rdx, Reg64.Rdx);
            e.Jcc(CondCode.E, lblLinearScan);
            e.Load16ZeroExtend(Reg64.Rax, Reg64.Rdx, 0x1E4);
            e.Cmp32(Reg64.Rax, Reg64.R9);
            e.Jcc(CondCode.Ne, lblLinearScan);

            e.Inc64Mem(Reg64.R10, OFF_ADDON_BY_ID_HIT_COUNT);
            e.Mov64(Reg64.Rax, Reg64.Rdx);
            e.Ret();

            e.Bind(lblLinearScan);
            e.Xor32(Reg64.Rax, Reg64.Rax);

            e.Bind(lblScanLoop);
            e.Load64Indexed8(Reg64.Rdx, Reg64.Rcx, Reg64.Rax);
            e.Test64(Reg64.Rdx, Reg64.Rdx);
            e.Jcc(CondCode.E, lblScanNext);
            e.Load16ZeroExtend(Reg64.R10, Reg64.Rdx, 0x1E4);
            e.Cmp32(Reg64.R10, Reg64.R9);
            e.Jcc(CondCode.E, lblScanFound);

            e.Bind(lblScanNext);
            e.Inc32(Reg64.Rax);
            e.Cmp32(Reg64.Rax, Reg64.R8);
            e.Jcc(CondCode.B, lblScanLoop);

            e.Bind(lblRetZero);
            e.Xor32(Reg64.Rax, Reg64.Rax);
            e.Ret();

            e.Bind(lblScanFound);
            e.Store16Indexed2(Reg64.R11, Reg64.R9, Reg64.Rax);
            e.Mov64(Reg64.Rax, Reg64.Rdx);
            e.Ret();

            e.Bind(lblFallback);
            e.JmpMem64(Reg64.R10, OFF_ADDON_BY_ID_ORIG_TRAMPOLINE);
        }

        // 5B: QWORD-packed prefix scan for AtkUnitManager::GetAddonByName(AtkUnitManager* rcx, const char* rdx, int index r8d).
        // Safely packs up to 8 query bytes stopping at '\0' (zero page-boundary overread), then rejects non-matching addons in one 64-bit masked compare.
        internal static void EmitAddonByNameStub(X64Emitter e, nint statePtr, int origTrampolineOffset)
        {
            var lblFallback       = e.DefineLabel();
            var lblEntered        = e.DefineLabel();
            var lblCountOk        = e.DefineLabel();
            var lblPackLoop       = e.DefineLabel();
            var lblPackShort      = e.DefineLabel();
            var lblPackDone       = e.DefineLabel();
            var lblScanLoop       = e.DefineLabel();
            var lblTailLoop       = e.DefineLabel();
            var lblNameMatched    = e.DefineLabel();
            var lblScanNext       = e.DefineLabel();
            var lblFound          = e.DefineLabel();
            var lblPopAndExit     = e.DefineLabel();
            var lblRetZeroNoPush  = e.DefineLabel();
            var lblBalanceAndRet  = e.DefineLabel();
            var lblRet            = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.Cmp32MemImm(Reg64.R10, OFF_ADDON_ENABLED, 0);
            e.Jcc(CondCode.E, lblFallback);
            e.Test64(Reg64.Rdx, Reg64.Rdx);
            e.Jcc(CondCode.E, lblFallback);

            e.LoadGs32(Reg64.Rax, 0x48);
            e.Cmp32Mem(Reg64.Rax, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.E, lblEntered);
            e.LockInc64Mem(Reg64.R10, OFF_ADDON_BY_NAME_IN_FLIGHT);

            e.Bind(lblEntered);
            e.Inc64Mem(Reg64.R10, OFF_ADDON_BY_NAME_TOTAL_COUNT);

            e.Cmp32Imm(Reg64.R8, 0);
            e.Jcc(CondCode.Le, lblRetZeroNoPush);
            e.Load16SignExtend(Reg64.Rax, Reg64.Rcx, 0x7108);
            e.Cmp32Imm(Reg64.Rax, 0);
            e.Jcc(CondCode.Le, lblRetZeroNoPush);
            e.Cmp32Imm(Reg64.Rax, 0x100);
            e.Jcc(CondCode.Le, lblCountOk);
            e.MovImm32(Reg64.Rax, 0x100);

            e.Bind(lblCountOk);
            e.Push(Reg64.Rbx);
            e.Push(Reg64.Rsi);
            e.Push(Reg64.Rdi);
            e.Push(Reg64.R12);
            e.Push(Reg64.R13);
            e.Push(Reg64.R14);

            e.Mov32(Reg64.Rbx, Reg64.Rax);     // ebx = clamped count (1..256)
            e.Mov64(Reg64.Rdi, Reg64.Rcx);
            e.AddImm64(Reg64.Rdi, 0x6908);     // rdi = &AllLoadedUnitsList.Entries[0]
            e.Mov64(Reg64.Rsi, Reg64.Rdx);     // rsi = namePtr

            // Pack up to 8 bytes of namePtr stopping at '\0' -> r10 = queryPrefix64, r11 = queryMask64, edx = lenGe8.
            e.Xor32(Reg64.R10, Reg64.R10);
            e.Xor32(Reg64.R11, Reg64.R11);
            e.Xor32(Reg64.Rcx, Reg64.Rcx);

            e.Bind(lblPackLoop);
            e.Load8ZeroExtend(Reg64.Rax, Reg64.Rsi, 0);
            e.MovImm32(Reg64.R9, 0xFF);
            e.Shl64ByCl(Reg64.R9);
            e.Or64(Reg64.R11, Reg64.R9);
            e.Test32(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.E, lblPackShort);
            e.Shl64ByCl(Reg64.Rax);
            e.Or64(Reg64.R10, Reg64.Rax);
            e.AddImm64(Reg64.Rsi, 1);
            e.AddImm64(Reg64.Rcx, 8);
            e.Cmp32Imm(Reg64.Rcx, 64);
            e.Jcc(CondCode.B, lblPackLoop);

            e.MovImm32(Reg64.Rdx, 1);
            e.Jmp(lblPackDone);

            e.Bind(lblPackShort);
            e.Xor32(Reg64.Rdx, Reg64.Rdx);

            e.Bind(lblPackDone);
            e.Xor32(Reg64.Rcx, Reg64.Rcx); // ecx = slot index i

            e.Bind(lblScanLoop);
            e.Load64Indexed8(Reg64.R9, Reg64.Rdi, Reg64.Rcx);
            e.Test64(Reg64.R9, Reg64.R9);
            e.Jcc(CondCode.E, lblScanNext);

            e.Load64(Reg64.Rax, Reg64.R9, 8);
            e.And64(Reg64.Rax, Reg64.R11);
            e.Cmp64(Reg64.Rax, Reg64.R10);
            e.Jcc(CondCode.Ne, lblScanNext);

            e.Test32(Reg64.Rdx, Reg64.Rdx);
            e.Jcc(CondCode.E, lblNameMatched);

            e.Mov64(Reg64.R12, Reg64.Rsi);
            e.Mov64(Reg64.R13, Reg64.R9);
            e.AddImm64(Reg64.R13, 16);

            e.Bind(lblTailLoop);
            e.Load8ZeroExtend(Reg64.Rax, Reg64.R12, 0);
            e.Load8ZeroExtend(Reg64.R14, Reg64.R13, 0);
            e.Cmp32(Reg64.Rax, Reg64.R14);
            e.Jcc(CondCode.Ne, lblScanNext);
            e.Test32(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.E, lblNameMatched);
            e.AddImm64(Reg64.R12, 1);
            e.AddImm64(Reg64.R13, 1);
            e.Jmp(lblTailLoop);

            e.Bind(lblNameMatched);
            e.Dec32(Reg64.R8);
            e.Jcc(CondCode.E, lblFound);

            e.Bind(lblScanNext);
            e.Inc32(Reg64.Rcx);
            e.Cmp32(Reg64.Rcx, Reg64.Rbx);
            e.Jcc(CondCode.B, lblScanLoop);

            e.Xor32(Reg64.Rax, Reg64.Rax);
            e.Jmp(lblPopAndExit);

            e.Bind(lblFound);
            e.MovImm64(Reg64.R10, statePtr);
            e.Inc64Mem(Reg64.R10, OFF_ADDON_BY_NAME_HIT_COUNT);
            e.Mov64(Reg64.Rax, Reg64.R9);

            e.Bind(lblPopAndExit);
            e.Pop(Reg64.R14);
            e.Pop(Reg64.R13);
            e.Pop(Reg64.R12);
            e.Pop(Reg64.Rdi);
            e.Pop(Reg64.Rsi);
            e.Pop(Reg64.Rbx);
            e.Jmp(lblBalanceAndRet);

            e.Bind(lblRetZeroNoPush);
            e.Xor32(Reg64.Rax, Reg64.Rax);

            e.Bind(lblBalanceAndRet);
            e.MovImm64(Reg64.R10, statePtr);
            e.LoadGs32(Reg64.Rcx, 0x48);
            e.Cmp32Mem(Reg64.Rcx, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.E, lblRet);
            e.LockDec64Mem(Reg64.R10, OFF_ADDON_BY_NAME_IN_FLIGHT);

            e.Bind(lblRet);
            e.Ret();

            e.Bind(lblFallback);
            e.JmpMem64(Reg64.R10, origTrampolineOffset);
        }

        // 6: O(1) self-validating slot-hint fast path for AtkUnitBase/AtkComponentBase Get*NodeById family
        // (0x673940, 0x6740B0, 0x674110, 0x673A60, 0x673AF0/0x6E61C0; 13,166+ static call sites).
        // Each 16-byte hint slot stores { UldObjectsPtr, NodeID, SlotIndex, CachedCount } and is verified live against
        // uldObjects->NodeCount and uldObjects->NodeList[SlotIndex]->NodeId before applying the function's exact type filter.
        internal static void EmitNodeByIDStub
        (
            X64Emitter     e,
            nint           statePtr,
            NodeFilterKind filterKind,
            int            origTrampolineOffset
        )
        {
            var lblFallback   = e.DefineLabel();
            var lblLinearScan = e.DefineLabel();
            var lblScanLoop   = e.DefineLabel();
            var lblScanNext   = e.DefineLabel();
            var lblScanFound  = e.DefineLabel();
            var lblPostFilter = e.DefineLabel();
            var lblRetZero    = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.Cmp32MemImm(Reg64.R10, OFF_NODE_BY_ID_ENABLED, 0);
            e.Jcc(CondCode.E, lblFallback);

            e.LoadGs32(Reg64.Rax, 0x48);
            e.Cmp32Mem(Reg64.Rax, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.Ne, lblFallback);

            e.Inc64Mem(Reg64.R10, OFF_NODE_BY_ID_TOTAL_COUNT);

            e.Load8ZeroExtend(Reg64.Rax, Reg64.Rcx, 0xAE);
            e.Test32Imm(Reg64.Rax, 1);
            e.Jcc(CondCode.E, lblRetZero);
            e.Test32(Reg64.Rdx, Reg64.Rdx);
            e.Jcc(CondCode.E, lblRetZero);

            e.Load64(Reg64.R8, Reg64.Rcx, 0x38); // r8 = uldObjects
            e.Test64(Reg64.R8, Reg64.R8);
            e.Jcc(CondCode.E, lblRetZero);
            e.Load32(Reg64.R9, Reg64.R8, 4);     // r9d = nodeCount
            e.Test32(Reg64.R9, Reg64.R9);
            e.Jcc(CondCode.E, lblRetZero);
            e.Load64(Reg64.R11, Reg64.R8, 8);    // r11 = nodeList
            e.Test64(Reg64.R11, Reg64.R11);
            e.Jcc(CondCode.E, lblRetZero);

            // Compute 32K direct-mapped 16-byte hint slot in rcx: (((ulong)(uint)edx << 32) ^ (ulong)r8) * Fib64 >> 49 << 4.
            e.Mov32(Reg64.Rax, Reg64.Rdx);
            e.Shl64(Reg64.Rax, 32);
            e.Xor64(Reg64.Rax, Reg64.R8);
            e.MovImm64(Reg64.Rcx, unchecked((long)0x9E3779B97F4A7C15UL));
            e.Imul64(Reg64.Rax, Reg64.Rcx);
            e.Shr64(Reg64.Rax, 49);
            e.Shl64(Reg64.Rax, 4);
            e.Load64(Reg64.Rcx, Reg64.R10, OFF_NODE_HINT_TABLE_PTR);
            e.Add64(Reg64.Rcx, Reg64.Rax); // rcx = slotPtr

            e.Cmp32Imm(Reg64.R9, 0xFFFF);
            e.Jcc(CondCode.A, lblLinearScan);

            e.Cmp64Mem(Reg64.R8, Reg64.Rcx, 0);
            e.Jcc(CondCode.Ne, lblLinearScan);
            e.Cmp32Mem(Reg64.Rdx, Reg64.Rcx, 8);
            e.Jcc(CondCode.Ne, lblLinearScan);
            e.Load16ZeroExtend(Reg64.Rax, Reg64.Rcx, 14);
            e.Cmp32(Reg64.Rax, Reg64.R9);
            e.Jcc(CondCode.Ne, lblLinearScan);
            e.Load16ZeroExtend(Reg64.Rax, Reg64.Rcx, 12);
            e.Cmp32(Reg64.Rax, Reg64.R9);
            e.Jcc(CondCode.Ae, lblLinearScan);

            e.Load64Indexed8(Reg64.Rax, Reg64.R11, Reg64.Rax);
            e.Test64(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.E, lblLinearScan);
            e.Cmp32Mem(Reg64.Rdx, Reg64.Rax, 8);
            e.Jcc(CondCode.Ne, lblLinearScan);

            e.Inc64Mem(Reg64.R10, OFF_NODE_BY_ID_HIT_COUNT);
            e.Jmp(lblPostFilter);

            e.Bind(lblLinearScan);
            e.Xor32(Reg64.Rax, Reg64.Rax);

            e.Bind(lblScanLoop);
            e.Load64Indexed8(Reg64.R10, Reg64.R11, Reg64.Rax);
            e.Test64(Reg64.R10, Reg64.R10);
            e.Jcc(CondCode.E, lblScanNext);
            e.Cmp32Mem(Reg64.Rdx, Reg64.R10, 8);
            e.Jcc(CondCode.E, lblScanFound);

            e.Bind(lblScanNext);
            e.Inc32(Reg64.Rax);
            e.Cmp32(Reg64.Rax, Reg64.R9);
            e.Jcc(CondCode.B, lblScanLoop);
            e.Jmp(lblRetZero);

            e.Bind(lblScanFound);
            var lblSkipStore = e.DefineLabel();
            e.Cmp32Imm(Reg64.R9, 0xFFFF);
            e.Jcc(CondCode.A, lblSkipStore);
            e.Store64(Reg64.Rcx, 0, Reg64.R8);
            e.Store32(Reg64.Rcx, 8, Reg64.Rdx);
            e.Shl64(Reg64.R9, 16);
            e.Or64(Reg64.Rax, Reg64.R9);
            e.Store32(Reg64.Rcx, 12, Reg64.Rax);

            e.Bind(lblSkipStore);
            e.Mov64(Reg64.Rax, Reg64.R10);

            e.Bind(lblPostFilter);
            switch (filterKind)
            {
                case NodeFilterKind.Any:
                    e.Ret();
                    break;

                case NodeFilterKind.Text:
                    e.Load16ZeroExtend(Reg64.Rcx, Reg64.Rax, 0x40);
                    e.Cmp32Imm(Reg64.Rcx, 3);
                    e.Jcc(CondCode.Ne, lblRetZero);
                    e.Ret();
                    break;

                case NodeFilterKind.Image:
                    e.Load16ZeroExtend(Reg64.Rcx, Reg64.Rax, 0x40);
                    e.Cmp32Imm(Reg64.Rcx, 2);
                    e.Jcc(CondCode.Ne, lblRetZero);
                    e.Ret();
                    break;

                case NodeFilterKind.ComponentObject:
                    e.Load16ZeroExtend(Reg64.Rcx, Reg64.Rax, 0x40);
                    e.Cmp32Imm(Reg64.Rcx, 0x3E8);
                    e.Jcc(CondCode.B, lblRetZero);
                    e.Load64(Reg64.Rax, Reg64.Rax, 0xC0);
                    e.Ret();
                    break;

                case NodeFilterKind.InteractiveComponent:
                    var lblRetComp = e.DefineLabel();
                    e.Load16ZeroExtend(Reg64.Rcx, Reg64.Rax, 0x40);
                    e.Cmp32Imm(Reg64.Rcx, 0x3E8);
                    e.Jcc(CondCode.B, lblRetZero);
                    e.Load64(Reg64.Rdx, Reg64.Rax, 0xC0);
                    e.Test64(Reg64.Rdx, Reg64.Rdx);
                    e.Jcc(CondCode.E, lblRetZero);
                    e.Load8ZeroExtend(Reg64.Rcx, Reg64.Rdx, 0x8E);
                    e.And32Imm(Reg64.Rcx, 5);
                    e.Cmp32Imm(Reg64.Rcx, 5);
                    e.Jcc(CondCode.Ne, lblRetZero);
                    e.Cmp8MemImm(Reg64.Rdx, 0x90, 1);
                    e.Jcc(CondCode.Ne, lblRetZero);
                    e.Load64(Reg64.Rcx, Reg64.Rdx, 0x18);
                    e.Test64(Reg64.Rcx, Reg64.Rcx);
                    e.Jcc(CondCode.E, lblRetZero);
                    e.Load8ZeroExtend(Reg64.Rcx, Reg64.Rcx, 0x10);
                    e.Cmp32Imm(Reg64.Rcx, 1);
                    e.Jcc(CondCode.E, lblRetComp);
                    e.Cmp32Imm(Reg64.Rcx, 3);
                    e.Jcc(CondCode.E, lblRetComp);
                    e.Cmp32Imm(Reg64.Rcx, 4);
                    e.Jcc(CondCode.E, lblRetComp);
                    e.Cmp32Imm(Reg64.Rcx, 0x0E);
                    e.Jcc(CondCode.E, lblRetComp);
                    e.Cmp32Imm(Reg64.Rcx, 0x0B);
                    e.Jcc(CondCode.Ne, lblRetZero);
                    e.Bind(lblRetComp);
                    e.Mov64(Reg64.Rax, Reg64.Rdx);
                    e.Ret();
                    break;
            }

            e.Bind(lblRetZero);
            e.Xor32(Reg64.Rax, Reg64.Rax);
            e.Ret();

            e.Bind(lblFallback);
            e.JmpMem64(Reg64.R10, origTrampolineOffset);
        }

        // 7: AtkTextNode::SetText call-site fast path at 0x6610B2 -> sub_140664750 (ResizeNodeToText).
        // ABI contract at 0x6610B2: RCX = AtkTextNode*, R14B = v6 (0 iff sub_140089670 just proved string unchanged;
        // callee-saved R14 is tested again by SetText at 0x6610C0 and MUST remain untouched).
        // Hashes every input read by sub_140664750/sub_1406649A0 (2x2 transform +0x60..0x6F, Width|Height +0xA0..0xA3,
        // Utf8String pointer & null-terminated C-string bytes up to 256B, spacing/font +0x162..0x165, +0x16C,
        // TextFlags +0x170..0x171, dword_142AA82E0 global scale, and FontGeneration) to skip redundant full glyph/kerning layout.
        internal static void EmitSetTextResizeStub(X64Emitter e, nint statePtr)
        {
            var lblTailOriginal    = e.DefineLabel();
            var lblMeasureAndStore = e.DefineLabel();
            var lblSkipCacheStore  = e.DefineLabel();
            var lblRet             = e.DefineLabel();
            var lblHashRoutine     = e.DefineLabel();

            e.MovImm64(Reg64.R10, statePtr);
            e.Cmp32MemImm(Reg64.R10, OFF_TEXT_RESIZE_ENABLED, 0);
            e.Jcc(CondCode.E, lblTailOriginal);

            e.LoadGs32(Reg64.Rax, 0x48);
            e.Cmp32Mem(Reg64.Rax, Reg64.R10, OFF_MAIN_THREAD_ID);
            e.Jcc(CondCode.Ne, lblTailOriginal);

            e.Test64(Reg64.Rcx, Reg64.Rcx);
            e.Jcc(CondCode.E, lblRet);

            e.Inc64Mem(Reg64.R10, OFF_TEXT_RESIZE_TOTAL_COUNT);

            // Only eligible to skip when SetText proved v6 (r14b) == 0 and both current dimensions are > 1px (loaded font).
            e.Mov32(Reg64.Rax, Reg64.R14);
            e.Test32Imm(Reg64.Rax, 0xFF);
            e.Jcc(CondCode.Ne, lblMeasureAndStore);

            e.Load16ZeroExtend(Reg64.Rax, Reg64.Rcx, 0xA0);
            e.Cmp32Imm(Reg64.Rax, 1);
            e.Jcc(CondCode.Be, lblMeasureAndStore);
            e.Load16ZeroExtend(Reg64.Rax, Reg64.Rcx, 0xA2);
            e.Cmp32Imm(Reg64.Rax, 1);
            e.Jcc(CondCode.Be, lblMeasureAndStore);

            e.CallLabel(lblHashRoutine);
            e.Test64(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.E, lblMeasureAndStore);

            e.Cmp64Mem(Reg64.Rcx, Reg64.R9, 0);
            e.Jcc(CondCode.Ne, lblMeasureAndStore);
            e.Cmp64Mem(Reg64.Rax, Reg64.R9, 8);
            e.Jcc(CondCode.Ne, lblMeasureAndStore);

            e.Inc64Mem(Reg64.R10, OFF_TEXT_RESIZE_HIT_COUNT);
            e.Bind(lblRet);
            e.Ret();

            // Miss or changed text: 1 push (8B) + 8B return addr = 16B aligned; sub rsp, 0x20 provides x64 shadow space.
            e.Bind(lblMeasureAndStore);
            e.Push(Reg64.Rbx);
            e.SubImm64(Reg64.Rsp, 0x20);
            e.Mov64(Reg64.Rbx, Reg64.Rcx);
            e.CallMem64(Reg64.R10, OFF_TEXT_RESIZE_TARGET_FN);

            e.Mov64(Reg64.Rcx, Reg64.Rbx);
            e.MovImm64(Reg64.R10, statePtr);

            e.Load16ZeroExtend(Reg64.Rax, Reg64.Rcx, 0xA0);
            e.Cmp32Imm(Reg64.Rax, 1);
            e.Jcc(CondCode.Be, lblSkipCacheStore);
            e.Load16ZeroExtend(Reg64.Rax, Reg64.Rcx, 0xA2);
            e.Cmp32Imm(Reg64.Rax, 1);
            e.Jcc(CondCode.Be, lblSkipCacheStore);

            e.CallLabel(lblHashRoutine);
            e.Test64(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.E, lblSkipCacheStore);
            e.Store64(Reg64.R9, 0, Reg64.Rcx);
            e.Store64(Reg64.R9, 8, Reg64.Rax);

            e.Bind(lblSkipCacheStore);
            e.AddImm64(Reg64.Rsp, 0x20);
            e.Pop(Reg64.Rbx);
            e.Ret();

            e.Bind(lblTailOriginal);
            e.JmpMem64(Reg64.R10, OFF_TEXT_RESIZE_TARGET_FN);

            // Leaf hash helper: inputs RCX = AtkTextNode*, R10 = statePtr (both preserved).
            // Returns RAX = non-zero StateHash (or 0 if uncacheable/empty/>256B), R9 = 16-byte slotPtr in TextResizeTable.
            e.Bind(lblHashRoutine);
            var lblStrLoop     = e.DefineLabel();
            var lblStrDone     = e.DefineLabel();
            var lblUncacheable = e.DefineLabel();
            var lblHashNonZero = e.DefineLabel();

            e.Load64(Reg64.R8, Reg64.Rcx, 0xD0);
            e.Test64(Reg64.R8, Reg64.R8);
            e.Jcc(CondCode.E, lblUncacheable);
            e.Load8ZeroExtend(Reg64.Rdx, Reg64.R8, 0);
            e.Test32(Reg64.Rdx, Reg64.Rdx);
            e.Jcc(CondCode.E, lblUncacheable);

            e.MovImm64(Reg64.R11, unchecked((long)0x9E3779B97F4A7C15UL));

            e.Load64(Reg64.Rax, Reg64.Rcx, 0x60);
            e.Xor64(Reg64.Rax, Reg64.R11);
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Load64(Reg64.Rdx, Reg64.Rcx, 0x68);
            e.Xor64(Reg64.Rax, Reg64.Rdx);
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Load32(Reg64.Rdx, Reg64.Rcx, 0xA0);
            e.Xor64(Reg64.Rax, Reg64.Rdx);
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Xor64(Reg64.Rax, Reg64.R8);
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Load32(Reg64.Rdx, Reg64.Rcx, 0x162);
            e.Xor64(Reg64.Rax, Reg64.Rdx);
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Load32(Reg64.Rdx, Reg64.Rcx, 0x16C);
            e.Xor64(Reg64.Rax, Reg64.Rdx);
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Load16ZeroExtend(Reg64.Rdx, Reg64.Rcx, 0x170);
            e.Xor64(Reg64.Rax, Reg64.Rdx);
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Load64(Reg64.R9, Reg64.R10, OFF_TEXT_RESIZE_GLOBAL_SCALE_PTR);
            e.Load32(Reg64.Rdx, Reg64.R9, 0);
            e.Xor64(Reg64.Rax, Reg64.Rdx);
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.Load32(Reg64.Rdx, Reg64.R10, OFF_FONT_GENERATION);
            e.Xor64(Reg64.Rax, Reg64.Rdx);
            e.Imul64(Reg64.Rax, Reg64.R11);

            e.MovImm32(Reg64.R9, TEXT_RESIZE_MAX_STRING);
            e.Bind(lblStrLoop);
            e.Load8ZeroExtend(Reg64.Rdx, Reg64.R8, 0);
            e.Test32(Reg64.Rdx, Reg64.Rdx);
            e.Jcc(CondCode.E, lblStrDone);
            e.Xor64(Reg64.Rax, Reg64.Rdx);
            e.Imul64(Reg64.Rax, Reg64.R11);
            e.AddImm64(Reg64.R8, 1);
            e.Dec32(Reg64.R9);
            e.Jcc(CondCode.Ne, lblStrLoop);

            e.Bind(lblUncacheable);
            e.Xor32(Reg64.Rax, Reg64.Rax);
            e.Ret();

            e.Bind(lblStrDone);
            e.Mov64(Reg64.Rdx, Reg64.Rax);
            e.Shr64(Reg64.Rdx, 32);
            e.Xor64(Reg64.Rax, Reg64.Rdx);
            e.Test64(Reg64.Rax, Reg64.Rax);
            e.Jcc(CondCode.Ne, lblHashNonZero);
            e.MovImm32(Reg64.Rax, 1);

            e.Bind(lblHashNonZero);
            // Compute 16K direct-mapped 16-byte slot in r9: (rcx * Fib64 >> 50) << 4 + TextResizeTablePtr.
            e.Mov64(Reg64.R9, Reg64.Rcx);
            e.Imul64(Reg64.R9, Reg64.R11);
            e.Shr64(Reg64.R9, 50);
            e.Shl64(Reg64.R9, 4);
            e.Load64(Reg64.Rdx, Reg64.R10, OFF_TEXT_RESIZE_TABLE_PTR);
            e.Add64(Reg64.R9, Reg64.Rdx);
            e.Ret();
        }
    }
}
