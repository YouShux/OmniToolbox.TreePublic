using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using OmniToolbox.IO;
using TreeTools.IO;

namespace OmniToolbox.TreePublic;

internal sealed class RepositoryBackupDocument
{
    public DateTime TimeUTC { get; set; }

    public List<RepositoryState> Repositories { get; set; } = [];
}

internal sealed class RepositoryCleanupStorage
{
    private const string BACKUP_PREFIX = "repo-backup-";
    private readonly string? launcherConfigPath;

    public RepositoryCleanupStorage(string directory, string? launcherConfigPath)
    {
        DirectoryPath = directory;
        this.launcherConfigPath = launcherConfigPath;
    }

    public string DirectoryPath { get; }

    public bool HasBackup => Directory.Exists(DirectoryPath) && Directory.EnumerateFiles(DirectoryPath, $"{BACKUP_PREFIX}*.json").Any();

    public string CreateBackup(IReadOnlyList<RepositoryState> states, out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var path = Path.Combine(DirectoryPath, $"{BACKUP_PREFIX}{stamp}.json");
            var document = new RepositoryBackupDocument
            {
                TimeUTC = DateTime.UtcNow,
                Repositories = states.Select(static state => state.Clone()).ToList()
            };
            AtomicFile.WriteAllText(
                path,
                JsonConvert.SerializeObject(document, OmniJson.SerializerSettings),
                new UTF8Encoding(false));

            if (!string.IsNullOrEmpty(launcherConfigPath) && File.Exists(launcherConfigPath))
            {
                File.Copy(
                    launcherConfigPath,
                    Path.Combine(DirectoryPath, $"dalamudConfig-{stamp}.json"),
                    false);
            }

            return path;
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return string.Empty;
        }
    }

    public RepositoryBackupDocument? ReadLatestBackup(out string? error)
    {
        error = null;
        try
        {
            if (!Directory.Exists(DirectoryPath))
                return null;
            var path = Directory.EnumerateFiles(DirectoryPath, $"{BACKUP_PREFIX}*.json")
                .OrderByDescending(static file => Path.GetFileName(file), StringComparer.Ordinal)
                .FirstOrDefault();
            return path is null
                ? null
                : JsonConvert.DeserializeObject<RepositoryBackupDocument>(
                    File.ReadAllText(path, Encoding.UTF8), OmniJson.SerializerSettings);
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return null;
        }
    }

}
