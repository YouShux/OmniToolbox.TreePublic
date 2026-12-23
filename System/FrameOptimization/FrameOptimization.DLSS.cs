using System.Diagnostics;
using System.Threading;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using TerraFX.Interop.DirectX;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal readonly record struct DLSSStatus
    (
        bool HooksReady,
        uint RenderWidth,
        uint RenderHeight,
        uint OutputWidth,
        uint OutputHeight,
        bool Stable
    );

    internal enum UnscaledRestoreAction
    {
        None,
        ResetAttempts,
        SetDynamicActiveFlag,
        NudgeRenderHeight,
        RequestResolutionChange
    }

    internal readonly record struct ResolutionLockState
    (
        DLSSResolutionMode Mode,
        float              CustomScale,
        bool               LockResolution,
        uint               OutputHeight,
        uint               RenderHeight,
        ushort             RTMMinRenderHeight,
        ushort             RTMMaxRenderHeight,
        ushort             RTMRenderHeight,
        ushort?            RTMAppliedHeight,
        uint               RTMResolutionHeight,
        uint?              ExactLockedHeight
    );

    private sealed unsafe class DLSSController : IDisposable
    {
        private readonly record struct LockedResolutionTarget
        (
            uint               OutputWidth,
            uint               OutputHeight,
            DLSSResolutionMode Mode,
            float              CustomScaleKey,
            uint               LockedHeight
        );

        private readonly record struct RecoveryEpoch
        (
            uint               OutputWidth,
            uint               OutputHeight,
            DLSSResolutionMode Mode,
            float              CustomScaleKey
        );

        private const int    MAX_RECOVERY_ATTEMPTS          = 3;
        private const int    MAX_UNSCALED_RESTORE_ATTEMPTS  = 2;
        private const uint   EXACT_HEIGHT_TOLERANCE         = 2U;
        private const byte   DLSS_FLAG_PENDING_OR_CREATING  = 0x30;
        private const double APPLY_RETRY_COOLDOWN_SECONDS   = 1.0d;
        private const double VERIFY_APPLY_DELAY_SECONDS     = 1.5d;
        private const double STEADY_CHECK_COOLDOWN_SECONDS  = 1.5d;
        private const double CREATE_BUSY_WAIT_LIMIT_SECONDS = 1.0d;

        private delegate byte DLSSRangeCallbackDelegate(uint* displaySize, uint* optimal, uint* min, uint* max);
        private delegate byte DLSSCreateFeatureDelegate(Dlss* dlss);
        private delegate byte DLSSEvaluateDelegate(byte* args);

        private readonly Func<EffectiveProfile> profileProvider;
        private readonly ResolvedNativeLayout   nativeLayout;
        private readonly FrameGenFrameMailbox?  frameGenMailbox;
        private readonly CASSharpener           sharpener;
        private readonly object                 statsGate = new();

        private Hook<Dlss.Delegates.UpdateSettings>? updateSettingsHook;
        private Hook<DLSSRangeCallbackDelegate>?     rangeCallbackHook;
        private Hook<DLSSCreateFeatureDelegate>?     createFeatureHook;
        private Hook<DLSSEvaluateDelegate>?          evaluateHook;

        private Dlss*              dlssInstance;
        private DlssQualityPreset? originalQualityPreset;
        private bool               active              = true;
        private bool               pendingApply        = true;
        private bool               pendingFullResize;
        private bool               forceRecreate       = true;
        private DateTime           lastApplyRequestUTC     = DateTime.MinValue;
        private DateTime           lastUnscaledRestoreUTC  = DateTime.MinValue;
        private int                unscaledRestoreAttempts;
        private DateTime?          verifyApplyAtUTC;
        private DateTime?          createBusySinceUTC;
        private DateTime           nextStatsUTC        = DateTime.UtcNow.AddSeconds(1d);
        private long               rangeCalls;
        private long               rangeCallsAtApply;
        private (byte Upscale, bool DynamicActive)? lastWatch;
        private LockedResolutionTarget? lockedTarget;
        private RecoveryEpoch?          lastRecoveryEpoch;
        private int                     recoveryAttempts;
        private bool                    wasRenderPaused;
        private volatile bool           loggedIn;
        private DLSSModelPreset         lastAppliedModelPreset;

        private long evalCount;
        private int  sizeChanges;
        private uint currentWidth;
        private uint currentHeight;
        private uint outputWidth;
        private uint outputHeight;
        private uint minWidth = uint.MaxValue;
        private uint minHeight = uint.MaxValue;
        private uint maxWidth;
        private uint maxHeight;
        private long                    lastEvalQPC;
        private volatile CameraSnapshot camera = CameraSnapshot.Default;

        public bool HooksReady { get; }

        public DLSSStatus Status { get; private set; }

        public DLSSController
        (
            Func<EffectiveProfile> profileProvider,
            ResolvedNativeLayout   nativeLayout,
            FeatureLifetime        activation,
            FrameGenFrameMailbox?  frameGenMailbox = null
        )
        {
            this.profileProvider = profileProvider;
            this.nativeLayout    = nativeLayout;
            this.frameGenMailbox = frameGenMailbox;
            lastAppliedModelPreset = profileProvider().ModelPreset;
            loggedIn               = DalamudServices.ClientState.IsLoggedIn;
            sharpener            = new();
            activation.Track(sharpener.CompileTask);

            updateSettingsHook = TryCreateAddressHook(
                nativeLayout.UpdateSettingsAddress,
                (Dlss.Delegates.UpdateSettings)UpdateSettingsDetour,
                "Dlss::UpdateSettings");
            rangeCallbackHook = TryCreateAddressHook(
                nativeLayout.RangeCallbackAddress,
                (DLSSRangeCallbackDelegate)RangeCallbackDetour,
                "RTM::DLSSRangeCallback");
            createFeatureHook = nativeLayout.DLSSPresetOffset.HasValue
                ? TryCreateAddressHook(
                    nativeLayout.CreateFeatureAddress,
                    (DLSSCreateFeatureDelegate)CreateFeatureDetour,
                    "Dlss::CreateFeature")
                : null;
            evaluateHook = TryCreateAddressHook(
                nativeLayout.EvaluateAddress,
                (DLSSEvaluateDelegate)EvaluateDetour,
                "Dlss::Evaluate");

            HooksReady = updateSettingsHook is not null && rangeCallbackHook is not null;
        }

        private static Hook<T>? TryCreateAddressHook<T>
        (
            nint   address,
            T      detour,
            string hookName
        ) where T : Delegate
        {
            if (address == nint.Zero)
            {
                DalamudServices.PluginLog.Warning($"[FrameOptimization] Hook {hookName} skipped: target address is zero.");
                return null;
            }

            Hook<T>? hook = null;
            try
            {
                hook = DalamudServices.Hook.HookFromAddress(address, detour);
                hook.Enable();
                return hook;
            }
            catch (Exception exception)
            {
                hook?.Dispose();
                DalamudServices.PluginLog.Warning(exception, $"[FrameOptimization] Failed to enable hook {hookName} at 0x{address:X}.");
                return null;
            }
        }

        public void OnSettingsChanged(bool rebuild = true)
        {
            if (rebuild)
            {
                lock (statsGate)
                {
                    lockedTarget = null;
                }

                ResetRecoveryState();
                pendingFullResize = false;
                // 仅在需要重设 NGX 创建期预设时强制重建特性；纯画质档位切换走正常缩放请求以免画面闪黑。
                if (profileProvider().ModelPreset != lastAppliedModelPreset)
                {
                    forceRecreate = true;
                }

                pendingApply = true;
            }
        }

        public void Update(DateTime nowUTC)
        {
            if (frameGenMailbox is { Wanted: true } &&
                FrameGenFrameMailbox.TrySampleCamera(out var sampledCamera))
            {
                camera = sampledCamera;
            }

            var graphicsConfig = GraphicsConfig.Instance();
            var isLoggedIn = DalamudServices.ClientState.IsLoggedIn;
            if (!isLoggedIn)
            {
                // 标题与选人界面期间暂停分辨率变更与特性重建，同时恢复此前锁定缩放残留的低分辨率渲染目标。
                loggedIn           = false;
                wasRenderPaused    = true;
                verifyApplyAtUTC   = null;
                createBusySinceUTC = null;
                pendingApply       = false;
                pendingFullResize  = false;
                forceRecreate      = false;
                EnsureUnscaledRestoreIfStuck(nowUTC, graphicsConfig, allowNudgeWhenActive: true);
                if (nowUTC >= nextStatsUTC)
                {
                    nextStatsUTC = nowUTC.AddSeconds(1d);
                    _            = RefreshStatus();
                }

                return;
            }

            if (!loggedIn)
            {
                loggedIn                = true;
                unscaledRestoreAttempts = 0;
                lastUnscaledRestoreUTC  = DateTime.MinValue;
                lock (statsGate)
                {
                    lockedTarget = null;
                }

                ResetRecoveryState();
                pendingFullResize = false;
                forceRecreate     = false;
                pendingApply      = true;
                nextStatsUTC      = nowUTC;
            }

            var profile = profileProvider();
            if (graphicsConfig != null)
            {
                var current = (graphicsConfig->GraphicsRezoUpscaleType, graphicsConfig->DynamicRezoActive);
                if (lastWatch is { } prev && prev != current)
                {
                    ResetRecoveryState();
                    if (profile.Mode != DLSSResolutionMode.GameDefault)
                    {
                        pendingFullResize = false;
                        pendingApply      = true;
                    }
                }

                lastWatch = current;
            }

            // 后台关闭 3D 渲染或过图切换期间 DLSS 回调不稳定，暂停分辨率重建请求与校验，恢复后再执行。
            var renderManager = Manager.Instance();
            var isLoading = DalamudServices.Condition[ConditionFlag.BetweenAreas] ||
                DalamudServices.Condition[ConditionFlag.BetweenAreas51];
            if (renderManager != null && renderManager->Is3DRenderingDisabled || isLoading)
            {
                wasRenderPaused = true;
                if (verifyApplyAtUTC.HasValue)
                {
                    verifyApplyAtUTC  = null;
                    pendingFullResize = false;
                    pendingApply      = true;
                }

                if (nowUTC >= nextStatsUTC)
                {
                    nextStatsUTC = nowUTC.AddSeconds(1d);
                    _            = RefreshStatus();
                }

                return;
            }

            if (wasRenderPaused)
            {
                wasRenderPaused = false;
                ResetRecoveryState();
                nextStatsUTC = nowUTC;
            }

            if (graphicsConfig != null && graphicsConfig->GraphicsRezoUpscaleType == 2)
            {
                if (graphicsConfig->DynamicRezoActive)
                {
                    unscaledRestoreAttempts = 0;
                    lastUnscaledRestoreUTC  = DateTime.MinValue;
                    MarkDynamicActiveFlagIfScaled();
                }
                else
                {
                    EnsureUnscaledRestoreIfStuck(nowUTC, graphicsConfig, allowNudgeWhenActive: false);
                }
            }

            // DynamicRezoActive 为 false 时游戏原生 Dlss::UpdateSettings 会忽略 DlssQuality 并强制 DLAA，待激活后再发起重建。
            var canApply = HooksReady &&
                graphicsConfig != null &&
                graphicsConfig->GraphicsRezoUpscaleType == 2 &&
                (profile.Mode == DLSSResolutionMode.GameDefault || graphicsConfig->DynamicRezoActive);

            if (pendingApply && canApply && (nowUTC - lastApplyRequestUTC).TotalSeconds >= APPLY_RETRY_COOLDOWN_SECONDS)
            {
                // 等待 UpdateSettingsDetour 同步 DlssQuality/Applied，且 NGX 未处于待创建/创建中（Flags 0x10/0x20），再触发范围回调。
                var syncBusy = dlssInstance == null ||
                    forceRecreate ||
                    ((byte)dlssInstance->Flags & DLSS_FLAG_PENDING_OR_CREATING) != 0;
                if (syncBusy)
                {
                    createBusySinceUTC ??= nowUTC;
                }
                else
                {
                    createBusySinceUTC = null;
                }

                if ((!syncBusy || (nowUTC - createBusySinceUTC!.Value).TotalSeconds >= CREATE_BUSY_WAIT_LIMIT_SECONDS) &&
                    TryRequestResolutionChange(nowUTC, profile, pendingFullResize))
                {
                    createBusySinceUTC = null;
                    pendingApply       = false;
                    pendingFullResize  = false;
                    rangeCallsAtApply  = Interlocked.Read(ref rangeCalls);
                    verifyApplyAtUTC   = nowUTC.AddSeconds(VERIFY_APPLY_DELAY_SECONDS);
                }
            }

            if (verifyApplyAtUTC is { } verifyAt && nowUTC >= verifyAt)
            {
                verifyApplyAtUTC = null;
                if (canApply)
                {
                    var rangeStalled = Interlocked.Read(ref rangeCalls) == rangeCallsAtApply;
                    var lockDrifted = TryBuildResolutionLockState(profile, includeEvaluatedHeight: false, out var lockState, out var epoch) &&
                        NeedsResolutionLockReapply(in lockState);
                    if (lockDrifted)
                    {
                        SyncRecoveryEpoch(epoch);
                    }

                    if ((rangeStalled || lockDrifted) && recoveryAttempts < MAX_RECOVERY_ATTEMPTS)
                    {
                        recoveryAttempts++;
                        forceRecreate     = true;
                        pendingFullResize = recoveryAttempts >= 2;
                        pendingApply      = true;
                    }
                    else if (!rangeStalled && !lockDrifted)
                    {
                        recoveryAttempts = 0;
                    }
                }
            }

            if (nowUTC >= nextStatsUTC)
            {
                nextStatsUTC = nowUTC.AddSeconds(1d);
                var hadEvalSamples = RefreshStatus();
                if (hadEvalSamples && !pendingApply && !verifyApplyAtUTC.HasValue && canApply &&
                    (nowUTC - lastApplyRequestUTC).TotalSeconds >= STEADY_CHECK_COOLDOWN_SECONDS &&
                    TryBuildResolutionLockState(profile, hadEvalSamples, out var lockState, out var epoch))
                {
                    SyncRecoveryEpoch(epoch);
                    if (!NeedsResolutionLockReapply(in lockState))
                    {
                        recoveryAttempts = 0;
                    }
                    else if (recoveryAttempts < MAX_RECOVERY_ATTEMPTS)
                    {
                        recoveryAttempts++;
                        forceRecreate     = true;
                        pendingFullResize = recoveryAttempts >= 2;
                        pendingApply      = true;
                    }
                }
            }
        }

        private void ResetRecoveryState()
        {
            recoveryAttempts   = 0;
            lastRecoveryEpoch  = null;
            createBusySinceUTC = null;
        }

        private void SyncRecoveryEpoch(RecoveryEpoch epoch)
        {
            if (lastRecoveryEpoch != epoch)
            {
                lastRecoveryEpoch = epoch;
                recoveryAttempts  = 0;
            }
        }

        internal static bool IsRenderScaledBelowDisplay
        (
            uint   resolutionHeight,
            ushort maxRenderHeight,
            uint   displayHeight
        ) => displayHeight != 0U &&
            (resolutionHeight != 0U && resolutionHeight < displayHeight ||
             maxRenderHeight != 0 && maxRenderHeight < displayHeight);

        internal static bool ShouldLockRangeCallback
        (
            bool               active,
            bool               loggedIn,
            byte               upscaleType,
            bool               dynamicRezoActive,
            DLSSResolutionMode mode,
            bool               lockResolution,
            uint               optimalWidth,
            uint               optimalHeight
        ) => active &&
            loggedIn &&
            upscaleType == 2 &&
            dynamicRezoActive &&
            mode != DLSSResolutionMode.GameDefault &&
            lockResolution &&
            optimalWidth != 0U &&
            optimalHeight != 0U;

        internal static UnscaledRestoreAction DecideUnscaledRestoreAction
        (
            byte   upscaleType,
            bool   dynamicRezoActive,
            bool   allowNudgeWhenActive,
            uint   resolutionHeight,
            ushort maxRenderHeight,
            uint   displayHeight,
            int    attempts,
            double secondsSinceLastAttempt,
            bool   hasDynamicActiveFlagOffset,
            ushort appliedHeight
        )
        {
            if (upscaleType != 2 ||
                dynamicRezoActive && !allowNudgeWhenActive ||
                !IsRenderScaledBelowDisplay(resolutionHeight, maxRenderHeight, displayHeight))
            {
                return UnscaledRestoreAction.ResetAttempts;
            }

            if (attempts >= MAX_UNSCALED_RESTORE_ATTEMPTS ||
                secondsSinceLastAttempt < APPLY_RETRY_COOLDOWN_SECONDS)
            {
                return UnscaledRestoreAction.None;
            }

            if (!dynamicRezoActive)
            {
                return attempts == 0 && hasDynamicActiveFlagOffset
                    ? UnscaledRestoreAction.SetDynamicActiveFlag
                    : UnscaledRestoreAction.RequestResolutionChange;
            }

            return attempts == 0 && appliedHeight > 1
                ? UnscaledRestoreAction.NudgeRenderHeight
                : UnscaledRestoreAction.RequestResolutionChange;
        }

        private void MarkDynamicActiveFlagIfScaled()
        {
            if (nativeLayout.RTMDynamicActiveFlagOffset is not { } flagOffset)
            {
                return;
            }

            var rtm = RenderTargetManager.Instance();
            var device = Device.Instance();
            if (rtm == null || device == null ||
                !IsRenderScaledBelowDisplay(rtm->Resolution_Height, rtm->MaxRenderHeight, device->Height))
            {
                return;
            }

            // 锁定 MaxRenderHeight 后 GetRenderSize 走重置路径会清零该标记，需补置 1 以便切至标题页/过场时原生触发全尺寸恢复。
            var flagPtr = (byte*)rtm + flagOffset;
            if (*flagPtr == 0)
            {
                *flagPtr = 1;
            }
        }

        private void EnsureUnscaledRestoreIfStuck
        (
            DateTime        nowUTC,
            GraphicsConfig* graphicsConfig,
            bool            allowNudgeWhenActive
        )
        {
            if (graphicsConfig == null)
            {
                unscaledRestoreAttempts = 0;
                return;
            }

            var rtm = RenderTargetManager.Instance();
            var device = Device.Instance();
            if (rtm == null || device == null)
            {
                unscaledRestoreAttempts = 0;
                return;
            }

            var appliedHeight = nativeLayout.RTMAppliedHeightOffset is { } appliedHeightOffset
                ? *(ushort*)((byte*)rtm + appliedHeightOffset)
                : (ushort)0;
            var action = DecideUnscaledRestoreAction(
                graphicsConfig->GraphicsRezoUpscaleType,
                graphicsConfig->DynamicRezoActive,
                allowNudgeWhenActive,
                rtm->Resolution_Height,
                rtm->MaxRenderHeight,
                device->Height,
                unscaledRestoreAttempts,
                (nowUTC - lastUnscaledRestoreUTC).TotalSeconds,
                nativeLayout.RTMDynamicActiveFlagOffset.HasValue,
                appliedHeight);

            switch (action)
            {
                case UnscaledRestoreAction.ResetAttempts:
                    unscaledRestoreAttempts = 0;
                    return;
                case UnscaledRestoreAction.None:
                    return;
                case UnscaledRestoreAction.SetDynamicActiveFlag:
                    lastUnscaledRestoreUTC = nowUTC;
                    unscaledRestoreAttempts++;
                    *((byte*)rtm + nativeLayout.RTMDynamicActiveFlagOffset!.Value) = 1;
                    return;
                case UnscaledRestoreAction.NudgeRenderHeight:
                    lastUnscaledRestoreUTC = nowUTC;
                    unscaledRestoreAttempts++;
                    rtm->RenderHeight = ComputeRenderHeightNudge(appliedHeight, device->Height, lockResolution: false, DLSSResolutionMode.GameDefault);
                    return;
                case UnscaledRestoreAction.RequestResolutionChange:
                    lastUnscaledRestoreUTC = nowUTC;
                    unscaledRestoreAttempts++;
                    device->RequestResolutionChange = 1;
                    return;
            }
        }

        private bool TryRequestResolutionChange
        (
            DateTime         nowUTC,
            EffectiveProfile profile,
            bool             fullResize
        )
        {
            var rtm = RenderTargetManager.Instance();
            var device = Device.Instance();
            if (rtm == null || device == null)
            {
                return false;
            }

            lastApplyRequestUTC = nowUTC;

            var graphicsConfig = GraphicsConfig.Instance();
            var appliedHeight = nativeLayout.RTMAppliedHeightOffset is { } appliedHeightOffset
                ? *(ushort*)((byte*)rtm + appliedHeightOffset)
                : (ushort)0;

            // 优先通过 RTM::RenderHeight 差异触发原生动态分辨率回调（Device+0x30），免去整条 SwapChain 重建；重试升级时再走 RequestResolutionChange。
            if (!fullResize && appliedHeight > 1 && graphicsConfig != null && graphicsConfig->DynamicRezoActive)
            {
                rtm->RenderHeight = ComputeRenderHeightNudge(appliedHeight, device->Height, profile.LockResolution, profile.Mode);
                return true;
            }

            device->RequestResolutionChange = 1;
            if (appliedHeight > 1)
            {
                rtm->RenderHeight = ComputeRenderHeightNudge(appliedHeight, device->Height, profile.LockResolution, profile.Mode);
            }

            return true;
        }

        internal static ushort ComputeRenderHeightNudge
        (
            ushort             appliedHeight,
            uint               outputHeight,
            bool               lockResolution,
            DLSSResolutionMode mode
        )
        {
            if ((!lockResolution || mode == DLSSResolutionMode.GameDefault) &&
                outputHeight > 0U &&
                appliedHeight >= outputHeight &&
                appliedHeight < ushort.MaxValue)
            {
                return (ushort)(appliedHeight + 1);
            }

            return appliedHeight > 1 ? (ushort)(appliedHeight - 1) : (ushort)2;
        }

        private bool TryBuildResolutionLockState
        (
            EffectiveProfile        profile,
            bool                    includeEvaluatedHeight,
            out ResolutionLockState state,
            out RecoveryEpoch       epoch
        )
        {
            state = default;
            epoch = default;

            if (!profile.LockResolution || profile.Mode == DLSSResolutionMode.GameDefault)
            {
                return false;
            }

            var rtm = RenderTargetManager.Instance();
            var device = Device.Instance();
            if (rtm == null || device == null)
            {
                return false;
            }

            var status = Status;
            var outW = status.OutputWidth != 0U ? status.OutputWidth : device->Width;
            var outH = status.OutputHeight != 0U ? status.OutputHeight : device->Height;
            var customScaleKey = profile.Mode == DLSSResolutionMode.Custom ? profile.CustomScale : 0f;

            uint? exactLockedHeight = null;
            lock (statsGate)
            {
                if (lockedTarget is { } target &&
                    target.OutputWidth == outW &&
                    target.OutputHeight == outH &&
                    target.Mode == profile.Mode &&
                    MathF.Abs(target.CustomScaleKey - customScaleKey) < 0.0001f)
                {
                    exactLockedHeight = target.LockedHeight;
                }
            }

            ushort? appliedHeight = nativeLayout.RTMAppliedHeightOffset is { } appliedHeightOffset
                ? *(ushort*)((byte*)rtm + appliedHeightOffset)
                : null;

            state = new(
                Mode: profile.Mode,
                CustomScale: profile.CustomScale,
                LockResolution: profile.LockResolution,
                OutputHeight: outH,
                RenderHeight: includeEvaluatedHeight ? status.RenderHeight : 0U,
                RTMMinRenderHeight: rtm->MinRenderHeight,
                RTMMaxRenderHeight: rtm->MaxRenderHeight,
                RTMRenderHeight: rtm->RenderHeight,
                RTMAppliedHeight: appliedHeight,
                RTMResolutionHeight: rtm->Resolution_Height,
                ExactLockedHeight: exactLockedHeight);
            epoch = new(outW, outH, profile.Mode, customScaleKey);
            return true;
        }

        private bool RefreshStatus()
        {
            long count;
            int changes;
            uint curW;
            uint curH;
            uint outW;
            uint outH;
            uint minW;
            uint minH;
            uint maxW;
            uint maxH;

            lock (statsGate)
            {
                count   = evalCount;
                changes = sizeChanges;
                curW    = currentWidth;
                curH    = currentHeight;
                outW    = outputWidth;
                outH    = outputHeight;
                minW    = minWidth;
                minH    = minHeight;
                maxW    = maxWidth;
                maxH    = maxHeight;

                evalCount   = 0L;
                sizeChanges = 0;
                minWidth    = uint.MaxValue;
                minHeight   = uint.MaxValue;
                maxWidth    = 0U;
                maxHeight   = 0U;
            }

            Status = new(
                HooksReady: HooksReady,
                RenderWidth: curW,
                RenderHeight: curH,
                OutputWidth: outW,
                OutputHeight: outH,
                Stable: count > 0L && changes == 0 && minH == maxH && minW == maxW);
            return count > 0L;
        }

        private bool UpdateSettingsDetour
        (
            Dlss* dlss,
            uint* outputSize,
            bool  unk
        )
        {
            dlssInstance = dlss;

            var graphicsConfig = GraphicsConfig.Instance();
            var profile = profileProvider();
            var overrideActive = active && loggedIn && profile.Mode != DLSSResolutionMode.GameDefault &&
                graphicsConfig != null && graphicsConfig->GraphicsRezoUpscaleType == 2;
            var savedRezoScale = 0f;
            var restoredRezoScale = false;

            try
            {
                if (graphicsConfig != null && originalQualityPreset is { } original && !overrideActive)
                {
                    graphicsConfig->DlssQuality = original;

                    if (nativeLayout.DLSSUseRezoScaleOffset is { } restoreScaleOffset)
                    {
                        *((byte*)dlss + restoreScaleOffset) = 0;
                    }
                }

                // 仅在 NGX 未处于待创建/创建中（Flags 0x10/0x20 均清零）时消费 forceRecreate，避免跳过 Applied 同步。
                if (forceRecreate && active && loggedIn && graphicsConfig != null && graphicsConfig->GraphicsRezoUpscaleType == 2 &&
                    (!overrideActive || graphicsConfig->DynamicRezoActive) &&
                    ((byte)dlss->Flags & DLSS_FLAG_PENDING_OR_CREATING) == 0)
                {
                    forceRecreate             = false;
                    dlss->Applied.OutputWidth = uint.MaxValue;
                }

                if (overrideActive && graphicsConfig != null)
                {
                    originalQualityPreset ??= graphicsConfig->DlssQuality;
                    graphicsConfig->DlssQuality = ResolveQualityPreset(profile.Mode, profile.CustomScale);

                    if (nativeLayout.DLSSUseRezoScaleOffset is { } useScaleOffset)
                    {
                        var useCustom = profile.Mode == DLSSResolutionMode.Custom;
                        *((byte*)dlss + useScaleOffset) = useCustom ? (byte)1 : (byte)0;
                        if (useCustom)
                        {
                            savedRezoScale                    = graphicsConfig->GraphicsRezoScale;
                            graphicsConfig->GraphicsRezoScale = profile.CustomScale;
                            restoredRezoScale                 = true;
                        }
                    }
                }
            }
            catch
            {
                // 保持游戏原生流程继续执行。
            }

            try
            {
                return updateSettingsHook!.Original(dlss, outputSize, unk);
            }
            finally
            {
                if (restoredRezoScale && graphicsConfig != null)
                {
                    graphicsConfig->GraphicsRezoScale = savedRezoScale;
                }
            }
        }

        private byte RangeCallbackDetour
        (
            uint* displaySize,
            uint* optimal,
            uint* min,
            uint* max
        )
        {
            Interlocked.Increment(ref rangeCalls);
            var result = rangeCallbackHook!.Original(displaySize, optimal, min, max);
            if (result == 0 || displaySize == null || optimal == null || min == null || max == null)
            {
                return result;
            }

            var graphicsConfig = GraphicsConfig.Instance();
            var profile = profileProvider();
            if (graphicsConfig != null &&
                ShouldLockRangeCallback(
                    active,
                    loggedIn,
                    graphicsConfig->GraphicsRezoUpscaleType,
                    graphicsConfig->DynamicRezoActive,
                    profile.Mode,
                    profile.LockResolution,
                    optimal[0],
                    optimal[1]))
            {
                var lockedHeight = optimal[1];
                if (displaySize[1] != 0U)
                {
                    while (lockedHeight > 1U && (ulong)displaySize[0] * lockedHeight / displaySize[1] > optimal[0])
                    {
                        lockedHeight--;
                    }
                }

                min[0] = max[0] = optimal[0];
                min[1] = max[1] = lockedHeight;

                if (!forceRecreate &&
                    displaySize[0] != 0U && displaySize[1] != 0U &&
                    TryGetExpectedHeightBand(profile.Mode, profile.CustomScale, displaySize[1], out var expectedHeight, out var expectedTolerance) &&
                    !IsHeightOutsideTolerance(lockedHeight, expectedHeight, expectedTolerance))
                {
                    var customScaleKey = profile.Mode == DLSSResolutionMode.Custom ? profile.CustomScale : 0f;
                    lock (statsGate)
                    {
                        lockedTarget = new(displaySize[0], displaySize[1], profile.Mode, customScaleKey, lockedHeight);
                    }
                }
            }

            return result;
        }

        private byte CreateFeatureDetour(Dlss* dlss)
        {
            if (dlss == null || nativeLayout.DLSSPresetOffset is not { } presetOffset)
            {
                return createFeatureHook!.Original(dlss);
            }

            var presetPtr = (int*)((byte*)dlss + presetOffset);
            var originalPreset = *presetPtr;
            var changed = false;
            var profile = profileProvider();
            if (active)
            {
                lastAppliedModelPreset = profile.ModelPreset;
                if (profile.ModelPreset != DLSSModelPreset.Game)
                {
                    *presetPtr = (int)profile.ModelPreset;
                    changed    = true;
                }
            }

            try
            {
                return createFeatureHook!.Original(dlss);
            }
            finally
            {
                if (changed)
                {
                    *presetPtr = originalPreset;
                }
            }
        }

        private byte EvaluateDetour(byte* args)
        {
            if (args == null)
            {
                return evaluateHook!.Original(args);
            }

            var result = evaluateHook!.Original(args);
            if (result != 0 && active && nativeLayout.EvalOutputTextureOffset is { } outTexOffset)
            {
                var outputTexture = *(Texture**)(args + outTexOffset);
                var profile = profileProvider();
                sharpener.Apply(outputTexture, profile.Sharpness);
            }

            if (nativeLayout.EvalRenderDimensionsOffset is { } dimsOffset)
            {
                var renderW = *(uint*)(args + dimsOffset);
                var renderH = *(uint*)(args + dimsOffset + 4);
                var evalDLSS = nativeLayout.EvalDLSSOffset is { } dlssOff
                    ? *(Dlss**)(args + dlssOff)
                    : dlssInstance;
                var outW = evalDLSS != null ? evalDLSS->Requested.OutputWidth : 0U;
                var outH = evalDLSS != null ? evalDLSS->Requested.OutputHeight : 0U;

                if (result != 0 && frameGenMailbox is { Wanted: true } mailbox &&
                    evalDLSS != null && evalDLSS->NgxParameters != null)
                {
                    var nowQPC = Stopwatch.GetTimestamp();
                    var dtMS = lastEvalQPC == 0L ? 16.6f : (float)((nowQPC - lastEvalQPC) * 1000.0 / Stopwatch.Frequency);
                    lastEvalQPC = nowQPC;

                    var ngxParams = (nint)evalDLSS->NgxParameters;
                    var hasDepth = NvNgxD3D12Runtime.IsSuccess(NvNgxParameterProxy.GetVoidPointer(ngxParams, "Depth\0"u8, out var depthPtr)) && depthPtr != null;
                    var hasMV = NvNgxD3D12Runtime.IsSuccess(NvNgxParameterProxy.GetVoidPointer(ngxParams, "MotionVectors\0"u8, out var mvPtr)) && mvPtr != null;
                    if (hasDepth && hasMV)
                    {
                        var subW = NvNgxD3D12Runtime.IsSuccess(NvNgxParameterProxy.GetUInt(ngxParams, "DLSS.Render.Subrect.Dimensions.Width\0"u8, out var wVal)) && wVal != 0U
                            ? wVal
                            : renderW;
                        var subH = NvNgxD3D12Runtime.IsSuccess(NvNgxParameterProxy.GetUInt(ngxParams, "DLSS.Render.Subrect.Dimensions.Height\0"u8, out var hVal)) && hVal != 0U
                            ? hVal
                            : renderH;
                        _ = NvNgxParameterProxy.GetFloat(ngxParams, "Jitter.Offset.X\0"u8, out var jitterX);
                        _ = NvNgxParameterProxy.GetFloat(ngxParams, "Jitter.Offset.Y\0"u8, out var jitterY);
                        _ = NvNgxParameterProxy.GetFloat(ngxParams, "MV.Scale.X\0"u8, out var mvScaleX);
                        _ = NvNgxParameterProxy.GetFloat(ngxParams, "MV.Scale.Y\0"u8, out var mvScaleY);
                        _ = NvNgxParameterProxy.GetInt(ngxParams, "Reset\0"u8, out var resetVal);

                        if (subW != 0U && subH != 0U)
                        {
                            var cam = camera;
                            mailbox.Publish(new FrameGenFrameInputs
                            {
                                Depth              = (ID3D11Texture2D*)depthPtr,
                                MotionVectors      = (ID3D11Texture2D*)mvPtr,
                                RenderWidth        = subW,
                                RenderHeight       = subH,
                                JitterX            = jitterX,
                                JitterY            = jitterY,
                                MotionVectorScaleX = mvScaleX == 0f ? 1f : mvScaleX,
                                MotionVectorScaleY = mvScaleY == 0f ? 1f : mvScaleY,
                                FrameTimeMS        = dtMS,
                                CameraNear         = cam.NearPlane,
                                CameraFar          = cam.FarPlane,
                                CameraFovY         = cam.FovY,
                                InfiniteFar        = cam.InfiniteFar,
                                Reset              = resetVal != 0,
                                CameraPosition     = cam.Position,
                                CameraUp           = cam.Up,
                                CameraRight        = cam.Right,
                                CameraForward      = cam.Forward,
                                ViewMatrix         = cam.ViewMatrix,
                                ProjectionMatrix   = cam.ProjectionMatrix,
                                HasCameraMatrices  = cam.HasMatrices
                            });
                        }
                    }
                }

                lock (statsGate)
                {
                    evalCount++;
                    if ((renderW != currentWidth || renderH != currentHeight) && currentHeight != 0U)
                    {
                        sizeChanges++;
                    }

                    currentWidth  = renderW;
                    currentHeight = renderH;
                    outputWidth   = outW;
                    outputHeight  = outH;

                    if (renderH < minHeight || renderH == minHeight && renderW < minWidth)
                    {
                        minWidth  = renderW;
                        minHeight = renderH;
                    }

                    if (renderH > maxHeight || renderH == maxHeight && renderW > maxWidth)
                    {
                        maxWidth  = renderW;
                        maxHeight = renderH;
                    }
                }
            }

            return result;
        }

        public void Dispose()
        {
            active = false;

            evaluateHook?.Disable();
            createFeatureHook?.Disable();
            rangeCallbackHook?.Disable();
            updateSettingsHook?.Disable();

            try
            {
                var graphicsConfig = GraphicsConfig.Instance();
                if (graphicsConfig != null && originalQualityPreset is { } original)
                {
                    graphicsConfig->DlssQuality = original;
                }

                if (dlssInstance != null)
                {
                    if (nativeLayout.DLSSUseRezoScaleOffset is { } useScaleOffset)
                    {
                        *((byte*)dlssInstance + useScaleOffset) = 0;
                    }

                    dlssInstance->Applied.OutputWidth = uint.MaxValue;
                }

                var device = Device.Instance();
                var rtm = RenderTargetManager.Instance();
                if (device != null && rtm != null)
                {
                    var appliedHeight = nativeLayout.RTMAppliedHeightOffset is { } appliedHeightOffset
                        ? *(ushort*)((byte*)rtm + appliedHeightOffset)
                        : (ushort)0;
                    if (appliedHeight > 1 && graphicsConfig != null && graphicsConfig->DynamicRezoActive)
                    {
                        rtm->RenderHeight = ComputeRenderHeightNudge(appliedHeight, device->Height, lockResolution: false, DLSSResolutionMode.GameDefault);
                    }
                    else
                    {
                        device->RequestResolutionChange = 1;
                    }
                }
            }
            catch
            {
                // 停用阶段忽略原生状态恢复异常。
            }

            sharpener.Dispose();

            evaluateHook?.Dispose();
            createFeatureHook?.Dispose();
            rangeCallbackHook?.Dispose();
            updateSettingsHook?.Dispose();

            evaluateHook       = null;
            createFeatureHook  = null;
            rangeCallbackHook  = null;
            updateSettingsHook = null;
        }

        private static DlssQualityPreset ResolveQualityPreset
        (
            DLSSResolutionMode mode,
            float              customScale
        )
        {
            if (mode == DLSSResolutionMode.Custom)
            {
                // 自定义缩放比例映射到最接近的 NGX 质量档位，避免低比例误用 DLAA 重建配置。
                if (customScale >= 0.95f)
                {
                    return DlssQualityPreset.DLAA;
                }

                if (customScale >= 0.62f)
                {
                    return DlssQualityPreset.Quality;
                }

                if (customScale >= 0.54f)
                {
                    return DlssQualityPreset.Balanced;
                }

                if (customScale >= 0.42f)
                {
                    return DlssQualityPreset.Performance;
                }

                return DlssQualityPreset.UltraPerformance;
            }

            return mode switch
            {
                DLSSResolutionMode.DLAA             => DlssQualityPreset.DLAA,
                DLSSResolutionMode.Supersample125   => DlssQualityPreset.DLAA,
                DLSSResolutionMode.Supersample150   => DlssQualityPreset.DLAA,
                DLSSResolutionMode.Supersample175   => DlssQualityPreset.DLAA,
                DLSSResolutionMode.Supersample200   => DlssQualityPreset.DLAA,
                DLSSResolutionMode.Quality          => DlssQualityPreset.Quality,
                DLSSResolutionMode.Balanced         => DlssQualityPreset.Balanced,
                DLSSResolutionMode.Performance      => DlssQualityPreset.Performance,
                DLSSResolutionMode.UltraPerformance => DlssQualityPreset.UltraPerformance,
                _                                   => DlssQualityPreset.Automatic
            };
        }

        internal static bool NeedsResolutionLockReapply(in ResolutionLockState state)
        {
            if (!state.LockResolution || state.Mode == DLSSResolutionMode.GameDefault)
            {
                return false;
            }

            if (state.RTMMinRenderHeight != 0 && state.RTMMaxRenderHeight != 0 &&
                state.RTMMinRenderHeight != state.RTMMaxRenderHeight)
            {
                return true;
            }

            var hasExpectedBand = TryGetExpectedHeightBand(
                state.Mode,
                state.CustomScale,
                state.OutputHeight,
                out var expectedHeight,
                out var expectedTolerance);

            uint targetHeight;
            uint tolerance;
            if (state.ExactLockedHeight is { } exactHeight && exactHeight != 0U &&
                (!hasExpectedBand || !IsHeightOutsideTolerance(exactHeight, expectedHeight, expectedTolerance)))
            {
                targetHeight = exactHeight;
                tolerance    = EXACT_HEIGHT_TOLERANCE;
            }
            else if (hasExpectedBand)
            {
                targetHeight = expectedHeight;
                tolerance    = expectedTolerance;
            }
            else
            {
                return false;
            }

            return IsHeightOutsideTolerance(state.RTMMaxRenderHeight, targetHeight, tolerance) ||
                IsHeightOutsideTolerance(state.RTMRenderHeight, targetHeight, tolerance) ||
                state.RTMAppliedHeight is { } appliedHeight &&
                IsHeightOutsideTolerance(appliedHeight, targetHeight, tolerance) ||
                IsHeightOutsideTolerance(state.RTMResolutionHeight, targetHeight, tolerance) ||
                IsHeightOutsideTolerance(state.RenderHeight, targetHeight, tolerance);
        }

        private static bool TryGetExpectedHeightBand
        (
            DLSSResolutionMode mode,
            float              customScale,
            uint               outputHeight,
            out uint           expectedHeight,
            out uint           tolerance
        )
        {
            expectedHeight = 0U;
            tolerance      = 0U;
            if (outputHeight == 0U)
            {
                return false;
            }

            var expectedScale = Math.Min(GetExpectedRenderScale(mode, customScale), 1.0);
            if (expectedScale <= 0.0)
            {
                return false;
            }

            expectedHeight = (uint)Math.Max(1.0, Math.Round(outputHeight * expectedScale));
            tolerance      = Math.Max(8U, (uint)Math.Ceiling(outputHeight * 0.02));
            return true;
        }

        private static bool IsHeightOutsideTolerance
        (
            uint actualHeight,
            uint expectedHeight,
            uint tolerance
        )
        {
            if (actualHeight == 0U)
            {
                return false;
            }

            var diff = actualHeight >= expectedHeight
                ? actualHeight - expectedHeight
                : expectedHeight - actualHeight;
            return diff > tolerance;
        }

        internal static double GetExpectedRenderScale
        (
            DLSSResolutionMode mode,
            float              customScale
        ) => mode switch
        {
            DLSSResolutionMode.DLAA             => 1.0,
            DLSSResolutionMode.Quality          => 2.0 / 3.0,
            DLSSResolutionMode.Balanced         => 0.58,
            DLSSResolutionMode.Performance      => 0.5,
            DLSSResolutionMode.UltraPerformance => 1.0 / 3.0,
            DLSSResolutionMode.Supersample125   => 1.25,
            DLSSResolutionMode.Supersample150   => 1.5,
            DLSSResolutionMode.Supersample175   => 1.75,
            DLSSResolutionMode.Supersample200   => 2.0,
            DLSSResolutionMode.Custom           => Math.Clamp(customScale, 0.33f, 1.0f),
            _                                   => 0.0
        };

        internal static string FormatExpectedRenderSize
        (
            DLSSResolutionMode mode,
            float              customPercent,
            uint               outWidth,
            uint               outHeight,
            bool               allowSupersample = true
        )
        {
            if (outWidth == 0U || outHeight == 0U || mode == DLSSResolutionMode.GameDefault)
            {
                return string.Empty;
            }

            var scale = GetExpectedRenderScale(mode, customPercent / 100f);
            if (!allowSupersample)
            {
                scale = Math.Min(scale, 1.0);
            }

            return scale > 0.0
                ? $"{Math.Round(outWidth * scale):0}x{Math.Round(outHeight * scale):0}"
                : string.Empty;
        }
    }
}
