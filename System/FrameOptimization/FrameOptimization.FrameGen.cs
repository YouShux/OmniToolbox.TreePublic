using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;
using OmenTools.Interop.Game.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.D3D11_BLEND;
using static TerraFX.Interop.DirectX.D3D11_BLEND_OP;
using static TerraFX.Interop.DirectX.D3D12_RESOURCE_STATES;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;
using KernelTexture = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal enum FrameGenRuntimeState
    {
        Off,
        NeedsRuntime,
        HooksUnavailable,
        DriverConflict,
        Paused,
        WaitingUpscaler,
        Starting,
        Active,
        Error
    }

    internal unsafe struct FrameGenFrameInputs
    {
        public ID3D11Texture2D* Depth;
        public ID3D11Texture2D* MotionVectors;
        public uint             RenderWidth;
        public uint             RenderHeight;
        public float            JitterX;
        public float            JitterY;
        public float            MotionVectorScaleX;
        public float            MotionVectorScaleY;
        public float            FrameTimeMS;
        public float            CameraNear;
        public float            CameraFar;
        public float            CameraFovY;
        public bool             InfiniteFar;
        public bool             Reset;
        public Vector3          CameraPosition;
        public Vector3          CameraUp;
        public Vector3          CameraRight;
        public Vector3          CameraForward;
        public Matrix4x4        ViewMatrix;
        public Matrix4x4        ProjectionMatrix;
        public bool             HasCameraMatrices;
    }

    internal sealed class CameraSnapshot
    (
        float     fovY,
        float     nearPlane,
        float     farPlane,
        bool      infiniteFar,
        Vector3   position,
        Vector3   up,
        Vector3   right,
        Vector3   forward,
        Matrix4x4 viewMatrix,
        Matrix4x4 projectionMatrix,
        bool      hasMatrices
    )
    {
        public static readonly CameraSnapshot Default = new(
            1.0f,
            0.1f,
            1000.0f,
            false,
            Vector3.Zero,
            Vector3.UnitY,
            Vector3.UnitX,
            -Vector3.UnitZ,
            Matrix4x4.Identity,
            Matrix4x4.Identity,
            hasMatrices: false);

        public float     FovY             { get; } = fovY;
        public float     NearPlane        { get; } = nearPlane;
        public float     FarPlane         { get; } = farPlane;
        public bool      InfiniteFar      { get; } = infiniteFar;
        public Vector3   Position         { get; } = position;
        public Vector3   Up               { get; } = up;
        public Vector3   Right            { get; } = right;
        public Vector3   Forward          { get; } = forward;
        public Matrix4x4 ViewMatrix       { get; } = viewMatrix;
        public Matrix4x4 ProjectionMatrix { get; } = projectionMatrix;
        public bool      HasMatrices      { get; } = hasMatrices;
    }

    internal sealed unsafe class FrameGenFrameMailbox
    {
        private readonly object     gate = new();
        private FrameGenFrameInputs latest;
        private bool                hasFrame;
        private volatile bool       wanted;

        public bool Wanted
        {
            get => wanted;
            set
            {
                wanted = value;
                if (!value)
                {
                    Clear();
                }
            }
        }

        public void Publish(in FrameGenFrameInputs inputs)
        {
            if (!wanted)
            {
                return;
            }

            lock (gate)
            {
                latest   = inputs;
                hasFrame = true;
            }
        }

        public bool TryTake(out FrameGenFrameInputs inputs)
        {
            lock (gate)
            {
                if (!hasFrame)
                {
                    inputs = default;
                    return false;
                }

                inputs   = latest;
                hasFrame = false;
                return true;
            }
        }

        public void Clear()
        {
            lock (gate)
            {
                latest   = default;
                hasFrame = false;
            }
        }

        public static bool TrySampleCamera(out CameraSnapshot snapshot)
        {
            snapshot = CameraSnapshot.Default;

            var camMgr = CameraManager.Instance();
            var sceneCam = camMgr != null ? camMgr->CurrentCamera : null;
            var renderCam = sceneCam != null ? sceneCam->RenderCamera : null;
            if (renderCam == null)
            {
                return false;
            }

            var fovY = renderCam->FoV;
            var nearPlane = renderCam->NearPlane;
            var farPlane = renderCam->FarPlane;
            var infiniteFar = !renderCam->FiniteFarPlane;

            var view = (Matrix4x4)renderCam->ViewMatrix;
            var proj = (Matrix4x4)renderCam->ProjectionMatrix;
            var origin = (Vector3)renderCam->Origin;
            var rVec = SafeNormalize(new Vector3(view.M11, view.M21, view.M31), Vector3.UnitX);
            var uVec = SafeNormalize(new Vector3(view.M12, view.M22, view.M32), Vector3.UnitY);
            var fVec = SafeNormalize(new Vector3(view.M13, view.M23, view.M33), -Vector3.UnitZ);
            if (Vector3.Dot(fVec, (Vector3)sceneCam->LookAtVector - origin) < 0f)
            {
                fVec = -fVec;
            }

            var hasMatrices = IsFiniteMatrix(in view) &&
                IsFiniteMatrix(in proj) &&
                MathF.Abs(proj.M11) > 1e-4f &&
                MathF.Abs(proj.M22) > 1e-4f &&
                MathF.Abs(proj.M34) > 0.5f;

            snapshot = new(
                fovY,
                nearPlane,
                farPlane,
                infiniteFar,
                origin,
                uVec,
                rVec,
                fVec,
                hasMatrices ? view : Matrix4x4.Identity,
                hasMatrices ? proj : Matrix4x4.Identity,
                hasMatrices);
            return true;
        }

        internal static bool IsFiniteMatrix(in Matrix4x4 matrix) =>
            float.IsFinite(matrix.M11) && float.IsFinite(matrix.M12) && float.IsFinite(matrix.M13) && float.IsFinite(matrix.M14) &&
            float.IsFinite(matrix.M21) && float.IsFinite(matrix.M22) && float.IsFinite(matrix.M23) && float.IsFinite(matrix.M24) &&
            float.IsFinite(matrix.M31) && float.IsFinite(matrix.M32) && float.IsFinite(matrix.M33) && float.IsFinite(matrix.M34) &&
            float.IsFinite(matrix.M41) && float.IsFinite(matrix.M42) && float.IsFinite(matrix.M43) && float.IsFinite(matrix.M44);

        private static Vector3 SafeNormalize
        (
            Vector3 value,
            Vector3 fallback
        )
        {
            var lenSq = value.LengthSquared();
            return lenSq > 1e-12f && float.IsFinite(lenSq)
                ? value / MathF.Sqrt(lenSq)
                : fallback;
        }
    }

    internal sealed class FSRFrameGenRuntimeStore() : FidelityFXPairRuntimeStore(
        FG_DLL_NAME,
        FSR4RuntimeStore.UPSCALER_DLL_NAME,
        OFFICIAL_FG_URL,
        OFFICIAL_FG_BYTES,
        MAX_FG_IMPORT_BYTES,
        HTTP_CLIENT_NAME,
        "[FrameOptimization] Failed to download AMD FidelityFX Frame Generation DX12 runtime.")
    {
        public const string FG_DLL_NAME   = "amd_fidelityfx_framegeneration_dx12.dll";
        public const long   PACKAGE_BYTES = OFFICIAL_LOADER_BYTES + OFFICIAL_FG_BYTES;

        // 官方 AMD FidelityFX SDK v2.4.0（commit 7539ae8b6568ad29ed78a753404351daf3b5cca7）签名 DLL。
        private const string OFFICIAL_FG_URL     = "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/7539ae8b6568ad29ed78a753404351daf3b5cca7/Kits/FidelityFX/signedbin/amd_fidelityfx_framegeneration_dx12.dll";
        private const long   OFFICIAL_FG_BYTES   = 29_679_376L;
        private const long   MAX_FG_IMPORT_BYTES = 128L * 1024 * 1024;
        private const string HTTP_CLIENT_NAME    = "OmniToolbox.FrameOptimization.FSRFG";

        public bool HasFrameGenOnly => HasEffectOnly;
    }

    internal sealed class DlssFrameGenUnsupportedException(string message) : Exception(message);

    internal unsafe interface IFrameGenBackend : IDisposable
    {
        D3D12InteropBridge Bridge                      { get; }
        uint               DisplayWidth                { get; }
        uint               DisplayHeight               { get; }
        uint               MaxRenderWidth              { get; }
        uint               MaxRenderHeight             { get; }
        bool               InfiniteFar                 { get; }
        int                MaxGeneratedFrames          { get; }
        string             ActiveLabel                 { get; }
        bool               SupportsNativeUIComposition { get; }
        bool               CollectGPUTimestamps        { set; }
        float              LastGenerateGPUMS           { get; }
        ulong              LastGenerateFenceValue      { get; }

        bool WaitForGenerateComplete(uint timeoutMS);

        void Generate
        (
            ID3D11DeviceContext*   d3d11,
            in FrameGenFrameInputs inputs,
            ID3D11Texture2D*       scene,
            ID3D11Texture2D*       uiLayer,
            ReadOnlySpan<nint>     results
        );

        int RecordDirectD3D12
        (
            ID3D12GraphicsCommandList*     list,
            in FrameGenFrameInputs         inputs,
            in D3D12TextureInput           scene,
            D3D12TextureInput?             uiLayer,
            in D3D12TextureInput           depth,
            in D3D12TextureInput           motionVectors,
            ReadOnlySpan<D3D12TextureInput> outputs
        );
    }

    internal sealed unsafe class FfxFrameGenD3D12 : IFrameGenBackend
    {
        private const ulong DESC_CREATE_FG          = 0x00020001UL;
        private const ulong DESC_CONFIGURE_FG       = 0x00020002UL;
        private const ulong DESC_DISPATCH_FG        = 0x00020003UL;
        private const ulong DESC_DISPATCH_PREPARE_V2 = 0x0002000CUL;
        private const ulong DESC_CREATE_FG_VERSION  = 0x0002000EUL;

        // 对应 FidelityFX SDK v2.4.0 ffx_framegeneration.h 的 FFX_FRAMEGENERATION_VERSION（4.0.2）。
        private const uint FFX_FG_VERSION = (4U << 22) | 2U;

        private const uint CREATE_DEPTH_INVERTED  = 1U << 3;
        private const uint CREATE_DEPTH_INFINITE  = 1U << 4;
        private const uint DISPATCH_NO_SWAPCHAIN  = 1U << 3;
        private const uint TRANSFER_FUNCTION_SRGB = 0U;

        [StructLayout(LayoutKind.Sequential)]
        internal struct FfxDimensions2D
        {
            public uint Width;
            public uint Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct FfxRect2D
        {
            public int Left;
            public int Top;
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct CreateFrameGenerationDesc
        {
            public FfxD3D12Backend.FfxHeader Header;
            public uint                      Flags;
            public FfxDimensions2D           DisplaySize;
            public FfxDimensions2D           MaxRenderSize;
            public uint                      BackBufferFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct CreateFrameGenerationVersionDesc
        {
            public FfxD3D12Backend.FfxHeader Header;
            public uint                      Version;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ConfigureFrameGenerationDesc
        {
            public FfxD3D12Backend.FfxHeader   Header;
            public void*                       SwapChain;
            public nint                        PresentCallback;
            public nint                        PresentCallbackUserContext;
            public nint                        FrameGenerationCallback;
            public nint                        FrameGenerationCallbackUserContext;
            public byte                        FrameGenerationEnabled;
            public byte                        AllowAsyncWorkloads;
            public FfxD3D12Backend.FfxResource HudLessColor;
            public uint                        Flags;
            public byte                        OnlyPresentGenerated;
            public FfxRect2D                   GenerationRect;
            public ulong                       FrameID;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct DispatchPrepareV2Desc
        {
            public FfxD3D12Backend.FfxHeader   Header;
            public ulong                       FrameID;
            public uint                        Flags;
            public ID3D12GraphicsCommandList*  CommandList;
            public FfxDimensions2D             RenderSize;
            public float                       JitterX;
            public float                       JitterY;
            public float                       MotionVectorScaleX;
            public float                       MotionVectorScaleY;
            public float                       FrameTimeDelta;
            public byte                        Reset;
            public float                       CameraNear;
            public float                       CameraFar;
            public float                       CameraFovAngleVertical;
            public float                       ViewSpaceToMetersFactor;
            public FfxD3D12Backend.FfxResource Depth;
            public FfxD3D12Backend.FfxResource MotionVectors;
            public Vector3                     CameraPosition;
            public Vector3                     CameraUp;
            public Vector3                     CameraRight;
            public Vector3                     CameraForward;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct DispatchFrameGenerationDesc
        {
            public FfxD3D12Backend.FfxHeader   Header;
            public ID3D12GraphicsCommandList*  CommandList;
            public FfxD3D12Backend.FfxResource PresentColor;
            public FfxD3D12Backend.FfxResource Output0;
            public FfxD3D12Backend.FfxResource Output1;
            public FfxD3D12Backend.FfxResource Output2;
            public FfxD3D12Backend.FfxResource Output3;
            public uint                        NumGeneratedFrames;
            public byte                        Reset;
            public uint                        BackbufferTransferFunction;
            public float                       MinLuminance;
            public float                       MaxLuminance;
            public FfxRect2D                   GenerationRect;
            public ulong                       FrameID;
        }

        private readonly D3D12InteropBridge        bridge;
        private readonly FfxD3D12Backend.NativeAPI api;
        private readonly uint                      width;
        private readonly uint                      height;
        private nint                               context;
        private ulong                              frameID;
        private bool                               firstFrame = true;

        private D3D12Twin? sceneTwin;
        private D3D12Twin? outputTwin;
        private D3D12Twin? depthTwin;
        private D3D12Twin? motionTwin;

        public D3D12InteropBridge Bridge => bridge;

        public uint DisplayWidth => width;

        public uint DisplayHeight => height;

        public uint MaxRenderWidth { get; }

        public uint MaxRenderHeight { get; }

        public bool InfiniteFar { get; }

        public int MaxGeneratedFrames => 1;

        public string ActiveLabel { get; }

        public bool SupportsNativeUIComposition => false;

        public bool CollectGPUTimestamps { private get; set; }

        public float LastGenerateGPUMS => bridge.LastExecuteGPUMS;

        public ulong LastGenerateFenceValue => bridge.LastSubmittedFenceValue;

        public bool WaitForGenerateComplete(uint timeoutMS) =>
            bridge.WaitForFence(LastGenerateFenceValue, timeoutMS);

        public FfxFrameGenD3D12
        (
            string        loaderPath,
            string        fgPath,
            ID3D11Device* device11,
            uint          displayWidth,
            uint          displayHeight,
            uint          maxRenderWidth,
            uint          maxRenderHeight,
            bool          infiniteFar
        )
        {
            width           = displayWidth;
            height          = displayHeight;
            MaxRenderWidth  = maxRenderWidth;
            MaxRenderHeight = maxRenderHeight;
            InfiniteFar     = infiniteFar;

            api    = FfxD3D12Backend.NativeAPI.Load(loaderPath, fgPath);
            bridge = new(device11);
            try
            {
                var backend = new FfxD3D12Backend.FfxBackendDX12
                {
                    Header = { Type = FfxD3D12Backend.DESC_BACKEND_DX12 },
                    Device = bridge.Device12
                };
                var version = new CreateFrameGenerationVersionDesc
                {
                    Header  = { Type = DESC_CREATE_FG_VERSION, Next = &backend.Header },
                    Version = FFX_FG_VERSION
                };
                var create = new CreateFrameGenerationDesc
                {
                    Header           = { Type = DESC_CREATE_FG, Next = &version.Header },
                    Flags            = CREATE_DEPTH_INVERTED | (infiniteFar ? CREATE_DEPTH_INFINITE : 0U),
                    DisplaySize      = new() { Width = displayWidth, Height = displayHeight },
                    MaxRenderSize    = new() { Width = maxRenderWidth, Height = maxRenderHeight },
                    BackBufferFormat = FfxD3D12Backend.MapSurfaceFormat(DXGI_FORMAT_B8G8R8A8_UNORM)
                };

                nint created = nint.Zero;
                var status = api.CreateContext(&created, &create.Header, null);
                if (status != 0U || created == nint.Zero)
                {
                    throw new InvalidOperationException($"ffxCreateContext(FrameGeneration) failed: {status}");
                }

                context = created;
                var provider = QueryProviderName(created);
                ActiveLabel = !string.IsNullOrEmpty(provider) ? $"FSR {provider}" : "FSR FG";
                if (IsDebugLogEnabled)
                {
                    DalamudServices.PluginLog.Information(
                        $"[FrameOptimization] AMD FidelityFX Frame Generation initialized ({ActiveLabel}, display={displayWidth}x{displayHeight}, maxRender={maxRenderWidth}x{maxRenderHeight}).");
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Generate
        (
            ID3D11DeviceContext*   d3d11,
            in FrameGenFrameInputs inputs,
            ID3D11Texture2D*       scene,
            ID3D11Texture2D*       uiLayer,
            ReadOnlySpan<nint>     results
        )
        {
            _ = uiLayer;
            if (context == nint.Zero || bridge.DeviceLost)
            {
                throw new InvalidOperationException("Frame generation D3D12 bridge unavailable.");
            }

            if (results.Length == 0 || results[0] == nint.Zero)
            {
                throw new InvalidOperationException("Frame generation output texture missing.");
            }

            var result = (ID3D11Texture2D*)results[0];
            var depthDesc = FSRD3D11.GetDesc(inputs.Depth);
            var mvDesc = FSRD3D11.GetDesc(inputs.MotionVectors);

            var curScene = bridge.EnsureTwin(ref sceneTwin, DXGI_FORMAT_B8G8R8A8_UNORM, width, height);
            var curOutput = bridge.EnsureTwin(ref outputTwin, DXGI_FORMAT_B8G8R8A8_UNORM, width, height);
            var curDepth = bridge.EnsureTwin(ref depthTwin, DXGI_FORMAT_R32_FLOAT, depthDesc.Width, depthDesc.Height);
            var directMV = bridge.TryOpenDirect(inputs.MotionVectors);
            var curMV = directMV ?? bridge.EnsureTwin(ref motionTwin, mvDesc.Format, mvDesc.Width, mvDesc.Height);

            D3D12InteropBridge.CopyTexture(d3d11, curScene.Texture11, scene, curScene.Input);
            if (directMV is null)
            {
                D3D12InteropBridge.CopyTexture(d3d11, curMV.Texture11, inputs.MotionVectors, curMV.Input);
            }

            bridge.CopyDepthToR32Float(d3d11, inputs.Depth, curDepth, inputs.RenderWidth, inputs.RenderHeight);

            var frame = inputs;
            var reset = inputs.Reset || firstFrame;
            firstFrame = false;
            var id = ++frameID;

            bridge.Execute(
                d3d11,
                list => Record(list, in frame, curScene.Input, curDepth.Input, curMV.Input, curOutput.Input, reset, id),
                CollectGPUTimestamps);

            D3D12InteropBridge.CopyTexture(d3d11, result, curOutput.Texture11, curOutput.Input);
        }

        public int RecordDirectD3D12
        (
            ID3D12GraphicsCommandList*      list,
            in FrameGenFrameInputs          inputs,
            in D3D12TextureInput            scene,
            D3D12TextureInput?              uiLayer,
            in D3D12TextureInput            depth,
            in D3D12TextureInput            motionVectors,
            ReadOnlySpan<D3D12TextureInput> outputs
        )
        {
            _ = uiLayer;
            if (context == nint.Zero || bridge.DeviceLost || outputs.Length == 0 || outputs[0].Resource == null)
            {
                return 0;
            }

            var reset = inputs.Reset || firstFrame;
            firstFrame = false;
            var id = ++frameID;
            Record(list, in inputs, in scene, in depth, in motionVectors, in outputs[0], reset, id);
            return 1;
        }

        private void Record
        (
            ID3D12GraphicsCommandList* list,
            in FrameGenFrameInputs     frame,
            in D3D12TextureInput       scene,
            in D3D12TextureInput       depth,
            in D3D12TextureInput       motionVectors,
            in D3D12TextureInput       output,
            bool                       reset,
            ulong                      id
        )
        {
            var rect = new FfxRect2D { Width = (int)width, Height = (int)height };
            var ctx = context;

            var configure = new ConfigureFrameGenerationDesc
            {
                Header                 = { Type = DESC_CONFIGURE_FG },
                FrameGenerationEnabled = 1,
                Flags                  = DISPATCH_NO_SWAPCHAIN,
                GenerationRect         = rect,
                FrameID                = id
            };
            var cfgStatus = api.Configure(&ctx, &configure.Header);
            if (cfgStatus != 0U)
            {
                throw new InvalidOperationException($"ffxConfigure(FrameGeneration) failed: {cfgStatus}");
            }

            var prepare = new DispatchPrepareV2Desc
            {
                Header                  = { Type = DESC_DISPATCH_PREPARE_V2 },
                FrameID                 = id,
                Flags                   = DISPATCH_NO_SWAPCHAIN,
                CommandList             = list,
                RenderSize              = new() { Width = frame.RenderWidth, Height = frame.RenderHeight },
                JitterX                 = frame.JitterX,
                JitterY                 = frame.JitterY,
                MotionVectorScaleX      = frame.MotionVectorScaleX,
                MotionVectorScaleY      = frame.MotionVectorScaleY,
                FrameTimeDelta          = frame.FrameTimeMS,
                Reset                   = reset ? (byte)1 : (byte)0,
                CameraNear              = frame.CameraNear,
                CameraFar               = frame.CameraFar,
                CameraFovAngleVertical  = frame.CameraFovY,
                ViewSpaceToMetersFactor = 1.0f,
                Depth                   = FfxD3D12Backend.Describe(in depth),
                MotionVectors           = FfxD3D12Backend.Describe(in motionVectors),
                CameraPosition          = frame.CameraPosition,
                CameraUp                = frame.CameraUp,
                CameraRight             = frame.CameraRight,
                CameraForward           = frame.CameraForward
            };
            var prepStatus = api.Dispatch(&ctx, &prepare.Header);
            if (prepStatus != 0U)
            {
                throw new InvalidOperationException($"ffxDispatch(FrameGenerationPrepareV2) failed: {prepStatus}");
            }

            var generate = new DispatchFrameGenerationDesc
            {
                Header                     = { Type = DESC_DISPATCH_FG },
                CommandList                = list,
                PresentColor               = FfxD3D12Backend.Describe(in scene),
                Output0                    = FfxD3D12Backend.Describe(in output),
                NumGeneratedFrames         = 1U,
                Reset                      = reset ? (byte)1 : (byte)0,
                BackbufferTransferFunction = TRANSFER_FUNCTION_SRGB,
                GenerationRect             = rect,
                FrameID                    = id
            };
            var genStatus = api.Dispatch(&ctx, &generate.Header);
            if (genStatus != 0U)
            {
                throw new InvalidOperationException($"ffxDispatch(FrameGeneration) failed: {genStatus}");
            }
        }

        private string? QueryProviderName(nint ctx)
        {
            var provider = new FfxD3D12Backend.FfxProviderVersion
            {
                Header = { Type = FfxD3D12Backend.DESC_QUERY_PROVIDER_VER }
            };
            return api.Query(&ctx, &provider.Header) == 0U && provider.VersionName != null
                ? Marshal.PtrToStringAnsi((nint)provider.VersionName)
                : null;
        }

        public void Dispose()
        {
            bridge.WaitIdle();
            if (context != nint.Zero)
            {
                var current = context;
                _       = api.DestroyContext(&current, null);
                context = nint.Zero;
            }

            D3D12InteropBridge.ReleaseTwin(sceneTwin);
            D3D12InteropBridge.ReleaseTwin(outputTwin);
            D3D12InteropBridge.ReleaseTwin(depthTwin);
            D3D12InteropBridge.ReleaseTwin(motionTwin);
            sceneTwin  = null;
            outputTwin = null;
            depthTwin  = null;
            motionTwin = null;
            bridge.Dispose();
        }
    }

    internal sealed unsafe class NvDlssFrameGenD3D12 : IFrameGenBackend
    {
        private const uint RESULT_FEATURE_NOT_SUPPORTED = 0xBAD00001U;
        private const uint RESULT_FEATURE_NOT_FOUND     = 0xBAD00004U;

        private readonly D3D12InteropBridge bridge;
        private readonly NvNgxD3D12Runtime  runtime;
        private readonly uint               width;
        private readonly uint               height;

        private bool          sessionAcquired;
        private nint          evalParams;
        private nint          featureHandle;
        private ulong         frameID;
        private bool          firstFrame = true;
        private bool          hasPreviousCamera;
        private Matrix4x4     previousViewMatrix = Matrix4x4.Identity;
        private Vector3       previousCameraOrigin;
        private Matrix4x4     previousProjectionMatrix = Matrix4x4.Identity;
        private Matrix4x4*    matrixBuffer;
        private D3D12Twin?    sceneTwin;
        private D3D12Twin?    uiTwin;
        private D3D12Twin?    depthTwin;
        private D3D12Twin?    motionTwin;
        private readonly D3D12Twin?[] outputTwins = new D3D12Twin?[FrameGenController.MAX_GENERATED_FRAMES];
        private uint          lastSubrectRenderW = uint.MaxValue;
        private uint          lastSubrectRenderH = uint.MaxValue;
        private int           lastMultiFrameCount = -1;

        public D3D12InteropBridge Bridge => bridge;

        public uint DisplayWidth => width;

        public uint DisplayHeight => height;

        public uint MaxRenderWidth { get; }

        public uint MaxRenderHeight { get; }

        public bool InfiniteFar { get; }

        public int MaxGeneratedFrames { get; }

        public string ActiveLabel { get; }

        // 裸 NGX nvngx_dlssg.dll 仅将 HUDLess/UI 用作光流掩码参考，不会自动把 UI 叠回 OutputInterpolated；UI 仍须由渲染路径合成。
        public bool SupportsNativeUIComposition => false;

        public bool CollectGPUTimestamps { private get; set; }

        public float LastGenerateGPUMS => bridge.LastExecuteGPUMS;

        public ulong LastGenerateFenceValue => bridge.LastSubmittedFenceValue;

        public bool WaitForGenerateComplete(uint timeoutMS) =>
            bridge.WaitForFence(LastGenerateFenceValue, timeoutMS);

        public NvDlssFrameGenD3D12
        (
            ID3D11Device* device11,
            uint          displayWidth,
            uint          displayHeight,
            uint          maxRenderWidth,
            uint          maxRenderHeight,
            bool          infiniteFar
        )
        {
            width           = displayWidth;
            height          = displayHeight;
            MaxRenderWidth  = maxRenderWidth;
            MaxRenderHeight = maxRenderHeight;
            InfiniteFar     = infiniteFar;

            try
            {
                runtime = NvNgxD3D12Runtime.Load();
            }
            catch (FileNotFoundException exception)
            {
                throw new DlssFrameGenUnsupportedException(exception.Message);
            }

            bridge = new(device11);
            try
            {
                matrixBuffer    = (Matrix4x4*)NativeMemory.Alloc((nuint)(5 * sizeof(Matrix4x4)));
                matrixBuffer[0] = Matrix4x4.Identity;
                matrixBuffer[1] = Matrix4x4.Identity;
                matrixBuffer[2] = Matrix4x4.Identity;
                matrixBuffer[3] = Matrix4x4.Identity;
                matrixBuffer[4] = Matrix4x4.Identity;

                runtime.AcquireSession(bridge.Device12, []);
                sessionAcquired = true;

                nint capParams = nint.Zero;
                var capResult = runtime.GetCapabilityParameters(&capParams);
                if (!NvNgxD3D12Runtime.IsSuccess(capResult) || capParams == nint.Zero)
                {
                    throw new DlssFrameGenUnsupportedException(
                        $"NVSDK_NGX_D3D12_GetCapabilityParameters failed: {NvNgxD3D12Runtime.FormatResult(capResult)}");
                }

                var maxMulti = 1;
                try
                {
                    var availRes = NvNgxParameterProxy.GetInt(capParams, "FrameGeneration.Available\0"u8, out var available);
                    if (!NvNgxD3D12Runtime.IsSuccess(availRes) || available == 0)
                    {
                        _ = NvNgxParameterProxy.GetUInt(capParams, "FrameGeneration.FeatureInitResult\0"u8, out var initReason);
                        throw new DlssFrameGenUnsupportedException(
                            $"NVIDIA DLSS Frame Generation unavailable ({NvNgxD3D12Runtime.FormatResult(initReason)}).");
                    }

                    if (NvNgxD3D12Runtime.IsSuccess(NvNgxParameterProxy.GetInt(capParams, "DLSSG.MultiFrameCountMax\0"u8, out var capMax)) &&
                        capMax > 0)
                    {
                        maxMulti = Math.Clamp(capMax, 1, FrameGenController.MAX_GENERATED_FRAMES);
                    }
                }
                finally
                {
                    _ = runtime.DestroyParameters(capParams);
                }

                MaxGeneratedFrames = maxMulti;

                nint allocated = nint.Zero;
                var allocResult = runtime.AllocateParameters(&allocated);
                if (!NvNgxD3D12Runtime.IsSuccess(allocResult) || allocated == nint.Zero)
                {
                    throw new InvalidOperationException(
                        $"NVSDK_NGX_D3D12_AllocateParameters failed: {NvNgxD3D12Runtime.FormatResult(allocResult)}");
                }

                evalParams = allocated;

                NvNgxParameterProxy.SetUInt(evalParams, "CreationNodeMask\0"u8, 1U);
                NvNgxParameterProxy.SetUInt(evalParams, "VisibilityNodeMask\0"u8, 1U);
                NvNgxParameterProxy.SetUInt(evalParams, "Width\0"u8, displayWidth);
                NvNgxParameterProxy.SetUInt(evalParams, "Height\0"u8, displayHeight);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.Width\0"u8, displayWidth);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.Height\0"u8, displayHeight);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.BackbufferFormat\0"u8, (uint)DXGI_FORMAT_B8G8R8A8_UNORM);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.InternalWidth\0"u8, maxRenderWidth);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.InternalHeight\0"u8, maxRenderHeight);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.DynamicResolution\0"u8, 1U);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.SynchronousInit\0"u8, 1U);

                uint createResult = 0U;
                nint createdHandle = nint.Zero;
                bridge.ExecuteImmediate(list =>
                {
                    nint localHandle = nint.Zero;
                    createResult  = runtime.CreateFeature(list, NvNgxD3D12Runtime.FEATURE_FRAME_GENERATION, evalParams, &localHandle);
                    createdHandle = localHandle;
                });

                if (!NvNgxD3D12Runtime.IsSuccess(createResult) || createdHandle == nint.Zero)
                {
                    var message = $"NVSDK_NGX_D3D12_CreateFeature(DLSSG) failed: {NvNgxD3D12Runtime.FormatResult(createResult)}";
                    if (createResult is RESULT_FEATURE_NOT_SUPPORTED or RESULT_FEATURE_NOT_FOUND)
                    {
                        throw new DlssFrameGenUnsupportedException(message);
                    }

                    throw new InvalidOperationException(message);
                }

                featureHandle = createdHandle;
                InitializeInvariantEvalParameters();
                var version = NvNgxD3D12Runtime.ResolveDLSSGVersion();
                var sm86Tag = NvNgxD3D12Runtime.IsSm86ProxyLoaded() ? " · SM86" : string.Empty;
                ActiveLabel = version.Length > 0 ? $"DLSS FG {version}{sm86Tag}" : $"DLSS FG{sm86Tag}";
                if (IsDebugLogEnabled)
                {
                    DalamudServices.PluginLog.Information(
                        $"[FrameOptimization] NVIDIA DLSS Frame Generation initialized ({ActiveLabel}, display={displayWidth}x{displayHeight}, maxRender={maxRenderWidth}x{maxRenderHeight}, maxMultiplier={1 + MaxGeneratedFrames}x).");
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal static void BuildReverseZProjection
        (
            float         fovY,
            float         aspect,
            float         nearPlane,
            float         farPlane,
            bool          infiniteFar,
            out Matrix4x4 projMat,
            out Matrix4x4 invProj,
            out float     safeFov,
            out float     safeNear,
            out float     safeFar
        )
        {
            safeFov = float.IsFinite(fovY) ? Math.Clamp(fovY, 0.05f, 3.0f) : 1.0f;
            var safeAspect = float.IsFinite(aspect) && aspect > 0.05f ? aspect : 16f / 9f;
            safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
            var useInfinite = infiniteFar || !float.IsFinite(farPlane) || farPlane <= safeNear + 1e-3f;
            safeFar = useInfinite ? float.PositiveInfinity : farPlane;

            var ys = 1f / MathF.Tan(safeFov * 0.5f);
            var xs = ys / safeAspect;
            var a = useInfinite ? 0f : safeNear / (safeFar - safeNear);
            var b = useInfinite ? safeNear : safeFar * safeNear / (safeFar - safeNear);

            // FFXIV 使用右手系反向深度投影（M34 = -1，近平面映射到 1，远平面映射到 0）。
            projMat = new Matrix4x4(
                xs, 0f, 0f, 0f,
                0f, ys, 0f, 0f,
                0f, 0f, a,  -1f,
                0f, 0f, b,  0f);
            if (!Matrix4x4.Invert(projMat, out invProj))
            {
                invProj = Matrix4x4.Identity;
            }
        }

        // 以当前相机原点为中心求 View_curr -> View_prev，避免大世界坐标直接求逆产生的 FP32 精度损失。
        internal static Matrix4x4 ComputeViewToPrevView
        (
            in Matrix4x4 currentView,
            in Vector3   currentOrigin,
            in Matrix4x4 previousView,
            in Vector3   previousOrigin
        )
        {
            var currRotT = new Matrix4x4(
                currentView.M11, currentView.M21, currentView.M31, 0f,
                currentView.M12, currentView.M22, currentView.M32, 0f,
                currentView.M13, currentView.M23, currentView.M33, 0f,
                0f,              0f,              0f,              1f);
            var prevRot = new Matrix4x4(
                previousView.M11, previousView.M12, previousView.M13, 0f,
                previousView.M21, previousView.M22, previousView.M23, 0f,
                previousView.M31, previousView.M32, previousView.M33, 0f,
                0f,               0f,               0f,               1f);
            var delta = currRotT * prevRot;
            var translation = Vector3.TransformNormal(currentOrigin - previousOrigin, prevRot);
            delta.M41 = translation.X;
            delta.M42 = translation.Y;
            delta.M43 = translation.Z;
            delta.M44 = 1f;
            return delta;
        }

        internal static void BuildFrameMatrices
        (
            in FrameGenFrameInputs frame,
            float                  aspect,
            bool                   reset,
            bool                   hasPrevious,
            in Matrix4x4           prevView,
            in Vector3             prevOrigin,
            in Matrix4x4           prevProj,
            out Matrix4x4          viewToClip,
            out Matrix4x4          clipToView,
            out Matrix4x4          clipToPrevClip,
            out Matrix4x4          prevClipToClip,
            out float              safeFov,
            out float              safeNear,
            out float              safeFar
        )
        {
            BuildReverseZProjection(
                frame.CameraFovY,
                aspect,
                frame.CameraNear,
                frame.CameraFar,
                frame.InfiniteFar,
                out viewToClip,
                out clipToView,
                out safeFov,
                out safeNear,
                out safeFar);

            if (frame.HasCameraMatrices &&
                FrameGenFrameMailbox.IsFiniteMatrix(in frame.ProjectionMatrix) &&
                Matrix4x4.Invert(frame.ProjectionMatrix, out var invertedProj) &&
                FrameGenFrameMailbox.IsFiniteMatrix(in invertedProj))
            {
                viewToClip = frame.ProjectionMatrix;
                clipToView = invertedProj;
            }

            clipToPrevClip = Matrix4x4.Identity;
            prevClipToClip = Matrix4x4.Identity;
            if (reset || !hasPrevious || !frame.HasCameraMatrices)
            {
                return;
            }

            var viewToPrevView = ComputeViewToPrevView(in frame.ViewMatrix, in frame.CameraPosition, in prevView, in prevOrigin);
            var candidate = clipToView * viewToPrevView * prevProj;
            if (FrameGenFrameMailbox.IsFiniteMatrix(in candidate) &&
                Matrix4x4.Invert(candidate, out var candidateInverse) &&
                FrameGenFrameMailbox.IsFiniteMatrix(in candidateInverse))
            {
                clipToPrevClip = candidate;
                prevClipToClip = candidateInverse;
            }
        }

        public void Generate
        (
            ID3D11DeviceContext*   d3d11,
            in FrameGenFrameInputs inputs,
            ID3D11Texture2D*       scene,
            ID3D11Texture2D*       uiLayer,
            ReadOnlySpan<nint>     results
        )
        {
            if (featureHandle == nint.Zero || evalParams == nint.Zero || bridge.DeviceLost)
            {
                throw new InvalidOperationException("NVIDIA DLSS Frame Generation D3D12 bridge unavailable.");
            }

            var count = Math.Clamp(results.Length, 1, MaxGeneratedFrames);
            for (var index = 0; index < count; index++)
            {
                if (results[index] == nint.Zero)
                {
                    throw new InvalidOperationException("Frame generation output texture missing.");
                }
            }

            var depthDesc = FSRD3D11.GetDesc(inputs.Depth);
            var mvDesc = FSRD3D11.GetDesc(inputs.MotionVectors);

            var curScene = bridge.EnsureTwin(ref sceneTwin, DXGI_FORMAT_B8G8R8A8_UNORM, width, height);
            var curDepth = bridge.EnsureTwin(ref depthTwin, DXGI_FORMAT_R32_FLOAT, depthDesc.Width, depthDesc.Height);
            var directMV = bridge.TryOpenDirect(inputs.MotionVectors);
            var curMV = directMV ?? bridge.EnsureTwin(ref motionTwin, mvDesc.Format, mvDesc.Width, mvDesc.Height);
            D3D12TextureInput? curUI = null;
            if (uiLayer != null)
            {
                var uiShared = bridge.EnsureTwin(ref uiTwin, DXGI_FORMAT_B8G8R8A8_UNORM, width, height);
                D3D12InteropBridge.CopyTexture(d3d11, uiShared.Texture11, uiLayer, uiShared.Input);
                curUI = uiShared.Input;
            }

            for (var index = 0; index < count; index++)
            {
                _ = bridge.EnsureTwin(ref outputTwins[index], DXGI_FORMAT_B8G8R8A8_UNORM, width, height);
            }

            D3D12InteropBridge.CopyTexture(d3d11, curScene.Texture11, scene, curScene.Input);
            if (directMV is null)
            {
                D3D12InteropBridge.CopyTexture(d3d11, curMV.Texture11, inputs.MotionVectors, curMV.Input);
            }

            var renderW = Math.Clamp(inputs.RenderWidth, 1U, depthDesc.Width);
            var renderH = Math.Clamp(inputs.RenderHeight, 1U, depthDesc.Height);
            bridge.CopyDepthToR32Float(d3d11, inputs.Depth, curDepth, renderW, renderH);

            var frame = inputs;
            var reset = inputs.Reset || firstFrame;
            firstFrame = false;
            var id = ++frameID;

            bridge.Execute(
                d3d11,
                list =>
                {
                    Span<D3D12TextureInput> outs = stackalloc D3D12TextureInput[count];
                    for (var index = 0; index < count; index++)
                    {
                        outs[index] = outputTwins[index]!.Input;
                    }

                    Record(list, in frame, curScene.Input, curUI, curDepth.Input, curMV.Input, renderW, renderH, outs, reset, id);
                },
                CollectGPUTimestamps);

            for (var index = 0; index < count; index++)
            {
                var outTwin = outputTwins[index]!;
                D3D12InteropBridge.CopyTexture(d3d11, (ID3D11Texture2D*)results[index], outTwin.Texture11, outTwin.Input);
            }
        }

        public int RecordDirectD3D12
        (
            ID3D12GraphicsCommandList*      list,
            in FrameGenFrameInputs          inputs,
            in D3D12TextureInput            scene,
            D3D12TextureInput?              uiLayer,
            in D3D12TextureInput            depth,
            in D3D12TextureInput            motionVectors,
            ReadOnlySpan<D3D12TextureInput> outputs
        )
        {
            if (featureHandle == nint.Zero || evalParams == nint.Zero || bridge.DeviceLost || outputs.Length == 0)
            {
                return 0;
            }

            var count = Math.Clamp(outputs.Length, 1, MaxGeneratedFrames);
            var renderW = Math.Clamp(inputs.RenderWidth, 1U, depth.Width);
            var renderH = Math.Clamp(inputs.RenderHeight, 1U, depth.Height);
            var reset = inputs.Reset || firstFrame;
            firstFrame = false;
            var id = ++frameID;

            Record(list, in inputs, in scene, uiLayer, in depth, in motionVectors, renderW, renderH, outputs[..count], reset, id);
            return count;
        }

        private void Record
        (
            ID3D12GraphicsCommandList*      list,
            in FrameGenFrameInputs          frame,
            in D3D12TextureInput            scene,
            D3D12TextureInput?              uiLayer,
            in D3D12TextureInput            depth,
            in D3D12TextureInput            motionVectors,
            uint                            renderWidth,
            uint                            renderHeight,
            ReadOnlySpan<D3D12TextureInput> outputs,
            bool                            reset,
            ulong                           id
        )
        {
            var count = outputs.Length;
            var uiResource = uiLayer is { Resource: not null } ui ? ui.Resource : null;

            TransitionResources(
                list,
                scene.Resource,
                uiResource,
                depth.Resource,
                motionVectors.Resource,
                outputs,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS);

            var aspect = (float)width / Math.Max(1U, height);
            BuildFrameMatrices(
                in frame,
                aspect,
                reset,
                hasPreviousCamera,
                in previousViewMatrix,
                in previousCameraOrigin,
                in previousProjectionMatrix,
                out matrixBuffer[0],
                out matrixBuffer[1],
                out matrixBuffer[3],
                out matrixBuffer[4],
                out var safeFov,
                out var safeNear,
                out var safeFar);

            if (frame.HasCameraMatrices)
            {
                previousViewMatrix       = frame.ViewMatrix;
                previousCameraOrigin     = frame.CameraPosition;
                previousProjectionMatrix = matrixBuffer[0];
                hasPreviousCamera        = true;
            }
            else
            {
                hasPreviousCamera = false;
            }

            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.Backbuffer\0"u8, scene.Resource);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.HUDLess\0"u8, uiResource != null ? scene.Resource : null);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.UI\0"u8, uiResource);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.MVecs\0"u8, motionVectors.Resource);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.Depth\0"u8, depth.Resource);

            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.JitterOffsetX\0"u8, frame.JitterX);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.JitterOffsetY\0"u8, frame.JitterY);
            // DLSSG.MvecScale 与 DLSS SR 一致按渲染分辨率像素单位缩放（RTX 5070 Ti 0.5x 与 1.5x 超采样实测确认）。
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.MvecScaleX\0"u8, D3D12UpscalerHelpers.NormalizeMotionVectorScale(frame.MotionVectorScaleX));
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.MvecScaleY\0"u8, D3D12UpscalerHelpers.NormalizeMotionVectorScale(frame.MotionVectorScaleY));
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraPosX\0"u8, frame.CameraPosition.X);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraPosY\0"u8, frame.CameraPosition.Y);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraPosZ\0"u8, frame.CameraPosition.Z);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraUpX\0"u8, frame.CameraUp.X);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraUpY\0"u8, frame.CameraUp.Y);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraUpZ\0"u8, frame.CameraUp.Z);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraRightX\0"u8, frame.CameraRight.X);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraRightY\0"u8, frame.CameraRight.Y);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraRightZ\0"u8, frame.CameraRight.Z);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraFwdX\0"u8, frame.CameraForward.X);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraFwdY\0"u8, frame.CameraForward.Y);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraFwdZ\0"u8, frame.CameraForward.Z);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraNear\0"u8, safeNear);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraFar\0"u8, safeFar);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraFOV\0"u8, safeFov);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraAspectRatio\0"u8, aspect);

            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.Reset\0"u8, reset ? 1U : 0U);
            NvNgxParameterProxy.SetVoidPointer(evalParams, "DLSSG.CmdAlloc\0"u8, bridge.ActiveCommandAllocator);
            NvNgxParameterProxy.SetULong(evalParams, "DLSSG.BackbufferFrameID\0"u8, id);

            if (renderWidth != lastSubrectRenderW || renderHeight != lastSubrectRenderH)
            {
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.MVecsSubrectWidth\0"u8, renderWidth);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.MVecsSubrectHeight\0"u8, renderHeight);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.DepthSubrectWidth\0"u8, renderWidth);
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.DepthSubrectHeight\0"u8, renderHeight);
                lastSubrectRenderW = renderWidth;
                lastSubrectRenderH = renderHeight;
            }

            if (count != lastMultiFrameCount)
            {
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.MultiFrameCount\0"u8, (uint)count);
                lastMultiFrameCount = count;
            }

            var evalError = NvNgxD3D12Runtime.RESULT_SUCCESS;
            for (var index = 0; index < count; index++)
            {
                NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.MultiFrameIndex\0"u8, (uint)(index + 1));
                NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.OutputInterpolated\0"u8, outputs[index].Resource);
                var result = runtime.EvaluateFeature(list, featureHandle, evalParams, nint.Zero);
                if (!NvNgxD3D12Runtime.IsSuccess(result) && NvNgxD3D12Runtime.IsSuccess(evalError))
                {
                    evalError = result;
                }
            }

            TransitionResources(
                list,
                scene.Resource,
                uiResource,
                depth.Resource,
                motionVectors.Resource,
                outputs,
                D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATE_COMMON);

            if (!NvNgxD3D12Runtime.IsSuccess(evalError))
            {
                throw new InvalidOperationException(
                    $"NVSDK_NGX_D3D12_EvaluateFeature(DLSSG) failed: {NvNgxD3D12Runtime.FormatResult(evalError)}");
            }
        }

        private void InitializeInvariantEvalParameters()
        {
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.HUDLess\0"u8, null);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.UI\0"u8, null);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.OutputReal\0"u8, null);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSSG.OutputDisableInterpolation\0"u8, null);

            NvNgxParameterProxy.SetVoidPointer(evalParams, "DLSSG.CameraViewToClip\0"u8, &matrixBuffer[0]);
            NvNgxParameterProxy.SetVoidPointer(evalParams, "DLSSG.ClipToCameraView\0"u8, &matrixBuffer[1]);
            NvNgxParameterProxy.SetVoidPointer(evalParams, "DLSSG.ClipToLensClip\0"u8, &matrixBuffer[2]);
            NvNgxParameterProxy.SetVoidPointer(evalParams, "DLSSG.ClipToPrevClip\0"u8, &matrixBuffer[3]);
            NvNgxParameterProxy.SetVoidPointer(evalParams, "DLSSG.PrevClipToClip\0"u8, &matrixBuffer[4]);

            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraPinholeOffsetX\0"u8, 0f);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.CameraPinholeOffsetY\0"u8, 0f);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.ColorBuffersHDR\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.DepthInverted\0"u8, 1U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.CameraMotionIncluded\0"u8, 1U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.AutomodeOverrideReset\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.NotRenderingGameFrames\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.OrthoProjection\0"u8, 0U);
            // Streamline sl::INVALID_FLOAT 语义，避免与静止像素的 0 运动矢量冲突。
            NvNgxParameterProxy.SetFloat(evalParams, "DLSSG.MvecInvalidValue\0"u8, float.MaxValue);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.MvecDilated\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.MenuDetectionEnabled\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.EnableInterp\0"u8, 1U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.IsRecording\0"u8, 1U);
            NvNgxParameterProxy.SetVoidPointer(evalParams, "DLSSG.CmdQueue\0"u8, bridge.CommandQueue);

            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.MVecsSubrectBaseX\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.MVecsSubrectBaseY\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.DepthSubrectBaseX\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.DepthSubrectBaseY\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.InputBackbufferSubrectBaseX\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.InputBackbufferSubrectBaseY\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.InputBackbufferSubrectWidth\0"u8, width);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.InputBackbufferSubrectHeight\0"u8, height);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.BackbufferSubrectBaseX\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.BackbufferSubrectBaseY\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.BackbufferSubrectWidth\0"u8, width);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.BackbufferSubrectHeight\0"u8, height);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.OutputInterpolatedSubrectBaseX\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.OutputInterpolatedSubrectBaseY\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.OutputInterpolatedSubrectWidth\0"u8, width);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.OutputInterpolatedSubrectHeight\0"u8, height);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.HUDLessSubrectBaseX\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.HUDLessSubrectBaseY\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.HUDLessSubrectWidth\0"u8, width);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.HUDLessSubrectHeight\0"u8, height);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.UISubrectBaseX\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.UISubrectBaseY\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.UISubrectWidth\0"u8, width);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.UISubrectHeight\0"u8, height);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.OutputRealSubrectBaseX\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.OutputRealSubrectBaseY\0"u8, 0U);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.OutputRealSubrectWidth\0"u8, width);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSSG.OutputRealSubrectHeight\0"u8, height);
        }

        private static void TransitionResources
        (
            ID3D12GraphicsCommandList*      list,
            ID3D12Resource*                 scene,
            ID3D12Resource*                 uiLayer,
            ID3D12Resource*                 depth,
            ID3D12Resource*                 motionVectors,
            ReadOnlySpan<D3D12TextureInput> outputs,
            D3D12_RESOURCE_STATES           inputFrom,
            D3D12_RESOURCE_STATES           inputTo,
            D3D12_RESOURCE_STATES           outputFrom,
            D3D12_RESOURCE_STATES           outputTo
        )
        {
            var barriers = stackalloc D3D12_RESOURCE_BARRIER[4 + FrameGenController.MAX_GENERATED_FRAMES];
            var count = 0;
            barriers[count++] = D3D12_RESOURCE_BARRIER.InitTransition(scene, inputFrom, inputTo);
            if (uiLayer != null)
            {
                barriers[count++] = D3D12_RESOURCE_BARRIER.InitTransition(uiLayer, inputFrom, inputTo);
            }

            barriers[count++] = D3D12_RESOURCE_BARRIER.InitTransition(depth, inputFrom, inputTo);
            barriers[count++] = D3D12_RESOURCE_BARRIER.InitTransition(motionVectors, inputFrom, inputTo);
            for (var index = 0; index < outputs.Length; index++)
            {
                barriers[count++] = D3D12_RESOURCE_BARRIER.InitTransition(outputs[index].Resource, outputFrom, outputTo);
            }

            list->ResourceBarrier((uint)count, barriers);
        }

        public void Dispose()
        {
            bridge.WaitIdle();
            if (featureHandle != nint.Zero)
            {
                _             = runtime.ReleaseFeature(featureHandle);
                featureHandle = nint.Zero;
            }

            if (evalParams != nint.Zero)
            {
                _          = runtime.DestroyParameters(evalParams);
                evalParams = nint.Zero;
            }

            D3D12InteropBridge.ReleaseTwin(sceneTwin);
            D3D12InteropBridge.ReleaseTwin(uiTwin);
            D3D12InteropBridge.ReleaseTwin(depthTwin);
            D3D12InteropBridge.ReleaseTwin(motionTwin);
            sceneTwin  = null;
            uiTwin     = null;
            depthTwin  = null;
            motionTwin = null;
            for (var index = 0; index < outputTwins.Length; index++)
            {
                D3D12InteropBridge.ReleaseTwin(outputTwins[index]);
                outputTwins[index] = null;
            }

            if (sessionAcquired)
            {
                sessionAcquired = false;
                runtime.ReleaseSession(bridge.Device12);
            }

            bridge.Dispose();

            if (matrixBuffer != null)
            {
                NativeMemory.Free(matrixBuffer);
                matrixBuffer = null;
            }
        }
    }

    internal sealed unsafe class UiLayerBlend : IDisposable
    {
        private const string UI_COMPOSITE_HLSL = """
            Texture2D<float4> UiTex : register(t0);

            float4 VS(uint id : SV_VertexID) : SV_Position
            {
                float2 uv = float2((id << 1) & 2, id & 2);
                return float4(uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
            }

            float4 PS(float4 position : SV_Position) : SV_Target
            {
                return UiTex.Load(int3(position.xy, 0));
            }
            """;

        private static readonly object ShaderGate = new();
        private static byte[]?         cachedVS;
        private static byte[]?         cachedPS;

        private ID3D11DeviceContext1*   context1;
        private ID3D11Multithread*      multithread;
        private ID3DDeviceContextState* state;
        private ID3D11VertexShader*     vertexShader;
        private ID3D11PixelShader*      pixelShader;
        private ID3D11BlendState*       blendState;

        internal static (byte[] VS, byte[] PS) GetCompiledShaders()
        {
            lock (ShaderGate)
            {
                if (cachedVS is not null && cachedPS is not null)
                {
                    return (cachedVS, cachedPS);
                }

                var vs = CompileShader(UI_COMPOSITE_HLSL, "VS\0", "vs_5_0\0");
                var ps = CompileShader(UI_COMPOSITE_HLSL, "PS\0", "ps_5_0\0");
                cachedVS = vs;
                cachedPS = ps;
                return (vs, ps);
            }
        }

        public void Draw
        (
            ID3D11DeviceContext*      context,
            ID3D11RenderTargetView*   target,
            uint                      width,
            uint                      height,
            ID3D11ShaderResourceView* source,
            bool                      blend
        )
        {
            if (target == null)
            {
                return;
            }

            Span<nint> single = stackalloc nint[1] { (nint)target };
            DrawBatch(context, single, width, height, source, blend);
        }

        public void DrawBatch
        (
            ID3D11DeviceContext*      context,
            ReadOnlySpan<nint>        targets,
            uint                      width,
            uint                      height,
            ID3D11ShaderResourceView* source,
            bool                      blend
        )
        {
            if (context == null || targets.Length == 0 || source == null || width == 0U || height == 0U)
            {
                return;
            }

            if (state == null)
            {
                CreateResources(context);
            }

            multithread->Enter();
            ID3DDeviceContextState* previous = null;
            context1->SwapDeviceContextState(state, &previous);
            try
            {
                var viewport = new D3D11_VIEWPORT { Width = width, Height = height, MaxDepth = 1f };
                context->OMSetBlendState(blend ? blendState : null, null, uint.MaxValue);
                context->RSSetViewports(1U, &viewport);
                context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
                context->VSSetShader(vertexShader, null, 0U);
                context->PSSetShader(pixelShader, null, 0U);
                context->PSSetShaderResources(0U, 1U, &source);

                for (var index = 0; index < targets.Length; index++)
                {
                    var target = (ID3D11RenderTargetView*)targets[index];
                    if (target == null)
                    {
                        continue;
                    }

                    context->OMSetRenderTargets(1U, &target, null);
                    context->Draw(3U, 0U);
                }

                ID3D11ShaderResourceView* noView = null;
                context->PSSetShaderResources(0U, 1U, &noView);
                context->OMSetRenderTargets(0U, null, null);
            }
            finally
            {
                context1->SwapDeviceContextState(previous, null);
                multithread->Leave();
                if (previous != null)
                {
                    previous->Release();
                }
            }
        }

        private void CreateResources(ID3D11DeviceContext* context)
        {
            ID3D11Device* device = null;
            context->GetDevice(&device);
            if (device == null)
            {
                throw new InvalidOperationException("ID3D11DeviceContext::GetDevice returned null.");
            }

            ID3D11Device1* device1 = null;
            try
            {
                context1    = Query<ID3D11DeviceContext1>(context, "ID3D11DeviceContext1");
                multithread = Query<ID3D11Multithread>(context, "ID3D11Multithread");
                device1     = Query<ID3D11Device1>(device, "ID3D11Device1");

                var level = device->GetFeatureLevel();
                var flags = (device->GetCreationFlags() & (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_SINGLETHREADED) != 0U
                    ? (uint)D3D11_1_CREATE_DEVICE_CONTEXT_STATE_FLAG.D3D11_1_CREATE_DEVICE_CONTEXT_STATE_SINGLETHREADED
                    : 0U;
                ID3DDeviceContextState* created = null;
                var stateHR = device1->CreateDeviceContextState(flags, &level, 1U, D3D11.D3D11_SDK_VERSION, Win32.__uuidof<ID3D11Device>(), null, &created);
                if (Win32.FAILED(stateHR) || created == null)
                {
                    throw new InvalidOperationException($"CreateDeviceContextState failed: 0x{stateHR.Value:X8}");
                }

                state = created;

                var (vsBytes, psBytes) = GetCompiledShaders();
                fixed (byte* vsPtr = vsBytes)
                {
                    ID3D11VertexShader* vs = null;
                    var hr = device->CreateVertexShader(vsPtr, (nuint)vsBytes.Length, null, &vs);
                    if (Win32.FAILED(hr) || vs == null)
                    {
                        throw new InvalidOperationException($"CreateVertexShader(UiComposite) failed: 0x{hr.Value:X8}");
                    }

                    vertexShader = vs;
                }

                fixed (byte* psPtr = psBytes)
                {
                    ID3D11PixelShader* ps = null;
                    var hr = device->CreatePixelShader(psPtr, (nuint)psBytes.Length, null, &ps);
                    if (Win32.FAILED(hr) || ps == null)
                    {
                        throw new InvalidOperationException($"CreatePixelShader(UiComposite) failed: 0x{hr.Value:X8}");
                    }

                    pixelShader = ps;
                }

                D3D11_BLEND_DESC desc = default;
                desc.RenderTarget[0] = new D3D11_RENDER_TARGET_BLEND_DESC
                {
                    BlendEnable           = Win32.TRUE,
                    SrcBlend              = D3D11_BLEND_ONE,
                    DestBlend             = D3D11_BLEND_INV_SRC_ALPHA,
                    BlendOp               = D3D11_BLEND_OP_ADD,
                    SrcBlendAlpha         = D3D11_BLEND_ONE,
                    DestBlendAlpha        = D3D11_BLEND_INV_SRC_ALPHA,
                    BlendOpAlpha          = D3D11_BLEND_OP_ADD,
                    RenderTargetWriteMask = (byte)D3D11_COLOR_WRITE_ENABLE.D3D11_COLOR_WRITE_ENABLE_ALL
                };
                ID3D11BlendState* createdBlend = null;
                var blendHR = device->CreateBlendState(&desc, &createdBlend);
                if (Win32.FAILED(blendHR) || createdBlend == null)
                {
                    throw new InvalidOperationException($"CreateBlendState(UiComposite) failed: 0x{blendHR.Value:X8}");
                }

                blendState = createdBlend;
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                FSRD3D11.Release(device1);
                device->Release();
            }
        }

        private static T* Query<T>
        (
            void*  source,
            string name
        ) where T : unmanaged, IUnknown.Interface
        {
            T* result = null;
            var hr = ((IUnknown*)source)->QueryInterface(Win32.__uuidof<T>(), (void**)&result);
            if (Win32.FAILED(hr) || result == null)
            {
                throw new InvalidOperationException($"QueryInterface<{name}> failed: 0x{hr.Value:X8}");
            }

            return result;
        }

        private static byte[] CompileShader
        (
            string hlsl,
            string entryNull,
            string targetNull
        )
        {
            ID3DBlob* code = null;
            ID3DBlob* err = null;
            try
            {
                var srcBytes = Encoding.ASCII.GetBytes(hlsl);
                var entryBytes = Encoding.ASCII.GetBytes(entryNull);
                var targetBytes = Encoding.ASCII.GetBytes(targetNull);
                HRESULT hr;
                fixed (byte* srcPtr = srcBytes)
                fixed (byte* entryPtr = entryBytes)
                fixed (byte* targetPtr = targetBytes)
                {
                    hr = DirectX.D3DCompile(
                        srcPtr,
                        (nuint)srcBytes.Length,
                        null,
                        null,
                        null,
                        (sbyte*)entryPtr,
                        (sbyte*)targetPtr,
                        1U << 15,
                        0U,
                        &code,
                        &err);
                }

                if (Win32.FAILED(hr) || code == null)
                {
                    var message = err != null
                        ? new string((sbyte*)err->GetBufferPointer(), 0, (int)err->GetBufferSize())
                        : string.Empty;
                    throw new InvalidOperationException($"D3DCompile({entryNull.TrimEnd('\0')}) failed (0x{hr.Value:X8}): {message}");
                }

                var result = new byte[(int)code->GetBufferSize()];
                new ReadOnlySpan<byte>(code->GetBufferPointer(), result.Length).CopyTo(result);
                return result;
            }
            finally
            {
                FSRD3D11.Release(code);
                FSRD3D11.Release(err);
            }
        }

        public void Dispose()
        {
            FSRD3D11.Release(blendState);
            FSRD3D11.Release(pixelShader);
            FSRD3D11.Release(vertexShader);
            FSRD3D11.Release(state);
            FSRD3D11.Release(multithread);
            FSRD3D11.Release(context1);
            blendState   = null;
            pixelShader  = null;
            vertexShader = null;
            state        = null;
            multithread  = null;
            context1     = null;
        }
    }

    private sealed unsafe class FrameGenController : IDisposable
    {
        public const int MAX_GENERATED_FRAMES = 5;

        // 国服 ffxiv_dx11.exe 已验证唯一命中：SetChainInput (RVA 0x349B10)、SetChainOutput (RVA 0x349C10)、PostEffectChain::Render (callee RVA 0x349CB0)。
        private static readonly CompSig SetChainInputSig  = new("40 56 41 55 48 83 EC ?? 48 8B 41");
        private static readonly CompSig SetChainOutputSig = new("40 57 48 83 EC ?? 44 8B 41");
        private static readonly CompSig RenderChainSig    = new("E8 ?? ?? ?? ?? 41 8B 46 ?? 8B DF");

        // 已于国服 Manager::Render (RVA 0x362AB0) 与 SetChainInput / SetChainOutput 反汇编确认。
        private const int          TONE_ADJUST_CHAIN_OFFSET    = 0x1B0;
        private const int          CHAIN_INPUT_OFFSET          = 0x18;
        private const int          PART_OUTPUT_OFFSET          = 0x38;
        private const int          CONTEXT_SUBVIEW_FLAG_OFFSET = 0x2F70;
        private const int          IMMEDIATE_RT0_OFFSET        = 0x28;
        private const int          CMD_SET_TARGET_RT0_OFFSET   = 0x8;
        private const uint         CALLBACK_COMMAND_TYPE       = 0xEU;
        private const int          CALLBACK_COMMAND_SIZE       = 0x20;
        private const int          TONE_ADJUST_VIEW            = 31;
        private const uint         KEY_BEFORE_TONE_ADJUST      = 0x0FFFFFFEU;
        private const uint         KEY_AFTER_TONE_ADJUST       = 0x0FFFFFFFU;
        private const TextureFlags LAYER_TARGET_FLAGS          = TextureFlags.TextureRenderTarget | TextureFlags.ReadWrite | TextureFlags.UserManaged;
        private const uint         ALLOCATION_CLASS            = 3U;
        private const int          RELEASE_DRAIN_FRAMES        = 3;

        private readonly record struct GeneratorKey
        (
            bool   UseNvidia,
            uint   DisplayWidth,
            uint   DisplayHeight,
            uint   MaxRenderWidth,
            uint   MaxRenderHeight,
            bool   InfiniteFar,
            string LoaderPath,
            string FGPath
        );

        private delegate void CallbackDelegate(nint* arguments);

        private readonly FrameGenFrameMailbox      mailbox;
        private readonly Func<bool>                driverFGConflictProvider;
        private readonly Func<bool>                isFullscreenProvider;
        private readonly Action<long, long, bool>? presentSampleSink;
        private readonly UiLayerBlend              blend   = new();
        private readonly object                    genGate = new();

        private static delegate* unmanaged<PostEffectChain*, KernelTexture*, void> cachedSetChainInput;
        private static delegate* unmanaged<PostEffectChain*, KernelTexture*, void> cachedSetChainOutput;
        private static delegate* unmanaged<PostEffectChain*, void>                 cachedRenderChain;

        private readonly delegate* unmanaged<PostEffectChain*, KernelTexture*, void> setChainInput;
        private readonly delegate* unmanaged<PostEffectChain*, KernelTexture*, void> setChainOutput;
        private readonly delegate* unmanaged<PostEffectChain*, void>                 renderChain;
        private readonly Hook<AtkServer.Delegates.Draw>?                             drawHook;
        private readonly Hook<ImmediateContext.Delegates.SetBlendState>?             setBlendStateHook;
        private readonly Hook<ImmediateContext.Delegates.DoSetTargetCommand>?        setTargetHook;
        private          AtkServer.Delegates.Draw?                                   drawOriginal;
        private          ImmediateContext.Delegates.SetBlendState?                   setBlendStateOriginal;
        private          ImmediateContext.Delegates.DoSetTargetCommand?              setTargetOriginal;
        private          int                                                         inFlightDetours;

        private readonly CallbackDelegate compositeCallback;
        private readonly CallbackDelegate regenerateCallback;
        private readonly nint             compositeFunction;
        private readonly nint             regenerateFunction;

        private string loaderPath = string.Empty;
        private string fgPath     = string.Empty;
        private bool   hooksEnabled;
        private int    drainFramesLeft;
        private volatile bool stopping;
        private volatile bool activeForFrame;
        private volatile bool failed;
        private volatile bool generatedReadyThisTick;
        private volatile bool wantNvidiaDLSSG;
        private volatile bool wantIndependentFlip;
        private volatile bool flipFallbackTriggered;
        private volatile bool dlssFGUnsupported;
        private volatile int  desiredGeneratedCount = 1;
        private volatile int  activeGeneratedCount;
        private int           skippedFlag;
        private int           readyCount;
        private int           nativeCompletedInputs;
        private nint          finalTarget;
        private nint          uiLayerPtr;
        private readonly KernelTexture*[] scenes             = new KernelTexture*[2];
        private int                       sceneIndex;
        private readonly KernelTexture*[] regeneratedSources = new KernelTexture*[MAX_GENERATED_FRAMES];
        private readonly KernelTexture*[] regeneratedTargets = new KernelTexture*[MAX_GENERATED_FRAMES];
        private readonly KernelTexture*[] regeneratedFrames  = new KernelTexture*[MAX_GENERATED_FRAMES];

        // 渲染线程专用状态。
        private nint                      drawnLayer;
        private bool                      composited;
        private KernelTexture*            clearedLayer;
        private ID3D11Texture2D*          readableCopy;
        private ID3D11ShaderResourceView* readableCopyView;
        private IFrameGenBackend?         generator;
        private GeneratorKey?             activeGenKey;
        private GeneratorKey?             buildingGenKey;
        private IFrameGenBackend?         readyGenerator;
        private GeneratorKey?             readyGenKey;
        private int                       buildGeneration;
        private IndependentFlipPresenter? flipPresenter;

        public bool HooksReady { get; }

        public bool IsIndependentFlipActive =>
            wantIndependentFlip && !flipFallbackTriggered && flipPresenter is { IsActive: true };

        public FrameGenRuntimeState State { get; private set; } = FrameGenRuntimeState.Off;

        public string ActiveLabel { get; private set; } = string.Empty;

        public string LastError { get; private set; } = string.Empty;

        public bool UsingNvidiaDLSSG { get; private set; }

        public bool DlssFGUnsupported => dlssFGUnsupported;

        public int MaxSupportedMultiplier { get; private set; }

        public bool IsEnabledForPresent => HooksReady && activeForFrame && !stopping && !failed && hooksEnabled;

        public bool IsGeneratingActive => IsEnabledForPresent && generatedReadyThisTick && activeGeneratedCount > 0;

        public int ActiveGeneratedCount => IsGeneratingActive ? activeGeneratedCount : 0;

        public int ActiveMultiplier => 1 + ActiveGeneratedCount;

        public bool IsDrained => !hooksEnabled && drainFramesLeft <= 0;

        public float LastGenerateCPUMS { get; private set; }

        public float LastGenerateGPUMS { get; private set; }

        public bool CollectGPUTimestamps { get; set; }

        public FrameGenController
        (
            FrameGenFrameMailbox      mailbox,
            Func<bool>                driverFGConflictProvider,
            Func<bool>                isFullscreenProvider,
            Action<long, long, bool>? presentSampleSink
        )
        {
            this.mailbox                  = mailbox;
            this.driverFGConflictProvider = driverFGConflictProvider;
            this.isFullscreenProvider     = isFullscreenProvider;
            this.presentSampleSink        = presentSampleSink;

            compositeCallback  = Composite;
            regenerateCallback = Regenerate;
            compositeFunction  = Marshal.GetFunctionPointerForDelegate(compositeCallback);
            regenerateFunction = Marshal.GetFunctionPointerForDelegate(regenerateCallback);

            try
            {
                if (AtkServer.MemberFunctionPointers.Draw == null ||
                    ImmediateContext.MemberFunctionPointers.SetBlendState == null ||
                    ImmediateContext.MemberFunctionPointers.DoSetTargetCommand == null)
                {
                    return;
                }

                if (cachedSetChainInput == null || cachedSetChainOutput == null || cachedRenderChain == null)
                {
                    var scannedInput = (delegate* unmanaged<PostEffectChain*, KernelTexture*, void>)SetChainInputSig.ScanText();
                    var scannedOutput = (delegate* unmanaged<PostEffectChain*, KernelTexture*, void>)SetChainOutputSig.ScanText();
                    var scannedRender = (delegate* unmanaged<PostEffectChain*, void>)RenderChainSig.ScanText();
                    if (scannedInput == null || scannedOutput == null || scannedRender == null)
                    {
                        return;
                    }

                    cachedSetChainInput  = scannedInput;
                    cachedSetChainOutput = scannedOutput;
                    cachedRenderChain    = scannedRender;
                }

                setChainInput  = cachedSetChainInput;
                setChainOutput = cachedSetChainOutput;
                renderChain    = cachedRenderChain;

                drawHook = DalamudServices.Hook.HookFromAddress<AtkServer.Delegates.Draw>(
                    (nint)AtkServer.MemberFunctionPointers.Draw, DrawDetour);
                setBlendStateHook = DalamudServices.Hook.HookFromAddress<ImmediateContext.Delegates.SetBlendState>(
                    (nint)ImmediateContext.MemberFunctionPointers.SetBlendState, SetBlendStateDetour);
                setTargetHook = DalamudServices.Hook.HookFromAddress<ImmediateContext.Delegates.DoSetTargetCommand>(
                    (nint)ImmediateContext.MemberFunctionPointers.DoSetTargetCommand, SetTargetDetour);
                // 缓存原函数委托，避免渲染线程每次状态切换经 Hook<T>.get_Original() 虚调用或在停用竞态中抛异常。
                drawOriginal          = drawHook.Original;
                setBlendStateOriginal = setBlendStateHook.Original;
                setTargetOriginal     = setTargetHook.Original;

                HooksReady = true;
            }
            catch (Exception exception)
            {
                DalamudServices.PluginLog.Warning(exception, "[FrameOptimization] Frame generation UI separation hooks unavailable for current client build.");
            }
        }

        public void SetRuntimePaths
        (
            string resolvedLoaderPath,
            string resolvedFGPath
        )
        {
            if (string.Equals(loaderPath, resolvedLoaderPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(fgPath, resolvedFGPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            loaderPath = resolvedLoaderPath;
            fgPath     = resolvedFGPath;
            ResetFailure();
        }

        public void ResetFailure()
        {
            if (!failed && LastError.Length == 0)
            {
                return;
            }

            failed    = false;
            LastError = string.Empty;
        }

        public void ResetFlipFallback() => flipFallbackTriggered = false;

        public bool WaitForLatestGenerateGPU(uint timeoutMS)
        {
            var current = generator;
            return current is null || current.WaitForGenerateComplete(timeoutMS);
        }

        public (int Completed, int BusyDrops) TakeBackpressureCounters()
        {
            if (flipPresenter is { IsActive: true } fp)
            {
                _ = Interlocked.Exchange(ref nativeCompletedInputs, 0);
                return fp.TakeCounters();
            }

            return (Interlocked.Exchange(ref nativeCompletedInputs, 0), 0);
        }

        public void SubmitFlipRealFrame
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     backBuffer,
            float                shownCapFPS,
            bool                 vrrActive
        )
        {
            var fp = flipPresenter;
            if (fp is null || !fp.IsActive)
            {
                return;
            }

            _ = fp.CommitRealFrame(context, backBuffer, shownCapFPS, vrrActive);
            if (fp.IsFaulted)
            {
                flipFallbackTriggered = true;
            }
        }

        public void BeginStop()
        {
            stopping               = true;
            activeForFrame         = false;
            generatedReadyThisTick = false;
            activeGeneratedCount   = 0;
            mailbox.Wanted         = false;
            Interlocked.Exchange(ref readyCount, 0);
            if (hooksEnabled && drainFramesLeft <= 0)
            {
                drainFramesLeft = RELEASE_DRAIN_FRAMES;
            }
        }

        public bool TickReloadDrain()
        {
            activeForFrame         = false;
            generatedReadyThisTick = false;
            activeGeneratedCount   = 0;
            mailbox.Wanted         = false;
            Interlocked.Exchange(ref readyCount, 0);
            State = FrameGenRuntimeState.Starting;

            if (hooksEnabled)
            {
                BeginHookReleaseIfNeeded();
                TickDrain();
                if (hooksEnabled)
                {
                    return true;
                }
            }

            ReleaseGeneratorOnly();
            dlssFGUnsupported      = false;
            MaxSupportedMultiplier = 0;
            ActiveLabel            = string.Empty;
            ResetFailure();
            return false;
        }

        public void Update
        (
            in EffectiveProfile profile,
            bool                isNvidiaRTX,
            bool                hasCachedDLSSG,
            bool                preparingDLSSG
        )
        {
            if (stopping)
            {
                TickDrain();
                return;
            }

            if (!profile.EnableFrameGeneration)
            {
                ResetFailure();
                wantIndependentFlip    = false;
                flipPresenter?.SetVisible(false);
                State                  = FrameGenRuntimeState.Off;
                ActiveLabel            = string.Empty;
                UsingNvidiaDLSSG       = false;
                activeForFrame         = false;
                generatedReadyThisTick = false;
                activeGeneratedCount   = 0;
                mailbox.Wanted         = false;
                Interlocked.Exchange(ref readyCount, 0);
                BeginHookReleaseIfNeeded();
                TickDrain();
                return;
            }

            var useNvidia = profile.Backend == UpscaleBackend.NvidiaDLSS &&
                isNvidiaRTX &&
                !dlssFGUnsupported &&
                NvNgxD3D12Runtime.HasDriverDLSSG(hasCachedDLSSG);
            if (useNvidia != wantNvidiaDLSSG)
            {
                wantNvidiaDLSSG        = useNvidia;
                ActiveLabel            = string.Empty;
                MaxSupportedMultiplier = useNvidia ? 0 : 2;
                generatedReadyThisTick = false;
                activeGeneratedCount   = 0;
                Interlocked.Exchange(ref readyCount, 0);
                ResetFailure();
            }

            UsingNvidiaDLSSG    = useNvidia;
            // 独立 D3D12 popupHwnd 覆盖层会绕开游戏原交换链导致 N 卡 Freestyle 滤镜失效并存在跨线程窗口阻塞风险，统一走原交换链呈送。
            wantIndependentFlip = false;

            var maxGen = useNvidia
                ? MaxSupportedMultiplier > 1 ? MaxSupportedMultiplier - 1 : MAX_GENERATED_FRAMES
                : 1;
            desiredGeneratedCount = useNvidia
                ? Math.Clamp(profile.FrameGenMultiplier - 1, 1, maxGen)
                : 1;

            if (!HooksReady)
            {
                State                  = FrameGenRuntimeState.HooksUnavailable;
                activeForFrame         = false;
                generatedReadyThisTick = false;
                activeGeneratedCount   = 0;
                mailbox.Wanted         = false;
                return;
            }

            if (useNvidia && preparingDLSSG)
            {
                State                  = FrameGenRuntimeState.Starting;
                activeForFrame         = false;
                generatedReadyThisTick = false;
                activeGeneratedCount   = 0;
                mailbox.Wanted         = false;
                Interlocked.Exchange(ref readyCount, 0);
                BeginHookReleaseIfNeeded();
                TickDrain();
                return;
            }

            if (!useNvidia && (loaderPath.Length == 0 || fgPath.Length == 0))
            {
                State                  = FrameGenRuntimeState.NeedsRuntime;
                activeForFrame         = false;
                generatedReadyThisTick = false;
                activeGeneratedCount   = 0;
                mailbox.Wanted         = false;
                BeginHookReleaseIfNeeded();
                TickDrain();
                return;
            }

            if (driverFGConflictProvider())
            {
                State                  = FrameGenRuntimeState.DriverConflict;
                activeForFrame         = false;
                generatedReadyThisTick = false;
                activeGeneratedCount   = 0;
                mailbox.Wanted         = false;
                Interlocked.Exchange(ref readyCount, 0);
                BeginHookReleaseIfNeeded();
                TickDrain();
                return;
            }

            if (failed)
            {
                State                  = FrameGenRuntimeState.Error;
                activeForFrame         = false;
                generatedReadyThisTick = false;
                activeGeneratedCount   = 0;
                mailbox.Wanted         = false;
                Interlocked.Exchange(ref readyCount, 0);
                BeginHookReleaseIfNeeded();
                TickDrain();
                return;
            }

            var paused = IsPausedByGameState();
            if (paused)
            {
                flipPresenter?.SetVisible(false);
                State                  = FrameGenRuntimeState.Paused;
                activeForFrame         = false;
                generatedReadyThisTick = false;
                activeGeneratedCount   = 0;
                mailbox.Wanted         = false;
                Interlocked.Exchange(ref readyCount, 0);
                Interlocked.Exchange(ref skippedFlag, 1);
                return;
            }

            drainFramesLeft = 0;
            SetHooksEnabled(true);
            activeForFrame = true;
            mailbox.Wanted = true;

            if (generatedReadyThisTick && activeGeneratedCount > 0)
            {
                State = FrameGenRuntimeState.Active;
            }
            else if (ActiveLabel.Length > 0)
            {
                State = FrameGenRuntimeState.Starting;
            }
            else
            {
                State = FrameGenRuntimeState.WaitingUpscaler;
            }
        }

        public int TakeReadyCount()
        {
            var count = Interlocked.Exchange(ref readyCount, 0);
            return stopping || !activeForFrame ? 0 : Math.Clamp(count, 0, MAX_GENERATED_FRAMES);
        }

        public bool CopyRegeneratedAt
        (
            SwapChain* swapChain,
            int        index
        )
        {
            if (index < 0 || index >= MAX_GENERATED_FRAMES || stopping || !activeForFrame)
            {
                return false;
            }

            var frame = regeneratedFrames[index];
            var device = Device.Instance();
            if (frame == null || device == null || device->D3D11DeviceContext == null || swapChain == null || swapChain->BackBuffer == null)
            {
                return false;
            }

            CopyTexture((ID3D11DeviceContext*)device->D3D11DeviceContext, swapChain->BackBuffer, frame);
            return true;
        }

        public void DiscardRegenerated() => Interlocked.Exchange(ref readyCount, 0);

        private void BeginHookReleaseIfNeeded()
        {
            if (hooksEnabled && drainFramesLeft <= 0)
            {
                drainFramesLeft = RELEASE_DRAIN_FRAMES;
            }
        }

        private void TickDrain()
        {
            if (drainFramesLeft <= 0)
            {
                return;
            }

            if (--drainFramesLeft > 0)
            {
                return;
            }

            SetHooksEnabled(false);
            ReleaseRenderResources();
        }

        private void SetHooksEnabled(bool enable)
        {
            if (hooksEnabled == enable)
            {
                return;
            }

            if (enable)
            {
                Volatile.Write(ref drawOriginal, drawOriginal ?? drawHook?.OriginalDisposeSafe);
                Volatile.Write(ref setBlendStateOriginal, setBlendStateOriginal ?? setBlendStateHook?.OriginalDisposeSafe);
                Volatile.Write(ref setTargetOriginal, setTargetOriginal ?? setTargetHook?.OriginalDisposeSafe);
                drawHook?.Enable();
                setBlendStateHook?.Enable();
                setTargetHook?.Enable();
            }
            else
            {
                drawHook?.Disable();
                setBlendStateHook?.Disable();
                setTargetHook?.Disable();
            }

            hooksEnabled = enable;
        }

        private static bool IsPausedByGameState()
        {
            if (!DalamudServices.ClientState.IsLoggedIn)
            {
                return true;
            }

            if (BackgroundPowerSaver.IsGameInBackground() || BackgroundPowerSaver.IsControllingBackgroundFPS)
            {
                return true;
            }

            if (DalamudServices.Condition[ConditionFlag.BetweenAreas] ||
                DalamudServices.Condition[ConditionFlag.BetweenAreas51])
            {
                return true;
            }

            var renderManager = Manager.Instance();
            if (renderManager != null && renderManager->Is3DRenderingDisabled)
            {
                return true;
            }

            var uiModule = UIModule.Instance();
            return uiModule != null && uiModule->ShouldLimitFps();
        }

        private void DrawDetour
        (
            AtkServer* atkServer,
            bool       flag
        )
        {
            Interlocked.Increment(ref inFlightDetours);
            try
            {
                var original = Volatile.Read(ref drawOriginal) ?? drawHook?.OriginalDisposeSafe;
                if (original is null)
                {
                    return;
                }

                var rtm = RenderTargetManager.Instance();
                if (rtm == null || stopping || !activeForFrame)
                {
                    finalTarget = nint.Zero;
                    ClearRegeneratedFrameRefs();
                    Interlocked.Exchange(ref skippedFlag, 1);
                    original(atkServer, flag);
                    return;
                }

                var finalSlot = &rtm->SwapChainBackBuffer;
                var target = *finalSlot;
                if (target == null || target->ActualWidth == 0U || target->ActualHeight == 0U)
                {
                    finalTarget = nint.Zero;
                    ClearRegeneratedFrameRefs();
                    Interlocked.Exchange(ref skippedFlag, 1);
                    original(atkServer, flag);
                    return;
                }

                var currentLayer = (KernelTexture*)uiLayerPtr;
                var ui = FitTexture(ref currentLayer, target->ActualWidth, target->ActualHeight);
                uiLayerPtr = (nint)currentLayer;
                if (ui == null)
                {
                    finalTarget = nint.Zero;
                    ClearRegeneratedFrameRefs();
                    Interlocked.Exchange(ref skippedFlag, 1);
                    original(atkServer, flag);
                    return;
                }

                finalTarget = (nint)target;
                *finalSlot  = ui;
                try
                {
                    original(atkServer, flag);
                }
                finally
                {
                    *finalSlot = target;
                }

                QueueFrameCallbacks(target, ui);
            }
            finally
            {
                Interlocked.Decrement(ref inFlightDetours);
            }
        }

        private void QueueFrameCallbacks
        (
            KernelTexture* target,
            KernelTexture* ui
        )
        {
            var postEffects = PostEffectManager.Instance();
            var device = Device.Instance();
            var tls = ThreadLocals.ThreadLocalInstance();
            var context = tls != null ? tls->GraphicsKernelContext : null;
            if (postEffects == null || device == null || device->SwapChain == null || device->SwapChain->BackBuffer == null || context == null)
            {
                ClearRegeneratedFrameRefs();
                Interlocked.Exchange(ref skippedFlag, 1);
                return;
            }

            sceneIndex ^= 1;
            var scene = FitTexture(ref scenes[sceneIndex], target->ActualWidth, target->ActualHeight);
            var toneActive = IsToneAdjustActive(postEffects, device);
            var backBuffer = device->SwapChain->BackBuffer;
            var desiredCount = Math.Clamp(desiredGeneratedCount, 1, MAX_GENERATED_FRAMES);

            Span<nint> regenArgs = stackalloc nint[3 + MAX_GENERATED_FRAMES];
            regenArgs[0] = (nint)ui;
            regenArgs[1] = (nint)scene;

            var validCount = 0;
            if (scene != null)
            {
                for (var index = 0; index < desiredCount; index++)
                {
                    var src = FitTexture(ref regeneratedSources[index], target->ActualWidth, target->ActualHeight);
                    var fin = toneActive
                        ? FitTexture(ref regeneratedTargets[index], backBuffer->ActualWidth, backBuffer->ActualHeight)
                        : src;
                    if (src == null || fin == null)
                    {
                        break;
                    }

                    regeneratedFrames[validCount] = fin;
                    regenArgs[3 + validCount]     = (nint)src;
                    validCount++;
                }
            }

            for (var index = validCount; index < MAX_GENERATED_FRAMES; index++)
            {
                regeneratedFrames[index] = null;
            }

            regenArgs[2] = validCount;

            var savedSortKey = context->SortKey;
            var savedView = context->ViewIndex;
            var topNibble = (*((byte*)context + CONTEXT_SUBVIEW_FLAG_OFFSET) == 0
                ? savedSortKey | 0xF0000000U
                : savedSortKey) & 0xF0000000U;
            context->ViewIndex = TONE_ADJUST_VIEW;

            // Composite 不开启 SetDefaultState，避免游戏状态缓存将后备缓冲误记为已绑定而跳过后续 ToneAdjust 的重新绑定。
            context->SortKey = topNibble | KEY_BEFORE_TONE_ADJUST;
            QueueCallback(context, compositeFunction, defaultState: false, [(nint)target, (nint)ui, (nint)scene]);

            context->SortKey = topNibble | KEY_AFTER_TONE_ADJUST;
            QueueCallback(context, regenerateFunction, defaultState: true, regenArgs[..(3 + validCount)]);

            if (toneActive && validCount > 0)
            {
                for (var index = 0; index < validCount; index++)
                {
                    QueueToneAdjust(postEffects, (KernelTexture*)regenArgs[3 + index], regeneratedFrames[index]);
                }
            }

            context->SortKey   = savedSortKey;
            context->ViewIndex = savedView;
        }

        private void ClearRegeneratedFrameRefs()
        {
            for (var index = 0; index < regeneratedFrames.Length; index++)
            {
                regeneratedFrames[index] = null;
            }
        }

        private static void QueueCallback
        (
            Context*           context,
            nint               function,
            bool               defaultState,
            ReadOnlySpan<nint> values
        )
        {
            var command = (byte*)context->AllocateCommand((ulong)(CALLBACK_COMMAND_SIZE + values.Length * sizeof(nint)));
            if (command == null)
            {
                return;
            }

            var args = (nint*)(command + CALLBACK_COMMAND_SIZE);
            values.CopyTo(new Span<nint>(args, values.Length));
            *(uint*)command         = CALLBACK_COMMAND_TYPE;
            *(nint*)(command + 0x8) = function;
            *(nint*)(command + 0x10) = (nint)args;
            command[0x18]           = defaultState ? (byte)1 : (byte)0;
            context->PushBackCommand(command);
        }

        private void QueueToneAdjust
        (
            PostEffectManager* postEffects,
            KernelTexture*     source,
            KernelTexture*     target
        )
        {
            var chain = (PostEffectChain*)((byte*)postEffects + TONE_ADJUST_CHAIN_OFFSET);
            var origInput = *(KernelTexture**)((byte*)chain + CHAIN_INPUT_OFFSET);
            byte* lastPart = null;
            for (var index = (int)chain->PartCount - 1; index >= 0 && lastPart == null; index--)
            {
                lastPart = (byte*)chain->Parts[index];
            }

            if (lastPart == null)
            {
                return;
            }

            var origOutput = *(KernelTexture**)(lastPart + PART_OUTPUT_OFFSET);
            chain->Scale = 1f;
            setChainInput(chain, source);
            setChainOutput(chain, target);
            renderChain(chain);
            setChainInput(chain, origInput);
            setChainOutput(chain, origOutput);
        }

        private static bool IsToneAdjustActive
        (
            PostEffectManager* postEffects,
            Device*            device
        )
        {
            if ((postEffects->Flags & PostEffectFlags.ToneAdjust) != 0)
            {
                return true;
            }

            if ((long)postEffects->InitializedEffects != -1L)
            {
                return false;
            }

            return !device->GammaCorrection.Equals(1f) || (device->ColorFilter != 0 && device->ColorFilterRange > 0f);
        }

        private void SetTargetDetour
        (
            ImmediateContext*       context,
            RenderCommandSetTarget* command
        )
        {
            Interlocked.Increment(ref inFlightDetours);
            try
            {
                var original = Volatile.Read(ref setTargetOriginal) ?? setTargetHook?.OriginalDisposeSafe;
                if (original is null)
                {
                    return;
                }

                var final = finalTarget;
                var ui = uiLayerPtr;
                if (context == null || command == null || final == nint.Zero || ui == nint.Zero || stopping || !activeForFrame)
                {
                    original(context, command);
                    return;
                }

                var targets = (KernelTexture**)((byte*)command + CMD_SET_TARGET_RT0_OFFSET);
                if ((nint)targets[0] != final || command->DepthBuffer == null)
                {
                    original(context, command);
                    return;
                }

                targets[0] = (KernelTexture*)ui;
                try
                {
                    original(context, command);
                }
                finally
                {
                    targets[0] = (KernelTexture*)final;
                }
            }
            finally
            {
                Interlocked.Decrement(ref inFlightDetours);
            }
        }

        private void SetBlendStateDetour
        (
            ImmediateContext*    context,
            PackedBlendStateDesc state
        )
        {
            Interlocked.Increment(ref inFlightDetours);
            try
            {
                var original = Volatile.Read(ref setBlendStateOriginal) ?? setBlendStateHook?.OriginalDisposeSafe;
                var ui = uiLayerPtr;
                if (context != null && ui != nint.Zero && !stopping && activeForFrame &&
                    (nint)(*(KernelTexture**)((byte*)context + IMMEDIATE_RT0_OFFSET)) == ui)
                {
                    state      = Premultiplied(state);
                    drawnLayer = ui;
                }

                original?.Invoke(context, state);
            }
            finally
            {
                Interlocked.Decrement(ref inFlightDetours);
            }
        }

        internal static PackedBlendStateDesc Premultiplied(PackedBlendStateDesc desc)
        {
            if (!desc.BlendEnable)
            {
                desc.BlendEnable = true;
                desc.BlendOp     = (byte)D3D11_BLEND_OP_ADD;
                desc.SrcBlend    = (byte)D3D11_BLEND_ONE;
                desc.DestBlend   = (byte)D3D11_BLEND_ZERO;
            }

            var additive = desc.DestBlend == (byte)D3D11_BLEND_ONE;
            var replace  = desc.DestBlend == (byte)D3D11_BLEND_ZERO;
            desc.BlendOpAlpha           = (byte)D3D11_BLEND_OP_ADD;
            desc.SrcBlendAlpha          = (byte)(additive ? D3D11_BLEND_ZERO : D3D11_BLEND_ONE);
            desc.DestBlendAlpha         = (byte)(additive ? D3D11_BLEND_ONE : replace ? D3D11_BLEND_ZERO : D3D11_BLEND_INV_SRC_ALPHA);
            desc.RenderTargetWriteMask |= (byte)D3D11_COLOR_WRITE_ENABLE.D3D11_COLOR_WRITE_ENABLE_ALPHA;
            return desc;
        }

        private void Composite(nint* arguments)
        {
            composited = false;
            if (stopping || !activeForFrame)
            {
                return;
            }

            var target = (KernelTexture*)arguments[0];
            var ui = (KernelTexture*)arguments[1];
            var scene = (KernelTexture*)arguments[2];
            var wasDrawn = drawnLayer == (nint)ui;
            drawnLayer = nint.Zero;

            var device = Device.Instance();
            if (device == null || device->D3D11DeviceContext == null || target == null || ui == null)
            {
                return;
            }

            var context = (ID3D11DeviceContext*)device->D3D11DeviceContext;
            if (scene != null)
            {
                CopyTexture(context, scene, target);
            }

            if (ui != clearedLayer)
            {
                ClearTexture(context, ui);
                clearedLayer = ui;
                return;
            }

            if (!wasDrawn)
            {
                return;
            }

            DrawOverlay(context, target, ui, blendAlpha: true);
            composited = true;
        }

        private void Regenerate(nint* arguments)
        {
            if (stopping || !activeForFrame)
            {
                return;
            }

            var ui = (KernelTexture*)arguments[0];
            var scene = (KernelTexture*)arguments[1];
            var count = Math.Clamp((int)arguments[2], 0, MAX_GENERATED_FRAMES);
            var device = Device.Instance();
            if (device == null || device->D3D11DeviceContext == null || ui == null)
            {
                return;
            }

            var context = (ID3D11DeviceContext*)device->D3D11DeviceContext;
            if (scene != null && count > 0)
            {
                var uiTex = composited ? (ID3D11Texture2D*)ui->D3D11Texture2D : null;
                if (TryStageIndependentFlip(context, device, scene, uiTex, count))
                {
                    var activeGen = flipPresenter is { ActiveGeneratedCount: > 0 } fp ? fp.ActiveGeneratedCount : count;
                    activeGeneratedCount   = activeGen;
                    generatedReadyThisTick = true;
                    Interlocked.Exchange(ref readyCount, 0);
                }
                else
                {
                    Span<nint> d3dTargets = stackalloc nint[count];
                    var valid = 0;
                    for (var index = 0; index < count; index++)
                    {
                        var kernel = (KernelTexture*)arguments[3 + index];
                        if (kernel == null || kernel->D3D11Texture2D == null)
                        {
                            break;
                        }

                        d3dTargets[valid++] = (nint)kernel->D3D11Texture2D;
                    }

                    var usedNativeUI = false;
                    var generatedCount = valid > 0
                        ? TryGenerateFrames(context, scene, uiTex, d3dTargets[..valid], out usedNativeUI)
                        : 0;
                    if (generatedCount > 0)
                    {
                        Interlocked.Increment(ref nativeCompletedInputs);
                        if (composited && !usedNativeUI)
                        {
                            var uiSRV = (ID3D11ShaderResourceView*)ui->D3D11ShaderResourceView;
                            if (uiSRV != null)
                            {
                                Span<nint> batchRTVs = stackalloc nint[generatedCount];
                                var batchCount = 0;
                                uint batchW = 0U;
                                uint batchH = 0U;
                                for (var index = 0; index < generatedCount; index++)
                                {
                                    var target = (KernelTexture*)arguments[3 + index];
                                    var rtv = GetRenderTargetView(target);
                                    if (target == null || rtv == null)
                                    {
                                        continue;
                                    }

                                    if (batchCount == 0)
                                    {
                                        batchW = target->ActualWidth;
                                        batchH = target->ActualHeight;
                                        batchRTVs[batchCount++] = (nint)rtv;
                                    }
                                    else if (target->ActualWidth == batchW && target->ActualHeight == batchH)
                                    {
                                        batchRTVs[batchCount++] = (nint)rtv;
                                    }
                                    else
                                    {
                                        blend.Draw(context, rtv, target->ActualWidth, target->ActualHeight, uiSRV, blend: true);
                                    }
                                }

                                if (batchCount > 0)
                                {
                                    blend.DrawBatch(context, batchRTVs[..batchCount], batchW, batchH, uiSRV, blend: true);
                                }
                            }
                        }

                        activeGeneratedCount   = generatedCount;
                        generatedReadyThisTick = true;
                        Interlocked.Exchange(ref readyCount, generatedCount);
                    }
                    else
                    {
                        activeGeneratedCount   = 0;
                        generatedReadyThisTick = false;
                        Interlocked.Exchange(ref readyCount, 0);
                    }
                }
            }

            if (composited)
            {
                ClearTexture(context, ui);
            }

            composited = false;
        }

        private bool TryStageIndependentFlip
        (
            ID3D11DeviceContext* context,
            Device*              device,
            KernelTexture*       scene,
            ID3D11Texture2D*     uiTex,
            int                  desiredCount
        )
        {
            if (!wantIndependentFlip || flipFallbackTriggered || failed)
            {
                flipPresenter?.SetVisible(false);
                return false;
            }

            var ownerHwnd = (nint)device->hWnd;
            var sceneW = scene->ActualWidth;
            var sceneH = scene->ActualHeight;
            var canFlip = IndependentFlipPresenter.CanUseForWindow(ownerHwnd, sceneW, sceneH, isFullscreenProvider());
            if (!canFlip)
            {
                flipPresenter?.SetVisible(false);
                return false;
            }

            if (!mailbox.TryTake(out var inputs) || inputs.Depth == null || inputs.MotionVectors == null)
            {
                return flipPresenter is { IsActive: true };
            }

            inputs.Reset |= Interlocked.Exchange(ref skippedFlag, 0) != 0;
            var current = EnsureGenerator(context, sceneW, sceneH, in inputs);
            if (current is null)
            {
                return false;
            }

            if (flipPresenter is null ||
                flipPresenter.IsFaulted ||
                flipPresenter.Width != sceneW ||
                flipPresenter.Height != sceneH ||
                flipPresenter.OwnerHwnd != ownerHwnd)
            {
                var oldFlip = flipPresenter;
                flipPresenter = null;
                RetireFlipAsync(oldFlip);

                flipPresenter = new IndependentFlipPresenter(current, ownerHwnd, sceneW, sceneH, presentSampleSink);
                if (flipPresenter.IsFaulted)
                {
                    var faultedFlip = flipPresenter;
                    flipPresenter         = null;
                    flipFallbackTriggered = true;
                    RetireFlipAsync(faultedFlip);
                    mailbox.Publish(in inputs);
                    return false;
                }
            }

            if (!flipPresenter.IsActive && !flipPresenter.IsFaulted)
            {
                // 独立 Flip 工作线程仍在后台初始化交换链：先退回原交换链出画，避免阻塞渲染线程。
                flipPresenter.SetVisible(true);
                mailbox.Publish(in inputs);
                return false;
            }

            flipPresenter.SetVisible(true);
            return flipPresenter.TryStageInputs(context, in inputs, (ID3D11Texture2D*)scene->D3D11Texture2D, uiTex, desiredCount);
        }

        private IFrameGenBackend? EnsureGenerator
        (
            ID3D11DeviceContext*   context,
            uint                   sceneW,
            uint                   sceneH,
            in FrameGenFrameInputs inputs
        )
        {
            var useNvidia = wantNvidiaDLSSG;
            if (failed || stopping || (!useNvidia && (loaderPath.Length == 0 || fgPath.Length == 0)))
            {
                return null;
            }

            var depthDesc = FSRD3D11.GetDesc(inputs.Depth);
            if (sceneW == 0U || sceneH == 0U || depthDesc.Width == 0U || depthDesc.Height == 0U)
            {
                return null;
            }

            var desiredKey = new GeneratorKey(
                useNvidia,
                sceneW,
                sceneH,
                depthDesc.Width,
                depthDesc.Height,
                inputs.InfiniteFar,
                useNvidia ? string.Empty : loaderPath,
                useNvidia ? string.Empty : fgPath);

            IFrameGenBackend? retiredGen = null;
            IndependentFlipPresenter? retiredFlip = null;
            ID3D11Device* buildDevice = null;
            var launchGeneration = 0;

            lock (genGate)
            {
                if (generator is not null && activeGenKey == desiredKey)
                {
                    return generator;
                }

                // 若后台已构建好匹配目标规格的生成器，在渲染线程零延迟原子切换，并将旧资源交后台异步释放。
                if (readyGenerator is not null && readyGenKey == desiredKey)
                {
                    retiredFlip    = flipPresenter;
                    retiredGen     = generator;
                    flipPresenter  = null;
                    generator      = readyGenerator;
                    activeGenKey   = readyGenKey;
                    readyGenerator = null;
                    readyGenKey    = null;
                    ActiveLabel            = generator.ActiveLabel;
                    MaxSupportedMultiplier = 1 + generator.MaxGeneratedFrames;
                    var adopted = generator;
                    RetireObjectsAsync(retiredFlip, retiredGen);
                    return adopted;
                }

                if (buildingGenKey == desiredKey)
                {
                    return null;
                }

                ID3D11Device* dev = null;
                context->GetDevice(&dev);
                if (dev == null)
                {
                    return null;
                }

                // 已有旧生成器但规格变化时：先退役旧实例并交后台释放，本帧无缝退回原生真帧不卡顿。
                retiredFlip = flipPresenter;
                retiredGen  = generator;
                if (readyGenerator is not null)
                {
                    RetireObjectsAsync(null, readyGenerator);
                    readyGenerator = null;
                    readyGenKey    = null;
                }

                flipPresenter  = null;
                generator      = null;
                activeGenKey   = null;
                buildingGenKey = desiredKey;
                launchGeneration = ++buildGeneration;
                buildDevice = dev;
            }

            RetireObjectsAsync(retiredFlip, retiredGen);
            StartGeneratorBuildAsync(buildDevice, desiredKey, launchGeneration);
            return null;
        }

        private void StartGeneratorBuildAsync
        (
            ID3D11Device* device11,
            GeneratorKey  key,
            int           generation
        )
        {
            var devPtr = (nint)device11;
            _ = Task.Run(() =>
            {
                IFrameGenBackend? created = null;
                try
                {
                    var dev = (ID3D11Device*)devPtr;
                    created = key.UseNvidia
                        ? new NvDlssFrameGenD3D12(dev, key.DisplayWidth, key.DisplayHeight, key.MaxRenderWidth, key.MaxRenderHeight, key.InfiniteFar)
                        : new FfxFrameGenD3D12(key.LoaderPath, key.FGPath, dev, key.DisplayWidth, key.DisplayHeight, key.MaxRenderWidth, key.MaxRenderHeight, key.InfiniteFar);

                    var discardCreated = false;
                    lock (genGate)
                    {
                        if (stopping || generation != buildGeneration || buildingGenKey != key)
                        {
                            discardCreated = true;
                        }
                        else
                        {
                            readyGenerator?.Dispose();
                            readyGenerator = created;
                            readyGenKey    = key;
                            buildingGenKey = null;
                            ActiveLabel            = created.ActiveLabel;
                            MaxSupportedMultiplier = 1 + created.MaxGeneratedFrames;
                            created = null;
                        }
                    }

                    if (discardCreated)
                    {
                        created?.Dispose();
                    }
                }
                catch (DlssFrameGenUnsupportedException unsupported)
                {
                    created?.Dispose();
                    lock (genGate)
                    {
                        if (generation == buildGeneration)
                        {
                            buildingGenKey         = null;
                            dlssFGUnsupported      = true;
                            MaxSupportedMultiplier = 2;
                            ActiveLabel            = string.Empty;
                        }
                    }

                    DalamudServices.PluginLog.Warning(
                        $"[FrameOptimization] NVIDIA DLSS Frame Generation unavailable on current GPU; falling back to AMD FSR Frame Generation: {unsupported.Message}");
                }
                catch (Exception exception)
                {
                    created?.Dispose();
                    lock (genGate)
                    {
                        if (generation == buildGeneration)
                        {
                            buildingGenKey = null;
                            failed         = true;
                            LastError      = exception.Message;
                        }
                    }

                    var tag = key.UseNvidia ? "DLSS" : "FSR";
                    DalamudServices.PluginLog.Warning(exception, $"[FrameOptimization] {tag} Frame Generation failed; disabling until toggled.");
                }
                finally
                {
                    ((ID3D11Device*)devPtr)->Release();
                }
            });
        }

        private static void RetireFlipAsync(IndependentFlipPresenter? flip)
        {
            if (flip is null)
            {
                return;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    flip.Dispose();
                }
                catch
                {
                    // 后台释放异常不影响主渲染路径。
                }
            });
        }

        private static void RetireObjectsAsync
        (
            IndependentFlipPresenter? flip,
            IFrameGenBackend?         backend
        )
        {
            if (flip is null && backend is null)
            {
                return;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    flip?.Dispose();
                }
                catch
                {
                    // 后台释放异常不影响主渲染路径。
                }

                try
                {
                    backend?.Dispose();
                }
                catch
                {
                    // 后台释放异常不影响主渲染路径。
                }
            });
        }

        private int TryGenerateFrames
        (
            ID3D11DeviceContext* context,
            KernelTexture*       scene,
            ID3D11Texture2D*     uiLayer,
            ReadOnlySpan<nint>   outputs,
            out bool             usedNativeUI
        )
        {
            usedNativeUI = false;
            var useNvidia = wantNvidiaDLSSG;
            if (failed || outputs.Length == 0 || (!useNvidia && (loaderPath.Length == 0 || fgPath.Length == 0)))
            {
                return 0;
            }

            if (!mailbox.TryTake(out var inputs) || inputs.Depth == null || inputs.MotionVectors == null)
            {
                return 0;
            }

            inputs.Reset |= Interlocked.Exchange(ref skippedFlag, 0) != 0;

            try
            {
                var current = EnsureGenerator(context, scene->ActualWidth, scene->ActualHeight, in inputs);
                if (current is null)
                {
                    return 0;
                }

                var actualCount = Math.Clamp(outputs.Length, 1, current.MaxGeneratedFrames);
                current.CollectGPUTimestamps = CollectGPUTimestamps;
                var genStartQPC = System.Diagnostics.Stopwatch.GetTimestamp();
                current.Generate(
                    context,
                    in inputs,
                    (ID3D11Texture2D*)scene->D3D11Texture2D,
                    uiLayer,
                    outputs[..actualCount]);
                usedNativeUI      = uiLayer != null && current.SupportsNativeUIComposition;
                LastGenerateCPUMS = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - genStartQPC) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                LastGenerateGPUMS = CollectGPUTimestamps ? current.LastGenerateGPUMS : 0f;
                return actualCount;
            }
            catch (Exception exception)
            {
                failed    = true;
                LastError = exception.Message;
                ReleaseGeneratorOnly();
                var tag = useNvidia ? "DLSS" : "FSR";
                DalamudServices.PluginLog.Warning(exception, $"[FrameOptimization] {tag} Frame Generation failed; disabling until toggled.");
                return 0;
            }
        }

        private static KernelTexture* FitTexture
        (
            ref KernelTexture* slot,
            uint               width,
            uint               height
        )
        {
            if (slot != null && slot->ActualWidth == width && slot->ActualHeight == height)
            {
                return slot;
            }

            if (slot != null)
            {
                slot->DecRef();
                slot = null;
            }

            slot = KernelTexture.CreateTexture2D((int)width, (int)height, 1, TextureFormat.B8G8R8A8_UNORM, LAYER_TARGET_FLAGS, ALLOCATION_CLASS);
            return slot;
        }

        private static void ClearTexture
        (
            ID3D11DeviceContext* context,
            KernelTexture*       texture
        )
        {
            var rtv = GetRenderTargetView(texture);
            if (rtv == null)
            {
                return;
            }

            var transparent = stackalloc float[4] { 0f, 0f, 0f, 0f };
            context->ClearRenderTargetView(rtv, transparent);
        }

        private static ID3D11RenderTargetView* GetRenderTargetView(KernelTexture* texture)
        {
            if (texture == null)
            {
                return null;
            }

            var mip = texture->GetMipRenderTarget(0);
            return mip != null ? (ID3D11RenderTargetView*)mip->D3D11RenderTargetViewOrDepthStencilView : null;
        }

        private void CopyTexture
        (
            ID3D11DeviceContext* context,
            KernelTexture*       target,
            KernelTexture*       source
        )
        {
            var to = (ID3D11Texture2D*)target->D3D11Texture2D;
            var from = (ID3D11Texture2D*)source->D3D11Texture2D;
            if (to == null || from == null)
            {
                return;
            }

            if (FSRD3D11.GetDesc(to).Format == FSRD3D11.GetDesc(from).Format)
            {
                context->CopyResource((ID3D11Resource*)to, (ID3D11Resource*)from);
                return;
            }

            var srv = (ID3D11ShaderResourceView*)source->D3D11ShaderResourceView;
            var view = srv != null ? srv : EnsureReadableCopyView(context, from);
            if (view != null)
            {
                blend.Draw(context, GetRenderTargetView(target), target->ActualWidth, target->ActualHeight, view, blend: false);
            }
        }

        private ID3D11ShaderResourceView* EnsureReadableCopyView
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     texture
        )
        {
            var desc = FSRD3D11.GetDesc(texture);
            var current = readableCopy != null ? FSRD3D11.GetDesc(readableCopy) : default;
            if (readableCopy == null || current.Width != desc.Width || current.Height != desc.Height || current.Format != desc.Format)
            {
                FSRD3D11.Release(readableCopyView);
                FSRD3D11.Release(readableCopy);
                readableCopyView = null;
                readableCopy     = null;

                ID3D11Device* dev = null;
                context->GetDevice(&dev);
                if (dev == null)
                {
                    return null;
                }

                try
                {
                    readableCopy     = FSRD3D11.CreateTexture(dev, desc.Width, desc.Height, desc.Format, 1U, (uint)D3D11_BIND_SHADER_RESOURCE);
                    readableCopyView = FSRD3D11.CreateSRV(dev, readableCopy, desc.Format);
                }
                finally
                {
                    dev->Release();
                }
            }

            context->CopyResource((ID3D11Resource*)readableCopy, (ID3D11Resource*)texture);
            return readableCopyView;
        }

        private void DrawOverlay
        (
            ID3D11DeviceContext* context,
            KernelTexture*       target,
            KernelTexture*       ui,
            bool                 blendAlpha
        )
        {
            var srv = (ID3D11ShaderResourceView*)ui->D3D11ShaderResourceView;
            if (srv != null)
            {
                blend.Draw(context, GetRenderTargetView(target), target->ActualWidth, target->ActualHeight, srv, blendAlpha);
            }
        }

        private void ReleaseGeneratorOnly()
        {
            lock (genGate)
            {
                buildGeneration++;
                buildingGenKey = null;
                activeGenKey   = null;
                readyGenKey    = null;
                readyGenerator?.Dispose();
                readyGenerator = null;
                flipPresenter?.Dispose();
                flipPresenter = null;
                generator?.Dispose();
                generator = null;
            }
        }

        private void ReleaseRenderResources()
        {
            ReleaseGeneratorOnly();

            var layer = (KernelTexture*)uiLayerPtr;
            uiLayerPtr = nint.Zero;
            ReleaseKernelTexture(ref layer);
            ReleaseKernelTexture(ref scenes[0]);
            ReleaseKernelTexture(ref scenes[1]);
            ClearRegeneratedFrameRefs();
            for (var index = 0; index < MAX_GENERATED_FRAMES; index++)
            {
                ReleaseKernelTexture(ref regeneratedTargets[index]);
                ReleaseKernelTexture(ref regeneratedSources[index]);
            }

            clearedLayer = null;
            drawnLayer   = nint.Zero;
            composited   = false;

            FSRD3D11.Release(readableCopyView);
            FSRD3D11.Release(readableCopy);
            readableCopyView = null;
            readableCopy     = null;
        }

        private static void ReleaseKernelTexture(ref KernelTexture* texture)
        {
            if (texture != null)
            {
                texture->DecRef();
                texture = null;
            }
        }

        public void Dispose()
        {
            stopping               = true;
            activeForFrame         = false;
            generatedReadyThisTick = false;
            activeGeneratedCount   = 0;
            mailbox.Wanted         = false;
            Interlocked.Exchange(ref readyCount, 0);

            SetHooksEnabled(false);
            var waitDeadline = Environment.TickCount64 + 200;
            while (Volatile.Read(ref inFlightDetours) > 0 && Environment.TickCount64 < waitDeadline)
            {
                Thread.SpinWait(64);
            }
            drawHook?.Dispose();
            setBlendStateHook?.Dispose();
            setTargetHook?.Dispose();
            drawOriginal          = null;
            setBlendStateOriginal = null;
            setTargetOriginal     = null;

            ReleaseRenderResources();
            blend.Dispose();
        }
    }
}
