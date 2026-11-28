namespace OmniToolbox.TreePublic;

public sealed class EquipmentOperationCoordinator
{
    private object? owner;

    internal bool IsBusy => owner is not null;

    internal bool TryAcquire(object requestOwner)
    {
        if (owner is not null)
            return false;
        owner = requestOwner;
        return true;
    }

    internal void Release(object requestOwner)
    {
        if (ReferenceEquals(owner, requestOwner))
            owner = null;
    }
}
