using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using OmenTools;
using OmenTools.Interop.Game.Models;
using TerraFX.Interop.DirectX;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    private sealed unsafe class NGXParameterStore : IDisposable
    {
        public const int NGX_SUCCESS = 1;
        public const int NGX_FAIL    = unchecked((int)0xBAD00000);

        private const int VTABLE_SLOTS = 17;

        private delegate void SetPointerDelegate(nint self, nint name, nint value);
        private delegate void SetIntDelegate(nint self, nint name, int value);
        private delegate void SetUIntDelegate(nint self, nint name, uint value);
        private delegate void SetDoubleDelegate(nint self, nint name, double value);
        private delegate void SetFloatDelegate(nint self, nint name, float value);
        private delegate void SetULongDelegate(nint self, nint name, ulong value);
        private delegate int  GetPointerDelegate(nint self, nint name, nint* value);
        private delegate int  GetIntDelegate(nint self, nint name, int* value);
        private delegate int  GetUIntDelegate(nint self, nint name, uint* value);
        private delegate int  GetDoubleDelegate(nint self, nint name, double* value);
        private delegate int  GetFloatDelegate(nint self, nint name, float* value);
        private delegate int  GetULongDelegate(nint self, nint name, ulong* value);
        private delegate void ResetDelegate(nint self);

        private readonly Dictionary<string, double> numbers   = new(StringComparer.Ordinal);
        private readonly Dictionary<string, nint>   pointers  = new(StringComparer.Ordinal);
        private readonly List<Delegate>             keepAlive = [];
        private readonly object                     storeGate = new();
        private nint                                allocation;

        public nint Address => allocation;

        public NGXParameterStore()
        {
            allocation = Marshal.AllocHGlobal(8 + VTABLE_SLOTS * 8);
            var vtable = (nint*)(allocation + 8);
            *(nint*)allocation = (nint)vtable;

            vtable[0]  = Pin<SetPointerDelegate>((_, n, v) => SetPointer(n, v));
            vtable[1]  = Pin<SetPointerDelegate>((_, n, v) => SetPointer(n, v));
            vtable[2]  = Pin<SetPointerDelegate>((_, n, v) => SetPointer(n, v));
            vtable[3]  = Pin<SetIntDelegate>((_, n, v) => SetNumber(n, v));
            vtable[4]  = Pin<SetUIntDelegate>((_, n, v) => SetNumber(n, v));
            vtable[5]  = Pin<SetDoubleDelegate>((_, n, v) => SetNumber(n, v));
            vtable[6]  = Pin<SetFloatDelegate>((_, n, v) => SetNumber(n, v));
            vtable[7]  = Pin<SetULongDelegate>((_, n, v) => SetNumber(n, v));
            vtable[8]  = Pin<GetPointerDelegate>((_, n, v) => TryGetPointer(n, out var p) ? WriteOut(v, p) : NGX_FAIL);
            vtable[9]  = Pin<GetPointerDelegate>((_, n, v) => TryGetPointer(n, out var p) ? WriteOut(v, p) : NGX_FAIL);
            vtable[10] = Pin<GetPointerDelegate>((_, n, v) => TryGetPointer(n, out var p) ? WriteOut(v, p) : NGX_FAIL);
            vtable[11] = Pin<GetIntDelegate>((_, n, v) => TryGetNumber(n, out var x) ? WriteOut(v, (int)x) : NGX_FAIL);
            vtable[12] = Pin<GetUIntDelegate>((_, n, v) => TryGetNumber(n, out var x) ? WriteOut(v, (uint)x) : NGX_FAIL);
            vtable[13] = Pin<GetDoubleDelegate>((_, n, v) => TryGetNumber(n, out var x) ? WriteOut(v, x) : NGX_FAIL);
            vtable[14] = Pin<GetFloatDelegate>((_, n, v) => TryGetNumber(n, out var x) ? WriteOut(v, (float)x) : NGX_FAIL);
            vtable[15] = Pin<GetULongDelegate>((_, n, v) => TryGetNumber(n, out var x) ? WriteOut(v, (ulong)x) : NGX_FAIL);
            vtable[16] = Pin<ResetDelegate>(static _ => { });
        }

        public nint Pin<T>(T callback) where T : Delegate
        {
            keepAlive.Add(callback);
            return Marshal.GetFunctionPointerForDelegate(callback);
        }

        public double GetNumber(string key)
        {
            lock (storeGate)
            {
                return numbers.GetValueOrDefault(key);
            }
        }

        public nint GetPointer(string key)
        {
            lock (storeGate)
            {
                return pointers.GetValueOrDefault(key);
            }
        }

        public void SetNumber
        (
            string key,
            double value
        )
        {
            lock (storeGate)
            {
                numbers[key] = value;
            }
        }

        public void SetPointer
        (
            string key,
            nint   value
        )
        {
            lock (storeGate)
            {
                pointers[key] = value;
            }
        }

        private void SetNumber
        (
            nint   namePtr,
            double value
        )
        {
            if (Marshal.PtrToStringAnsi(namePtr) is { } key)
            {
                SetNumber(key, value);
            }
        }

        private void SetPointer
        (
            nint namePtr,
            nint value
        )
        {
            if (Marshal.PtrToStringAnsi(namePtr) is { } key)
            {
                SetPointer(key, value);
            }
        }

        private bool TryGetNumber
        (
            nint       namePtr,
            out double value
        )
        {
            value = 0.0;
            if (Marshal.PtrToStringAnsi(namePtr) is not { } key)
            {
                return false;
            }

            lock (storeGate)
            {
                return numbers.TryGetValue(key, out value);
            }
        }

        private bool TryGetPointer
        (
            nint     namePtr,
            out nint value
        )
        {
            value = nint.Zero;
            if (Marshal.PtrToStringAnsi(namePtr) is not { } key)
            {
                return false;
            }

            lock (storeGate)
            {
                return pointers.TryGetValue(key, out value);
            }
        }

        private static int WriteOut<T>
        (
            T* target,
            T  value
        ) where T : unmanaged
        {
            if (target == null)
            {
                return NGX_FAIL;
            }

            *target = value;
            return NGX_SUCCESS;
        }

        public void Dispose()
        {
            if (allocation != nint.Zero)
            {
                Marshal.FreeHGlobal(allocation);
                allocation = nint.Zero;
            }

            keepAlive.Clear();
        }
    }

    private sealed unsafe class TemporalShimController : IDisposable
    {
        private static readonly CompSig NGXInitSig = new(
            "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 41 57");
        private delegate int NGXInitDelegate(ulong appID, nint path, nint device, nint featureInfo, int version);

        private static readonly CompSig NGXCapabilitiesSig = new(
            "E8 ?? ?? ?? ?? 25 ?? ?? ?? ?? 3D ?? ?? ?? ?? 0F 84");
        private delegate int NGXCapabilitiesDelegate(nint* outParameters);

        private static readonly CompSig NGXCreateSig = new(
            "E8 ?? ?? ?? ?? 4D 8B 46 ?? 33 D2");
        private delegate int NGXCreateDelegate(ID3D11DeviceContext* context, int feature, nint parameters, nint* outHandle);

        private static readonly CompSig NGXEvaluateSig = new(
            "48 83 EC ?? 48 8B C1 48 8B 0D ?? ?? ?? ?? 48 85 C9 75");
        private delegate int NGXEvaluateDelegate(ID3D11DeviceContext* context, nint handle, nint parameters, nint progress);

        private static readonly CompSig NGXReleaseSig = new(
            "E8 ?? ?? ?? ?? 0F B6 83 ?? ?? ?? ?? 48 89 AB");
        private delegate int NGXHandleDelegate(nint handle);

        private static readonly CompSig NGXDestroyParametersSig = new(
            "E8 ?? ?? ?? ?? 33 C9 E8 ?? ?? ?? ?? 80 A7");

        private static readonly CompSig NGXShutdownSig = new(
            "E8 ?? ?? ?? ?? 80 A3 ?? ?? ?? ?? ?? 48 8B 8B");

        private static readonly CompSig MemAllocSig = new(
            "E8 ?? ?? ?? ?? 48 8B D8 41 B8");
        private delegate nint MemAllocDelegate(ulong size, ulong alignment, ulong flags);

        private delegate int OptimalSettingsDelegate(nint parameters);

        private enum ShimState
        {
            Idle,
            Active,
            Releasing
        }

        private readonly record struct UpscalerKey
        (
            nint           Device,
            UpscaleBackend Backend,
            uint           MaxRenderWidth,
            uint           MaxRenderHeight,
            uint           OutputWidth,
            uint           OutputHeight,
            bool           LockResolution
        );

        private const byte   UPSCALE_TYPE_FSR            = 1;
        private const byte   UPSCALE_TYPE_DLSS           = 2;
        private const byte   DLSS_FLAG_PENDING_OR_CREATE = 0x30;
        private const uint   SYSTEM_OPTION_FSR           = 0U;
        private const int    RESET_FRAMES_START = 3;
        private const int    RELEASE_FRAMES     = 3;
        private const int    MAX_REJECTIONS     = 10;
        private const int    MAX_RESTARTS       = 3;
        private const double RESTART_WINDOW_SEC = 60.0;

        private readonly string?                xessDLLPath;
        private readonly Func<EffectiveProfile> profileProvider;
        private readonly ResolvedNativeLayout   nativeLayout;
        private readonly NGXParameterStore      parameters = new();
        private readonly FSREffectMask          effectMask = new();
        private readonly object                 upscalerGate = new();
        private readonly object                 statsGate    = new();
        private readonly List<IDisposable>      retired      = [];
        private readonly Queue<long>            restartTicks = new();

        private readonly Hook<NGXInitDelegate>?         initHook;
        private readonly Hook<NGXCapabilitiesDelegate>? capabilitiesHook;
        private readonly Hook<NGXCreateDelegate>?       createHook;
        private readonly Hook<NGXEvaluateDelegate>?     evaluateHook;
        private readonly Hook<NGXHandleDelegate>?       releaseHook;
        private readonly Hook<NGXHandleDelegate>?       destroyParametersHook;
        private readonly Hook<NGXHandleDelegate>?       shutdownHook;
        private readonly MemAllocDelegate?              memAlloc;
        private readonly nint                           fakeFeatureHandle = Marshal.AllocHGlobal(16);

        private volatile ShimState state = ShimState.Idle;
        private bool               hooksEnabled;
        private bool               stopping;
        private int                releaseFramesLeft;
        private int                rejections;

        private volatile float  desiredRenderScale;
        private volatile bool   lockResolution = true;
        private volatile bool   sharpen        = true;
        private volatile float  sharpness      = 0.4f;
        private volatile int    resetFrames;
        private volatile float  cameraNear = 0.1f;
        private volatile float  cameraFar  = 1000.0f;
        private volatile float  cameraFov  = 1.0f;
        private volatile bool   infiniteFar;
        private volatile bool   needFeatureRecreate;
        private volatile string? renderThreadFailure;
        private (DLSSResolutionMode Mode, float Scale, bool Lock)? failedProfileKey;

        private int  requestedRenderHeight;
        private byte savedFlags;
        private nint savedParameters;
        private nint savedFeature;
        private nint savedRenderSizeCallback;

        private ITemporalUpscaler? upscaler;
        private UpscalerKey?       createdKey;
        private long          lastEvaluateQPC;
        private bool          loggedEvaluateError;
        private bool          loggedMissingInputs;

        private DateTime nextStatsUTC = DateTime.UtcNow.AddSeconds(1d);
        private long     evalCount;
        private int      sizeChanges;
        private uint     currentWidth;
        private uint     currentHeight;
        private uint     outputWidth;
        private uint     outputHeight;
        private uint     minWidth  = uint.MaxValue;
        private uint     minHeight = uint.MaxValue;
        private uint     maxWidth;
        private uint     maxHeight;

        public UpscaleBackend Backend { get; }

        public bool HooksReady { get; }

        public bool IsStopped => stopping && state == ShimState.Idle;

        public DLSSStatus Status { get; private set; }

        public string? LastError { get; private set; }

        public bool DriverOldWarning { get; private set; }

        private string BackendTag => Backend == UpscaleBackend.IntelXeSS ? "Intel XeSS" : "FSR 3.1";

        public TemporalShimController
        (
            UpscaleBackend         backend,
            string?                xessDLLPath,
            Func<EffectiveProfile> profileProvider,
            ResolvedNativeLayout   nativeLayout
        )
        {
            Backend              = backend;
            this.xessDLLPath     = xessDLLPath;
            this.profileProvider = profileProvider;
            this.nativeLayout    = nativeLayout;

            parameters.SetNumber("SuperSampling.Available", 1);
            parameters.SetNumber("SuperSampling.NeedsUpdatedDriver", 0);
            parameters.SetNumber("SuperSampling.MinDriverVersionMajor", 0);
            parameters.SetNumber("SuperSampling.MinDriverVersionMinor", 0);
            parameters.SetNumber("SuperSampling.FeatureInitResult", 1);
            parameters.SetPointer("DLSSOptimalSettingsCallback", parameters.Pin<OptimalSettingsDelegate>(OptimalSettingsDetour));

            try
            {
                if (nativeLayout.RangeCallbackAddress == nint.Zero || Dlss.MemberFunctionPointers.Ctor == null)
                {
                    return;
                }

                initHook              = NGXInitSig.GetHook<NGXInitDelegate>(static (_, _, _, _, _) => NGXParameterStore.NGX_SUCCESS);
                capabilitiesHook      = NGXCapabilitiesSig.GetHook<NGXCapabilitiesDelegate>(CapabilitiesDetour);
                createHook            = NGXCreateSig.GetHook<NGXCreateDelegate>(CreateDetour);
                evaluateHook          = NGXEvaluateSig.GetHook<NGXEvaluateDelegate>(EvaluateDetour);
                releaseHook           = NGXReleaseSig.GetHook<NGXHandleDelegate>(ReleaseDetour);
                destroyParametersHook = NGXDestroyParametersSig.GetHook<NGXHandleDelegate>(DestroyParametersDetour);
                shutdownHook          = NGXShutdownSig.GetHook<NGXHandleDelegate>(static _ => NGXParameterStore.NGX_SUCCESS);
                memAlloc              = MemAllocSig.GetDelegate<MemAllocDelegate>();

                HooksReady = true;
                Status     = new(true, 0U, 0U, 0U, 0U, false);
            }
            catch (Exception exception)
            {
                DalamudServices.PluginLog.Warning(exception, $"[FrameOptimization] {BackendTag} NGX shim hooks unavailable for current client build.");
            }
        }

        public void OnSettingsChanged(bool rebuild = true)
        {
            failedProfileKey = null;
            LastError        = null;
            if (rebuild)
            {
                desiredRenderScale = 0f;
                resetFrames        = RESET_FRAMES_START;
            }
        }

        public void BeginStop()
        {
            stopping = true;
            effectMask.Configure(false, 0f);
            if (state == ShimState.Active)
            {
                BeginRelease();
            }
        }

        public void Update(DateTime nowUTC)
        {
            if (!HooksReady)
            {
                return;
            }

            if (stopping)
            {
                if (state == ShimState.Releasing && --releaseFramesLeft <= 0)
                {
                    FinishRelease();
                }

                return;
            }

            var profile = profileProvider();
            var profileKey = (profile.Mode, profile.CustomScalePercent, profile.LockResolution);
            if (failedProfileKey.HasValue && failedProfileKey.Value != profileKey)
            {
                failedProfileKey = null;
                LastError        = null;
            }

            var isLoading = DalamudServices.Condition[ConditionFlag.BetweenAreas] ||
                DalamudServices.Condition[ConditionFlag.BetweenAreas51];
            var renderManager = Manager.Instance();
            var renderPaused = renderManager != null && renderManager->Is3DRenderingDisabled || isLoading;

            var systemIsFSR = DalamudServices.GameConfig.System.TryGetUInt(GameSettingsManager.KEY_UPSCALE_TYPE, out var sysVal) &&
                sysVal == SYSTEM_OPTION_FSR;
            var wanted = profile.Mode != DLSSResolutionMode.GameDefault && systemIsFSR;

            effectMask.Configure(state == ShimState.Active && Status.OutputHeight != 0U, profile.EffectResponsiveness);

            if (renderThreadFailure is { } failure && state == ShimState.Active)
            {
                renderThreadFailure = null;
                if (TryRestart(failure))
                {
                    return;
                }

                failedProfileKey = profileKey;
                LastError        = failure;
                BeginRelease();
                return;
            }

            if (!renderPaused)
            {
                switch (state)
                {
                    case ShimState.Idle when wanted && !failedProfileKey.HasValue:
                        Activate();
                        break;
                    case ShimState.Active when !wanted:
                        BeginRelease();
                        break;
                    case ShimState.Active:
                        KeepActive(in profile);
                        break;
                    case ShimState.Releasing when --releaseFramesLeft <= 0:
                        FinishRelease();
                        break;
                }
            }

            if (nowUTC >= nextStatsUTC)
            {
                nextStatsUTC = nowUTC.AddSeconds(1d);
                RefreshStatus();
            }
        }

        private void Activate()
        {
            var postEffects = PostEffectManager.Instance();
            var rtm = RenderTargetManager.Instance();
            if (postEffects == null || rtm == null || memAlloc is null)
            {
                return;
            }

            var dlss = postEffects->Dlss;
            if (dlss == null)
            {
                var allocated = (Dlss*)memAlloc((ulong)sizeof(Dlss), 0UL, 0UL);
                if (allocated == null)
                {
                    return;
                }

                allocated->Ctor();
                postEffects->Dlss = allocated;
                dlss              = allocated;
            }
            else if (((byte)dlss->Flags & DLSS_FLAG_PENDING_OR_CREATE) != 0)
            {
                // 等待此前原生 DLSS 排队的创建命令结束，避免垫片激活与在途原生 NGX_Create 竞争。
                return;
            }

            savedFlags              = (byte)((byte)dlss->Flags & 0x03);
            savedParameters         = (nint)dlss->NgxParameters;
            savedFeature            = (nint)dlss->NgxFeature;
            dlss->Flags             = (DlssFlags)((byte)dlss->Flags & 0xFE);
            dlss->NgxParameters     = (void*)parameters.Address;
            InvalidateDLSSFeature(dlss);

            savedRenderSizeCallback = (nint)rtm->RenderSizeCallback;
            rtm->RenderSizeCallback = (delegate* unmanaged<uint*, uint*, uint*, uint*, bool>)nativeLayout.RangeCallbackAddress;

            renderThreadFailure     = null;
            needFeatureRecreate     = false;
            LastError               = null;
            loggedEvaluateError     = false;
            loggedMissingInputs     = false;
            SetHooksEnabled(true);
            rejections              = 0;
            desiredRenderScale      = 0f;
            requestedRenderHeight   = 0;
            resetFrames             = RESET_FRAMES_START;
            state                   = ShimState.Active;
            KeepActive(profileProvider());
        }

        private void KeepActive(in EffectiveProfile profile)
        {
            var graphics = GraphicsConfig.Instance();
            var postEffects = PostEffectManager.Instance();
            var rtm = RenderTargetManager.Instance();
            var device = Device.Instance();
            if (graphics == null || postEffects == null || rtm == null || device == null)
            {
                return;
            }

            if (graphics->GraphicsRezoUpscaleType == UPSCALE_TYPE_DLSS)
            {
                rejections = 0;
            }
            else if (++rejections >= MAX_REJECTIONS)
            {
                LastError        = "Engine rejected temporal upscaler override.";
                failedProfileKey = (profile.Mode, profile.CustomScalePercent, profile.LockResolution);
                BeginRelease();
                return;
            }

            graphics->GraphicsRezoUpscaleType = UPSCALE_TYPE_DLSS;
            if (needFeatureRecreate && postEffects->Dlss != null && ((byte)postEffects->Dlss->Flags & DLSS_FLAG_PENDING_OR_CREATE) == 0)
            {
                needFeatureRecreate = false;
                InvalidateDLSSFeature(postEffects->Dlss);
            }

            SampleCamera();

            sharpen        = profile.Sharpness > 0.001f;
            sharpness      = Math.Clamp(profile.Sharpness, 0f, 1f);
            var wantLock   = profile.LockResolution;
            var targetScale = (float)DLSSController.GetExpectedRenderScale(profile.Mode, profile.CustomScale);
            if (targetScale <= 0f)
            {
                targetScale = 1.0f;
            }

            var scaleChanged = MathF.Abs(targetScale - desiredRenderScale) > 0.0005f || wantLock != lockResolution;
            lockResolution = wantLock;
            if (scaleChanged)
            {
                desiredRenderScale = targetScale;
                resetFrames        = RESET_FRAMES_START;
                var dlss = postEffects->Dlss;
                if (dlss != null)
                {
                    dlss->QueriedOutputWidth  = uint.MaxValue;
                    dlss->QueriedOutputHeight = uint.MaxValue;
                    dlss->Applied.OutputWidth = uint.MaxValue;
                }
            }

            RequestReallocationIfStale(postEffects->Dlss, rtm, device);
        }

        private void RequestReallocationIfStale
        (
            Dlss*                dlss,
            RenderTargetManager* rtm,
            Device*              device
        )
        {
            var desiredHeight = dlss != null ? (int)dlss->Applied.MaxHeight : 0;
            var appliedMaxH = rtm->MaxRenderHeight;
            if (desiredHeight > 0 && desiredHeight != appliedMaxH && desiredHeight != requestedRenderHeight)
            {
                requestedRenderHeight           = desiredHeight;
                device->RequestResolutionChange = 1;
            }
        }

        private bool TryRestart(string reason)
        {
            if (Backend == UpscaleBackend.IntelXeSS &&
                (reason.Contains("unsupported GPU", StringComparison.OrdinalIgnoreCase) ||
                 reason.Contains("unsupported Intel Graphics driver", StringComparison.OrdinalIgnoreCase)))
            {
                DalamudServices.PluginLog.Warning($"[FrameOptimization] {BackendTag} stopped: {reason}");
                return false;
            }

            var now = Stopwatch.GetTimestamp();
            while (restartTicks.Count > 0 && Stopwatch.GetElapsedTime(restartTicks.Peek(), now).TotalSeconds > RESTART_WINDOW_SEC)
            {
                restartTicks.Dequeue();
            }

            if (restartTicks.Count >= MAX_RESTARTS)
            {
                DalamudServices.PluginLog.Warning($"[FrameOptimization] {BackendTag} stopped after {MAX_RESTARTS} failures: {reason}");
                return false;
            }

            restartTicks.Enqueue(now);
            RetireUpscaler();
            resetFrames = RESET_FRAMES_START;
            var postEffects = PostEffectManager.Instance();
            if (postEffects != null && postEffects->Dlss != null)
            {
                InvalidateDLSSFeature(postEffects->Dlss);
            }

            return true;
        }

        private void BeginRelease()
        {
            var graphics = GraphicsConfig.Instance();
            if (graphics != null)
            {
                var systemIsFSR = DalamudServices.GameConfig.System.TryGetUInt(GameSettingsManager.KEY_UPSCALE_TYPE, out var sysVal) &&
                    sysVal == SYSTEM_OPTION_FSR;
                graphics->GraphicsRezoUpscaleType = systemIsFSR ? UPSCALE_TYPE_FSR : UPSCALE_TYPE_DLSS;
            }

            var device = Device.Instance();
            if (device != null)
            {
                device->RequestResolutionChange = 1;
            }

            requestedRenderHeight = 0;
            releaseFramesLeft     = RELEASE_FRAMES;
            state                 = ShimState.Releasing;

            lock (statsGate)
            {
                evalCount     = 0L;
                currentWidth  = 0U;
                currentHeight = 0U;
                outputWidth   = 0U;
                outputHeight  = 0U;
            }

            Status = new(HooksReady, 0U, 0U, 0U, 0U, false);
        }

        private void FinishRelease()
        {
            var postEffects = PostEffectManager.Instance();
            var rtm = RenderTargetManager.Instance();
            var dlss = postEffects != null ? postEffects->Dlss : null;
            if (dlss != null)
            {
                var restoreFlags = savedFlags;
                if (savedParameters == nint.Zero)
                {
                    restoreFlags = 0;
                }
                else if (savedFeature == nint.Zero)
                {
                    restoreFlags &= 0xFE;
                }

                dlss->Flags               = (DlssFlags)(((byte)dlss->Flags & 0xFC) | restoreFlags);
                dlss->NgxParameters       = (void*)savedParameters;
                dlss->NgxFeature          = (void*)savedFeature;
                dlss->QueriedOutputWidth  = uint.MaxValue;
                dlss->QueriedOutputHeight = uint.MaxValue;
                dlss->Applied.OutputWidth = uint.MaxValue;
            }

            if (rtm != null)
            {
                rtm->RenderSizeCallback = (delegate* unmanaged<uint*, uint*, uint*, uint*, bool>)savedRenderSizeCallback;
            }

            SetHooksEnabled(false);

            lock (upscalerGate)
            {
                upscaler?.Dispose();
                upscaler   = null;
                createdKey = null;
            }

            DisposeRetired();
            state = ShimState.Idle;
        }

        private static void InvalidateDLSSFeature(Dlss* dlss)
        {
            if (dlss == null)
            {
                return;
            }

            dlss->Flags                 = (DlssFlags)((byte)dlss->Flags & 0xFD);
            dlss->Applied.OutputWidth   = uint.MaxValue;
            dlss->Applied.OutputHeight  = uint.MaxValue;
            dlss->Applied.OptimalWidth  = uint.MaxValue;
            dlss->Applied.OptimalHeight = uint.MaxValue;
            dlss->Applied.Mode          = 1;
            *(long*)((byte*)dlss + 0xF0) = 3L;
            dlss->QueriedOutputWidth    = uint.MaxValue;
            dlss->QueriedOutputHeight   = uint.MaxValue;
        }

        private void SampleCamera()
        {
            var camMgr = CameraManager.Instance();
            var sceneCam = camMgr != null ? camMgr->CurrentCamera : null;
            var renderCam = sceneCam != null ? sceneCam->RenderCamera : null;
            if (renderCam == null)
            {
                return;
            }

            cameraFov   = renderCam->FoV;
            cameraNear  = renderCam->NearPlane;
            cameraFar   = renderCam->FarPlane;
            infiniteFar = !renderCam->FiniteFarPlane;
        }

        private bool ConsumeResetFrame()
        {
            var remaining = resetFrames;
            if (remaining <= 0)
            {
                return false;
            }

            resetFrames = remaining - 1;
            return true;
        }

        private void SetHooksEnabled(bool enable)
        {
            if (hooksEnabled == enable)
            {
                return;
            }

            ToggleHook(initHook, enable);
            ToggleHook(capabilitiesHook, enable);
            ToggleHook(createHook, enable);
            ToggleHook(evaluateHook, enable);
            ToggleHook(releaseHook, enable);
            ToggleHook(destroyParametersHook, enable);
            ToggleHook(shutdownHook, enable);
            hooksEnabled = enable;
        }

        private static void ToggleHook<T>
        (
            Hook<T>? hook,
            bool     enable
        ) where T : Delegate
        {
            if (hook is null)
            {
                return;
            }

            if (enable)
            {
                hook.Enable();
            }
            else
            {
                hook.Disable();
            }
        }

        private int CapabilitiesDetour(nint* outParameters)
        {
            if (outParameters != null)
            {
                *outParameters = parameters.Address;
            }

            return NGXParameterStore.NGX_SUCCESS;
        }

        private int OptimalSettingsDetour(nint _)
        {
            var renderScale = desiredRenderScale > 0f ? Math.Clamp(desiredRenderScale, 0.33f, 1.0f) : 1.0f;
            var dispW = parameters.GetNumber("Width");
            var dispH = parameters.GetNumber("Height");
            var optH = Math.Max(1.0, Math.Round(dispH * renderScale));
            var aspectDerivedW = dispH > 0.0 ? Math.Floor(dispW * optH / dispH) : 0.0;
            var optW = Math.Max(1.0, Math.Max(Math.Round(dispW * renderScale), aspectDerivedW));
            var minW = lockResolution ? optW : Math.Max(1.0, Math.Floor(optW * (2.0 / 3.0)));
            var minH = lockResolution ? optH : Math.Max(1.0, Math.Floor(optH * (2.0 / 3.0)));

            parameters.SetNumber("OutWidth", optW);
            parameters.SetNumber("OutHeight", optH);
            parameters.SetNumber("DLSS.Get.Dynamic.Max.Render.Width", optW);
            parameters.SetNumber("DLSS.Get.Dynamic.Max.Render.Height", optH);
            parameters.SetNumber("DLSS.Get.Dynamic.Min.Render.Width", minW);
            parameters.SetNumber("DLSS.Get.Dynamic.Min.Render.Height", minH);
            parameters.SetNumber("Sharpness", 0.0);
            return NGXParameterStore.NGX_SUCCESS;
        }

        private int CreateDetour
        (
            ID3D11DeviceContext* context,
            int                  feature,
            nint                 parameterObject,
            nint*                outHandle
        )
        {
            // 在途旧参数对象不得落入原生 NGX_Create，返回失败以令引擎下帧使用垫片参数重新创建。
            if (parameterObject != parameters.Address)
            {
                return NGXParameterStore.NGX_FAIL;
            }

            DisposeRetired();

            var maxRenderW = (uint)Math.Max(1.0, parameters.GetNumber("Width"));
            var maxRenderH = (uint)Math.Max(1.0, parameters.GetNumber("Height"));
            var outW = (uint)Math.Max(1.0, parameters.GetNumber("OutWidth"));
            var outH = (uint)Math.Max(1.0, parameters.GetNumber("OutHeight"));
            if (maxRenderW > outW || maxRenderH > outH)
            {
                return NGXParameterStore.NGX_FAIL;
            }

            if (outHandle != null)
            {
                *outHandle = fakeFeatureHandle;
            }

            ID3D11Device* dev = null;
            context->GetDevice(&dev);
            if (dev == null)
            {
                return NGXParameterStore.NGX_FAIL;
            }

            try
            {
                var useLockedRange = lockResolution;
                var key = new UpscalerKey((nint)dev, Backend, maxRenderW, maxRenderH, outW, outH, useLockedRange);
                lock (upscalerGate)
                {
                    if (upscaler is not null && createdKey == key)
                    {
                        return NGXParameterStore.NGX_SUCCESS;
                    }

                    upscaler?.Dispose();
                    upscaler   = null;
                    createdKey = null;
                }

                ITemporalUpscaler created;
                if (Backend == UpscaleBackend.IntelXeSS)
                {
                    if (string.IsNullOrEmpty(xessDLLPath))
                    {
                        throw new FileNotFoundException($"Missing {XeSSRuntimeStore.DLL_NAME}.");
                    }

                    var xess = new XeSSUpscaler(
                        xessDLLPath,
                        dev,
                        maxRenderW,
                        maxRenderH,
                        outW,
                        outH,
                        useLockedRange,
                        effectMask.Available);
                    DriverOldWarning = xess.OldDriverWarning;
                    created          = xess;
                }
                else
                {
                    DriverOldWarning = false;
                    created          = new FSR3Upscaler(dev, maxRenderW, maxRenderH, outW, outH);
                }

                lock (upscalerGate)
                {
                    upscaler   = created;
                    createdKey = key;
                }

                loggedEvaluateError = false;
                loggedMissingInputs = false;
            }
            catch (Exception exception)
            {
                renderThreadFailure = exception.Message;
                DalamudServices.PluginLog.Warning(exception, $"[FrameOptimization] {BackendTag} context creation failed.");
            }
            finally
            {
                dev->Release();
            }

            return NGXParameterStore.NGX_SUCCESS;
        }

        private int EvaluateDetour
        (
            ID3D11DeviceContext* context,
            nint                 handle,
            nint                 parameterObject,
            nint                 progress
        )
        {
            DisposeRetired();

            var now = Stopwatch.GetTimestamp();
            var dtMS = lastEvaluateQPC == 0L ? 16.6f : (float)((now - lastEvaluateQPC) * 1000.0 / Stopwatch.Frequency);
            lastEvaluateQPC = now;

            ITemporalUpscaler? current;
            lock (upscalerGate)
            {
                current = upscaler;
            }

            var dispatch = new TemporalDispatchInput
            {
                Color              = (ID3D11Texture2D*)parameters.GetPointer("Color"),
                Depth              = (ID3D11Texture2D*)parameters.GetPointer("Depth"),
                MotionVectors      = (ID3D11Texture2D*)parameters.GetPointer("MotionVectors"),
                Output             = (ID3D11Texture2D*)parameters.GetPointer("Output"),
                RenderWidth        = (uint)parameters.GetNumber("DLSS.Render.Subrect.Dimensions.Width"),
                RenderHeight       = (uint)parameters.GetNumber("DLSS.Render.Subrect.Dimensions.Height"),
                JitterX            = (float)parameters.GetNumber("Jitter.Offset.X"),
                JitterY            = (float)parameters.GetNumber("Jitter.Offset.Y"),
                MotionVectorScaleX = (float)parameters.GetNumber("MV.Scale.X"),
                MotionVectorScaleY = (float)parameters.GetNumber("MV.Scale.Y"),
                PreExposure        = (float)parameters.GetNumber("DLSS.Pre.Exposure"),
                FrameTimeMS        = dtMS,
                CameraNear         = cameraNear,
                CameraFar          = cameraFar,
                CameraFovY         = cameraFov,
                InfiniteFar        = infiniteFar,
                Reset              = parameters.GetNumber("Reset") != 0.0 || ConsumeResetFrame(),
                Sharpen            = sharpen,
                Sharpness          = sharpness
            };

            if (current is null ||
                dispatch.Color == null ||
                dispatch.Depth == null ||
                dispatch.MotionVectors == null ||
                dispatch.Output == null)
            {
                if (current is null && state == ShimState.Active)
                {
                    needFeatureRecreate = true;
                }

                if (!loggedMissingInputs)
                {
                    loggedMissingInputs = true;
                    DalamudServices.PluginLog.Warning(
                        $"[FrameOptimization] {BackendTag} Evaluate skipped: upscaler={(current is not null)}, paramMatch={parameterObject == parameters.Address}, handleMatch={handle == fakeFeatureHandle}, color={dispatch.Color != null}, depth={dispatch.Depth != null}, mv={dispatch.MotionVectors != null}, out={dispatch.Output != null}.");
                }

                return NGXParameterStore.NGX_FAIL;
            }

            if (dispatch.RenderWidth == 0U || dispatch.RenderHeight == 0U)
            {
                dispatch.RenderWidth  = current.MaxRenderWidth;
                dispatch.RenderHeight = current.MaxRenderHeight;
            }
            else
            {
                dispatch.RenderWidth  = Math.Min(dispatch.RenderWidth, current.MaxRenderWidth);
                dispatch.RenderHeight = Math.Min(dispatch.RenderHeight, current.MaxRenderHeight);
            }

            try
            {
                var savedOM = default(FSRD3D11.SavedOutputMerger);
                savedOM.SaveAndUnbind(context);
                try
                {
                    dispatch.Reactive = effectMask.Resolve(context, dispatch.Color);
                    current.Dispatch(context, in dispatch);
                    CopyOutputToSceneColor(context, dispatch.Output, dispatch.Color);
                }
                finally
                {
                    savedOM.Restore(context);
                }

                var outW = current.UpscaleWidth;
                var outH = current.UpscaleHeight;
                var renderW = dispatch.RenderWidth;
                var renderH = dispatch.RenderHeight;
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
            catch (Exception exception)
            {
                if (!loggedEvaluateError)
                {
                    loggedEvaluateError = true;
                    renderThreadFailure = exception.Message;
                    DalamudServices.PluginLog.Warning(exception, $"[FrameOptimization] {BackendTag} dispatch failed.");
                }

                return NGXParameterStore.NGX_FAIL;
            }

            return NGXParameterStore.NGX_SUCCESS;
        }

        private static void CopyOutputToSceneColor
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     output,
            ID3D11Texture2D*     sceneColor
        )
        {
            var outDesc = FSRD3D11.GetDesc(output);
            var colDesc = FSRD3D11.GetDesc(sceneColor);
            if (outDesc.Format != colDesc.Format || outDesc.Width > colDesc.Width || outDesc.Height > colDesc.Height)
            {
                return;
            }

            var box = new D3D11_BOX
            {
                right  = outDesc.Width,
                bottom = outDesc.Height,
                back   = 1U
            };
            context->CopySubresourceRegion((ID3D11Resource*)sceneColor, 0U, 0U, 0U, 0U, (ID3D11Resource*)output, 0U, &box);
        }

        // 垫片接管期间禁止透传释放，防止激活前保存的原生 savedFeature/savedParameters 被引擎销毁，切回 DLSS 时复原失效。
        private int ReleaseDetour(nint _) => NGXParameterStore.NGX_SUCCESS;

        private int DestroyParametersDetour(nint _) => NGXParameterStore.NGX_SUCCESS;

        private void RetireUpscaler()
        {
            lock (upscalerGate)
            {
                if (upscaler is not null)
                {
                    retired.Add(upscaler);
                    upscaler   = null;
                    createdKey = null;
                }
            }
        }

        private void DisposeRetired()
        {
            lock (upscalerGate)
            {
                foreach (var old in retired)
                {
                    old.Dispose();
                }

                retired.Clear();
            }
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

        public void Dispose()
        {
            stopping = true;
            effectMask.Stop();

            if (state == ShimState.Active)
            {
                BeginRelease();
            }

            if (state == ShimState.Releasing)
            {
                FinishRelease();
            }

            SetHooksEnabled(false);

            initHook?.Dispose();
            capabilitiesHook?.Dispose();
            createHook?.Dispose();
            evaluateHook?.Dispose();
            releaseHook?.Dispose();
            destroyParametersHook?.Dispose();
            shutdownHook?.Dispose();

            lock (upscalerGate)
            {
                upscaler?.Dispose();
                upscaler   = null;
                createdKey = null;
            }

            DisposeRetired();
            effectMask.Dispose();
            parameters.Dispose();

            if (fakeFeatureHandle != nint.Zero)
            {
                Marshal.FreeHGlobal(fakeFeatureHandle);
            }
        }
    }
}
