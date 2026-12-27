using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal sealed class FSR4RuntimeStore() : FidelityFXPairRuntimeStore(
        UPSCALER_DLL_NAME,
        FSRFrameGenRuntimeStore.FG_DLL_NAME,
        OFFICIAL_UPSCALER_URL,
        OFFICIAL_UPSCALER_BYTES,
        MAX_UPSCALER_IMPORT_BYTES,
        HTTP_CLIENT_NAME,
        "[FrameOptimization] Failed to download AMD FidelityFX DX12 runtime.")
    {
        public const string UPSCALER_DLL_NAME    = "amd_fidelityfx_upscaler_dx12.dll";
        public const long   PACKAGE_BYTES        = OFFICIAL_LOADER_BYTES + OFFICIAL_UPSCALER_BYTES;

        // 官方 AMD FidelityFX SDK v2.4.0（commit 7539ae8b6568ad29ed78a753404351daf3b5cca7）签名 DLL。
        private const string OFFICIAL_UPSCALER_URL     = "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/7539ae8b6568ad29ed78a753404351daf3b5cca7/Kits/FidelityFX/signedbin/amd_fidelityfx_upscaler_dx12.dll";
        private const long   OFFICIAL_UPSCALER_BYTES   = 57_664_272L;
        private const long   MAX_UPSCALER_IMPORT_BYTES = 256L * 1024 * 1024;
        private const string HTTP_CLIENT_NAME          = "OmniToolbox.FrameOptimization.FSR4";

        private volatile bool autoDownloadAttempted;

        public bool HasUpscalerOnly => HasEffectOnly;

        public string ReadInstalledVersion() =>
            TryResolvePaths(out _, out var upscalerPath)
                ? PEBinaryValidator.ReadFileVersion(upscalerPath)
                : string.Empty;

        public void EnsureAutoDownloadStarted
        (
            FeatureLifetime lifetime,
            Action          onCompleted
        )
        {
            if (autoDownloadAttempted || IsDownloading || TryResolvePaths(out _, out _))
            {
                return;
            }

            autoDownloadAttempted = true;
            StartDownload(lifetime, onCompleted);
        }
    }

    internal sealed unsafe class FfxD3D12Backend : ID3D12UpscaleBackend
    {
        internal const ulong DESC_BACKEND_DX12         = 0x00000002UL;
        internal const ulong DESC_QUERY_PROVIDER_VER   = 0x00000006UL;
        private const ulong  DESC_CREATE_UPSCALE       = 0x00010000UL;
        private const ulong  DESC_DISPATCH_UPSCALE     = 0x00010001UL;
        private const ulong  DESC_CREATE_UPSCALE_VER   = 0x0001000BUL;

        // 对应 FidelityFX SDK v2.4.0 的 FFX_UPSCALER_VERSION（4.1.2）。
        private const uint FFX_UPSCALER_VERSION        = (4U << 22) | (1U << 12) | 2U;

        private const uint FLAG_DEPTH_INVERTED         = 1U << 3;
        private const uint FLAG_DEPTH_INFINITE         = 1U << 4;
        private const uint FLAG_DYNAMIC_RESOLUTION     = 1U << 6;

        private const uint RESOURCE_TYPE_TEXTURE2D     = 2U;
        private const uint RESOURCE_USAGE_UAV          = 1U << 1;
        private const uint RESOURCE_STATE_COMMON       = 1U << 0;

        [StructLayout(LayoutKind.Sequential)]
        internal struct FfxHeader
        {
            public ulong      Type;
            public FfxHeader* Next;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct FfxBackendDX12
        {
            public FfxHeader     Header;
            public ID3D12Device* Device;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct FfxProviderVersion
        {
            public FfxHeader Header;
            public ulong     VersionID;
            public byte*     VersionName;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct FfxResource
        {
            public ID3D12Resource* Pointer;
            public uint            Type;
            public uint            Format;
            public uint            Width;
            public uint            Height;
            public uint            Depth;
            public uint            MipCount;
            public uint            Flags;
            public uint            Usage;
            public uint            State;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FfxCreateUpscale
        {
            public FfxHeader Header;
            public uint      Flags;
            public uint      MaxRenderWidth;
            public uint      MaxRenderHeight;
            public uint      MaxUpscaleWidth;
            public uint      MaxUpscaleHeight;
            public nint      Message;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FfxCreateUpscaleVersion
        {
            public FfxHeader Header;
            public uint      Version;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FfxDispatchUpscale
        {
            public FfxHeader                  Header;
            public ID3D12GraphicsCommandList* CommandList;
            public FfxResource                Color;
            public FfxResource                Depth;
            public FfxResource                MotionVectors;
            public FfxResource                Exposure;
            public FfxResource                Reactive;
            public FfxResource                TransparencyAndComposition;
            public FfxResource                Output;
            public float                      JitterX;
            public float                      JitterY;
            public float                      MotionVectorScaleX;
            public float                      MotionVectorScaleY;
            public uint                       RenderWidth;
            public uint                       RenderHeight;
            public uint                       UpscaleWidth;
            public uint                       UpscaleHeight;
            public byte                       EnableSharpening;
            public float                      Sharpness;
            public float                      FrameTimeDelta;
            public float                      PreExposure;
            public byte                       Reset;
            public float                      CameraNear;
            public float                      CameraFar;
            public float                      CameraFovAngleVertical;
            public float                      ViewSpaceToMetersFactor;
            public uint                       Flags;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void FfxMessageDelegate(uint type, char* message);

        internal sealed class NativeAPI
        {
            private static readonly object             Gate           = new();
            private static readonly FfxMessageDelegate LogCallback    = OnMessage;
            private static readonly nint               LogCallbackPtr = Marshal.GetFunctionPointerForDelegate(LogCallback);
            private static readonly HashSet<string>    LoadedEffects  = new(StringComparer.OrdinalIgnoreCase);

            private static NativeAPI? instance;

            public readonly delegate* unmanaged<nint*, FfxHeader*, void*, uint> CreateContext;
            public readonly delegate* unmanaged<nint*, void*, uint>             DestroyContext;
            public readonly delegate* unmanaged<nint*, FfxHeader*, uint>        Configure;
            public readonly delegate* unmanaged<nint*, FfxHeader*, uint>        Query;
            public readonly delegate* unmanaged<nint*, FfxHeader*, uint>        Dispatch;

            public nint MessagePointer => LogCallbackPtr;

            private NativeAPI(nint loaderHandle)
            {
                CreateContext  = (delegate* unmanaged<nint*, FfxHeader*, void*, uint>)NativeLibrary.GetExport(loaderHandle, "ffxCreateContext");
                DestroyContext = (delegate* unmanaged<nint*, void*, uint>)NativeLibrary.GetExport(loaderHandle, "ffxDestroyContext");
                Configure      = (delegate* unmanaged<nint*, FfxHeader*, uint>)NativeLibrary.GetExport(loaderHandle, "ffxConfigure");
                Query          = (delegate* unmanaged<nint*, FfxHeader*, uint>)NativeLibrary.GetExport(loaderHandle, "ffxQuery");
                Dispatch       = (delegate* unmanaged<nint*, FfxHeader*, uint>)NativeLibrary.GetExport(loaderHandle, "ffxDispatch");
            }

            public static NativeAPI Load
            (
                string loaderPath,
                string effectPath
            )
            {
                lock (Gate)
                {
                    // 先按完整路径预加载 effect DLL（upscaler 或 framegeneration），再确保 loader 已加载，使 loader 按模块名解析到同目录签名提供程序。
                    if (!string.IsNullOrEmpty(effectPath) && LoadedEffects.Add(effectPath))
                    {
                        try
                        {
                            _ = NativeLibrary.Load(effectPath);
                        }
                        catch
                        {
                            LoadedEffects.Remove(effectPath);
                            throw;
                        }
                    }

                    if (instance is not null)
                    {
                        return instance;
                    }

                    var loader = NativeLibrary.Load(loaderPath);
                    instance = new(loader);
                    return instance;
                }
            }

            private static void OnMessage
            (
                uint  type,
                char* message
            )
            {
                if (message == null)
                {
                    return;
                }

                var text = new string(message);
                if (type == 0U)
                {
                    DalamudServices.PluginLog.Warning($"[FrameOptimization] FFX: {text}");
                }
                else if (IsDebugLogEnabled)
                {
                    DalamudServices.PluginLog.Debug($"[FrameOptimization] FFX: {text}");
                }
            }
        }

        private readonly NativeAPI api;
        private nint               context;

        public string ActiveLabel { get; }

        public bool SupportsBuiltInSharpening => true;

        public bool OldDriverWarning => false;

        public FfxD3D12Backend
        (
            string        loaderPath,
            string        upscalerPath,
            ID3D12Device* device,
            uint          maxRenderWidth,
            uint          maxRenderHeight,
            uint          upscaleWidth,
            uint          upscaleHeight,
            bool          infiniteFar,
            bool          lockResolution
        )
        {
            api = NativeAPI.Load(loaderPath, upscalerPath);

            var backend = new FfxBackendDX12
            {
                Header = { Type = DESC_BACKEND_DX12 },
                Device = device
            };
            var version = new FfxCreateUpscaleVersion
            {
                Header  = { Type = DESC_CREATE_UPSCALE_VER, Next = &backend.Header },
                Version = FFX_UPSCALER_VERSION
            };
            var create = new FfxCreateUpscale
            {
                Header           = { Type = DESC_CREATE_UPSCALE, Next = &version.Header },
                Flags            = FLAG_DEPTH_INVERTED |
                                   (infiniteFar ? FLAG_DEPTH_INFINITE : 0U) |
                                   (!lockResolution ? FLAG_DYNAMIC_RESOLUTION : 0U),
                MaxRenderWidth   = maxRenderWidth,
                MaxRenderHeight  = maxRenderHeight,
                MaxUpscaleWidth  = upscaleWidth,
                MaxUpscaleHeight = upscaleHeight,
                Message          = api.MessagePointer
            };

            nint created = nint.Zero;
            var status = api.CreateContext(&created, &create.Header, null);
            if (status != 0U || created == nint.Zero)
            {
                throw new InvalidOperationException($"ffxCreateContext failed: {status}");
            }

            context = created;
            var providerName = QueryProviderName(created);
            ActiveLabel = !string.IsNullOrEmpty(providerName)
                ? $"FSR {providerName} (DX12)"
                : "FSR 4 (DX12)";
            D3D12UpscalerHelpers.LogBackendInitialized(
                "AMD FidelityFX DX12",
                maxRenderWidth,
                maxRenderHeight,
                upscaleWidth,
                upscaleHeight,
                leadingDetail: ActiveLabel);
        }

        public void Record
        (
            ID3D12GraphicsCommandList* list,
            in D3D12TextureInput       color,
            in D3D12TextureInput       motionVectors,
            in D3D12TextureInput       depth,
            in D3D12TextureInput       reactive,
            in D3D12TextureInput       output,
            in TemporalDispatchInput   dispatch,
            uint                       upscaleWidth,
            uint                       upscaleHeight
        )
        {
            if (context == nint.Zero)
            {
                throw new ObjectDisposedException(nameof(FfxD3D12Backend));
            }

            var desc = new FfxDispatchUpscale
            {
                Header                  = { Type = DESC_DISPATCH_UPSCALE },
                CommandList             = list,
                Color                   = Describe(in color),
                Depth                   = Describe(in depth),
                MotionVectors           = Describe(in motionVectors),
                Reactive                = reactive.Resource != null ? Describe(in reactive) : default,
                Output                  = Describe(in output),
                JitterX                 = dispatch.JitterX,
                JitterY                 = dispatch.JitterY,
                MotionVectorScaleX      = dispatch.MotionVectorScaleX,
                MotionVectorScaleY      = dispatch.MotionVectorScaleY,
                RenderWidth             = dispatch.RenderWidth,
                RenderHeight            = dispatch.RenderHeight,
                UpscaleWidth            = upscaleWidth,
                UpscaleHeight           = upscaleHeight,
                EnableSharpening        = dispatch.Sharpen && dispatch.Sharpness > 0.001f ? (byte)1 : (byte)0,
                Sharpness               = Math.Clamp(dispatch.Sharpness, 0f, 1f),
                FrameTimeDelta          = dispatch.FrameTimeMS,
                PreExposure             = D3D12UpscalerHelpers.NormalizePreExposure(dispatch.PreExposure),
                Reset                   = dispatch.Reset ? (byte)1 : (byte)0,
                CameraNear              = dispatch.CameraNear,
                CameraFar               = dispatch.CameraFar,
                CameraFovAngleVertical  = dispatch.CameraFovY,
                ViewSpaceToMetersFactor = 1.0f
            };

            var ctx = context;
            var status = api.Dispatch(&ctx, &desc.Header);
            if (status != 0U)
            {
                throw new InvalidOperationException($"ffxDispatch failed: {status}");
            }
        }

        private string? QueryProviderName(nint ctx)
        {
            var provider = new FfxProviderVersion
            {
                Header = { Type = DESC_QUERY_PROVIDER_VER }
            };
            return api.Query(&ctx, &provider.Header) == 0U && provider.VersionName != null
                ? Marshal.PtrToStringAnsi((nint)provider.VersionName)
                : null;
        }

        internal static FfxResource Describe(in D3D12TextureInput input) => new()
        {
            Pointer  = input.Resource,
            Type     = RESOURCE_TYPE_TEXTURE2D,
            Format   = MapSurfaceFormat(input.Format),
            Width    = input.Width,
            Height   = input.Height,
            Depth    = 1U,
            MipCount = 1U,
            Usage    = input.UnorderedAccess ? RESOURCE_USAGE_UAV : 0U,
            State    = RESOURCE_STATE_COMMON
        };

        internal static uint MapSurfaceFormat(DXGI_FORMAT format) => format switch
        {
            DXGI_FORMAT_R32G32B32A32_FLOAT => 3U,
            DXGI_FORMAT_R16G16B16A16_FLOAT => 4U,
            DXGI_FORMAT_R32G32_FLOAT       => 6U,
            DXGI_FORMAT_R8G8B8A8_UNORM     => 10U,
            DXGI_FORMAT_R8G8B8A8_UNORM_SRGB => 12U,
            DXGI_FORMAT_B8G8R8A8_UNORM     => 14U,
            DXGI_FORMAT_R11G11B10_FLOAT    => 16U,
            DXGI_FORMAT_R10G10B10A2_UNORM  => 17U,
            DXGI_FORMAT_R16G16_FLOAT       => 18U,
            DXGI_FORMAT_R16_FLOAT          => 21U,
            DXGI_FORMAT_R8_UNORM           => 25U,
            DXGI_FORMAT_R32_FLOAT          => 28U,
            _                              => throw new NotSupportedException($"Unsupported DXGI format for FFX: {format}")
        };

        public void Dispose()
        {
            if (context != nint.Zero)
            {
                var current = context;
                _       = api.DestroyContext(&current, null);
                context = nint.Zero;
            }
        }
    }
}
