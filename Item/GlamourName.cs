using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using InteropGenerator.Runtime;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes;
using Lumina.Text.ReadOnly;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using TreeToolKit;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class GlamourName : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        PreviewImageURL =
            "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Item/GlamourName-1.png"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "GlamourNameTitle",
            ["Description"] = "GlamourNameDescription"
        });

    private TextNode? replacementNode;
    private nint      attachedAddon;
    private bool      glamourActive;
    private (string Original, string Glamour, ushort Width, ushort Height, byte FontSize) renderedKey;

    protected override void OnStart(FeatureLifetime activation)
    {
        var addonEvents = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        activation.OnStopping(addonEvents.Dispose);
        addonEvents.Register(AddonEvent.PostRequestedUpdate, ITEM_DETAIL_ADDON_NAME, OnPostRequestedUpdate);
        addonEvents.Register(AddonEvent.PostUpdate, ITEM_DETAIL_ADDON_NAME, OnPostUpdate);
        addonEvents.Register(AddonEvent.PreFinalize, ITEM_DETAIL_ADDON_NAME, OnPreFinalize);
        TooltipManager.Instance().TriggerItemDetailUpdate();
    }

    protected override void OnStop()
    {
        ReleaseReplacementNode((AddonItemDetail*)Addons.ItemDetail);
        TooltipManager.Instance().TriggerItemDetailUpdate();
    }

    private void OnPreFinalize(AddonEvent _, AddonArgs args) =>
        ReleaseReplacementNode((AddonItemDetail*)args.Addon.Address);

    private void OnPostRequestedUpdate(AddonEvent _, AddonArgs args)
    {
        var addon = (AddonItemDetail*)args.Addon.Address;
        if (addon == null || !((AtkUnitBase*)addon)->IsAddonAndNodesReady() || addon->ItemNameText == null)
        {
            return;
        }

        var agent = AgentItemDetail.Instance();
        if (agent == null)
        {
            RestoreVanillaName(addon);
            return;
        }

        var rawItemID = agent->ItemId;
        if (rawItemID > EVENT_ITEM_ID_MIN)
        {
            RestoreVanillaName(addon);
            return;
        }

        var baseItemID = rawItemID > HQ_ITEM_ID_OFFSET
            ? rawItemID % HQ_ITEM_ID_OFFSET
            : rawItemID > COLLECTIBLE_ITEM_ID_OFFSET
                ? rawItemID % COLLECTIBLE_ITEM_ID_OFFSET
                : rawItemID;
        if (baseItemID is 0 or EXCLUDED_ITEM_ID)
        {
            RestoreVanillaName(addon);
            return;
        }

        var stringArrayData = AtkStage.Instance()->GetStringArrayData(StringArrayType.ItemDetail);
        if (stringArrayData == null || stringArrayData->StringArray == null)
        {
            RestoreVanillaName(addon);
            return;
        }

        var originalName = ReadTooltipString(stringArrayData, (int)TooltipItemField.Name);
        var glamourName = ReadTooltipString(stringArrayData, (int)TooltipItemField.GlamourName);
        if (originalName.IsEmpty || glamourName.IsEmpty)
        {
            RestoreVanillaName(addon);
            return;
        }

        var originalText = originalName.ExtractText();
        var glamourText = glamourName.ExtractText();
        if (string.IsNullOrWhiteSpace(originalText) ||
            string.IsNullOrWhiteSpace(glamourText) ||
            string.Equals(originalText, glamourText, StringComparison.Ordinal))
        {
            RestoreVanillaName(addon);
            return;
        }

        var vanilla = addon->ItemNameText;
        EnsureReplacementNode(addon, vanilla);
        if (replacementNode is null)
        {
            RestoreVanillaName(addon);
            return;
        }

        var node = replacementNode.Node;
        if (node == null)
        {
            RestoreVanillaName(addon);
            return;
        }

        SyncStyle(node, vanilla);

        var nextKey = (originalText, glamourText, vanilla->AtkResNode.Width, vanilla->AtkResNode.Height, vanilla->FontSize);
        if (renderedKey != nextKey)
        {
            renderedKey = nextKey;
            ApplyCombinedText(node, vanilla, originalName, glamourName);
        }

        // 隐藏游戏原生名称节点并用独立 TextNode 承载双行名称，避免原生交替动画和切换时闪烁或清空文本。
        glamourActive = true;
        vanilla->AtkResNode.ToggleVisibility(false);
        node->AtkResNode.ToggleVisibility(true);
    }

    private void OnPostUpdate(AddonEvent _, AddonArgs args)
    {
        if (!glamourActive || replacementNode is null || attachedAddon != args.Addon.Address)
        {
            return;
        }

        var addon = (AddonItemDetail*)args.Addon.Address;
        if (addon == null || addon->ItemNameText == null)
        {
            return;
        }

        if (addon->ItemNameText->AtkResNode.IsVisible())
        {
            addon->ItemNameText->AtkResNode.ToggleVisibility(false);
        }

        var node = replacementNode.Node;
        if (node != null && !node->AtkResNode.IsVisible())
        {
            node->AtkResNode.ToggleVisibility(true);
        }
    }

    private void EnsureReplacementNode(AddonItemDetail* addon, AtkTextNode* vanilla)
    {
        if (replacementNode is not null && attachedAddon == (nint)addon && replacementNode.Node != null)
        {
            return;
        }

        ReleaseReplacementNode(attachedAddon == (nint)addon ? addon : null);
        var node = new TextNode();
        node.AttachNode(vanilla, NodePosition.BeforeTarget);
        replacementNode = node;
        attachedAddon   = (nint)addon;
        renderedKey     = default;
        NativeNodeDetach.UpdateNodeLists((AtkUnitBase*)addon);
    }

    private void RestoreVanillaName(AddonItemDetail* addon)
    {
        glamourActive = false;
        if (replacementNode is { Node: var node } && node != null)
        {
            node->AtkResNode.ToggleVisibility(false);
        }

        if (addon != null && addon->ItemNameText != null)
        {
            addon->ItemNameText->AtkResNode.ToggleVisibility(true);
        }
    }

    private void ReleaseReplacementNode(AddonItemDetail* addon)
    {
        glamourActive = false;
        renderedKey   = default;
        var targetAddon = addon != null ? addon : (AddonItemDetail*)attachedAddon;
        if (addon != null && addon->ItemNameText != null)
        {
            addon->ItemNameText->AtkResNode.ToggleVisibility(true);
        }

        if (replacementNode is not null)
        {
            NativeNodeDetach.DetachAndDestroy(replacementNode);
            replacementNode = null;
            if (targetAddon != null)
            {
                NativeNodeDetach.UpdateNodeLists((AtkUnitBase*)targetAddon);
            }
        }

        attachedAddon = 0;
    }

    private static ReadOnlySeString ReadTooltipString(StringArrayData* stringArrayData, int index)
    {
        if ((uint)index >= (uint)stringArrayData->AtkArrayData.Size)
        {
            return default;
        }

        var entry = stringArrayData->StringArray[index];
        return entry.HasValue ? new ReadOnlySeString(new CStringPointer(entry.Value).AsSpan()) : default;
    }

    private static void SyncStyle(AtkTextNode* target, AtkTextNode* source)
    {
        target->AtkResNode.SetPositionFloat(source->AtkResNode.X, source->AtkResNode.Y);
        target->AtkResNode.SetWidth(source->AtkResNode.Width);
        target->AtkResNode.SetHeight(source->AtkResNode.Height);
        target->TextFlags         = source->TextFlags | TextFlags.MultiLine;
        target->AlignmentFontType = source->AlignmentFontType;
        target->LineSpacing       = source->LineSpacing;
        target->CharSpacing       = source->CharSpacing;
        target->TextColor         = source->TextColor;
        target->EdgeColor         = source->EdgeColor;
        target->BackgroundColor   = source->BackgroundColor;
        target->AtkResNode.Color  = source->AtkResNode.Color with { A = byte.MaxValue };
    }

    private static void ApplyCombinedText
    (
        AtkTextNode*     node,
        AtkTextNode*     vanilla,
        ReadOnlySeString originalName,
        ReadOnlySeString glamourName
    )
    {
        using var builder = new RentedSeStringBuilder();
        var combined = builder.Builder
            .Append(originalName)
            .Append('\n')
            .Append(glamourName)
            .GetViewAsSpan();

        var fontSize = vanilla->FontSize == 0 ? DEFAULT_FONT_SIZE : vanilla->FontSize;
        var maxHeight = Math.Max(MAX_TWO_LINE_HEIGHT, vanilla->AtkResNode.Height);
        while (true)
        {
            node->FontSize = fontSize;
            node->SetText(combined);
            ushort width;
            ushort height;
            node->GetTextDrawSize(&width, &height);
            if (height <= maxHeight || fontSize <= MIN_FONT_SIZE)
            {
                break;
            }

            fontSize--;
        }
    }

    #region 常量

    private const string ITEM_DETAIL_ADDON_NAME = "ItemDetail";

    private const uint EVENT_ITEM_ID_MIN = 2_000_000;

    private const uint HQ_ITEM_ID_OFFSET = 1_000_000;

    private const uint COLLECTIBLE_ITEM_ID_OFFSET = 500_000;

    private const uint EXCLUDED_ITEM_ID = 46982;

    private const byte DEFAULT_FONT_SIZE = 14;

    private const byte MIN_FONT_SIZE = 10;

    private const ushort MAX_TWO_LINE_HEIGHT = 35;

    #endregion
}
