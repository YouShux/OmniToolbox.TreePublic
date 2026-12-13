using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using Lumina.Data;
using Lumina.Data.Structs;
using OmenTools;

namespace OmniToolbox.TreePublic;

public sealed partial class HighResolutionUI
{
    private const string FONT_REPO_URL      = "https://github.com/AtmoOmen/FFXIVFonts";
    private const string FONT_RAW_TEMPLATE  = "https://raw.githubusercontent.com/AtmoOmen/FFXIVFonts/{0}/";
    private const string FONT_REF_MAIN      = "main";
    // 上游 2025-09-30 之后提交中 shs/sarasa/maple/fzht 误被导出为同一份回退原版 ChnAXIS 的 23.6MB 包；
    // 钉选至前一次完好提交，确保全部 6 套预设均为独立真字体。
    private const string FONT_REF_GOOD_PACK = "97a4ecbd6c9d803b09b8d3bea23fbc1124f60e87";

    internal enum FontPackErrorKind
    {
        None,
        InvalidTtmp2,
        IncompatibleArch,
        AtlasLimitExceeded,
        PathTooLong
    }

    internal readonly record struct FontPackPreset
    (
        string  ID,
        string  LocalizationKey,
        string  GitRef,
        string? CNRelativePath,
        string? GlobalRelativePath
    )
    {
        public string? GetRelativePath(bool isChineseArch) =>
            isChineseArch ? CNRelativePath : GlobalRelativePath;

        public string? GetDownloadURL(bool isChineseArch)
        {
            var rel = GetRelativePath(isChineseArch);
            if (string.IsNullOrEmpty(rel))
            {
                return null;
            }

            var segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return string.Format(FONT_RAW_TEMPLATE, GitRef) + string.Join("/", segments.Select(Uri.EscapeDataString));
        }
    }

    internal readonly record struct InstalledFontPack
    (
        string ID,
        string DisplayName,
        string FolderPath,
        bool   IsPreset,
        string SourceRef
    );

    internal readonly record struct FontPackExtractResult
    (
        bool              Success,
        FontPackErrorKind ErrorKind,
        string            Detail,
        int               OffendingCount,
        int               LimitCount,
        InstalledFontPack Pack
    )
    {
        public static FontPackExtractResult Fail
        (
            FontPackErrorKind kind,
            string            detail = "",
            int               offendingCount = 0,
            int               limitCount = 0
        ) => new(false, kind, detail, offendingCount, limitCount, default);
    }

    internal static readonly FontPackPreset[] OfficialPresets =
    [
        new("hmos", "Preset.HarmonyOSSansSC", FONT_REF_MAIN,
            "HarmonyOS Sans SC/HarmonyOS Sans SC.ttmp2",
            null),
        new("shs", "Preset.SourceHanSansSCBold", FONT_REF_GOOD_PACK,
            "Source Han Sans SC Bold/Source Han Sans SC Bold.ttmp2",
            "Source Han Sans SC Bold/Source Han Sans SC Bold (Global).ttmp2"),
        new("sarasa", "Preset.SarasaMonoSCBold", FONT_REF_GOOD_PACK,
            "Sarasa Mono SC Bold/Sarasa Mono SC Bold.ttmp2",
            "Sarasa Mono SC Bold/Sarasa Mono SC Bold (Global).ttmp2"),
        new("maple", "Preset.MapleMonoCN", FONT_REF_GOOD_PACK,
            "MapleMono CN/MapleMono CN.ttmp2",
            null),
        new("fzht", "Preset.FangZhengHeiTiBold", FONT_REF_GOOD_PACK,
            "FangZhengHeiTi Bold/FangZhengHeiTi Bold.ttmp2",
            "FangZhengHeiTi Bold/FangZhengHeiTi Bold (Global).ttmp2"),
        new("simhei", "Preset.SimHeiBold", FONT_REF_MAIN,
            "SimHei Bold/SimHei Bold.ttmp2",
            "SimHei Bold/SimHei Bold (Global).ttmp2")
    ];

    internal static class FontPackFiles
    {
        public const int MAX_LOCAL_PATH_LENGTH     = 260;
        public const int MAX_CN_ATLAS_TEXTURES     = 20;
        public const int MAX_CN_SUB_TEXTURES       = 3;
        public const int MAX_GLOBAL_ATLAS_TEXTURES = 7;
        public const int MAX_LOBBY_ATLAS_TEXTURES  = 6;

        private static bool? CachedIsChineseArch;

        public static readonly string[] RequiredChineseFiles =
        [
            "common/font/chnaxis_120.fdt",
            "common/font/chnaxis_140.fdt",
            "common/font/chnaxis_180.fdt",
            "common/font/chnaxis_360.fdt",
            "common/font/font_chn_1.tex"
        ];

        public static readonly string[] RequiredGlobalFiles =
        [
            "common/font/axis_12.fdt",
            "common/font/axis_14.fdt",
            "common/font/axis_18.fdt",
            "common/font/axis_36.fdt",
            "common/font/axis_96.fdt",
            "common/font/jupiter_16.fdt",
            "common/font/jupiter_20.fdt",
            "common/font/jupiter_23.fdt",
            "common/font/jupiter_45.fdt",
            "common/font/jupiter_46.fdt",
            "common/font/jupiter_90.fdt",
            "common/font/meidinger_16.fdt",
            "common/font/meidinger_20.fdt",
            "common/font/meidinger_40.fdt",
            "common/font/miedingermid_10.fdt",
            "common/font/miedingermid_12.fdt",
            "common/font/miedingermid_14.fdt",
            "common/font/miedingermid_18.fdt",
            "common/font/miedingermid_36.fdt",
            "common/font/trumpgothic_184.fdt",
            "common/font/trumpgothic_23.fdt",
            "common/font/trumpgothic_34.fdt",
            "common/font/trumpgothic_68.fdt",
            "common/font/font1.tex",
            "common/font/font2.tex"
        ];

        private static readonly HashSet<string> GlobalFdtSet = new(
            RequiredGlobalFiles.Where(static p => p.EndsWith(".fdt", StringComparison.Ordinal)),
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> ChineseFdtSet = new(
            RequiredChineseFiles.Where(static p => p.EndsWith(".fdt", StringComparison.Ordinal)),
            StringComparer.OrdinalIgnoreCase);

        public static bool IsChineseFontArchitecture() =>
            CachedIsChineseArch ??= DalamudServices.DataManager.FileExists("common/font/chnaxis_180.fdt");

        public static string NormalizeGamePath(string path) =>
            path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();

        public static string GetFileName(string normalizedGamePath) =>
            normalizedGamePath[(normalizedGamePath.LastIndexOf('/') + 1)..];

        public static bool FitsDescriptor(string path) =>
            path.Length is > 0 and < MAX_LOCAL_PATH_LENGTH;

        public static bool IsSupportedFontPath(string normalizedPath, bool isChineseArch)
        {
            if (!normalizedPath.StartsWith("common/font/", StringComparison.Ordinal))
            {
                return false;
            }

            if (isChineseArch)
            {
                if (ChineseFdtSet.Contains(normalizedPath) || GlobalFdtSet.Contains(normalizedPath))
                {
                    return true;
                }

                if (TryParseNumberedTexture(normalizedPath, "common/font/font_chn_") is >= 1 and <= MAX_CN_ATLAS_TEXTURES)
                {
                    return true;
                }

                return TryParseNumberedTexture(normalizedPath, "common/font/font") is >= 1 and <= MAX_CN_SUB_TEXTURES;
            }

            if (GlobalFdtSet.Contains(normalizedPath))
            {
                return true;
            }

            if (normalizedPath.EndsWith("_lobby.fdt", StringComparison.Ordinal))
            {
                var baseFdt = string.Concat(normalizedPath.AsSpan(0, normalizedPath.Length - "_lobby.fdt".Length), ".fdt");
                return GlobalFdtSet.Contains(baseFdt);
            }

            if (TryParseNumberedTexture(normalizedPath, "common/font/font") is >= 1 and <= MAX_GLOBAL_ATLAS_TEXTURES)
            {
                return true;
            }

            return TryParseNumberedTexture(normalizedPath, "common/font/font_lobby") is >= 1 and <= MAX_LOBBY_ATLAS_TEXTURES;
        }

        public static bool CheckAtlasLimit
        (
            IEnumerable<string> seenGamePaths,
            bool                isChineseArch,
            out int             offendingIndex,
            out int             limit
        )
        {
            offendingIndex = 0;
            limit          = 0;

            foreach (var rawPath in seenGamePaths)
            {
                var path = NormalizeGamePath(rawPath);
                if (isChineseArch)
                {
                    if (TryParseNumberedTexture(path, "common/font/font_chn_") is { } chnIdx &&
                        chnIdx > MAX_CN_ATLAS_TEXTURES &&
                        chnIdx > offendingIndex)
                    {
                        offendingIndex = chnIdx;
                        limit          = MAX_CN_ATLAS_TEXTURES;
                    }
                    else if (TryParseNumberedTexture(path, "common/font/font") is { } subIdx &&
                             subIdx > MAX_CN_SUB_TEXTURES &&
                             subIdx > offendingIndex)
                    {
                        offendingIndex = subIdx;
                        limit          = MAX_CN_SUB_TEXTURES;
                    }
                }
                else
                {
                    if (TryParseNumberedTexture(path, "common/font/font") is { } gameIdx &&
                        gameIdx > MAX_GLOBAL_ATLAS_TEXTURES &&
                        gameIdx > offendingIndex)
                    {
                        offendingIndex = gameIdx;
                        limit          = MAX_GLOBAL_ATLAS_TEXTURES;
                    }
                    else if (TryParseNumberedTexture(path, "common/font/font_lobby") is { } lobbyIdx &&
                             lobbyIdx > MAX_LOBBY_ATLAS_TEXTURES &&
                             lobbyIdx > offendingIndex)
                    {
                        offendingIndex = lobbyIdx;
                        limit          = MAX_LOBBY_ATLAS_TEXTURES;
                    }
                }
            }

            return offendingIndex > 0;
        }

        public static IReadOnlyDictionary<string, string> ExpandRedirectRoutes
        (
            IReadOnlyDictionary<string, string> localPaths,
            bool                                isChineseArch
        )
        {
            if (isChineseArch || localPaths.Count == 0)
            {
                return localPaths;
            }

            foreach (var gamePath in localPaths.Keys)
            {
                var normalized = NormalizeGamePath(gamePath);
                if (normalized.EndsWith("_lobby.fdt", StringComparison.Ordinal) ||
                    TryParseNumberedTexture(normalized, "common/font/font_lobby").HasValue)
                {
                    return localPaths;
                }
            }

            var maxInGameAtlas = 0;
            foreach (var gamePath in localPaths.Keys)
            {
                if (TryParseNumberedTexture(NormalizeGamePath(gamePath), "common/font/font") is { } idx && idx > maxInGameAtlas)
                {
                    maxInGameAtlas = idx;
                }
            }

            if (maxInGameAtlas is 0 or > MAX_LOBBY_ATLAS_TEXTURES)
            {
                return localPaths;
            }

            var expanded = new Dictionary<string, string>(localPaths.Count * 2, StringComparer.OrdinalIgnoreCase);
            foreach (var (gamePath, localPath) in localPaths)
            {
                expanded[gamePath] = localPath;
                var normalized = NormalizeGamePath(gamePath);
                if (normalized.EndsWith(".fdt", StringComparison.Ordinal))
                {
                    var lobbyFdt = string.Concat(normalized.AsSpan(0, normalized.Length - 4), "_lobby.fdt");
                    expanded.TryAdd(lobbyFdt, localPath);
                }
                else if (TryParseNumberedTexture(normalized, "common/font/font") is >= 1 and <= MAX_LOBBY_ATLAS_TEXTURES and var texIdx)
                {
                    expanded.TryAdd($"common/font/font_lobby{texIdx}.tex", localPath);
                }
            }

            return expanded;
        }

        private static int? TryParseNumberedTexture(string normalized, string prefix)
        {
            if (!normalized.StartsWith(prefix, StringComparison.Ordinal) ||
                !normalized.EndsWith(".tex", StringComparison.Ordinal))
            {
                return null;
            }

            var digits = normalized.AsSpan(prefix.Length, normalized.Length - prefix.Length - 4);
            if (digits.IsEmpty)
            {
                return null;
            }

            foreach (var ch in digits)
            {
                if (ch is < '0' or > '9')
                {
                    return null;
                }
            }

            return int.TryParse(digits, out var value) && value > 0 ? value : null;
        }
    }

    internal sealed class FontPackStore
    {
        private const string PACK_METADATA_FILE  = "pack.json";
        private const string TTMP_MANIFEST_ENTRY = "TTMPL.mpl";
        private const string TTMP_DATA_ENTRY     = "TTMPD.mpd";

        private static readonly byte[] UTF8Bom = [0xEF, 0xBB, 0xBF];

        private readonly Lock listGate = new();

        public string RootDirectory { get; }

        private sealed class PackMetadataDTO
        {
            public string ID          { get; set; } = string.Empty;
            public string DisplayName { get; set; } = string.Empty;
            public bool   IsPreset    { get; set; }
            public string SourceRef   { get; set; } = string.Empty;
        }

        public FontPackStore(string rootDirectory)
        {
            RootDirectory = rootDirectory;
        }

        public bool PurgeStalePresetPacks(Func<string, bool>? isInUse = null, string? selectedPackID = null)
        {
            var purgedSelected = false;
            lock (listGate)
            {
                if (!Directory.Exists(RootDirectory))
                {
                    return false;
                }

                foreach (var preset in OfficialPresets)
                {
                    if (string.Equals(preset.GitRef, FONT_REF_MAIN, StringComparison.Ordinal) ||
                        isInUse?.Invoke(preset.ID) == true)
                    {
                        continue;
                    }

                    var folder = Path.Combine(RootDirectory, preset.ID);
                    if (TryReadMetadataRaw(folder, out var pack) && !IsPresetSourceValid(pack))
                    {
                        TryDeleteDirectory(folder);
                        if (string.Equals(selectedPackID, preset.ID, StringComparison.Ordinal))
                        {
                            purgedSelected = true;
                        }
                    }
                }
            }

            return purgedSelected;
        }

        public List<InstalledFontPack> ListInstalled(Func<string, bool>? isHidden = null)
        {
            lock (listGate)
            {
                List<InstalledFontPack> results = [];
                if (!Directory.Exists(RootDirectory))
                {
                    return results;
                }

                foreach (var dir in Directory.EnumerateDirectories(RootDirectory))
                {
                    var folderName = Path.GetFileName(dir);
                    if (folderName.StartsWith('.'))
                    {
                        continue;
                    }

                    if (isHidden?.Invoke(folderName) == true)
                    {
                        continue;
                    }

                    if (TryReadMetadata(dir, out var pack))
                    {
                        results.Add(pack);
                    }
                }

                return results;
            }
        }

        public bool IsInstalled(string packID)
        {
            if (string.IsNullOrWhiteSpace(packID))
            {
                return false;
            }

            var folder = Path.Combine(RootDirectory, packID);
            return TryReadMetadata(folder, out _);
        }

        public InstalledFontPack? TryGetInstalled(string packID)
        {
            if (string.IsNullOrWhiteSpace(packID))
            {
                return null;
            }

            var folder = Path.Combine(RootDirectory, packID);
            return TryReadMetadata(folder, out var pack) ? pack : null;
        }

        public Dictionary<string, string> ReadLocalRoutes(string packID, bool isChineseArch)
        {
            var routes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(packID))
            {
                return routes;
            }

            var folder = Path.Combine(RootDirectory, packID);
            if (!Directory.Exists(folder) || !TryReadMetadata(folder, out _))
            {
                return routes;
            }

            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(file);
                if (string.Equals(name, PACK_METADATA_FILE, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var gamePath = $"common/font/{name.ToLowerInvariant()}";
                if (FontPackFiles.IsSupportedFontPath(gamePath, isChineseArch))
                {
                    routes[gamePath] = Path.GetFullPath(file);
                }
            }

            return routes;
        }

        public bool ValidateInstalledRoutes
        (
            IReadOnlyDictionary<string, string> routes,
            bool                                isChineseArch,
            out FontPackErrorKind               errorKind
        )
        {
            var required = isChineseArch ? FontPackFiles.RequiredChineseFiles : FontPackFiles.RequiredGlobalFiles;
            foreach (var req in required)
            {
                if (!routes.TryGetValue(req, out var path) || !File.Exists(path))
                {
                    errorKind = FontPackErrorKind.InvalidTtmp2;
                    return false;
                }
            }

            foreach (var (_, path) in routes)
            {
                var rooted = path.Replace('\\', '/');
                if (!FontPackFiles.FitsDescriptor(rooted))
                {
                    errorKind = FontPackErrorKind.PathTooLong;
                    return false;
                }
            }

            errorKind = FontPackErrorKind.None;
            return true;
        }

        public FontPackExtractResult InstallPresetFromTtmp2
        (
            string ttmp2Path,
            string presetID,
            string displayName,
            string sourceRef,
            bool   isChineseArch
        ) =>
            ExtractAndCommit(ttmp2Path, presetID, displayName, isPreset: true, sourceRef, isChineseArch);

        public FontPackExtractResult ImportLocalTtmp2(string ttmp2Path, bool isChineseArch)
        {
            var customID = $"loc_{Guid.NewGuid().ToString("N")[..6]}";
            var fallbackName = Path.GetFileNameWithoutExtension(ttmp2Path);
            return ExtractAndCommit(ttmp2Path, customID, fallbackName, isPreset: false, string.Empty, isChineseArch);
        }

        public void DeletePack(string packID)
        {
            if (string.IsNullOrWhiteSpace(packID))
            {
                return;
            }

            lock (listGate)
            {
                var folder = Path.Combine(RootDirectory, packID);
                TryDeleteDirectory(folder);
            }
        }

        private FontPackExtractResult ExtractAndCommit
        (
            string ttmp2Path,
            string targetPackID,
            string fallbackDisplayName,
            bool   isPreset,
            string sourceRef,
            bool   isChineseArch
        )
        {
            if (!File.Exists(ttmp2Path))
            {
                return FontPackExtractResult.Fail(FontPackErrorKind.InvalidTtmp2, ttmp2Path);
            }

            Directory.CreateDirectory(RootDirectory);
            var stagingDir = Path.Combine(RootDirectory, $".tmp_{Guid.NewGuid():N}"[..13]);
            var targetDir = Path.Combine(RootDirectory, targetPackID);

            try
            {
                using var archive = ZipFile.OpenRead(ttmp2Path);
                var mplEntry = FindArchiveEntry(archive, TTMP_MANIFEST_ENTRY);
                var mpdEntry = FindArchiveEntry(archive, TTMP_DATA_ENTRY);
                if (mplEntry is null || mpdEntry is null)
                {
                    return FontPackExtractResult.Fail(FontPackErrorKind.InvalidTtmp2, TTMP_MANIFEST_ENTRY);
                }

                Dictionary<string, (long Offset, long Size)> entries;
                HashSet<string> seenPaths = new(StringComparer.OrdinalIgnoreCase);
                string manifestName;
                using (var mplStream = mplEntry.Open())
                {
                    if (!TryParseTtmpManifest(mplStream, isChineseArch, seenPaths, out entries, out manifestName, out var parseError))
                    {
                        return FontPackExtractResult.Fail(FontPackErrorKind.InvalidTtmp2, parseError);
                    }
                }

                if (FontPackFiles.CheckAtlasLimit(seenPaths, isChineseArch, out var offending, out var limit))
                {
                    return FontPackExtractResult.Fail(FontPackErrorKind.AtlasLimitExceeded, string.Empty, offending, limit);
                }

                var required = isChineseArch ? FontPackFiles.RequiredChineseFiles : FontPackFiles.RequiredGlobalFiles;
                var missing = required.Where(req => !entries.ContainsKey(req)).ToArray();
                if (missing.Length > 0)
                {
                    var looksOppositeArch = isChineseArch
                        ? seenPaths.Any(static p => p.Contains("axis_18.fdt", StringComparison.OrdinalIgnoreCase))
                        : seenPaths.Any(static p => p.Contains("chnaxis_", StringComparison.OrdinalIgnoreCase));
                    return looksOppositeArch
                        ? FontPackExtractResult.Fail(FontPackErrorKind.IncompatibleArch)
                        : FontPackExtractResult.Fail(FontPackErrorKind.InvalidTtmp2, missing[0]);
                }

                foreach (var gamePath in entries.Keys)
                {
                    var finalFilePath = Path.GetFullPath(Path.Combine(targetDir, FontPackFiles.GetFileName(gamePath))).Replace('\\', '/');
                    if (!FontPackFiles.FitsDescriptor(finalFilePath))
                    {
                        return FontPackExtractResult.Fail(FontPackErrorKind.PathTooLong);
                    }
                }

                Directory.CreateDirectory(stagingDir);
                using var mpdStream = mpdEntry.Open();
                using var memoryCopy = mpdStream.CanSeek ? null : CopyToMemoryStream(mpdStream);
                var seekableSource = (Stream?)memoryCopy ?? mpdStream;
                using var sqPack = new SqPackStream(seekableSource, PlatformId.Win32);

                foreach (var (gamePath, (offset, size)) in entries)
                {
                    if (offset < 0 || size <= 0 || offset + size > seekableSource.Length)
                    {
                        return FontPackExtractResult.Fail(FontPackErrorKind.InvalidTtmp2, gamePath);
                    }

                    var header = sqPack.GetFileMetadata(offset);
                    if (!IsValidSqPackBlock(header, offset, seekableSource.Length))
                    {
                        return FontPackExtractResult.Fail(FontPackErrorKind.InvalidTtmp2, gamePath);
                    }

                    var unpacked = sqPack.ReadFile<FileResource>(offset);
                    var destFile = Path.Combine(stagingDir, FontPackFiles.GetFileName(gamePath));
                    File.WriteAllBytes(destFile, unpacked.Data);
                }

                var displayName = isPreset || string.IsNullOrWhiteSpace(manifestName)
                    ? fallbackDisplayName
                    : manifestName;
                var metadata = new PackMetadataDTO
                {
                    ID          = targetPackID,
                    DisplayName = displayName,
                    IsPreset    = isPreset,
                    SourceRef   = sourceRef
                };
                File.WriteAllText(
                    Path.Combine(stagingDir, PACK_METADATA_FILE),
                    JsonSerializer.Serialize(metadata));

                lock (listGate)
                {
                    TryDeleteDirectory(targetDir);
                    Directory.Move(stagingDir, targetDir);
                }

                return new(
                    true,
                    FontPackErrorKind.None,
                    string.Empty,
                    0,
                    0,
                    new(targetPackID, displayName, targetDir, isPreset, sourceRef));
            }
            catch (Exception ex)
            {
                return FontPackExtractResult.Fail(FontPackErrorKind.InvalidTtmp2, ex.Message);
            }
            finally
            {
                TryDeleteDirectory(stagingDir);
            }
        }

        private static bool TryParseTtmpManifest
        (
            Stream                                           stream,
            bool                                             isChineseArch,
            HashSet<string>                                  seenPaths,
            out Dictionary<string, (long Offset, long Size)> entries,
            out string                                       packName,
            out string                                       error
        )
        {
            entries  = new(StringComparer.OrdinalIgnoreCase);
            packName = string.Empty;
            error    = string.Empty;

            using var memory = CopyToMemoryStream(stream);
            var span = memory.GetBuffer().AsSpan(0, (int)memory.Length);
            var bomOffset = span.StartsWith(UTF8Bom) ? UTF8Bom.Length : 0;
            var jsonMemory = new ReadOnlyMemory<byte>(memory.GetBuffer(), bomOffset, (int)memory.Length - bomOffset);

            using var doc = JsonDocument.Parse(jsonMemory);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Invalid JSON root";
                return false;
            }

            if (TryGetJSONProperty(doc.RootElement, "Name", out var nameElem) &&
                nameElem.ValueKind == JsonValueKind.String)
            {
                packName = nameElem.GetString()?.Trim() ?? string.Empty;
            }

            if (!TryGetJSONProperty(doc.RootElement, "SimpleModsList", out var modsList) ||
                modsList.ValueKind != JsonValueKind.Array)
            {
                error = "Missing SimpleModsList";
                return false;
            }

            foreach (var item in modsList.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !TryGetJSONProperty(item, "FullPath", out var pathProp) ||
                    pathProp.ValueKind != JsonValueKind.String ||
                    !TryGetJSONProperty(item, "ModOffset", out var offsetProp) ||
                    offsetProp.ValueKind != JsonValueKind.Number ||
                    !TryGetJSONProperty(item, "ModSize", out var sizeProp) ||
                    sizeProp.ValueKind != JsonValueKind.Number)
                {
                    continue;
                }

                var normalized = FontPackFiles.NormalizeGamePath(pathProp.GetString() ?? string.Empty);
                if (normalized.Length == 0)
                {
                    continue;
                }

                seenPaths.Add(normalized);
                if (FontPackFiles.IsSupportedFontPath(normalized, isChineseArch))
                {
                    entries[normalized] = (offsetProp.GetInt64(), sizeProp.GetInt64());
                }
            }

            return entries.Count > 0;
        }

        private static bool IsValidSqPackBlock(SqPackFileInfo info, long offset, long totalLength)
        {
            const uint MAX_RAW_FONT_BYTES = 512U * 1024U * 1024U;
            const uint MAX_BLOCK_COUNT    = 1_000_000U;

            return info.Type is FileType.Standard or FileType.Model or FileType.Texture &&
                   info.RawFileSize is > 0U and <= MAX_RAW_FONT_BYTES &&
                   info.NumberOfBlocks is > 0U and <= MAX_BLOCK_COUNT &&
                   info.Size >= 0x18U &&
                   offset + info.Size <= totalLength;
        }

        private static bool TryReadMetadata(string dir, out InstalledFontPack pack) =>
            TryReadMetadataRaw(dir, out pack) && IsPresetSourceValid(pack);

        private static bool TryReadMetadataRaw(string dir, out InstalledFontPack pack)
        {
            pack = default;
            var metaPath = Path.Combine(dir, PACK_METADATA_FILE);
            if (!File.Exists(metaPath))
            {
                return false;
            }

            try
            {
                var dto = JsonSerializer.Deserialize<PackMetadataDTO>(File.ReadAllText(metaPath));
                if (dto is null || string.IsNullOrWhiteSpace(dto.ID))
                {
                    return false;
                }

                pack = new(dto.ID, dto.DisplayName, dir, dto.IsPreset, dto.SourceRef ?? string.Empty);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPresetSourceValid(InstalledFontPack pack)
        {
            if (!pack.IsPreset)
            {
                return true;
            }

            foreach (var preset in OfficialPresets)
            {
                if (string.Equals(preset.ID, pack.ID, StringComparison.Ordinal))
                {
                    return string.Equals(preset.GitRef, FONT_REF_MAIN, StringComparison.Ordinal) ||
                           string.Equals(pack.SourceRef, preset.GitRef, StringComparison.Ordinal);
                }
            }

            return true;
        }

        private static ZipArchiveEntry? FindArchiveEntry(ZipArchive archive, string entryName) =>
            archive.GetEntry(entryName) ??
            archive.Entries.FirstOrDefault(e => string.Equals(e.FullName, entryName, StringComparison.OrdinalIgnoreCase));

        private static bool TryGetJSONProperty(JsonElement obj, string name, out JsonElement value)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        private static MemoryStream CopyToMemoryStream(Stream source)
        {
            var ms = new MemoryStream();
            source.CopyTo(ms);
            ms.Position = 0;
            return ms;
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
            }
            catch
            {
            }
        }
    }
}
