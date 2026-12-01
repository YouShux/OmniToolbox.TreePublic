namespace OmniToolbox.TreePublic;

public sealed class EquipmentOperationCoordinator
{
    private const long AUTO_HANDOFF_DELAY_MS = 1_000;

    private readonly List<AutoParticipant> autoParticipants = [];
    private object? owner;
    private long lastReleasedTick;

    internal event Action? Released;

    public bool IsBusy => owner is not null;

    public bool IsAutoCoolingDown =>
        lastReleasedTick != 0 && Environment.TickCount64 - lastReleasedTick < AUTO_HANDOFF_DELAY_MS;

    public bool HasPendingAutoWork
    {
        get
        {
            for (var index = 0; index < autoParticipants.Count; index++)
            {
                if (autoParticipants[index].HasPendingAutoWork())
                    return true;
            }
            return false;
        }
    }

    internal bool TryAcquire(object requestOwner)
    {
        if (owner is not null)
            return false;
        owner = requestOwner;
        return true;
    }

    internal void Release(object requestOwner)
    {
        if (!ReferenceEquals(owner, requestOwner))
            return;
        owner = null;
        lastReleasedTick = Environment.TickCount64;
        Released?.Invoke();
    }

    internal void RegisterAutoParticipant(object participant, int priority, Func<bool> hasPendingAutoWork)
    {
        UnregisterAutoParticipant(participant);
        autoParticipants.Add(new(participant, priority, hasPendingAutoWork));
    }

    internal void UnregisterAutoParticipant(object participant)
    {
        for (var index = autoParticipants.Count - 1; index >= 0; index--)
        {
            if (ReferenceEquals(autoParticipants[index].Owner, participant))
                autoParticipants.RemoveAt(index);
        }
    }

    internal bool HasHigherPriorityAutoPending(object participant, int priority)
    {
        for (var index = 0; index < autoParticipants.Count; index++)
        {
            var entry = autoParticipants[index];
            if (ReferenceEquals(entry.Owner, participant) || entry.Priority >= priority)
                continue;
            if (entry.HasPendingAutoWork())
                return true;
        }
        return false;
    }

    private readonly record struct AutoParticipant(object Owner, int Priority, Func<bool> HasPendingAutoWork);
}
