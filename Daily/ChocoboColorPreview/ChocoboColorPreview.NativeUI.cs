using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.BaseTypes;
using AddonToolkit.Nodes;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.NativeUI;

namespace OmniToolbox.TreePublic;

public sealed partial class ChocoboColorPreview
{
    private sealed class ChocoboColorPreviewNativeUI : NativeAddon
    {
        private static readonly float FeedListHeight = ChocoboFeedOrderListItemNode.ItemHeight * 6f;

        private readonly System.Action<byte>                                            onTargetColorSelected;
        private readonly System.Action                                                  onPreview;
        private readonly System.Action                                                  onClear;
        private List<ChocoboFruitRequirement>                                           fruitRequirements          = [];
        private List<ChocoboFeedOrder>                                                  feedOrder                  = [];
        private string                                                                  currentColorName           = string.Empty;
        private Vector4                                                                 currentColor;
        private string                                                                  targetColorName            = string.Empty;
        private Vector4                                                                 targetColor;
        private TextNode?                                                               currentLabelNode;
        private ImageNode?                                                              currentColorNode;
        private TextNode?                                                               currentColorNameNode;
        private TextNode?                                                               targetLabelNode;
        private ImageNode?                                                              targetColorNode;
        private DropDownNode<Stain>?                                                    targetColorDropDown;
        private ButtonNode?                                                             previewButton;
        private ButtonNode?                                                             clearButton;
        private TextNode?                                                               fruitRequirementsLabelNode;
        private ListNode<ChocoboFruitRequirement, ChocoboFruitRequirementListItemNode>? fruitRequirementsListNode;
        private TextNode?                                                               feedOrderLabelNode;
        private TextNode?                                                               noFruitNode;
        private ListNode<ChocoboFeedOrder, ChocoboFeedOrderListItemNode>?               feedOrderListNode;

        [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
        public ChocoboColorPreviewNativeUI
        (
            System.Action<byte> onTargetColorSelected,
            System.Action       onPreview,
            System.Action       onClear
        )
        {
            InternalName               = "OmniChocoboColorPreviewNative";
            Title                      = OmniLoc.Get("ChocoboColorPreviewTitle");
            Subtitle                   = string.Empty;
            Size                       = new(420f, 408f);
            ContentPadding             = new(8f, 0f);
            Style                      = OmniUIStyles.Standard;
            RememberClosePosition      = false;
            RespectCloseAll            = false;
            DisableClose               = true;
            EnableContextMenu          = false;
            this.onTargetColorSelected = onTargetColorSelected;
            this.onPreview             = onPreview;
            this.onClear               = onClear;
        }

        protected override unsafe void OnSetup
        (
            AtkUnitBase*   addon,
            Span<AtkValue> atkValueSpan
        )
        {
            if (WindowNode is not null)
                WindowNode.ShowCloseButton = false;

            var source = AddonHelper.GetByName("Buddy");
            if (source != null && source->WindowNode != null)
                addon->SetScale(source->WindowNode->GetScale().X / AtkUnitBase.GetGlobalUIScale(), true);
            currentLabelNode = new()
            {
                String = OmniLoc.Get("Feature.ChocoboColorPreview.CurrentColor"),
                AlignmentType = AlignmentType.Left
            };
            currentLabelNode.AttachNode(this);

            currentColorNode = new();
            currentColorNode.AttachNode(this);

            currentColorNameNode = new()
            {
                AlignmentType = AlignmentType.Left,
                TextFlags = TextFlags.Ellipsis
            };
            currentColorNameNode.AttachNode(this);

            targetLabelNode = new()
            {
                String = OmniLoc.Get("Feature.ChocoboColorPreview.TargetColor"),
                AlignmentType = AlignmentType.Left
            };
            targetLabelNode.AttachNode(this);

            targetColorNode = new();
            targetColorNode.AttachNode(this);

            targetColorDropDown = new()
            {
                GetLabelFunction = stain => stain.Name.ExtractText(),
                Options = LuminaGetter.Get<Stain>().Where(stain => stain.RowId is > 0 and <= 85).ToList(),
                MaxListOptions = 8,
                OnOptionSelected = stain => onTargetColorSelected((byte)stain.RowId)
            };
            targetColorDropDown.AttachNode(this);

            previewButton = new()
            {
                ContentPadding = new(8f, 4f),
                String = OmniLoc.Get("Feature.ChocoboColorPreview.Preview"),
                OnClick = onPreview
            };
            previewButton.AttachNode(this);

            clearButton = new()
            {
                ContentPadding = new(8f, 4f),
                String = OmniLoc.Get("Feature.ChocoboColorPreview.Clear"),
                OnClick = onClear
            };
            clearButton.AttachNode(this);

            fruitRequirementsLabelNode = new()
            {
                String = OmniLoc.Get("Feature.ChocoboColorPreview.FruitRequirements"),
                AlignmentType = AlignmentType.Left
            };
            fruitRequirementsLabelNode.AttachNode(this);

            fruitRequirementsListNode = new()
            {
                ItemSpacing = 0f,
                ShowNoResultsPlaceholder = false,
                AutoResetScroll = false,
                OptionsList = fruitRequirements
            };
            fruitRequirementsListNode.AttachNode(this);

            feedOrderLabelNode = new()
            {
                String = OmniLoc.Get("Feature.ChocoboColorPreview.FeedOrder"),
                AlignmentType = AlignmentType.Left
            };
            feedOrderLabelNode.AttachNode(this);

            noFruitNode = new()
            {
                String = OmniLoc.Get("Feature.ChocoboColorPreview.NoFruit"),
                AlignmentType = AlignmentType.Left
            };
            noFruitNode.AttachNode(this);

            feedOrderListNode = new()
            {
                ItemSpacing = 0f,
                ShowNoResultsPlaceholder = false,
                AutoResetScroll = false,
                OptionsList = feedOrder
            };
            feedOrderListNode.AttachNode(this);

            ResizeContent();
            ApplyData();
        }

        protected override unsafe void OnUpdate(AtkUnitBase* addon) {
            feedOrderListNode?.Update();
        }

        protected override unsafe void OnFinalize(AtkUnitBase* addon)
        {
            currentLabelNode           = null;
            currentColorNode           = null;
            currentColorNameNode       = null;
            targetLabelNode            = null;
            targetColorNode            = null;
            targetColorDropDown        = null;
            previewButton              = null;
            clearButton                = null;
            fruitRequirementsLabelNode = null;
            fruitRequirementsListNode  = null;
            feedOrderLabelNode         = null;
            noFruitNode                = null;
            feedOrderListNode          = null;
        }

        public void UpdateData
        (
            string                        currentColorName,
            Vector4                       currentColor,
            string                        targetColorName,
            Vector4                       targetColor,
            List<ChocoboFruitRequirement> fruitRequirements,
            List<ChocoboFeedOrder>        feedOrder
        )
        {
            this.currentColorName  = currentColorName;
            this.currentColor      = currentColor;
            this.targetColorName   = targetColorName;
            this.targetColor       = targetColor;
            this.fruitRequirements = fruitRequirements;
            this.feedOrder         = feedOrder;
            ApplyData();
        }

        private void ApplyData()
        {
            if (currentColorNode is not null)
            {
                currentColorNode.FillColor = currentColor;
            }

            if (currentColorNameNode is not null)
            {
                currentColorNameNode.String = currentColorName;
            }

            if (targetColorNode is not null)
            {
                targetColorNode.FillColor = targetColor;
            }

            if (targetColorDropDown is not null)
            {
                targetColorDropDown.LabelNode.String = targetColorName;
            }

            if (fruitRequirementsListNode is not null)
            {
                fruitRequirementsListNode.OptionsList = fruitRequirements;
                fruitRequirementsListNode.IsVisible   = fruitRequirements.Count > 0;
            }

            if (noFruitNode is not null)
            {
                noFruitNode.IsVisible = fruitRequirements.Count == 0;
            }

            if (feedOrderListNode is not null)
            {
                feedOrderListNode.OptionsList = feedOrder;
                feedOrderListNode.IsVisible   = feedOrder.Count > 0;
            }
        }

        private void ResizeContent()
        {
            var contentX = ContentStartPosition.X;
            var contentY = ContentStartPosition.Y;
            var contentWidth = ContentSize.X;
            const float LABEL_WIDTH = 76f;
            const float COLOR_SIZE = 18f;
            const float GAP = 6f;
            const float BUTTON_WIDTH = 56f;
            const float TARGET_ROW_HEIGHT = 28f;

            if (currentLabelNode is not null)
            {
                currentLabelNode.Position = new(contentX, contentY);
                currentLabelNode.Size     = new(LABEL_WIDTH, ROW_HEIGHT);
            }

            if (currentColorNode is not null)
            {
                currentColorNode.Position = new(contentX + LABEL_WIDTH, contentY + 3f);
                currentColorNode.Size     = new(COLOR_SIZE, COLOR_SIZE);
            }

            if (currentColorNameNode is not null)
            {
                currentColorNameNode.Position = new(contentX + LABEL_WIDTH + COLOR_SIZE + GAP, contentY);
                currentColorNameNode.Size     = new(contentWidth - LABEL_WIDTH - COLOR_SIZE - GAP, ROW_HEIGHT);
            }

            var targetY = contentY + ROW_HEIGHT + 6f;
            var dropdownX = contentX + LABEL_WIDTH + COLOR_SIZE + GAP;
            var dropdownWidth = MathF.Max(100f, contentWidth - LABEL_WIDTH - COLOR_SIZE - BUTTON_WIDTH * 2f - GAP * 3f);
            var previewX = dropdownX + dropdownWidth + GAP;
            var clearX = previewX + BUTTON_WIDTH + GAP;
            if (targetLabelNode is not null)
            {
                targetLabelNode.Position = new(contentX, targetY);
                targetLabelNode.Size     = new(LABEL_WIDTH, TARGET_ROW_HEIGHT);
            }

            if (targetColorDropDown is not null)
            {
                targetColorDropDown.Position = new(dropdownX, targetY);
                targetColorDropDown.Size     = new(dropdownWidth, TARGET_ROW_HEIGHT);
            }

            if (targetColorNode is not null)
            {
                targetColorNode.Position = new(contentX + LABEL_WIDTH, targetY + (TARGET_ROW_HEIGHT - COLOR_SIZE) * 0.5f);
                targetColorNode.Size     = new(COLOR_SIZE, COLOR_SIZE);
            }

            if (previewButton is not null)
            {
                previewButton.Position = new(previewX, targetY);
                previewButton.Size     = new(BUTTON_WIDTH, TARGET_ROW_HEIGHT);
            }

            if (clearButton is not null)
            {
                clearButton.Position = new(clearX, targetY);
                clearButton.Size     = new(BUTTON_WIDTH, TARGET_ROW_HEIGHT);
            }

            var fruitRequirementsY = targetY + TARGET_ROW_HEIGHT + 10f;
            if (fruitRequirementsLabelNode is not null)
            {
                fruitRequirementsLabelNode.Position = new(contentX, fruitRequirementsY);
                fruitRequirementsLabelNode.Size     = new(contentWidth, ROW_HEIGHT);
            }

            if (fruitRequirementsListNode is not null)
            {
                fruitRequirementsListNode.Position = new(contentX, fruitRequirementsY + ROW_HEIGHT);
                fruitRequirementsListNode.Size     = new(contentWidth, ChocoboFruitRequirementListItemNode.ItemHeight * 3f);
            }

            var feedOrderY = fruitRequirementsY + ROW_HEIGHT + ChocoboFruitRequirementListItemNode.ItemHeight * 3f + 8f;
            if (feedOrderLabelNode is not null)
            {
                feedOrderLabelNode.Position = new(contentX, feedOrderY);
                feedOrderLabelNode.Size     = new(contentWidth, ROW_HEIGHT);
            }

            if (noFruitNode is not null)
            {
                noFruitNode.Position = new(contentX + 8f, feedOrderY + ROW_HEIGHT);
                noFruitNode.Size     = new(contentWidth - 8f, ROW_HEIGHT);
            }

            if (feedOrderListNode is not null)
            {
                feedOrderListNode.Position = new(contentX, feedOrderY + ROW_HEIGHT);
                feedOrderListNode.Size     = new(
                    contentWidth,
                    MathF.Min(FeedListHeight, MathF.Max(ChocoboFeedOrderListItemNode.ItemHeight, ContentSize.Y - (feedOrderY + ROW_HEIGHT - contentY))));
            }
        }

        #region 常量

        private const float ROW_HEIGHT = 24f;

        #endregion
    }

}
