using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Culling;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using RenderManager = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Manager;
using CullJobItem   = FFXIVClientStructs.FFXIV.Client.Graphics.Culling.CullingManager.RenderCallbackJobItem;

namespace OmniToolbox.TreePublic;

public sealed partial class PerformanceOptimization
{
    internal readonly record struct EngineHookTelemetry
    (
        bool SkeletonSyncActive,
        bool AnimTailActive,
        bool CharacterCullActive,
        bool CullPerItemActive,
        bool CullingClearActive,
        uint CullingClearedSlots,
        bool GatherCommandsActive,
        bool HiddenHotbarActive,
        bool HiddenMinionActive,
        bool BgPrepInlineActive,
        bool JoinDrainActive,
        bool PrepareWaitSkipActive,
        bool AllocatorFreeLockActive,
        bool StagingPoolActive,
        int  StagingPooledBlocks
    );

    internal sealed unsafe class EngineHookController : IDisposable
    {
        private const uint            CULLING_FULL_SLOTS       = 0xA000U;
        private const int             CULLING_OBJECTS_PER_WORD = 32;
        private const int             CULLING_MASK_WORDS       = (int)CULLING_FULL_SLOTS / CULLING_OBJECTS_PER_WORD;
        private const int             ANIM_MIN_PARALLEL        = 16;
        private const byte            CULL_CHARACTER_ITEM_TYPE = 2;
        private const int             CULL_CHARACTER_CHUNK     = 16;
        private const int             POOL_CONTEXT_OFFSET      = 0x38;
        private const int             CMD_LISTS_OFFSET         = 0x18;
        private const int             CMD_LIST_STRIDE          = 24;
        private const int             CMD_BLOCK_SIZE           = 0x4000;
        private const int             CMD_ENTRIES_PER_BLOCK    = 1024;
        private const int             CMD_NEXT_BLOCK_OFFSET    = 0x3FF0;
        private const int             CMD_ENTRY_SIZE           = 16;
        private const int             ALLOC_CHUNK_STRIDE       = 0x30;
        private const int             ALLOC_CHUNK_BLOCK_OFFSET = 0x10;
        private const int             ALLOC_CHUNK_SIZE         = 0x4000;
        private const nint            ALLOC_PAGE_MASK          = 0x3FF;
        private const int             ALLOC_PAGE_CHUNK_IDX_OFF = 0x1C;
        private const int             STAGING_DIRECT_MARKER_OFF = 0x10;
        private const ushort          STAGING_DIRECT_MARKER    = 0xFFFF;
        private const int             STAGING_MIN_CLASS_SHIFT  = 6;
        private const int             STAGING_MAX_CLASS_SHIFT  = 16;
        private const int             STAGING_CLASS_BUDGET     = 2 * 1024 * 1024;
        private const ulong           STAGING_ALIGNMENT        = 0x10UL;
        private const int             JOIN_HOLD_FRAMES         = 1800;
        private const int             DRAIN_TIMEOUT_MS         = 500;
        private const int             GRACE_WAIT_MS            = 50;
        private const VisibilityFlags HIDDEN_MINION_MASK       = VisibilityFlags.Model | (VisibilityFlags)256;

        private static readonly byte[] HotbarOrig2         = [0x48, 0x8D];
        private static readonly byte[] HotbarJump2         = [0xEB, 0x1C];
        private static readonly byte[] PrepareWaitOrig2    = [0xFF, 0x15];
        private static readonly byte[] PrepareWaitJump2    = [0xEB, 0x04];
        private static readonly byte[] AllocWrapperPrefix  = [0xB8, 0x01, 0x00, 0x00, 0x00, 0xF0, 0x0F, 0xC1, 0x81];
        private static readonly byte[] AllocWrapperSuffix  = [0x48, 0x81, 0xC1, 0x90, 0x00, 0x00, 0x00, 0x48, 0x8B, 0x01, 0x48, 0xFF, 0x60, 0x10];
        private static readonly byte[] FreeWrapperCode     = [0x48, 0x81, 0xC1, 0x90, 0x00, 0x00, 0x00, 0x48, 0x8B, 0x01, 0x48, 0xFF, 0x60, 0x20];
        private static readonly byte[] SizeWrapperCode     = [0x48, 0x81, 0xC1, 0x90, 0x00, 0x00, 0x00, 0x48, 0x8B, 0x01, 0x48, 0xFF, 0x60, 0x48];
        private static readonly int    JobQueueLockOffset  = (int)Marshal.OffsetOf<JobQueue>("Lock");
        private static readonly int    AllocPoolLockOffset = (int)Marshal.OffsetOf<AllocatorPool>("Lock");
        private static readonly int    AllocTerminateSlot  = (int)Marshal.OffsetOf<IAllocator.IAllocatorVirtualTable>(nameof(IAllocator.Cleanup)) / sizeof(nint);
        private static readonly int    AllocAllocateSlot   = (int)Marshal.OffsetOf<IAllocator.IAllocatorVirtualTable>(nameof(IAllocator.Allocate)) / sizeof(nint);
        private static readonly int    AllocFreeSlot       = (int)Marshal.OffsetOf<IAllocator.IAllocatorVirtualTable>(nameof(IAllocator.Free)) / sizeof(nint);
        private static readonly int    AllocGetSizeSlot    = (int)Marshal.OffsetOf<IAllocator.IAllocatorVirtualTable>(nameof(IAllocator.GetSize)) / sizeof(nint);
        private static readonly int[]  CullGroupBlockSizes = [0x10 + (8 * 0x20), 0x10 + sizeof(CullJobItem)];

        private delegate void SyncModelSpacePosesDelegate(Skeleton* first);
        private delegate void UpdateAnimationsDelegate(Skeleton* first, float deltaTime);
        private delegate void FinishAnimationDelegate(Skeleton* skeleton, float deltaTime);
        private delegate long ExecuteRenderCallbackJobDelegate(CullingManager* cullingManager, CullJobItem* item);
        private delegate void JobSystemHelpDelegate(JobSystem* group);
        private delegate void DeviceGatherCommandsDelegate(Device* device, uint list, byte** cursor, uint* remaining, byte** results, uint* counts, uint* total);
        private delegate void UpdateFollowDelegate(Companion* companion);
        private delegate void ScheduleJobListDelegate(TaskManager* taskManager, JobListInterface* jobList);
        private delegate void JobListWaitDelegate(JobListArgArrayAndIndex* list);
        private delegate void AllocatorPoolFreeDelegate(nint allocator, nint block);
        private delegate void StagingTerminateDelegate(nint allocator);
        private delegate nint StagingAllocDelegate(nint allocator, ulong size, ulong alignment);
        private delegate void StagingFreeDelegate(nint allocator, nint block);

        [StructLayout(LayoutKind.Sequential)]
        private struct CharacterCullShared
        {
            public CullingManager* CullingManager;
            public CullJobItem     Item;
            public int             Total;
            public int             Next;
            public int             State; // 0=idle, 1=publishing, 2=active
        }

        private sealed class FrameTuner
        {
            private const int ROUNDS = 30;

            private readonly int[]      choices;
            private readonly double[][] samples;
            private readonly double[]   scratch;
            private readonly double[]   medians;
            private int                 best;
            private int                 sample = -1;

            public bool Measuring => sample >= 0;

            public int Current => choices[Measuring ? sample % choices.Length : best];

            public FrameTuner(params int[] choices)
            {
                this.choices = choices;
                samples      = new double[choices.Length][];
                for (var i = 0; i < choices.Length; i++)
                {
                    samples[i] = new double[ROUNDS];
                }

                scratch = new double[ROUNDS];
                medians = new double[choices.Length];
            }

            public void StartMeasuring() => sample = 0;

            public void Record(double frameMS)
            {
                if (!Measuring)
                {
                    return;
                }

                samples[sample % choices.Length][sample / choices.Length] = frameMS;
                if (++sample < choices.Length * ROUNDS)
                {
                    return;
                }

                sample = -1;
                var cheapest = 0;
                for (var i = 0; i < choices.Length; i++)
                {
                    Array.Copy(samples[i], scratch, ROUNDS);
                    Array.Sort(scratch);
                    medians[i] = (scratch[(ROUNDS / 2) - 1] + scratch[ROUNDS / 2]) * 0.5;
                    if (medians[i] < medians[cheapest])
                    {
                        cheapest = i;
                    }
                }

                if (medians[cheapest] < medians[best] * 0.97)
                {
                    best = cheapest;
                }
            }
        }

        private sealed class StagingBucket(int capacity)
        {
            private readonly nint[] blocks = new nint[capacity];
            private int             count;

            public int Count => Volatile.Read(ref count);

            public bool TryPush(nint block)
            {
                lock (blocks)
                {
                    if (count == blocks.Length)
                    {
                        return false;
                    }

                    blocks[count++] = block;
                    return true;
                }
            }

            public bool TryPop(out nint block)
            {
                lock (blocks)
                {
                    if (count == 0)
                    {
                        block = nint.Zero;
                        return false;
                    }

                    block = blocks[--count];
                    return true;
                }
            }

            public void Clear()
            {
                lock (blocks)
                {
                    count = 0;
                }
            }
        }

        // UnmanagedCallersOnly worker callback for Skeleton.FinishAnimation parallelization.
        // Always joined synchronously before TailDetour returns on the framework thread.
        private static delegate* unmanaged<Skeleton*, float, void> animTailOriginal;
        private static float                                       animTailDeltaTime;

        [ThreadStatic] private static bool inAnimCore;
        [ThreadStatic] private static int  animTailCalls;

        private readonly ResolvedEngineLayout layout;
        private readonly StagingBucket[]      stagingBuckets;
        private readonly StagingTerminateDelegate stagingTerminateDetour;
        private readonly StagingAllocDelegate     stagingAllocDetour;
        private readonly StagingFreeDelegate      stagingFreeDetour;

        private readonly FrameTuner   joinSpinTuner    = new(0, 10, 20, 30, 40, 60);
        private readonly FrameTuner[] cullInlineTuners = [new(0, 16, 32, 64), new(0, 1, 8)];
        private readonly long[]       cullKickStart    = new long[2];
        private readonly long[]       cullGroupTicks   = new long[2];
        private readonly int[]        cullGroupRuns    = new int[2];

        private uint mainThreadID;
        private int  disposing;
        private long inFlight;

        // Tier 1 state
        private Hook<SyncModelSpacePosesDelegate>?             syncPosesHook;
        private ulong                                          frameCounter;
        private ulong                                          lastSyncedFrame = ulong.MaxValue;

        private Hook<UpdateAnimationsDelegate>?                updateAnimHook;
        private Hook<FinishAnimationDelegate>?                 finishAnimHook;
        private delegate* unmanaged<JobSystem*, void>          animHelpPerItem;
        private delegate* unmanaged<JobSystem*, void>          animHelpBlocks;
        private delegate* unmanaged<void*, byte>               animSlopeIkCheck;
        private Skeleton*[]?                                   animMainOnly;

        private Hook<ExecuteRenderCallbackJobDelegate>?        charCullHook;
        private CharacterCullShared*                           charCullShared;

        private Hook<JobSystemHelpDelegate>?                   cellCullHelpHook;
        private Hook<JobSystemHelpDelegate>?                   setupCullHelpHook;
        private delegate* unmanaged<JobSystem*, void>          cellCullPerItem;
        private delegate* unmanaged<JobSystem*, void>          setupCullPerItem;

        private uint*                                          cullingClearCountPtr;
        private int                                            cullingHighestWord = -1;

        private Hook<DeviceGatherCommandsDelegate>?            gatherCmdsHook;
        private delegate* unmanaged<byte*, byte*, int, int, void> renderCmdMergeSort;

        private AtomicCodePatch?                               hotbarBarPatch;
        private AtomicCodePatch?                               hotbarCrossPatch;

        // Tier 2 state
        private Hook<UpdateFollowDelegate>?                    minionFollowHook;
        private Hook<ScheduleJobListDelegate>?                 scheduleJobHook;
        private Hook<JobListWaitDelegate>?                     jobListWaitHook;
        private JobQueue*                                      jobQueue;
        private nint                                           jobWaitFunction;
        private nint                                           bgPrepList;
        private void*                                          poolContext;
        private FrameTuner?                                    activeTuner;
        private int                                            tunerHoldFrames;
        private int                                            nextTunerIndex = -1;
        private long                                           joinWaitTicks;
        private int                                            joinWaitCount;

        // Tier 3 state
        private AtomicCodePatch?                               prepareWaitArgPatch;
        private AtomicCodePatch?                               prepareWaitNoArgPatch;
        private Hook<AllocatorPoolFreeDelegate>?               allocPoolFreeHook;

        private nint*                                          stagingVTable;
        private nint                                           stagingTarget;
        private nint                                           stagingOrigTerminate;
        private nint                                           stagingOrigAlloc;
        private nint                                           stagingOrigFree;
        private nint                                           stagingGetSize;
        private int                                            stagingAllocCounterOffset;
        private bool                                           stagingLayoutIncompatible;

        public EngineHookController
        (
            ResolvedEngineLayout layout,
            uint                 mainThreadID
        )
        {
            this.layout       = layout;
            this.mainThreadID = mainThreadID;

            stagingBuckets = new StagingBucket[STAGING_MAX_CLASS_SHIFT - STAGING_MIN_CLASS_SHIFT + 1];
            for (var i = 0; i < stagingBuckets.Length; i++)
            {
                stagingBuckets[i] = new(Math.Max(16, STAGING_CLASS_BUDGET >> (i + STAGING_MIN_CLASS_SHIFT)));
            }

            stagingTerminateDetour = StagingTerminateDetour;
            stagingAllocDetour     = StagingAllocDetour;
            stagingFreeDetour      = StagingFreeDetour;

            Initialize();
        }

        public void UpdateMainThreadID(uint threadID)
        {
            if (Volatile.Read(ref disposing) != 0 || threadID == 0U)
            {
                return;
            }

            Volatile.Write(ref mainThreadID, threadID);
        }

        public void Update()
        {
            if (Volatile.Read(ref disposing) != 0)
            {
                return;
            }

            frameCounter++;
            EnsureDeferredTargets();
            UpdateCullingClearHighWater();
            UpdateJoinTuners();
        }

        public EngineHookTelemetry GetTelemetry()
        {
            var pooled = 0;
            for (var i = 0; i < stagingBuckets.Length; i++)
            {
                pooled += stagingBuckets[i].Count;
            }

            return new(
                SkeletonSyncActive: syncPosesHook is { IsEnabled: true },
                AnimTailActive: finishAnimHook is { IsEnabled: true } && updateAnimHook is { IsEnabled: true },
                CharacterCullActive: charCullHook is { IsEnabled: true },
                CullPerItemActive: cellCullHelpHook is { IsEnabled: true } && setupCullHelpHook is { IsEnabled: true },
                CullingClearActive: cullingClearCountPtr != null,
                CullingClearedSlots: cullingClearCountPtr != null ? *cullingClearCountPtr : 0U,
                GatherCommandsActive: gatherCmdsHook is { IsEnabled: true },
                HiddenHotbarActive: hotbarBarPatch is { IsEnabled: true } && hotbarCrossPatch is { IsEnabled: true },
                HiddenMinionActive: minionFollowHook is { IsEnabled: true },
                BgPrepInlineActive: scheduleJobHook is { IsEnabled: true } && bgPrepList != nint.Zero,
                JoinDrainActive: jobListWaitHook is { IsEnabled: true } && poolContext != null,
                PrepareWaitSkipActive: prepareWaitArgPatch is { IsEnabled: true } && prepareWaitNoArgPatch is { IsEnabled: true },
                AllocatorFreeLockActive: allocPoolFreeHook is { IsEnabled: true },
                StagingPoolActive: stagingVTable != null,
                StagingPooledBlocks: pooled);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposing, 1) != 0)
            {
                return;
            }

            RestoreStagingVTable();

            if (cullingClearCountPtr != null)
            {
                NativeMemoryHelper.TryWriteUInt32Code((nint)cullingClearCountPtr, CULLING_FULL_SLOTS);
                cullingClearCountPtr = null;
            }

            DisableAndDisposePatch(ref hotbarBarPatch);
            DisableAndDisposePatch(ref hotbarCrossPatch);
            DisableAndDisposePatch(ref prepareWaitArgPatch);
            DisableAndDisposePatch(ref prepareWaitNoArgPatch);

            DisableHook(syncPosesHook);
            DisableHook(updateAnimHook);
            DisableHook(finishAnimHook);
            DisableHook(charCullHook);
            DisableHook(cellCullHelpHook);
            DisableHook(setupCullHelpHook);
            DisableHook(gatherCmdsHook);
            DisableHook(minionFollowHook);
            DisableHook(scheduleJobHook);
            DisableHook(jobListWaitHook);
            DisableHook(allocPoolFreeHook);

            var drained = WaitForInFlightDrain();
            Thread.Sleep(GRACE_WAIT_MS);

            if (drained)
            {
                DrainStagingBuckets();
                if (charCullShared != null)
                {
                    NativeMemory.Free(charCullShared);
                    charCullShared = null;
                }
            }
            else
            {
                stagingTarget = nint.Zero;
                for (var i = 0; i < stagingBuckets.Length; i++)
                {
                    stagingBuckets[i].Clear();
                }

                DalamudServices.PluginLog.Warning(
                    "[PerformanceOptimization] Skipped freeing hook scratch buffers on unload because workers did not fully drain.");
            }

            DisposeHook(ref syncPosesHook);
            DisposeHook(ref updateAnimHook);
            DisposeHook(ref finishAnimHook);
            DisposeHook(ref charCullHook);
            DisposeHook(ref cellCullHelpHook);
            DisposeHook(ref setupCullHelpHook);
            DisposeHook(ref gatherCmdsHook);
            DisposeHook(ref minionFollowHook);
            DisposeHook(ref scheduleJobHook);
            DisposeHook(ref jobListWaitHook);
            DisposeHook(ref allocPoolFreeHook);

            animTailOriginal = null;
            animMainOnly     = null;
        }

        private void Initialize()
        {
            InitSkeletonSyncDedupe();
            InitAnimTailParallel();
            InitCharacterCullSplit();
            InitCullPerItemClaim();
            InitCullingClearTrim();
            InitGatherUsedCommands();
            InitHiddenHotbarSkip();
            InitHiddenMinionFreeze();
            InitJobSchedulingHooks();
            InitPrepareWaitSkip();
            InitAllocatorFreeLock();
            EnsureDeferredTargets();
        }

        private void InitSkeletonSyncDedupe()
        {
            try
            {
                var addr = (nint)SkeletonHelper.Addresses.SyncModelSpacePoses.Value;
                if (addr == nint.Zero)
                {
                    return;
                }

                syncPosesHook = DalamudServices.Hook.HookFromAddress(addr, (SyncModelSpacePosesDelegate)SyncModelSpacePosesDetour);
                syncPosesHook.Enable();
            }
            catch (Exception ex)
            {
                DisposeHook(ref syncPosesHook);
                DalamudServices.PluginLog.Debug(ex, "[PerformanceOptimization] SkeletonSyncDedupe skipped.");
            }
        }

        private void InitAnimTailParallel()
        {
            if (!layout.IsAnimTailParallelReady)
            {
                return;
            }

            try
            {
                var updateAddr = (nint)Skeleton.Addresses.UpdateAnimations.Value;
                var finishAddr = (nint)Skeleton.Addresses.FinishAnimation.Value;
                var sortedList = Skeleton.SortedSkeletons();
                if (updateAddr == nint.Zero || finishAddr == nint.Zero || sortedList == null)
                {
                    return;
                }

                animHelpPerItem  = (delegate* unmanaged<JobSystem*, void>)layout.AnimHelpPerItemAddress;
                animHelpBlocks   = (delegate* unmanaged<JobSystem*, void>)layout.AnimHelpBlocksAddress;
                animSlopeIkCheck = (delegate* unmanaged<void*, byte>)layout.AnimSlopeIkCheckAddress;
                animMainOnly     = new Skeleton*[sortedList->Entries.Length];

                finishAnimHook = DalamudServices.Hook.HookFromAddress(finishAddr, (FinishAnimationDelegate)FinishAnimationDetour);
                updateAnimHook = DalamudServices.Hook.HookFromAddress(updateAddr, (UpdateAnimationsDelegate)UpdateAnimationsDetour);
                animTailOriginal = (delegate* unmanaged<Skeleton*, float, void>)Marshal.GetFunctionPointerForDelegate(finishAnimHook.Original);

                finishAnimHook.Enable();
                updateAnimHook.Enable();
            }
            catch (Exception ex)
            {
                DisposeHook(ref updateAnimHook);
                DisposeHook(ref finishAnimHook);
                animTailOriginal = null;
                animMainOnly     = null;
                DalamudServices.PluginLog.Debug(ex, "[PerformanceOptimization] AnimTailParallel skipped.");
            }
        }

        private void InitCharacterCullSplit()
        {
            try
            {
                var addr = (nint)CullingManager.Addresses.ExecuteRenderCallbackJob.Value;
                if (addr == nint.Zero)
                {
                    return;
                }

                charCullShared = (CharacterCullShared*)NativeMemory.AllocZeroed((nuint)sizeof(CharacterCullShared));
                charCullHook   = DalamudServices.Hook.HookFromAddress(addr, (ExecuteRenderCallbackJobDelegate)ExecuteRenderCallbackJobDetour);
                charCullHook.Enable();
            }
            catch (Exception ex)
            {
                DisposeHook(ref charCullHook);
                if (charCullShared != null)
                {
                    NativeMemory.Free(charCullShared);
                    charCullShared = null;
                }

                DalamudServices.PluginLog.Debug(ex, "[PerformanceOptimization] CharacterCullSplit skipped.");
            }
        }

        private void InitCullPerItemClaim()
        {
            if (!layout.IsCullPerItemReady)
            {
                return;
            }

            try
            {
                cellCullPerItem   = (delegate* unmanaged<JobSystem*, void>)layout.CellCullPerItemHelpAddress;
                setupCullPerItem  = (delegate* unmanaged<JobSystem*, void>)layout.SetupCullPerItemHelpAddress;
                cellCullHelpHook  = DalamudServices.Hook.HookFromAddress(layout.CellCullBlockHelpAddress, (JobSystemHelpDelegate)CellCullHelpDetour);
                setupCullHelpHook = DalamudServices.Hook.HookFromAddress(layout.SetupCullBlockHelpAddress, (JobSystemHelpDelegate)SetupCullHelpDetour);
                cellCullHelpHook.Enable();
                setupCullHelpHook.Enable();
            }
            catch (Exception ex)
            {
                DisposeHook(ref cellCullHelpHook);
                DisposeHook(ref setupCullHelpHook);
                DalamudServices.PluginLog.Debug(ex, "[PerformanceOptimization] CullPerItemClaim skipped.");
            }
        }

        private void InitCullingClearTrim()
        {
            if (!layout.IsCullingClearTrimReady)
            {
                return;
            }

            var ptr = (uint*)layout.CullingClearCountAddress;
            if (*ptr == CULLING_FULL_SLOTS)
            {
                cullingClearCountPtr = ptr;
            }
        }

        private void InitGatherUsedCommands()
        {
            if (!layout.IsGatherCommandsReady)
            {
                return;
            }

            try
            {
                var addr = (nint)Device.Addresses.GatherCommands.Value;
                if (addr == nint.Zero)
                {
                    return;
                }

                renderCmdMergeSort = (delegate* unmanaged<byte*, byte*, int, int, void>)layout.RenderCommandMergeSortAddress;
                gatherCmdsHook     = DalamudServices.Hook.HookFromAddress(addr, (DeviceGatherCommandsDelegate)DeviceGatherCommandsDetour);
                gatherCmdsHook.Enable();
            }
            catch (Exception ex)
            {
                DisposeHook(ref gatherCmdsHook);
                DalamudServices.PluginLog.Debug(ex, "[PerformanceOptimization] GatherUsedCommands skipped.");
            }
        }

        private void InitHiddenHotbarSkip()
        {
            if (!layout.IsHiddenHotbarSkipReady)
            {
                return;
            }

            var barPatch   = new AtomicCodePatch(layout.HiddenHotbarBarSite, HotbarOrig2, HotbarJump2, requireAtomicQword: false);
            var crossPatch = new AtomicCodePatch(layout.HiddenHotbarCrossSite, HotbarOrig2, HotbarJump2, requireAtomicQword: false);
            if (barPatch.Enable() && crossPatch.Enable())
            {
                hotbarBarPatch   = barPatch;
                hotbarCrossPatch = crossPatch;
                return;
            }

            barPatch.Dispose();
            crossPatch.Dispose();
        }

        private void InitHiddenMinionFreeze()
        {
            try
            {
                var addr = (nint)Companion.Addresses.UpdateFollow.Value;
                if (addr == nint.Zero)
                {
                    return;
                }

                minionFollowHook = DalamudServices.Hook.HookFromAddress(addr, (UpdateFollowDelegate)UpdateFollowDetour);
                minionFollowHook.Enable();
            }
            catch (Exception ex)
            {
                DisposeHook(ref minionFollowHook);
                DalamudServices.PluginLog.Debug(ex, "[PerformanceOptimization] HiddenMinionFreeze skipped.");
            }
        }

        private void InitJobSchedulingHooks()
        {
            try
            {
                var scheduleAddr = (nint)TaskManager.Addresses.ScheduleJobList.Value;
                var waitAddr     = (nint)JobListArgArrayAndIndex.StaticVirtualTablePointer->Wait;
                jobQueue         = JobQueue.Instance();
                jobWaitFunction  = waitAddr;

                if (scheduleAddr != nint.Zero)
                {
                    scheduleJobHook = DalamudServices.Hook.HookFromAddress(scheduleAddr, (ScheduleJobListDelegate)ScheduleJobListDetour);
                    scheduleJobHook.Enable();
                }

                if (waitAddr != nint.Zero && jobQueue != null)
                {
                    jobListWaitHook = DalamudServices.Hook.HookFromAddress(waitAddr, (JobListWaitDelegate)JobListWaitDetour);
                    jobListWaitHook.Enable();
                }
            }
            catch (Exception ex)
            {
                DisposeHook(ref scheduleJobHook);
                DisposeHook(ref jobListWaitHook);
                DalamudServices.PluginLog.Debug(ex, "[PerformanceOptimization] Job scheduling hooks skipped.");
            }
        }

        private void InitPrepareWaitSkip()
        {
            if (!layout.IsPrepareWaitSkipReady)
            {
                return;
            }

            var argPatch   = new AtomicCodePatch(layout.PrepareWaitArgArraySite, PrepareWaitOrig2, PrepareWaitJump2, requireAtomicQword: false);
            var noArgPatch = new AtomicCodePatch(layout.PrepareWaitNoArgSite, PrepareWaitOrig2, PrepareWaitJump2, requireAtomicQword: false);
            if (argPatch.Enable() && noArgPatch.Enable())
            {
                prepareWaitArgPatch   = argPatch;
                prepareWaitNoArgPatch = noArgPatch;
                return;
            }

            argPatch.Dispose();
            noArgPatch.Dispose();
        }

        private void InitAllocatorFreeLock()
        {
            if (!layout.AllocatorPoolFreeVerified)
            {
                return;
            }

            try
            {
                var addr = (nint)AllocatorPool.StaticVirtualTablePointer->Free;
                if (addr == nint.Zero)
                {
                    return;
                }

                allocPoolFreeHook = DalamudServices.Hook.HookFromAddress(addr, (AllocatorPoolFreeDelegate)AllocatorPoolFreeDetour);
                allocPoolFreeHook.Enable();
            }
            catch (Exception ex)
            {
                DisposeHook(ref allocPoolFreeHook);
                DalamudServices.PluginLog.Debug(ex, "[PerformanceOptimization] AllocatorFreeLock skipped.");
            }
        }

        private void EnsureDeferredTargets()
        {
            if (bgPrepList == nint.Zero)
            {
                var renderManager = RenderManager.Instance();
                if (renderManager != null)
                {
                    bgPrepList = (nint)(&renderManager->BGInstancingRenderer.PrepareJobList);
                }
            }

            if (poolContext == null)
            {
                var taskManager = TaskManager.Instance();
                if (taskManager != null)
                {
                    poolContext = (byte*)&taskManager->Pool + POOL_CONTEXT_OFFSET;
                }
            }

            if (stagingVTable == null && !stagingLayoutIncompatible)
            {
                TryAttachStagingPool();
            }
        }

        private void TryAttachStagingPool()
        {
            var manager = AllocatorManager.Instance();
            var allocator = manager == null ? nint.Zero : (nint)manager->TempAllocator;
            if (allocator == nint.Zero)
            {
                return;
            }

            var table = *(nint**)allocator;
            if (table == null)
            {
                return;
            }

            var allocFn = table[AllocAllocateSlot];
            var freeFn  = table[AllocFreeSlot];
            var sizeFn  = table[AllocGetSizeSlot];
            if (!NativeMemoryHelper.VerifyBytes(allocFn, AllocWrapperPrefix) ||
                !NativeMemoryHelper.VerifyBytes(allocFn + AllocWrapperPrefix.Length + sizeof(int), AllocWrapperSuffix) ||
                !NativeMemoryHelper.VerifyBytes(freeFn, FreeWrapperCode) ||
                !NativeMemoryHelper.VerifyBytes(sizeFn, SizeWrapperCode))
            {
                stagingLayoutIncompatible = true;
                return;
            }

            var counterOffset = BinaryPrimitives.ReadInt32LittleEndian(
                new ReadOnlySpan<byte>((void*)(allocFn + AllocWrapperPrefix.Length), sizeof(int)));
            if (counterOffset is <= 0 or > 0x1000)
            {
                stagingLayoutIncompatible = true;
                return;
            }

            stagingAllocCounterOffset = counterOffset;
            stagingTarget             = allocator;
            stagingOrigTerminate      = table[AllocTerminateSlot];
            stagingOrigAlloc          = allocFn;
            stagingOrigFree           = freeFn;
            stagingGetSize            = sizeFn;
            stagingVTable             = table;

            var ok =
                NativeMemoryHelper.TryWritePointer((nint)(table + AllocTerminateSlot), Marshal.GetFunctionPointerForDelegate(stagingTerminateDetour)) &&
                NativeMemoryHelper.TryWritePointer((nint)(table + AllocFreeSlot), Marshal.GetFunctionPointerForDelegate(stagingFreeDetour)) &&
                NativeMemoryHelper.TryWritePointer((nint)(table + AllocAllocateSlot), Marshal.GetFunctionPointerForDelegate(stagingAllocDetour));
            if (!ok)
            {
                RestoreStagingVTable();
                stagingLayoutIncompatible = true;
            }
        }

        private void RestoreStagingVTable()
        {
            var table = stagingVTable;
            if (table == null)
            {
                return;
            }

            NativeMemoryHelper.TryWritePointer((nint)(table + AllocAllocateSlot), stagingOrigAlloc);
            NativeMemoryHelper.TryWritePointer((nint)(table + AllocFreeSlot), stagingOrigFree);
            NativeMemoryHelper.TryWritePointer((nint)(table + AllocTerminateSlot), stagingOrigTerminate);
            stagingVTable = null;
        }

        private void DrainStagingBuckets()
        {
            var allocator = stagingTarget;
            stagingTarget = nint.Zero;
            for (var i = 0; i < stagingBuckets.Length; i++)
            {
                while (stagingBuckets[i].TryPop(out var block))
                {
                    if (allocator != nint.Zero && stagingOrigFree != nint.Zero)
                    {
                        ((delegate* unmanaged<nint, nint, void>)stagingOrigFree)(allocator, block);
                    }
                }
            }
        }

        private void UpdateCullingClearHighWater()
        {
            if (cullingClearCountPtr == null)
            {
                return;
            }

            var manager = CullingManager.Instance();
            var mask    = manager == null ? null : manager->ObjectSlotMask;
            if (mask == null)
            {
                return;
            }

            for (var word = CULLING_MASK_WORDS - 1; word > cullingHighestWord; word--)
            {
                if (mask[word] != 0U)
                {
                    cullingHighestWord = word;
                    break;
                }
            }

            var count = (uint)Math.Min((cullingHighestWord + 2) * CULLING_OBJECTS_PER_WORD, (int)CULLING_FULL_SLOTS);
            if (count != *cullingClearCountPtr)
            {
                NativeMemoryHelper.TryWriteUInt32Code((nint)cullingClearCountPtr, count);
            }
        }

        private void UpdateJoinTuners()
        {
            if (jobListWaitHook is { IsEnabled: true } && poolContext != null)
            {
                var msPerTick = 1000.0 / Stopwatch.Frequency;
                if (activeTuner == joinSpinTuner && joinWaitCount > 0)
                {
                    joinSpinTuner.Record(joinWaitTicks * msPerTick);
                }

                for (var i = 0; i < cullInlineTuners.Length; i++)
                {
                    if (activeTuner == cullInlineTuners[i] && cullGroupRuns[i] > 0)
                    {
                        cullInlineTuners[i].Record(cullGroupTicks[i] * msPerTick);
                    }
                }

                ScheduleNextTuner();
            }

            joinWaitTicks = 0L;
            joinWaitCount = 0;
            Array.Clear(cullGroupTicks);
            Array.Clear(cullGroupRuns);
        }

        private void ScheduleNextTuner()
        {
            if (activeTuner is { Measuring: true })
            {
                return;
            }

            activeTuner = null;
            if (--tunerHoldFrames > 0)
            {
                return;
            }

            var totalTuners = scheduleJobHook is { IsEnabled: true } ? 3 : 1;
            nextTunerIndex  = (nextTunerIndex + 1) % totalTuners;
            tunerHoldFrames = nextTunerIndex == totalTuners - 1 ? JOIN_HOLD_FRAMES : 0;
            activeTuner     = nextTunerIndex == 0 ? joinSpinTuner : cullInlineTuners[nextTunerIndex - 1];
            activeTuner.StartMeasuring();
            Array.Clear(cullKickStart);
        }

        // =========================================================================
        // Detours
        // =========================================================================

        private void SyncModelSpacePosesDetour(Skeleton* first)
        {
            if (lastSyncedFrame == frameCounter)
            {
                return;
            }

            lastSyncedFrame = frameCounter;
            syncPosesHook!.Original(first);
        }

        private void UpdateAnimationsDetour(Skeleton* first, float deltaTime)
        {
            inAnimCore    = true;
            animTailCalls = 0;
            try
            {
                updateAnimHook!.Original(first, deltaTime);
            }
            finally
            {
                inAnimCore = false;
            }
        }

        private void FinishAnimationDetour(Skeleton* skeleton, float deltaTime)
        {
            if (!inAnimCore)
            {
                animTailOriginal(skeleton, deltaTime);
                return;
            }

            if (animTailCalls++ != 0)
            {
                return;
            }

            var count   = *Skeleton.SortedSkeletonCount();
            var entries = Skeleton.SortedSkeletons()->Entries;
            var updater = SkeletonUpdater.Instance();
            if (count <= 0 || count > entries.Length || entries[0].Skeleton != skeleton || updater == null || animMainOnly == null)
            {
                inAnimCore = false;
                animTailOriginal(skeleton, deltaTime);
                return;
            }

            for (int start = 0, end; start < count; start = end)
            {
                var depth = entries[start].Depth;
                for (end = start; end < count && entries[end].Depth == depth; end++)
                {
                }

                if (end - start < ANIM_MIN_PARALLEL)
                {
                    for (var i = start; i < end; i++)
                    {
                        animTailOriginal(entries[i].Skeleton, deltaTime);
                    }
                }
                else
                {
                    RunAnimDepthLevel(updater, entries[start..end], deltaTime);
                }
            }
        }

        private void RunAnimDepthLevel(SkeletonUpdater* updater, Span<Skeleton.SortedSkeleton> level, float deltaTime)
        {
            var jobs      = &updater->UpdaterJobs;
            var mainOnly  = animMainOnly!;
            var mainCount = 0;
            var jobCount  = 0;

            foreach (var entry in level)
            {
                if (SkeletonNeedsMainThread(entry.Skeleton))
                {
                    mainOnly[mainCount++] = entry.Skeleton;
                }
                else
                {
                    updater->AppendSkeleton(entry.Skeleton);
                    jobCount++;
                }
            }

            if (jobCount != 0)
            {
                FlushJobSystemWriters(jobs);
                animTailDeltaTime      = deltaTime;
                jobs->CallbackThisArg  = null;
                jobs->CallbackFunction = (delegate* unmanaged<void*, void*, void>)(delegate* unmanaged<nint, nint*, void>)&AnimTailJobCallback;
                Interlocked.Exchange(ref *(int*)&jobs->NextBlock, 0);
                Interlocked.Exchange(ref *(int*)&jobs->NextItem, 0);

                if (Volatile.Read(ref *(int*)&jobs->BlockCount) != 0)
                {
                    var jobList = (JobListInterface*)jobs->JobList;
                    TaskManager.Instance()->ScheduleJobList(jobList);
                    for (var i = 0; i < mainCount; i++)
                    {
                        animTailOriginal(mainOnly[i], deltaTime);
                    }

                    mainCount = 0;
                    if (jobs->ClaimPerItem)
                    {
                        animHelpPerItem(jobs);
                    }
                    else
                    {
                        animHelpBlocks(jobs);
                    }

                    jobList->Wait();
                }
                else
                {
                    foreach (var entry in level)
                    {
                        if (!SkeletonNeedsMainThread(entry.Skeleton))
                        {
                            animTailOriginal(entry.Skeleton, deltaTime);
                        }
                    }
                }

                jobs->CallbackThisArg  = null;
                jobs->CallbackFunction = null;
                ResetJobSystemWriters(jobs);
                foreach (ref var chunk in jobs->BlockChunks)
                {
                    if (chunk.Value != null)
                    {
                        *chunk.Value = 0U;
                    }
                }

                jobs->BlockCount = 0U;
            }

            for (var i = 0; i < mainCount; i++)
            {
                animTailOriginal(mainOnly[i], deltaTime);
            }
        }

        private bool SkeletonNeedsMainThread(Skeleton* skeleton)
        {
            var slopeIk = skeleton->SlopeIkModule;
            if (slopeIk != null && animSlopeIkCheck(slopeIk) != 0)
            {
                return true;
            }

            for (var i = 0; i < skeleton->PartialSkeletonCount; i++)
            {
                var partial = &skeleton->PartialSkeletons[i];
                if (partial->GetHavokPose(0) != null && partial->AnimationControllersEasedOut.LongCount != 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static void FlushJobSystemWriters(JobSystem* jobs)
        {
            for (var i = 0U; i < jobs->WriterCount; i++)
            {
                var writer = &jobs->Writers[i];
                if (writer->Block != null)
                {
                    *writer->Block = writer->ItemCount;
                }
            }
        }

        private static void ResetJobSystemWriters(JobSystem* jobs)
        {
            FlushJobSystemWriters(jobs);
            for (var i = 0U; i < jobs->WriterCount; i++)
            {
                jobs->Writers[i].ItemCount = 8U;
                jobs->Writers[i].Block     = null;
            }
        }

        [UnmanagedCallersOnly]
        private static void AnimTailJobCallback(nint _, nint* item) =>
            animTailOriginal(*(Skeleton**)item, animTailDeltaTime);

        private long ExecuteRenderCallbackJobDetour(CullingManager* cullingManager, CullJobItem* item)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                var s = charCullShared;
                if (s != null && Volatile.Read(ref disposing) == 0 &&
                    item->Type == CULL_CHARACTER_ITEM_TYPE && item->Count > CULL_CHARACTER_CHUNK &&
                    Interlocked.CompareExchange(ref s->State, 1, 0) == 0)
                {
                    s->CullingManager = cullingManager;
                    s->Item           = *item;
                    s->Total          = (int)item->Count;
                    s->Next           = 0;
                    Volatile.Write(ref s->State, 2);
                    HelpCharacterCull(s);
                    Volatile.Write(ref s->State, 0);
                    return 0L;
                }

                var result = charCullHook!.Original(cullingManager, item);
                if (s != null && Volatile.Read(ref s->State) == 2)
                {
                    HelpCharacterCull(s);
                }

                return result;
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        private void HelpCharacterCull(CharacterCullShared* s)
        {
            var manager = s->CullingManager;
            var local   = s->Item;
            var start   = local.Start;
            var total   = s->Total;
            while (true)
            {
                var idx = Interlocked.Add(ref s->Next, CULL_CHARACTER_CHUNK) - CULL_CHARACTER_CHUNK;
                if (idx >= total)
                {
                    break;
                }

                local.Start = start + (uint)idx;
                local.Count = (uint)Math.Min(CULL_CHARACTER_CHUNK, total - idx);
                charCullHook!.Original(manager, &local);
            }
        }

        private void CellCullHelpDetour(JobSystem* group)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                var manager = CullingManager.Instance();
                if (manager != null && group == &manager->CallbackJobs)
                {
                    cellCullPerItem(group);
                }
                else
                {
                    cellCullHelpHook!.Original(group);
                }
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        private void SetupCullHelpDetour(JobSystem* group)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                var manager = CullingManager.Instance();
                if (manager != null && group == &manager->CullingJobs)
                {
                    setupCullPerItem(group);
                }
                else
                {
                    setupCullHelpHook!.Original(group);
                }
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        private void DeviceGatherCommandsDetour
        (
            Device* device,
            uint    list,
            byte**  cursor,
            uint*   remaining,
            byte**  results,
            uint*   counts,
            uint*   total
        )
        {
            if (*cursor == null)
            {
                gatherCmdsHook!.Original(device, list, cursor, remaining, results, counts, total);
                return;
            }

            var contexts     = device->ContextCount;
            var contextArray = (nint)device->ContextArray;
            *total = 0U;

            for (var i = 0U; i < contexts; i++)
            {
                var context    = contextArray + (nint)(i * Context.StructSize);
                var descriptor = (byte*)(context + CMD_LISTS_OFFSET + (list * CMD_LIST_STRIDE));
                var blocks     = *(uint*)(descriptor + 0x14);
                counts[i]      = 0U;
                if (blocks == 0U)
                {
                    results[i] = null;
                    continue;
                }

                var count       = (blocks * CMD_ENTRIES_PER_BLOCK) - *(uint*)(descriptor + 0x10);
                var destination = *cursor;
                var block       = *(byte**)descriptor;
                var output      = destination;

                for (var b = 1U; b < blocks; b++)
                {
                    Buffer.MemoryCopy(block, output, CMD_BLOCK_SIZE, CMD_BLOCK_SIZE);
                    block   = *(byte**)(block + CMD_NEXT_BLOCK_OFFSET);
                    output += CMD_BLOCK_SIZE;
                }

                var byteLen = (long)count * CMD_ENTRY_SIZE;
                var tail    = byteLen - (output - destination);
                if (tail > 0)
                {
                    Buffer.MemoryCopy(block, output, tail, tail);
                }

                if (count > 1U && !AreCommandsSorted(destination, count))
                {
                    var scratch = destination + ((long)blocks * CMD_BLOCK_SIZE);
                    Buffer.MemoryCopy(destination, scratch, byteLen, byteLen);
                    renderCmdMergeSort(destination, scratch, 0, (int)count - 1);
                }

                counts[i]   = count;
                results[i]  = destination;
                *total     += count;
                *cursor     = destination + byteLen;
                *remaining -= count * CMD_ENTRY_SIZE;
            }
        }

        private static bool AreCommandsSorted(byte* entries, uint count)
        {
            var previous = *(uint*)entries;
            for (var i = 1U; i < count; i++)
            {
                var key = *(uint*)(entries + ((long)i * CMD_ENTRY_SIZE));
                if (key < previous)
                {
                    return false;
                }

                previous = key;
            }

            return true;
        }

        private void UpdateFollowDetour(Companion* companion)
        {
            if ((((GameObject*)companion)->RenderFlags & HIDDEN_MINION_MASK) != VisibilityFlags.None)
            {
                return;
            }

            minionFollowHook!.Original(companion);
        }

        private void ScheduleJobListDetour(TaskManager* taskManager, JobListInterface* jobList)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                var mainTID = Volatile.Read(ref mainThreadID);
                if (mainTID == 0U || NativeMemoryHelper.GetCurrentThreadID() != mainTID)
                {
                    scheduleJobHook!.Original(taskManager, jobList);
                    return;
                }

                if (bgPrepList != nint.Zero && (nint)jobList == bgPrepList)
                {
                    RunJobListInline(taskManager, jobList);
                    return;
                }

                var group = ResolveCullingGroup(jobList);
                if (group < 0)
                {
                    scheduleJobHook!.Original(taskManager, jobList);
                    return;
                }

                if (activeTuner != cullInlineTuners[group])
                {
                    ScheduleOrInlineCullingGroup(taskManager, jobList, group);
                    return;
                }

                var start = Stopwatch.GetTimestamp();
                cullKickStart[group] = 0L;
                ScheduleOrInlineCullingGroup(taskManager, jobList, group);
                cullKickStart[group] = start;
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        private void ScheduleOrInlineCullingGroup(TaskManager* taskManager, JobListInterface* jobList, int group)
        {
            var limit = cullInlineTuners[group].Current;
            if (limit == 0 || !HasAtMostItems((JobSystem*)((JobListArgArrayAndIndex*)jobList)->Object, CullGroupBlockSizes[group], limit))
            {
                scheduleJobHook!.Original(taskManager, jobList);
                return;
            }

            RunJobListInline(taskManager, jobList);
        }

        private static void RunJobListInline(TaskManager* taskManager, JobListInterface* jobList)
        {
            if (jobList->GetTaskCount() == 0U)
            {
                return;
            }

            jobList->Prepare();
            JobListInterface.JobDescriptor descriptor;
            jobList->GetJob(&descriptor);

            var context = (nint)((byte*)&taskManager->Pool + POOL_CONTEXT_OFFSET);
            while (true)
            {
                void* argument = null;
                var remaining  = 0;
                var task = (nint)descriptor.Invoker(descriptor.Object, &descriptor.Function, &argument, &remaining);
                if (task == nint.Zero)
                {
                    break;
                }

                var taskVTable = *(nint**)task;
                if (argument != null)
                {
                    ((delegate* unmanaged<nint, nint, nint, void>)taskVTable[2])(task, context, *(nint*)argument);
                }
                else
                {
                    ((delegate* unmanaged<nint, nint, void>)taskVTable[1])(task, context);
                }

                if (remaining == 0)
                {
                    break;
                }
            }
        }

        private void JobListWaitDetour(JobListArgArrayAndIndex* list)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                var mainTID = Volatile.Read(ref mainThreadID);
                if (mainTID == 0U || poolContext == null ||
                    NativeMemoryHelper.GetCurrentThreadID() != mainTID || !IsParallelGroupList(list))
                {
                    jobListWaitHook!.Original(list);
                    return;
                }

                var measuring = activeTuner;
                var start     = measuring == joinSpinTuner ? Stopwatch.GetTimestamp() : 0L;

                ref var pending = ref list->PendingTasks;
                if (Volatile.Read(ref pending) > 0)
                {
                    DrainQueuedGroupTasks(list);
                }

                var spinUS = joinSpinTuner.Current;
                if (Volatile.Read(ref pending) > 0 && spinUS > 0)
                {
                    var until = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * spinUS / 1_000_000L);
                    while (Volatile.Read(ref pending) > 0 && Stopwatch.GetTimestamp() < until)
                    {
                        Thread.SpinWait(16);
                    }
                }

                jobListWaitHook!.Original(list);

                if (measuring is null)
                {
                    return;
                }

                var end = Stopwatch.GetTimestamp();
                if (measuring == joinSpinTuner)
                {
                    joinWaitTicks += end - start;
                    joinWaitCount++;
                    return;
                }

                var group = ResolveCullingGroup((JobListInterface*)list);
                if (group >= 0 && cullKickStart[group] != 0L)
                {
                    cullGroupTicks[group] += end - cullKickStart[group];
                    cullGroupRuns[group]++;
                    cullKickStart[group] = 0L;
                }
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        private bool IsParallelGroupList(JobListArgArrayAndIndex* list)
        {
            if ((nint)list->VirtualTable->Wait != jobWaitFunction)
            {
                return false;
            }

            var group = (JobSystem*)list->Object;
            var thunk = *(nint*)list->Thunk;
            return group != null && group->JobList == list &&
                   list->CompletionFunction == null && list->CompletionObject == null &&
                   thunk != nint.Zero && *(byte*)thunk == 0xE9;
        }

        private int ResolveCullingGroup(JobListInterface* list)
        {
            var manager = CullingManager.Instance();
            if (manager == null || (nint)((JobListArgArrayAndIndex*)list)->VirtualTable->Wait != jobWaitFunction)
            {
                return -1;
            }

            var group = (JobSystem*)((JobListArgArrayAndIndex*)list)->Object;
            if (group == &manager->CallbackJobs)
            {
                return 0;
            }

            return group == &manager->RenderCallbackJobs ? 1 : -1;
        }

        private static bool HasAtMostItems(JobSystem* group, int blockSize, int limit)
        {
            var blocks = group->BlockCount;
            var items  = 0L;
            for (var block = 0U; block < blocks; block++)
            {
                var chunk = (nint)group->BlockChunks[(int)(block >> 5)].Value;
                items += *(uint*)(chunk + (blockSize * (block & 31)));
                if (items > limit)
                {
                    return false;
                }
            }

            return true;
        }

        private void DrainQueuedGroupTasks(JobListArgArrayAndIndex* list)
        {
            var queueLock = (nint)jobQueue + JobQueueLockOffset;
            while (true)
            {
                void* argument = null;
                var remaining  = 0;
                nint task;

                NativeMemoryHelper.EnterCriticalSection(queueLock);
                try
                {
                    var read  = jobQueue->ReadIndex;
                    var entry = (JobQueue.JobQueueListData*)Unsafe.AsPointer(ref jobQueue->Entries[(int)read]);
                    if (read == jobQueue->WriteIndex || entry->Job.Object != list)
                    {
                        return;
                    }

                    task = (nint)entry->Job.Invoker(list, &entry->Job.Function, &argument, &remaining);
                    if (task == nint.Zero || remaining == 0)
                    {
                        if (entry->CompletionEvent != null)
                        {
                            NativeMemoryHelper.SetEvent(*entry->CompletionEvent);
                        }

                        jobQueue->ReadIndex = (read + 1U) % (uint)jobQueue->Entries.Length;
                    }
                }
                finally
                {
                    NativeMemoryHelper.LeaveCriticalSection(queueLock);
                }

                if (task == nint.Zero)
                {
                    return;
                }

                var taskVTable = *(nint**)task;
                if (argument != null)
                {
                    ((delegate* unmanaged<nint, void*, nint, void>)taskVTable[2])(task, poolContext, *(nint*)argument);
                }
                else
                {
                    ((delegate* unmanaged<nint, void*, void>)taskVTable[1])(task, poolContext);
                }

                if (remaining == 0)
                {
                    return;
                }
            }
        }

        private void AllocatorPoolFreeDetour(nint allocator, nint block)
        {
            if (block == nint.Zero)
            {
                return;
            }

            Interlocked.Increment(ref inFlight);
            try
            {
                var criticalSection = allocator + AllocPoolLockOffset;
                NativeMemoryHelper.EnterCriticalSection(criticalSection);
                if (IsAllocatorPoolSlabBlock(allocator, block))
                {
                    try
                    {
                        allocPoolFreeHook!.Original(allocator, block);
                    }
                    finally
                    {
                        NativeMemoryHelper.LeaveCriticalSection(criticalSection);
                    }

                    return;
                }

                NativeMemoryHelper.LeaveCriticalSection(criticalSection);
                ((AllocatorPool*)allocator)->Backing->Free((void*)block);
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        private static bool IsAllocatorPoolSlabBlock(nint allocator, nint block)
        {
            var pool  = (AllocatorPool*)allocator;
            var page  = block & ~ALLOC_PAGE_MASK;
            var index = *(uint*)(page + ALLOC_PAGE_CHUNK_IDX_OFF);
            if (index >= pool->ChunkCount)
            {
                return false;
            }

            var chunk = *(nint*)((nint)pool->Chunks + ((nint)index * ALLOC_CHUNK_STRIDE) + ALLOC_CHUNK_BLOCK_OFFSET);
            return chunk != nint.Zero && (ulong)(block - chunk) < ALLOC_CHUNK_SIZE;
        }

        private nint StagingAllocDetour(nint allocator, ulong size, ulong alignment)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                var original = (delegate* unmanaged<nint, ulong, ulong, nint>)stagingOrigAlloc;
                if (Volatile.Read(ref disposing) != 0 || allocator != stagingTarget ||
                    alignment > STAGING_ALIGNMENT || size > (1UL << STAGING_MAX_CLASS_SHIFT))
                {
                    return original(allocator, size, alignment);
                }

                var sizeClass = Math.Max(STAGING_MIN_CLASS_SHIFT, BitOperations.Log2(BitOperations.RoundUpToPowerOf2(Math.Max(size, 1UL)))) - STAGING_MIN_CLASS_SHIFT;
                if (stagingBuckets[sizeClass].TryPop(out var block))
                {
                    Interlocked.Increment(ref *(int*)(allocator + stagingAllocCounterOffset));
                    return block;
                }

                return original(allocator, 1UL << (sizeClass + STAGING_MIN_CLASS_SHIFT), STAGING_ALIGNMENT);
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        private void StagingFreeDetour(nint allocator, nint block)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                if (Volatile.Read(ref disposing) == 0 && block != nint.Zero && allocator == stagingTarget &&
                    (block & ((nint)STAGING_ALIGNMENT - 1)) == 0 &&
                    *(ushort*)(block - STAGING_DIRECT_MARKER_OFF) != STAGING_DIRECT_MARKER)
                {
                    var size = ((delegate* unmanaged<nint, nint, ulong>)stagingGetSize)(allocator, block);
                    if (size >= (1UL << STAGING_MIN_CLASS_SHIFT) && size < (2UL << STAGING_MAX_CLASS_SHIFT))
                    {
                        var sizeClass = Math.Min(BitOperations.Log2(size), STAGING_MAX_CLASS_SHIFT) - STAGING_MIN_CLASS_SHIFT;
                        if (stagingBuckets[sizeClass].TryPush(block))
                        {
                            return;
                        }
                    }
                }

                ((delegate* unmanaged<nint, nint, void>)stagingOrigFree)(allocator, block);
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        private void StagingTerminateDetour(nint allocator)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                if (allocator == stagingTarget)
                {
                    stagingTarget = nint.Zero;
                    for (var i = 0; i < stagingBuckets.Length; i++)
                    {
                        stagingBuckets[i].Clear();
                    }
                }

                ((delegate* unmanaged<nint, void>)stagingOrigTerminate)(allocator);
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        private bool WaitForInFlightDrain()
        {
            var deadline = Environment.TickCount64 + DRAIN_TIMEOUT_MS;
            while (Volatile.Read(ref inFlight) > 0)
            {
                if (Environment.TickCount64 >= deadline)
                {
                    return false;
                }

                Thread.Sleep(5);
            }

            return true;
        }

        private static void DisableAndDisposePatch(ref AtomicCodePatch? patch)
        {
            if (patch is null)
            {
                return;
            }

            patch.Dispose();
            patch = null;
        }

        private static void DisableHook<T>(Hook<T>? hook) where T : Delegate
        {
            if (hook is { IsEnabled: true })
            {
                hook.Disable();
            }
        }

        private static void DisposeHook<T>(ref Hook<T>? hook) where T : Delegate
        {
            hook?.Dispose();
            hook = null;
        }
    }
}
