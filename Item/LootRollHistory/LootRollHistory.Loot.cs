using System.Collections.Concurrent;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using OmenTools;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using TreeTools;

namespace OmniToolbox.TreePublic;

public sealed partial class LootRollHistory
{
    private readonly object lootNoticeSync = new();
    private readonly ConcurrentQueue<(RecordingSession Session, LootRollNotice Notice)> lootNotices = new();
    private readonly Dictionary<(uint ChestID, uint ItemIndex), LiveLoot> liveLoot = [];
    private readonly Dictionary<(uint ChestID, uint ItemIndex), uint> untrackedLoot = [];
    private readonly Dictionary<uint, List<LiveLoot>> lootGroups = [];
    private bool lootTrackingSupported;

    private void OnLootNotice(LootRollNotice notice)
    {
        lock (lootNoticeSync)
        {
            if (recordingSession is { } session)
                lootNotices.Enqueue((session, notice));
        }
    }

    private void DrainLootNotices()
    {
        while (lootNotices.TryDequeue(out var entry))
        {
            if (entry.Session.CharacterID != characterID || characterID == 0)
                continue;
            ApplyLootNotice(entry.Session, entry.Notice);
        }
    }

    private void ApplyLootNotice(RecordingSession session, LootRollNotice notice)
    {
        if (notice.Kind == LootRollNoticeKind.Item)
        {
            if (notice.ChestID is 0 or 0xE0000000 || notice.ChestItemIndex > byte.MaxValue ||
                notice.ItemID == 0 || notice.Count == 0)
                return;
            var key = (notice.ChestID, notice.ChestItemIndex);
            if (untrackedLoot.TryGetValue(key, out var untrackedItem))
            {
                if (untrackedItem == notice.ItemID)
                    return;
                untrackedLoot.Remove(key);
            }
            if (liveLoot.TryGetValue(key, out var existing))
            {
                if (existing.Record.ItemID == notice.ItemID)
                    return;
                CloseLoot(key, existing, LootStatus.Ended);
            }
            if (!lootGroups.TryGetValue(notice.ItemID, out var group))
            {
                group = new();
                lootGroups.Add(notice.ItemID, group);
            }
            var record = new LootRecord(Guid.NewGuid(), notice.Time, notice.ChestID, notice.ChestItemIndex,
                notice.ItemID, notice.Count, LootStatus.Pending, CaptureLootRoster(), null, [])
            {
                TerritoryID = session.TerritoryID,
                DutyID = session.DutyID,
                SessionID = session.ID
            };
            var added = new LiveLoot(record);
            if (group.Count >= HISTORY_LIMIT)
                group.RemoveAll(entry => entry.Record.Status != LootStatus.Pending);
            group.Add(added);
            liveLoot.Add(key, added);
            storage?.RecordLoot(characterID, record);
            return;
        }

        if (notice.Kind == LootRollNoticeKind.Removed)
        {
            foreach (var pair in liveLoot.Where(pair => pair.Key.ChestID == notice.ChestID).ToArray())
                CloseLoot(pair.Key, pair.Value, LootStatus.Ended);
            foreach (var key in untrackedLoot.Keys.Where(key => key.ChestID == notice.ChestID).ToArray())
                untrackedLoot.Remove(key);
            return;
        }

        if (notice.Kind is LootRollNoticeKind.Result or LootRollNoticeKind.Assignment)
        {
            if (!liveLoot.TryGetValue((notice.ChestID, notice.ChestItemIndex), out var localLoot))
                return;
            var local = DalamudServices.ObjectTable.LocalPlayer;
            if (local is null)
                return;
            var choice = LootChoice.Pending;
            if (notice.Kind == LootRollNoticeKind.Assignment)
            {
                if (notice.State == (uint)RollState.Rolled)
                    choice = LootChoice.Selected;
            }
            else
                choice = notice.Code switch
                {
                    0 => LootChoice.Need,
                    1 => LootChoice.Greed,
                    4 => LootChoice.Pass,
                    _ => LootChoice.Pending
                };
            if (choice == LootChoice.Pending)
                return;
            int? value = choice is LootChoice.Need or LootChoice.Greed && notice.Value is >= 1 and <= 99
                ? notice.Value : null;
            UpdateLootPlayer(localLoot, ResolveLootPlayer(local.EntityID, localLoot.Record) with
            {
                Choice = choice,
                Value = value
            });
            return;
        }

        if (notice.ActorID is 0 or 0xE0000000 ||
            !lootGroups.TryGetValue(notice.ItemID, out var candidates))
            return;
        if (notice.Kind == LootRollNoticeKind.Score &&
            (notice.Code is not (1 or 2) || notice.Value is < 1 or > 99))
            return;
        var playerChoice = notice.Kind != LootRollNoticeKind.Score ? LootChoice.Selected :
            notice.Code == 1 ? LootChoice.Need : LootChoice.Greed;
        int? points = notice.Kind == LootRollNoticeKind.Score ? notice.Value : null;
        var isAward = notice.Kind == LootRollNoticeKind.Award;
        var matching = candidates.Where(candidate => candidate.Record.Count == notice.Count).ToArray();
        var target = matching.FirstOrDefault(candidate => candidate.Record.Status == LootStatus.Pending);
        if (target is null)
            return;
        var ambiguous = matching.Length > 1 || untrackedLoot.ContainsValue(notice.ItemID);
        var player = ResolveLootPlayer(notice.ActorID, target.Record);
        if (ambiguous)
        {
            target = matching.FirstOrDefault(candidate => candidate.Record.Status == LootStatus.Pending &&
                                                          candidate.Record.Unassigned.Length < MAX_UNASSIGNED_EVENTS);
            if (target is null)
                return;
            var observation = new LootObservation(notice.Time, player with { Choice = playerChoice, Value = points }, isAward);
            target.Record = target.Record with { Unassigned = [.. target.Record.Unassigned, observation] };
            storage?.RecordLoot(characterID, target.Record);
        }
        else if (!isAward)
            UpdateLootPlayer(target, player with { Choice = playerChoice, Value = points });
        else
        {
            target.Record = target.Record with { Status = LootStatus.Awarded, Winner = player };
            storage?.RecordLoot(characterID, target.Record);
        }
    }

    private void UpdateLootPlayer(LiveLoot loot, LootParticipant player)
    {
        var participants = loot.Record.Participants;
        var index = Array.FindIndex(participants, entry => entry.EntityID == player.EntityID);
        if (index >= 0)
        {
            var previous = participants[index];
            if (player.Choice == LootChoice.Selected && previous.Choice != LootChoice.Pending)
                return;
            if (player.Choice == previous.Choice && player.Value is null && previous.Value.HasValue)
                return;
            if (player == previous)
                return;
            participants = [.. participants];
            participants[index] = player;
        }
        else if (participants.Length < MAX_LOOT_PARTICIPANTS)
            participants = [.. participants, player];
        else
            return;
        loot.Record = loot.Record with { Participants = participants };
        storage?.RecordLoot(characterID, loot.Record);
    }

    private LootParticipant[] CaptureLootRoster()
    {
        var players = new List<LootParticipant>();
        foreach (var member in DalamudServices.PartyList)
        {
            var name = member.Name.TextValue;
            if (member.EntityId is 0 or 0xE0000000 || string.IsNullOrWhiteSpace(name) ||
                name.Length > MAX_PLAYER_NAME_LENGTH || players.Any(player => player.EntityID == member.EntityId))
                continue;
            players.Add(new(member.EntityId, name, member.World.RowId, LootChoice.Pending, null));
            if (players.Count == MAX_LOOT_PARTICIPANTS)
                break;
        }
        if (DalamudServices.ObjectTable.LocalPlayer is { } local && players.All(player => player.EntityID != local.EntityID) &&
            players.Count < MAX_LOOT_PARTICIPANTS)
            players.Add(new(local.EntityID, local.Name, local.HomeWorld.RowId, LootChoice.Pending, null));
        return [.. players];
    }

    private LootParticipant ResolveLootPlayer(uint entityID, LootRecord record)
    {
        var known = record.Participants.FirstOrDefault(player => player.EntityID == entityID);
        if (known is not null)
            return known;
        foreach (var member in DalamudServices.PartyList)
        {
            if (member.EntityId == entityID && !string.IsNullOrWhiteSpace(member.Name.TextValue))
                return new(entityID, member.Name.TextValue, member.World.RowId, LootChoice.Pending, null);
        }
        if (DalamudServices.ObjectTable.SearchByEntityID(entityID) is IPlayerCharacter player)
            return new(entityID, player.Name, player.HomeWorld.RowId, LootChoice.Pending, null);
        return new(entityID, $"{OmniLoc.Get(this, "Feature.LootRollHistory.Unknown")} ({entityID:X8})",
            0, LootChoice.Pending, null);
    }

    private unsafe void CaptureLoot()
    {
        if (!lootTrackingSupported || characterID == 0 || recordingSession is not { } session)
            return;
        var nativeLoot = Loot.Instance();
        if (nativeLoot == null)
            return;
        var local = DalamudServices.ObjectTable.LocalPlayer;
        foreach (ref readonly var slot in nativeLoot->Items)
        {
            if (slot.ChestObjectId is 0 or 0xE0000000 || slot.ChestItemIndex > byte.MaxValue ||
                slot.ItemId == 0 || slot.ItemCount == 0)
                continue;
            var key = (slot.ChestObjectId, slot.ChestItemIndex);
            if (!liveLoot.TryGetValue(key, out var loot) || loot.Record.ItemID != slot.ItemId)
            {
                ApplyLootNotice(session, new()
                {
                    Kind = LootRollNoticeKind.Item,
                    Time = DateTimeOffset.UtcNow,
                    ChestID = slot.ChestObjectId,
                    ChestItemIndex = slot.ChestItemIndex,
                    ItemID = slot.ItemId,
                    Count = slot.ItemCount
                });
                if (!liveLoot.TryGetValue(key, out loot))
                    continue;
            }
            if (local is null || loot.Record.Status != LootStatus.Pending)
                continue;
            var choice = slot.RollResult switch
            {
                RollResult.Needed => LootChoice.Need,
                RollResult.Greeded => LootChoice.Greed,
                RollResult.Passed => LootChoice.Pass,
                _ when slot.RollState == RollState.Rolled => LootChoice.Selected,
                _ => LootChoice.Pending
            };
            if (choice == LootChoice.Pending)
                continue;
            var player = ResolveLootPlayer(local.EntityID, loot.Record);
            int? value = null;
            if (choice is LootChoice.Need or LootChoice.Greed)
                value = slot.RollValue is >= 1 and <= 99 ? slot.RollValue : player.Value;
            if (player.Choice != choice || player.Value != value)
                UpdateLootPlayer(loot, player with { Choice = choice, Value = value });
        }
    }

    private unsafe void SyncLootPresence()
    {
        if (!lootTrackingSupported || liveLoot.Count == 0 && untrackedLoot.Count == 0)
            return;
        var nativeLoot = Loot.Instance();
        if (nativeLoot == null)
            return;
        List<(uint ChestID, uint ItemIndex)>? missing = null;
        foreach (var pair in liveLoot)
        {
            if (!IsLootPresent(nativeLoot, pair.Key, pair.Value.Record.ItemID))
            {
                missing ??= [];
                missing.Add(pair.Key);
            }
        }
        if (missing is not null)
            foreach (var key in missing)
                CloseLoot(key, liveLoot[key], LootStatus.Ended);
        if (untrackedLoot.Count == 0)
            return;
        missing = null;
        foreach (var pair in untrackedLoot)
        {
            if (!IsLootPresent(nativeLoot, pair.Key, pair.Value))
            {
                missing ??= [];
                missing.Add(pair.Key);
            }
        }
        if (missing is not null)
            foreach (var key in missing)
                untrackedLoot.Remove(key);
    }

    private static unsafe bool IsLootPresent(Loot* loot, (uint ChestID, uint ItemIndex) key, uint itemID)
    {
        foreach (ref readonly var slot in loot->Items)
            if (slot.ChestObjectId == key.ChestID && slot.ChestItemIndex == key.ItemIndex &&
                slot.ItemId == itemID && slot.ItemCount != 0)
                return true;
        return false;
    }

    private unsafe void CaptureExistingLoot()
    {
        if (!lootTrackingSupported || characterID == 0)
            return;
        var nativeLoot = Loot.Instance();
        if (nativeLoot == null)
            return;
        foreach (ref readonly var slot in nativeLoot->Items)
        {
            if (slot.ChestObjectId is not (0 or 0xE0000000) && slot.ItemId != 0 && slot.ItemCount != 0)
                untrackedLoot[(slot.ChestObjectId, slot.ChestItemIndex)] = slot.ItemId;
        }
    }

    private void CloseLoot((uint ChestID, uint ItemIndex) key, LiveLoot loot, LootStatus status)
    {
        if (loot.Record.Status == LootStatus.Pending)
        {
            loot.Record = loot.Record with { Status = status };
            storage?.RecordLoot(characterID, loot.Record);
        }
        liveLoot.Remove(key);
        if (!liveLoot.Values.Any(entry => entry.Record.ItemID == loot.Record.ItemID))
            lootGroups.Remove(loot.Record.ItemID);
    }

    private void FinishLootTracking()
    {
        foreach (var pair in liveLoot.ToArray())
            CloseLoot(pair.Key, pair.Value, LootStatus.Interrupted);
        lootGroups.Clear();
        untrackedLoot.Clear();
        lootNotices.Clear();
    }

    private sealed class LiveLoot(LootRecord record)
    {
        public LootRecord Record = record;
    }
}
