using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.VisualBasic.FileIO;

namespace OmniToolbox.TreePublic;

public sealed partial class DalamudDirectoryCleanup
{
    private static ScanResult Scan
    (
        string               root,
        DateTime             nowUTC,
        CancellationToken    token,
        IReadOnlySet<string> protectedPluginNames
    )
    {
        var rootDirectory = new DirectoryInfo(root);
        root = rootDirectory.ResolveLinkTarget(true)?.FullName ?? rootDirectory.FullName;
        var result = new ScanResult(Path.GetFullPath(root), [], [], protectedPluginNames);
        var rootFiles = GetFiles(result, string.Empty, token);
        AddExpired(result, rootFiles.Where(file => IsRootLog(file.Name)), Category.Logs, LOG_RETENTION_DAYS, nowUTC);
        AddCrashReports(result, rootFiles, nowUTC);
        AddExpired(result, GetFiles(result, "dalamud-mcp", token).Where(file => IsInactiveMCPTrace(file.Name)),
            Category.Logs, LOG_RETENTION_DAYS, nowUTC);
        if (HasLauncherConfigRecovery(rootFiles))
            AddExpired(result, rootFiles.Where(static file => BrokenLauncherConfigRegex().IsMatch(file.Name)),
                Category.Backups, BACKUP_RETENTION_DAYS, nowUTC);
        foreach (var group in rootFiles.Where(file => IsConfigBackup(file.Name)).GroupBy(
                     file => file.Name[..file.Name.IndexOf(".bak-", StringComparison.OrdinalIgnoreCase)],
                     StringComparer.OrdinalIgnoreCase))
            AddBackupGroup(result, group, nowUTC);
        foreach (var directory in GetDirectories(result, "backups", token))
        {
            var files = GetFiles(result, Path.GetRelativePath(root, directory.FullName), token)
                .Where(file => file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) &&
                    DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "yyyyMMddHHmmss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
            AddBackupGroup(result, files, nowUTC);
        }
        AddOrphanedPluginConfigs(result, token);

        result.Entries.Sort(static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
        return result;
    }

    private static void AddCrashReports(ScanResult result, IReadOnlyList<FileInfo> rootFiles, DateTime nowUTC)
    {
        var reports = rootFiles.Where(static file => AppCrashReportRegex().IsMatch(file.Name))
            .GroupBy(file => Path.GetFileNameWithoutExtension(file.Name), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Max(file => file.LastWriteTimeUtc))
            .ThenByDescending(group => group.Key, StringComparer.OrdinalIgnoreCase);
        var retention = LOG_RETENTION_DAYS;
        foreach (var report in reports)
        {
            if (report.Max(file => file.LastWriteTimeUtc) < nowUTC.AddDays(-retention))
                AddExpired(result, report, Category.Logs, retention, nowUTC);
            retention = OLD_CRASH_RETENTION_DAYS;
        }
    }

    private static void AddOrphanedPluginConfigs
    (
        ScanResult        result,
        CancellationToken token
    )
    {
        var installedPath = Path.Combine(result.Root, "installedPlugins");
        try
        {
            var installedNames = new DirectoryInfo(installedPath).EnumerateDirectories()
                .Select(static directory => directory.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            installedNames.UnionWith(result.ProtectedPluginNames);
            foreach (var file in GetFiles(result, "pluginConfigs", token))
            {
                if (TryGetConfigFileStem(file.Name, out var stem) &&
                    !MatchesInstalledPlugin(stem, installedNames.Contains))
                    result.Entries.Add(new(file.FullName, file.Length, file.LastWriteTimeUtc,
                        file.CreationTimeUtc, Category.PluginConfigs));
            }
            var pending = new Stack<DirectoryInfo>(GetDirectories(result, "pluginConfigs", token)
                .Where(directory => !installedNames.Contains(directory.Name)));
            while (pending.TryPop(out var directory))
            {
                token.ThrowIfCancellationRequested();
                var relativePath = Path.GetRelativePath(result.Root, directory.FullName);
                foreach (var file in GetFiles(result, relativePath, token))
                    result.Entries.Add(new(file.FullName, file.Length, file.LastWriteTimeUtc,
                        file.CreationTimeUtc, Category.PluginConfigs));
                foreach (var child in GetDirectories(result, relativePath, token))
                    pending.Push(child);
                result.Entries.Add(new(directory.FullName, 0, directory.LastWriteTimeUtc,
                    directory.CreationTimeUtc, Category.PluginConfigs, true));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            result.Errors.Add($"{installedPath}: {exception.Message}");
        }
    }

    private static void AddBackupGroup
    (
        ScanResult            result,
        IEnumerable<FileInfo> files,
        DateTime              nowUTC
    ) =>
        AddExpired(result, files.OrderByDescending(static file => file.LastWriteTimeUtc)
                .ThenByDescending(static file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Skip(MINIMUM_BACKUPS), Category.Backups, BACKUP_RETENTION_DAYS, nowUTC);

    private static void AddExpired
    (
        ScanResult            result,
        IEnumerable<FileInfo> files,
        Category              category,
        int                   days,
        DateTime              nowUTC
    )
    {
        var cutoff = nowUTC.AddDays(-days);
        foreach (var file in files)
        {
            if (file.LastWriteTimeUtc >= cutoff)
                continue;
            result.Entries.Add(new(file.FullName, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc, category));
        }
    }

    private static List<FileInfo> GetFiles
    (
        ScanResult        result,
        string            relativePath,
        CancellationToken token
    )
    {
        var files = new List<FileInfo>();
        var path = Path.Combine(result.Root, relativePath);
        if (!Directory.Exists(path))
            return files;
        try
        {
            if (!IsSafePath(result.Root, path))
                return files;
            foreach (var file in new DirectoryInfo(path).GetFiles())
            {
                token.ThrowIfCancellationRequested();
                if (IsSafePath(result.Root, file.FullName))
                    files.Add(file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            result.Errors.Add($"{path}: {exception.Message}");
        }
        return files;
    }

    private static DirectoryInfo[] GetDirectories
    (
        ScanResult        result,
        string            relativePath,
        CancellationToken token
    )
    {
        var path = Path.Combine(result.Root, relativePath);
        if (!Directory.Exists(path))
            return [];
        try
        {
            token.ThrowIfCancellationRequested();
            return IsSafePath(result.Root, path)
                ? new DirectoryInfo(path).GetDirectories().Where(directory => IsSafePath(result.Root, directory.FullName)).ToArray()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            result.Errors.Add($"{path}: {exception.Message}");
            return [];
        }
    }

    private static bool IsSafePath
    (
        string root,
        string path
    )
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        path = Path.GetFullPath(path);
        if (!path.Equals(root, StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return false;
        while (true)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return false;
            var parent = Path.GetDirectoryName(path);
            if (parent is null)
                return true;
            path = parent;
        }
    }

    private static bool IsRootLog(string name) =>
        name.Equals("argReader.log", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("aria2.log", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("patcher.log", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("output.log", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("integrityreport.txt", StringComparison.OrdinalIgnoreCase) ||
        VcdiffShimLogRegex().IsMatch(name) ||
        DalamudRootLogRegex().IsMatch(name) ||
        RotatedRootLogRegex().IsMatch(name);

    private static bool IsInactiveMCPTrace(string name)
    {
        if (!McpTraceLogRegex().IsMatch(name) ||
            !int.TryParse(name.AsSpan(6, name.IndexOf('.') - 6), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            return false;

        try
        {
            using var process = Process.GetProcessById(pid);
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static bool HasLauncherConfigRecovery(IReadOnlyList<FileInfo> rootFiles) =>
        rootFiles.Any(file => file.Name.Equals("launcherConfigV3.json", StringComparison.OrdinalIgnoreCase) && file.Length > 0) &&
        rootFiles.Any(file => file.Name.Equals("launcherConfigV3.json.bak", StringComparison.OrdinalIgnoreCase) && file.Length > 0);

    private static bool IsConfigBackup(string name) =>
        ConfigBackupRegex().IsMatch(name);

    [GeneratedRegex(@"^launcherConfigV3\.json\.broken-\d{17}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex BrokenLauncherConfigRegex();

    [GeneratedRegex(@"^dalamud_appcrash_.+\.(?:log|dmp)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex AppCrashReportRegex();

    [GeneratedRegex(@"^vcdiff-shim\d{8}\.log$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex VcdiffShimLogRegex();

    [GeneratedRegex(@"^dalamud(?:\.boot|\.injector|\.crashhandler)?\.log$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex DalamudRootLogRegex();

    [GeneratedRegex(@"^(?:dalamud(?:\.boot|\.injector|\.crashhandler)?|output|patcher|argReader|aria2)(?:\.old\.log|\.log\.\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex RotatedRootLogRegex();

    [GeneratedRegex(@"^trace-[1-9][0-9]{0,9}\.jsonl(?:\.1)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex McpTraceLogRegex();

    [GeneratedRegex(@"^(?:dalamudConfig|launcherConfigV3)\.json\.bak-\d{8}[-_]?\d{6,9}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex ConfigBackupRegex();

    private static CleanupResult DeleteSelected
    (
        ScanResult        preview,
        Candidate[]       selected,
        CancellationToken token
    )
    {
        var result = new CleanupResult();
        var current = Scan(preview.Root, DateTime.UtcNow, token, preview.ProtectedPluginNames);
        if (current.Errors.Count > 0)
        {
            result.Errors.AddRange(current.Errors);
            result.Skipped = selected.Length;
            return result;
        }

        var eligible = current.Entries.ToDictionary(static entry => entry.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in selected.OrderBy(static entry => entry.IsDirectory)
                     .ThenByDescending(static entry => entry.Path.Length))
        {
            if (token.IsCancellationRequested)
            {
                result.Cancelled = true;
                break;
            }

            try
            {
                if (!eligible.ContainsKey(entry.Path) || !IsSafePath(preview.Root, entry.Path))
                {
                    result.Skipped++;
                    continue;
                }
                if (entry.Category == Category.PluginConfigs && !IsOrphanedPluginConfig(preview, entry))
                {
                    result.Skipped++;
                    continue;
                }
                if (entry.IsDirectory)
                {
                    var directory = new DirectoryInfo(entry.Path);
                    if (!directory.Exists || directory.CreationTimeUtc != entry.CreationUTC ||
                        (directory.Attributes & FileAttributes.ReadOnly) != 0 ||
                        directory.EnumerateFileSystemInfos().Any())
                    {
                        result.Skipped++;
                        continue;
                    }
                    directory.Delete();
                    result.Deleted++;
                    continue;
                }

                var file = new FileInfo(entry.Path);
                if (!file.Exists || file.Length != entry.Length || file.LastWriteTimeUtc != entry.LastWriteUTC ||
                    file.CreationTimeUtc != entry.CreationUTC || (file.Attributes & FileAttributes.ReadOnly) != 0)
                {
                    result.Skipped++;
                    continue;
                }

                using (file.Open(FileMode.Open, FileAccess.Read, FileShare.None))
                {
                }
                FileSystem.DeleteFile(entry.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin,
                    UICancelOption.ThrowException);
                result.Deleted++;
                result.Bytes += entry.Length;
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                break;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                result.Errors.Add($"{entry.Path}: {exception.Message}");
            }
        }
        return result;
    }

    private static bool IsOrphanedPluginConfig
    (
        ScanResult result,
        Candidate  entry
    )
    {
        var installedPath = Path.Combine(result.Root, "installedPlugins");
        if (!Directory.Exists(installedPath))
            return false;

        var relativePath = Path.GetRelativePath(Path.Combine(result.Root, "pluginConfigs"), entry.Path);
        var separator = relativePath.IndexOf(Path.DirectorySeparatorChar);
        if (separator < 0 && !entry.IsDirectory)
            return TryGetConfigFileStem(relativePath, out var stem) &&
                   !MatchesInstalledPlugin(stem, name => IsInstalledPluginName(result, installedPath, name));

        var directoryName = separator >= 0 ? relativePath[..separator] : relativePath;
        return !IsInstalledPluginName(result, installedPath, directoryName);
    }

    private static bool IsInstalledPluginName
    (
        ScanResult result,
        string     installedPath,
        string     name
    ) =>
        result.ProtectedPluginNames.Contains(name) || Directory.Exists(Path.Combine(installedPath, name));

    private static bool TryGetConfigFileStem
    (
        string     fileName,
        out string stem
    )
    {
        var suffix = fileName.IndexOf(".json", StringComparison.OrdinalIgnoreCase);
        if (suffix <= 0)
        {
            stem = string.Empty;
            return false;
        }
        stem = fileName[..suffix];
        return true;
    }

    // 兼容插件在 pluginConfigs 根目录写入的 <InternalName>.<suffix>.json 副档配置（如 BossModReborn.standard.json）
    private static bool MatchesInstalledPlugin
    (
        string             stem,
        Func<string, bool> isInstalled
    )
    {
        if (isInstalled(stem))
            return true;
        var length = stem.LastIndexOf('.');
        while (length > 0)
        {
            if (isInstalled(stem[..length]))
                return true;
            length = stem.LastIndexOf('.', length - 1);
        }
        return false;
    }

    #region 常量

    private const int LOG_RETENTION_DAYS = 30;

    private const int OLD_CRASH_RETENTION_DAYS = 7;

    private const int BACKUP_RETENTION_DAYS = 90;

    private const int MINIMUM_BACKUPS = 3;

    #endregion
}
