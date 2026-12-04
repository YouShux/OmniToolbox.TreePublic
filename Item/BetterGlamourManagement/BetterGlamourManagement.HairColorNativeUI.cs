using Dalamud.Game.ClientState.Keys;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Primitives;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.Components;
using KamiToolKit.UI.Nodes.Simplified;
using Lumina.Data;
using OmenTools.Extensions;
using TreeToolKit;

namespace OmniToolbox.TreePublic;

public sealed partial class BetterGlamourManagement
{
    private static readonly Lazy<byte[]>                                                   HairColorData = new(() =>
    {
        try
        {
            return DalamudServices.DataManager.GetFile<FileResource>("chara/xls/charamake/human.cmp")?.Data ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    });
    private static readonly Dictionary<(byte Tribe, byte Sex, bool Highlights), Vector4[]> HairPalettes  = [];

    private static bool TryGetHairPalette
    (
        byte          tribe,
        byte          sex,
        bool          highlights,
        out Vector4[] colors
    )
    {
        colors = [];
        if (tribe == 0 || sex > 1)
            return false;
        var key = highlights ? ((byte)0, (byte)0, true) : (tribe, sex, false);
        if (HairPalettes.TryGetValue(key, out var cached))
        {
            colors = cached;
            return colors.Length != 0;
        }
        var data = HairColorData.Value;
        var offset = highlights
            ? 0x2800
            : 0x4800 + ((tribe - 1) * 2 + sex) * 0x1400 + 4 * 0x400;
        const int PLAYER_COLOR_COUNT = 192;
        if (offset > data.Length - PLAYER_COLOR_COUNT * 4)
        {
            HairPalettes[key] = [];
            return false;
        }
        colors = new Vector4[PLAYER_COLOR_COUNT];
        for (var index = 0; index < PLAYER_COLOR_COUNT; index++)
        {
            var position = offset + index * 4;
            colors[index] = new(data[position] / 255f, data[position + 1] / 255f, data[position + 2] / 255f, 1f);
        }
        HairPalettes[key] = colors;
        return true;
    }

    internal sealed class BetterGlamourHairColorNativeUI : NativeAddon
    {
        private readonly Vector4[][]                 colors              = [[], []];
        private readonly byte[]                      selectedIDs         = new byte[2];
        private readonly byte[]                      originalIDs         = new byte[2];
        private readonly List<HairColorSwatchNode>[] swatches            = [[], []];
        private readonly HairColorSwatchNode?[,]     previewNodes        = new HairColorSwatchNode?[2, 2];
        private readonly TextNode?[,]                previewLabels       = new TextNode?[2, 2];
        private readonly SimpleImageNode?[]          selectionFrames     = new SimpleImageNode?[2];
        private SimpleImageNode?                     hoverFrame;
        private HairColorSwatchNode?                 hoveredSwatch;
        private Action<int, byte?>?                  onSelected;
        private Action<int>?                         onUndo;
        private Vector2                              lastContentPosition;
        private Vector2                              lastContentSize;

        [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
        public BetterGlamourHairColorNativeUI()
        {
            InternalName          = "OmniBetterGlamourHairColor";
            Title                 = OmniLoc.Get("Feature.BetterGlamourManagement.HairColors.Title");
            Subtitle              = string.Empty;
            Size                  = new(340f, 360f);
            ContentPadding        = new(10f, 8f);
            RememberClosePosition = true;
            CreateWindowNode      = static () => new WindowNode { ShowCloseButton = true };
        }

        public void OpenFor
        (
            Vector4[]         hairPalette,
            Vector4[]         highlightPalette,
            byte              hairColor,
            byte              highlightColor,
            byte              originalHairColor,
            byte              originalHighlightColor,
            Action<int, byte?> selected,
            Action<int>        undo
        )
        {
            colors[0]      = hairPalette;
            colors[1]      = highlightPalette;
            selectedIDs[0] = hairColor;
            selectedIDs[1] = highlightColor;
            originalIDs[0] = originalHairColor;
            originalIDs[1] = originalHighlightColor;
            onSelected     = selected;
            onUndo         = undo;
            if (!IsOpen)
                Size = GetRequiredContentSize() + new Vector2(ContentPadding.X * 2f + 8f, ContentPadding.Y + 54f);
            else
                RebuildPalettes();
            this.OpenOrFocus();
        }

        public void RefreshAppearance
        (
            byte hairColor,
            byte highlightColor
        )
        {
            if (!IsOpen)
                return;
            selectedIDs[0] = hairColor;
            selectedIDs[1] = highlightColor;
            RefreshSelection();
        }

        protected override unsafe void OnSetup
        (
            AtkUnitBase*   addon,
            Span<AtkValue> atkValueSpan
        )
        {
            for (var channel = 0; channel < colors.Length; channel++)
            {
                for (var comparison = 0; comparison < 2; comparison++)
                {
                    var label = new TextNode
                    {
                        String = OmniLoc.Get(comparison == 0
                            ? "Feature.BetterGlamourManagement.HairColors.Current"
                            : "Feature.BetterGlamourManagement.HairColors.Original"),
                        AlignmentType = AlignmentType.Center,
                        FontSize = 14,
                        TextFlags = TextFlags.None
                    };
                    label.AttachNode(this);
                    previewLabels[channel, comparison] = label;
                    var preview = new HairColorSwatchNode();
                    preview.AttachNode(this);
                    previewNodes[channel, comparison] = preview;
                }
            }
            RebuildPalettes();
        }

        protected override unsafe void OnUpdate(AtkUnitBase* addon)
        {
            ResizeContent();
        }

        protected override unsafe void OnHide(AtkUnitBase* addon)
        {
            RootNode.HideTooltip();
            SetHoveredSwatch(null);
            onSelected = null;
            onUndo     = null;
        }

        protected override unsafe void OnFinalize(AtkUnitBase* addon)
        {
            Array.Clear(previewNodes);
            Array.Clear(previewLabels);
            Array.Clear(selectionFrames);
            hoverFrame   = null;
            hoveredSwatch = null;
            for (var channel = 0; channel < colors.Length; channel++)
            {
                swatches[channel].Clear();
                colors[channel] = [];
            }
            onSelected          = null;
            onUndo              = null;
            lastContentPosition = lastContentSize = Vector2.Zero;
        }

        private unsafe void RebuildPalettes()
        {
            SetHoveredSwatch(null);
            NativeNodeDetach.DetachAndDispose(hoverFrame);
            hoverFrame = null;
            for (var channel = 0; channel < colors.Length; channel++)
            {
                var previousFrame = selectionFrames[channel];
                selectionFrames[channel] = null;
                NativeNodeDetach.DetachAndDispose(previousFrame);
                var nodes = swatches[channel];
                while (nodes.Count > colors[channel].Length)
                {
                    var removed = nodes[^1];
                    nodes.RemoveAt(nodes.Count - 1);
                    NativeNodeDetach.DetachAndDestroyComponent(removed);
                }
                var paletteChannel = channel;
                var name = OmniLoc.Get(channel == 0
                    ? "Feature.BetterGlamourManagement.HairColor"
                    : "Feature.BetterGlamourManagement.HighlightColor");
                var hint = OmniLoc.Get("Feature.BetterGlamourManagement.HairColors.PaletteClickHint");
                for (var index = 0; index < colors[channel].Length; index++)
                {
                    if (index >= nodes.Count)
                    {
                        var colorID = (byte)index;
                        var swatch = new HairColorSwatchNode();
                        swatch.CollisionNode.ShowClickableCursor = true;
                        swatch.CollisionNode.AddEvent(AtkEventType.MouseOver, () => SetHoveredSwatch(swatch));
                        swatch.CollisionNode.AddEvent(AtkEventType.MouseOut, () =>
                        {
                            if (ReferenceEquals(hoveredSwatch, swatch))
                                SetHoveredSwatch(null);
                        });
                        swatch.CollisionNode.AddEvent(AtkEventType.MouseClick, (_, _, _, _, eventData) =>
                        {
                            if (eventData is null)
                                return;
                            if (eventData->IsLeftClick)
                                onSelected?.Invoke(paletteChannel, colorID);
                            else if (eventData->IsRightClick)
                            {
                                if (DalamudServices.KeyState[VirtualKey.CONTROL])
                                    onUndo?.Invoke(paletteChannel);
                                else
                                    onSelected?.Invoke(paletteChannel, null);
                            }
                        });
                        swatch.AttachNode(this);
                        nodes.Add(swatch);
                    }
                    nodes[index].Color = colors[channel][index];
                    nodes[index].CollisionNode.SetTextTooltip($"{name}：{index}\n{hint}");
                }
                var frame = CreateColorFrame(new(SWATCH_WIDTH + 4f, SWATCH_HEIGHT + 4f));
                frame.AttachNode(this);
                selectionFrames[channel] = frame;
            }
            hoverFrame = CreateColorFrame(new(SWATCH_WIDTH, SWATCH_HEIGHT));
            hoverFrame.Alpha = 0.65f;
            hoverFrame.AttachNode(this);
            lastContentSize = Vector2.Zero;
            ResizeContent();
            NativeNodeDetach.UpdateNodeLists((AtkUnitBase*)this);
        }

        private static SimpleImageNode CreateColorFrame(Vector2 size) => new()
        {
            TexturePath = "ui/uld/CharaMake.tex",
            TextureCoordinates = new(428f, 180f),
            TextureSize = new(20f, 16f),
            Size = new(20f, 16f),
            Scale = size / new Vector2(20f, 16f),
            IsVisible = false
        };

        private void SetHoveredSwatch(HairColorSwatchNode? swatch)
        {
            hoveredSwatch = swatch;
            if (hoverFrame is not { } frame)
                return;
            frame.IsVisible = swatch is not null;
            if (swatch is not null)
                frame.Position = swatch.Position;
        }

        private void RefreshSelection()
        {
            for (var channel = 0; channel < colors.Length; channel++)
            {
                if (selectionFrames[channel] is { } frame)
                {
                    var index = selectedIDs[channel];
                    frame.IsVisible = index < swatches[channel].Count;
                    if (frame.IsVisible)
                        frame.Position = swatches[channel][index].Position - new Vector2(2f);
                    frame.Alpha = 1f;
                }
                for (var comparison = 0; comparison < 2; comparison++)
                {
                    if (previewNodes[channel, comparison] is not { } preview)
                        continue;
                    var index = comparison == 0 ? selectedIDs[channel] : originalIDs[channel];
                    preview.IsVisible = index < colors[channel].Length;
                    if (preview.IsVisible)
                        preview.Color = colors[channel][index];
                }
            }
            SetHoveredSwatch(hoveredSwatch);
        }

        private void ResizeContent()
        {
            var requiredSize = GetRequiredContentSize();
            if (ContentSize != requiredSize)
                SetWindowSize(Size - ContentSize + requiredSize);
            if (lastContentPosition == ContentStartPosition && lastContentSize == ContentSize)
                return;
            lastContentPosition = ContentStartPosition;
            lastContentSize     = ContentSize;
            var comparisonY = ContentStartPosition.Y + requiredSize.Y - 46f;
            for (var channel = 0; channel < colors.Length; channel++)
            {
                var start = ContentStartPosition + new Vector2(2f + channel * (GRID_WIDTH + PANEL_GAP), 0f);
                for (var index = 0; index < swatches[channel].Count; index++)
                {
                    swatches[channel][index].Position = start + new Vector2(index % COLUMN_COUNT * SWATCH_WIDTH, index / COLUMN_COUNT * SWATCH_HEIGHT);
                    swatches[channel][index].Size     = new(SWATCH_WIDTH, SWATCH_HEIGHT);
                }
                for (var comparison = 0; comparison < 2; comparison++)
                {
                    var position = new Vector2(start.X + comparison * (GRID_WIDTH + 4f) / 2f, comparisonY);
                    if (previewLabels[channel, comparison] is { } label)
                    {
                        label.Position = position;
                        label.Size     = new((GRID_WIDTH - 4f) / 2f, 20f);
                    }
                    if (previewNodes[channel, comparison] is { } preview)
                    {
                        preview.Position = position + new Vector2(0f, 20f);
                        preview.Size     = new((GRID_WIDTH - 4f) / 2f, 24f);
                    }
                }
            }
            RefreshSelection();
        }

        private Vector2 GetRequiredContentSize() => new(
            GRID_WIDTH * 2f + PANEL_GAP + 4f,
            Math.Max((colors[0].Length + COLUMN_COUNT - 1) / COLUMN_COUNT, (colors[1].Length + COLUMN_COUNT - 1) / COLUMN_COUNT) * SWATCH_HEIGHT + 58f);

        private sealed class HairColorSwatchNode : SimpleComponentNode
        {
            private readonly ColorImageNode colorNode = new();

            public HairColorSwatchNode() => colorNode.AttachNode(this);

            public override Vector4 Color
            {
                get => colorNode.Color;
                set => colorNode.Color = value;
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                colorNode.Size = Size;
            }
        }

        #region 常量

        private const int   COLUMN_COUNT  = 8;
        private const float SWATCH_WIDTH  = 24f;
        private const float SWATCH_HEIGHT = 18f;
        private const float GRID_WIDTH    = COLUMN_COUNT * SWATCH_WIDTH;
        private const float PANEL_GAP     = 20f;

        #endregion
    }
}
