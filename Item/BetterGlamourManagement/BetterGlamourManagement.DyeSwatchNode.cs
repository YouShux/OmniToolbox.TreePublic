using System.IO;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.Simplified;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Lumina;
using TreeToolKit;

namespace OmniToolbox.TreePublic;

public sealed partial class BetterGlamourManagement
{
    internal sealed class BetterGlamourDyeSwatchNode : SimpleComponentNode
    {
        private static (string Path, long WriteTicks, bool Usable) metallicOverlayCache;

        private BetterGlamourDyeGridRow? row;
        private readonly ResNode         colorGroup;
        private readonly SimpleImageNode colorNode;
        private readonly SimpleImageNode metallicShadowNode;
        private readonly SimpleImageNode metallicHighlightNode;
        private readonly SimpleImageNode selectedNode;
        private readonly SimpleImageNode selectedOutlineNode;
        private readonly SimpleImageNode hoveredNode;
        private readonly SimpleImageNode hoveredOutlineNode;
        private readonly SimpleImageNode selectedCheckNode;
        private readonly SimpleImageNode missingDyeNode;

        public unsafe BetterGlamourDyeSwatchNode(int index)
        {
            colorGroup = new()
            {
                Position = new(-5f),
                Size = new(40f)
            };
            colorGroup.AttachNode(this);
            colorNode = new()
            {
                TexturePath = "ui/uld/ListColorChooser.tex",
                TextureCoordinates = new(0f, 48f),
                TextureSize = new(40f, 40f),
                Size = new(40f, 40f),
                WrapMode = WrapMode.Stretch
            };
            colorNode.AttachNode(colorGroup);
            metallicShadowNode = CreateMetallicLayer(false);
            metallicShadowNode.AttachNode(colorGroup);
            metallicHighlightNode = CreateMetallicLayer(true);
            metallicHighlightNode.AttachNode(colorGroup);
            selectedNode = new()
            {
                TexturePath = "ui/uld/ListColorChooser.tex",
                TextureCoordinates = new(40f, 48f),
                TextureSize = new(40f, 40f),
                Position = new(-5f, -5f),
                Size = new(40f, 40f),
                WrapMode = WrapMode.Stretch,
                IsVisible = false
            };
            selectedNode.AttachNode(this);
            selectedOutlineNode = new()
            {
                TexturePath = "ui/uld/ListColorChooser.tex",
                TextureCoordinates = new(85f, 53f),
                TextureSize = new(30f),
                Size = new(30f),
                WrapMode = WrapMode.Stretch,
                IsVisible = false
            };
            selectedOutlineNode.AttachNode(this);
            hoveredNode = new()
            {
                TexturePath = "ui/uld/ListColorChooser.tex",
                TextureCoordinates = new(40f, 48f),
                TextureSize = new(40f),
                Position = new(-5f),
                Size = new(40f),
                WrapMode = WrapMode.Stretch,
                IsVisible = false
            };
            hoveredNode.AttachNode(this);
            hoveredOutlineNode = new()
            {
                TexturePath = "ui/uld/ListColorChooser.tex",
                TextureCoordinates = new(85f, 53f),
                TextureSize = new(30f),
                Size = new(30f),
                WrapMode = WrapMode.Stretch,
                IsVisible = false
            };
            hoveredOutlineNode.AttachNode(this);
            selectedCheckNode = new()
            {
                TexturePath = "ui/uld/ListColorChooser.tex",
                TextureCoordinates = new(120f, 64f),
                TextureSize = new(16f, 16f),
                Size = new(16f, 16f),
                WrapMode = WrapMode.Stretch,
                IsVisible = false
            };
            selectedCheckNode.AttachNode(this);
            missingDyeNode = new()
            {
                TexturePath = "ui/uld/ListColorChooser.tex",
                TextureCoordinates = new(120f, 48f),
                TextureSize = new(16f, 16f),
                Size = new(16f, 16f),
                WrapMode = WrapMode.Stretch,
                IsVisible = false
            };
            missingDyeNode.AttachNode(this);
            CollisionNode.AddEvent(AtkEventType.MouseOver, () =>
            {
                if (row is not null && index < row.Options.Count)
                    SetHovered(true);
            });
            CollisionNode.AddEvent(AtkEventType.MouseOut, ClearHover);
            CollisionNode.AddEvent(AtkEventType.MouseClick, (_, _, _, _, eventData) =>
            {
                if (row is null || index >= row.Options.Count || eventData is null)
                    return;
                if (eventData->IsLeftClick)
                {
                    ClearHover();
                    row.OnSelected(row.Options[index]);
                }
                else if (eventData->IsRightClick)
                {
                    ClearHover();
                    row.ContextRequested?.Invoke(row.Options[index]);
                }
            });
            CollisionNode.ShowClickableCursor = true;
        }

        public void SetOption
        (
            GlamourDyeOption?       option,
            BetterGlamourDyeGridRow itemRow
        )
        {
            ClearHover();
            row       = itemRow;
            IsVisible = option is not null;
            if (option is not { } dye)
            {
                CollisionNode.SetTextTooltip(string.Empty);
                return;
            }

            CollisionNode.AddNodeFlags(NodeFlags.HasCollision);
            var hasStain = SetDyeAppearance(dye, out var stain);
            CollisionNode.SetTextTooltip(dye.Name);
            selectedNode.IsVisible      = selectedOutlineNode.IsVisible = dye.ID == itemRow.SelectedID;
            selectedCheckNode.IsVisible = dye.ID == itemRow.OriginalID;
            missingDyeNode.IsVisible    = !hasStain || !HasDye(stain);
        }

        public void SetPreview(byte stainID)
        {
            ClearHover();
            row = null;
            CollisionNode.RemoveNodeFlags(NodeFlags.HasCollision);
            var dye = DyeOptions.Find(option => option.ID == stainID);
            SetDyeAppearance(dye, out _);
            selectedNode.IsVisible = selectedOutlineNode.IsVisible = selectedCheckNode.IsVisible = missingDyeNode.IsVisible = false;
        }

        public void SetHovered(bool hovered)
        {
            if (!hovered)
            {
                ClearHover();
                return;
            }
            hoveredNode.IsVisible = hoveredOutlineNode.IsVisible = !selectedNode.IsVisible;
        }

        public void ClearHover()
        {
            hoveredNode.IsVisible = hoveredOutlineNode.IsVisible = false;
            CollisionNode.HideTooltip();
        }

        private bool SetDyeAppearance
        (
            GlamourDyeOption dye,
            out Stain        stain
        )
        {
            var hasStain = LuminaGetter.TryGetRow(dye.ID, out stain);
            colorNode.TextureCoordinates = dye.ID == 0 ? new(88f, 88f) : new(0f, 48f);
            colorGroup.MultiplyColor     = dye.ID == 0 ? Vector3.Zero : new(dye.Color.X, dye.Color.Y, dye.Color.Z);
            metallicShadowNode.IsVisible = metallicHighlightNode.IsVisible =
                hasStain && stain.IsMetallic && HasUsableMetallicOverlay(metallicShadowNode);
            return hasStain;
        }

        private static bool HasUsableMetallicOverlay(SimpleImageNode metallicNode)
        {
            var loadedPath = metallicNode.TexturePath;
            if (loadedPath.Length == 0)
                return false;

            var filePath = loadedPath;
            if (filePath[0] == '|')
            {
                var separator = filePath.IndexOf('|', 1);
                if (separator >= 0 && separator + 1 < filePath.Length)
                    filePath = filePath[(separator + 1)..];
            }

            if (!Path.IsPathRooted(filePath))
                return true;

            if (!File.Exists(filePath))
                return false;

            var writeTicks = File.GetLastWriteTimeUtc(filePath).Ticks;
            if (metallicOverlayCache.Path == filePath && metallicOverlayCache.WriteTicks == writeTicks)
                return metallicOverlayCache.Usable;

            // 部分 UI Mod 清空了 ListColorChooser 的金属渐变分片，乘法混合 (0x40) 叠加全零像素会使色块变黑。
            var usable = HasMetallicGradientPixels(filePath);
            metallicOverlayCache = (filePath, writeTicks, usable);
            return usable;
        }

        private static bool HasMetallicGradientPixels(string filePath)
        {
            try
            {
                var texture = DalamudServices.DataManager.GameData.GetFileFromDisk<TexFile>(filePath);
                var width = (int)texture.Header.Width;
                var height = (int)texture.Header.Height;
                var pixels = texture.ImageData;
                if (width <= 0 || height <= 0 || pixels.Length < width * height * 4)
                    return false;

                var startX = Math.Clamp((int)MathF.Floor(54f * width / 144f), 0, width);
                var endX   = Math.Clamp((int)MathF.Ceiling(82f * width / 144f), startX, width);
                var startY = Math.Clamp((int)MathF.Floor(94f * height / 136f), 0, height);
                var endY   = Math.Clamp((int)MathF.Ceiling(122f * height / 136f), startY, height);
                for (var y = startY; y < endY; y++)
                {
                    var rowOffset = y * width * 4;
                    for (var x = startX; x < endX; x++)
                    {
                        var offset = rowOffset + x * 4;
                        if (pixels[offset + 3] > 0 &&
                            (pixels[offset] > 128 || pixels[offset + 1] > 128 || pixels[offset + 2] > 128))
                            return true;
                    }
                }

                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static unsafe SimpleImageNode CreateMetallicLayer(bool highlight)
        {
            var flags = highlight
                ? (ImageNodeFlags)0x20 | ImageNodeFlags.FlipH | ImageNodeFlags.FlipV
                : (ImageNodeFlags)0x40;
            var native = AtkStage.Instance()->RaptureAtkUnitManager->GetAddonByName("ColorantColoring");
            var preview = native is null ? null : native->GetComponentByNodeId(40);
            var image = preview is null ? null : preview->UldManager.SearchNodeById(highlight ? 8U : 9U);
            if (image is not null && image->Type == NodeType.Image)
                flags = ((AtkImageNode*)image)->Flags;
            return new()
            {
                TexturePath = "ui/uld/ListColorChooser.tex",
                // 混合层仅覆盖色块，避免透明留边参与混合。
                TextureCoordinates = new(54f, 94f),
                TextureSize = new(28f),
                Position = new(6f),
                Size = new(28f),
                WrapMode = WrapMode.Stretch,
                ImageNodeFlags = flags,
                AddColor = new(highlight ? 0f : -128f / 255f),
                Alpha = 191f / 255f,
                IsVisible = false
            };
        }

        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();
            if (Width <= 0f || Height <= 0f || colorNode is null ||
                selectedNode is null || selectedCheckNode is null || missingDyeNode is null)
                return;
            selectedCheckNode.Position = new(16f, -2f);
            missingDyeNode.Position    = new(0f, 14f);
        }

        private static unsafe bool HasDye(Stain stain)
        {
            var inventory = InventoryManager.Instance();
            if (inventory == null)
                return false;
            foreach (var dye in stain.Item)
            {
                if (dye.RowId != 0 && inventory->GetInventoryItemCount(dye.RowId, checkEquipped: false, checkArmory: false) > 0)
                    return true;
            }
            return false;
        }
    }

}
