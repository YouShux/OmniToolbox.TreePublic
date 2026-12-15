using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OmenTools.OmenService;
using OmniToolbox.IO;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal abstract class RuntimeDLLPackageStore : IDisposable
    {
        private readonly long   defaultTotalBytes;
        private readonly object stateGate = new();

        private CancellationTokenSource? downloadCTS;
        private volatile bool            isDownloading;
        private float                    downloadProgress;
        private long                     downloadedBytes;
        private long                     downloadTotalBytes;
        private volatile string          lastError = string.Empty;

        protected string CacheDirectoryPath { get; }

        public bool IsDownloading => isDownloading;

        public float DownloadProgress => Volatile.Read(ref downloadProgress);

        public long DownloadedBytes => Volatile.Read(ref downloadedBytes);

        public long DownloadTotalBytes => Volatile.Read(ref downloadTotalBytes);

        public string LastError => lastError;

        protected RuntimeDLLPackageStore
        (
            string? subDirectory,
            long    initialTotalBytes
        )
        {
            var moduleRoot = OmniStoragePaths.GetTreeHouseModuleDirectory(
                DalamudServices.PluginInterface.GetPluginConfigDirectory(),
                nameof(FrameOptimization));
            CacheDirectoryPath = string.IsNullOrEmpty(subDirectory)
                ? moduleRoot
                : Path.Combine(moduleRoot, subDirectory);
            defaultTotalBytes  = initialTotalBytes;
            downloadTotalBytes = initialTotalBytes;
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
                Volatile.Write(ref downloadTotalBytes, defaultTotalBytes);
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

        public void Dispose() => CancelDownload();

        protected void ClearError() => lastError = string.Empty;

        protected void SetDownloadTotalBytes(long totalBytes) =>
            Volatile.Write(ref downloadTotalBytes, totalBytes);

        protected void ReportProgress
        (
            long  currentBytes,
            float progress
        )
        {
            Volatile.Write(ref downloadedBytes, currentBytes);
            Volatile.Write(ref downloadProgress, Math.Clamp(progress, 0f, 1f));
        }

        protected void ReportProgress
        (
            long currentBytes,
            long totalBytes
        )
        {
            Volatile.Write(ref downloadedBytes, currentBytes);
            if (totalBytes > 0L)
            {
                Volatile.Write(ref downloadProgress, Math.Clamp((float)currentBytes / totalBytes, 0f, 1f));
            }
        }

        protected void ReportProgressFraction(float progress) =>
            Volatile.Write(ref downloadProgress, Math.Clamp(progress, 0f, 1f));

        protected void BeginDownload
        (
            FeatureLifetime               lifetime,
            long                          initialTotalBytes,
            string                        failureLogMessage,
            Func<CancellationToken, Task> executeDownload,
            Action                        onCompleted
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
                Volatile.Write(ref downloadTotalBytes, initialTotalBytes);
                lastError   = string.Empty;
                cts         = new();
                downloadCTS = cts;
            }

            var task = Task.Run(() => RunDownloadAsync(cts, failureLogMessage, executeDownload, onCompleted));
            lifetime.Track(task);
        }

        private async Task RunDownloadAsync
        (
            CancellationTokenSource       cts,
            string                        failureLogMessage,
            Func<CancellationToken, Task> executeDownload,
            Action                        onCompleted
        )
        {
            var cancellationToken = cts.Token;
            try
            {
                await executeDownload(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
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

                DalamudServices.PluginLog.Warning(exception, failureLogMessage);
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
                        Volatile.Write(ref downloadTotalBytes, defaultTotalBytes);
                        downloadCTS = null;
                    }
                }

                cts.Dispose();
            }
        }

        protected static HttpClient CreateHTTPClient
        (
            string   clientName,
            TimeSpan timeout
        ) => HTTPClientHelper.Instance().Get(
            clientName,
            new HTTPClientOptions
            {
                Timeout   = timeout,
                UserAgent = "OmniToolbox/1.0"
            });

        protected async Task<byte[]> DownloadExactFileAsync
        (
            HttpClient        client,
            string            url,
            string            fileName,
            long              expectedBytes,
            long              progressBaseBytes,
            long              totalExpectedBytes,
            CancellationToken cancellationToken,
            string?           overflowMessage = null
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
                    throw new InvalidDataException(overflowMessage ?? $"{fileName} download exceeded expected size.");
                }

                memory.Write(buffer, 0, bytesRead);
                ReportProgress(progressBaseBytes + memory.Length, totalExpectedBytes);
            }

            if (memory.Length != expectedBytes)
            {
                throw new InvalidDataException($"{fileName} download truncated ({memory.Length}/{expectedBytes} bytes).");
            }

            return memory.ToArray();
        }

        protected async Task<byte[]> DownloadBoundedFileAsync
        (
            HttpClient        client,
            string            url,
            string            fileName,
            long              maxBytes,
            long              fallbackTotalBytes,
            CancellationToken cancellationToken
        )
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > maxBytes)
            {
                throw new InvalidDataException($"Unexpected {fileName} size ({contentLength.Value} bytes).");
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
                    throw new InvalidDataException($"{fileName} download exceeded size limit.");
                }

                memory.Write(buffer, 0, bytesRead);
                var denom = contentLength is > 0 ? contentLength.Value : fallbackTotalBytes;
                SetDownloadTotalBytes(denom);
                ReportProgress(memory.Length, denom);
            }

            return memory.ToArray();
        }

        protected static bool TryValidateSourceFile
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

            return true;
        }

        protected static bool ImportSingleFile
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

        protected static bool ImportLargeFile
        (
            string               sourcePath,
            string               cacheDirectory,
            string               targetPath,
            long                 maxBytes,
            ReadOnlySpan<string> requiredExports,
            out string           error
        )
        {
            var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                var info = new FileInfo(sourcePath);
                if (info.Length <= 0L || info.Length > maxBytes)
                {
                    error = "File size out of valid range.";
                    return false;
                }

                if (!PEBinaryValidator.Validate64BitDLLFile(sourcePath, requiredExports, out error))
                {
                    return false;
                }

                Directory.CreateDirectory(cacheDirectory);
                File.Copy(sourcePath, tempPath, overwrite: true);
                File.Move(tempPath, targetPath, overwrite: true);
                return true;
            }
            finally
            {
                TryDeleteQuietly(tempPath);
            }
        }

        protected static void TryDeleteQuietly(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // 忽略临时文件清理异常。
            }
        }

        protected bool TryResolveSingleFile
        (
            string     dllName,
            out string path,
            string?    extraDirectory = null
        )
        {
            var gameDir = PEBinaryValidator.TryGetGameDirectory();
            if (TryResolveFileInDirectory(gameDir, dllName, out path))
            {
                return true;
            }

            if (TryResolveFileInDirectory(CacheDirectoryPath, dllName, out path))
            {
                return true;
            }

            var assemblyDir = DalamudServices.PluginInterface.AssemblyLocation.DirectoryName;
            if (TryResolveFileInDirectory(assemblyDir, dllName, out path))
            {
                return true;
            }

            if (TryResolveFileInDirectory(extraDirectory, dllName, out path))
            {
                return true;
            }

            path = string.Empty;
            return false;
        }

        protected bool TryResolveFilePair
        (
            string     firstName,
            string     secondName,
            out string firstPath,
            out string secondPath
        )
        {
            var gameDir = PEBinaryValidator.TryGetGameDirectory();
            if (TryResolvePairInDirectory(gameDir, firstName, secondName, out firstPath, out secondPath))
            {
                return true;
            }

            if (TryResolvePairInDirectory(CacheDirectoryPath, firstName, secondName, out firstPath, out secondPath))
            {
                return true;
            }

            var assemblyDir = DalamudServices.PluginInterface.AssemblyLocation.DirectoryName;
            if (TryResolvePairInDirectory(assemblyDir, firstName, secondName, out firstPath, out secondPath))
            {
                return true;
            }

            firstPath  = string.Empty;
            secondPath = string.Empty;
            return false;
        }

        private static bool TryResolveFileInDirectory
        (
            string?    directory,
            string     fileName,
            out string path
        )
        {
            if (!string.IsNullOrEmpty(directory))
            {
                var candidate = Path.Combine(directory, fileName);
                if (File.Exists(candidate))
                {
                    path = candidate;
                    return true;
                }
            }

            path = string.Empty;
            return false;
        }

        private static bool TryResolvePairInDirectory
        (
            string?    directory,
            string     firstName,
            string     secondName,
            out string firstPath,
            out string secondPath
        )
        {
            if (!string.IsNullOrEmpty(directory))
            {
                var first = Path.Combine(directory, firstName);
                var second = Path.Combine(directory, secondName);
                if (File.Exists(first) && File.Exists(second))
                {
                    firstPath  = first;
                    secondPath = second;
                    return true;
                }
            }

            firstPath  = string.Empty;
            secondPath = string.Empty;
            return false;
        }
    }

    internal abstract class FidelityFXPairRuntimeStore : RuntimeDLLPackageStore
    {
        public const string LOADER_DLL_NAME      = "amd_fidelityfx_loader_dx12.dll";
        public const string OFFICIAL_RELEASE_URL = "https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/releases/tag/v2.4.0";

        // 官方 AMD FidelityFX SDK v2.4.0（commit 7539ae8b6568ad29ed78a753404351daf3b5cca7）签名 DLL。
        protected const string OFFICIAL_LOADER_URL     = "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/7539ae8b6568ad29ed78a753404351daf3b5cca7/Kits/FidelityFX/signedbin/amd_fidelityfx_loader_dx12.dll";
        protected const long   OFFICIAL_LOADER_BYTES   = 39_184L;
        private const long     MAX_LOADER_IMPORT_BYTES = 16L * 1024 * 1024;

        private static readonly string[] LoaderRequiredExports =
        [
            "ffxCreateContext",
            "ffxDestroyContext",
            "ffxConfigure",
            "ffxQuery",
            "ffxDispatch"
        ];

        private readonly string effectDLLName;
        private readonly string effectURL;
        private readonly long   effectBytes;
        private readonly long   maxEffectImportBytes;
        private readonly string httpClientName;
        private readonly string downloadFailureLog;
        private readonly string cachedLoaderPath;
        private readonly string cachedEffectPath;
        private readonly string cachedCompanionPath;

        public bool HasLoaderOnly =>
            File.Exists(cachedLoaderPath) && !File.Exists(cachedEffectPath) && !File.Exists(cachedCompanionPath);

        protected bool HasEffectOnly =>
            !File.Exists(cachedLoaderPath) && File.Exists(cachedEffectPath);

        protected FidelityFXPairRuntimeStore
        (
            string effectDLLName,
            string companionDLLName,
            string effectURL,
            long   effectBytes,
            long   maxEffectImportBytes,
            string httpClientName,
            string downloadFailureLog
        ) : base("FSR4", OFFICIAL_LOADER_BYTES + effectBytes)
        {
            // FSR4 与 FrameGen 复用同一 FSR4 目录，确保 loader 与 effect 同属官方 SDK v2.4.0 且不产生版本冲突。
            this.effectDLLName        = effectDLLName;
            this.effectURL            = effectURL;
            this.effectBytes          = effectBytes;
            this.maxEffectImportBytes = maxEffectImportBytes;
            this.httpClientName       = httpClientName;
            this.downloadFailureLog   = downloadFailureLog;
            cachedLoaderPath          = Path.Combine(CacheDirectoryPath, LOADER_DLL_NAME);
            cachedEffectPath          = Path.Combine(CacheDirectoryPath, effectDLLName);
            cachedCompanionPath       = Path.Combine(CacheDirectoryPath, companionDLLName);
        }

        public bool HasValidCachedLoader() =>
            File.Exists(cachedLoaderPath) &&
            new FileInfo(cachedLoaderPath).Length == OFFICIAL_LOADER_BYTES &&
            PEBinaryValidator.Validate64BitDLLFile(cachedLoaderPath, LoaderRequiredExports, out _);

        public long GetPendingDownloadBytes() =>
            HasValidCachedLoader() ? effectBytes : OFFICIAL_LOADER_BYTES + effectBytes;

        public bool TryResolvePaths
        (
            out string loaderPath,
            out string effectPath
        ) => TryResolveFilePair(LOADER_DLL_NAME, effectDLLName, out loaderPath, out effectPath);

        public void StartDownload
        (
            FeatureLifetime lifetime,
            Action          onCompleted
        ) => BeginDownload(
            lifetime,
            OFFICIAL_LOADER_BYTES + effectBytes,
            downloadFailureLog,
            DownloadPairAsync,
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
                var fileName = Path.GetFileName(sourcePath);
                var sourceDir = Path.GetDirectoryName(sourcePath) ?? string.Empty;
                var isLoader = string.Equals(fileName, LOADER_DLL_NAME, StringComparison.OrdinalIgnoreCase);
                var isEffect = string.Equals(fileName, effectDLLName, StringComparison.OrdinalIgnoreCase);

                if (isLoader)
                {
                    if (!ImportSingleFile(sourcePath, cachedLoaderPath, MAX_LOADER_IMPORT_BYTES, LoaderRequiredExports, out error))
                    {
                        return false;
                    }

                    var siblingEffect = Path.Combine(sourceDir, effectDLLName);
                    if (File.Exists(siblingEffect))
                    {
                        _ = ImportSingleFile(siblingEffect, cachedEffectPath, maxEffectImportBytes, [], out _);
                    }

                    ClearError();
                    return true;
                }

                if (isEffect)
                {
                    if (!ImportSingleFile(sourcePath, cachedEffectPath, maxEffectImportBytes, [], out error))
                    {
                        return false;
                    }

                    var siblingLoader = Path.Combine(sourceDir, LOADER_DLL_NAME);
                    if (!HasValidCachedLoader() && File.Exists(siblingLoader))
                    {
                        _ = ImportSingleFile(siblingLoader, cachedLoaderPath, MAX_LOADER_IMPORT_BYTES, LoaderRequiredExports, out _);
                    }

                    ClearError();
                    return true;
                }

                // 未知文件名时按导出表识别是否为 loader。
                var info = new FileInfo(sourcePath);
                if (info.Length <= 0L || info.Length > maxEffectImportBytes)
                {
                    error = "File size out of valid range.";
                    return false;
                }

                var data = File.ReadAllBytes(sourcePath);
                if (PEBinaryValidator.Validate64BitDLL(data, LoaderRequiredExports, out _))
                {
                    PEBinaryValidator.WriteAtomically(cachedLoaderPath, data);
                    ClearError();
                    return true;
                }

                error = $"Expected {LOADER_DLL_NAME} or {effectDLLName}.";
                return false;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        private async Task DownloadPairAsync(CancellationToken cancellationToken)
        {
            var client = CreateHTTPClient(httpClientName, TimeSpan.FromMinutes(5));
            var needLoader = !HasValidCachedLoader();
            var totalExpected = needLoader ? OFFICIAL_LOADER_BYTES + effectBytes : effectBytes;
            SetDownloadTotalBytes(totalExpected);

            byte[]? loaderBytes = null;
            if (needLoader)
            {
                loaderBytes = await DownloadExactFileAsync(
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

            var effectData = await DownloadExactFileAsync(
                client,
                effectURL,
                effectDLLName,
                effectBytes,
                loaderBytes?.Length ?? 0L,
                totalExpected,
                cancellationToken).ConfigureAwait(false);
            if (!PEBinaryValidator.Validate64BitDLL(effectData, [], out var effectErr))
            {
                throw new InvalidDataException($"{effectDLLName}: {effectErr}");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (loaderBytes is not null)
            {
                PEBinaryValidator.WriteAtomically(cachedLoaderPath, loaderBytes);
            }

            PEBinaryValidator.WriteAtomically(cachedEffectPath, effectData);
        }
    }
}
