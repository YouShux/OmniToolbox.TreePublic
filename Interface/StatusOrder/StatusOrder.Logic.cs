using System.Globalization;

namespace OmniToolbox.TreePublic;

public sealed partial class StatusOrder
{
    internal enum BarKind
    {
        Combined                = 0,
        Enhancements            = 1,
        Enfeeblements           = 2,
        ConditionalEnhancements = 3
    }

    internal enum StatusGroup : byte
    {
        Other  = 0,
        Buff   = 1,
        Debuff = 2
    }

    internal struct SlotItem
    {
        public nint        NodeAddress;
        public uint        NodeID;
        public uint        IconID;
        public float       ShownSeconds;
        public Vector2     OriginalPosition;
        public int         OriginalOrder;
        public float       SortRemaining;
        public int         GroupLeaderIndex;
        public bool        IsPairedFollower;
        public StatusGroup Group;
        public bool        Matched;
    }

    internal struct StatusEntry
    {
        public uint        IconID;
        public uint        BaseIconID;
        public uint        IconSpan;
        public StatusGroup Group;
        public byte        CanIncreaseRewards;
        public bool        HasTimer;
        public float       Remaining;
        public long        ArrivedTick;
        public int         StatusIndex;
        public float       GroupRemaining;
        public int         GroupLeaderIndex;
        public bool        IsPairedFollower;
    }

    internal readonly record struct MatchCandidate
    (
        float Cost,
        int   SlotIndex,
        int   EntryIndex,
        int   StatusIndex,
        int   SlotOrder
    );

    // Status 表的 CanIncreaseRewards 字段决定原生分组：1 为其他状态（食物、部队特效等），2 为前置条件状态。
    internal static StatusGroup ClassifyStatusGroup
    (
        byte statusCategory,
        byte canIncreaseRewards,
        bool isFreeCompanyBuff
    )
    {
        if (statusCategory == 2)
        {
            return StatusGroup.Debuff;
        }

        if (statusCategory == 1 && canIncreaseRewards != 1 && !isFreeCompanyBuff)
        {
            return StatusGroup.Buff;
        }

        return StatusGroup.Other;
    }

    internal static uint ResolveStatusIconID
    (
        uint   baseIconID,
        byte   maxStacks,
        ushort param
    )
    {
        if (baseIconID == 0)
        {
            return 0;
        }

        if (maxStacks > 1 && param > 1)
        {
            return baseIconID + (uint)Math.Min(param, maxStacks) - 1u;
        }

        return baseIconID;
    }

    internal static uint ParseIconIDFromPath(ReadOnlySpan<char> path)
    {
        if (path.IsEmpty)
        {
            return 0;
        }

        var slash = path.LastIndexOf('/');
        var fileName = slash >= 0 ? path[(slash + 1)..] : path;
        var digitCount = 0;
        while (digitCount < fileName.Length && char.IsAsciiDigit(fileName[digitCount]))
        {
            digitCount++;
        }

        return digitCount > 0 && uint.TryParse(fileName[..digitCount], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value % ICON_HIGH_RES_OFFSET
            : 0;
    }

    internal static float ParseTimer(ReadOnlySpan<char> text)
    {
        var trimmed = text.Trim();
        if (trimmed.IsEmpty)
        {
            return float.NaN;
        }

        var start = 0;
        while (start < trimmed.Length && !char.IsAsciiDigit(trimmed[start]))
        {
            start++;
        }

        if (start >= trimmed.Length || (start > 0 && trimmed[start - 1] == '-'))
        {
            return float.NaN;
        }

        var end = start;
        var hasDot = false;
        while (end < trimmed.Length)
        {
            var ch = trimmed[end];
            if (char.IsAsciiDigit(ch))
            {
                end++;
            }
            else if (ch == '.' && !hasDot)
            {
                hasDot = true;
                end++;
            }
            else
            {
                break;
            }
        }

        if (!float.TryParse(trimmed[start..end], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            !float.IsFinite(value) ||
            value < 0f)
        {
            return float.NaN;
        }

        var suffix = trimmed[end..].Trim();
        if (suffix.IsEmpty)
        {
            return value;
        }

        // 支持简繁、英、日、韩、德、法客户端状态栏倒计时后缀（Addon 43/44/45）。
        if (suffix.StartsWith("小时", StringComparison.Ordinal) ||
            suffix.StartsWith("小時", StringComparison.Ordinal) ||
            suffix.StartsWith("時間", StringComparison.Ordinal) ||
            suffix.StartsWith("시간", StringComparison.Ordinal) ||
            suffix.StartsWith("std", StringComparison.OrdinalIgnoreCase))
        {
            return value * 3600f;
        }

        return char.ToLowerInvariant(suffix[0]) switch
        {
            's' or '秒' or '초' => value,
            'm' or '分' or '분' => value * 60f,
            'h' or '时' or '時' => value * 3600f,
            'd' or 'j' or 't' or '天' or '日' or '일' => value * 86400f,
            _ => value
        };
    }

    internal static void ApplyDebuffPairGrouping
    (
        List<StatusEntry> entries,
        long              pairWindowMs
    )
    {
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            entry.GroupRemaining   = entry.Remaining;
            entry.GroupLeaderIndex = entry.StatusIndex;
            entry.IsPairedFollower = false;
            entries[index]         = entry;
        }

        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (entry.Group != StatusGroup.Debuff || entry.HasTimer || entry.ArrivedTick == long.MinValue)
            {
                continue;
            }

            var bestPartner = -1;
            var bestGap = long.MaxValue;
            for (var candidateIndex = 0; candidateIndex < entries.Count; candidateIndex++)
            {
                var candidate = entries[candidateIndex];
                if (candidate.Group != StatusGroup.Debuff ||
                    !candidate.HasTimer ||
                    candidate.ArrivedTick == long.MinValue)
                {
                    continue;
                }

                var gap = Math.Abs(candidate.ArrivedTick - entry.ArrivedTick);
                if (gap <= pairWindowMs && gap < bestGap)
                {
                    bestGap     = gap;
                    bestPartner = candidateIndex;
                }
            }

            if (bestPartner < 0)
            {
                continue;
            }

            var partner = entries[bestPartner];
            entry.GroupRemaining   = partner.Remaining;
            entry.GroupLeaderIndex = partner.StatusIndex;
            entry.IsPairedFollower = true;
            entries[index]         = entry;
        }
    }

    internal static void MatchSlotsToStatuses
    (
        BarKind              barKind,
        List<SlotItem>       slots,
        List<StatusEntry>    entries,
        List<MatchCandidate> candidates,
        HashSet<int>         usedSlots,
        HashSet<int>         usedEntries
    )
    {
        candidates.Clear();
        usedSlots.Clear();
        usedEntries.Clear();

        for (var slotIndex = 0; slotIndex < slots.Count; slotIndex++)
        {
            var slot = slots[slotIndex];
            slot.SortRemaining    = float.PositiveInfinity;
            slot.GroupLeaderIndex = int.MaxValue;
            slot.IsPairedFollower = false;
            slot.Group            = StatusGroup.Other;
            slot.Matched          = false;
            slots[slotIndex]      = slot;

            var hasShown = !float.IsNaN(slot.ShownSeconds);
            for (var entryIndex = 0; entryIndex < entries.Count; entryIndex++)
            {
                var entry = entries[entryIndex];
                float cost;
                if (entry.IconID == slot.IconID)
                {
                    cost = 0f;
                }
                else if (slot.IconID >= entry.BaseIconID && slot.IconID < entry.BaseIconID + entry.IconSpan)
                {
                    cost = 100f;
                }
                else
                {
                    continue;
                }

                cost += GetBarAffinityPenalty(barKind, entry);

                if (entry.HasTimer && hasShown)
                {
                    cost += MathF.Abs(entry.Remaining - slot.ShownSeconds);
                }
                else if (entry.HasTimer != hasShown)
                {
                    cost += 50f;
                }

                candidates.Add(new(cost, slotIndex, entryIndex, entry.StatusIndex, slot.OriginalOrder));
            }
        }

        candidates.Sort(CompareMatchCandidate);

        for (var index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            if (!usedSlots.Add(candidate.SlotIndex))
            {
                continue;
            }

            if (!usedEntries.Add(candidate.EntryIndex))
            {
                usedSlots.Remove(candidate.SlotIndex);
                continue;
            }

            var entry = entries[candidate.EntryIndex];
            var slot = slots[candidate.SlotIndex];
            slot.SortRemaining    = entry.GroupRemaining;
            slot.GroupLeaderIndex = entry.GroupLeaderIndex;
            slot.IsPairedFollower = entry.IsPairedFollower;
            slot.Group            = entry.Group;
            slot.Matched          = true;
            slots[candidate.SlotIndex] = slot;
        }

        // 未能匹配到角色状态表的图标（例如其他插件追加的图标）回退使用节点自身显示的倒计时。
        for (var slotIndex = 0; slotIndex < slots.Count; slotIndex++)
        {
            var slot = slots[slotIndex];
            if (slot.Matched || float.IsNaN(slot.ShownSeconds))
            {
                continue;
            }

            slot.SortRemaining = slot.ShownSeconds;
            slots[slotIndex]   = slot;
        }
    }

    internal static void SortSlotSubset
    (
        List<SlotItem> slots,
        List<int>      subsetIndices,
        SortMode       mode
    )
    {
        if (subsetIndices.Count < 2 || mode == SortMode.Default)
        {
            return;
        }

        subsetIndices.Sort((leftIndex, rightIndex) =>
            CompareSlots(slots[leftIndex], slots[rightIndex], mode));
    }

    internal static int CompareSlots
    (
        in SlotItem left,
        in SlotItem right,
        SortMode    mode
    )
    {
        var timeComparison = mode == SortMode.LongestFirst
            ? right.SortRemaining.CompareTo(left.SortRemaining)
            : left.SortRemaining.CompareTo(right.SortRemaining);
        if (timeComparison != 0)
        {
            return timeComparison;
        }

        var groupComparison = left.GroupLeaderIndex.CompareTo(right.GroupLeaderIndex);
        if (groupComparison != 0)
        {
            return groupComparison;
        }

        var leftFollower = left.IsPairedFollower ? (mode == SortMode.LongestFirst ? 1 : -1) : 0;
        var rightFollower = right.IsPairedFollower ? (mode == SortMode.LongestFirst ? 1 : -1) : 0;
        var followerComparison = leftFollower.CompareTo(rightFollower);
        if (followerComparison != 0)
        {
            return followerComparison;
        }

        return left.OriginalOrder.CompareTo(right.OriginalOrder);
    }

    private static float GetBarAffinityPenalty
    (
        BarKind        barKind,
        in StatusEntry entry
    ) => barKind switch
    {
        BarKind.Enhancements => entry.Group != StatusGroup.Buff
            ? 1000f
            : entry.CanIncreaseRewards == 2
                ? 50f
                : 0f,
        BarKind.ConditionalEnhancements => entry.Group != StatusGroup.Buff
            ? 1000f
            : entry.CanIncreaseRewards != 2
                ? 200f
                : 0f,
        BarKind.Enfeeblements => entry.Group != StatusGroup.Debuff ? 1000f : 0f,
        _ => 0f
    };

    private static int CompareMatchCandidate
    (
        MatchCandidate left,
        MatchCandidate right
    )
    {
        var costComparison = left.Cost.CompareTo(right.Cost);
        if (costComparison != 0)
        {
            return costComparison;
        }

        var statusComparison = left.StatusIndex.CompareTo(right.StatusIndex);
        if (statusComparison != 0)
        {
            return statusComparison;
        }

        return left.SlotOrder.CompareTo(right.SlotOrder);
    }
}
