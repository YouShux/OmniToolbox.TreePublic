using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using OmenTools;
using OmniToolbox.IO;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.D3D12_RESOURCE_STATES;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal sealed class DLSSGRuntimeStore : RuntimeDLLPackageStore
    {
        public const string DLL_NAME             = "nvngx_dlssg.dll";
        public const string OFFICIAL_RELEASE_URL = "https://github.com/NVIDIA/DLSS/releases/tag/v310.9.16";
        public const long   OFFICIAL_DLL_BYTES   = 7_506_544L;

        // 官方 NVIDIA DLSS SDK v310.9.16 签名 endpoint DLL，支持 Blackwell 多帧生成（2x–6x）且不依赖 DRS 0x10E41E03 覆盖。
        private const string OFFICIAL_DLL_URL        = "https://raw.githubusercontent.com/NVIDIA/DLSS/v310.9.16/lib/Windows_x86_64/rel/nvngx_dlssg.dll";
        private const string OFFICIAL_DLL_SHA256     = "8D59D49B36410DD6B62FEF2503A5871D347415BD85D943FA0848563A95DD50C7";
        private const long   MAX_IMPORT_BYTES        = 64L * 1024 * 1024;
        private const ulong  MIN_OTA_PACKED_VERSION  = (310UL << 16) | (9UL << 8);
        private const string HTTP_CLIENT_NAME        = "OmniToolbox.FrameOptimization.DLSSG";

        private static readonly string[] RequiredExports =
        [
            "NVSDK_NGX_D3D12_CreateFeature",
            "NVSDK_NGX_D3D12_EvaluateFeature",
            "NVSDK_NGX_D3D12_PopulateParameters_Impl"
        ];

        private readonly string cachedDLLPath;
        private volatile bool   autoPrepareAttempted;
        private volatile bool   isSeeding;

        public bool IsPreparing => isSeeding || IsDownloading;

        public DLSSGRuntimeStore() : base("DLSSG", OFFICIAL_DLL_BYTES) =>
            cachedDLLPath = Path.Combine(CacheDirectoryPath, DLL_NAME);

        public bool TryResolveDLLPath(out string path)
        {
            if (File.Exists(cachedDLLPath))
            {
                path = cachedDLLPath;
                return true;
            }

            path = string.Empty;
            return false;
        }

        public void EnsureAutoPrepareStarted
        (
            FeatureLifetime lifetime,
            Action          onCompleted
        )
        {
            if (autoPrepareAttempted || IsPreparing || TryResolveDLLPath(out _))
            {
                return;
            }

            autoPrepareAttempted = true;
            isSeeding            = true;
            var task = Task.Run(() =>
            {
                try
                {
                    if (TrySeedFromLocalOta())
                    {
                        ClearError();
                        onCompleted();
                        return;
                    }

                    if (!lifetime.IsStopping)
                    {
                        StartDownload(lifetime, onCompleted);
                    }
                }
                finally
                {
                    isSeeding = false;
                }
            });
            lifetime.Track(task);
        }

        public void StartDownload
        (
            FeatureLifetime lifetime,
            Action          onCompleted
        ) => BeginDownload(
            lifetime,
            OFFICIAL_DLL_BYTES,
            "[FrameOptimization] Failed to download NVIDIA DLSS Frame Generation runtime.",
            DownloadOfficialAsync,
            onCompleted);

        public bool ImportLocalDLL
        (
            string     sourcePath,
            out string error
        )
        {
            if (!TryValidateSourceFile(sourcePath, out error))
            {
                return false;
            }

            try
            {
                var info = new FileInfo(sourcePath);
                if (info.Length <= 0L || info.Length > MAX_IMPORT_BYTES)
                {
                    error = "File size out of valid range.";
                    return false;
                }

                var data = File.ReadAllBytes(sourcePath);
                if (!ValidateDLSSG2PE(data, out error))
                {
                    return false;
                }

                PEBinaryValidator.WriteAtomically(cachedDLLPath, data);
                ClearError();
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        internal static bool ValidateDLSSG2PE
        (
            ReadOnlySpan<byte> peBytes,
            out string         error
        )
        {
            if (!PEBinaryValidator.Validate64BitDLL(peBytes, RequiredExports, out error))
            {
                return false;
            }

            if (peBytes.IndexOf("DLSSG.MultiFrameCountMax"u8) < 0)
            {
                error = "Expected DLSS Multi Frame Generation (dlssg2) runtime.";
                return false;
            }

            return true;
        }

        private bool TrySeedFromLocalOta()
        {
            try
            {
                if (!NvNgxD3D12Runtime.TryResolveHighestOtaDLSSGFile(out var otaPath, out var otaPacked) ||
                    otaPacked < MIN_OTA_PACKED_VERSION)
                {
                    return false;
                }

                var info = new FileInfo(otaPath);
                if (info.Length <= 0L || info.Length > MAX_IMPORT_BYTES)
                {
                    return false;
                }

                var data = File.ReadAllBytes(otaPath);
                if (!ValidateDLSSG2PE(data, out _))
                {
                    return false;
                }

                PEBinaryValidator.WriteAtomically(cachedDLLPath, data);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private async Task DownloadOfficialAsync(CancellationToken cancellationToken)
        {
            var client = CreateHTTPClient(HTTP_CLIENT_NAME, TimeSpan.FromMinutes(3));
            var data = await DownloadExactFileAsync(
                client,
                OFFICIAL_DLL_URL,
                DLL_NAME,
                OFFICIAL_DLL_BYTES,
                0L,
                OFFICIAL_DLL_BYTES,
                cancellationToken,
                $"{DLL_NAME} download exceeded expected size.").ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            var actualSHA = Convert.ToHexString(SHA256.HashData(data));
            if (!string.Equals(actualSHA, OFFICIAL_DLL_SHA256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"{DLL_NAME} SHA-256 verification failed.");
            }

            if (!ValidateDLSSG2PE(data, out var peError))
            {
                throw new InvalidDataException(peError);
            }

            PEBinaryValidator.WriteAtomically(cachedDLLPath, data);
        }
    }

    internal sealed class DLSS5RuntimeStore : RuntimeDLLPackageStore
    {
        public const string DLL_NAME                   = "nvngx_dlssnr.dll";
        public const string COMMUNITY_MIRROR_PAGE_URL  = "https://github.com/RankFTW/rhi-repo/releases/tag/dlssnr-310.9.16-nvidia";
        public const long   COMMUNITY_ZIP_BYTES        = 184_678_049L;

        // 非官方第三方社区镜像（RankFTW/rhi-repo，供 DLSS5-Autopilot 使用）：锁定压缩包与解包后原版签名 DLL（310.9.16.0，RTX 50）双 SHA-256。
        private const string COMMUNITY_MIRROR_ZIP_URL  = "https://github.com/RankFTW/rhi-repo/releases/download/dlssnr-310.9.16-nvidia/nvngx_dlssnr_310.9.16-nvidia.zip";
        private const string COMMUNITY_ZIP_SHA256      = "5277355F0578D36F2A25413D8C7FF4C6F9966CEA5BAD714305F23B20173E09F6";
        private const long   COMMUNITY_DLL_BYTES       = 266_424_944L;
        private const string COMMUNITY_DLL_SHA256      = "2BC19BC09A7B89DD44F73E2AC0108FCC586E2154BDD0830F242F4F040E28789F";
        private const long   MAX_IMPORT_BYTES          = 512L * 1024 * 1024;
        private const string HTTP_CLIENT_NAME          = "OmniToolbox.FrameOptimization.DLSS5";

        private static readonly string[] RequiredExports =
        [
            "NVSDK_NGX_D3D12_CreateFeature",
            "NVSDK_NGX_D3D12_EvaluateFeature"
        ];

        private readonly string cachedDLLPath;

        public string CacheDirectory => CacheDirectoryPath;

        public DLSS5RuntimeStore() : base("DLSS5", COMMUNITY_ZIP_BYTES) =>
            cachedDLLPath = Path.Combine(CacheDirectoryPath, DLL_NAME);

        public bool TryResolveDLLPath(out string path) =>
            TryResolveSingleFile(DLL_NAME, out path, NvNgxD3D12Runtime.GetDriverNGXDirectory());

        public string ReadInstalledVersion() =>
            TryResolveDLLPath(out var path)
                ? PEBinaryValidator.ReadFileVersion(path)
                : string.Empty;

        public void StartDownload
        (
            FeatureLifetime lifetime,
            Action          onCompleted
        ) => BeginDownload(
            lifetime,
            COMMUNITY_ZIP_BYTES,
            "[FrameOptimization] Failed to download nvngx_dlssnr.dll from community mirror.",
            DownloadCommunityMirrorAsync,
            onCompleted);

        public bool ImportLocalDLL
        (
            string     sourcePath,
            out string error
        )
        {
            if (!TryValidateSourceFile(sourcePath, out error))
            {
                return false;
            }

            try
            {
                if (!ImportLargeFile(sourcePath, CacheDirectoryPath, cachedDLLPath, MAX_IMPORT_BYTES, RequiredExports, out error))
                {
                    return false;
                }

                ClearError();
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        private async Task DownloadCommunityMirrorAsync(CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(CacheDirectoryPath);
            var tempZip = Path.Combine(CacheDirectoryPath, $"dlssnr.{Guid.NewGuid():N}.zip.tmp");
            var tempDLL = $"{cachedDLLPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var client = CreateHTTPClient(HTTP_CLIENT_NAME, TimeSpan.FromMinutes(15));

                using var response = await client.GetAsync(COMMUNITY_MIRROR_ZIP_URL, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && contentLength.Value != COMMUNITY_ZIP_BYTES)
                {
                    throw new InvalidDataException($"Unexpected archive size ({contentLength.Value} bytes, expected {COMMUNITY_ZIP_BYTES}).");
                }

                using var zipHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var netStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var zipStream = File.Create(tempZip))
                {
                    var buffer = new byte[64 * 1024];
                    long written = 0L;
                    int bytesRead;
                    while ((bytesRead = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        written += bytesRead;
                        if (written > COMMUNITY_ZIP_BYTES)
                        {
                            throw new InvalidDataException("Community archive download exceeded expected size.");
                        }

                        zipHash.AppendData(buffer, 0, bytesRead);
                        await zipStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                        ReportProgress(written, Math.Clamp((float)written / COMMUNITY_ZIP_BYTES * 0.90f, 0f, 0.90f));
                    }

                    if (written != COMMUNITY_ZIP_BYTES)
                    {
                        throw new InvalidDataException($"Community archive truncated ({written}/{COMMUNITY_ZIP_BYTES} bytes).");
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                var actualZipSHA = Convert.ToHexString(zipHash.GetHashAndReset());
                if (!string.Equals(actualZipSHA, COMMUNITY_ZIP_SHA256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Community archive SHA-256 verification failed.");
                }

                using (var archive = ZipFile.OpenRead(tempZip))
                {
                    ZipArchiveEntry? targetEntry = null;
                    foreach (var entry in archive.Entries)
                    {
                        if (string.Equals(Path.GetFileName(entry.FullName), DLL_NAME, StringComparison.OrdinalIgnoreCase))
                        {
                            targetEntry = entry;
                            break;
                        }
                    }

                    if (targetEntry is null)
                    {
                        throw new InvalidDataException($"Archive does not contain {DLL_NAME}.");
                    }

                    using var dllHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using var entryStream = targetEntry.Open();
                    await using (var outStream = File.Create(tempDLL))
                    {
                        var buffer = new byte[64 * 1024];
                        long extracted = 0L;
                        int bytesRead;
                        while ((bytesRead = await entryStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            extracted += bytesRead;
                            if (extracted > COMMUNITY_DLL_BYTES)
                            {
                                throw new InvalidDataException($"{DLL_NAME} exceeded expected size.");
                            }

                            dllHash.AppendData(buffer, 0, bytesRead);
                            await outStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                            ReportProgressFraction(0.90f + Math.Clamp((float)extracted / COMMUNITY_DLL_BYTES * 0.10f, 0f, 0.10f));
                        }

                        if (extracted != COMMUNITY_DLL_BYTES)
                        {
                            throw new InvalidDataException($"{DLL_NAME} truncated ({extracted}/{COMMUNITY_DLL_BYTES} bytes).");
                        }
                    }

                    var actualDLLSHA = Convert.ToHexString(dllHash.GetHashAndReset());
                    if (!string.Equals(actualDLLSHA, COMMUNITY_DLL_SHA256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"{DLL_NAME} SHA-256 verification failed.");
                    }
                }

                if (!PEBinaryValidator.Validate64BitDLLFile(tempDLL, RequiredExports, out var peError))
                {
                    throw new InvalidDataException(peError);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempDLL, cachedDLLPath, overwrite: true);
            }
            finally
            {
                TryDeleteQuietly(tempZip);
                TryDeleteQuietly(tempDLL);
            }
        }
    }

    // 按 MSVC x64 C++ 虚表重载逆序（nvsdk_ngx_params.h）直接调用 _nvngx.dll 返回的 NVSDK_NGX_Parameter 虚表槽。
    internal static unsafe class NvNgxParameterProxy
    {
        private const int SLOT_SET_VOID_PTR  = 0;
        private const int SLOT_SET_D3D12_RES = 1;
        private const int SLOT_SET_D3D11_RES = 2;
        private const int SLOT_SET_INT       = 3;
        private const int SLOT_SET_UINT      = 4;
        private const int SLOT_SET_FLOAT     = 6;
        private const int SLOT_SET_ULONG     = 7;
        private const int SLOT_GET_VOID_PTR  = 8;
        private const int SLOT_GET_INT       = 11;
        private const int SLOT_GET_UINT      = 12;
        private const int SLOT_GET_FLOAT     = 14;

        public static void SetVoidPointer
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            void*              value
        )
        {
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, void*, void>)vtable[SLOT_SET_VOID_PTR];
            fixed (byte* namePtr = nameUtf8Null)
            {
                fn(paramObj, namePtr, value);
            }
        }

        public static void SetD3D12Resource
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            ID3D12Resource*    resource
        )
        {
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, ID3D12Resource*, void>)vtable[SLOT_SET_D3D12_RES];
            fixed (byte* namePtr = nameUtf8Null)
            {
                fn(paramObj, namePtr, resource);
            }
        }

        public static void SetD3D11Resource
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            ID3D11Resource*    resource
        )
        {
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, ID3D11Resource*, void>)vtable[SLOT_SET_D3D11_RES];
            fixed (byte* namePtr = nameUtf8Null)
            {
                fn(paramObj, namePtr, resource);
            }
        }

        public static void SetInt
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            int                value
        )
        {
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, int, void>)vtable[SLOT_SET_INT];
            fixed (byte* namePtr = nameUtf8Null)
            {
                fn(paramObj, namePtr, value);
            }
        }

        public static void SetUInt
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            uint               value
        )
        {
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, uint, void>)vtable[SLOT_SET_UINT];
            fixed (byte* namePtr = nameUtf8Null)
            {
                fn(paramObj, namePtr, value);
            }
        }

        public static void SetFloat
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            float              value
        )
        {
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, float, void>)vtable[SLOT_SET_FLOAT];
            fixed (byte* namePtr = nameUtf8Null)
            {
                fn(paramObj, namePtr, value);
            }
        }

        public static void SetULong
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            ulong              value
        )
        {
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, ulong, void>)vtable[SLOT_SET_ULONG];
            fixed (byte* namePtr = nameUtf8Null)
            {
                fn(paramObj, namePtr, value);
            }
        }

        public static uint GetVoidPointer
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            out void*          value
        )
        {
            void* local = null;
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, void**, uint>)vtable[SLOT_GET_VOID_PTR];
            uint result;
            fixed (byte* namePtr = nameUtf8Null)
            {
                result = fn(paramObj, namePtr, &local);
            }

            value = local;
            return result;
        }

        public static uint GetInt
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            out int            value
        )
        {
            int local = 0;
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, int*, uint>)vtable[SLOT_GET_INT];
            uint result;
            fixed (byte* namePtr = nameUtf8Null)
            {
                result = fn(paramObj, namePtr, &local);
            }

            value = local;
            return result;
        }

        public static uint GetUInt
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            out uint           value
        )
        {
            uint local = 0U;
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, uint*, uint>)vtable[SLOT_GET_UINT];
            uint result;
            fixed (byte* namePtr = nameUtf8Null)
            {
                result = fn(paramObj, namePtr, &local);
            }

            value = local;
            return result;
        }

        public static uint GetFloat
        (
            nint               paramObj,
            ReadOnlySpan<byte> nameUtf8Null,
            out float          value
        )
        {
            float local = 0f;
            var vtable = *(nint**)paramObj;
            var fn = (delegate* unmanaged[Cdecl]<nint, byte*, float*, uint>)vtable[SLOT_GET_FLOAT];
            uint result;
            fixed (byte* namePtr = nameUtf8Null)
            {
                result = fn(paramObj, namePtr, &local);
            }

            value = local;
            return result;
        }
    }

    internal sealed unsafe class NvNgxD3D12Runtime
    {
        public const uint RESULT_SUCCESS             = 0x00000001U;
        public const uint RESULT_FAIL_MASK           = 0xFFF00000U;
        public const uint RESULT_FAIL_BASE           = 0xBAD00000U;
        public const uint FEATURE_SUPER_SAMPLING     = 1U;
        public const uint FEATURE_FRAME_GENERATION   = 11U;
        public const uint FEATURE_NEURAL_RENDERING   = 18U;
        public const uint SDK_VERSION_API            = 0x00000015U;

        internal const ulong  NGX_FALLBACK_APP_ID      = 0x24480451UL;
        internal const uint   NGX_ENGINE_TYPE_CUSTOM   = 0U;
        internal const string NGX_PROJECT_ID           = "a0f57b54-1daf-4934-90ae-c4035c19df04";
        internal const string NGX_ENGINE_VERSION       = "1.0";

        [StructLayout(LayoutKind.Sequential)]
        internal struct PathListInfo
        {
            public char** Path;
            public uint   Length;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct LoggingInfo
        {
            public nint LoggingCallback;
            public uint MinimumLoggingLevel;
            public byte DisableOtherLoggingSinks;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct FeatureCommonInfo
        {
            public PathListInfo PathListInfo;
            public nint         InternalData;
            public LoggingInfo  LoggingInfo;
        }

        private const int    CC_CDECL                 = 1;
        internal const ushort VT_UI4                  = 19;
        internal const ushort VT_UI8                  = 21;

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct NativeVariant
        {
            [FieldOffset(0)] public ushort VariantType;
            [FieldOffset(8)] public ulong  UInt64Value;
            [FieldOffset(8)] public uint   UInt32Value;
        }

        [DllImport("oleaut32.dll", ExactSpelling = true)]
        private static extern int DispCallFunc
        (
            nint            pvInstance,
            nuint           oVft,
            int             cc,
            ushort          vtReturn,
            uint            cActuals,
            ushort*         prgvt,
            NativeVariant** prgpvarg,
            NativeVariant*  pvargResult
        );

        private sealed class DeviceSession
        {
            public int RefCount;
        }

        private static readonly object                          Gate     = new();
        private static readonly Dictionary<nint, DeviceSession> Sessions = [];
        private static NvNgxD3D12Runtime?                       instance;

        private readonly nint                                                                            initExtPtr;
        private readonly nint                                                                            initProjectIDPtr;
        // _nvngx.dll 直导 Shutdown1 为双参 (ID3D12Device*, uint* outRemainingDevices)，与静态库单参包装不同。
        private readonly delegate* unmanaged[Cdecl]<ID3D12Device*, uint*, uint>                          shutdown1;
        public  readonly delegate* unmanaged[Cdecl]<nint*, uint>                                         GetCapabilityParameters;
        public  readonly delegate* unmanaged[Cdecl]<nint*, uint>                                         AllocateParameters;
        public  readonly delegate* unmanaged[Cdecl]<nint, uint>                                          DestroyParameters;
        public  readonly delegate* unmanaged[Cdecl]<ID3D12GraphicsCommandList*, uint, nint, nint*, uint> CreateFeature;
        public  readonly delegate* unmanaged[Cdecl]<ID3D12GraphicsCommandList*, nint, nint, nint, uint>  EvaluateFeature;
        public  readonly delegate* unmanaged[Cdecl]<nint, uint>                                          ReleaseFeature;

        private NvNgxD3D12Runtime(nint module)
        {
            initExtPtr              = NativeLibrary.GetExport(module, "NVSDK_NGX_D3D12_Init_Ext");
            initProjectIDPtr        = NativeLibrary.TryGetExport(module, "NVSDK_NGX_D3D12_Init_ProjectID", out var proj) ? proj : nint.Zero;
            shutdown1               = (delegate* unmanaged[Cdecl]<ID3D12Device*, uint*, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D12_Shutdown1");
            GetCapabilityParameters = (delegate* unmanaged[Cdecl]<nint*, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D12_GetCapabilityParameters");
            AllocateParameters      = (delegate* unmanaged[Cdecl]<nint*, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D12_AllocateParameters");
            DestroyParameters       = (delegate* unmanaged[Cdecl]<nint, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D12_DestroyParameters");
            CreateFeature           = (delegate* unmanaged[Cdecl]<ID3D12GraphicsCommandList*, uint, nint, nint*, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D12_CreateFeature");
            EvaluateFeature         = (delegate* unmanaged[Cdecl]<ID3D12GraphicsCommandList*, nint, nint, nint, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D12_EvaluateFeature");
            ReleaseFeature          = (delegate* unmanaged[Cdecl]<nint, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D12_ReleaseFeature");
        }

        public static bool IsSuccess(uint result) =>
            (result & RESULT_FAIL_MASK) != RESULT_FAIL_BASE;

        public static string FormatResult(uint result) => result switch
        {
            0x00000001U => "Success",
            0xBAD00001U => "FAIL_FeatureNotSupported (0xBAD00001)",
            0xBAD00002U => "FAIL_PlatformError (0xBAD00002)",
            0xBAD00003U => "FAIL_FeatureAlreadyExists (0xBAD00003)",
            0xBAD00004U => "FAIL_FeatureNotFound (0xBAD00004)",
            0xBAD00005U => "FAIL_InvalidParameter (0xBAD00005)",
            0xBAD00006U => "FAIL_ScratchBufferTooSmall (0xBAD00006)",
            0xBAD00007U => "FAIL_NotInitialized (0xBAD00007)",
            0xBAD00008U => "FAIL_UnsupportedInputFormat (0xBAD00008)",
            0xBAD00009U => "FAIL_RWFlagMissing (0xBAD00009)",
            0xBAD0000AU => "FAIL_MissingInput (0xBAD0000A)",
            0xBAD0000BU => "FAIL_UnableToInitializeFeature (0xBAD0000B)",
            0xBAD0000CU => "FAIL_OutOfDate (0xBAD0000C)",
            0xBAD0000DU => "FAIL_OutOfGPUMemory (0xBAD0000D)",
            0xBAD0000EU => "FAIL_UnsupportedFormat (0xBAD0000E)",
            0xBAD0000FU => "FAIL_UnableToWriteToAppDataPath (0xBAD0000F)",
            0xBAD00010U => "FAIL_UnsupportedParameter (0xBAD00010)",
            0xBAD00011U => "FAIL_Denied (0xBAD00011)",
            0xBAD00012U => "FAIL_NotImplemented (0xBAD00012)",
            _           => $"0x{result:X8}"
        };

        public static NvNgxD3D12Runtime Load()
        {
            lock (Gate)
            {
                if (instance is not null)
                {
                    return instance;
                }

                var dllPath = ResolveDriverNGXCorePath();
                if (string.IsNullOrEmpty(dllPath))
                {
                    throw new FileNotFoundException("NVIDIA NGX driver core (_nvngx.dll) not found.");
                }

                var handle = NativeLibrary.Load(dllPath);
                instance = new(handle);
                return instance;
            }
        }

        public void AcquireSession
        (
            ID3D12Device*             device12,
            IReadOnlyList<string>     searchDirectories
        )
        {
            lock (Gate)
            {
                var key = (nint)device12;
                if (Sessions.TryGetValue(key, out var existing))
                {
                    existing.RefCount++;
                    return;
                }

                var moduleRoot = OmniStoragePaths.GetTreeHouseModuleDirectory(
                    DalamudServices.PluginInterface.GetPluginConfigDirectory(),
                    nameof(FrameOptimization));
                var dataDir = Path.Combine(moduleRoot, "NGXData");
                var dlssgDir = Path.Combine(moduleRoot, "DLSSG");
                var dlss5Dir = Path.Combine(moduleRoot, "DLSS5");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(dlssgDir);
                Directory.CreateDirectory(dlss5Dir);

                // 同一适配器下 D3D12CreateDevice 返回单例 ID3D12Device；首次建会话即纳入 DLSSG、游戏目录、DLSS5 缓存与驱动 NGX 目录。
                // DLSSG 缓存目录仅放 nvngx_dlssg.dll 且置于首项，使 _nvngx.dll 优先加载 dlssg2 而非驱动回退版 310.2.1，且不影响 dlss / dlssnr 解析。
                var validDirs = new List<string>(searchDirectories.Count + 4);
                static void AddIfExists(List<string> target, string dir)
                {
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) &&
                        !target.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    {
                        target.Add(dir);
                    }
                }

                AddIfExists(validDirs, dlssgDir);
                foreach (var dir in searchDirectories)
                {
                    AddIfExists(validDirs, dir);
                }

                AddIfExists(validDirs, PEBinaryValidator.TryGetGameDirectory());
                AddIfExists(validDirs, dlss5Dir);
                AddIfExists(validDirs, DriverNGXDirectory);

                var allocatedStrings = new nint[validDirs.Count];
                nint pathArrayPtr = nint.Zero;
                try
                {
                    if (validDirs.Count > 0)
                    {
                        pathArrayPtr = Marshal.AllocHGlobal(validDirs.Count * sizeof(nint));
                        var ptrs = (nint*)pathArrayPtr;
                        for (var index = 0; index < validDirs.Count; index++)
                        {
                            allocatedStrings[index] = Marshal.StringToHGlobalUni(validDirs[index]);
                            ptrs[index]             = allocatedStrings[index];
                        }
                    }

                    var commonInfo = new FeatureCommonInfo
                    {
                        PathListInfo = new()
                        {
                            Path   = (char**)pathArrayPtr,
                            Length = (uint)validDirs.Count
                        },
                        InternalData = nint.Zero,
                        LoggingInfo  = new()
                        {
                            LoggingCallback          = nint.Zero,
                            MinimumLoggingLevel      = 0U,
                            DisableOtherLoggingSinks = 0
                        }
                    };

                    uint result;
                    fixed (char* dataPtr = dataDir)
                    {
                        if (initProjectIDPtr != nint.Zero)
                        {
                            var projBytes = Encoding.ASCII.GetBytes(NGX_PROJECT_ID + "\0");
                            var verBytes = Encoding.ASCII.GetBytes(NGX_ENGINE_VERSION + "\0");
                            fixed (byte* projPtr = projBytes)
                            fixed (byte* verPtr = verBytes)
                            {
                                result = InvokeInitViaPEFrame(
                                    initProjectIDPtr,
                                    [VT_UI8, VT_UI4, VT_UI8, VT_UI8, VT_UI8, VT_UI4, VT_UI8],
                                    [(ulong)projPtr, NGX_ENGINE_TYPE_CUSTOM, (ulong)verPtr, (ulong)dataPtr, (ulong)device12, SDK_VERSION_API, (ulong)&commonInfo]);
                            }
                        }
                        else
                        {
                            result = RESULT_FAIL_BASE;
                        }

                        if (!IsSuccess(result))
                        {
                            result = InvokeInitViaPEFrame(
                                initExtPtr,
                                [VT_UI8, VT_UI8, VT_UI8, VT_UI4, VT_UI8],
                                [NGX_FALLBACK_APP_ID, (ulong)dataPtr, (ulong)device12, SDK_VERSION_API, (ulong)&commonInfo]);
                        }
                    }

                    if (!IsSuccess(result))
                    {
                        throw new InvalidOperationException($"NVSDK_NGX_D3D12_Init failed: {FormatResult(result)}");
                    }

                    Sessions[key] = new() { RefCount = 1 };
                }
                finally
                {
                    foreach (var strPtr in allocatedStrings)
                    {
                        if (strPtr != nint.Zero)
                        {
                            Marshal.FreeHGlobal(strPtr);
                        }
                    }

                    if (pathArrayPtr != nint.Zero)
                    {
                        Marshal.FreeHGlobal(pathArrayPtr);
                    }
                }
            }
        }

        public void ReleaseSession(ID3D12Device* device12)
        {
            lock (Gate)
            {
                var key = (nint)device12;
                if (!Sessions.TryGetValue(key, out var session))
                {
                    return;
                }

                if (--session.RefCount > 0)
                {
                    return;
                }

                Sessions.Remove(key);
                // 仅按当前桥接 ID3D12Device 实例调用 Shutdown1，绝不触碰游戏原生 D3D11 NGX 会话。
                uint remainingDevices = 0U;
                _ = shutdown1(device12, &remainingDevices);
            }
        }

        // _nvngx.dll 的 Init 导出会用 _ReturnAddress() 调 GetModuleHandleExW 获取调用方目录，
        // 若直接从托管 JIT 帧调用则解析为空并在内部 wcslen 空指针崩溃；经 oleaut32.dll!DispCallFunc 转调以提供合法 PE 返回地址。
        internal static uint InvokeInitViaPEFrame
        (
            nint                 functionPointer,
            ReadOnlySpan<ushort> argTypes,
            ReadOnlySpan<ulong>  argValues
        )
        {
            var count = argTypes.Length;
            var vtArray = stackalloc ushort[count];
            var variants = stackalloc NativeVariant[count];
            var variantPtrs = stackalloc NativeVariant*[count];
            for (var index = 0; index < count; index++)
            {
                vtArray[index]     = argTypes[index];
                variants[index]    = new() { VariantType = argTypes[index], UInt64Value = argValues[index] };
                variantPtrs[index] = &variants[index];
            }

            var returnValue = default(NativeVariant);
            var hr = DispCallFunc(nint.Zero, (nuint)functionPointer, CC_CDECL, VT_UI4, (uint)count, vtArray, variantPtrs, &returnValue);
            return hr < 0 ? RESULT_FAIL_BASE : returnValue.UInt32Value;
        }

        private static readonly string DriverNGXDirectory  = ResolveDriverNGXDirectory();
        private static readonly bool   DriverNGXCorePresent = !string.IsNullOrEmpty(ResolveDriverNGXCorePath());
        private static readonly bool   DriverDLSSGPresent  = ProbeDriverDLSSGPresent();

        public static string GetDriverNGXDirectory() => DriverNGXDirectory;

        public static bool HasDriverDLSSG(bool hasCachedRuntime = false) =>
            DriverDLSSGPresent || (hasCachedRuntime && DriverNGXCorePresent);

        internal static string DecodePackedVersion(ulong packed)
        {
            var major = (packed >> 16) & 0xFFFFUL;
            var minor = (packed >> 8) & 0xFFUL;
            var patch = packed & 0xFFUL;
            return major > 0UL ? $"{major}.{minor}.{patch}" : string.Empty;
        }

        public static string ResolveDLSSGVersion()
        {
            var loadedVersion = ResolveLoadedDLSSGVersion();
            if (loadedVersion.Length > 0)
            {
                return loadedVersion;
            }

            if (!string.IsNullOrEmpty(DriverNGXDirectory))
            {
                var driverDLL = Path.Combine(DriverNGXDirectory, DLSSGRuntimeStore.DLL_NAME);
                var version = PEBinaryValidator.ReadFileVersion(driverDLL);
                if (version.Length > 0)
                {
                    return version;
                }
            }

            return string.Empty;
        }

        private static string ResolveLoadedDLSSGVersion()
        {
            try
            {
                var process = GetCurrentProcess();
                const int initialCapacity = 1024;
                const int maxModules = 4096;
                var modules = new nint[initialCapacity];
                uint bytesNeeded = 0U;
                bool ok;
                fixed (nint* ptr = modules)
                {
                    ok = K32EnumProcessModules(process, ptr, (uint)(modules.Length * sizeof(nint)), &bytesNeeded);
                }

                if (!ok || bytesNeeded == 0U)
                {
                    return string.Empty;
                }

                var count = (int)Math.Min(bytesNeeded / (uint)sizeof(nint), maxModules);
                if (count > modules.Length)
                {
                    modules = new nint[count];
                    fixed (nint* ptr = modules)
                    {
                        if (!K32EnumProcessModules(process, ptr, (uint)(modules.Length * sizeof(nint)), &bytesNeeded))
                        {
                            return string.Empty;
                        }
                    }

                    count = (int)Math.Min(bytesNeeded / (uint)sizeof(nint), modules.Length);
                }

                var pathBuf = stackalloc char[1024];
                for (var index = 0; index < count; index++)
                {
                    var len = GetModuleFileNameW(modules[index], pathBuf, 1024U);
                    if (len == 0U || len >= 1024U)
                    {
                        continue;
                    }

                    var span = new ReadOnlySpan<char>(pathBuf, (int)len);
                    var isNamedDLL = span.EndsWith("\\nvngx_dlssg.dll", StringComparison.OrdinalIgnoreCase);
                    var isOtaDLSSG = !isNamedDLL && span.Contains("\\models\\dlssg\\", StringComparison.OrdinalIgnoreCase);
                    if (!isNamedDLL && !isOtaDLSSG)
                    {
                        continue;
                    }

                    var fullPath = new string(span);
                    var version = PEBinaryValidator.ReadFileVersion(fullPath);
                    if (version.Length > 0)
                    {
                        return version;
                    }

                    if (isOtaDLSSG)
                    {
                        var filesDir = Path.GetDirectoryName(fullPath);
                        var versionDir = !string.IsNullOrEmpty(filesDir) ? Path.GetDirectoryName(filesDir) : null;
                        if (!string.IsNullOrEmpty(versionDir) &&
                            ulong.TryParse(Path.GetFileName(versionDir), out var packed))
                        {
                            var decoded = DecodePackedVersion(packed);
                            if (decoded.Length > 0)
                            {
                                return decoded;
                            }
                        }
                    }
                }
            }
            catch
            {
                // 进程模块枚举受限时回退至驱动文件版本读取。
            }

            return string.Empty;
        }

        private static bool ProbeDriverDLSSGPresent()
        {
            if (!DriverNGXCorePresent)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(DriverNGXDirectory) &&
                File.Exists(Path.Combine(DriverNGXDirectory, DLSSGRuntimeStore.DLL_NAME)))
            {
                return true;
            }

            return TryResolveHighestOtaDLSSGFile(out _, out _);
        }

        internal static bool TryResolveHighestOtaDLSSGFile
        (
            out string filePath,
            out ulong  packedVersion
        )
        {
            filePath      = string.Empty;
            packedVersion = 0UL;
            try
            {
                var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (string.IsNullOrEmpty(programData))
                {
                    return false;
                }

                var versionsRoot = Path.Combine(programData, "NVIDIA", "NGX", "models", "dlssg", "versions");
                if (!Directory.Exists(versionsRoot))
                {
                    return false;
                }

                foreach (var dir in Directory.EnumerateDirectories(versionsRoot))
                {
                    if (!ulong.TryParse(Path.GetFileName(dir), out var packed) || packed <= packedVersion)
                    {
                        continue;
                    }

                    var filesDir = Path.Combine(dir, "files");
                    if (!Directory.Exists(filesDir))
                    {
                        continue;
                    }

                    string? candidate = null;
                    foreach (var file in Directory.EnumerateFiles(filesDir))
                    {
                        if (string.Equals(Path.GetExtension(file), ".bin", StringComparison.OrdinalIgnoreCase))
                        {
                            candidate = file;
                            break;
                        }

                        candidate ??= file;
                    }

                    if (!string.IsNullOrEmpty(candidate))
                    {
                        packedVersion = packed;
                        filePath      = candidate;
                    }
                }

                return packedVersion > 0UL && filePath.Length > 0;
            }
            catch
            {
                filePath      = string.Empty;
                packedVersion = 0UL;
                return false;
            }
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern nint GetCurrentProcess();

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool K32EnumProcessModules
        (
            nint  hProcess,
            nint* lphModule,
            uint  cb,
            uint* lpcbNeeded
        );

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint GetModuleFileNameW
        (
            nint  hModule,
            char* lpFilename,
            uint  nSize
        );

        private static string ResolveDriverNGXDirectory()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm\NGXCore");
                if (key?.GetValue("NGXPath") is string ngxDir && !string.IsNullOrWhiteSpace(ngxDir))
                {
                    return ngxDir;
                }
            }
            catch
            {
                // 注册表读取受限时忽略驱动目录自动发现。
            }

            return string.Empty;
        }

        internal static string ResolveDriverNGXCorePath()
        {
            if (!string.IsNullOrEmpty(DriverNGXDirectory))
            {
                var candidate = Path.Combine(DriverNGXDirectory, "_nvngx.dll");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            var systemCandidate = Path.Combine(Environment.SystemDirectory, "_nvngx.dll");
            return File.Exists(systemCandidate) ? systemCandidate : string.Empty;
        }
    }

    internal sealed unsafe class DlssD3D12Backend : ID3D12UpscaleBackend
    {
        private const int FLAG_MV_LOW_RES      = 1 << 1;
        private const int FLAG_DEPTH_INVERTED  = 1 << 3;
        private const D3D12_RESOURCE_STATES NGX_INPUT_STATE =
            D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE | D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;

        private readonly NvNgxD3D12Runtime  runtime;
        private readonly D3D12InteropBridge bridge;
        private bool                        sessionAcquired;
        private nint                        evalParams;
        private nint                        featureHandle;

        public string ActiveLabel { get; }

        public bool SupportsBuiltInSharpening => false;

        public bool OldDriverWarning => false;

        public DlssD3D12Backend
        (
            D3D12InteropBridge    bridge,
            IReadOnlyList<string> searchDirectories,
            uint                  maxRenderWidth,
            uint                  maxRenderHeight,
            uint                  upscaleWidth,
            uint                  upscaleHeight,
            in EffectiveProfile   profile,
            string                dlssFileVersion
        )
        {
            this.bridge = bridge;
            runtime     = NvNgxD3D12Runtime.Load();

            try
            {
                runtime.AcquireSession(bridge.Device12, searchDirectories);
                sessionAcquired = true;

                nint capParams = nint.Zero;
                var capResult = runtime.GetCapabilityParameters(&capParams);
                if (!NvNgxD3D12Runtime.IsSuccess(capResult) || capParams == nint.Zero)
                {
                    throw new InvalidOperationException($"NVSDK_NGX_D3D12_GetCapabilityParameters failed: {NvNgxD3D12Runtime.FormatResult(capResult)}");
                }

                try
                {
                    var availRes = NvNgxParameterProxy.GetInt(capParams, "SuperSampling.Available\0"u8, out var available);
                    if (!NvNgxD3D12Runtime.IsSuccess(availRes) || available == 0)
                    {
                        throw new InvalidOperationException("NVIDIA DLSS SuperSampling is unavailable on D3D12 device.");
                    }
                }
                finally
                {
                    _ = runtime.DestroyParameters(capParams);
                }

                nint allocated = nint.Zero;
                var allocResult = runtime.AllocateParameters(&allocated);
                if (!NvNgxD3D12Runtime.IsSuccess(allocResult) || allocated == nint.Zero)
                {
                    throw new InvalidOperationException($"NVSDK_NGX_D3D12_AllocateParameters failed: {NvNgxD3D12Runtime.FormatResult(allocResult)}");
                }

                evalParams = allocated;

                NvNgxParameterProxy.SetUInt(evalParams, "CreationNodeMask\0"u8, 1U);
                NvNgxParameterProxy.SetUInt(evalParams, "VisibilityNodeMask\0"u8, 1U);
                NvNgxParameterProxy.SetUInt(evalParams, "Width\0"u8, maxRenderWidth);
                NvNgxParameterProxy.SetUInt(evalParams, "Height\0"u8, maxRenderHeight);
                NvNgxParameterProxy.SetUInt(evalParams, "OutWidth\0"u8, upscaleWidth);
                NvNgxParameterProxy.SetUInt(evalParams, "OutHeight\0"u8, upscaleHeight);
                NvNgxParameterProxy.SetInt(evalParams, "PerfQualityValue\0"u8, ResolveNgxPerfQuality(profile.Mode, profile.CustomScale));
                NvNgxParameterProxy.SetInt(evalParams, "DLSS.Feature.Create.Flags\0"u8, FLAG_MV_LOW_RES | FLAG_DEPTH_INVERTED);
                NvNgxParameterProxy.SetInt(evalParams, "DLSS.Enable.Output.Subrects\0"u8, 0);

                if (profile.ModelPreset != DLSSModelPreset.Game)
                {
                    var presetVal = (uint)(int)profile.ModelPreset;
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.DLAA\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.Quality\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.Balanced\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.Performance\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.UltraPerformance\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.UltraQuality\0"u8, presetVal);
                }

                uint createResult = 0U;
                nint createdHandle = nint.Zero;
                bridge.ExecuteImmediate(list =>
                {
                    nint localHandle = nint.Zero;
                    createResult  = runtime.CreateFeature(list, NvNgxD3D12Runtime.FEATURE_SUPER_SAMPLING, evalParams, &localHandle);
                    createdHandle = localHandle;
                });

                if (!NvNgxD3D12Runtime.IsSuccess(createResult) || createdHandle == nint.Zero)
                {
                    throw new InvalidOperationException($"NVSDK_NGX_D3D12_CreateFeature(DLSS) failed: {NvNgxD3D12Runtime.FormatResult(createResult)}");
                }

                featureHandle = createdHandle;
                ActiveLabel = dlssFileVersion.Length > 0
                    ? $"DLSS {dlssFileVersion} (DX12)"
                    : "DLSS (DX12)";
                D3D12UpscalerHelpers.LogBackendInitialized(
                    $"NVIDIA {ActiveLabel}",
                    maxRenderWidth,
                    maxRenderHeight,
                    upscaleWidth,
                    upscaleHeight,
                    trailingDetail: $"preset={profile.ModelPreset}");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal static int ResolveNgxPerfQuality
        (
            DLSSResolutionMode mode,
            float              customScale
        )
        {
            if (mode == DLSSResolutionMode.Custom)
            {
                if (customScale >= 0.95f)
                {
                    return 5;
                }

                if (customScale >= 0.62f)
                {
                    return 2;
                }

                if (customScale >= 0.54f)
                {
                    return 1;
                }

                if (customScale >= 0.42f)
                {
                    return 0;
                }

                return 3;
            }

            return mode switch
            {
                DLSSResolutionMode.DLAA             => 5,
                DLSSResolutionMode.Supersample125   => 5,
                DLSSResolutionMode.Supersample150   => 5,
                DLSSResolutionMode.Supersample175   => 5,
                DLSSResolutionMode.Supersample200   => 5,
                DLSSResolutionMode.Quality          => 2,
                DLSSResolutionMode.Balanced         => 1,
                DLSSResolutionMode.Performance      => 0,
                DLSSResolutionMode.UltraPerformance => 3,
                _                                   => 2
            };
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
            if (featureHandle == nint.Zero || evalParams == nint.Zero)
            {
                throw new ObjectDisposedException(nameof(DlssD3D12Backend));
            }

            D3D12UpscalerHelpers.TransitionResources(
                list,
                color.Resource,
                motionVectors.Resource,
                depth.Resource,
                reactive.Resource,
                D3D12_RESOURCE_STATE_COMMON,
                NGX_INPUT_STATE,
                output.Resource,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS);

            NvNgxParameterProxy.SetD3D12Resource(evalParams, "Color\0"u8, color.Resource);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "Output\0"u8, output.Resource);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "Depth\0"u8, depth.Resource);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "MotionVectors\0"u8, motionVectors.Resource);
            NvNgxParameterProxy.SetD3D12Resource(evalParams, "DLSS.Input.Bias.Current.Color.Mask\0"u8, reactive.Resource);
            NvNgxParameterProxy.SetFloat(evalParams, "Jitter.Offset.X\0"u8, dispatch.JitterX);
            NvNgxParameterProxy.SetFloat(evalParams, "Jitter.Offset.Y\0"u8, dispatch.JitterY);
            NvNgxParameterProxy.SetFloat(evalParams, "Sharpness\0"u8, 0f);
            NvNgxParameterProxy.SetInt(evalParams, "Reset\0"u8, dispatch.Reset ? 1 : 0);
            NvNgxParameterProxy.SetFloat(evalParams, "MV.Scale.X\0"u8, D3D12UpscalerHelpers.NormalizeMotionVectorScale(dispatch.MotionVectorScaleX));
            NvNgxParameterProxy.SetFloat(evalParams, "MV.Scale.Y\0"u8, D3D12UpscalerHelpers.NormalizeMotionVectorScale(dispatch.MotionVectorScaleY));
            NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Render.Subrect.Dimensions.Width\0"u8, dispatch.RenderWidth);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Render.Subrect.Dimensions.Height\0"u8, dispatch.RenderHeight);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSS.Pre.Exposure\0"u8, D3D12UpscalerHelpers.NormalizePreExposure(dispatch.PreExposure));
            NvNgxParameterProxy.SetFloat(evalParams, "DLSS.Exposure.Scale\0"u8, 1f);
            NvNgxParameterProxy.SetFloat(evalParams, "FrameTimeDeltaInMsec\0"u8, dispatch.FrameTimeMS);

            var evalResult = runtime.EvaluateFeature(list, featureHandle, evalParams, nint.Zero);
            D3D12UpscalerHelpers.TransitionResources(
                list,
                color.Resource,
                motionVectors.Resource,
                depth.Resource,
                reactive.Resource,
                NGX_INPUT_STATE,
                D3D12_RESOURCE_STATE_COMMON,
                output.Resource,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATE_COMMON);

            if (!NvNgxD3D12Runtime.IsSuccess(evalResult))
            {
                throw new InvalidOperationException($"NVSDK_NGX_D3D12_EvaluateFeature(DLSS) failed: {NvNgxD3D12Runtime.FormatResult(evalResult)}");
            }
        }

        public void Dispose()
        {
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

            if (sessionAcquired)
            {
                sessionAcquired = false;
                runtime.ReleaseSession(bridge.Device12);
            }
        }
    }

    internal sealed unsafe class DlssNrD3D12Pass : ID3D12NeuralPass
    {
        private readonly record struct BuiltKey
        (
            uint Width,
            uint Height
        );

        private readonly NvNgxD3D12Runtime  runtime;
        private readonly D3D12InteropBridge bridge;

        private bool      sessionAcquired;
        private nint      nrParams;
        private nint      nrFeature;
        private BuiltKey? builtKey;
        private bool      failed;
        private bool      needReset = true;
        private bool      loggedFormats;

        public string ActiveLabel { get; private set; } = "DLSS 5 NR";

        public string StatusNote { get; private set; } = string.Empty;

        public bool IsActive => !failed && nrFeature != nint.Zero;

        public DlssNrD3D12Pass
        (
            D3D12InteropBridge    bridge,
            IReadOnlyList<string> searchDirectories,
            string                nrFileVersion
        )
        {
            this.bridge = bridge;
            ActiveLabel = nrFileVersion.Length > 0 ? $"DLSS 5 NR {nrFileVersion}" : "DLSS 5 NR";
            runtime     = NvNgxD3D12Runtime.Load();
            runtime.AcquireSession(bridge.Device12, searchDirectories);
            sessionAcquired = true;
        }

        public void Prepare
        (
            D3D12InteropBridge  bridge,
            uint                activeWidth,
            uint                activeHeight,
            in EffectiveProfile profile
        )
        {
            if (activeWidth == 0U || activeHeight == 0U)
            {
                return;
            }

            var desired = new BuiltKey(activeWidth, activeHeight);
            if (builtKey == desired && (nrFeature != nint.Zero || failed))
            {
                return;
            }

            ReleaseFeatureOnly();
            failed        = false;
            needReset     = true;
            loggedFormats = false;
            builtKey      = desired;

            if (nrParams == nint.Zero)
            {
                nint allocated = nint.Zero;
                var allocRes = runtime.AllocateParameters(&allocated);
                if (!NvNgxD3D12Runtime.IsSuccess(allocRes) || allocated == nint.Zero)
                {
                    failed     = true;
                    StatusNote = $"NGX AllocateParameters: {NvNgxD3D12Runtime.FormatResult(allocRes)}";
                    return;
                }

                nrParams = allocated;
            }

            NvNgxParameterProxy.SetUInt(nrParams, "CreationNodeMask\0"u8, 1U);
            NvNgxParameterProxy.SetUInt(nrParams, "VisibilityNodeMask\0"u8, 1U);
            NvNgxParameterProxy.SetUInt(nrParams, "DLSSNR.Width\0"u8, desired.Width);
            NvNgxParameterProxy.SetUInt(nrParams, "DLSSNR.Height\0"u8, desired.Height);
            NvNgxParameterProxy.SetUInt(nrParams, "Width\0"u8, desired.Width);
            NvNgxParameterProxy.SetUInt(nrParams, "Height\0"u8, desired.Height);
            NvNgxParameterProxy.SetUInt(nrParams, "OutWidth\0"u8, desired.Width);
            NvNgxParameterProxy.SetUInt(nrParams, "OutHeight\0"u8, desired.Height);
            NvNgxParameterProxy.SetUInt(nrParams, "PerfQualityValue\0"u8, 2U);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.Hint.Render.Preset\0"u8, 0);
            NvNgxParameterProxy.SetFloat(nrParams, "DLSSNR.ScalingRatio\0"u8, 1.0f);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.Enabled\0"u8, 1);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.MaskBlendMode\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.UICorrection\0"u8, 0);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.ControlMask\0"u8, null);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.UI\0"u8, null);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.UIAlpha\0"u8, null);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.Backbuffer\0"u8, null);
            SetTuningParameters(nrParams, in profile);

            uint createdRes = 0U;
            nint createdHandle = nint.Zero;
            bridge.ExecuteImmediate(list =>
            {
                nint localHandle = nint.Zero;
                createdRes    = runtime.CreateFeature(list, NvNgxD3D12Runtime.FEATURE_NEURAL_RENDERING, nrParams, &localHandle);
                createdHandle = localHandle;
            });

            if (!NvNgxD3D12Runtime.IsSuccess(createdRes) || createdHandle == nint.Zero)
            {
                failed     = true;
                StatusNote = $"CreateFeature(18): {NvNgxD3D12Runtime.FormatResult(createdRes)}";
                DalamudServices.PluginLog.Warning($"[FrameOptimization] DLSS 5 Neural Rendering unavailable: {StatusNote}");
                return;
            }

            nrFeature  = createdHandle;
            StatusNote = string.Empty;
            DalamudServices.PluginLog.Information(
                $"[FrameOptimization] {ActiveLabel} initialized ({desired.Width}x{desired.Height}, style={(uint)profile.DLSS5Style}, intensity={profile.DLSS5Intensity:0.00}, structure={profile.DLSS5LocalStructure:0.00}, tone={profile.DLSS5LocalTone:0.00}).");
        }

        public bool Record
        (
            ID3D12GraphicsCommandList* list,
            in D3D12TextureInput       inputColor,
            in D3D12TextureInput       depth,
            in D3D12TextureInput       motionVectors,
            in D3D12TextureInput       outputColor,
            uint                       activeWidth,
            uint                       activeHeight,
            uint                       guideWidth,
            uint                       guideHeight,
            in TemporalDispatchInput   dispatch,
            in EffectiveProfile        profile
        )
        {
            if (failed || nrFeature == nint.Zero || nrParams == nint.Zero || builtKey is null)
            {
                return false;
            }

            D3D12UpscalerHelpers.TransitionResources(
                list,
                inputColor.Resource,
                motionVectors.Resource,
                depth.Resource,
                null,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
                outputColor.Resource,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS);

            // nvngx_dlssnr.dll 按 Get(void**) 读资源指针、按 Get(int*) 读子矩形与开关，按需在每帧热更新控制参数并自动重置时序历史。
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.Color\0"u8, inputColor.Resource);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.Depth\0"u8, depth.Resource);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.MVec\0"u8, motionVectors.Resource);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.Output\0"u8, outputColor.Resource);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.ControlMask\0"u8, null);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.UI\0"u8, null);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.UIAlpha\0"u8, null);
            NvNgxParameterProxy.SetVoidPointer(nrParams, "DLSSNR.Backbuffer\0"u8, null);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.Enabled\0"u8, 1);
            NvNgxParameterProxy.SetUInt(nrParams, "DLSSNR.Width\0"u8, activeWidth);
            NvNgxParameterProxy.SetUInt(nrParams, "DLSSNR.Height\0"u8, activeHeight);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.DepthInverted\0"u8, 1);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.Reset\0"u8, dispatch.Reset || needReset ? 1 : 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.MaskBlendMode\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.UICorrection\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.ColorSubrectBaseX\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.ColorSubrectBaseY\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.ColorSubrectWidth\0"u8, (int)activeWidth);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.ColorSubrectHeight\0"u8, (int)activeHeight);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.OutputSubrectBaseX\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.OutputSubrectBaseY\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.OutputSubrectWidth\0"u8, (int)activeWidth);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.OutputSubrectHeight\0"u8, (int)activeHeight);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.DepthSubrectBaseX\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.DepthSubrectBaseY\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.DepthSubrectWidth\0"u8, (int)guideWidth);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.DepthSubrectHeight\0"u8, (int)guideHeight);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.MVecSubrectBaseX\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.MVecSubrectBaseY\0"u8, 0);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.MVecSubrectWidth\0"u8, (int)guideWidth);
            NvNgxParameterProxy.SetInt(nrParams, "DLSSNR.MVecSubrectHeight\0"u8, (int)guideHeight);
            NvNgxParameterProxy.SetFloat(nrParams, "DLSSNR.ScalingRatio\0"u8, 1.0f);
            NvNgxParameterProxy.SetFloat(nrParams, "DLSSNR.MVecScaleX\0"u8, D3D12UpscalerHelpers.NormalizeMotionVectorScale(dispatch.MotionVectorScaleX));
            NvNgxParameterProxy.SetFloat(nrParams, "DLSSNR.MVecScaleY\0"u8, D3D12UpscalerHelpers.NormalizeMotionVectorScale(dispatch.MotionVectorScaleY));
            SetTuningParameters(nrParams, in profile);

            var evalResult = runtime.EvaluateFeature(list, nrFeature, nrParams, nint.Zero);

            D3D12UpscalerHelpers.TransitionResources(
                list,
                inputColor.Resource,
                motionVectors.Resource,
                depth.Resource,
                null,
                D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
                D3D12_RESOURCE_STATE_COMMON,
                outputColor.Resource,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATE_COMMON);

            if (!NvNgxD3D12Runtime.IsSuccess(evalResult))
            {
                failed     = true;
                StatusNote = $"EvaluateFeature(18): {NvNgxD3D12Runtime.FormatResult(evalResult)}";
                DalamudServices.PluginLog.Warning($"[FrameOptimization] DLSS 5 Neural Rendering bypassed: {StatusNote}");
                return false;
            }

            if (!loggedFormats)
            {
                loggedFormats = true;
                DalamudServices.PluginLog.Information(
                    $"[FrameOptimization] {ActiveLabel} running (color={inputColor.Format}, out={outputColor.Format}, depth={depth.Format}, mv={motionVectors.Format}, active={activeWidth}x{activeHeight}, guide={guideWidth}x{guideHeight}).");
            }

            needReset = false;
            return true;
        }

        private static void SetTuningParameters
        (
            nint                paramsObj,
            in EffectiveProfile profile
        )
        {
            NvNgxParameterProxy.SetFloat(paramsObj, "DLSSNR.Intensity\0"u8, Math.Clamp(profile.DLSS5Intensity, 0f, 1f));
            NvNgxParameterProxy.SetUInt(paramsObj, "DLSSNR.Style\0"u8, (uint)profile.DLSS5Style);
            NvNgxParameterProxy.SetFloat(paramsObj, "DLSSNR.LocalStructureStrength\0"u8, Math.Clamp(profile.DLSS5LocalStructure, 0f, 2f));
            NvNgxParameterProxy.SetFloat(paramsObj, "DLSSNR.LocalToneStrength\0"u8, Math.Clamp(profile.DLSS5LocalTone, 0f, 2f));
            NvNgxParameterProxy.SetFloat(paramsObj, "DLSSNR.SkinStructureStrength\0"u8, -1.0f);
            NvNgxParameterProxy.SetInt(paramsObj, "DLSSNR.UseAutoMask\0"u8, 1);
        }

        private void ReleaseFeatureOnly()
        {
            if (nrFeature != nint.Zero)
            {
                bridge.WaitIdle();
                _         = runtime.ReleaseFeature(nrFeature);
                nrFeature = nint.Zero;
            }
        }

        public void Dispose()
        {
            ReleaseFeatureOnly();
            if (nrParams != nint.Zero)
            {
                _        = runtime.DestroyParameters(nrParams);
                nrParams = nint.Zero;
            }

            if (sessionAcquired)
            {
                sessionAcquired = false;
                runtime.ReleaseSession(bridge.Device12);
            }
        }
    }

    internal sealed unsafe class NvNgxD3D11Runtime
    {
        private static readonly object    Gate = new();
        private static NvNgxD3D11Runtime? instance;

        private readonly nint                                                                       initExtPtr;
        private readonly nint                                                                       initProjectIDPtr;
        public  readonly delegate* unmanaged[Cdecl]<nint*, uint>                                    GetCapabilityParameters;
        public  readonly delegate* unmanaged[Cdecl]<nint*, uint>                                    AllocateParameters;
        public  readonly delegate* unmanaged[Cdecl]<nint, uint>                                     DestroyParameters;
        public  readonly delegate* unmanaged[Cdecl]<ID3D11DeviceContext*, uint, nint, nint*, uint>  CreateFeature;
        public  readonly delegate* unmanaged[Cdecl]<ID3D11DeviceContext*, nint, nint, nint, uint>   EvaluateFeature;
        public  readonly delegate* unmanaged[Cdecl]<nint, uint>                                     ReleaseFeature;

        private NvNgxD3D11Runtime(nint module)
        {
            initExtPtr              = NativeLibrary.GetExport(module, "NVSDK_NGX_D3D11_Init_Ext");
            initProjectIDPtr        = NativeLibrary.TryGetExport(module, "NVSDK_NGX_D3D11_Init_ProjectID", out var proj) ? proj : nint.Zero;
            GetCapabilityParameters = (delegate* unmanaged[Cdecl]<nint*, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D11_GetCapabilityParameters");
            AllocateParameters      = (delegate* unmanaged[Cdecl]<nint*, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D11_AllocateParameters");
            DestroyParameters       = (delegate* unmanaged[Cdecl]<nint, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D11_DestroyParameters");
            CreateFeature           = (delegate* unmanaged[Cdecl]<ID3D11DeviceContext*, uint, nint, nint*, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D11_CreateFeature");
            EvaluateFeature         = (delegate* unmanaged[Cdecl]<ID3D11DeviceContext*, nint, nint, nint, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D11_EvaluateFeature");
            ReleaseFeature          = (delegate* unmanaged[Cdecl]<nint, uint>)NativeLibrary.GetExport(module, "NVSDK_NGX_D3D11_ReleaseFeature");
        }

        public static NvNgxD3D11Runtime Load()
        {
            lock (Gate)
            {
                if (instance is not null)
                {
                    return instance;
                }

                var dllPath = NvNgxD3D12Runtime.ResolveDriverNGXCorePath();
                if (string.IsNullOrEmpty(dllPath))
                {
                    throw new FileNotFoundException("NVIDIA NGX driver core (_nvngx.dll) not found.");
                }

                instance = new(NativeLibrary.Load(dllPath));
                return instance;
            }
        }

        // _nvngx.dll 的 D3D11 AllocateParameters 未初始化时也会返回 Success；需通过 GetCapabilityParameters 确认会话与超分就绪，缺失时补调 Init 且绝不对游戏设备调用 Shutdown1。
        public nint AllocateParametersEnsuringInit
        (
            ID3D11Device*         device11,
            IReadOnlyList<string> searchDirectories
        )
        {
            lock (Gate)
            {
                if (!IsSuperSamplingReady())
                {
                    InitializeDevice(device11, searchDirectories);
                    if (!IsSuperSamplingReady())
                    {
                        throw new InvalidOperationException("NVIDIA DLSS SuperSampling is unavailable on D3D11 device.");
                    }
                }

                nint allocated = nint.Zero;
                var allocResult = AllocateParameters(&allocated);
                if (!NvNgxD3D12Runtime.IsSuccess(allocResult) || allocated == nint.Zero)
                {
                    throw new InvalidOperationException($"NVSDK_NGX_D3D11_AllocateParameters failed: {NvNgxD3D12Runtime.FormatResult(allocResult)}");
                }

                return allocated;
            }
        }

        private bool IsSuperSamplingReady()
        {
            nint capParams = nint.Zero;
            var capResult = GetCapabilityParameters(&capParams);
            if (!NvNgxD3D12Runtime.IsSuccess(capResult) || capParams == nint.Zero)
            {
                return false;
            }

            try
            {
                var availRes = NvNgxParameterProxy.GetInt(capParams, "SuperSampling.Available\0"u8, out var available);
                return NvNgxD3D12Runtime.IsSuccess(availRes) && available != 0;
            }
            finally
            {
                _ = DestroyParameters(capParams);
            }
        }

        private void InitializeDevice
        (
            ID3D11Device*         device11,
            IReadOnlyList<string> searchDirectories
        )
        {
            var dataDir = Path.Combine(
                OmniStoragePaths.GetTreeHouseModuleDirectory(
                    DalamudServices.PluginInterface.GetPluginConfigDirectory(),
                    nameof(FrameOptimization)),
                "NGXData");
            Directory.CreateDirectory(dataDir);

            var validDirs = new List<string>(searchDirectories.Count + 2);
            static void AddIfExists(List<string> target, string dir)
            {
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) &&
                    !target.Contains(dir, StringComparer.OrdinalIgnoreCase))
                {
                    target.Add(dir);
                }
            }

            foreach (var dir in searchDirectories)
            {
                AddIfExists(validDirs, dir);
            }

            AddIfExists(validDirs, PEBinaryValidator.TryGetGameDirectory());
            AddIfExists(validDirs, NvNgxD3D12Runtime.GetDriverNGXDirectory());

            var allocatedStrings = new nint[validDirs.Count];
            nint pathArrayPtr = nint.Zero;
            try
            {
                if (validDirs.Count > 0)
                {
                    pathArrayPtr = Marshal.AllocHGlobal(validDirs.Count * sizeof(nint));
                    var ptrs = (nint*)pathArrayPtr;
                    for (var index = 0; index < validDirs.Count; index++)
                    {
                        allocatedStrings[index] = Marshal.StringToHGlobalUni(validDirs[index]);
                        ptrs[index]             = allocatedStrings[index];
                    }
                }

                var commonInfo = new NvNgxD3D12Runtime.FeatureCommonInfo
                {
                    PathListInfo = new()
                    {
                        Path   = (char**)pathArrayPtr,
                        Length = (uint)validDirs.Count
                    },
                    InternalData = nint.Zero,
                    LoggingInfo  = new()
                    {
                        LoggingCallback          = nint.Zero,
                        MinimumLoggingLevel      = 0U,
                        DisableOtherLoggingSinks = 0
                    }
                };

                uint result;
                fixed (char* dataPtr = dataDir)
                {
                    if (initProjectIDPtr != nint.Zero)
                    {
                        var projBytes = Encoding.ASCII.GetBytes(NvNgxD3D12Runtime.NGX_PROJECT_ID + "\0");
                        var verBytes = Encoding.ASCII.GetBytes(NvNgxD3D12Runtime.NGX_ENGINE_VERSION + "\0");
                        fixed (byte* projPtr = projBytes)
                        fixed (byte* verPtr = verBytes)
                        {
                            result = NvNgxD3D12Runtime.InvokeInitViaPEFrame(
                                initProjectIDPtr,
                                [NvNgxD3D12Runtime.VT_UI8, NvNgxD3D12Runtime.VT_UI4, NvNgxD3D12Runtime.VT_UI8, NvNgxD3D12Runtime.VT_UI8, NvNgxD3D12Runtime.VT_UI8, NvNgxD3D12Runtime.VT_UI4, NvNgxD3D12Runtime.VT_UI8],
                                [(ulong)projPtr, NvNgxD3D12Runtime.NGX_ENGINE_TYPE_CUSTOM, (ulong)verPtr, (ulong)dataPtr, (ulong)device11, NvNgxD3D12Runtime.SDK_VERSION_API, (ulong)&commonInfo]);
                        }
                    }
                    else
                    {
                        result = NvNgxD3D12Runtime.RESULT_FAIL_BASE;
                    }

                    if (!NvNgxD3D12Runtime.IsSuccess(result))
                    {
                        result = NvNgxD3D12Runtime.InvokeInitViaPEFrame(
                            initExtPtr,
                            [NvNgxD3D12Runtime.VT_UI8, NvNgxD3D12Runtime.VT_UI8, NvNgxD3D12Runtime.VT_UI8, NvNgxD3D12Runtime.VT_UI4, NvNgxD3D12Runtime.VT_UI8],
                            [NvNgxD3D12Runtime.NGX_FALLBACK_APP_ID, (ulong)dataPtr, (ulong)device11, NvNgxD3D12Runtime.SDK_VERSION_API, (ulong)&commonInfo]);
                    }
                }

                if (!NvNgxD3D12Runtime.IsSuccess(result))
                {
                    throw new InvalidOperationException($"NVSDK_NGX_D3D11_Init failed: {NvNgxD3D12Runtime.FormatResult(result)}");
                }
            }
            finally
            {
                foreach (var strPtr in allocatedStrings)
                {
                    if (strPtr != nint.Zero)
                    {
                        Marshal.FreeHGlobal(strPtr);
                    }
                }

                if (pathArrayPtr != nint.Zero)
                {
                    Marshal.FreeHGlobal(pathArrayPtr);
                }
            }
        }
    }

    internal sealed unsafe class DlssD3D11Upscaler : ITemporalUpscaler
    {
        private const int FLAG_MV_LOW_RES     = 1 << 1;
        private const int FLAG_DEPTH_INVERTED = 1 << 3;

        private readonly NvNgxD3D11Runtime  runtime;
        private readonly RCASPostSharpener  rcasSharpener;
        private nint                        evalParams;
        private nint                        featureHandle;

        public uint MaxRenderWidth { get; }

        public uint MaxRenderHeight { get; }

        public uint UpscaleWidth { get; }

        public uint UpscaleHeight { get; }

        public string ActiveLabel { get; }

        public DlssD3D11Upscaler
        (
            ID3D11Device*         device,
            ID3D11DeviceContext*  context,
            IReadOnlyList<string> searchDirectories,
            uint                  maxRenderWidth,
            uint                  maxRenderHeight,
            uint                  upscaleWidth,
            uint                  upscaleHeight,
            in EffectiveProfile   profile,
            string                dlssFileVersion
        )
        {
            MaxRenderWidth  = maxRenderWidth;
            MaxRenderHeight = maxRenderHeight;
            UpscaleWidth    = upscaleWidth;
            UpscaleHeight   = upscaleHeight;
            runtime         = NvNgxD3D11Runtime.Load();
            rcasSharpener   = new(device, upscaleWidth, upscaleHeight);

            try
            {
                evalParams = runtime.AllocateParametersEnsuringInit(device, searchDirectories);

                NvNgxParameterProxy.SetUInt(evalParams, "Width\0"u8, maxRenderWidth);
                NvNgxParameterProxy.SetUInt(evalParams, "Height\0"u8, maxRenderHeight);
                NvNgxParameterProxy.SetUInt(evalParams, "OutWidth\0"u8, upscaleWidth);
                NvNgxParameterProxy.SetUInt(evalParams, "OutHeight\0"u8, upscaleHeight);
                NvNgxParameterProxy.SetInt(evalParams, "PerfQualityValue\0"u8, DlssD3D12Backend.ResolveNgxPerfQuality(profile.Mode, profile.CustomScale));
                NvNgxParameterProxy.SetInt(evalParams, "DLSS.Feature.Create.Flags\0"u8, FLAG_MV_LOW_RES | FLAG_DEPTH_INVERTED);
                NvNgxParameterProxy.SetInt(evalParams, "DLSS.Enable.Output.Subrects\0"u8, 0);

                if (profile.ModelPreset != DLSSModelPreset.Game)
                {
                    var presetVal = (uint)(int)profile.ModelPreset;
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.DLAA\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.Quality\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.Balanced\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.Performance\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.UltraPerformance\0"u8, presetVal);
                    NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Hint.Render.Preset.UltraQuality\0"u8, presetVal);
                }

                nint createdHandle = nint.Zero;
                var createResult = runtime.CreateFeature(context, NvNgxD3D12Runtime.FEATURE_SUPER_SAMPLING, evalParams, &createdHandle);
                if (!NvNgxD3D12Runtime.IsSuccess(createResult) || createdHandle == nint.Zero)
                {
                    throw new InvalidOperationException($"NVSDK_NGX_D3D11_CreateFeature(DLSS) failed: {NvNgxD3D12Runtime.FormatResult(createResult)}");
                }

                featureHandle = createdHandle;
                ActiveLabel   = dlssFileVersion.Length > 0 ? $"DLSS {dlssFileVersion}" : "DLSS";
                DalamudServices.PluginLog.Information(
                    $"[FrameOptimization] NVIDIA {ActiveLabel} (DX11 supersample) initialized ({maxRenderWidth}x{maxRenderHeight} -> {upscaleWidth}x{upscaleHeight}, preset={profile.ModelPreset}).");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispatch
        (
            ID3D11DeviceContext*     context,
            in TemporalDispatchInput input
        )
        {
            if (featureHandle == nint.Zero || evalParams == nint.Zero)
            {
                throw new ObjectDisposedException(nameof(DlssD3D11Upscaler));
            }

            NvNgxParameterProxy.SetD3D11Resource(evalParams, "Color\0"u8, (ID3D11Resource*)input.Color);
            NvNgxParameterProxy.SetD3D11Resource(evalParams, "Output\0"u8, (ID3D11Resource*)input.Output);
            NvNgxParameterProxy.SetD3D11Resource(evalParams, "Depth\0"u8, (ID3D11Resource*)input.Depth);
            NvNgxParameterProxy.SetD3D11Resource(evalParams, "MotionVectors\0"u8, (ID3D11Resource*)input.MotionVectors);
            NvNgxParameterProxy.SetD3D11Resource(evalParams, "DLSS.Input.Bias.Current.Color.Mask\0"u8, (ID3D11Resource*)input.Reactive);
            NvNgxParameterProxy.SetFloat(evalParams, "Jitter.Offset.X\0"u8, input.JitterX);
            NvNgxParameterProxy.SetFloat(evalParams, "Jitter.Offset.Y\0"u8, input.JitterY);
            NvNgxParameterProxy.SetFloat(evalParams, "Sharpness\0"u8, 0f);
            NvNgxParameterProxy.SetInt(evalParams, "Reset\0"u8, input.Reset ? 1 : 0);
            NvNgxParameterProxy.SetFloat(evalParams, "MV.Scale.X\0"u8, D3D12UpscalerHelpers.NormalizeMotionVectorScale(input.MotionVectorScaleX));
            NvNgxParameterProxy.SetFloat(evalParams, "MV.Scale.Y\0"u8, D3D12UpscalerHelpers.NormalizeMotionVectorScale(input.MotionVectorScaleY));
            NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Render.Subrect.Dimensions.Width\0"u8, input.RenderWidth);
            NvNgxParameterProxy.SetUInt(evalParams, "DLSS.Render.Subrect.Dimensions.Height\0"u8, input.RenderHeight);
            NvNgxParameterProxy.SetFloat(evalParams, "DLSS.Pre.Exposure\0"u8, D3D12UpscalerHelpers.NormalizePreExposure(input.PreExposure));
            NvNgxParameterProxy.SetFloat(evalParams, "DLSS.Exposure.Scale\0"u8, 1f);
            NvNgxParameterProxy.SetFloat(evalParams, "FrameTimeDeltaInMsec\0"u8, input.FrameTimeMS);

            var evalResult = runtime.EvaluateFeature(context, featureHandle, evalParams, nint.Zero);
            if (!NvNgxD3D12Runtime.IsSuccess(evalResult))
            {
                throw new InvalidOperationException($"NVSDK_NGX_D3D11_EvaluateFeature(DLSS) failed: {NvNgxD3D12Runtime.FormatResult(evalResult)}");
            }

            if (input.Sharpen && input.Sharpness > 0.001f)
            {
                rcasSharpener.ApplyFromCopy(context, input.Output, input.Sharpness);
            }
        }

        public void Dispose()
        {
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

            rcasSharpener.Dispose();
        }
    }
}
