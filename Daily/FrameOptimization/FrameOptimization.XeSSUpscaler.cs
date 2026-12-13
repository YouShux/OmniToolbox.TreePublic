using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OmenTools;
using OmenTools.OmenService;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using TreeTools.Lifecycle;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal sealed class XeSSRuntimeStore : IDisposable
    {
        public const string DLL_NAME             = "libxess_dx11.dll";
        public const string OFFICIAL_RELEASE_URL = "https://github.com/intel/xess/releases/tag/v3.0.2";

        // 官方 Intel XeSS SDK v3.0.2 bin/libxess_dx11.dll（FileVersion 2.0.2.68，156,016 字节，无 libxess.dll 依赖）。
        private const string OFFICIAL_DLL_URL     = "https://raw.githubusercontent.com/intel/xess/v3.0.2/bin/libxess_dx11.dll";
        private const string OFFICIAL_DLL_SHA256  = "C7CFE86F0C9D94E4FB3696D3CD5035E2BBB6A8B1B0572F8B7395A4CDFD0C625E";
        private const string HTTP_CLIENT_NAME     = "OmniToolbox.FrameOptimization.XeSS";
        private const int    MAX_DOWNLOAD_BYTES   = 4 * 1024 * 1024;
        private const int    MAX_IMPORT_BYTES     = 16 * 1024 * 1024;

        private static readonly string[] RequiredExports =
        [
            "xessD3D11CreateContext",
            "xessD3D11Init",
            "xessD3D11Execute",
            "xessDestroyContext",
            "xessForceLegacyScaleFactors",
            "xessSetVelocityScale"
        ];

        private readonly string cacheDirectory;
        private readonly string cachedDLLPath;
        private readonly object stateGate = new();

        private CancellationTokenSource? downloadCTS;
        private volatile bool            isDownloading;
        private float                    downloadProgress;
        private volatile bool            autoDownloadAttempted;
        private volatile string          lastError = string.Empty;

        public bool IsDownloading => isDownloading;

        public float DownloadProgress => Volatile.Read(ref downloadProgress);

        public string LastError => lastError;

        public XeSSRuntimeStore()
        {
            var configRoot = DalamudServices.PluginInterface.GetPluginConfigDirectory();
            cacheDirectory = Path.Combine(configRoot, nameof(FrameOptimization));
            cachedDLLPath  = Path.Combine(cacheDirectory, DLL_NAME);
        }

        public bool TryResolveDLLPath(out string path)
        {
            var gameDir = TryGetGameDirectory();
            if (!string.IsNullOrEmpty(gameDir))
            {
                var gameCandidate = Path.Combine(gameDir, DLL_NAME);
                if (File.Exists(gameCandidate))
                {
                    path = gameCandidate;
                    return true;
                }
            }

            if (File.Exists(cachedDLLPath))
            {
                path = cachedDLLPath;
                return true;
            }

            var assemblyDir = DalamudServices.PluginInterface.AssemblyLocation.DirectoryName;
            if (!string.IsNullOrEmpty(assemblyDir))
            {
                var pluginCandidate = Path.Combine(assemblyDir, DLL_NAME);
                if (File.Exists(pluginCandidate))
                {
                    path = pluginCandidate;
                    return true;
                }
            }

            path = string.Empty;
            return false;
        }

        public string ReadInstalledVersion()
        {
            if (!TryResolveDLLPath(out var path))
            {
                return string.Empty;
            }

            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                return info.FileMajorPart > 0 || info.FileMinorPart > 0 || info.FileBuildPart > 0
                    ? $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}"
                    : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public void EnsureAutoDownloadStarted
        (
            FeatureLifetime lifetime,
            Action          onCompleted
        )
        {
            if (autoDownloadAttempted || isDownloading || TryResolveDLLPath(out _))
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
                lastError   = string.Empty;
                cts         = new();
                downloadCTS = cts;
            }

            var task = Task.Run(() => DownloadAsync(cts.Token, onCompleted), cts.Token);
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
                var fileInfo = new FileInfo(sourcePath);
                if (fileInfo.Length is <= 0 or > MAX_IMPORT_BYTES)
                {
                    error = "File size out of valid range.";
                    return false;
                }

                var data = File.ReadAllBytes(sourcePath);
                if (!ValidateXeSSD3D11PE(data, out error))
                {
                    return false;
                }

                WriteAtomically(data);
                lastError = string.Empty;
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        internal static bool ValidateXeSSD3D11PE
        (
            ReadOnlySpan<byte> peBytes,
            out string         error
        )
        {
            error = string.Empty;
            if (peBytes.Length < 0x100 || peBytes[0] != (byte)'M' || peBytes[1] != (byte)'Z')
            {
                error = "Not a valid PE binary.";
                return false;
            }

            var peOffset = BitConverter.ToInt32(peBytes.Slice(0x3C, 4));
            if (peOffset < 0 || peOffset + 24 + 120 > peBytes.Length ||
                peBytes[peOffset] != (byte)'P' || peBytes[peOffset + 1] != (byte)'E' ||
                peBytes[peOffset + 2] != 0 || peBytes[peOffset + 3] != 0)
            {
                error = "Invalid PE header.";
                return false;
            }

            var machine = BitConverter.ToUInt16(peBytes.Slice(peOffset + 4, 2));
            var numSections = BitConverter.ToUInt16(peBytes.Slice(peOffset + 6, 2));
            var optSize = BitConverter.ToUInt16(peBytes.Slice(peOffset + 20, 2));
            var optOffset = peOffset + 24;
            var optMagic = BitConverter.ToUInt16(peBytes.Slice(optOffset, 2));
            if (machine != 0x8664 || optMagic != 0x20B || optSize < 120)
            {
                error = "Expected 64-bit Windows DLL.";
                return false;
            }

            var sectionOffset = optOffset + optSize;
            if (numSections == 0 || sectionOffset + numSections * 40 > peBytes.Length)
            {
                error = "Invalid PE section table.";
                return false;
            }

            var exportRVA = BitConverter.ToUInt32(peBytes.Slice(optOffset + 112, 4));
            if (exportRVA == 0U)
            {
                error = "Missing PE export directory.";
                return false;
            }

            var exportOffset = RVAToFileOffset(peBytes, sectionOffset, numSections, exportRVA);
            if (exportOffset < 0 || exportOffset + 40 > peBytes.Length)
            {
                error = "Invalid PE export directory.";
                return false;
            }

            var nameCount = BitConverter.ToUInt32(peBytes.Slice(exportOffset + 24, 4));
            var namesRVA = BitConverter.ToUInt32(peBytes.Slice(exportOffset + 32, 4));
            var namesOffset = RVAToFileOffset(peBytes, sectionOffset, numSections, namesRVA);
            if (namesOffset < 0 || nameCount == 0U || nameCount > 4096U || namesOffset + nameCount * 4L > peBytes.Length)
            {
                error = "Invalid PE export name table.";
                return false;
            }

            var found = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0U; index < nameCount; index++)
            {
                var nameRVA = BitConverter.ToUInt32(peBytes.Slice(namesOffset + (int)(index * 4U), 4));
                var nameOffset = RVAToFileOffset(peBytes, sectionOffset, numSections, nameRVA);
                if (nameOffset < 0)
                {
                    continue;
                }

                var end = nameOffset;
                while (end < peBytes.Length && peBytes[end] != 0 && end - nameOffset < 128)
                {
                    end++;
                }

                found.Add(Encoding.ASCII.GetString(peBytes.Slice(nameOffset, end - nameOffset)));
            }

            foreach (var required in RequiredExports)
            {
                if (!found.Contains(required))
                {
                    error = $"Missing export '{required}'.";
                    return false;
                }
            }

            return true;
        }

        private async Task DownloadAsync
        (
            CancellationToken cancellationToken,
            Action            onCompleted
        )
        {
            try
            {
                var client = HTTPClientHelper.Instance().Get(
                    HTTP_CLIENT_NAME,
                    new HTTPClientOptions
                    {
                        Timeout   = TimeSpan.FromSeconds(45),
                        UserAgent = "OmniToolbox/1.0"
                    });

                using var response = await client.GetAsync(OFFICIAL_DLL_URL, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength is > MAX_DOWNLOAD_BYTES)
                {
                    throw new InvalidDataException($"Unexpected {DLL_NAME} size ({contentLength.Value} bytes).");
                }

                await using var netStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var memory = new MemoryStream(contentLength is > 0 ? (int)contentLength.Value : 256 * 1024);
                var buffer = new byte[32 * 1024];
                int bytesRead;
                while ((bytesRead = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (memory.Length + bytesRead > MAX_DOWNLOAD_BYTES)
                    {
                        throw new InvalidDataException($"{DLL_NAME} download exceeded size limit.");
                    }

                    memory.Write(buffer, 0, bytesRead);
                    if (contentLength is > 0)
                    {
                        Volatile.Write(ref downloadProgress, Math.Clamp((float)memory.Length / contentLength.Value, 0f, 1f));
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                var data = memory.ToArray();
                var sha256 = Convert.ToHexString(SHA256.HashData(data));
                if (!string.Equals(sha256, OFFICIAL_DLL_SHA256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"{DLL_NAME} SHA-256 verification failed.");
                }

                if (!ValidateXeSSD3D11PE(data, out var peError))
                {
                    throw new InvalidDataException(peError);
                }

                WriteAtomically(data);
                lastError = string.Empty;
                onCompleted();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                lastError = exception.Message;
                DalamudServices.PluginLog.Warning(exception, $"[FrameOptimization] Failed to download {DLL_NAME}.");
            }
            finally
            {
                lock (stateGate)
                {
                    isDownloading = false;
                    Volatile.Write(ref downloadProgress, 0f);
                    downloadCTS?.Dispose();
                    downloadCTS = null;
                }
            }
        }

        private void WriteAtomically(byte[] data)
        {
            Directory.CreateDirectory(cacheDirectory);
            var tempPath = $"{cachedDLLPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(tempPath, data);
                File.Move(tempPath, cachedDLLPath, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // 忽略临时文件清理异常。
                }
            }
        }

        private static int RVAToFileOffset
        (
            ReadOnlySpan<byte> peBytes,
            int                sectionOffset,
            int                sectionCount,
            uint               rva
        )
        {
            for (var index = 0; index < sectionCount; index++)
            {
                var off = sectionOffset + index * 40;
                var virtualSize = BitConverter.ToUInt32(peBytes.Slice(off + 8, 4));
                var virtualAddress = BitConverter.ToUInt32(peBytes.Slice(off + 12, 4));
                var rawSize = BitConverter.ToUInt32(peBytes.Slice(off + 16, 4));
                var rawPtr = BitConverter.ToUInt32(peBytes.Slice(off + 20, 4));
                var span = Math.Max(virtualSize, rawSize);
                if (rva >= virtualAddress && rva < virtualAddress + span)
                {
                    var fileOff = (long)(rva - virtualAddress) + rawPtr;
                    return fileOff >= 0 && fileOff < peBytes.Length ? (int)fileOff : -1;
                }
            }

            return -1;
        }

        private static string TryGetGameDirectory()
        {
            try
            {
                var exePath = Process.GetCurrentProcess().MainModule?.FileName;
                return exePath is not null ? Path.GetDirectoryName(exePath) ?? string.Empty : string.Empty;
            }
            catch
            {
                return string.Empty;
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

        private const int LOG_LEVEL_WARNING = 2;

        private static readonly (float MaxRatio, int Quality)[] LegacyQualityLadder =
        [
            (1.01f, QUALITY_AA),
            (1.35f, QUALITY_ULTRA_QUALITY),
            (1.55f, QUALITY_QUALITY),
            (1.75f, QUALITY_BALANCED),
            (2.05f, QUALITY_PERFORMANCE),
            (float.MaxValue, QUALITY_ULTRA_PERFORMANCE)
        ];

        private static readonly int[] DynamicStepDownOrder =
        [
            QUALITY_AA,
            QUALITY_ULTRA_QUALITY,
            QUALITY_QUALITY,
            QUALITY_BALANCED,
            QUALITY_PERFORMANCE,
            QUALITY_ULTRA_PERFORMANCE
        ];

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void XeSSLogCallbackDelegate(byte* message, int level);

        private sealed class NativeAPI
        {
            private static readonly object                  Gate        = new();
            private static readonly XeSSLogCallbackDelegate LogCallback = OnXeSSLog;
            private static readonly nint                    LogCallbackPtr = Marshal.GetFunctionPointerForDelegate(LogCallback);

            private static NativeAPI? instance;
            private static string?    loadedPath;

            public readonly delegate* unmanaged<ID3D11Device*, nint*, int>                                        CreateContext;
            public readonly delegate* unmanaged<nint, XeSSD3D11InitParams*, int>                                  Init;
            public readonly delegate* unmanaged<nint, XeSSD3D11ExecuteParams*, int>                               Execute;
            public readonly delegate* unmanaged<nint, int>                                                        DestroyContext;
            public readonly delegate* unmanaged<XeSSVersion*, int>                                                GetVersion;
            public readonly delegate* unmanaged<nint, XeSS2D*, int, XeSS2D*, XeSS2D*, XeSS2D*, int>               GetOptimalInputResolution;
            public readonly delegate* unmanaged<nint, byte, int>                                                  ForceLegacyScaleFactors;
            public readonly delegate* unmanaged<nint, float, float, int>                                          SetVelocityScale;
            public readonly delegate* unmanaged<nint, int, nint, int>                                             SetLoggingCallback;
            public readonly delegate* unmanaged<nint, int>                                                        IsOptimalDriver;
            public readonly delegate* unmanaged<nint, XeSSVersion*, int>                                          GetIntelXeFXVersion;

            public nint LogPointer => LogCallbackPtr;

            private NativeAPI(nint handle)
            {
                CreateContext             = (delegate* unmanaged<ID3D11Device*, nint*, int>)NativeLibrary.GetExport(handle, "xessD3D11CreateContext");
                Init                      = (delegate* unmanaged<nint, XeSSD3D11InitParams*, int>)NativeLibrary.GetExport(handle, "xessD3D11Init");
                Execute                   = (delegate* unmanaged<nint, XeSSD3D11ExecuteParams*, int>)NativeLibrary.GetExport(handle, "xessD3D11Execute");
                DestroyContext            = (delegate* unmanaged<nint, int>)NativeLibrary.GetExport(handle, "xessDestroyContext");
                GetVersion                = (delegate* unmanaged<XeSSVersion*, int>)NativeLibrary.GetExport(handle, "xessGetVersion");
                GetOptimalInputResolution = (delegate* unmanaged<nint, XeSS2D*, int, XeSS2D*, XeSS2D*, XeSS2D*, int>)NativeLibrary.GetExport(handle, "xessGetOptimalInputResolution");
                ForceLegacyScaleFactors   = (delegate* unmanaged<nint, byte, int>)NativeLibrary.GetExport(handle, "xessForceLegacyScaleFactors");
                SetVelocityScale          = (delegate* unmanaged<nint, float, float, int>)NativeLibrary.GetExport(handle, "xessSetVelocityScale");
                SetLoggingCallback        = (delegate* unmanaged<nint, int, nint, int>)NativeLibrary.GetExport(handle, "xessSetLoggingCallback");
                IsOptimalDriver           = (delegate* unmanaged<nint, int>)NativeLibrary.GetExport(handle, "xessIsOptimalDriver");
                GetIntelXeFXVersion       = NativeLibrary.TryGetExport(handle, "xessGetIntelXeFXVersion", out var xeFX)
                    ? (delegate* unmanaged<nint, XeSSVersion*, int>)xeFX
                    : null;
            }

            public static NativeAPI Load(string dllPath)
            {
                lock (Gate)
                {
                    if (instance is not null && string.Equals(loadedPath, dllPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return instance;
                    }

                    if (instance is not null)
                    {
                        return instance;
                    }

                    var handle = NativeLibrary.Load(dllPath);
                    instance   = new(handle);
                    loadedPath = dllPath;
                    return instance;
                }
            }

            private static void OnXeSSLog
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
        }

        private readonly NativeAPI                  api;
        private readonly bool                       useResponsiveMask;
        private readonly uint                       minInputWidth;
        private readonly uint                       minInputHeight;
        private readonly uint                       maxInputWidth;
        private readonly uint                       maxInputHeight;
        private readonly Dictionary<nint, nint>     outputUAVs = [];

        private ID3D11Device*                       device;
        private nint                                context;
        private ID3D11Texture2D*                    defaultReactive;
        private ID3D11ComputeShader*                rcasShader;
        private FSRShaderBundle.ResourceBinding[]?  rcasBindings;
        private ID3D11Buffer*                       rcasBuffer;
        private ID3D11Texture2D*                    defaultExposureTex;
        private ID3D11ShaderResourceView*           defaultExposureSRV;
        private ID3D11Texture2D*                    sharpenSourceTex;
        private ID3D11ShaderResourceView*           sharpenSourceSRV;
        private DXGI_FORMAT                         sharpenSourceFormat;
        private bool                                rcasInitFailed;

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

            try
            {
                nint created = nint.Zero;
                Check(api.CreateContext(device, &created), "xessD3D11CreateContext");
                context = created;

                _ = api.SetLoggingCallback(created, LOG_LEVEL_WARNING, api.LogPointer);
                Check(api.ForceLegacyScaleFactors(created, 1), "xessForceLegacyScaleFactors");

                OldDriverWarning = api.IsOptimalDriver(created) == RESULT_WARNING_OLD_DRIVER;
                if (OldDriverWarning)
                {
                    DalamudServices.PluginLog.Information("[FrameOptimization] Intel XeSS reported an outdated graphics driver; updating Intel Arc Graphics driver is recommended.");
                }

                var minExpectedW = lockResolution ? maxRenderWidth : Math.Max(1U, (uint)Math.Floor(maxRenderWidth * (2.0 / 3.0)));
                var minExpectedH = lockResolution ? maxRenderHeight : Math.Max(1U, (uint)Math.Floor(maxRenderHeight * (2.0 / 3.0)));
                var quality = SelectQualityForRuntime(
                    api,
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
                Check(api.Init(created, &initParams), "xessD3D11Init");

                if (api.GetIntelXeFXVersion != null)
                {
                    XeSSVersion xeFXVer = default;
                    if (api.GetIntelXeFXVersion(created, &xeFXVer) >= 0)
                    {
                        DalamudServices.PluginLog.Debug(
                            $"[FrameOptimization] Intel XeSS D3D11 initialized (XeFX {xeFXVer.Major}.{xeFXVer.Minor}.{xeFXVer.Patch}, quality={quality}, {maxRenderWidth}x{maxRenderHeight} -> {upscaleWidth}x{upscaleHeight}, range={minInputWidth}x{minInputHeight}..{maxInputWidth}x{maxInputHeight}).");
                    }
                }
            }
            catch
            {
                Dispose();
                throw;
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

        private static int SelectQualityForRuntime
        (
            NativeAPI api,
            nint      ctx,
            uint      minExpectedW,
            uint      minExpectedH,
            uint      maxRenderW,
            uint      maxRenderH,
            uint      upscaleW,
            uint      upscaleH,
            bool      lockResolution,
            out uint  supportedMinW,
            out uint  supportedMinH,
            out uint  supportedMaxW,
            out uint  supportedMaxH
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
                if (api.GetOptimalInputResolution(ctx, &outRes, candidate, &opt, &min, &max) < 0)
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

            var wantSharpen = input.Sharpen && input.Sharpness > 0.001f && EnsureRCASResources(input.Output);
            var xessOutput = wantSharpen ? sharpenSourceTex : input.Output;

            Check(api.SetVelocityScale(this.context, input.MotionVectorScaleX, input.MotionVectorScaleY), "xessSetVelocityScale");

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

            Check(api.Execute(this.context, &execParams), "xessD3D11Execute");
            FSRD3D11.UnbindComputeStage(context);

            if (wantSharpen)
            {
                DispatchRCAS(context, input.Output, input.Sharpness);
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

        private bool EnsureRCASResources(ID3D11Texture2D* output)
        {
            if (rcasInitFailed || output == null)
            {
                return false;
            }

            var outDesc = FSRD3D11.GetDesc(output);
            if ((outDesc.BindFlags & (uint)D3D11_BIND_UNORDERED_ACCESS) == 0U)
            {
                return false;
            }

            try
            {
                if (rcasShader == null)
                {
                    var entry = FSRShaderBundle.Load()["rcas"];
                    rcasShader   = FSRD3D11.CreateComputeShader(device, entry.Bytecode, "rcas");
                    rcasBindings = entry.Bindings;
                    rcasBuffer   = FSRD3D11.CreateDynamicConstantBuffer(device, (uint)sizeof(FSRD3D11.RCASConstants));

                    var exposure = stackalloc float[2];
                    exposure[0]        = 0f;
                    exposure[1]        = 0f;
                    defaultExposureTex = FSRD3D11.CreateTexture(device, 1U, 1U, DXGI_FORMAT_R32G32_FLOAT, 1U, (uint)D3D11_BIND_SHADER_RESOURCE, exposure, 8U);
                    defaultExposureSRV = FSRD3D11.CreateSRV(device, defaultExposureTex);
                }

                if (sharpenSourceTex == null || sharpenSourceFormat != outDesc.Format)
                {
                    FSRD3D11.Release(sharpenSourceSRV);
                    FSRD3D11.Release(sharpenSourceTex);
                    sharpenSourceSRV    = null;
                    sharpenSourceTex    = null;
                    sharpenSourceTex    = FSRD3D11.CreateTexture(device, UpscaleWidth, UpscaleHeight, outDesc.Format, 1U, FSRD3D11.BIND_SRV_AND_UAV);
                    sharpenSourceSRV    = FSRD3D11.CreateSRV(device, sharpenSourceTex);
                    sharpenSourceFormat = outDesc.Format;
                }

                return true;
            }
            catch (Exception exception)
            {
                rcasInitFailed = true;
                DalamudServices.PluginLog.Warning(exception, "[FrameOptimization] XeSS RCAS post-sharpening unavailable; continuing without sharpening.");
                return false;
            }
        }

        private void DispatchRCAS
        (
            ID3D11DeviceContext* context,
            ID3D11Texture2D*     output,
            float                sharpness
        )
        {
            if (rcasShader == null || rcasBindings is null || sharpenSourceSRV == null || defaultExposureSRV == null)
            {
                return;
            }

            var outputUAV = GetOrCreateOutputUAV(output);
            var rcasConsts = FSRD3D11.BuildRCASConstants(sharpness);
            FSRD3D11.UploadConstantBuffer(context, rcasBuffer, in rcasConsts);

            var srvs = stackalloc ID3D11ShaderResourceView*[8];
            var uavs = stackalloc ID3D11UnorderedAccessView*[4];
            var cbs = stackalloc ID3D11Buffer*[4];
            new Span<nint>(srvs, 8).Clear();
            new Span<nint>(uavs, 4).Clear();
            new Span<nint>(cbs, 4).Clear();

            var srvCount = 0U;
            var uavCount = 0U;
            var cbCount = 0U;
            foreach (var binding in rcasBindings)
            {
                switch (binding.Kind)
                {
                    case FSRShaderBundle.BindingKind.SRV:
                        srvs[binding.Slot] = binding.Name == "r_rcas_input" ? sharpenSourceSRV : defaultExposureSRV;
                        srvCount           = Math.Max(srvCount, (uint)binding.Slot + 1U);
                        break;
                    case FSRShaderBundle.BindingKind.UAV:
                        uavs[binding.Slot] = outputUAV;
                        uavCount           = Math.Max(uavCount, (uint)binding.Slot + 1U);
                        break;
                    case FSRShaderBundle.BindingKind.CBuffer:
                        cbs[binding.Slot] = rcasBuffer;
                        cbCount           = Math.Max(cbCount, (uint)binding.Slot + 1U);
                        break;
                }
            }

            context->CSSetShaderResources(0U, Math.Max(1U, srvCount), srvs);
            context->CSSetUnorderedAccessViews(0U, Math.Max(1U, uavCount), uavs, null);
            context->CSSetConstantBuffers(0U, Math.Max(1U, cbCount), cbs);
            context->CSSetShader(rcasShader, null, 0U);
            context->Dispatch((UpscaleWidth + 15U) / 16U, (UpscaleHeight + 15U) / 16U, 1U);
            FSRD3D11.UnbindComputeStage(context);
        }

        private ID3D11UnorderedAccessView* GetOrCreateOutputUAV(ID3D11Texture2D* texture)
        {
            var key = (nint)texture;
            if (!outputUAVs.TryGetValue(key, out var uavPtr))
            {
                uavPtr          = (nint)FSRD3D11.CreateUAV(device, texture, FSRD3D11.GetDesc(texture).Format);
                outputUAVs[key] = uavPtr;
            }

            return (ID3D11UnorderedAccessView*)uavPtr;
        }

        private static void Check
        (
            int    result,
            string operation
        )
        {
            if (result >= 0)
            {
                return;
            }

            var detail = result switch
            {
                RESULT_ERROR_UNSUPPORTED_DEVICE => "unsupported GPU (requires Intel Arc Graphics)",
                RESULT_ERROR_UNSUPPORTED_DRIVER => "unsupported Intel Graphics driver (update required)",
                -3                              => "uninitialized",
                -4                              => "invalid argument",
                -5                              => "device out of memory",
                -6                              => "D3D11 device error",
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

            foreach (var view in outputUAVs.Values)
            {
                FSRD3D11.Release((IUnknown*)view);
            }

            outputUAVs.Clear();

            FSRD3D11.Release(sharpenSourceSRV);
            FSRD3D11.Release(sharpenSourceTex);
            FSRD3D11.Release(defaultExposureSRV);
            FSRD3D11.Release(defaultExposureTex);
            FSRD3D11.Release(rcasBuffer);
            FSRD3D11.Release(rcasShader);
            FSRD3D11.Release(defaultReactive);
            FSRD3D11.Release(device);
            sharpenSourceSRV   = null;
            sharpenSourceTex   = null;
            defaultExposureSRV = null;
            defaultExposureTex = null;
            rcasBuffer         = null;
            rcasShader         = null;
            defaultReactive    = null;
            device             = null;
        }
    }
}
