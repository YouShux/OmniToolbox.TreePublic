using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OmenTools.Dalamud;
using TreeTools.Dalamud;

namespace OmniToolbox.TreePublic;

internal sealed partial class DalamudVnavmeshBridge
{
    private const uint NAVMESH_CACHE_MAGIC = 0x444D564E; // 魔数 'NVMD'
    private const uint CN_LEGACY_MIN_CACHE_VERSION = 45;
    private const int HEADER_PROBE_BYTES = 4096;
    private const int CN_SEGMENT_DESCRIPTOR_BYTES = (sizeof(int) * 2) + (sizeof(long) * 3);
    private const int MAX_CN_BUILD_SIGNATURE_BYTES = 3072;
    private const int MAX_CN_SEGMENT_COUNT = 16;
    private const int FILE_MOVE_MAX_ATTEMPTS = 10;
    private const int FILE_MOVE_RETRY_DELAY_MS = 50;

    private const string NAVMESH_EXTENSION = ".navmesh";
    private const string CACHE_ACCESS_SUFFIX = ".lastaccess";
    private const string ACTIVE_CACHE_DIR_NAME = "meshcache";
    private const string ORIGINAL_STASH_CACHE_DIR_NAME = "meshcache.original";
    private const string CN_STASH_CACHE_DIR_NAME = "meshcache.cn";
    private const string ORIGINAL_STASH_CONFIG_FILE_NAME = "vnavmesh.original.json";
    private const string CN_STASH_CONFIG_FILE_NAME = "vnavmesh.cn.json";

    private enum LegacyVnavmeshOwner
    {
        None,
        Original,
        LegacyCN
    }

    /// <summary>
    /// Navex 使用独立的 pluginConfigs/Navex 目录；仅当切回原版 vnavmesh 且本地留存旧版 vnavmesh CN 隔离文件时，
    /// 在全部 vnavmesh 实例卸载后恢复原版配置与缓存。
    /// </summary>
    private async Task ActivateVariantStorageAsync
    (
        VnavmeshVariant   target,
        CancellationToken cancellationToken
    )
    {
        if (target != VnavmeshVariant.Original)
            return;

        ThrowIfStopping(cancellationToken);

        if (GetInstalledVnavmeshEntries(includeBroken: true).Any(entry =>
                string.Equals(entry.InternalName, VnavmeshInternalName, StringComparison.OrdinalIgnoreCase) &&
                ReadIsLoaded(entry.LocalPlugin)))
            return;

        if ((DalamudServices.PluginInterface.ConfigFile.Directory ??
             DalamudServices.PluginInterface.ConfigDirectory.Parent) is not { } pluginConfigsDir)
            return;

        var pluginConfigsRoot = pluginConfigsDir.FullName;
        var vnavConfigDir = Path.Combine(pluginConfigsRoot, "vnavmesh");

        await SyncConfigFileAsync(pluginConfigsRoot, vnavConfigDir, LegacyVnavmeshOwner.Original, cancellationToken).ConfigureAwait(false);
        await SyncMeshCacheAsync(vnavConfigDir, LegacyVnavmeshOwner.Original, cancellationToken).ConfigureAwait(false);
    }

    private static async Task SyncConfigFileAsync
    (
        string              pluginConfigsRoot,
        string              vnavConfigDir,
        LegacyVnavmeshOwner target,
        CancellationToken   cancellationToken
    )
    {
        var other = GetOppositeVariant(target);
        var activeConfigPath = Path.Combine(pluginConfigsRoot, $"{"vnavmesh"}.json");
        var targetStashPath = Path.Combine(vnavConfigDir, GetStashConfigFileName(target));
        var otherStashPath = Path.Combine(vnavConfigDir, GetStashConfigFileName(other));

        try
        {
            if (File.Exists(activeConfigPath))
            {
                var activeOwner = ClassifyConfigFile(activeConfigPath);
                if (activeOwner == other)
                {
                    Directory.CreateDirectory(vnavConfigDir);
                    await TryMoveFileWithRetryAsync(activeConfigPath, otherStashPath, cancellationToken).ConfigureAwait(false);
                }
                else if (activeOwner == target && File.Exists(targetStashPath))
                {
                    if (ClassifyConfigFile(targetStashPath) == target &&
                        File.GetLastWriteTimeUtc(targetStashPath) > File.GetLastWriteTimeUtc(activeConfigPath))
                    {
                        await TryMoveFileWithRetryAsync(targetStashPath, activeConfigPath, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        TryDeleteFile(targetStashPath);
                    }
                }
            }

            if (!File.Exists(activeConfigPath) && File.Exists(targetStashPath))
            {
                var stashOwner = ClassifyConfigFile(targetStashPath);
                if (stashOwner == other)
                {
                    if (!File.Exists(otherStashPath))
                        await TryMoveFileWithRetryAsync(targetStashPath, otherStashPath, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await TryMoveFileWithRetryAsync(targetStashPath, activeConfigPath, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            DalamudServices.PluginLog.Warning(
                exception,
                "[AutoSwitchVnavmesh] failed to isolate vnavmesh.json for target={Target}",
                target);
        }
    }

    private static async Task SyncMeshCacheAsync
    (
        string              vnavConfigDir,
        LegacyVnavmeshOwner target,
        CancellationToken   cancellationToken
    )
    {
        var other = GetOppositeVariant(target);
        var activeCacheDir = Path.Combine(vnavConfigDir, ACTIVE_CACHE_DIR_NAME);
        var targetStashDir = Path.Combine(vnavConfigDir, GetStashCacheDirName(target));
        var otherStashDir = Path.Combine(vnavConfigDir, GetStashCacheDirName(other));

        try
        {
            if (Directory.Exists(activeCacheDir))
            {
                foreach (var navmeshPath in EnumerateNavmeshFiles(activeCacheDir))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var owner = ClassifyNavmeshFile(navmeshPath);
                    var accessPath = navmeshPath + CACHE_ACCESS_SUFFIX;

                    if (owner == other)
                    {
                        Directory.CreateDirectory(otherStashDir);
                        var destNavmeshPath = Path.Combine(otherStashDir, Path.GetFileName(navmeshPath));
                        var writeTimeUTC = File.GetLastWriteTimeUtc(navmeshPath);
                        if (!await TryMoveFileWithRetryAsync(navmeshPath, destNavmeshPath, cancellationToken).ConfigureAwait(false))
                            continue;

                        await SyncSidecarOnMoveAsync(other, accessPath, destNavmeshPath + CACHE_ACCESS_SUFFIX, writeTimeUTC, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    else if (owner == target && target == LegacyVnavmeshOwner.LegacyCN && !File.Exists(accessPath))
                    {
                        var stashedAccessPath = Path.Combine(targetStashDir, Path.GetFileName(navmeshPath) + CACHE_ACCESS_SUFFIX);
                        await SyncSidecarOnMoveAsync(
                                LegacyVnavmeshOwner.LegacyCN,
                                stashedAccessPath,
                                accessPath,
                                File.GetLastWriteTimeUtc(navmeshPath),
                                cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
            }

            if (Directory.Exists(targetStashDir))
            {
                foreach (var stashNavmeshPath in EnumerateNavmeshFiles(targetStashDir))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var owner = ClassifyNavmeshFile(stashNavmeshPath);
                    var stashAccessPath = stashNavmeshPath + CACHE_ACCESS_SUFFIX;
                    var fileName = Path.GetFileName(stashNavmeshPath);

                    if (owner == other)
                    {
                        Directory.CreateDirectory(otherStashDir);
                        var otherDestPath = Path.Combine(otherStashDir, fileName);
                        var otherWriteUTC = File.GetLastWriteTimeUtc(stashNavmeshPath);
                        if (await TryMoveFileWithRetryAsync(stashNavmeshPath, otherDestPath, cancellationToken).ConfigureAwait(false))
                        {
                            await SyncSidecarOnMoveAsync(other, stashAccessPath, otherDestPath + CACHE_ACCESS_SUFFIX, otherWriteUTC, cancellationToken)
                                .ConfigureAwait(false);
                        }

                        continue;
                    }

                    if (owner == LegacyVnavmeshOwner.None)
                        continue;

                    Directory.CreateDirectory(activeCacheDir);
                    var activeDestPath = Path.Combine(activeCacheDir, fileName);
                    var activeDestAccessPath = activeDestPath + CACHE_ACCESS_SUFFIX;
                    var stashWriteUTC = File.GetLastWriteTimeUtc(stashNavmeshPath);

                    if (File.Exists(activeDestPath) && stashWriteUTC <= File.GetLastWriteTimeUtc(activeDestPath))
                    {
                        TryDeleteFile(stashNavmeshPath);
                        if (File.Exists(stashAccessPath))
                            TryDeleteFile(stashAccessPath);
                        continue;
                    }

                    if (!await TryMoveFileWithRetryAsync(stashNavmeshPath, activeDestPath, cancellationToken).ConfigureAwait(false))
                        continue;

                    await SyncSidecarOnMoveAsync(target, stashAccessPath, activeDestAccessPath, stashWriteUTC, cancellationToken)
                        .ConfigureAwait(false);
                }

                CleanupOrphanAccessFiles(targetStashDir, removeAll: false);
            }

            if (Directory.Exists(activeCacheDir))
                CleanupOrphanAccessFiles(activeCacheDir, removeAll: target == LegacyVnavmeshOwner.Original);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            DalamudServices.PluginLog.Warning(
                exception,
                "[AutoSwitchVnavmesh] failed to isolate meshcache for target={Target}",
                target);
        }
    }

    private static async Task SyncSidecarOnMoveAsync
    (
        LegacyVnavmeshOwner owner,
        string              sourceAccessPath,
        string              destinationAccessPath,
        DateTime            fallbackTimestampUTC,
        CancellationToken   cancellationToken
    )
    {
        if (owner == LegacyVnavmeshOwner.LegacyCN)
        {
            if (File.Exists(sourceAccessPath))
                await TryMoveFileWithRetryAsync(sourceAccessPath, destinationAccessPath, cancellationToken).ConfigureAwait(false);
            else if (!File.Exists(destinationAccessPath))
                TryWriteAccessTimestamp(destinationAccessPath, fallbackTimestampUTC);
            return;
        }

        if (File.Exists(sourceAccessPath))
            TryDeleteFile(sourceAccessPath);
    }

    private static IEnumerable<string> EnumerateNavmeshFiles(string directoryPath) =>
        Directory.EnumerateFiles(directoryPath, $"*{NAVMESH_EXTENSION}", SearchOption.TopDirectoryOnly)
            .Where(static path => path.EndsWith(NAVMESH_EXTENSION, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    private static void CleanupOrphanAccessFiles(string directoryPath, bool removeAll)
    {
        foreach (var accessPath in Directory.EnumerateFiles(directoryPath, $"*{NAVMESH_EXTENSION}{CACHE_ACCESS_SUFFIX}", SearchOption.TopDirectoryOnly)
                     .Where(static path => path.EndsWith($"{NAVMESH_EXTENSION}{CACHE_ACCESS_SUFFIX}", StringComparison.OrdinalIgnoreCase))
                     .ToArray())
        {
            var navmeshPath = accessPath[..^CACHE_ACCESS_SUFFIX.Length];
            if (removeAll || !File.Exists(navmeshPath))
                TryDeleteFile(accessPath);
        }
    }

    private static LegacyVnavmeshOwner ClassifyNavmeshFile(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var fileLength = RandomAccess.GetLength(handle);
            if (fileLength < 16)
                return LegacyVnavmeshOwner.None;

            var probeLength = (int)Math.Min(fileLength, HEADER_PROBE_BYTES);
            Span<byte> buffer = stackalloc byte[HEADER_PROBE_BYTES];
            var targetSpan = buffer[..probeLength];
            var totalRead = 0;
            while (totalRead < probeLength)
            {
                var read = RandomAccess.Read(handle, targetSpan[totalRead..], totalRead);
                if (read == 0)
                    break;
                totalRead += read;
            }

            return ClassifyNavmeshHeader(targetSpan[..totalRead], fileLength);
        }
        catch
        {
            return LegacyVnavmeshOwner.None;
        }
    }

    private static LegacyVnavmeshOwner ClassifyNavmeshHeader(ReadOnlySpan<byte> header, long fileLength)
    {
        if (fileLength < 16 || header.Length < 16)
            return LegacyVnavmeshOwner.None;

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(header[..sizeof(uint)]);
        if (magic != NAVMESH_CACHE_MAGIC)
            return LegacyVnavmeshOwner.None;

        var version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(sizeof(uint), sizeof(uint)));
        if (version == 0)
            return LegacyVnavmeshOwner.None;

        if (HasCNSegmentHeader(header, fileLength) || version >= CN_LEGACY_MIN_CACHE_VERSION)
            return LegacyVnavmeshOwner.LegacyCN;

        return LegacyVnavmeshOwner.Original;
    }

    private static bool HasCNSegmentHeader(ReadOnlySpan<byte> header, long fileLength)
    {
        var offset = sizeof(uint) + sizeof(uint) + sizeof(int);
        if (!TryRead7BitEncodedInt(header, ref offset, out var signatureBytes))
            return false;
        if (signatureBytes is <= 0 or > MAX_CN_BUILD_SIGNATURE_BYTES)
            return false;
        if ((offset + signatureBytes + sizeof(byte) + sizeof(int)) > header.Length)
            return false;

        var signature = header.Slice(offset, signatureBytes);
        var hasEquals = false;
        foreach (var ch in signature)
        {
            if (ch is < 0x20 or > 0x7E)
                return false;
            if (ch == (byte)'=')
                hasEquals = true;
        }

        if (!hasEquals || signature[^1] != (byte)';')
            return false;

        offset += signatureBytes;
        if (header[offset++] > 1)
            return false;

        var segmentCount = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(offset, sizeof(int)));
        offset += sizeof(int);
        if (segmentCount is <= 0 or > MAX_CN_SEGMENT_COUNT)
            return false;

        var tableBytes = segmentCount * CN_SEGMENT_DESCRIPTOR_BYTES;
        var expectedFirstPayloadOffset = (long)offset + tableBytes;
        if (expectedFirstPayloadOffset > fileLength)
            return false;

        if ((offset + tableBytes) <= header.Length)
        {
            var firstSegmentOffset = BinaryPrimitives.ReadInt64LittleEndian(
                header.Slice(offset + (sizeof(int) * 2), sizeof(long)));
            if (firstSegmentOffset != expectedFirstPayloadOffset)
                return false;
        }

        return true;
    }

    private static bool TryRead7BitEncodedInt(ReadOnlySpan<byte> data, ref int offset, out int value)
    {
        value = 0;
        var shift = 0;
        while (shift < 35)
        {
            if (offset >= data.Length)
                return false;

            var current = data[offset++];
            value |= (current & 0x7F) << shift;
            if ((current & 0x80) == 0)
                return value >= 0;

            shift += 7;
        }

        return false;
    }

    private static LegacyVnavmeshOwner ClassifyConfigFile(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            return ClassifyConfigJSON(bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return LegacyVnavmeshOwner.None;
        }
    }

    private static LegacyVnavmeshOwner ClassifyConfigJSON(ReadOnlyMemory<byte> utf8JSON)
    {
        if (utf8JSON.Span.StartsWith(Encoding.UTF8.Preamble))
            utf8JSON = utf8JSON[Encoding.UTF8.Preamble.Length..];
        if (utf8JSON.IsEmpty)
            return LegacyVnavmeshOwner.None;

        using var document = JsonDocument.Parse(utf8JSON);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return LegacyVnavmeshOwner.None;

        if (root.TryGetProperty("Payload", out var payload) && payload.ValueKind == JsonValueKind.Object)
            return LegacyVnavmeshOwner.Original;

        if ((root.TryGetProperty("$type", out var typeElement) &&
             typeElement.ValueKind == JsonValueKind.String &&
             typeElement.GetString()?.Contains("vnavmesh.Internal.PluginConfig", StringComparison.Ordinal) == true) ||
            root.TryGetProperty("CacheRetentionDays", out _) ||
            root.TryGetProperty("PathTolerance", out _) ||
            root.TryGetProperty("UILanguage", out _))
            return LegacyVnavmeshOwner.LegacyCN;

        return LegacyVnavmeshOwner.None;
    }

    private static async Task<bool> TryMoveFileWithRetryAsync
    (
        string            sourcePath,
        string            destinationPath,
        CancellationToken cancellationToken
    )
    {
        for (var attempt = 1; attempt <= FILE_MOVE_MAX_ATTEMPTS; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (Path.GetDirectoryName(destinationPath) is { Length: > 0 } directory)
                    Directory.CreateDirectory(directory);
                File.Move(sourcePath, destinationPath, overwrite: true);
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == FILE_MOVE_MAX_ATTEMPTS)
                {
                    DalamudServices.PluginLog.Warning(
                        exception,
                        "[AutoSwitchVnavmesh] failed to move '{Source}' to '{Destination}'",
                        sourcePath,
                        destinationPath);
                    return false;
                }

                await Task.Delay(FILE_MOVE_RETRY_DELAY_MS, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }

    private static void TryWriteAccessTimestamp(string accessPath, DateTime timestampUTC)
    {
        try
        {
            var effectiveUTC = timestampUTC > DateTime.UnixEpoch ? timestampUTC.ToUniversalTime() : DateTime.UtcNow;
            File.WriteAllText(
                accessPath,
                effectiveUTC.ToString("O", CultureInfo.InvariantCulture),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            // 访问时间戳补写失败不阻断缓存隔离流程。
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 残留副文件清理失败不阻断切换。
        }
    }

    private static LegacyVnavmeshOwner GetOppositeVariant(LegacyVnavmeshOwner variant) =>
        variant == LegacyVnavmeshOwner.LegacyCN ? LegacyVnavmeshOwner.Original : LegacyVnavmeshOwner.LegacyCN;

    private static string GetStashCacheDirName(LegacyVnavmeshOwner variant) =>
        variant == LegacyVnavmeshOwner.LegacyCN ? CN_STASH_CACHE_DIR_NAME : ORIGINAL_STASH_CACHE_DIR_NAME;

    private static string GetStashConfigFileName(LegacyVnavmeshOwner variant) =>
        variant == LegacyVnavmeshOwner.LegacyCN ? CN_STASH_CONFIG_FILE_NAME : ORIGINAL_STASH_CONFIG_FILE_NAME;
}
