using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using OmenTools;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using TreeTools;
using NativeTreasure = FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure;

namespace OmniToolbox.TreePublic;

public sealed partial class LootRollHistory
{
    private readonly object lootNoticeSync = new();
    private readonly ConcurrentQueue<(RecordingSession Session, LootRollNotice Notice)> lootNotices = new();
    private readonly Dictionary<(uint ChestID, uint ItemIndex), LiveLoot> liveLoot = [];
    private readonly Dictionary<(uint ChestID, uint ItemIndex), RecentLoot> recentClosedLoot = [];
    private readonly Dictionary<(uint ChestID, uint ItemIndex), uint> untrackedLoot = [];
    private readonly Dictionary<uint, List<LiveLoot>> lootGroups = [];
    private readonly Dictionary<uint, bool> knownChestPersonal = [];
    private bool lootTrackingSupported;

    private void OnLootNotice(LootRollNotice notice)
    {
        if (notice.Kind == LootRollNoticeKind.Item && !notice.IsPersonal &&
            TryIsPersonalTreasure(notice.ChestID, out var isPersonal) && isPersonal)
            notice = notice with { IsPersonal = true };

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
        PruneRecentClosedLoot(notice.Time);

        if (notice.Kind == LootRollNoticeKind.Item)
        {
            if (notice.ChestID is 0 or 0xE0000000 || notice.ChestItemIndex > byte.MaxValue ||
                notice.ItemID == 0 || notice.Count == 0 ||
                notice.RollResult == (uint)RollResult.Awarded)
                return;
            var key = (notice.ChestID, notice.ChestItemIndex);
            var isPersonal = ResolvePersonalLoot(notice.ChestID, notice.Flags, notice.IsPersonal);
            recentClosedLoot.Remove(key);
            if (untrackedLoot.TryGetValue(key, out var untrackedItem))
            {
                if (untrackedItem == notice.ItemID)
                    return;
                untrackedLoot.Remove(key);
            }
            if (liveLoot.TryGetValue(key, out var existing))
            {
                if (existing.Record.ItemID == notice.ItemID)
                {
                    existing.Flags |= notice.Flags;
                    if (!existing.Record.IsPersonal && isPersonal)
                        UpgradeRecordToPersonal(existing);
                    ApplyLocalRollResultFromItem(existing, notice.RollResult, notice.Value);
                    return;
                }
                CloseLoot(key, existing, LootStatus.Ended, notice.Time);
            }
            if (!lootGroups.TryGetValue(notice.ItemID, out var group))
            {
                group = new();
                lootGroups.Add(notice.ItemID, group);
            }
            var roster = isPersonal ? CapturePersonalRoster() : CaptureLootRoster();
            var record = new LootRecord(Guid.NewGuid(), notice.Time, notice.ChestID, notice.ChestItemIndex,
                notice.ItemID, notice.Count, LootStatus.Pending, roster, null, [])
            {
                TerritoryID = session.TerritoryID,
                DutyID = session.DutyID,
                SessionID = session.ID,
                IsPersonal = isPersonal
            };
            var added = new LiveLoot(record, notice.Flags);
            if (group.Count >= HISTORY_LIMIT)
                group.RemoveAll(entry => entry.Record.Status != LootStatus.Pending);
            group.Add(added);
            liveLoot.Add(key, added);
            storage?.RecordLoot(characterID, record);
            ApplyLocalRollResultFromItem(added, notice.RollResult, notice.Value);
            return;
        }

        if (notice.Kind == LootRollNoticeKind.Removed)
        {
            foreach (var pair in liveLoot.Where(pair => pair.Key.ChestID == notice.ChestID).ToArray())
                CloseLoot(pair.Key, pair.Value, LootStatus.Ended, notice.Time);
            foreach (var key in untrackedLoot.Keys.Where(key => key.ChestID == notice.ChestID).ToArray())
                untrackedLoot.Remove(key);
            knownChestPersonal.Remove(notice.ChestID);
            return;
        }

        if (notice.Kind == LootRollNoticeKind.SlotAward)
        {
            if (notice.ChestID is 0 or 0xE0000000 || notice.ChestItemIndex > byte.MaxValue)
                return;
            var key = (notice.ChestID, notice.ChestItemIndex);
            var targetSlot = FindSlotByKey(key);
            if (targetSlot is null)
                return;
            if (notice.ActorID is 0 or 0xE0000000)
            {
                if (liveLoot.ContainsKey(key))
                    CloseLoot(key, targetSlot, LootStatus.Ended, notice.Time);
                else if (targetSlot.Record.Status == LootStatus.Pending)
                {
                    targetSlot.Record = targetSlot.Record with { Status = LootStatus.Ended };
                    storage?.RecordLoot(characterID, targetSlot.Record);
                }
                return;
            }
            ApplyAwardToLoot(targetSlot, notice.ActorID, fromSlotAward: true);
            if (liveLoot.ContainsKey(key))
                CloseLoot(key, targetSlot, LootStatus.Awarded, notice.Time);
            return;
        }

        if (notice.Kind is LootRollNoticeKind.Result or LootRollNoticeKind.Assignment)
        {
            var localLoot = FindSlotByKey((notice.ChestID, notice.ChestItemIndex));
            if (localLoot is null)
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
            {
                // 原生个人领取项（Flags & 0x04）点击“领取”时复用 code=1 且无 1..99 掷骰点数，不误记为“贪婪”
                if (localLoot.Record.IsPersonal &&
                    (localLoot.Flags & LootRollObserver.PERSONAL_LOOT_ITEM_FLAG) != 0 &&
                    notice.Code == 1 && notice.Value is < 1 or > 99)
                    return;
                choice = notice.Code switch
                {
                    0 => LootChoice.Need,
                    1 => LootChoice.Greed,
                    4 => LootChoice.Pass,
                    _ => LootChoice.Pending
                };
            }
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

        if (notice.ActorID is 0 or 0xE0000000 || notice.ItemID == 0)
            return;
        if (notice.Kind == LootRollNoticeKind.Score &&
            (notice.Code is not (1 or 2) || notice.Value is < 1 or > 99))
            return;

        var playerChoice = notice.Kind != LootRollNoticeKind.Score ? LootChoice.Selected :
            notice.Code == 1 ? LootChoice.Need : LootChoice.Greed;
        int? points = notice.Kind == LootRollNoticeKind.Score ? notice.Value : null;
        var isAward = notice.Kind == LootRollNoticeKind.Award;
        var localEntityID = DalamudServices.ObjectTable.LocalPlayer?.EntityID ?? 0u;

        // 0x30E 与 0x305(case 1/3) 会成对到达；先精确消费一条尚未配对的 SlotAward，避免误归属到第二个同物品槽位或吞掉第二份掉落
        if (isAward && TryConsumePairedSlotAward(notice.ItemID, notice.Count, notice.ActorID))
            return;

        var hasUntrackedSameItem = untrackedLoot.ContainsValue(notice.ItemID);

        var pendingMatching = lootGroups.TryGetValue(notice.ItemID, out var candidates)
            ? candidates.Where(candidate => candidate.Record.Status == LootStatus.Pending &&
                                            candidate.Record.Count == notice.Count &&
                                            CanAcceptMessageActor(candidate.Record, notice.ActorID, localEntityID)).ToArray()
            : [];

        if (pendingMatching.Length == 1 && !hasUntrackedSameItem)
        {
            ApplyMessageToLoot(pendingMatching[0], notice.ActorID, playerChoice, points, isAward);
            return;
        }

        if (pendingMatching.Length > 1 && !hasUntrackedSameItem)
        {
            LiveLoot? disambiguated = null;
            if (notice.Kind == LootRollNoticeKind.Score)
            {
                var eligible = pendingMatching.Where(candidate => !HasPlayerScore(candidate.Record, notice.ActorID)).ToArray();
                if (eligible.Length == 1)
                    disambiguated = eligible[0];
            }
            else if (notice.Kind == LootRollNoticeKind.Choice)
            {
                var eligible = pendingMatching.Where(candidate => IsPlayerPending(candidate.Record, notice.ActorID)).ToArray();
                if (eligible.Length == 1)
                    disambiguated = eligible[0];
            }

            if (disambiguated is not null)
            {
                ApplyMessageToLoot(disambiguated, notice.ActorID, playerChoice, points, isAward);
                return;
            }

            var target = pendingMatching.FirstOrDefault(candidate => candidate.Record.Unassigned.Length < MAX_UNASSIGNED_EVENTS);
            if (target is null)
                return;
            var player = ResolveLootPlayer(notice.ActorID, target.Record);
            var observation = new LootObservation(notice.Time, player with { Choice = playerChoice, Value = points }, isAward);
            target.Record = target.Record with { Unassigned = [.. target.Record.Unassigned, observation] };
            storage?.RecordLoot(characterID, target.Record);
            return;
        }

        if (pendingMatching.Length == 1 && hasUntrackedSameItem)
        {
            var target = pendingMatching[0];
            if (target.Record.Unassigned.Length >= MAX_UNASSIGNED_EVENTS)
                return;
            var player = ResolveLootPlayer(notice.ActorID, target.Record);
            var observation = new LootObservation(notice.Time, player with { Choice = playerChoice, Value = points }, isAward);
            target.Record = target.Record with { Unassigned = [.. target.Record.Unassigned, observation] };
            storage?.RecordLoot(characterID, target.Record);
            return;
        }

        // 无 Pending 槽位时，尝试回填到刚刚结算/关闭（15 秒宽限窗口内）的同物品槽位，修复 0x30E 先清内存导致晚到点数/归属丢失的问题
        if (hasUntrackedSameItem)
            return;
        var recentTarget = FindRecentCandidate(notice.ItemID, notice.Count, notice.ActorID, notice.Kind, localEntityID);
        if (recentTarget is not null)
            ApplyMessageToLoot(recentTarget, notice.ActorID, playerChoice, points, isAward);
    }

    private void ApplyMessageToLoot(LiveLoot target, uint actorID, LootChoice choice, int? points, bool isAward)
    {
        if (!isAward)
        {
            var player = ResolveLootPlayer(actorID, target.Record);
            UpdateLootPlayer(target, player with { Choice = choice, Value = points });
        }
        else
        {
            ApplyAwardToLoot(target, actorID, fromSlotAward: false);
        }
    }

    private void ApplyAwardToLoot(LiveLoot target, uint winnerActorID, bool fromSlotAward)
    {
        if (fromSlotAward)
            target.AwardedBySlot = true;
        else
            target.AwardMessageConsumed = true;

        var localEntityID = DalamudServices.ObjectTable.LocalPlayer?.EntityID ?? 0u;
        var isPersonal = target.Record.IsPersonal;
        if (isPersonal && localEntityID != 0 && winnerActorID != localEntityID)
            isPersonal = false;

        var winner = ResolveLootPlayer(winnerActorID, target.Record);
        var participants = target.Record.Participants;
        if (Array.FindIndex(participants, entry => entry.EntityID == winnerActorID) < 0 &&
            participants.Length < MAX_LOOT_PARTICIPANTS)
            participants = [.. participants, winner];

        if (target.Record.Status == LootStatus.Awarded &&
            target.Record.Winner == winner &&
            target.Record.IsPersonal == isPersonal &&
            ReferenceEquals(participants, target.Record.Participants))
            return;

        target.Record = target.Record with
        {
            Status = LootStatus.Awarded,
            IsPersonal = isPersonal,
            Participants = participants,
            Winner = winner
        };
        storage?.RecordLoot(characterID, target.Record);
    }

    private bool TryConsumePairedSlotAward(uint itemID, uint count, uint actorID)
    {
        LiveLoot? matched = null;
        DateTimeOffset matchedTime = DateTimeOffset.MinValue;

        foreach (var recent in recentClosedLoot.Values)
        {
            var slot = recent.Loot;
            if (!slot.AwardedBySlot || slot.AwardMessageConsumed)
                continue;
            if (slot.Record.ItemID != itemID || slot.Record.Count != count ||
                slot.Record.Status != LootStatus.Awarded || slot.Record.Winner?.EntityID != actorID)
                continue;
            if (matched is null || recent.ClosedAt > matchedTime)
            {
                matched = slot;
                matchedTime = recent.ClosedAt;
            }
        }

        if (matched is null && lootGroups.TryGetValue(itemID, out var group))
        {
            foreach (var slot in group)
            {
                if (slot.AwardedBySlot && !slot.AwardMessageConsumed &&
                    slot.Record.Count == count &&
                    slot.Record.Status == LootStatus.Awarded &&
                    slot.Record.Winner?.EntityID == actorID)
                {
                    matched = slot;
                    break;
                }
            }
        }

        if (matched is null)
            return false;

        matched.AwardMessageConsumed = true;
        return true;
    }

    private void ApplyLocalRollResultFromItem(LiveLoot loot, uint rollResult, int rollValue)
    {
        var local = DalamudServices.ObjectTable.LocalPlayer;
        if (local is null || loot.Record.Status != LootStatus.Pending)
            return;
        if (loot.Record.IsPersonal &&
            (loot.Flags & LootRollObserver.PERSONAL_LOOT_ITEM_FLAG) != 0 &&
            rollResult == (uint)RollResult.Greeded &&
            rollValue is < 1 or > 99)
            return;

        var choice = (RollResult)rollResult switch
        {
            RollResult.Needed => LootChoice.Need,
            RollResult.Greeded => LootChoice.Greed,
            RollResult.Passed => LootChoice.Pass,
            _ => LootChoice.Pending
        };
        if (choice == LootChoice.Pending)
            return;

        int? value = choice is LootChoice.Need or LootChoice.Greed && rollValue is >= 1 and <= 99
            ? rollValue : null;
        UpdateLootPlayer(loot, ResolveLootPlayer(local.EntityID, loot.Record) with
        {
            Choice = choice,
            Value = value
        });
    }

    private void UpgradeRecordToPersonal(LiveLoot loot)
    {
        var local = DalamudServices.ObjectTable.LocalPlayer;
        LootParticipant[] participants;
        if (local is not null && local.EntityID is not (0 or 0xE0000000))
        {
            var localEntry = loot.Record.Participants.FirstOrDefault(entry => entry.EntityID == local.EntityID);
            participants = localEntry is not null ? [localEntry] : CapturePersonalRoster();
        }
        else
        {
            participants = loot.Record.Participants;
        }

        loot.Record = loot.Record with
        {
            IsPersonal = true,
            Participants = participants
        };
        storage?.RecordLoot(characterID, loot.Record);
    }

    private bool ResolvePersonalLoot(uint chestID, uint flags, bool noticeIsPersonal)
    {
        if (noticeIsPersonal || (flags & LootRollObserver.PERSONAL_LOOT_ITEM_FLAG) != 0)
            return true;
        if (knownChestPersonal.TryGetValue(chestID, out var cached))
            return cached;
        if (TryIsPersonalTreasure(chestID, out var isPersonal))
        {
            if (knownChestPersonal.Count >= MAX_CACHED_CHEST_KINDS)
                knownChestPersonal.Clear();
            knownChestPersonal[chestID] = isPersonal;
            return isPersonal;
        }
        return false;
    }

    private static unsafe bool TryIsPersonalTreasure(uint chestID, out bool isPersonal)
    {
        isPersonal = false;
        if (chestID is 0 or 0xE0000000)
            return false;
        try
        {
            var obj = DalamudServices.ObjectTable.SearchByEntityID(chestID);
            if (obj is null || obj.ObjectKind != ObjectKind.Treasure || obj.Address == 0)
                return false;
            var treasure = (NativeTreasure*)obj.Address;
            // 国服客户端 sub_141755F30 / sub_1417566F0 以 (CofferKind - 1) & 0xFB == 0 区分个人宝箱（PersonalLoot=5, Levequest=1）
            isPersonal = treasure->CofferKind is NativeTreasure.TreasureKind.PersonalLoot or NativeTreasure.TreasureKind.Levequest;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool CanAcceptMessageActor(LootRecord record, uint actorID, uint localEntityID)
    {
        if (!record.IsPersonal)
            return true;
        if (localEntityID != 0)
            return actorID == localEntityID;
        return record.Participants.Any(player => player.EntityID == actorID);
    }

    private LiveLoot? FindSlotByKey((uint ChestID, uint ItemIndex) key)
    {
        if (liveLoot.TryGetValue(key, out var active))
            return active;
        return recentClosedLoot.TryGetValue(key, out var recent) ? recent.Loot : null;
    }

    private LiveLoot? FindRecentCandidate(uint itemID, uint count, uint actorID, LootRollNoticeKind kind, uint localEntityID)
    {
        var pool = new List<LiveLoot>();
        if (lootGroups.TryGetValue(itemID, out var activeGroup))
        {
            foreach (var entry in activeGroup)
            {
                if (entry.Record.Status != LootStatus.Pending && entry.Record.Count == count &&
                    CanAcceptMessageActor(entry.Record, actorID, localEntityID))
                    pool.Add(entry);
            }
        }
        foreach (var recent in recentClosedLoot.Values)
        {
            if (recent.Loot.Record.ItemID == itemID && recent.Loot.Record.Count == count &&
                CanAcceptMessageActor(recent.Loot.Record, actorID, localEntityID) &&
                !pool.Contains(recent.Loot))
                pool.Add(recent.Loot);
        }
        if (pool.Count == 0)
            return null;

        if (kind == LootRollNoticeKind.Score)
        {
            var winnerNeedingScore = pool.Where(entry =>
                entry.Record.Status == LootStatus.Awarded &&
                entry.Record.Winner?.EntityID == actorID &&
                !HasPlayerScore(entry.Record, actorID)).ToArray();
            if (winnerNeedingScore.Length == 1)
                return winnerNeedingScore[0];

            var eligible = pool.Where(entry => !HasPlayerScore(entry.Record, actorID)).ToArray();
            return eligible.Length == 1 ? eligible[0] : null;
        }

        if (kind == LootRollNoticeKind.Award)
        {
            var unresolved = pool.Where(entry => entry.Record.Status == LootStatus.Ended).ToArray();
            if (unresolved.Length == 1)
                return unresolved[0];
            if (unresolved.Length > 1)
            {
                var rolledByActor = unresolved.Where(entry =>
                    entry.Record.Participants.Any(p => p.EntityID == actorID &&
                        p.Choice is LootChoice.Need or LootChoice.Greed or LootChoice.Selected)).ToArray();
                if (rolledByActor.Length == 1)
                    return rolledByActor[0];
            }
            return null;
        }

        if (kind == LootRollNoticeKind.Choice)
        {
            var eligible = pool.Where(entry => IsPlayerPending(entry.Record, actorID)).ToArray();
            return eligible.Length == 1 ? eligible[0] : null;
        }

        return null;
    }

    private static bool HasPlayerScore(LootRecord record, uint actorID)
    {
        var participant = record.Participants.FirstOrDefault(entry => entry.EntityID == actorID);
        return participant is not null && participant.Value.HasValue;
    }

    private static bool IsPlayerPending(LootRecord record, uint actorID)
    {
        var participant = record.Participants.FirstOrDefault(entry => entry.EntityID == actorID);
        return participant is null || participant.Choice == LootChoice.Pending;
    }

    private void PruneRecentClosedLoot(DateTimeOffset now)
    {
        if (recentClosedLoot.Count == 0)
            return;
        List<(uint ChestID, uint ItemIndex)>? expired = null;
        foreach (var pair in recentClosedLoot)
        {
            if (now - pair.Value.ClosedAt > RECENT_LOOT_GRACE_WINDOW)
            {
                expired ??= [];
                expired.Add(pair.Key);
            }
        }
        if (expired is not null)
        {
            foreach (var key in expired)
                recentClosedLoot.Remove(key);
        }
        while (recentClosedLoot.Count > MAX_RECENT_CLOSED_LOOT)
        {
            var oldestKey = recentClosedLoot.OrderBy(pair => pair.Value.ClosedAt).First().Key;
            recentClosedLoot.Remove(oldestKey);
        }
    }

    private void UpdateLootPlayer(LiveLoot loot, LootParticipant player)
    {
        var participants = loot.Record.Participants;
        var index = Array.FindIndex(participants, entry => entry.EntityID == player.EntityID);
        LootParticipant updatedPlayer;
        if (index >= 0)
        {
            var previous = participants[index];
            if (player.Choice == LootChoice.Pending)
                return;
            if (player.Choice == LootChoice.Selected && previous.Choice != LootChoice.Pending)
                return;
            if (player.Choice == previous.Choice && player.Value is null && previous.Value.HasValue)
                return;
            var mergedValue = player.Choice is LootChoice.Need or LootChoice.Greed
                ? player.Value ?? (previous.Choice == player.Choice ? previous.Value : null)
                : null;
            updatedPlayer = player with { Value = mergedValue };
            if (updatedPlayer == previous)
                return;
            participants = [.. participants];
            participants[index] = updatedPlayer;
        }
        else if (participants.Length < MAX_LOOT_PARTICIPANTS)
        {
            updatedPlayer = player;
            participants = [.. participants, updatedPlayer];
        }
        else
        {
            return;
        }

        var updatedWinner = loot.Record.Winner is { } existingWinner && existingWinner.EntityID == updatedPlayer.EntityID
            ? updatedPlayer
            : loot.Record.Winner;
        loot.Record = loot.Record with { Participants = participants, Winner = updatedWinner };
        storage?.RecordLoot(characterID, loot.Record);
    }

    private static LootParticipant[] CapturePersonalRoster()
    {
        if (DalamudServices.ObjectTable.LocalPlayer is { } local &&
            local.EntityID is not (0 or 0xE0000000) &&
            !string.IsNullOrWhiteSpace(local.Name) &&
            local.Name.Length <= MAX_PLAYER_NAME_LENGTH)
            return [new(local.EntityID, local.Name, local.HomeWorld.RowId, LootChoice.Pending, null)];
        return [];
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

    private static unsafe uint ReadLootItemFlags(in LootItem slot)
    {
        if (sizeof(LootItem) < LootRollObserver.LOOT_ITEM_STRUCT_SIZE)
            return 0;
        var ptr = (byte*)Unsafe.AsPointer(ref Unsafe.AsRef(in slot));
        return *(uint*)(ptr + LootRollObserver.LOOT_ITEM_FLAGS_OFFSET);
    }

    private unsafe void CaptureLoot()
    {
        if (!lootTrackingSupported || characterID == 0 || recordingSession is not { } session)
            return;
        var nativeLoot = Loot.Instance();
        if (nativeLoot == null)
            return;
        IPlayerCharacter? local = null;
        var localResolved = false;
        foreach (ref readonly var slot in nativeLoot->Items)
        {
            if (slot.ChestObjectId is 0 or 0xE0000000 || slot.ChestItemIndex > byte.MaxValue ||
                slot.ItemId == 0 || slot.ItemCount == 0 ||
                slot.RollResult == RollResult.Awarded)
                continue;
            var key = (slot.ChestObjectId, slot.ChestItemIndex);
            var flags = ReadLootItemFlags(in slot);
            if (!liveLoot.TryGetValue(key, out var loot) || loot.Record.ItemID != slot.ItemId)
            {
                ApplyLootNotice(session, new()
                {
                    Kind = LootRollNoticeKind.Item,
                    Time = DateTimeOffset.UtcNow,
                    ChestID = slot.ChestObjectId,
                    ChestItemIndex = slot.ChestItemIndex,
                    ItemID = slot.ItemId,
                    Count = slot.ItemCount,
                    State = (uint)slot.RollState,
                    RollResult = (uint)slot.RollResult,
                    Value = slot.RollValue,
                    Flags = flags,
                    IsPersonal = (flags & LootRollObserver.PERSONAL_LOOT_ITEM_FLAG) != 0
                });
                if (!liveLoot.TryGetValue(key, out loot))
                    continue;
            }
            else if (flags != 0)
            {
                loot.Flags |= flags;
                if (!loot.Record.IsPersonal && (flags & LootRollObserver.PERSONAL_LOOT_ITEM_FLAG) != 0)
                    UpgradeRecordToPersonal(loot);
            }
            if (loot.Record.Status != LootStatus.Pending)
                continue;
            if (!localResolved)
            {
                local         = DalamudServices.ObjectTable.LocalPlayer;
                localResolved = true;
            }
            if (local is null)
                continue;
            if (loot.Record.IsPersonal &&
                (loot.Flags & LootRollObserver.PERSONAL_LOOT_ITEM_FLAG) != 0 &&
                slot.RollResult == RollResult.Greeded &&
                slot.RollValue is < 1 or > 99)
                continue;
            var choice = slot.RollResult switch
            {
                RollResult.Needed => LootChoice.Need,
                RollResult.Greeded => LootChoice.Greed,
                RollResult.Passed => LootChoice.Pass,
                RollResult.UnAwarded when slot.RollState == RollState.Rolled => LootChoice.Selected,
                _ => LootChoice.Pending
            };
            if (choice == LootChoice.Pending)
                continue;
            var player = ResolveLootPlayer(local.EntityID, loot.Record);
            if (choice == LootChoice.Selected && player.Choice != LootChoice.Pending)
                continue;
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
        var now = DateTimeOffset.UtcNow;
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
        {
            foreach (var key in missing)
                CloseLoot(key, liveLoot[key], LootStatus.Ended, now);
        }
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
        {
            foreach (var key in missing)
                untrackedLoot.Remove(key);
        }
    }

    private static unsafe bool IsLootPresent(Loot* loot, (uint ChestID, uint ItemIndex) key, uint itemID)
    {
        foreach (ref readonly var slot in loot->Items)
            if (slot.ChestObjectId == key.ChestID && slot.ChestItemIndex == key.ItemIndex &&
                slot.ItemId == itemID && slot.ItemCount != 0 && slot.RollResult != RollResult.Awarded)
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
            if (slot.ChestObjectId is not (0 or 0xE0000000) && slot.ItemId != 0 &&
                slot.ItemCount != 0 && slot.RollResult != RollResult.Awarded)
                untrackedLoot[(slot.ChestObjectId, slot.ChestItemIndex)] = slot.ItemId;
        }
    }

    private void CloseLoot((uint ChestID, uint ItemIndex) key, LiveLoot loot, LootStatus status, DateTimeOffset closedAt)
    {
        if (loot.Record.Status == LootStatus.Pending)
        {
            loot.Record = loot.Record with { Status = status };
            storage?.RecordLoot(characterID, loot.Record);
        }
        liveLoot.Remove(key);
        if (lootGroups.TryGetValue(loot.Record.ItemID, out var group))
        {
            group.Remove(loot);
            if (group.Count == 0)
                lootGroups.Remove(loot.Record.ItemID);
        }
        if (status != LootStatus.Interrupted)
        {
            recentClosedLoot[key] = new(loot, closedAt);
            PruneRecentClosedLoot(closedAt);
        }
    }

    private void FinishLootTracking()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in liveLoot.ToArray())
            CloseLoot(pair.Key, pair.Value, LootStatus.Interrupted, now);
        lootGroups.Clear();
        recentClosedLoot.Clear();
        untrackedLoot.Clear();
        knownChestPersonal.Clear();
        lootNotices.Clear();
    }

    private sealed class LiveLoot(LootRecord record, uint flags)
    {
        public LootRecord Record = record;
        public uint Flags = flags;
        public bool AwardedBySlot;
        public bool AwardMessageConsumed;
    }

    private readonly record struct RecentLoot(LiveLoot Loot, DateTimeOffset ClosedAt);

    #region 常量

    private static readonly TimeSpan RECENT_LOOT_GRACE_WINDOW = TimeSpan.FromSeconds(15);
    private const int MAX_RECENT_CLOSED_LOOT = 64;
    private const int MAX_CACHED_CHEST_KINDS = 128;

    #endregion
}
