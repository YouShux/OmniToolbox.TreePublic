using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using OmenTools;
using TreeTools.Lifecycle;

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

    private sealed unsafe class DLSSController : IDisposable
    {
        private delegate byte DLSSRangeCallbackDelegate(uint* displaySize, uint* optimal, uint* min, uint* max);
        private delegate byte DLSSCreateFeatureDelegate(Dlss* dlss);
        private delegate byte DLSSEvaluateDelegate(byte* args);

        private readonly Func<EffectiveProfile> profileProvider;
        private readonly ResolvedNativeLayout   nativeLayout;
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
        private bool               forceRecreate       = true;
        private DateTime           lastApplyRequestUTC = DateTime.MinValue;
        private DateTime?          verifyApplyAtUTC;
        private DateTime           nextStatsUTC        = DateTime.UtcNow.AddSeconds(1d);
        private long               selectCalls;
        private long               selectCallsAtApply;
        private (byte Upscale, bool DynamicActive)? lastWatch;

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

        public bool HooksReady { get; }

        public DLSSStatus Status { get; private set; }

        public DLSSController
        (
            Func<EffectiveProfile> profileProvider,
            ResolvedNativeLayout   nativeLayout,
            FeatureLifetime        activation
        )
        {
            this.profileProvider = profileProvider;
            this.nativeLayout    = nativeLayout;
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
                forceRecreate = true;
                pendingApply  = true;
            }
        }

        public void Update(DateTime nowUTC)
        {
            var graphicsConfig = GraphicsConfig.Instance();
            if (graphicsConfig != null)
            {
                var current = (graphicsConfig->GraphicsRezoUpscaleType, graphicsConfig->DynamicRezoActive);
                if (lastWatch is { } prev && prev != current)
                {
                    var profile = profileProvider();
                    if (profile.Mode != DLSSResolutionMode.GameDefault)
                    {
                        pendingApply = true;
                    }
                }

                lastWatch = current;
            }

            // 后台关闭 3D 渲染期间 DLSS 回调不会执行，暂停分辨率重建请求与 3 秒兜底校验，恢复渲染后再执行。
            var renderManager = Manager.Instance();
            if (renderManager != null && renderManager->Is3DRenderingDisabled)
            {
                if (verifyApplyAtUTC.HasValue)
                {
                    verifyApplyAtUTC = null;
                    pendingApply     = true;
                }

                if (nowUTC >= nextStatsUTC)
                {
                    nextStatsUTC = nowUTC.AddSeconds(1d);
                    RefreshStatus();
                }

                return;
            }

            if (pendingApply && HooksReady && (nowUTC - lastApplyRequestUTC).TotalSeconds > 1d &&
                TryRequestResolutionChange(nowUTC))
            {
                pendingApply       = false;
                selectCallsAtApply = Interlocked.Read(ref selectCalls);
                verifyApplyAtUTC   = nowUTC.AddSeconds(3d);
            }

            if (verifyApplyAtUTC is { } verifyAt && nowUTC >= verifyAt)
            {
                verifyApplyAtUTC = null;
                if (Interlocked.Read(ref selectCalls) == selectCallsAtApply &&
                    graphicsConfig != null &&
                    graphicsConfig->GraphicsRezoUpscaleType == 2)
                {
                    var rtm = RenderTargetManager.Instance();
                    var device = Device.Instance();
                    if (rtm != null && device != null && nativeLayout.RTMAppliedHeightOffset is { } appliedHeightOffset)
                    {
                        var appliedHeight = *(ushort*)((byte*)rtm + appliedHeightOffset);
                        if (appliedHeight > 1)
                        {
                            device->RequestResolutionChange = 1;
                            rtm->RenderHeight               = (ushort)(appliedHeight - 1);
                        }
                    }
                }
            }

            if (nowUTC >= nextStatsUTC)
            {
                nextStatsUTC = nowUTC.AddSeconds(1d);
                RefreshStatus();
            }
        }

        private bool TryRequestResolutionChange(DateTime nowUTC)
        {
            var device = Device.Instance();
            if (device == null || RenderTargetManager.Instance() == null)
            {
                return false;
            }

            lastApplyRequestUTC             = nowUTC;
            device->RequestResolutionChange = 1;
            return true;
        }

        private void RefreshStatus()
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
        }

        private bool UpdateSettingsDetour
        (
            Dlss* dlss,
            uint* outputSize,
            bool  unk
        )
        {
            dlssInstance = dlss;
            Interlocked.Increment(ref selectCalls);

            var graphicsConfig = GraphicsConfig.Instance();
            var profile = profileProvider();
            var overrideActive = active && profile.Mode != DLSSResolutionMode.GameDefault &&
                graphicsConfig != null && graphicsConfig->GraphicsRezoUpscaleType == 2;
            var savedRezoScale = 0f;
            var restoredRezoScale = false;

            try
            {
                if (graphicsConfig != null && originalQualityPreset is { } original && !overrideActive)
                {
                    if (graphicsConfig->DlssQuality != original)
                    {
                        graphicsConfig->DlssQuality = original;
                    }

                    if (nativeLayout.DLSSUseRezoScaleOffset is { } restoreScaleOffset)
                    {
                        *((byte*)dlss + restoreScaleOffset) = 0;
                    }
                }

                if (forceRecreate && active && graphicsConfig != null && graphicsConfig->GraphicsRezoUpscaleType == 2)
                {
                    forceRecreate            = false;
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
            var result = rangeCallbackHook!.Original(displaySize, optimal, min, max);
            if (result == 0 || displaySize == null || optimal == null || min == null || max == null)
            {
                return result;
            }

            var profile = profileProvider();
            if (active && profile.Mode != DLSSResolutionMode.GameDefault && profile.LockResolution &&
                optimal[0] != 0U && optimal[1] != 0U)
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
            if (active && profile.ModelPreset != DLSSModelPreset.Game)
            {
                *presetPtr = (int)profile.ModelPreset;
                changed    = true;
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
                if (device != null && RenderTargetManager.Instance() != null)
                {
                    device->RequestResolutionChange = 1;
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
                // 与 FramePerfect 一致：自定义缩放比例映射到最接近的 NGX 质量档位，避免低比例误用 DLAA 重建配置。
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
                DLSSResolutionMode.Quality          => DlssQualityPreset.Quality,
                DLSSResolutionMode.Balanced         => DlssQualityPreset.Balanced,
                DLSSResolutionMode.Performance      => DlssQualityPreset.Performance,
                DLSSResolutionMode.UltraPerformance => DlssQualityPreset.UltraPerformance,
                _                                   => DlssQualityPreset.Automatic
            };
        }

        internal static string FormatExpectedRenderSize
        (
            DLSSResolutionMode mode,
            float              customPercent,
            uint               outWidth,
            uint               outHeight
        )
        {
            if (outWidth == 0U || outHeight == 0U || mode == DLSSResolutionMode.GameDefault)
            {
                return string.Empty;
            }

            var scale = mode switch
            {
                DLSSResolutionMode.DLAA             => 1.0,
                DLSSResolutionMode.Quality          => 2.0 / 3.0,
                DLSSResolutionMode.Balanced         => 0.58,
                DLSSResolutionMode.Performance      => 0.5,
                DLSSResolutionMode.UltraPerformance => 1.0 / 3.0,
                DLSSResolutionMode.Custom           => Math.Clamp(customPercent, 33f, 100f) / 100.0,
                _                                   => 0.0
            };

            return scale > 0.0
                ? $"{Math.Round(outWidth * scale):0}x{Math.Round(outHeight * scale):0}"
                : string.Empty;
        }
    }
}
