using FFXIVClientStructs.FFXIV.Component.GUI;

namespace OmniToolbox.TreePublic;

internal sealed unsafe class ListItemLockStateCache
{
    private readonly Dictionary<nint, NodeFlags> nodeFlags  = [];
    private readonly Dictionary<nint, NodeAlpha> nodeAlphas = [];

    public void Apply
    (
        AtkComponentListItemRenderer* renderer,
        bool                          locked
    )
    {
        if (renderer == null)
        {
            return;
        }

        var owner = renderer->AtkComponentButton.AtkComponentBase.OwnerNode;
        if (owner != null)
        {
            ApplyInteraction(&owner->AtkResNode, locked, 0);
        }

        var root = renderer->UldManager.RootNode;
        if (root == null)
        {
            return;
        }

        ApplyAlpha(root, locked, 0);
        ApplyInteraction(root, locked, 0);
    }

    public void Restore()
    {
        foreach (var (address, flags) in nodeFlags)
        {
            var node = (AtkResNode*)address;
            // 仅还原交互位，避免覆写 NodeFlags.Enabled 导致 SetItemDisabledState(false)/SetEnabledState(true) 误判已启用而跳过时间轴恢复。
            node->NodeFlags = (node->NodeFlags & ~INTERACTION_FLAGS) | (flags & INTERACTION_FLAGS);
            node->DrawFlags |= 0x1;
        }

        foreach (var (address, alpha) in nodeAlphas)
        {
            var node = (AtkResNode*)address;
            node->Color.A = alpha.Node;
            if (alpha.IsText && node->Type == NodeType.Text)
            {
                var text = (AtkTextNode*)node;
                text->TextColor.A = alpha.Text;
                text->EdgeColor.A = alpha.Edge;
            }

            node->DrawFlags |= 0x1;
        }

        Forget();
    }

    public void Forget()
    {
        nodeFlags.Clear();
        nodeAlphas.Clear();
    }

    private void ApplyAlpha
    (
        AtkResNode* node,
        bool        locked,
        int         depth
    )
    {
        if (node == null || depth > MAX_DEPTH)
        {
            return;
        }

        var address = (nint)node;
        if (locked)
        {
            if (!nodeAlphas.ContainsKey(address))
            {
                nodeAlphas[address] = node->Type == NodeType.Text
                    ? new(node->Color.A, ((AtkTextNode*)node)->TextColor.A, ((AtkTextNode*)node)->EdgeColor.A, true)
                    : new(node->Color.A, 0, 0, false);
            }

            node->Color.A = LOCKED_ALPHA;
            if (node->Type == NodeType.Text)
            {
                var text = (AtkTextNode*)node;
                text->TextColor.A = LOCKED_ALPHA;
                text->EdgeColor.A = LOCKED_ALPHA;
            }

            node->DrawFlags |= 0x1;
        }
        else if (nodeAlphas.Remove(address, out var original))
        {
            node->Color.A = original.Node;
            if (original.IsText && node->Type == NodeType.Text)
            {
                var text = (AtkTextNode*)node;
                text->TextColor.A = original.Text;
                text->EdgeColor.A = original.Edge;
            }

            node->DrawFlags |= 0x1;
        }

        for (var child = node->ChildNode; child != null; child = child->PrevSiblingNode)
        {
            ApplyAlpha(child, locked, depth + 1);
        }
    }

    private void ApplyInteraction
    (
        AtkResNode* node,
        bool        locked,
        int         depth
    )
    {
        if (node == null || depth > MAX_DEPTH)
        {
            return;
        }

        var address = (nint)node;
        if (!locked && nodeFlags.Remove(address, out var original))
        {
            node->NodeFlags = (node->NodeFlags & ~INTERACTION_FLAGS) | (original & INTERACTION_FLAGS);
        }
        else if (locked && ((node->NodeFlags & INTERACTION_FLAGS) != 0 || node->Type == NodeType.Collision))
        {
            if (!nodeFlags.ContainsKey(address))
            {
                nodeFlags[address] = node->NodeFlags;
            }

            node->NodeFlags &= ~INTERACTION_FLAGS;
        }

        for (var child = node->ChildNode; child != null; child = child->PrevSiblingNode)
        {
            ApplyInteraction(child, locked, depth + 1);
        }
    }

    private readonly record struct NodeAlpha
    (
        byte Node,
        byte Text,
        byte Edge,
        bool IsText
    );

    #region 常量

    private const byte LOCKED_ALPHA = 0x90;

    private const NodeFlags INTERACTION_FLAGS =
        NodeFlags.RespondToMouse | NodeFlags.EmitsEvents | NodeFlags.HasCollision;

    internal const int MAX_DEPTH = 8;

    #endregion
}
