using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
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

        private static string? ResolveAnsiKey(nint namePtr)
        {
            if (namePtr == nint.Zero)
            {
                return null;
            }

            var span = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)namePtr);
            switch (span.Length)
            {
                case 5:
                    if (span.SequenceEqual("Color"u8)) return "Color";
                    if (span.SequenceEqual("Depth"u8)) return "Depth";
                    if (span.SequenceEqual("Reset"u8)) return "Reset";
                    if (span.SequenceEqual("Width"u8)) return "Width";
                    break;
                case 6:
                    if (span.SequenceEqual("Output"u8)) return "Output";
                    if (span.SequenceEqual("Height"u8)) return "Height";
                    break;
                case 8:
                    if (span.SequenceEqual("OutWidth"u8)) return "OutWidth";
                    break;
                case 9:
                    if (span.SequenceEqual("OutHeight"u8)) return "OutHeight";
                    if (span.SequenceEqual("Sharpness"u8)) return "Sharpness";
                    break;
                case 10:
                    if (span.SequenceEqual("MV.Scale.X"u8)) return "MV.Scale.X";
                    if (span.SequenceEqual("MV.Scale.Y"u8)) return "MV.Scale.Y";
                    break;
                case 13:
                    if (span.SequenceEqual("MotionVectors"u8)) return "MotionVectors";
                    break;
                case 15:
                    if (span.SequenceEqual("Jitter.Offset.X"u8)) return "Jitter.Offset.X";
                    if (span.SequenceEqual("Jitter.Offset.Y"u8)) return "Jitter.Offset.Y";
                    break;
                case 17:
                    if (span.SequenceEqual("DLSS.Pre.Exposure"u8)) return "DLSS.Pre.Exposure";
                    break;
                case 19:
                    if (span.SequenceEqual("DLSS.Exposure.Scale"u8)) return "DLSS.Exposure.Scale";
                    break;
                case 20:
                    if (span.SequenceEqual("FrameTimeDeltaInMsec"u8)) return "FrameTimeDeltaInMsec";
                    break;
                case 33:
                    if (span.SequenceEqual("DLSS.Get.Dynamic.Max.Render.Width"u8)) return "DLSS.Get.Dynamic.Max.Render.Width";
                    if (span.SequenceEqual("DLSS.Get.Dynamic.Min.Render.Width"u8)) return "DLSS.Get.Dynamic.Min.Render.Width";
                    break;
                case 34:
                    if (span.SequenceEqual("DLSS.Get.Dynamic.Max.Render.Height"u8)) return "DLSS.Get.Dynamic.Max.Render.Height";
                    if (span.SequenceEqual("DLSS.Get.Dynamic.Min.Render.Height"u8)) return "DLSS.Get.Dynamic.Min.Render.Height";
                    break;
                case 35:
                    if (span.SequenceEqual("DLSS.Render.Subrect.Dimensions.Width"u8)) return "DLSS.Render.Subrect.Dimensions.Width";
                    break;
                case 36:
                    if (span.SequenceEqual("DLSS.Render.Subrect.Dimensions.Height"u8)) return "DLSS.Render.Subrect.Dimensions.Height";
                    break;
            }

            return Marshal.PtrToStringAnsi(namePtr);
        }

        private void SetNumber
        (
            nint   namePtr,
            double value
        )
        {
            if (ResolveAnsiKey(namePtr) is { } key)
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
            if (ResolveAnsiKey(namePtr) is { } key)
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
            if (ResolveAnsiKey(namePtr) is not { } key)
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
            if (ResolveAnsiKey(namePtr) is not { } key)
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

    internal enum TemporalExecutionMode
    {
        FSR31Native,
        FSR4DX12,
        XeSSNativeDX11,
        XeSSDX12,
        DLSSNativeDX11,
        DLSSDX12
    }

    internal readonly record struct TemporalRuntimePaths
    (
        string? XeSSPath,
        string? FSR4LoaderPath,
        string? FSR4UpscalerPath,
        string? DLSS5Path,
        string  DLSSFileVersion,
        string  DLSS5FileVersion,
        bool    AllowDLSS5Neural
    );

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

        // RenderTargetManager::GetRenderSize（已于国服 ffxiv_dx11.exe 验证唯一命中，调用目标 RVA 0x2DB450），解除渲染高度 ≤ 显示高度限制以支持 >100% 超采样。
        private static readonly CompSig RenderSizeSig = new(
            "E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? B9");
        private delegate void RenderSizeDelegate(nint renderTargetManager, uint* size, byte allocate);

        // Apricot::UpdateDocumentParameters（RVA 0x382120）、SetDocumentParameters（RVA 0x388240）、
        // GetScreenRealSize（RVA 0x3BA1E0）与 ApricotRenderContext+0x60 读取器（RVA 0x3BA160），均已于国服 ffxiv_dx11.exe 验证唯一命中：
        // apricot_decal / apricot_decal_ring 着色器以 SV_Position.xy / ScreenRealSize 采样深度图，超采样时需将全部读写路径校准至实际深度缓冲尺寸。
        private static readonly CompSig ApricotDocumentParamsSig = new(
            "48 8B C4 F3 0F 11 50 18 55 53 57 41 56 48 8D A8 48 FF FF FF 48 81 EC 98 01 00 00");
        private delegate void ApricotDocumentParamsDelegate(nint a1, nint a2, float a3, byte a4, float a5, float a6, byte a7);

        private static readonly CompSig ApricotSetDocumentParamsSig = new(
            "48 89 5C 24 08 48 89 74 24 10 48 89 7C 24 18 41 54 41 56 41 57 48 83 EC 20 8B 0D ?? ?? ?? ?? 4C 8B FA 65 48 8B 04 25 58 00 00 00 33 D2 49 8B F1 41 BC D8 02 00 00 4D 8B F0 48 8B 1C C8 44 8D 4A 02 44 8D 42 50 49 8B 04 1C 48 8B B8 18 04 00 00");
        private delegate void ApricotSetDocumentParamsDelegate(nint self, nint screenSize, float* screenRealSize, nint modulateColor, nint fogParam, nint camParam);

        private static readonly CompSig ApricotGetScreenRealSizeSig = new(
            "8B 0D ?? ?? ?? ?? 65 48 8B 04 25 58 00 00 00 41 B8 E0 02 00 00 48 8B 04 C8 4A 8B 0C 00 8B 81 38 01 00 00 89 02 8B 81 3C 01 00 00 89 42 04 8B 81 40 01 00 00 89 42 08 8B");
        private delegate void ApricotGetScreenRealSizeDelegate(nint self, float* outRealSize);

        private static readonly CompSig ApricotRenderContextOffset60Sig = new(
            "8B 0D ?? ?? ?? ?? 65 48 8B 04 25 58 00 00 00 BA E0 02 00 00 48 8B 04 C8 48 8B 04 10 48 83 C0 60 C3");
        private delegate nint ApricotRenderContextOffset60Delegate();

        private const int APRICOT_SCREEN_REAL_SIZE_OFFSET_FROM_60 = 0xD8;

        private delegate int OptimalSettingsDelegate(nint parameters);

        private enum ShimState
        {
            Idle,
            Active,
            Releasing
        }

        private readonly record struct UpscalerKey
        (
            nint                  Device,
            TemporalExecutionMode ExecutionMode,
            uint                  MaxRenderWidth,
            uint                  MaxRenderHeight,
            uint                  OutputWidth,
            uint                  OutputHeight,
            bool                  LockResolution,
            DLSSModelPreset       ModelPreset,
            bool                  EnableDLSS5Neural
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

        private readonly TemporalRuntimePaths   runtimePaths;
        private readonly Func<EffectiveProfile> profileProvider;
        private readonly ResolvedNativeLayout   nativeLayout;
        private readonly FrameGenFrameMailbox?  frameGenMailbox;
        private readonly NGXParameterStore      parameters = new();
        private readonly FSREffectMask          effectMask = new();
        private readonly object                 upscalerGate        = new();
        private readonly object                 statsGate           = new();
        private readonly object                 apricotRealSizeGate = new();
        private readonly List<IDisposable>      retired      = [];
        private readonly Queue<long>            restartTicks = new();

        private readonly Hook<NGXInitDelegate>?         initHook;
        private readonly Hook<NGXCapabilitiesDelegate>? capabilitiesHook;
        private readonly Hook<NGXCreateDelegate>?       createHook;
        private readonly Hook<NGXEvaluateDelegate>?     evaluateHook;
        private readonly Hook<NGXHandleDelegate>?       releaseHook;
        private readonly Hook<NGXHandleDelegate>?       destroyParametersHook;
        private readonly Hook<NGXHandleDelegate>?       shutdownHook;
        private readonly Hook<RenderSizeDelegate>?               renderSizeHook;
        private readonly Hook<ApricotDocumentParamsDelegate>?    apricotDocParamsHook;
        private readonly Hook<ApricotSetDocumentParamsDelegate>? apricotSetDocParamsHook;
        private readonly Hook<ApricotGetScreenRealSizeDelegate>? apricotGetRealSizeHook;
        private readonly ApricotRenderContextOffset60Delegate?   getApricotCtxOffset60;
        private readonly MemAllocDelegate?                       memAlloc;
        private readonly nint                           fakeFeatureHandle = Marshal.AllocHGlobal(16);

        private volatile ShimState state = ShimState.Idle;
        private bool               hooksEnabled;
        private bool               stopping;
        private int                releaseFramesLeft;
        private int                rejections;

        private volatile float  desiredRenderScale;
        private volatile float  supersampleFactor = 1.0f;
        private float           allocatedSupersample = 1.0f;
        private volatile bool   lockResolution = true;
        private volatile bool   sharpen        = true;
        private volatile float  sharpness      = 0.4f;
        private volatile int            resetFrames;
        private volatile CameraSnapshot camera = CameraSnapshot.Default;
        private volatile bool   needFeatureRecreate;
        private volatile string? renderThreadFailure;
        private (DLSSResolutionMode Mode, float Scale, bool Lock, DLSSModelPreset ModelPreset, bool DLSS5)? failedProfileKey;
        private DLSSModelPreset lastAppliedModelPreset;
        private bool            lastAppliedDLSS5;

        private int  requestedRenderHeight;
        private byte savedFlags;
        private nint savedParameters;
        private nint savedFeature;
        private nint savedRenderSizeCallback;

        private ITemporalUpscaler?      upscaler;
        private SupersampleDownsampler? downsampler;
        private UpscalerKey?            createdKey;
        private uint                    displayOutputWidth;
        private uint                    displayOutputHeight;
        private volatile bool           hasRetired;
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

        public TemporalExecutionMode ExecutionMode { get; }

        public bool MatchesRuntime
        (
            TemporalExecutionMode mode,
            string?               dlss5Path
        ) => ExecutionMode == mode &&
            string.Equals(runtimePaths.DLSS5Path, dlss5Path, StringComparison.OrdinalIgnoreCase);

        public bool HooksReady { get; }

        public bool IsStopped => stopping && state == ShimState.Idle;

        public DLSSStatus Status { get; private set; }

        public string? LastError { get; private set; }

        public bool DriverOldWarning { get; private set; }

        public string ActiveRuntimeLabel { get; private set; }

        public string NeuralStatusLabel { get; private set; } = string.Empty;

        private string BackendTag => ExecutionMode switch
        {
            TemporalExecutionMode.FSR4DX12       => "FSR 4 (DX12)",
            TemporalExecutionMode.XeSSNativeDX11 => "Intel XeSS",
            TemporalExecutionMode.XeSSDX12       => "Intel XeSS (DX12)",
            TemporalExecutionMode.DLSSNativeDX11 => "DLSS",
            TemporalExecutionMode.DLSSDX12       => "DLSS (DX12)",
            _                                    => "FSR 3.1"
        };

        public TemporalShimController
        (
            UpscaleBackend         backend,
            TemporalExecutionMode  executionMode,
            TemporalRuntimePaths   runtimePaths,
            Func<EffectiveProfile> profileProvider,
            ResolvedNativeLayout   nativeLayout,
            FrameGenFrameMailbox?  frameGenMailbox = null
        )
        {
            Backend              = backend;
            ExecutionMode        = executionMode;
            this.runtimePaths    = runtimePaths;
            this.profileProvider = profileProvider;
            this.nativeLayout    = nativeLayout;
            this.frameGenMailbox = frameGenMailbox;
            ActiveRuntimeLabel   = BackendTag;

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

                try
                {
                    renderSizeHook = RenderSizeSig.GetHook<RenderSizeDelegate>(RenderSizeDetour);
                }
                catch (Exception renderSizeEx)
                {
                    DalamudServices.PluginLog.Warning(renderSizeEx, $"[FrameOptimization] {BackendTag} supersampling hook unavailable; scales above 100% will be capped.");
                }

                try
                {
                    getApricotCtxOffset60 = ApricotRenderContextOffset60Sig.GetDelegate<ApricotRenderContextOffset60Delegate>();
                    apricotDocParamsHook  = ApricotDocumentParamsSig.GetHook<ApricotDocumentParamsDelegate>(ApricotDocumentParamsDetour);
                }
                catch (Exception apricotEx)
                {
                    getApricotCtxOffset60 = null;
                    apricotDocParamsHook?.Dispose();
                    apricotDocParamsHook = null;
                    DalamudServices.PluginLog.Warning(apricotEx, $"[FrameOptimization] {BackendTag} Apricot decal supersample calibration hook unavailable.");
                }

                try
                {
                    apricotSetDocParamsHook = ApricotSetDocumentParamsSig.GetHook<ApricotSetDocumentParamsDelegate>(ApricotSetDocumentParamsDetour);
                }
                catch (Exception apricotSetEx)
                {
                    apricotSetDocParamsHook = null;
                    DalamudServices.PluginLog.Warning(apricotSetEx, $"[FrameOptimization] {BackendTag} Apricot SetDocumentParameters hook unavailable.");
                }

                try
                {
                    apricotGetRealSizeHook = ApricotGetScreenRealSizeSig.GetHook<ApricotGetScreenRealSizeDelegate>(ApricotGetScreenRealSizeDetour);
                }
                catch (Exception apricotGetEx)
                {
                    apricotGetRealSizeHook = null;
                    DalamudServices.PluginLog.Warning(apricotGetEx, $"[FrameOptimization] {BackendTag} Apricot GetScreenRealSize hook unavailable.");
                }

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
            // 不重置 desiredRenderScale：由 KeepActive 按实际缩放、锁定与预设差异决定是否重建，避免无变化切换触发黑屏闪烁。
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
            var profileKey = (profile.Mode, profile.CustomScalePercent, profile.LockResolution, profile.ModelPreset, profile.EnableDLSS5Neural);
            if (failedProfileKey.HasValue && failedProfileKey.Value != profileKey)
            {
                failedProfileKey = null;
                LastError        = null;
            }

            var isLoading = DalamudServices.Condition[ConditionFlag.BetweenAreas] ||
                DalamudServices.Condition[ConditionFlag.BetweenAreas51];
            var renderManager = Manager.Instance();
            var renderPaused = !DalamudServices.ClientState.IsLoggedIn ||
                (renderManager != null && renderManager->Is3DRenderingDisabled) ||
                isLoading;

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
            supersampleFactor       = 1.0f;
            allocatedSupersample    = 1.0f;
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
                failedProfileKey = (profile.Mode, profile.CustomScalePercent, profile.LockResolution, profile.ModelPreset, profile.EnableDLSS5Neural);
                BeginRelease();
                return;
            }

            graphics->GraphicsRezoUpscaleType = UPSCALE_TYPE_DLSS;
            var presetChanged = ExecutionMode is TemporalExecutionMode.DLSSDX12 or TemporalExecutionMode.DLSSNativeDX11 &&
                profile.ModelPreset != lastAppliedModelPreset;
            var dlss5Changed = ExecutionMode == TemporalExecutionMode.DLSSDX12 &&
                profile.EnableDLSS5Neural != lastAppliedDLSS5;
            if (presetChanged || dlss5Changed)
            {
                lastAppliedModelPreset = profile.ModelPreset;
                lastAppliedDLSS5       = profile.EnableDLSS5Neural;
                needFeatureRecreate    = true;
            }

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

            if (renderSizeHook is null && targetScale > 1.0f)
            {
                targetScale = 1.0f;
            }

            var nextSupersample = targetScale > 1.0005f ? targetScale : 1.0f;
            var supersampleChanged = MathF.Abs(nextSupersample - allocatedSupersample) > 0.0005f;
            supersampleFactor = nextSupersample;

            var scaleChanged = MathF.Abs(targetScale - desiredRenderScale) > 0.0005f || wantLock != lockResolution;
            lockResolution = wantLock;
            if (scaleChanged || supersampleChanged)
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

            if (supersampleChanged)
            {
                allocatedSupersample            = nextSupersample;
                requestedRenderHeight           = 0;
                device->RequestResolutionChange = 1;
            }
            else if (nextSupersample <= 1.0005f)
            {
                RequestReallocationIfStale(postEffects->Dlss, rtm, device);
            }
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

            supersampleFactor     = 1.0f;
            allocatedSupersample  = 1.0f;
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
                upscaler = null;
                downsampler?.Dispose();
                downsampler         = null;
                createdKey          = null;
                displayOutputWidth  = 0U;
                displayOutputHeight = 0U;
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
            if (frameGenMailbox is { Wanted: true })
            {
                if (FrameGenFrameMailbox.TrySampleCamera(out var sampledCamera))
                {
                    camera = sampledCamera;
                }

                return;
            }

            // 帧生成未启用时仅同步标量视锥参数，跳过矩阵校验/归一化并避免每帧堆分配。
            var camMgr = CameraManager.Instance();
            var sceneCam = camMgr != null ? camMgr->CurrentCamera : null;
            var renderCam = sceneCam != null ? sceneCam->RenderCamera : null;
            if (renderCam == null)
            {
                return;
            }

            var fovY = renderCam->FoV;
            var nearPlane = renderCam->NearPlane;
            var farPlane = renderCam->FarPlane;
            var infiniteFar = !renderCam->FiniteFarPlane;
            var prev = camera;
            if (prev.FovY.Equals(fovY) &&
                prev.NearPlane.Equals(nearPlane) &&
                prev.FarPlane.Equals(farPlane) &&
                prev.InfiniteFar == infiniteFar &&
                !prev.HasMatrices)
            {
                return;
            }

            camera = new(
                fovY,
                nearPlane,
                farPlane,
                infiniteFar,
                Vector3.Zero,
                Vector3.UnitY,
                Vector3.UnitX,
                -Vector3.UnitZ,
                Matrix4x4.Identity,
                Matrix4x4.Identity,
                hasMatrices: false);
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
            ToggleHook(renderSizeHook, enable);
            ToggleHook(apricotDocParamsHook, enable);
            ToggleHook(apricotSetDocParamsHook, enable);
            ToggleHook(apricotGetRealSizeHook, enable);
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

        internal static (uint Width, uint Height) ComputeSupersampledDimensions
        (
            uint  displayWidth,
            uint  displayHeight,
            float factor
        ) =>
        (
            (uint)Math.Max(1.0, Math.Round(displayWidth * (double)factor)),
            (uint)Math.Max(1.0, Math.Round(displayHeight * (double)factor))
        );

        // ffxiv_dx11.exe Dlss::Render 按 Device->Width/Height 填入 MV.Scale，超采样时需校准回渲染分辨率像素基准。
        internal static (float X, float Y) CalibrateSupersampleMotionVectorScale
        (
            float mvScaleX,
            float mvScaleY,
            uint  renderWidth,
            uint  renderHeight,
            uint  displayWidth,
            uint  displayHeight
        )
        {
            if (displayWidth == 0U || displayHeight == 0U || renderWidth == 0U || renderHeight == 0U)
            {
                return (mvScaleX, mvScaleY);
            }

            var x = MathF.Abs(MathF.Abs(mvScaleX) - displayWidth) <= 2f
                ? MathF.CopySign(renderWidth, mvScaleX)
                : mvScaleX;
            var y = MathF.Abs(MathF.Abs(mvScaleY) - displayHeight) <= 2f
                ? MathF.CopySign(renderHeight, mvScaleY)
                : mvScaleY;
            return (x, y);
        }

        private void RenderSizeDetour
        (
            nint  renderTargetManager,
            uint* size,
            byte  allocate
        )
        {
            renderSizeHook!.Original(renderTargetManager, size, allocate);
            var factor = supersampleFactor;
            if (factor <= 1.0005f || size == null)
            {
                return;
            }

            var device = Device.Instance();
            if (device == null || device->Width == 0U || device->Height == 0U)
            {
                return;
            }

            var (scaledW, scaledH) = ComputeSupersampledDimensions(device->Width, device->Height, factor);
            size[0] = scaledW;
            size[1] = scaledH;
        }

        internal static bool TryComputeSupersampleDecalRealSize
        (
            float     origW,
            float     origH,
            uint      displayWidth,
            uint      displayHeight,
            uint      depthWidth,
            uint      depthHeight,
            out float targetW,
            out float targetH
        )
        {
            targetW = origW;
            targetH = origH;
            if (displayWidth == 0U ||
                displayHeight == 0U ||
                (depthWidth <= displayWidth && depthHeight <= displayHeight) ||
                !float.IsFinite(origW) ||
                !float.IsFinite(origH))
            {
                return false;
            }

            if (MathF.Abs(origW - displayWidth) > 2f || MathF.Abs(origH - displayHeight) > 2f)
            {
                return false;
            }

            targetW = depthWidth;
            targetH = depthHeight;
            return true;
        }

        private bool TryResolveSupersampleDecalRealSize
        (
            float     origW,
            float     origH,
            out float targetW,
            out float targetH
        )
        {
            targetW = origW;
            targetH = origH;
            if (supersampleFactor <= 1.0005f)
            {
                return false;
            }

            var device = Device.Instance();
            var rtm = RenderTargetManager.Instance();
            if (device == null || rtm == null || rtm->DepthStencil == null)
            {
                return false;
            }

            return TryComputeSupersampleDecalRealSize(
                origW,
                origH,
                device->Width,
                device->Height,
                rtm->DepthStencil->AllocatedWidth,
                rtm->DepthStencil->AllocatedHeight,
                out targetW,
                out targetH);
        }

        private void ApricotDocumentParamsDetour
        (
            nint  a1,
            nint  a2,
            float a3,
            byte  a4,
            float a5,
            float a6,
            byte  a7
        )
        {
            if (supersampleFactor <= 1.0005f || getApricotCtxOffset60 is null)
            {
                apricotDocParamsHook!.Original(a1, a2, a3, a4, a5, a6, a7);
                return;
            }

            var ctxPlus60 = getApricotCtxOffset60();
            if ((ulong)ctxPlus60 < 0x10000UL || (ulong)ctxPlus60 > 0x7FFFFFFFFFFFUL)
            {
                apricotDocParamsHook!.Original(a1, a2, a3, a4, a5, a6, a7);
                return;
            }

            lock (apricotRealSizeGate)
            {
                var realSizePtr = (float*)(ctxPlus60 + APRICOT_SCREEN_REAL_SIZE_OFFSET_FROM_60);
                var origW = realSizePtr[0];
                var origH = realSizePtr[1];
                if (!TryResolveSupersampleDecalRealSize(origW, origH, out var targetW, out var targetH))
                {
                    apricotDocParamsHook!.Original(a1, a2, a3, a4, a5, a6, a7);
                    return;
                }

                realSizePtr[0] = targetW;
                realSizePtr[1] = targetH;
                try
                {
                    apricotDocParamsHook!.Original(a1, a2, a3, a4, a5, a6, a7);
                }
                finally
                {
                    realSizePtr[0] = origW;
                    realSizePtr[1] = origH;
                }
            }
        }

        private void ApricotSetDocumentParamsDetour
        (
            nint   self,
            nint   screenSize,
            float* screenRealSize,
            nint   modulateColor,
            nint   fogParam,
            nint   camParam
        )
        {
            if (screenRealSize != null &&
                TryResolveSupersampleDecalRealSize(screenRealSize[0], screenRealSize[1], out var targetW, out var targetH))
            {
                var calibrated = stackalloc float[4];
                calibrated[0] = targetW;
                calibrated[1] = targetH;
                calibrated[2] = screenRealSize[2];
                calibrated[3] = screenRealSize[3];
                apricotSetDocParamsHook!.Original(self, screenSize, calibrated, modulateColor, fogParam, camParam);
                return;
            }

            apricotSetDocParamsHook!.Original(self, screenSize, screenRealSize, modulateColor, fogParam, camParam);
        }

        private void ApricotGetScreenRealSizeDetour
        (
            nint   self,
            float* outRealSize
        )
        {
            apricotGetRealSizeHook!.Original(self, outRealSize);
            if (outRealSize != null &&
                TryResolveSupersampleDecalRealSize(outRealSize[0], outRealSize[1], out var targetW, out var targetH))
            {
                outRealSize[0] = targetW;
                outRealSize[1] = targetH;
            }
        }

        private int OptimalSettingsDetour(nint _)
        {
            var renderScale = desiredRenderScale > 0f ? Math.Clamp(desiredRenderScale, 0.33f, 2.0f) : 1.0f;
            var dispW = parameters.GetNumber("Width");
            var dispH = parameters.GetNumber("Height");
            double optW;
            double optH;
            if (renderScale > 1.0005f && dispW >= 1.0 && dispH >= 1.0)
            {
                var (scaledW, scaledH) = ComputeSupersampledDimensions((uint)Math.Round(dispW), (uint)Math.Round(dispH), renderScale);
                optW = scaledW;
                optH = scaledH;
            }
            else
            {
                optH = Math.Max(1.0, Math.Round(dispH * renderScale));
                var aspectDerivedW = dispH > 0.0 ? Math.Floor(dispW * optH / dispH) : 0.0;
                optW = Math.Max(1.0, Math.Max(Math.Round(dispW * renderScale), aspectDerivedW));
            }

            var fixedRange = lockResolution || renderScale > 1.0005f;
            var minW = fixedRange ? optW : Math.Max(1.0, Math.Floor(optW * (2.0 / 3.0)));
            var minH = fixedRange ? optH : Math.Max(1.0, Math.Floor(optH * (2.0 / 3.0)));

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
            var supersampling = maxRenderW > outW || maxRenderH > outH;
            if (supersampling && (renderSizeHook is null || supersampleFactor <= 1.0005f))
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
                var profile = profileProvider();
                var useLockedRange = lockResolution;
                var effectivePreset = ExecutionMode is TemporalExecutionMode.DLSSDX12 or TemporalExecutionMode.DLSSNativeDX11
                    ? profile.ModelPreset
                    : DLSSModelPreset.Game;
                var wantNeural = ExecutionMode == TemporalExecutionMode.DLSSDX12 &&
                    runtimePaths.AllowDLSS5Neural &&
                    profile.EnableDLSS5Neural &&
                    !string.IsNullOrEmpty(runtimePaths.DLSS5Path);
                lastAppliedModelPreset = profile.ModelPreset;
                lastAppliedDLSS5       = profile.EnableDLSS5Neural;

                var key = new UpscalerKey(
                    (nint)dev,
                    ExecutionMode,
                    maxRenderW,
                    maxRenderH,
                    outW,
                    outH,
                    useLockedRange,
                    effectivePreset,
                    wantNeural);
                lock (upscalerGate)
                {
                    if (upscaler is not null && createdKey == key)
                    {
                        return NGXParameterStore.NGX_SUCCESS;
                    }

                    upscaler?.Dispose();
                    upscaler = null;
                    downsampler?.Dispose();
                    downsampler         = null;
                    createdKey          = null;
                    displayOutputWidth  = 0U;
                    displayOutputHeight = 0U;
                }

                // 超采样以 1:1 原生抗锯齿在渲染分辨率运行超分器，再经四点双线性降采样写回显示输出有效区域。
                var upscaleW = supersampling ? maxRenderW : outW;
                var upscaleH = supersampling ? maxRenderH : outH;
                ITemporalUpscaler created = CreateUpscaler(dev, context, maxRenderW, maxRenderH, upscaleW, upscaleH, useLockedRange || supersampling, in profile, wantNeural);
                SupersampleDownsampler? createdDownsampler = null;
                try
                {
                    if (supersampling)
                    {
                        createdDownsampler = new(dev, maxRenderW, maxRenderH);
                    }
                }
                catch
                {
                    created.Dispose();
                    throw;
                }
                if (created is D3D12PipelineUpscaler d3d12Upscaler)
                {
                    ActiveRuntimeLabel = d3d12Upscaler.ActiveLabel;
                    DriverOldWarning   = d3d12Upscaler.OldDriverWarning;
                    NeuralStatusLabel  = d3d12Upscaler.NeuralStatus;
                }
                else if (created is DlssD3D11Upscaler dlss11Upscaler)
                {
                    ActiveRuntimeLabel = dlss11Upscaler.ActiveLabel;
                    DriverOldWarning   = false;
                    NeuralStatusLabel  = string.Empty;
                }
                else if (created is XeSSUpscaler xessUpscaler)
                {
                    ActiveRuntimeLabel = "XeSS (DX11)";
                    DriverOldWarning   = xessUpscaler.OldDriverWarning;
                    NeuralStatusLabel  = string.Empty;
                }
                else
                {
                    ActiveRuntimeLabel = "FSR 3.1";
                    DriverOldWarning   = false;
                    NeuralStatusLabel  = string.Empty;
                }

                lock (upscalerGate)
                {
                    upscaler            = created;
                    downsampler         = createdDownsampler;
                    createdKey          = key;
                    displayOutputWidth  = outW;
                    displayOutputHeight = outH;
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
            SupersampleDownsampler? currentDownsampler;
            uint targetDisplayW;
            uint targetDisplayH;
            lock (upscalerGate)
            {
                current            = upscaler;
                currentDownsampler = downsampler;
                targetDisplayW     = displayOutputWidth;
                targetDisplayH     = displayOutputHeight;
            }

            var cam = camera;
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
                CameraNear         = cam.NearPlane,
                CameraFar          = cam.FarPlane,
                CameraFovY         = cam.FovY,
                InfiniteFar        = cam.InfiniteFar,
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

            var gameOutput = dispatch.Output;
            var reportedOutW = current.UpscaleWidth;
            var reportedOutH = current.UpscaleHeight;
            if (currentDownsampler is not null)
            {
                var colorDesc = FSRD3D11.GetDesc(dispatch.Color);
                if (colorDesc.Width < current.MaxRenderWidth || colorDesc.Height < current.MaxRenderHeight)
                {
                    return NGXParameterStore.NGX_FAIL;
                }

                // 超采样时 RenderSizeDetour 会将游戏 SceneOutput 一并扩大至超采样尺寸，但后处理仅读取左上角显示分辨率区域，必须按显示输出尺寸降采样。
                var gameOutDesc = FSRD3D11.GetDesc(gameOutput);
                reportedOutW    = targetDisplayW != 0U ? Math.Min(targetDisplayW, gameOutDesc.Width) : gameOutDesc.Width;
                reportedOutH    = targetDisplayH != 0U ? Math.Min(targetDisplayH, gameOutDesc.Height) : gameOutDesc.Height;
                (dispatch.MotionVectorScaleX, dispatch.MotionVectorScaleY) = CalibrateSupersampleMotionVectorScale(
                    dispatch.MotionVectorScaleX,
                    dispatch.MotionVectorScaleY,
                    dispatch.RenderWidth,
                    dispatch.RenderHeight,
                    reportedOutW,
                    reportedOutH);
                dispatch.Output = currentDownsampler.EnsureIntermediate(gameOutDesc.Format);
            }

            try
            {
                var savedOM = default(FSRD3D11.SavedOutputMerger);
                savedOM.SaveAndUnbind(context);
                try
                {
                    dispatch.Reactive = effectMask.Resolve(context, dispatch.Color);
                    current.Dispatch(context, in dispatch);
                    if (current is D3D12PipelineUpscaler d3d12Pipe)
                    {
                        NeuralStatusLabel = d3d12Pipe.NeuralStatus;
                    }

                    if (currentDownsampler is not null)
                    {
                        currentDownsampler.Dispatch(
                            context,
                            dispatch.Output,
                            current.UpscaleWidth,
                            current.UpscaleHeight,
                            gameOutput,
                            reportedOutW,
                            reportedOutH);
                    }
                    else
                    {
                        CopyOutputToSceneColor(context, gameOutput, dispatch.Color);
                    }
                }
                finally
                {
                    savedOM.Restore(context);
                }

                frameGenMailbox?.Publish(new FrameGenFrameInputs
                {
                    Depth              = dispatch.Depth,
                    MotionVectors      = dispatch.MotionVectors,
                    RenderWidth        = dispatch.RenderWidth,
                    RenderHeight       = dispatch.RenderHeight,
                    JitterX            = dispatch.JitterX,
                    JitterY            = dispatch.JitterY,
                    MotionVectorScaleX = dispatch.MotionVectorScaleX == 0f ? 1f : dispatch.MotionVectorScaleX,
                    MotionVectorScaleY = dispatch.MotionVectorScaleY == 0f ? 1f : dispatch.MotionVectorScaleY,
                    FrameTimeMS        = dispatch.FrameTimeMS,
                    CameraNear         = dispatch.CameraNear,
                    CameraFar          = dispatch.CameraFar,
                    CameraFovY         = dispatch.CameraFovY,
                    InfiniteFar        = dispatch.InfiniteFar,
                    Reset              = dispatch.Reset,
                    CameraPosition     = cam.Position,
                    CameraUp           = cam.Up,
                    CameraRight        = cam.Right,
                    CameraForward      = cam.Forward,
                    ViewMatrix         = cam.ViewMatrix,
                    ProjectionMatrix   = cam.ProjectionMatrix,
                    HasCameraMatrices  = cam.HasMatrices
                });

                var outW = reportedOutW;
                var outH = reportedOutH;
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

        private ITemporalUpscaler CreateUpscaler
        (
            ID3D11Device*        dev,
            ID3D11DeviceContext* context,
            uint                 maxRenderW,
            uint                 maxRenderH,
            uint                 outW,
            uint                 outH,
            bool                 useLockedRange,
            in EffectiveProfile  profile,
            bool                 wantNeural
        )
        {
            switch (ExecutionMode)
            {
                case TemporalExecutionMode.XeSSNativeDX11:
                    if (string.IsNullOrEmpty(runtimePaths.XeSSPath))
                    {
                        throw new FileNotFoundException($"Missing {XeSSRuntimeStore.DX11_DLL_NAME}.");
                    }

                    return new XeSSUpscaler(
                        runtimePaths.XeSSPath,
                        dev,
                        maxRenderW,
                        maxRenderH,
                        outW,
                        outH,
                        useLockedRange,
                        effectMask.Available);

                case TemporalExecutionMode.XeSSDX12:
                    if (string.IsNullOrEmpty(runtimePaths.XeSSPath))
                    {
                        throw new FileNotFoundException($"Missing {XeSSRuntimeStore.DX12_DLL_NAME}.");
                    }

                    return new D3D12PipelineUpscaler(
                        dev,
                        maxRenderW,
                        maxRenderH,
                        outW,
                        outH,
                        profileProvider,
                        bridge => new XeSSD3D12Backend(
                            runtimePaths.XeSSPath,
                            bridge,
                            maxRenderW,
                            maxRenderH,
                            outW,
                            outH,
                            useLockedRange,
                            effectMask.Available));

                case TemporalExecutionMode.FSR4DX12:
                    if (string.IsNullOrEmpty(runtimePaths.FSR4LoaderPath) || string.IsNullOrEmpty(runtimePaths.FSR4UpscalerPath))
                    {
                        throw new FileNotFoundException($"Missing {FidelityFXPairRuntimeStore.LOADER_DLL_NAME} or {FSR4RuntimeStore.UPSCALER_DLL_NAME}.");
                    }

                    return new D3D12PipelineUpscaler(
                        dev,
                        maxRenderW,
                        maxRenderH,
                        outW,
                        outH,
                        profileProvider,
                        bridge => new FfxD3D12Backend(
                            runtimePaths.FSR4LoaderPath,
                            runtimePaths.FSR4UpscalerPath,
                            bridge.Device12,
                            maxRenderW,
                            maxRenderH,
                            outW,
                            outH,
                            camera.InfiniteFar,
                            useLockedRange));

                case TemporalExecutionMode.DLSSNativeDX11:
                {
                    var searchDirs = BuildNGXSearchDirectories(dlss5DLLPath: null);
                    return new DlssD3D11Upscaler(
                        dev,
                        context,
                        searchDirs,
                        maxRenderW,
                        maxRenderH,
                        outW,
                        outH,
                        in profile,
                        runtimePaths.DLSSFileVersion);
                }

                case TemporalExecutionMode.DLSSDX12:
                {
                    var searchDirs = BuildNGXSearchDirectories(runtimePaths.DLSS5Path);
                    var profileCopy = profile;
                    return new D3D12PipelineUpscaler(
                        dev,
                        maxRenderW,
                        maxRenderH,
                        outW,
                        outH,
                        profileProvider,
                        bridge => new DlssD3D12Backend(
                            bridge,
                            searchDirs,
                            maxRenderW,
                            maxRenderH,
                            outW,
                            outH,
                            in profileCopy,
                            runtimePaths.DLSSFileVersion),
                        wantNeural
                            ? bridge => new DlssNrD3D12Pass(bridge, searchDirs, runtimePaths.DLSS5FileVersion)
                            : null);
                }

                default:
                    return new FSR3Upscaler(dev, maxRenderW, maxRenderH, outW, outH);
            }
        }

        private static List<string> BuildNGXSearchDirectories(string? dlss5DLLPath)
        {
            var dirs = new List<string>(3);
            if (!string.IsNullOrEmpty(dlss5DLLPath))
            {
                var nrDir = Path.GetDirectoryName(dlss5DLLPath);
                if (!string.IsNullOrEmpty(nrDir))
                {
                    dirs.Add(nrDir);
                }
            }

            var gameDir = PEBinaryValidator.TryGetGameDirectory();
            if (!string.IsNullOrEmpty(gameDir))
            {
                dirs.Add(gameDir);
            }

            var assemblyDir = DalamudServices.PluginInterface.AssemblyLocation.DirectoryName;
            if (!string.IsNullOrEmpty(assemblyDir))
            {
                dirs.Add(assemblyDir);
            }

            return dirs;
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
                    hasRetired = true;
                }

                if (downsampler is not null)
                {
                    retired.Add(downsampler);
                    downsampler = null;
                    hasRetired  = true;
                }

                createdKey          = null;
                displayOutputWidth  = 0U;
                displayOutputHeight = 0U;
            }
        }

        private void DisposeRetired()
        {
            if (!hasRetired)
            {
                return;
            }

            lock (upscalerGate)
            {
                foreach (var old in retired)
                {
                    old.Dispose();
                }

                retired.Clear();
                hasRetired = false;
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
            renderSizeHook?.Dispose();
            apricotDocParamsHook?.Dispose();
            apricotSetDocParamsHook?.Dispose();
            apricotGetRealSizeHook?.Dispose();

            lock (upscalerGate)
            {
                upscaler?.Dispose();
                upscaler = null;
                downsampler?.Dispose();
                downsampler         = null;
                createdKey          = null;
                displayOutputWidth  = 0U;
                displayOutputHeight = 0U;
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
