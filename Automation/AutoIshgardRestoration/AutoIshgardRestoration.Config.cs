
namespace OmniToolbox.TreePublic;

public sealed partial class AutoIshgardRestoration
{
    public sealed class Config
    {
        public uint    SelectedRecipeID;
        public int     TicketThreshold     = 5;
        public bool    AutoBuyScrips;
        public int     ScripStopThreshold  = 9000;
        public int     ScripThreshold      = 9000;
        public uint    ScripShopID;
        public uint    ScripItemID;
        public uint    FallbackScripShopID;
        public uint    FallbackScripItemID;
        public int     ScripQuantity       = 1;
        public bool    OnlyCraftableRecipes;
        public Vector2 ExpandedWindowSize  = new(940f, 540f);
    }
}
