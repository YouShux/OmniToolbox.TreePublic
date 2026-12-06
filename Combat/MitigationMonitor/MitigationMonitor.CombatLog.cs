using System.Globalization;
using System.Threading;
using Dalamud.Game.ClientState.Conditions;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using LuminaTerritoryType = Lumina.Excel.Sheets.TerritoryType;
using static OmniToolbox.TreePublic.MitigationMonitor;

namespace OmniToolbox.TreePublic;

public sealed partial class MitigationMonitor
{
    internal sealed class MitigationCombatLog(int replaySaveCount)
    {
        private readonly object                             syncRoot                       = new();
        private readonly List<MitigationRecord>             records                        = new(256);
        private readonly List<MitigationCombatHistory>      history                        = new(40);
        private readonly Dictionary<uint, MitigationRecord> lastDamageByTarget             = [];
        private readonly HashSet<uint>                      deadTargets                    = [];
        private Action<MitigationCombatHistory[]>?          onHistoryChanged;
        private DateTime?                                   combatStartUTC;
        private string                                      combatZoneName                 = string.Empty;
        private long                                        recordsVersion;
        private long                                        historyVersion;
        private int                                         replaySaveCount                = Math.Clamp(replaySaveCount, 1, 300);
        private bool                                        suppressRecordsUntilNextCombat;
        private bool                                        sawOutOfCombatAfterWipe;

        public long RecordsVersion => Interlocked.Read(ref recordsVersion);

        public long HistoryVersion => Interlocked.Read(ref historyVersion);

        public void SetHistoryChangedHandler(Action<MitigationCombatHistory[]>? handler)
        {
            lock (syncRoot)
            {
                onHistoryChanged = handler;
            }
        }

        public void LoadPersistedHistory(IReadOnlyList<MitigationCombatHistory> persisted)
        {
            if (persisted.Count == 0)
            {
                return;
            }

            MitigationCombatHistory[]? snapshot = null;
            Action<MitigationCombatHistory[]>? handler = null;
            lock (syncRoot)
            {
                var changed = false;
                foreach (var item in persisted)
                {
                    if (item.Records.Length == 0 || HasMatchingReplayNoLock(item))
                    {
                        continue;
                    }

                    history.Add(item);
                    changed = true;
                }

                if (!changed)
                {
                    return;
                }

                history.Sort(static (left, right) => right.EndUTC.CompareTo(left.EndUTC));
                historyVersion++;
                var trimmed = TrimHistoryNoLock();
                if (trimmed)
                {
                    snapshot = history.ToArray();
                    handler  = onHistoryChanged;
                }
            }

            if (snapshot is not null)
            {
                handler?.Invoke(snapshot);
            }
        }

        public bool ShouldSuppressWrites()
        {
            lock (syncRoot)
            {
                var inCombat = DalamudServices.Condition[ConditionFlag.InCombat];
                if (suppressRecordsUntilNextCombat && !inCombat)
                {
                    sawOutOfCombatAfterWipe = true;
                }

                if (IsTransitionOrCutscene())
                {
                    return true;
                }

                if (!suppressRecordsUntilNextCombat)
                {
                    return false;
                }

                if (!inCombat || !sawOutOfCombatAfterWipe)
                {
                    return true;
                }

                suppressRecordsUntilNextCombat = false;
                sawOutOfCombatAfterWipe        = false;
                return false;
            }
        }

        public void AddDamage(MitigationRecord record)
        {
            lock (syncRoot)
            {
                combatStartUTC ??= record.TimestampUTC;
                if (string.IsNullOrEmpty(combatZoneName))
                {
                    combatZoneName = GetCurrentZoneDisplayName();
                }

                record = record with
                {
                    Elapsed = record.TimestampUTC - combatStartUTC.Value
                };
                AddRecordNoLock(record);
                if (!record.Missed && !record.Invulnerable)
                {
                    lastDamageByTarget[record.TargetEntityID] = record;
                }
            }
        }

        public void UpdateFriendly
        (
            FriendlySnapshot target,
            DateTime         now
        )
        {
            lock (syncRoot)
            {
                if (target.IsAlive)
                {
                    deadTargets.Remove(target.EntityID);
                    return;
                }

                if (!deadTargets.Add(target.EntityID))
                {
                    return;
                }

                var record = lastDamageByTarget.TryGetValue(target.EntityID, out var lastDamage)
                    ? lastDamage with
                    {
                        Kind = MitigationRecordKind.Defeated,
                        TimestampUTC = now,
                        Elapsed = GetElapsedNoLock(now),
                        ActionName = BuildDefeatedActionName(lastDamage)
                    }
                    : new(
                        MitigationRecordKind.Defeated,
                        now,
                        GetElapsedNoLock(now),
                        string.Format(
                            CultureInfo.CurrentCulture,
                            OmniLoc.Get("Feature.MitigationMonitor.Record.DefeatedGeneric"),
                            MitigationText.BuildTargetName(target.JobName, target.TargetName)),
                        string.Empty,
                        target.EntityID,
                        target.TargetName,
                        target.TargetShortName,
                        target.JobName,
                        target.JobRowID,
                        DamageSourceKind.Skill,
                        0,
                        DamageKind.Special,
                        false,
                        false,
                        false,
                        false,
                        0f,
                        [],
                        target.ShieldValue,
                        target.CurrentHp);
                AddRecordNoLock(record);
            }
        }

        public void RecordWipe(DateTime now)
        {
            MitigationCombatHistory[]? snapshot = null;
            Action<MitigationCombatHistory[]>? handler = null;
            lock (syncRoot)
            {
                if (records.Count == 0)
                {
                    ClearCurrentNoLock();
                    return;
                }

                var hasWipeRecord = false;
                foreach (var record in records)
                {
                    if (record.Kind == MitigationRecordKind.Wipe)
                    {
                        hasWipeRecord = true;
                        break;
                    }
                }

                if (!hasWipeRecord)
                {
                    AddRecordNoLock(new(
                        MitigationRecordKind.Wipe,
                        now,
                        GetElapsedNoLock(now),
                        OmniLoc.Get("Feature.MitigationMonitor.Record.Wipe"),
                        string.Empty,
                        0,
                        string.Empty,
                        string.Empty,
                        string.Empty,
                        0,
                        DamageSourceKind.Skill,
                        0,
                        DamageKind.Special,
                        false,
                        false,
                        false,
                        false,
                        0f,
                        [],
                        0,
                        0));
                }

                suppressRecordsUntilNextCombat = true;
                sawOutOfCombatAfterWipe        = false;
                if (FinalizeCurrentNoLock(now))
                {
                    snapshot = history.ToArray();
                    handler  = onHistoryChanged;
                }
            }

            if (snapshot is not null)
            {
                handler?.Invoke(snapshot);
            }
        }

        public void RecordDutyCompleted(DateTime now)
        {
            MitigationCombatHistory[]? snapshot = null;
            Action<MitigationCombatHistory[]>? handler = null;
            lock (syncRoot)
            {
                if (records.Count == 0)
                {
                    ClearCurrentNoLock();
                    return;
                }

                suppressRecordsUntilNextCombat = true;
                sawOutOfCombatAfterWipe        = !DalamudServices.Condition[ConditionFlag.InCombat];
                if (FinalizeCurrentNoLock(now))
                {
                    snapshot = history.ToArray();
                    handler  = onHistoryChanged;
                }
            }

            if (snapshot is not null)
            {
                handler?.Invoke(snapshot);
            }
        }

        public void FinalizeAndClearRealtime(DateTime now)
        {
            MitigationCombatHistory[]? snapshot = null;
            Action<MitigationCombatHistory[]>? handler = null;
            lock (syncRoot)
            {
                if (FinalizeCurrentNoLock(now))
                {
                    snapshot = history.ToArray();
                    handler  = onHistoryChanged;
                }
                else
                {
                    ClearCurrentNoLock();
                }

                suppressRecordsUntilNextCombat = false;
                sawOutOfCombatAfterWipe        = false;
            }

            if (snapshot is not null)
            {
                handler?.Invoke(snapshot);
            }
        }

        public void SetReplaySaveCount(int value)
        {
            MitigationCombatHistory[]? snapshot = null;
            Action<MitigationCombatHistory[]>? handler = null;
            lock (syncRoot)
            {
                replaySaveCount = Math.Clamp(value, 1, 300);
                if (TrimHistoryNoLock())
                {
                    snapshot = history.ToArray();
                    handler  = onHistoryChanged;
                }
            }

            if (snapshot is not null)
            {
                handler?.Invoke(snapshot);
            }
        }

        public long CopyRecords
        (
            string?                historyKey,
            long                   knownVersion,
            List<MitigationRecord> destination
        )
        {
            lock (syncRoot)
            {
                var version = historyKey == null ? recordsVersion : historyVersion;
                if (version == knownVersion)
                {
                    return version;
                }

                destination.Clear();
                if (historyKey == null)
                {
                    for (var index = records.Count - 1; index >= 0; index--)
                    {
                        destination.Add(records[index]);
                    }

                    return version;
                }

                var item = FindHistoryNoLock(historyKey);
                if (item.HasValue)
                {
                    for (var index = item.Value.Records.Length - 1; index >= 0; index--)
                    {
                        destination.Add(item.Value.Records[index]);
                    }
                }

                return version;
            }
        }

        public long CopyHistory
        (
            long                          knownVersion,
            List<MitigationCombatHistory> destination
        )
        {
            lock (syncRoot)
            {
                if (historyVersion == knownVersion)
                {
                    return historyVersion;
                }

                destination.Clear();
                destination.AddRange(history);
                return historyVersion;
            }
        }

        public string? AddImported(MitigationCombatHistory item)
        {
            string? key;
            MitigationCombatHistory[]? snapshot = null;
            Action<MitigationCombatHistory[]>? handler = null;
            lock (syncRoot)
            {
                foreach (var existing in history)
                {
                    if (existing.MatchesReplay(item))
                        return existing.Key;
                }
                if (history.Count >= replaySaveCount)
                    return null;

                history.Insert(0, item);
                historyVersion++;
                key      = item.Key;
                snapshot = history.ToArray();
                handler  = onHistoryChanged;
            }

            if (snapshot is not null)
            {
                handler?.Invoke(snapshot);
            }

            return key;
        }

        public void ClearRealtime()
        {
            lock (syncRoot)
            {
                ClearCurrentNoLock();
                suppressRecordsUntilNextCombat = false;
                sawOutOfCombatAfterWipe        = false;
            }
        }

        public void ClearAll()
        {
            MitigationCombatHistory[]? snapshot = null;
            Action<MitigationCombatHistory[]>? handler = null;
            lock (syncRoot)
            {
                var hadHistory = history.Count > 0;
                ClearCurrentNoLock();
                history.Clear();
                historyVersion++;
                suppressRecordsUntilNextCombat = false;
                sawOutOfCombatAfterWipe        = false;
                if (hadHistory)
                {
                    snapshot = [];
                    handler  = onHistoryChanged;
                }
            }

            if (snapshot is not null)
            {
                handler?.Invoke(snapshot);
            }
        }

        private void AddRecordNoLock(MitigationRecord record)
        {
            records.Add(record);
            recordsVersion++;
        }

        private bool FinalizeCurrentNoLock(DateTime now)
        {
            if (records.Count == 0)
            {
                return false;
            }

            var snapshot = records.ToArray();
            var ticks = now.Ticks;
            var key = ticks.ToString("X", CultureInfo.InvariantCulture);
            while (FindHistoryNoLock(key).HasValue)
            {
                ticks++;
                key = ticks.ToString("X", CultureInfo.InvariantCulture);
            }

            var startUTC = combatStartUTC ?? snapshot[0].TimestampUTC;
            var endUTC = now < startUTC ? snapshot[^1].TimestampUTC : now;
            if (endUTC < startUTC)
            {
                endUTC = startUTC;
            }

            var zoneName = string.IsNullOrWhiteSpace(combatZoneName)
                ? GetCurrentZoneDisplayName()
                : combatZoneName;
            history.Insert(0, new(
                key,
                snapshot,
                startUTC,
                endUTC,
                MitigationText.FormatElapsed(endUTC - startUTC),
                zoneName));
            historyVersion++;
            TrimHistoryNoLock();
            ClearCurrentNoLock();
            return true;
        }

        private bool TrimHistoryNoLock()
        {
            var changed = false;
            while (history.Count > replaySaveCount)
            {
                history.RemoveAt(history.Count - 1);
                changed = true;
            }

            if (changed)
            {
                historyVersion++;
            }

            return changed;
        }

        private bool HasMatchingReplayNoLock(MitigationCombatHistory candidate)
        {
            foreach (var existing in history)
            {
                if (existing.Key == candidate.Key || existing.MatchesReplay(candidate))
                {
                    return true;
                }
            }

            return false;
        }

        private void ClearCurrentNoLock()
        {
            records.Clear();
            recordsVersion++;
            lastDamageByTarget.Clear();
            deadTargets.Clear();
            combatStartUTC = null;
            combatZoneName = string.Empty;
        }

        private TimeSpan GetElapsedNoLock(DateTime now)
        {
            combatStartUTC ??= now;
            if (string.IsNullOrEmpty(combatZoneName))
            {
                combatZoneName = GetCurrentZoneDisplayName();
            }

            return now - combatStartUTC.Value;
        }

        private MitigationCombatHistory? FindHistoryNoLock(string key)
        {
            foreach (var item in history)
            {
                if (item.Key == key)
                {
                    return item;
                }
            }

            return null;
        }

        private static string BuildDefeatedActionName(MitigationRecord record) =>
            string.Format(
                CultureInfo.CurrentCulture,
                OmniLoc.Get("Feature.MitigationMonitor.Record.DefeatedBy"),
                MitigationText.BuildTargetName(record.TargetJobName, record.TargetName),
                record.ActionName,
                record.Damage,
                MitigationText.GetDamageKindText(record.DamageKind));

        private static bool IsTransitionOrCutscene()
        {
            var condition = DalamudServices.Condition;
            return condition.IsBetweenAreas ||
                   condition.IsWatchingCutscene ||
                   condition[ConditionFlag.OccupiedInCutSceneEvent];
        }

        private static string GetCurrentZoneDisplayName()
        {
            var territoryID = DalamudServices.ClientState.TerritoryType;
            if (territoryID == 0 || !LuminaGetter.TryGetRow<LuminaTerritoryType>(territoryID, out var row))
            {
                return territoryID == 0 ? string.Empty : $"#{territoryID}";
            }

            var contentName = row.ContentFinderCondition.ValueNullable?.Name.ToString() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(contentName))
            {
                return contentName;
            }

            var placeName = row.PlaceName.ValueNullable?.Name.ToString() ?? string.Empty;
            return string.IsNullOrWhiteSpace(placeName) ? $"#{territoryID}" : placeName;
        }
    }

}
