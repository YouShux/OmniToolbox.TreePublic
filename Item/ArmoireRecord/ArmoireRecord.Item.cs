namespace OmniToolbox.TreePublic;

public sealed partial class ArmoireRecord
{
    internal sealed record ArmoireRecordItem
    (
        uint   ItemID,
        uint   CabinetRowID,
        string Name,
        uint   IconID,
        int    Quantity,
        string LocationsText,
        byte   Stain0,
        byte   Stain1,
        bool   CanDirectStore,
        bool   CanRetrieve
    )
    {
        public bool IsDyed => Stain0 != 0 || Stain1 != 0;

        public static int Compare
        (
            ArmoireRecordItem left,
            ArmoireRecordItem right
        )
        {
            var directCompare = right.CanDirectStore.CompareTo(left.CanDirectStore);
            if (directCompare != 0)
            {
                return directCompare;
            }

            var itemIDCompare = right.ItemID.CompareTo(left.ItemID);
            return itemIDCompare != 0
                ? itemIDCompare
                : string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
        }
    }

}
