using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OmenTools;
using OmenTools.OmenService;
using TerraFX.Interop.DirectX;
using TreeTools.Lifecycle;
using static TerraFX.Interop.DirectX.D3D12_RESOURCE_STATES;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal sealed class XeSSRuntimeStore : IDisposable
    {
        public const string DX11_DLL_NAME        = "libxess_dx11.dll";
        public const string DX12_DLL_NAME        = "libxess.dll";
        public const string OFFICIAL_RELEASE_URL = "https://github.com/intel/xess/releases/tag/v3.0.2";

        // 官方 Intel XeSS SDK v3.0.2 原生 D3D11 与全显卡 D3D12 运行库。
        private const string OFFICIAL_DX11_URL        = "https://raw.githubusercontent.com/intel/xess/v3.0.2/bin/libxess_dx11.dll";
        private const string OFFICIAL_DX11_SHA256     = "C7CFE86F0C9D94E4FB3696D3CD5035E2BBB6A8B1B0572F8B7395A4CDFD0C625E";
        public const long    OFFICIAL_DX11_BYTES      = 156_016L;
        private const long   OFFICIAL_DX11_MAX_BYTES  = 4L * 1024 * 1024;
        private const long   MAX_DX11_IMPORT_BYTES    = 16L * 1024 * 1024;

        private const string OFFICIAL_DX12_URL        = "https://raw.githubusercontent.com/intel/xess/v3.0.2/bin/libxess.dll";
        public const long    OFFICIAL_DX12_BYTES      = 77_795_704L;
        private const long   MAX_DX12_IMPORT_BYTES    = 256L * 1024 * 1024;

        private const string HTTP_CLIENT_NAME         = "OmniToolbox.FrameOptimization.XeSS";

        private static readonly string[] RequiredDX11Exports =
        [
            "xessD3D11CreateContext",
            "xessD3D11Init",
            "xessD3D11Execute",
            "xessDestroyContext",
            "xessForceLegacyScaleFactors",
            "xessSetVelocityScale"
        ];

        private static readonly string[] RequiredDX12Exports =
        [
            "xessD3D12CreateContext",
            "xessD3D12Init",
            "xessD3D12Execute",
            "xessDestroyContext",
            "xessGetVersion",
            "xessGetOptimalInputResolution",
            "xessForceLegacyScaleFactors",
            "xessSetVelocityScale",
            "xessSetLoggingCallback",
            "xessIsOptimalDriver"
        ];

        private readonly string cacheDirectory;
        private readonly object stateGate = new();

        private CancellationTokenSource? downloadCTS;
        private volatile bool            isDownloading;
        private float                    downloadProgress;
        private long                     downloadedBytes;
        private long                     downloadTotalBytes;
        private volatile bool            autoDownloadDX11Attempted;
        private volatile bool            autoDownloadDX12Attempted;
        private volatile string          lastError = string.Empty;

        public bool IsDownloading => isDownloading;

        public float DownloadProgress => Volatile.Read(ref downloadProgress);

        public long DownloadedBytes => Volatile.Read(ref downloadedBytes);

        public long DownloadTotalBytes => Volatile.Read(ref downloadTotalBytes);

        public string LastError => lastError;

        public static long GetPackageBytes(bool useD3D12) =>
            useD3D12 ? OFFICIAL_DX12_BYTES : OFFICIAL_DX11_BYTES;

        public XeSSRuntimeStore()
        {
            var configRoot = DalamudServices.PluginInterface.GetPluginConfigDirectory();
            cacheDirectory = Path.Combine(configRoot, nameof(FrameOptimization));
        }

        public static string GetDLLName(bool useD3D12) =>
            useD3D12 ? DX12_DLL_NAME : DX11_DLL_NAME;

        public bool TryResolveDLLPath
        (
            bool       useD3D12,
            out string path
        )
        {
            var dllName = GetDLLName(useD3D12);
            var gameDir = PEBinaryValidator.TryGetGameDirectory();
            if (!string.IsNullOrEmpty(gameDir))
            {
                var gameCandidate = Path.Combine(gameDir, dllName);
                if (File.Exists(gameCandidate))
                {
                    path = gameCandidate;
                    return true;
                }
            }

            var cachedPath = Path.Combine(cacheDirectory, dllName);
            if (File.Exists(cachedPath))
            {
                path = cachedPath;
                return true;
            }

            var assemblyDir = DalamudServices.PluginInterface.AssemblyLocation.DirectoryName;
            if (!string.IsNullOrEmpty(assemblyDir))
            {
                var pluginCandidate = Path.Combine(assemblyDir, dllName);
                if (File.Exists(pluginCandidate))
                {
                    path = pluginCandidate;
                    return true;
                }
            }

            path = string.Empty;
            return false;
        }

        public string ReadInstalledVersion(bool useD3D12) =>
            TryResolveDLLPath(useD3D12, out var path)
                ? PEBinaryValidator.ReadFileVersion(path)
                : string.Empty;

        public void EnsureAutoDownloadStarted
        (
            bool            useD3D12,
            FeatureLifetime lifetime,
            Action          onCompleted
        )
        {
            var attempted = useD3D12 ? autoDownloadDX12Attempted : autoDownloadDX11Attempted;
            if (attempted || isDownloading || TryResolveDLLPath(useD3D12, out _))
            {
                return;
            }

            if (useD3D12)
            {
                autoDownloadDX12Attempted = true;
            }
            else
            {
                autoDownloadDX11Attempted = true;
            }

            StartDownload(useD3D12, lifetime, onCompleted);
        }

        public void StartDownload
        (
            bool            useD3D12,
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
                Volatile.Write(ref downloadTotalBytes, GetPackageBytes(useD3D12));
                lastError   = string.Empty;
                cts         = new();
                downloadCTS = cts;
            }

            var task = Task.Run(() => DownloadAsync(useD3D12, cts.Token, onCompleted), cts.Token);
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
                Volatile.Write(ref downloadTotalBytes, 0L);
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

                cts.Dispose();
            }
        }

        public bool ImportLocalDLL
        (
            bool       useD3D12,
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
                var maxBytes = useD3D12 ? MAX_DX12_IMPORT_BYTES : MAX_DX11_IMPORT_BYTES;
                var fileInfo = new FileInfo(sourcePath);
                if (fileInfo.Length <= 0L || fileInfo.Length > maxBytes)
                {
                    error = "File size out of valid range.";
                    return false;
                }

                var data = File.ReadAllBytes(sourcePath);
                if (!ValidateXeSSPE(data, useD3D12, out error))
                {
                    return false;
                }

                PEBinaryValidator.WriteAtomically(Path.Combine(cacheDirectory, GetDLLName(useD3D12)), data);
                lastError = string.Empty;
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        internal static bool ValidateXeSSPE
        (
            ReadOnlySpan<byte> peBytes,
            bool               useD3D12,
            out string         error
        ) => PEBinaryValidator.Validate64BitDLL(
            peBytes,
            useD3D12 ? RequiredDX12Exports : RequiredDX11Exports,
            out error);

        private async Task DownloadAsync
        (
            bool              useD3D12,
            CancellationToken cancellationToken,
            Action            onCompleted
        )
        {
            var dllName = GetDLLName(useD3D12);
            try
            {
                var client = HTTPClientHelper.Instance().Get(
                    HTTP_CLIENT_NAME,
                    new HTTPClientOptions
                    {
                        Timeout   = useD3D12 ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(45),
                        UserAgent = "OmniToolbox/1.0"
                    });

                var url = useD3D12 ? OFFICIAL_DX12_URL : OFFICIAL_DX11_URL;
                var maxBytes = useD3D12 ? OFFICIAL_DX12_BYTES : OFFICIAL_DX11_MAX_BYTES;
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var contentLength = response.Content.Headers.ContentLength;
                if (useD3D12 && contentLength.HasValue && contentLength.Value != OFFICIAL_DX12_BYTES)
                {
                    throw new InvalidDataException($"Unexpected {dllName} size ({contentLength.Value} bytes, expected {OFFICIAL_DX12_BYTES}).");
                }

                if (!useD3D12 && contentLength is > OFFICIAL_DX11_MAX_BYTES)
                {
                    throw new InvalidDataException($"Unexpected {dllName} size ({contentLength.Value} bytes).");
                }

                await using var netStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var capacity = contentLength is > 0 and <= int.MaxValue ? (int)contentLength.Value : 256 * 1024;
                using var memory = new MemoryStream(capacity);
                var buffer = new byte[64 * 1024];
                int bytesRead;
                while ((bytesRead = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (memory.Length + bytesRead > maxBytes)
                    {
                        throw new InvalidDataException($"{dllName} download exceeded size limit.");
                    }

                    memory.Write(buffer, 0, bytesRead);
                    var denom = contentLength is > 0 ? contentLength.Value : GetPackageBytes(useD3D12);
                    Volatile.Write(ref downloadTotalBytes, denom);
                    Volatile.Write(ref downloadedBytes, memory.Length);
                    if (denom > 0L)
                    {
                        Volatile.Write(ref downloadProgress, Math.Clamp((float)memory.Length / denom, 0f, 1f));
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (useD3D12 && memory.Length != OFFICIAL_DX12_BYTES)
                {
                    throw new InvalidDataException($"{dllName} download truncated ({memory.Length}/{OFFICIAL_DX12_BYTES} bytes).");
                }

                var data = memory.ToArray();
                if (!useD3D12)
                {
                    var sha256 = Convert.ToHexString(SHA256.HashData(data));
                    if (!string.Equals(sha256, OFFICIAL_DX11_SHA256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"{dllName} SHA-256 verification failed.");
                    }
                }

                if (!ValidateXeSSPE(data, useD3D12, out var peError))
                {
                    throw new InvalidDataException(peError);
                }

                PEBinaryValidator.WriteAtomically(Path.Combine(cacheDirectory, dllName), data);
                lastError = string.Empty;
                onCompleted();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                lastError = exception.Message;
                DalamudServices.PluginLog.Warning(exception, $"[FrameOptimization] Failed to download {dllName}.");
            }
            finally
            {
                lock (stateGate)
                {
                    isDownloading = false;
                    Volatile.Write(ref downloadProgress, 0f);
                    Volatile.Write(ref downloadedBytes, 0L);
                    Volatile.Write(ref downloadTotalBytes, 0L);
                    downloadCTS?.Dispose();
                    downloadCTS = null;
                }
            }
        }

        public void Dispose() => CancelDownload();
    }

    internal sealed unsafe class XeSSUpscaler : ITemporalUpscaler
    {
        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        internal struct XeSSVersion
        {
            public ushort Major;
            public ushort Minor;
            public ushort Patch;
            public ushort Reserved;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        internal struct XeSS2D
        {
            public uint X;
            public uint Y;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        internal struct XeSSD3D11InitParams
        {
            public XeSS2D OutputResolution;
            public int    QualitySetting;
            public uint   InitFlags;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        internal struct XeSSD3D11ExecuteParams
        {
            public ID3D11Resource* ColorTexture;
            public ID3D11Resource* VelocityTexture;
            public ID3D11Resource* DepthTexture;
            public ID3D11Resource* ExposureScaleTexture;
            public ID3D11Resource* ResponsivePixelMaskTexture;
            public ID3D11Resource* OutputTexture;
            public float           JitterOffsetX;
            public float           JitterOffsetY;
            public float           ExposureScale;
            public uint            ResetHistory;
            public uint            InputWidth;
            public uint            InputHeight;
            public XeSS2D          InputColorBase;
            public XeSS2D          InputMotionVectorBase;
            public XeSS2D          InputDepthBase;
            public XeSS2D          InputResponsiveMaskBase;
            public XeSS2D          Reserved0;
            public XeSS2D          OutputColorBase;
        }

        internal const int QUALITY_ULTRA_PERFORMANCE = 100;
        internal const int QUALITY_PERFORMANCE       = 101;
        internal const int QUALITY_BALANCED          = 102;
        internal const int QUALITY_QUALITY           = 103;
        internal const int QUALITY_ULTRA_QUALITY     = 104;
        internal const int QUALITY_AA                = 106;

        internal const uint INIT_FLAG_INVERTED_DEPTH        = 1U << 1;
        internal const uint INIT_FLAG_RESPONSIVE_PIXEL_MASK = 1U << 3;
        internal const uint INIT_FLAG_LDR_INPUT_COLOR       = 1U << 6;

        internal const int RESULT_WARNING_OLD_DRIVER         = 2;
        internal const int RESULT_ERROR_UNSUPPORTED_DEVICE   = -1;
        internal const int RESULT_ERROR_UNSUPPORTED_DRIVER   = -2;

        internal const int LOG_LEVEL_WARNING = 2;

        private static readonly (float MaxRatio, int Quality)[] LegacyQualityLadder =
        [
            (1.01f, QUALITY_AA),
            (1.35f, QUALITY_ULTRA_QUALITY),
            (1.55f, QUALITY_QUALITY),
            (1.75f, QUALITY_BALANCED),
            (2.05f, QUALITY_PERFORMANCE),
            (float.MaxValue, QUALITY_ULTRA_PERFORMANCE)
        ];

        internal static readonly int[] DynamicStepDownOrder =
        [
            QUALITY_AA,
            QUALITY_ULTRA_QUALITY,
            QUALITY_QUALITY,
            QUALITY_BALANCED,
            QUALITY_PERFORMANCE,
            QUALITY_ULTRA_PERFORMANCE
        ];

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void XeSSLogCallbackDelegate(byte* message, int level);

        private sealed class NativeAPI
        {
            private static readonly object                  Gate           = new();
            private static readonly XeSSLogCallbackDelegate LogCallback    = OnXeSSLog;
            private static readonly nint                    LogCallbackPtr = Marshal.GetFunctionPointerForDelegate(LogCallback);

            private static NativeAPI? instance;

            public readonly delegate* unmanaged<ID3D11Device*, nint*, int>                                        CreateContext;
            public readonly delegate* unmanaged<nint, XeSSD3D11InitParams*, int>                                  Init;
            public readonly delegate* unmanaged<nint, XeSSD3D11ExecuteParams*, int>                               Execute;
            public readonly delegate* unmanaged<nint, int>                                                        DestroyContext;
            public readonly delegate* unmanaged<nint, XeSS2D*, int, XeSS2D*, XeSS2D*, XeSS2D*, int>               GetOptimalInputResolution;
            public readonly delegate* unmanaged<nint, byte, int>                                                  ForceLegacyScaleFactors;
            public readonly delegate* unmanaged<nint, float, float, int>                                          SetVelocityScale;
            public readonly delegate* unmanaged<nint, int, nint, int>                                             SetLoggingCallback;
            public readonly delegate* unmanaged<nint, int>                                                        IsOptimalDriver;

            public nint LogPointer => LogCallbackPtr;

            private NativeAPI(nint handle)
            {
                CreateContext             = (delegate* unmanaged<ID3D11Device*, nint*, int>)NativeLibrary.GetExport(handle, "xessD3D11CreateContext");
                Init                      = (delegate* unmanaged<nint, XeSSD3D11InitParams*, int>)NativeLibrary.GetExport(handle, "xessD3D11Init");
                Execute                   = (delegate* unmanaged<nint, XeSSD3D11ExecuteParams*, int>)NativeLibrary.GetExport(handle, "xessD3D11Execute");
                DestroyContext            = (delegate* unmanaged<nint, int>)NativeLibrary.GetExport(handle, "xessDestroyContext");
                GetOptimalInputResolution = (delegate* unmanaged<nint, XeSS2D*, int, XeSS2D*, XeSS2D*, XeSS2D*, int>)NativeLibrary.GetExport(handle, "xessGetOptimalInputResolution");
                ForceLegacyScaleFactors   = (delegate* unmanaged<nint, byte, int>)NativeLibrary.GetExport(handle, "xessForceLegacyScaleFactors");
                SetVelocityScale          = (delegate* unmanaged<nint, float, float, int>)NativeLibrary.GetExport(handle, "xessSetVelocityScale");
                SetLoggingCallback        = (delegate* unmanaged<nint, int, nint, int>)NativeLibrary.GetExport(handle, "xessSetLoggingCallback");
                IsOptimalDriver           = (delegate* unmanaged<nint, int>)NativeLibrary.GetExport(handle, "xessIsOptimalDriver");
            }

            public static NativeAPI Load(string dllPath)
            {
                lock (Gate)
                {
                    if (instance is not null)
                    {
                        return instance;
                    }

                    var handle = NativeLibrary.Load(dllPath);
                    instance = new(handle);
                    return instance;
                }
            }
        }

        private readonly NativeAPI         api;
        private readonly bool              useResponsiveMask;
        private readonly uint              minInputWidth;
        private readonly uint              minInputHeight;
        private readonly uint              maxInputWidth;
        private readonly uint              maxInputHeight;
        private readonly RCASPostSharpener rcasSharpener;

        private ID3D11Device*    device;
        private nint             context;
        private ID3D11Texture2D* defaultReactive;

        public uint MaxRenderWidth { get; }

        public uint MaxRenderHeight { get; }

        public uint UpscaleWidth { get; }

        public uint UpscaleHeight { get; }

        public bool OldDriverWarning { get; }

        public XeSSUpscaler
        (
            string        dllPath,
            ID3D11Device* device,
            uint          maxRenderWidth,
            uint          maxRenderHeight,
            uint          upscaleWidth,
            uint          upscaleHeight,
            bool          lockResolution,
            bool          useResponsiveMask
        )
        {
            api                    = NativeAPI.Load(dllPath);
            this.device            = device;
            this.useResponsiveMask = useResponsiveMask;
            MaxRenderWidth         = maxRenderWidth;
            MaxRenderHeight        = maxRenderHeight;
            UpscaleWidth           = upscaleWidth;
            UpscaleHeight          = upscaleHeight;
            device->AddRef();
            rcasSharpener = new(device, upscaleWidth, upscaleHeight);

            try
            {
                nint created = nint.Zero;
                CheckResult(api.CreateContext(device, &created), "xessD3D11CreateContext", isD3D12: false);
                context = created;

                _ = api.SetLoggingCallback(created, LOG_LEVEL_WARNING, api.LogPointer);
                CheckResult(api.ForceLegacyScaleFactors(created, 1), "xessForceLegacyScaleFactors", isD3D12: false);

                OldDriverWarning = api.IsOptimalDriver(created) == RESULT_WARNING_OLD_DRIVER;
                if (OldDriverWarning)
                {
                    DalamudServices.PluginLog.Information("[FrameOptimization] Intel XeSS reported an outdated graphics driver; updating Intel Arc Graphics driver is recommended.");
                }

                var minExpectedW = lockResolution ? maxRenderWidth : Math.Max(1U, (uint)Math.Floor(maxRenderWidth * (2.0 / 3.0)));
                var minExpectedH = lockResolution ? maxRenderHeight : Math.Max(1U, (uint)Math.Floor(maxRenderHeight * (2.0 / 3.0)));
                var quality = SelectQualityForRuntime(
                    api.GetOptimalInputResolution,
                    created,
                    minExpectedW,
                    minExpectedH,
                    maxRenderWidth,
                    maxRenderHeight,
                    upscaleWidth,
                    upscaleHeight,
                    lockResolution,
                    out minInputWidth,
                    out minInputHeight,
                    out maxInputWidth,
                    out maxInputHeight);

                var initParams = new XeSSD3D11InitParams
                {
                    OutputResolution = new() { X = upscaleWidth, Y = upscaleHeight },
                    QualitySetting   = quality,
                    InitFlags        = INIT_FLAG_INVERTED_DEPTH |
                                       INIT_FLAG_LDR_INPUT_COLOR |
                                       (useResponsiveMask ? INIT_FLAG_RESPONSIVE_PIXEL_MASK : 0U)
                };
                CheckResult(api.Init(created, &initParams), "xessD3D11Init", isD3D12: false);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal static void OnXeSSLog
        (
            byte* message,
            int   level
        )
        {
            var text = Marshal.PtrToStringUTF8((nint)message);
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (level > LOG_LEVEL_WARNING)
            {
                DalamudServices.PluginLog.Warning($"[FrameOptimization] XeSS: {text}");
            }
            else
            {
                DalamudServices.PluginLog.Debug($"[FrameOptimization] XeSS: {text}");
            }
        }

        internal static int SelectInitialQuality
        (
            uint maxRenderWidth,
            uint upscaleWidth,
            bool lockResolution
        )
        {
            var effectiveMinWidth = lockResolution
                ? Math.Max(1U, maxRenderWidth)
                : Math.Max(1U, (uint)Math.Floor(maxRenderWidth * (2.0 / 3.0)));
            var ratio = upscaleWidth / (float)effectiveMinWidth;
            foreach (var (maxRatio, quality) in LegacyQualityLadder)
            {
                if (ratio <= maxRatio)
                {
                    // Native AA 不支持动态分辨率下浮，未锁定分辨率时至少降一档以允许动态缩放范围。
                    return !lockResolution && quality == QUALITY_AA ? QUALITY_ULTRA_QUALITY : quality;
                }
            }

            return QUALITY_ULTRA_PERFORMANCE;
        }

        internal static int SelectQualityForRuntime
        (
            delegate* unmanaged<nint, XeSS2D*, int, XeSS2D*, XeSS2D*, XeSS2D*, int> getOptimalInputResolution,
            nint                                                                    ctx,
            uint                                                                    minExpectedW,
            uint                                                                    minExpectedH,
            uint                                                                    maxRenderW,
            uint                                                                    maxRenderH,
            uint                                                                    upscaleW,
            uint                                                                    upscaleH,
            bool                                                                    lockResolution,
            out uint                                                                supportedMinW,
            out uint                                                                supportedMinH,
            out uint                                                                supportedMaxW,
            out uint                                                                supportedMaxH
        )
        {
            var chosen = SelectInitialQuality(maxRenderW, upscaleW, lockResolution);
            var startIdx = Array.IndexOf(DynamicStepDownOrder, chosen);
            if (startIdx < 0)
            {
                startIdx = DynamicStepDownOrder.Length - 1;
            }

            var outRes = new XeSS2D { X = upscaleW, Y = upscaleH };
            supportedMinW = Math.Max(1U, upscaleW / 3U);
            supportedMinH = Math.Max(1U, upscaleH / 3U);
            supportedMaxW = upscaleW;
            supportedMaxH = upscaleH;

            for (var index = startIdx; index < DynamicStepDownOrder.Length; index++)
            {
                var candidate = DynamicStepDownOrder[index];
                XeSS2D opt = default;
                XeSS2D min = default;
                XeSS2D max = default;
                if (getOptimalInputResolution(ctx, &outRes, candidate, &opt, &min, &max) < 0)
                {
                    continue;
                }

                // Native AA 查询返回的 min/max 可能为 0 或等于 opt；统一规范化。
                var effMinW = min.X > 0U ? min.X : opt.X;
                var effMinH = min.Y > 0U ? min.Y : opt.Y;
                var effMaxW = max.X > 0U ? max.X : opt.X;
                var effMaxH = max.Y > 0U ? max.Y : opt.Y;

                supportedMinW = Math.Max(1U, effMinW);
                supportedMinH = Math.Max(1U, effMinH);
                supportedMaxW = Math.Max(supportedMinW, effMaxW);
                supportedMaxH = Math.Max(supportedMinH, effMaxH);
                chosen        = candidate;

                if (minExpectedW >= supportedMinW && minExpectedH >= supportedMinH &&
                    maxRenderW <= supportedMaxW && maxRenderH <= supportedMaxH)
                {
                    break;
                }
            }

            return chosen;
        }

        public void Dispatch
        (
            ID3D11DeviceContext*     context,
            in TemporalDispatchInput input
        )
        {
            if (this.context == nint.Zero)
            {
                throw new ObjectDisposedException(nameof(XeSSUpscaler));
            }

            var clampedW = Math.Clamp(input.RenderWidth, minInputWidth, maxInputWidth);
            var clampedH = Math.Clamp(input.RenderHeight, minInputHeight, maxInputHeight);

            ID3D11Texture2D* reactiveTex = null;
            if (useResponsiveMask)
            {
                reactiveTex = input.Reactive != null ? input.Reactive : EnsureDefaultReactive(context);
            }

            ID3D11Texture2D* sharpenInput = null;
            if (input.Sharpen && input.Sharpness > 0.001f)
            {
                sharpenInput = rcasSharpener.PrepareTarget(input.Output);
            }

            var xessOutput = sharpenInput != null ? sharpenInput : input.Output;
            CheckResult(api.SetVelocityScale(this.context, input.MotionVectorScaleX, input.MotionVectorScaleY), "xessSetVelocityScale", isD3D12: false);

            var execParams = new XeSSD3D11ExecuteParams
            {
                ColorTexture               = (ID3D11Resource*)input.Color,
                VelocityTexture            = (ID3D11Resource*)input.MotionVectors,
                DepthTexture               = (ID3D11Resource*)input.Depth,
                ExposureScaleTexture       = null,
                ResponsivePixelMaskTexture = (ID3D11Resource*)reactiveTex,
                OutputTexture              = (ID3D11Resource*)xessOutput,
                JitterOffsetX              = input.JitterX,
                JitterOffsetY              = input.JitterY,
                ExposureScale              = 1.0f,
                ResetHistory               = input.Reset ? 1U : 0U,
                InputWidth                 = clampedW,
                InputHeight                = clampedH
            };

            CheckResult(api.Execute(this.context, &execParams), "xessD3D11Execute", isD3D12: false);
            FSRD3D11.UnbindComputeStage(context);

            if (sharpenInput != null)
            {
                rcasSharpener.Dispatch(context, input.Output, input.Sharpness);
            }
        }

        private ID3D11Texture2D* EnsureDefaultReactive(ID3D11DeviceContext* context)
        {
            if (defaultReactive != null)
            {
                return defaultReactive;
            }

            var tex = FSRD3D11.CreateTexture(device, MaxRenderWidth, MaxRenderHeight, DXGI_FORMAT_R8_UNORM, 1U, FSRD3D11.BIND_SRV_AND_UAV);
            var uav = FSRD3D11.CreateUAV(device, tex, DXGI_FORMAT_R8_UNORM);
            try
            {
                var zero = stackalloc float[4];
                zero[0] = 0f;
                zero[1] = 0f;
                zero[2] = 0f;
                zero[3] = 0f;
                context->ClearUnorderedAccessViewFloat(uav, zero);
            }
            finally
            {
                uav->Release();
            }

            defaultReactive = tex;
            return tex;
        }

        internal static void CheckResult
        (
            int    result,
            string operation,
            bool   isD3D12
        )
        {
            if (result >= 0)
            {
                return;
            }

            var detail = result switch
            {
                RESULT_ERROR_UNSUPPORTED_DEVICE => isD3D12
                    ? "unsupported GPU (requires SM 6.4 / DP4a capable D3D12 GPU)"
                    : "unsupported GPU (requires Intel Arc Graphics)",
                RESULT_ERROR_UNSUPPORTED_DRIVER => isD3D12
                    ? "unsupported graphics driver (update required)"
                    : "unsupported Intel Graphics driver (update required)",
                -3                              => "uninitialized",
                -4                              => "invalid argument",
                -5                              => "device out of memory",
                -6                              => isD3D12 ? "D3D12 device error" : "D3D11 device error",
                -8                              => "invalid context",
                -10                             => "unsupported configuration",
                -11                             => "cannot load XeSS driver runtime",
                _                               => $"code {result}"
            };
            throw new InvalidOperationException($"{operation} failed: {detail}");
        }

        public void Dispose()
        {
            if (context != nint.Zero)
            {
                if (device != null)
                {
                    ID3D11DeviceContext* immediate = null;
                    device->GetImmediateContext(&immediate);
                    if (immediate != null)
                    {
                        immediate->Flush();
                        immediate->Release();
                    }
                }

                _       = api.DestroyContext(context);
                context = nint.Zero;
            }

            rcasSharpener.Dispose();
            FSRD3D11.Release(defaultReactive);
            FSRD3D11.Release(device);
            defaultReactive = null;
            device          = null;
        }
    }

    internal sealed unsafe class XeSSD3D12Backend : ID3D12UpscaleBackend
    {
        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        private struct XeSSD3D12InitParams
        {
            public uint  OutputWidth;
            public uint  OutputHeight;
            public int   QualitySetting;
            public uint  InitFlags;
            public uint  CreationNodeMask;
            public uint  VisibleNodeMask;
            public void* TempBufferHeap;
            public ulong BufferHeapOffset;
            public void* TempTextureHeap;
            public ulong TextureHeapOffset;
            public void* PipelineLibrary;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        private struct XeSSD3D12ExecuteParams
        {
            public ID3D12Resource* ColorTexture;
            public ID3D12Resource* VelocityTexture;
            public ID3D12Resource* DepthTexture;
            public ID3D12Resource* ExposureScaleTexture;
            public ID3D12Resource* ResponsivePixelMaskTexture;
            public ID3D12Resource* OutputTexture;
            public float           JitterOffsetX;
            public float           JitterOffsetY;
            public float           ExposureScale;
            public uint            ResetHistory;
            public uint            InputWidth;
            public uint            InputHeight;
            public uint            InputColorBaseX;
            public uint            InputColorBaseY;
            public uint            InputMotionVectorBaseX;
            public uint            InputMotionVectorBaseY;
            public uint            InputDepthBaseX;
            public uint            InputDepthBaseY;
            public uint            InputResponsiveMaskBaseX;
            public uint            InputResponsiveMaskBaseY;
            public uint            Reserved0X;
            public uint            Reserved0Y;
            public uint            OutputColorBaseX;
            public uint            OutputColorBaseY;
            public void*           DescriptorHeap;
            public uint            DescriptorHeapOffset;
        }

        private sealed class NativeAPI
        {
            private static readonly object                               Gate           = new();
            private static readonly XeSSUpscaler.XeSSLogCallbackDelegate LogCallback    = XeSSUpscaler.OnXeSSLog;
            private static readonly nint                                 LogCallbackPtr = Marshal.GetFunctionPointerForDelegate(LogCallback);

            private static NativeAPI? instance;

            public readonly delegate* unmanaged<ID3D12Device*, nint*, int>                                                                    CreateContext;
            public readonly delegate* unmanaged<nint, XeSSD3D12InitParams*, int>                                                              Init;
            public readonly delegate* unmanaged<nint, ID3D12GraphicsCommandList*, XeSSD3D12ExecuteParams*, int>                               Execute;
            public readonly delegate* unmanaged<nint, int>                                                                                    DestroyContext;
            public readonly delegate* unmanaged<XeSSUpscaler.XeSSVersion*, int>                                                               GetVersion;
            public readonly delegate* unmanaged<nint, XeSSUpscaler.XeSS2D*, int, XeSSUpscaler.XeSS2D*, XeSSUpscaler.XeSS2D*, XeSSUpscaler.XeSS2D*, int> GetOptimalInputResolution;
            public readonly delegate* unmanaged<nint, byte, int>                                                                              ForceLegacyScaleFactors;
            public readonly delegate* unmanaged<nint, float, float, int>                                                                      SetVelocityScale;
            public readonly delegate* unmanaged<nint, int, nint, int>                                                                         SetLoggingCallback;
            public readonly delegate* unmanaged<nint, int>                                                                                    IsOptimalDriver;

            public nint LogPointer => LogCallbackPtr;

            private NativeAPI(nint handle)
            {
                CreateContext             = (delegate* unmanaged<ID3D12Device*, nint*, int>)NativeLibrary.GetExport(handle, "xessD3D12CreateContext");
                Init                      = (delegate* unmanaged<nint, XeSSD3D12InitParams*, int>)NativeLibrary.GetExport(handle, "xessD3D12Init");
                Execute                   = (delegate* unmanaged<nint, ID3D12GraphicsCommandList*, XeSSD3D12ExecuteParams*, int>)NativeLibrary.GetExport(handle, "xessD3D12Execute");
                DestroyContext            = (delegate* unmanaged<nint, int>)NativeLibrary.GetExport(handle, "xessDestroyContext");
                GetVersion                = (delegate* unmanaged<XeSSUpscaler.XeSSVersion*, int>)NativeLibrary.GetExport(handle, "xessGetVersion");
                GetOptimalInputResolution = (delegate* unmanaged<nint, XeSSUpscaler.XeSS2D*, int, XeSSUpscaler.XeSS2D*, XeSSUpscaler.XeSS2D*, XeSSUpscaler.XeSS2D*, int>)NativeLibrary.GetExport(handle, "xessGetOptimalInputResolution");
                ForceLegacyScaleFactors   = (delegate* unmanaged<nint, byte, int>)NativeLibrary.GetExport(handle, "xessForceLegacyScaleFactors");
                SetVelocityScale          = (delegate* unmanaged<nint, float, float, int>)NativeLibrary.GetExport(handle, "xessSetVelocityScale");
                SetLoggingCallback        = (delegate* unmanaged<nint, int, nint, int>)NativeLibrary.GetExport(handle, "xessSetLoggingCallback");
                IsOptimalDriver           = (delegate* unmanaged<nint, int>)NativeLibrary.GetExport(handle, "xessIsOptimalDriver");
            }

            public static NativeAPI Load(string dllPath)
            {
                lock (Gate)
                {
                    if (instance is not null)
                    {
                        return instance;
                    }

                    var handle = NativeLibrary.Load(dllPath);
                    instance = new(handle);
                    return instance;
                }
            }
        }

        private readonly NativeAPI          api;
        private readonly D3D12InteropBridge bridge;
        private readonly bool               useResponsiveMask;
        private readonly uint               maxRenderWidth;
        private readonly uint               maxRenderHeight;
        private readonly uint               minInputWidth;
        private readonly uint               minInputHeight;
        private readonly uint               maxInputWidth;
        private readonly uint               maxInputHeight;

        private nint              context;
        private D3D12TextureInput fallbackReactive;

        public string ActiveLabel { get; }

        public bool SupportsBuiltInSharpening => false;

        public bool OldDriverWarning { get; }

        public XeSSD3D12Backend
        (
            string             dllPath,
            D3D12InteropBridge bridge,
            uint               maxRenderWidth,
            uint               maxRenderHeight,
            uint               upscaleWidth,
            uint               upscaleHeight,
            bool               lockResolution,
            bool               useResponsiveMask
        )
        {
            api                    = NativeAPI.Load(dllPath);
            this.bridge            = bridge;
            this.useResponsiveMask = useResponsiveMask;
            this.maxRenderWidth    = maxRenderWidth;
            this.maxRenderHeight   = maxRenderHeight;

            try
            {
                nint created = nint.Zero;
                XeSSUpscaler.CheckResult(api.CreateContext(bridge.Device12, &created), "xessD3D12CreateContext", isD3D12: true);
                context = created;

                _ = api.SetLoggingCallback(created, XeSSUpscaler.LOG_LEVEL_WARNING, api.LogPointer);
                XeSSUpscaler.CheckResult(api.ForceLegacyScaleFactors(created, 1), "xessForceLegacyScaleFactors", isD3D12: true);

                OldDriverWarning = api.IsOptimalDriver(created) == XeSSUpscaler.RESULT_WARNING_OLD_DRIVER;

                var minExpectedW = lockResolution ? maxRenderWidth : Math.Max(1U, (uint)Math.Floor(maxRenderWidth * (2.0 / 3.0)));
                var minExpectedH = lockResolution ? maxRenderHeight : Math.Max(1U, (uint)Math.Floor(maxRenderHeight * (2.0 / 3.0)));
                var quality = XeSSUpscaler.SelectQualityForRuntime(
                    api.GetOptimalInputResolution,
                    created,
                    minExpectedW,
                    minExpectedH,
                    maxRenderWidth,
                    maxRenderHeight,
                    upscaleWidth,
                    upscaleHeight,
                    lockResolution,
                    out minInputWidth,
                    out minInputHeight,
                    out maxInputWidth,
                    out maxInputHeight);

                var initParams = new XeSSD3D12InitParams
                {
                    OutputWidth      = upscaleWidth,
                    OutputHeight     = upscaleHeight,
                    QualitySetting   = quality,
                    InitFlags        = XeSSUpscaler.INIT_FLAG_INVERTED_DEPTH |
                                       XeSSUpscaler.INIT_FLAG_LDR_INPUT_COLOR |
                                       (useResponsiveMask ? XeSSUpscaler.INIT_FLAG_RESPONSIVE_PIXEL_MASK : 0U),
                    CreationNodeMask = 1U,
                    VisibleNodeMask  = 1U
                };
                XeSSUpscaler.CheckResult(api.Init(created, &initParams), "xessD3D12Init", isD3D12: true);

                XeSSUpscaler.XeSSVersion ver = default;
                ActiveLabel = api.GetVersion(&ver) >= 0
                    ? $"XeSS {ver.Major}.{ver.Minor}.{ver.Patch} (DX12)"
                    : "XeSS (DX12)";
                DalamudServices.PluginLog.Information(
                    $"[FrameOptimization] Intel {ActiveLabel} initialized (quality={quality}, {maxRenderWidth}x{maxRenderHeight} -> {upscaleWidth}x{upscaleHeight}, range={minInputWidth}x{minInputHeight}..{maxInputWidth}x{maxInputHeight}).");
            }
            catch
            {
                Dispose();
                throw;
            }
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
                throw new ObjectDisposedException(nameof(XeSSD3D12Backend));
            }

            var clampedW = Math.Clamp(dispatch.RenderWidth, minInputWidth, maxInputWidth);
            var clampedH = Math.Clamp(dispatch.RenderHeight, minInputHeight, maxInputHeight);

            ID3D12Resource* reactiveRes = null;
            if (useResponsiveMask)
            {
                if (reactive.Resource != null)
                {
                    reactiveRes = reactive.Resource;
                }
                else
                {
                    if (fallbackReactive.Resource == null)
                    {
                        fallbackReactive = bridge.CreateD3D12Scratch(DXGI_FORMAT_R8_UNORM, maxRenderWidth, maxRenderHeight);
                    }

                    reactiveRes = fallbackReactive.Resource;
                }
            }

            XeSSUpscaler.CheckResult(api.SetVelocityScale(context, dispatch.MotionVectorScaleX, dispatch.MotionVectorScaleY), "xessSetVelocityScale", isD3D12: true);

            TransitionResources(
                list,
                color.Resource,
                motionVectors.Resource,
                depth.Resource,
                reactiveRes,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
                output.Resource,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS);

            var execParams = new XeSSD3D12ExecuteParams
            {
                ColorTexture               = color.Resource,
                VelocityTexture            = motionVectors.Resource,
                DepthTexture               = depth.Resource,
                ResponsivePixelMaskTexture = reactiveRes,
                OutputTexture              = output.Resource,
                JitterOffsetX              = dispatch.JitterX,
                JitterOffsetY              = dispatch.JitterY,
                ExposureScale              = 1.0f,
                ResetHistory               = dispatch.Reset ? 1U : 0U,
                InputWidth                 = clampedW,
                InputHeight                = clampedH
            };
            XeSSUpscaler.CheckResult(api.Execute(context, list, &execParams), "xessD3D12Execute", isD3D12: true);

            TransitionResources(
                list,
                color.Resource,
                motionVectors.Resource,
                depth.Resource,
                reactiveRes,
                D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
                D3D12_RESOURCE_STATE_COMMON,
                output.Resource,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATE_COMMON);
        }

        private static void TransitionResources
        (
            ID3D12GraphicsCommandList* list,
            ID3D12Resource*            color,
            ID3D12Resource*            motionVectors,
            ID3D12Resource*            depth,
            ID3D12Resource*            reactive,
            D3D12_RESOURCE_STATES      inputFrom,
            D3D12_RESOURCE_STATES      inputTo,
            ID3D12Resource*            output,
            D3D12_RESOURCE_STATES      outputFrom,
            D3D12_RESOURCE_STATES      outputTo
        )
        {
            var barriers = stackalloc D3D12_RESOURCE_BARRIER[5]
            {
                D3D12_RESOURCE_BARRIER.InitTransition(color, inputFrom, inputTo),
                D3D12_RESOURCE_BARRIER.InitTransition(motionVectors, inputFrom, inputTo),
                D3D12_RESOURCE_BARRIER.InitTransition(depth, inputFrom, inputTo),
                D3D12_RESOURCE_BARRIER.InitTransition(output, outputFrom, outputTo),
                reactive != null
                    ? D3D12_RESOURCE_BARRIER.InitTransition(reactive, inputFrom, inputTo)
                    : default
            };
            list->ResourceBarrier(reactive != null ? 5U : 4U, barriers);
        }

        public void Dispose()
        {
            if (context != nint.Zero)
            {
                _       = api.DestroyContext(context);
                context = nint.Zero;
            }

            D3D12InteropBridge.ReleaseScratch(ref fallbackReactive);
        }
    }
}
