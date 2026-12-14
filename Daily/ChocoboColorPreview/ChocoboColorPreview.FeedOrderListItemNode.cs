using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Interfaces;
using AddonToolkit.Nodes;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.TreePublic;

public sealed partial class ChocoboColorPreview
{
    private sealed class ChocoboFeedOrderListItemNode : ListItemNode<ChocoboFeedOrder>, IListItemNode
    {
        public static float ItemHeight => 24f;

        private readonly ImageNode iconNode;
        private readonly TextNode      textNode;

        public ChocoboFeedOrderListItemNode()
        {
            iconNode = new()
            {
                FitTexture = true,
                Size = new(18f, 18f),
                Position = new(4f, 3f)
            };
            iconNode.AttachNode(this);

            textNode = new()
            {
                AlignmentType = AlignmentType.Left,
                TextFlags = TextFlags.Ellipsis
            };
            textNode.AttachNode(this);
        }

        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();
            iconNode.Position = new(4f, (Height - 18f) / 2f);
            textNode.Position = new(30f, 0f);
            textNode.Size     = new(Width - 30f, Height);
        }

        protected override void SetNodeData(ChocoboFeedOrder itemData)
        {
            iconNode.IconID    = itemData.IconID;
            iconNode.IsVisible = itemData.IconID > 0;
            textNode.String    = $"{itemData.Index}. {itemData.Name}";
            OnSizeChanged();
        }
    }

}
