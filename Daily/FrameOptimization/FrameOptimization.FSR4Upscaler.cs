using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OmenTools;
using OmenTools.OmenService;
using TerraFX.Interop.DirectX;
using TreeTools.Lifecycle;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal sealed class FSR4RuntimeStore : IDisposable
    {
        public const string LOADER_DLL_NAME      = "amd_fidelityfx_loader_dx12.dll";
        public const string UPSCALER_DLL_NAME    = "amd_fidelityfx_upscaler_dx12.dll";
        public const string OFFICIAL_RELEASE_URL = "https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/releases/tag/v2.4.0";

        // 官方 AMD FidelityFX SDK v2.4.0（commit 7539ae8b6568ad29ed78a753404351daf3b5cca7）签名 DLL。
        private const string OFFICIAL_LOADER_URL      = "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/7539ae8b6568ad29ed78a753404351daf3b5cca7/Kits/FidelityFX/signedbin/amd_fidelityfx_loader_dx12.dll";
        private const string OFFICIAL_UPSCALER_URL    = "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/7539ae8b6568ad29ed78a753404351daf3b5cca7/Kits/FidelityFX/signedbin/amd_fidelityfx_upscaler_dx12.dll";
        private const long   OFFICIAL_LOADER_BYTES    = 39_184L;
        private const long   OFFICIAL_UPSCALER_BYTES  = 57_664_272L;
        public const long    PACKAGE_BYTES            = OFFICIAL_LOADER_BYTES + OFFICIAL_UPSCALER_BYTES;
        private const long   MAX_LOADER_IMPORT_BYTES  = 16L * 1024 * 1024;
        private const long   MAX_UPSCALER_IMPORT_BYTES = 256L * 1024 * 1024;
        private const string HTTP_CLIENT_NAME         = "OmniToolbox.FrameOptimization.FSR4";

        private static readonly string[] LoaderRequiredExports =
        [
            "ffxCreateContext",
            "ffxDestroyContext",
            "ffxConfigure",
            "ffxQuery",
            "ffxDispatch"
        ];

        private readonly string cacheDirectory;
        private readonly string cachedLoaderPath;
        private readonly string cachedUpscalerPath;
        private readonly string cachedFGPath;
        private readonly object stateGate = new();

        private CancellationTokenSource? downloadCTS;
        private volatile bool            isDownloading;
        private float                    downloadProgress;
        private long                     downloadedBytes;
        private long                     downloadTotalBytes = PACKAGE_BYTES;
        private volatile bool            autoDownloadAttempted;
        private volatile string          lastError = string.Empty;

        public bool IsDownloading => isDownloading;

        public float DownloadProgress => Volatile.Read(ref downloadProgress);

        public long DownloadedBytes => Volatile.Read(ref downloadedBytes);

        public long DownloadTotalBytes => Volatile.Read(ref downloadTotalBytes);

        public string LastError => lastError;

        public FSR4RuntimeStore()
        {
            var configRoot     = DalamudServices.PluginInterface.GetPluginConfigDirectory();
            cacheDirectory     = Path.Combine(configRoot, nameof(FrameOptimization), "FSR4");
            cachedLoaderPath   = Path.Combine(cacheDirectory, LOADER_DLL_NAME);
            cachedUpscalerPath = Path.Combine(cacheDirectory, UPSCALER_DLL_NAME);
            cachedFGPath       = Path.Combine(cacheDirectory, FSRFrameGenRuntimeStore.FG_DLL_NAME);
        }

        public bool HasValidCachedLoader() =>
            File.Exists(cachedLoaderPath) &&
            new FileInfo(cachedLoaderPath).Length == OFFICIAL_LOADER_BYTES &&
            PEBinaryValidator.Validate64BitDLLFile(cachedLoaderPath, LoaderRequiredExports, out _);

        public long GetPendingDownloadBytes() =>
            HasValidCachedLoader() ? OFFICIAL_UPSCALER_BYTES : PACKAGE_BYTES;

        public bool TryResolvePaths
        (
            out string loaderPath,
            out string upscalerPath
        )
        {
            var gameDir = PEBinaryValidator.TryGetGameDirectory();
            if (TryResolvePairInDirectory(gameDir, out loaderPath, out upscalerPath))
            {
                return true;
            }

            if (TryResolvePairInDirectory(cacheDirectory, out loaderPath, out upscalerPath))
            {
                return true;
            }

            var assemblyDir = DalamudServices.PluginInterface.AssemblyLocation.DirectoryName;
            if (TryResolvePairInDirectory(assemblyDir, out loaderPath, out upscalerPath))
            {
                return true;
            }

            loaderPath   = string.Empty;
            upscalerPath = string.Empty;
            return false;
        }

        public bool HasLoaderOnly =>
            File.Exists(cachedLoaderPath) && !File.Exists(cachedUpscalerPath) && !File.Exists(cachedFGPath);

        public bool HasUpscalerOnly => !File.Exists(cachedLoaderPath) && File.Exists(cachedUpscalerPath);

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
            if (autoDownloadAttempted || isDownloading || TryResolvePaths(out _, out _))
            {
                return;
            }

            autoDownloadAttempted = true;
            StartDownload(lifetime, onCompleted);
        }

        public void StartDownload
        (
            FeatureLifetime lifetime,
            Action          onCompleted
        )
        {
            CancellationTokenSource cts;
            lock (stateGate)
            {
                if (isDownloading)
                {
                    return;
                }

                isDownloading = true;
                Volatile.Write(ref downloadProgress, 0f);
                Volatile.Write(ref downloadedBytes, 0L);
                lastError   = string.Empty;
                cts         = new();
                downloadCTS = cts;
            }

            var task = Task.Run(() => DownloadAsync(cts, onCompleted));
            lifetime.Track(task);
        }

        public void CancelDownload()
        {
            CancellationTokenSource? cts;
            lock (stateGate)
            {
                cts           = downloadCTS;
                downloadCTS   = null;
                isDownloading = false;
                Volatile.Write(ref downloadProgress, 0f);
                Volatile.Write(ref downloadedBytes, 0L);
            }

            if (cts is not null)
            {
                try
                {
                    cts.Cancel();
                }
                catch
                {
                    // 忽略取消竞态异常。
                }
            }
        }

        public bool ImportLocalDLL
        (
            string     sourcePath,
            out string error
        )
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                error = "File not found.";
                return false;
            }

            try
            {
                var fileName = Path.GetFileName(sourcePath);
                var sourceDir = Path.GetDirectoryName(sourcePath) ?? string.Empty;
                var isLoader = string.Equals(fileName, LOADER_DLL_NAME, StringComparison.OrdinalIgnoreCase);
                var isUpscaler = string.Equals(fileName, UPSCALER_DLL_NAME, StringComparison.OrdinalIgnoreCase);

                if (isLoader)
                {
                    if (!ImportSingleFile(sourcePath, cachedLoaderPath, MAX_LOADER_IMPORT_BYTES, LoaderRequiredExports, out error))
                    {
                        return false;
                    }

                    var siblingUpscaler = Path.Combine(sourceDir, UPSCALER_DLL_NAME);
                    if (File.Exists(siblingUpscaler))
                    {
                        _ = ImportSingleFile(siblingUpscaler, cachedUpscalerPath, MAX_UPSCALER_IMPORT_BYTES, [], out _);
                    }

                    lastError = string.Empty;
                    return true;
                }

                if (isUpscaler)
                {
                    if (!ImportSingleFile(sourcePath, cachedUpscalerPath, MAX_UPSCALER_IMPORT_BYTES, [], out error))
                    {
                        return false;
                    }

                    var siblingLoader = Path.Combine(sourceDir, LOADER_DLL_NAME);
                    if (!HasValidCachedLoader() && File.Exists(siblingLoader))
                    {
                        _ = ImportSingleFile(siblingLoader, cachedLoaderPath, MAX_LOADER_IMPORT_BYTES, LoaderRequiredExports, out _);
                    }

                    lastError = string.Empty;
                    return true;
                }

                // 若用户重命名或选择了未知文件名，按导出表自动辨别是 loader 还是 upscaler。
                var info = new FileInfo(sourcePath);
                if (info.Length is <= 0L or > MAX_UPSCALER_IMPORT_BYTES)
                {
                    error = "File size out of valid range.";
                    return false;
                }

                var data = File.ReadAllBytes(sourcePath);
                if (PEBinaryValidator.Validate64BitDLL(data, LoaderRequiredExports, out _))
                {
                    PEBinaryValidator.WriteAtomically(cachedLoaderPath, data);
                    lastError = string.Empty;
                    return true;
                }

                error = $"Expected {LOADER_DLL_NAME} or {UPSCALER_DLL_NAME}.";
                return false;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        private static bool ImportSingleFile
        (
            string               sourcePath,
            string               targetPath,
            long                 maxBytes,
            ReadOnlySpan<string> requiredExports,
            out string           error
        )
        {
            var info = new FileInfo(sourcePath);
            if (info.Length <= 0L || info.Length > maxBytes)
            {
                error = "File size out of valid range.";
                return false;
            }

            var data = File.ReadAllBytes(sourcePath);
            if (!PEBinaryValidator.Validate64BitDLL(data, requiredExports, out error))
            {
                return false;
            }

            PEBinaryValidator.WriteAtomically(targetPath, data);
            return true;
        }

        private static bool TryResolvePairInDirectory
        (
            string?    directory,
            out string loaderPath,
            out string upscalerPath
        )
        {
            if (!string.IsNullOrEmpty(directory))
            {
                var loader = Path.Combine(directory, LOADER_DLL_NAME);
                var upscaler = Path.Combine(directory, UPSCALER_DLL_NAME);
                if (File.Exists(loader) && File.Exists(upscaler))
                {
                    loaderPath   = loader;
                    upscalerPath = upscaler;
                    return true;
                }
            }

            loaderPath   = string.Empty;
            upscalerPath = string.Empty;
            return false;
        }

        private async Task DownloadAsync
        (
            CancellationTokenSource cts,
            Action                  onCompleted
        )
        {
            var cancellationToken = cts.Token;
            try
            {
                var client = HTTPClientHelper.Instance().Get(
                    HTTP_CLIENT_NAME,
                    new HTTPClientOptions
                    {
                        Timeout   = TimeSpan.FromMinutes(5),
                        UserAgent = "OmniToolbox/1.0"
                    });

                var needLoader = !HasValidCachedLoader();
                var totalExpected = needLoader ? PACKAGE_BYTES : OFFICIAL_UPSCALER_BYTES;
                Volatile.Write(ref downloadTotalBytes, totalExpected);

                byte[]? loaderBytes = null;
                if (needLoader)
                {
                    loaderBytes = await DownloadFileAsync(
                        client,
                        OFFICIAL_LOADER_URL,
                        LOADER_DLL_NAME,
                        OFFICIAL_LOADER_BYTES,
                        0L,
                        totalExpected,
                        cancellationToken).ConfigureAwait(false);
                    if (!PEBinaryValidator.Validate64BitDLL(loaderBytes, LoaderRequiredExports, out var loaderErr))
                    {
                        throw new InvalidDataException($"{LOADER_DLL_NAME}: {loaderErr}");
                    }
                }

                var upscalerBytes = await DownloadFileAsync(
                    client,
                    OFFICIAL_UPSCALER_URL,
                    UPSCALER_DLL_NAME,
                    OFFICIAL_UPSCALER_BYTES,
                    loaderBytes?.Length ?? 0L,
                    totalExpected,
                    cancellationToken).ConfigureAwait(false);
                if (!PEBinaryValidator.Validate64BitDLL(upscalerBytes, [], out var upscalerErr))
                {
                    throw new InvalidDataException($"{UPSCALER_DLL_NAME}: {upscalerErr}");
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (loaderBytes is not null)
                {
                    PEBinaryValidator.WriteAtomically(cachedLoaderPath, loaderBytes);
                }

                PEBinaryValidator.WriteAtomically(cachedUpscalerPath, upscalerBytes);
                lastError = string.Empty;
                onCompleted();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                lock (stateGate)
                {
                    if (ReferenceEquals(downloadCTS, cts))
                    {
                        lastError = exception.Message;
                    }
                }

                DalamudServices.PluginLog.Warning(exception, "[FrameOptimization] Failed to download AMD FidelityFX DX12 runtime.");
            }
            finally
            {
                lock (stateGate)
                {
                    if (ReferenceEquals(downloadCTS, cts))
                    {
                        isDownloading = false;
                        Volatile.Write(ref downloadProgress, 0f);
                        Volatile.Write(ref downloadedBytes, 0L);
                        downloadCTS = null;
                    }
                }

                cts.Dispose();
            }
        }

        private async Task<byte[]> DownloadFileAsync
        (
            HttpClient        client,
            string            url,
            string            fileName,
            long              expectedBytes,
            long              progressBaseBytes,
            long              totalExpectedBytes,
            CancellationToken cancellationToken
        )
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value != expectedBytes)
            {
                throw new InvalidDataException($"Unexpected {fileName} size ({contentLength.Value} bytes, expected {expectedBytes}).");
            }

            await using var netStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var memory = new MemoryStream((int)expectedBytes);
            var buffer = new byte[64 * 1024];
            int bytesRead;
            while ((bytesRead = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (memory.Length + bytesRead > expectedBytes)
                {
                    throw new InvalidDataException($"{fileName} download exceeded expected size.");
                }

                memory.Write(buffer, 0, bytesRead);
                var currentBytes = progressBaseBytes + memory.Length;
                Volatile.Write(ref downloadedBytes, currentBytes);
                Volatile.Write(
                    ref downloadProgress,
                    Math.Clamp((float)currentBytes / totalExpectedBytes, 0f, 1f));
            }

            if (memory.Length != expectedBytes)
            {
                throw new InvalidDataException($"{fileName} download truncated ({memory.Length}/{expectedBytes} bytes).");
            }

            return memory.ToArray();
        }

        public void Dispose() => CancelDownload();
    }

    internal sealed unsafe class FfxD3D12Backend : ID3D12UpscaleBackend
    {
        internal const ulong DESC_BACKEND_DX12         = 0x00000002UL;
        internal const ulong DESC_QUERY_PROVIDER_VER   = 0x00000006UL;
        private const ulong  DESC_CREATE_UPSCALE       = 0x00010000UL;
        private const ulong  DESC_DISPATCH_UPSCALE     = 0x00010001UL;
        private const ulong  DESC_CREATE_UPSCALE_VER   = 0x0001000BUL;

        // FidelityFX SDK v2.4.0 FFX_UPSCALER_VERSION (4.1.2).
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
                else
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
            DalamudServices.PluginLog.Information(
                $"[FrameOptimization] AMD FidelityFX DX12 initialized ({ActiveLabel}, {maxRenderWidth}x{maxRenderHeight} -> {upscaleWidth}x{upscaleHeight}).");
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
                PreExposure             = dispatch.PreExposure > 0f ? dispatch.PreExposure : 1.0f,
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
