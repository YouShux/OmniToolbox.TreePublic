using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using System.Threading.Tasks;
using Lumina.Excel;
using OmenTools;
using OmenTools.OmenService;
using OmniToolbox.IO;
using TreeTools.IO;
using LuminaStatus = Lumina.Excel.Sheets.Status;
using static OmniToolbox.TreePublic.MitigationMonitor;

namespace OmniToolbox.TreePublic;

public sealed partial class MitigationMonitor
{
    internal sealed class MitigationReplayStore
    {
        private static readonly JsonSerializerOptions JSONOptions = new()
        {
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly JsonSerializerOptions CompactJSONOptions = new()
        {
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter() }
        };

        public static string SerializeHistoryStore(IReadOnlyList<MitigationCombatHistory> items)
        {
            var store = new HistoryStoreDto
            {
                Version = HISTORY_STORE_VERSION,
                SavedUTC = DateTime.UtcNow,
                Items = new List<ReplayDto>(items.Count)
            };
            foreach (var item in items)
            {
                if (item.Records.Length == 0)
                {
                    continue;
                }

                var dto = ToDTO(item);
                dto.Key = item.Key;
                store.Items.Add(dto);
            }

            return JsonSerializer.Serialize(store, CompactJSONOptions);
        }

        public static MitigationCombatHistory[] DeserializeHistoryStore(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return [];
            }

            var store = JsonSerializer.Deserialize<HistoryStoreDto>(content, CompactJSONOptions);
            if (store == null || store.Version != HISTORY_STORE_VERSION || store.Items == null)
            {
                throw new InvalidDataException("Unsupported or empty mitigation history store.");
            }

            var result = new List<MitigationCombatHistory>(Math.Min(store.Items.Count, MAX_HISTORY_STORE_ITEMS));
            var usedKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dto in store.Items)
            {
                if (result.Count >= MAX_HISTORY_STORE_ITEMS)
                {
                    break;
                }

                if (!TryCreateHistory(dto, out var history, out _))
                {
                    continue;
                }

                var key = !string.IsNullOrWhiteSpace(dto?.Key) && dto.Key.Length <= 64 && usedKeys.Add(dto.Key)
                    ? dto.Key
                    : $"P{Guid.NewGuid():N}";
                usedKeys.Add(key);
                result.Add(history with { Key = key });
            }

            return [.. result];
        }

        public string Export(MitigationCombatHistory history)
        {
            if (history.Records.Length == 0)
                throw new InvalidDataException("The replay has no records to export.");
            Directory.CreateDirectory(ExportDirectory);
            var path = EnsureUniquePath(Path.Combine(ExportDirectory, BuildFileName(history)));
            File.WriteAllText(path, JsonSerializer.Serialize(ToDTO(history), JSONOptions), Encoding.UTF8);
            return path;
        }

        public MitigationCombatHistory Import(string path)
        {
            var dto = JsonSerializer.Deserialize<ReplayDto>(File.ReadAllText(path, Encoding.UTF8), JSONOptions);
            if (TryCreateHistory(dto, out var history, out var error))
                return history;
            throw new InvalidDataException(error);
        }

        public string[] GetImportableFiles()
        {
            if (!Directory.Exists(ExportDirectory))
                return [];
            var files = Directory.GetFiles(ExportDirectory, $"*{EXPORT_EXTENSION}");
            Array.Sort(files, static (left, right) =>
                File.GetLastWriteTimeUtc(right).CompareTo(File.GetLastWriteTimeUtc(left)));
            return files;
        }

        public string ExportDirectory => OmniStoragePaths.GetTreeHouseModuleExportsDirectory(
            DalamudServices.PluginInterface.GetPluginConfigDirectory(),
            nameof(MitigationMonitor));

        private static ReplayDto ToDTO(MitigationCombatHistory history)
        {
            var dto = new ReplayDto
            {
                Version = EXPORT_VERSION,
                ExportedUTC = DateTime.UtcNow,
                ZoneName = history.ZoneName,
                StartUTC = history.StartUTC,
                EndUTC = history.EndUTC,
                ElapsedLabel = history.ElapsedLabel
            };
            foreach (var record in history.Records)
            {
                var recordDTO = new RecordDto
                {
                    Kind = record.Kind,
                    TimestampUTC = record.TimestampUTC,
                    Elapsed = record.Elapsed,
                    ActionName = record.ActionName,
                    SourceName = record.SourceName,
                    TargetName = record.TargetName,
                    TargetShortName = record.TargetShortName,
                    TargetJobName = record.TargetJobName,
                    TargetJobRowID = record.TargetJobRowID,
                    SourceKind = record.SourceKind,
                    Damage = record.Damage,
                    DamageKind = record.DamageKind,
                    Blocked = record.Blocked,
                    Parried = record.Parried,
                    Missed = record.Missed,
                    Invulnerable = record.Invulnerable,
                    MitigationPercent = record.MitigationPercent,
                    ShieldValue = record.ShieldValue,
                    CurrentHp = record.CurrentHp
                };
                foreach (var status in record.Statuses)
                {
                    recordDTO.Statuses.Add(new()
                    {
                        StatusID = status.StatusID,
                        Name = status.Name,
                        IconID = status.IconID,
                        RemainingSeconds = status.RemainingSeconds,
                        Value = status.Value,
                        StackCount = status.StackCount,
                        Category = status.Category,
                        Useful = status.Useful,
                        AffectsPercent = status.AffectsPercent
                    });
                }

                dto.Records.Add(recordDTO);
            }

            return dto;
        }

        private static bool TryCreateHistory
        (
            ReplayDto?                  dto,
            out MitigationCombatHistory history,
            out string                  error
        )
        {
            history = default;
            error   = string.Empty;
            if (dto == null || dto.Version != EXPORT_VERSION)
            {
                error = "Unsupported or empty replay file.";
                return false;
            }

            if (dto.Records is not { Count: > 0 } || dto.Records.Count > MAX_REPLAY_RECORDS)
            {
                error = "Replay record count is invalid.";
                return false;
            }

            var statusSheet = DalamudServices.DataManager?.GetExcelSheet<LuminaStatus>();
            var records = new MitigationRecord[dto.Records.Count];
            for (var index = 0; index < records.Length; index++)
            {
                if (!TryCreateRecord(dto.Records[index], statusSheet, out records[index]))
                {
                    error = $"Replay record {index + 1} is invalid.";
                    return false;
                }
            }

            records = [.. records.OrderBy(static record => record.TimestampUTC)];
            var startUTC = dto.StartUTC == default ? records[0].TimestampUTC : dto.StartUTC;
            var endUTC = dto.EndUTC == default ? records[^1].TimestampUTC : dto.EndUTC;
            if (startUTC == default || endUTC == default || endUTC < startUTC)
            {
                error = "Replay timestamps are invalid.";
                return false;
            }

            history = new(
                $"I{Guid.NewGuid():N}",
                records,
                startUTC,
                endUTC,
                string.IsNullOrWhiteSpace(dto.ElapsedLabel)
                    ? MitigationText.FormatElapsed(endUTC - startUTC)
                    : dto.ElapsedLabel,
                string.IsNullOrWhiteSpace(dto.ZoneName)
                    ? OmniLoc.Get("Feature.MitigationMonitor.History.Imported")
                    : dto.ZoneName);
            return true;
        }

        private static bool TryCreateRecord
        (
            RecordDto?                 dto,
            ExcelSheet<LuminaStatus>?  statusSheet,
            out MitigationRecord       record
        )
        {
            record = default;
            if (dto == null ||
                !Enum.IsDefined(dto.Kind) ||
                !Enum.IsDefined(dto.SourceKind) ||
                !Enum.IsDefined(dto.DamageKind) ||
                dto.TimestampUTC == default ||
                !float.IsFinite(dto.MitigationPercent) ||
                dto.Statuses == null ||
                dto.Statuses.Count > MAX_STATUSES_PER_RECORD ||
                !HasValidText(dto.ActionName) ||
                !HasValidText(dto.SourceName) ||
                !HasValidText(dto.TargetName) ||
                !HasValidText(dto.TargetShortName) ||
                !HasValidText(dto.TargetJobName))
            {
                return false;
            }

            var statuses = new ActiveMitigation[dto.Statuses.Count];
            for (var index = 0; index < statuses.Length; index++)
            {
                var status = dto.Statuses[index];
                if (status == null ||
                    !Enum.IsDefined(status.Category) ||
                    !float.IsFinite(status.RemainingSeconds) ||
                    !HasValidText(status.Name))
                {
                    return false;
                }

                var iconID = status.IconID;
                var stackCount = Math.Max(1, status.StackCount);
                if (status.StatusID != 0 && statusSheet?.GetRowOrDefault(status.StatusID) is { } statusRow)
                {
                    (stackCount, iconID) = MitigationSnapshotBuilder.ResolveStatusDisplay(
                        statusRow.Icon,
                        statusRow.MaxStacks,
                        stackCount);
                }

                statuses[index] = new(
                    status.StatusID,
                    status.Name,
                    iconID,
                    MathF.Max(0f, status.RemainingSeconds),
                    status.Value,
                    stackCount,
                    status.Category,
                    status.Useful,
                    status.AffectsPercent);
            }

            record = new(
                dto.Kind,
                dto.TimestampUTC,
                dto.Elapsed,
                dto.ActionName,
                dto.SourceName,
                0,
                dto.TargetName,
                dto.TargetShortName,
                dto.TargetJobName,
                dto.TargetJobRowID,
                dto.SourceKind,
                dto.Damage,
                dto.DamageKind,
                dto.Blocked,
                dto.Parried,
                dto.Missed,
                dto.Invulnerable,
                dto.MitigationPercent,
                statuses,
                dto.ShieldValue,
                dto.CurrentHp);
            return true;
        }

        private static bool HasValidText(string? text) => text is { Length: <= MAX_TEXT_LENGTH };

        private static string BuildFileName(MitigationCombatHistory history)
        {
            var timestamp = history.StartUTC.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var zoneName = SanitizeFileName(string.IsNullOrWhiteSpace(history.ZoneName)
                ? OmniLoc.Get("Feature.MitigationMonitor.History.UnknownZone")
                : history.ZoneName);
            var elapsed = SanitizeFileName(string.IsNullOrWhiteSpace(history.ElapsedLabel) ? "00_00" : history.ElapsedLabel);
            return $"{timestamp}_{zoneName}_{elapsed}{EXPORT_EXTENSION}";
        }

        private static string EnsureUniquePath(string path)
        {
            if (!File.Exists(path))
            {
                return path;
            }

            var directory = Path.GetDirectoryName(path) ?? string.Empty;
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.EndsWith(".omni-mitigation", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^".omni-mitigation".Length];
            }

            for (var index = 2; index < 1000; index++)
            {
                var candidate = Path.Combine(directory, $"{name}_{index}{EXPORT_EXTENSION}");
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return Path.Combine(directory, $"{name}_{DateTime.UtcNow.Ticks:X}{EXPORT_EXTENSION}");
        }

        private static string SanitizeFileName(string text)
        {
            var invalidCharacters = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(text.Length);
            foreach (var character in text)
            {
                builder.Append(Array.IndexOf(invalidCharacters, character) >= 0 ? '_' : character);
            }

            var result = builder.ToString().Trim();
            return string.IsNullOrWhiteSpace(result)
                ? OmniLoc.Get("Feature.MitigationMonitor.History.Unnamed")
                : result;
        }

        private sealed class HistoryStoreDto
        {
            public int Version { get; set; } = HISTORY_STORE_VERSION;

            public DateTime SavedUTC { get; set; }

            public List<ReplayDto> Items { get; set; } = [];
        }

        private sealed class ReplayDto
        {
            public int Version { get; set; } = EXPORT_VERSION;

            public string? Key { get; set; }

            public DateTime ExportedUTC { get; set; }

            public string ZoneName { get; set; } = string.Empty;

            public DateTime StartUTC { get; set; }

            public DateTime EndUTC { get; set; }

            public string ElapsedLabel { get; set; } = string.Empty;

            public List<RecordDto?> Records { get; set; } = [];
        }

        private sealed class RecordDto
        {
            public MitigationRecordKind Kind { get; set; }

            public DateTime TimestampUTC { get; set; }

            public TimeSpan Elapsed { get; set; }

            public string ActionName { get; set; } = string.Empty;

            public string SourceName { get; set; } = string.Empty;

            public string TargetName { get; set; } = string.Empty;

            public string TargetShortName { get; set; } = string.Empty;

            public string TargetJobName { get; set; } = string.Empty;

            public uint TargetJobRowID { get; set; }

            public DamageSourceKind SourceKind { get; set; }

            public uint Damage { get; set; }

            public DamageKind DamageKind { get; set; }

            public bool Blocked { get; set; }

            public bool Parried { get; set; }

            public bool Missed { get; set; }

            public bool Invulnerable { get; set; }

            public float MitigationPercent { get; set; }

            public List<ActiveMitigationDto?> Statuses { get; set; } = [];

            public uint ShieldValue { get; set; }

            public uint CurrentHp { get; set; }
        }

        private sealed class ActiveMitigationDto
        {
            public uint StatusID { get; set; }

            public string Name { get; set; } = string.Empty;

            public uint IconID { get; set; }

            public float RemainingSeconds { get; set; }

            public int Value { get; set; }

            public int StackCount { get; set; }

            public MitigationStatusCategory Category { get; set; }

            public bool Useful { get; set; }

            public bool AffectsPercent { get; set; }
        }

        #region 常量

        private const int EXPORT_VERSION = 1;

        private const int HISTORY_STORE_VERSION = 1;

        private const int MAX_HISTORY_STORE_ITEMS = 300;

        private const int MAX_REPLAY_RECORDS = 100_000;

        private const int MAX_STATUSES_PER_RECORD = 64;

        private const int MAX_TEXT_LENGTH = 4096;

        private const string EXPORT_EXTENSION = ".omni-mitigation.json";

        #endregion
    }

    internal sealed class MitigationHistoryStorage : IAsyncDisposable
    {
        private readonly string directory;
        private readonly string filePath;
        private readonly MitigationCombatLog combatLog;
        private readonly Channel<MitigationCombatHistory[]> pendingSaves =
            Channel.CreateBounded<MitigationCombatHistory[]>(new BoundedChannelOptions(1)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest,
                AllowSynchronousContinuations = false
            });
        private readonly TaskCompletionSource initialization = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public MitigationHistoryStorage(string directory, MitigationCombatLog combatLog)
        {
            this.directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            filePath = Path.Combine(this.directory, HISTORY_FILE_NAME);
            this.combatLog = combatLog;
            Completion = Task.Run(ProcessAsync);
        }

        public Task Initialization => initialization.Task;

        public Task Completion { get; }

        public void EnqueueSave(MitigationCombatHistory[] snapshot) =>
            pendingSaves.Writer.TryWrite(snapshot);

        public void Stop() => pendingSaves.Writer.TryComplete();

        public async ValueTask DisposeAsync()
        {
            Stop();
            await Completion.ConfigureAwait(false);
        }

        private async Task ProcessAsync()
        {
            try
            {
                await LoadExistingAsync().ConfigureAwait(false);
                initialization.TrySetResult();
            }
            catch (Exception exception)
            {
                DalamudServices.PluginLog.Warning(exception, "[MitigationMonitor] 读取历史减伤回放失败。");
                initialization.TrySetResult();
            }

            MitigationCombatHistory[]? latest = null;
            while (await pendingSaves.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (pendingSaves.Reader.TryRead(out var next))
                    latest = next;

                await Task.Delay(250).ConfigureAwait(false);
                while (pendingSaves.Reader.TryRead(out var newer))
                    latest = newer;

                if (latest is not null)
                {
                    await SaveSnapshotAsync(latest).ConfigureAwait(false);
                    latest = null;
                }
            }

            while (pendingSaves.Reader.TryRead(out var finalSnapshot))
                latest = finalSnapshot;
            if (latest is not null)
                await SaveSnapshotAsync(latest).ConfigureAwait(false);
        }

        private async Task LoadExistingAsync()
        {
            var root = new DirectoryInfo(directory);
            if (root.Exists && (root.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Mitigation history directory is a reparse point.");
            if (!File.Exists(filePath))
                return;
            if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Mitigation history file is a reparse point.");

            await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, useAsync: true);
            if (stream.Length is <= 0 or > MAX_HISTORY_FILE_BYTES)
                throw new InvalidDataException("Mitigation history file size is invalid.");

            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes).ConfigureAwait(false);
            var loaded = MitigationReplayStore.DeserializeHistoryStore(Encoding.UTF8.GetString(bytes));
            if (loaded.Length > 0)
                combatLog.LoadPersistedHistory(loaded);
        }

        private async Task SaveSnapshotAsync(MitigationCombatHistory[] snapshot)
        {
            try
            {
                var root = new DirectoryInfo(directory);
                if (root.Exists && (root.Attributes & FileAttributes.ReparsePoint) != 0)
                    return;
                root.Create();
                if (File.Exists(filePath) && (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                    return;

                var content = MitigationReplayStore.SerializeHistoryStore(snapshot);
                if (Encoding.UTF8.GetByteCount(content) > MAX_HISTORY_FILE_BYTES)
                {
                    DalamudServices.PluginLog.Warning("[MitigationMonitor] 历史减伤回放体积超出上限，跳过持久化。");
                    return;
                }

                await AtomicFile.WriteAllTextAsync(filePath, content, Encoding.UTF8).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                DalamudServices.PluginLog.Warning(exception, "[MitigationMonitor] 保存历史减伤回放失败。");
            }
        }

        #region 常量

        private const string HISTORY_FILE_NAME = "history.json";

        private const int MAX_HISTORY_FILE_BYTES = 32 * 1024 * 1024;

        #endregion
    }

}
