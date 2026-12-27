using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Interfaces;
using AddonToolkit.Nodes;

namespace OmniToolbox.TreePublic;

public sealed partial class ArmoireRecord
{
    internal sealed class ArmoireRecordListItemNode : ListItemNode<ArmoireRecordItem>, IListItemNode
    {
        public static float ItemHeight => 54f;

        private readonly IconNode iconNode;
        private readonly TextNode nameNode;
        private readonly TextNode locationNode;
        private readonly TextNode statusNode;

        public ArmoireRecordListItemNode()
        {
            iconNode = new()
            {
                IconID = 60072
            };
            iconNode.CollisionNode.RemoveNodeFlags(NodeFlags.HasCollision);
            iconNode.AttachNode(this);

            nameNode = new()
            {
                TextFlags = TextFlags.Ellipsis | TextFlags.Emboss,
                FontSize = 14,
                LineSpacing = 14,
                AlignmentType = AlignmentType.Left,
                TextColorID = 8,
                TextOutlineColorID = 7
            };
            nameNode.AttachNode(this);

            locationNode = new()
            {
                TextFlags = TextFlags.Ellipsis,
                FontSize = 12,
                LineSpacing = 12,
                AlignmentType = AlignmentType.Left,
                TextColorID = 3
            };
            locationNode.AttachNode(this);

            statusNode = new()
            {
                TextFlags = TextFlags.Ellipsis | TextFlags.Emboss,
                FontSize = 12,
                LineSpacing = 12,
                AlignmentType = AlignmentType.Right,
                TextColorID = 3,
                TextOutlineColorID = 7
            };
            statusNode.AttachNode(this);
            DisableInteractions();
        }

        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();

            const float ICON_SCALE = 42f / 48f;
            iconNode.Position = new(2f + 4f * ICON_SCALE, 5f + 3f * ICON_SCALE);
            iconNode.Size     = new(40f);
            iconNode.Scale    = new(ICON_SCALE);

            const float TEXT_X = 50f;
            const float STATUS_WIDTH = 120f;
            nameNode.Position     = new(TEXT_X, 4f);
            nameNode.Size         = new(MathF.Max(40f, Width - TEXT_X - STATUS_WIDTH - 8f), 22f);
            statusNode.Position   = new(MathF.Max(TEXT_X, Width - STATUS_WIDTH), 4f);
            statusNode.Size       = new(STATUS_WIDTH, 22f);
            locationNode.Position = new(TEXT_X, 28f);
            locationNode.Size     = new(MathF.Max(40f, Width - TEXT_X - 6f), 20f);
        }

        protected override void SetNodeData(ArmoireRecordItem itemData)
        {
            iconNode.IconID = itemData.IconID;
            ItemIconDyeIndicators.Apply(iconNode, itemData.ItemID, itemData.Stain0, itemData.Stain1);
            nameNode.String        = $"{itemData.Name} ×{itemData.Quantity}";
            locationNode.String    = itemData.LocationsText;
            statusNode.String      = OmniLoc.Get(itemData.CanDirectStore
                ? "Feature.ArmoireRecord.Status.DirectStore"
                : "Feature.ArmoireRecord.Status.MoveToBackpack");
            statusNode.TextColorID = itemData.CanDirectStore ? 45u : 3u;
            OnSizeChanged();
        }
    }

}
