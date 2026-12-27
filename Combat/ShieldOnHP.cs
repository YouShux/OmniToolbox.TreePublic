using OmniToolbox.UI.Widgets;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.NativeUI;
using OmniToolbox.UI.Theme;
using TreeTools.UI;
using Control = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class ShieldOnHP(ShieldOnHP.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "ShieldOnHPTitle",
            ["Description"] = "ShieldOnHPDescription",
            ["Feature.ShieldOnHP.Color"] = "Feature.ShieldOnHP.Color",
            ["Feature.ShieldOnHP.ShowBar"] = "Feature.ShieldOnHP.ShowBar",
            ["Feature.ShieldOnHP.ShowBar.Help"] = "Feature.ShieldOnHP.ShowBar.Help"
        });

    private uint              shieldTextAmount;
    private string            shieldText = string.Empty;
    private nint              shieldTextFont;
    private float             shieldTextFontSize;
    private Vector2           shieldTextSize;
    private long              shieldTextFontRevision;
    private AtkUnitBase*      cachedParameterWidget;
    private AtkComponentNode* cachedHpBar;
    private AtkNineGridNode*  cachedHpNineGrid;
    private AtkNineGridNode*  cachedShieldBar;
    private AtkNineGridNode*  cachedOverShieldBar;
    private bool              shieldBarsActive;

    protected override void OnStart(FeatureLifetime activation)
    {
        InvalidateNodeCache();
        Fonts.Observe(FontManager.Instance().MiedingerMidFont140);
        var lifetime = Activation;
        lifetime.Add(() =>
        {
            InvalidateNodeCache();
            RemoveNodes(AddonHelper.GetByName(PARAMETER_WIDGET_ADDON_NAME));
            shieldText = string.Empty;
            shieldTextSize = Vector2.Zero;
        });
        var addonEvents = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        lifetime.OnStopping(addonEvents.Dispose);
        addonEvents.Register(
            AddonEvent.PreFinalize,
            PARAMETER_WIDGET_ADDON_NAME,
            OnParameterWidgetFinalize);

        if (!FrameworkManager.Instance().Reg(OnUpdate, 33))
        {
            throw new InvalidOperationException("Shield-on-HP update registration failed.");
        }

        lifetime.OnStopping(() => FrameworkManager.Instance().Unreg(OnUpdate));
        lifetime.OnStopping(() => DalamudServices.PluginInterface.UiBuilder.Draw -= DrawShieldValue);
        DalamudServices.PluginInterface.UiBuilder.Draw += DrawShieldValue;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var showBar = config.ShowBar;
        var showBarLabel = OmniLoc.Get(this, "Feature.ShieldOnHP.ShowBar");
        var shouldSave = OmniControls.Checkbox(
            $"{showBarLabel}##shieldOnHPShowBar",
            ref showBar);
        if (shouldSave)
        {
            config.ShowBar = showBar;
        }

        OmniControls.SameLineOrWrap(ImGui.GetTextLineHeight(), OmniTheme.Scale(4f));
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.ShieldOnHP.ShowBar.Help"), referenceText: showBarLabel);
        OmniControls.SameLineOrWrap(OmniTextMeasurements.Measure(OmniLoc.Get(this, "Feature.ShieldOnHP.Color")).X +
            ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X, OmniTheme.ContentGap());
        using (ImRaii.Disabled(!config.ShowBar))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.ShieldOnHP.Color"));
            OmniControls.SameLineOrWrap(ImGui.GetFrameHeight());
            var color = config.Color;
            if (OmniControls.ColorEdit("##shieldOnHPColor", ref color))
            {
                config.Color = color;
            }

            shouldSave |= ImGui.IsItemDeactivatedAfterEdit();
        }

        return shouldSave;
    }

    private void DrawShieldValue()
    {
        if (!TryGetShieldMetrics(out var metrics) ||
            metrics.ShieldAmount == 0 ||
            !TryGetHpBarOnly(out var hpBar))
        {
            return;
        }

        var scale = hpBar->AtkResNode.GetScale();
        using var font = FontManager.Instance().MiedingerMidFont140.Push();
        var currentFont = (nint)ImGui.GetFont().Handle;
        var fontSize = ImGui.GetFontSize();
        var fontRevision = Fonts.Revision;
        if (shieldText.Length == 0 || shieldTextAmount != metrics.ShieldAmount ||
            shieldTextFont != currentFont || !shieldTextFontSize.Equals(fontSize) || shieldTextFontRevision != fontRevision)
        {
            shieldTextAmount = metrics.ShieldAmount;
            shieldText = metrics.ShieldAmount.ToString();
            shieldTextFont = currentFont;
            shieldTextFontSize = fontSize;
            shieldTextSize = OmniTextMeasurements.Measure(shieldText);
            shieldTextFontRevision = fontRevision;
        }
        var viewportPos = ImGui.GetMainViewport().Pos;
        var position = viewportPos + new Vector2(
            hpBar->AtkResNode.ScreenX + 64f * scale.X,
            hpBar->AtkResNode.ScreenY - shieldTextSize.Y + 5f * scale.Y);
        var maximum = position + shieldTextSize + Vector2.One;
        var drawList = ImGui.GetBackgroundDrawList();
        foreach (var clip in GameWindowClip.GetVisibleRegions())
        {
            if (maximum.X <= clip.Min.X || position.X >= clip.Max.X ||
                maximum.Y <= clip.Min.Y || position.Y >= clip.Max.Y)
            {
                continue;
            }

            drawList.PushClipRect(clip.Min, clip.Max, true);
            drawList.AddText(position + Vector2.One, 0x9D00A2FF, shieldText);
            drawList.AddText(position, 0xFFFFFFFF, shieldText);
            drawList.PopClipRect();
        }
    }

    private void OnParameterWidgetFinalize
    (
        AddonEvent _,
        AddonArgs  args
    )
    {
        InvalidateNodeCache();
        RemoveNodes((AtkUnitBase*)args.Addon.Address);
    }

    private void InvalidateNodeCache()
    {
        cachedParameterWidget = null;
        cachedHpBar           = null;
        cachedHpNineGrid      = null;
        cachedShieldBar       = null;
        cachedOverShieldBar   = null;
        shieldBarsActive      = false;
    }

    private void OnUpdate(IFramework _)
    {
        ShieldMetrics metrics = default;
        var hasShield = config.ShowBar && TryGetShieldMetrics(out metrics);
        if (!hasShield && !shieldBarsActive)
        {
            return;
        }

        if (!TryGetHpBarComponent(out var hpBar, out var hpNineGrid))
        {
            return;
        }

        ResolveShieldBars(&hpBar->Component->UldManager, out var shieldBar, out var overShieldBar);
        if (!hasShield)
        {
            HideBars(shieldBar, overShieldBar);
            shieldBarsActive         = false;
            lastAppliedShieldBar     = nint.Zero;
            lastAppliedOverShieldBar = nint.Zero;
            return;
        }

        if (shieldBar == null)
        {
            shieldBar       = CreateShieldBarNode(hpBar, hpNineGrid, SHIELD_BAR_NODE_ID);
            cachedShieldBar = shieldBar;
        }

        if (overShieldBar == null)
        {
            overShieldBar       = CreateShieldBarNode(hpBar, hpNineGrid, OVER_SHIELD_BAR_NODE_ID);
            cachedOverShieldBar = overShieldBar;
        }

        if (shieldBar == null || overShieldBar == null)
        {
            HideBars(shieldBar, overShieldBar);
            shieldBarsActive = false;
            return;
        }

        var showPrimary = metrics.ShieldPercentage > 0f;
        var showOver    = metrics.OverShieldPercentage > 0f;
        var primaryX    = metrics.HpPercentage * BAR_BODY_WIDTH;
        var primaryW    = ToBarWidth(metrics.ShieldPercentage);
        var overW       = ToBarWidth(metrics.OverShieldPercentage);
        if (lastAppliedShieldBar != (nint)shieldBar ||
            lastAppliedOverShieldBar != (nint)overShieldBar ||
            lastShowPrimary != showPrimary ||
            lastShowOver != showOver ||
            MathF.Abs(lastPrimaryX - primaryX) > 0.01f ||
            MathF.Abs(lastPrimaryW - primaryW) > 0.01f ||
            MathF.Abs(lastOverW - overW) > 0.01f ||
            lastAppliedColor != config.Color)
        {
            UpdateBar(shieldBar, primaryX, primaryW, showPrimary);
            UpdateBar(overShieldBar, 0f, overW, showOver);
            ApplyBarColor(shieldBar, overShieldBar, config.Color);
            lastAppliedShieldBar     = (nint)shieldBar;
            lastAppliedOverShieldBar = (nint)overShieldBar;
            lastShowPrimary          = showPrimary;
            lastShowOver             = showOver;
            lastPrimaryX             = primaryX;
            lastPrimaryW             = primaryW;
            lastOverW                = overW;
            lastAppliedColor         = config.Color;
        }
        shieldBarsActive = showPrimary || showOver;
    }

    private nint    lastAppliedShieldBar;
    private nint    lastAppliedOverShieldBar;
    private bool    lastShowPrimary;
    private bool    lastShowOver;
    private float   lastPrimaryX;
    private float   lastPrimaryW;
    private float   lastOverW;
    private Vector3 lastAppliedColor;

    private bool TryGetHpBarOnly(out AtkComponentNode* hpBar)
    {
        hpBar = null;
        if (!AddonHelper.TryGetByName(PARAMETER_WIDGET_ADDON_NAME, out var parameterWidget) ||
            parameterWidget->UldManager.LoadedState != AtkLoadState.Loaded ||
            !parameterWidget->IsVisible)
        {
            return false;
        }

        if (parameterWidget == cachedParameterWidget &&
            cachedHpBar != null &&
            cachedHpBar->Component != null &&
            parameterWidget->GetNodeById(3) == &cachedHpBar->AtkResNode)
        {
            if (!cachedHpBar->AtkResNode.IsVisible())
            {
                return false;
            }

            hpBar = cachedHpBar;
            return true;
        }

        return TryGetHpBarComponent(out hpBar, out _);
    }

    private bool TryGetHpBarComponent
    (
        out AtkComponentNode* hpBar,
        out AtkNineGridNode*  hpNineGrid
    )
    {
        hpBar      = null;
        hpNineGrid = null;
        if (!AddonHelper.TryGetByName(PARAMETER_WIDGET_ADDON_NAME, out var parameterWidget) ||
            parameterWidget->UldManager.LoadedState != AtkLoadState.Loaded ||
            !parameterWidget->IsVisible)
        {
            return false;
        }

        var hpBarNode = parameterWidget->GetNodeById(3);
        if (hpBarNode == null)
        {
            return false;
        }

        hpBar = hpBarNode->GetAsAtkComponentNode();
        if (hpBar == null || hpBar->Component == null || !hpBar->AtkResNode.IsVisible())
        {
            hpBar = null;
            return false;
        }

        if (parameterWidget == cachedParameterWidget &&
            hpBar == cachedHpBar &&
            cachedHpNineGrid != null &&
            cachedHpNineGrid->AtkResNode.NodeId == 5 &&
            cachedHpNineGrid->AtkResNode.Type == NodeType.NineGrid)
        {
            hpNineGrid = cachedHpNineGrid;
            return true;
        }

        hpNineGrid = FindNode<AtkNineGridNode>(
            &hpBar->Component->UldManager,
            5,
            NodeType.NineGrid);
        if (hpNineGrid == null)
        {
            return false;
        }

        cachedParameterWidget = parameterWidget;
        cachedHpBar           = hpBar;
        cachedHpNineGrid      = hpNineGrid;
        cachedShieldBar       = null;
        cachedOverShieldBar   = null;
        return true;
    }

    private void ResolveShieldBars
    (
        AtkUldManager*       manager,
        out AtkNineGridNode* shieldBar,
        out AtkNineGridNode* overShieldBar
    )
    {
        if (cachedShieldBar != null &&
            cachedOverShieldBar != null &&
            cachedShieldBar->AtkResNode.NodeId == SHIELD_BAR_NODE_ID &&
            cachedOverShieldBar->AtkResNode.NodeId == OVER_SHIELD_BAR_NODE_ID &&
            cachedShieldBar->AtkResNode.ParentNode != null &&
            cachedOverShieldBar->AtkResNode.ParentNode != null)
        {
            shieldBar     = cachedShieldBar;
            overShieldBar = cachedOverShieldBar;
            return;
        }

        FindShieldBars(manager, out shieldBar, out overShieldBar);
        cachedShieldBar     = shieldBar;
        cachedOverShieldBar = overShieldBar;
    }

    private static bool TryGetShieldMetrics(out ShieldMetrics metrics)
    {
        metrics = default;
        var localPlayer = (Character*)Control.GetLocalPlayer();
        if (localPlayer == null)
        {
            return false;
        }

        var data = &localPlayer->CharacterData;
        return TryComputeShieldMetrics(data->Health, data->MaxHealth, data->ShieldValue, out metrics);
    }

    internal static bool TryComputeShieldMetrics
    (
        uint              health,
        uint              maxHealth,
        byte              shieldValue,
        out ShieldMetrics metrics
    )
    {
        metrics = default;
        if (health == 0 || maxHealth == 0 || shieldValue == 0)
        {
            return false;
        }

        var shieldPercentage = shieldValue / 100f;
        var hpPercentage = Math.Clamp(
            (float)health / maxHealth,
            0f,
            1f);
        var overShieldPercentage = Math.Clamp(shieldPercentage - (1f - hpPercentage), 0f, 1f);
        metrics = new(
            hpPercentage,
            Math.Clamp(shieldPercentage - overShieldPercentage, 0f, 1f),
            overShieldPercentage,
            (uint)Math.Max(0d, Math.Round(
                maxHealth * (double)shieldValue / 100d,
                MidpointRounding.AwayFromZero)));
        return true;
    }

    private static AtkNineGridNode* CreateShieldBarNode
    (
        AtkComponentNode* hpBar,
        AtkNineGridNode*  hpNineGrid,
        uint              nodeID
    )
    {
        if (hpNineGrid->AtkResNode.ParentNode == null)
        {
            return null;
        }

        var bar = IMemorySpace.GetUISpace()->Create<AtkNineGridNode>();
        if (bar == null)
        {
            return null;
        }

        bar->AtkResNode.Type          = NodeType.NineGrid;
        bar->AtkResNode.NodeId        = nodeID;
        bar->PartsList                = hpNineGrid->PartsList;
        bar->TopOffset                = 0;
        bar->BottomOffset             = 0;
        bar->LeftOffset               = 7;
        bar->RightOffset              = 7;
        bar->BlendMode                = 0;
        bar->PartsTypeRenderType      = 0;
        bar->PartId                   = 2;
        bar->AtkResNode.MultiplyRed   = 255;
        bar->AtkResNode.MultiplyGreen = 255;
        bar->AtkResNode.MultiplyBlue  = 0;
        bar->AtkResNode.AddRed        = -1;
        bar->AtkResNode.AddGreen      = -1;
        bar->AtkResNode.AddBlue       = -1;
        bar->AtkResNode.DrawFlags |= 1;
        bar->AtkResNode.SetHeight(20);
        bar->AtkResNode.SetWidth(0);
        bar->AtkResNode.SetScale(1f, 1f);
        bar->AtkResNode.ToggleVisibility(false);
        LinkNodeAfterTarget(&bar->AtkResNode, hpBar, &hpNineGrid->AtkResNode);
        return bar;
    }

    private static void LinkNodeAfterTarget
    (
        AtkResNode*       node,
        AtkComponentNode* parent,
        AtkResNode*       target
    )
    {
        node->ParentNode = target->ParentNode;
        if (target->PrevSiblingNode != null)
        {
            target->PrevSiblingNode->NextSiblingNode = node;
            node->PrevSiblingNode                    = target->PrevSiblingNode;
        }

        target->PrevSiblingNode = node;
        node->NextSiblingNode   = target;
        parent->Component->UldManager.UpdateDrawNodeList();
    }

    private static void HideBars
    (
        AtkNineGridNode* shieldBar,
        AtkNineGridNode* overShieldBar
    )
    {
        if (shieldBar != null)
            UpdateBar(shieldBar, 0f, 0, false);

        if (overShieldBar != null)
            UpdateBar(overShieldBar, 0f, 0, false);
    }

    private static void UpdateBar(AtkNineGridNode* bar, float position, ushort width, bool visible)
    {
        var node = &bar->AtkResNode;
        if (!node->X.Equals(position))
        {
            node->X = position;
            node->DrawFlags |= 1;
        }
        if (node->Width != width)
            node->SetWidth(width);
        if (node->IsVisible() != visible)
            node->ToggleVisibility(visible);
    }

    private static void ApplyBarColor
    (
        AtkNineGridNode* shieldBar,
        AtkNineGridNode* overShieldBar,
        Vector3          color
    )
    {
        var red = ToColorByte(color.X);
        var green = ToColorByte(color.Y);
        var blue = ToColorByte(color.Z);
        SetMultiplyColor(&shieldBar->AtkResNode, red, green, blue);
        SetMultiplyColor(&overShieldBar->AtkResNode, red, green, blue);
    }

    private static void SetMultiplyColor(AtkResNode* node, byte red, byte green, byte blue)
    {
        node->MultiplyRed   = red;
        node->MultiplyGreen = green;
        node->MultiplyBlue  = blue;
    }

    private static void RemoveNodes(AtkUnitBase* parameterWidget)
    {
        if (parameterWidget == null)
        {
            return;
        }

        var hpBarNode = parameterWidget->GetNodeById(3);
        if (hpBarNode == null)
        {
            return;
        }

        var hpBar = hpBarNode->GetAsAtkComponentNode();
        if (hpBar == null || hpBar->Component == null)
        {
            return;
        }

        var manager = &hpBar->Component->UldManager;
        FindShieldBars(manager, out var shieldBar, out var overShieldBar);
        if (shieldBar == null && overShieldBar == null)
        {
            return;
        }

        if (shieldBar != null)
        {
            UnlinkNode(&shieldBar->AtkResNode);
        }

        if (overShieldBar != null)
        {
            UnlinkNode(&overShieldBar->AtkResNode);
        }

        manager->UpdateDrawNodeList();
        if (shieldBar != null)
        {
            shieldBar->AtkResNode.Destroy(true);
        }

        if (overShieldBar != null)
        {
            overShieldBar->AtkResNode.Destroy(true);
        }
    }

    private static void UnlinkNode(AtkResNode* node)
    {
        if (node->ParentNode != null && node->ParentNode->ChildNode == node)
        {
            node->ParentNode->ChildNode = node->PrevSiblingNode != null
                ? node->PrevSiblingNode
                : node->NextSiblingNode;
        }

        if (node->PrevSiblingNode != null)
        {
            node->PrevSiblingNode->NextSiblingNode = node->NextSiblingNode;
        }

        if (node->NextSiblingNode != null)
        {
            node->NextSiblingNode->PrevSiblingNode = node->PrevSiblingNode;
        }

        node->ParentNode      = null;
        node->PrevSiblingNode = null;
        node->NextSiblingNode = null;
    }

    private static T* FindNode<T>
    (
        AtkUldManager* manager,
        uint           nodeID,
        NodeType       nodeType
    )
        where T : unmanaged
    {
        if (manager == null || manager->NodeList == null)
        {
            return null;
        }

        for (var index = 0; index < manager->NodeListCount; index++)
        {
            var node = manager->NodeList[index];
            if (node != null && node->NodeId == nodeID && node->Type == nodeType)
            {
                return (T*)node;
            }
        }

        return null;
    }

    private static void FindShieldBars
    (
        AtkUldManager* manager,
        out AtkNineGridNode* shieldBar,
        out AtkNineGridNode* overShieldBar
    )
    {
        shieldBar = null;
        overShieldBar = null;
        if (manager == null || manager->NodeList == null)
            return;

        for (var index = 0; index < manager->NodeListCount; index++)
        {
            var node = manager->NodeList[index];
            if (node == null || node->Type != NodeType.NineGrid)
                continue;
            if (node->NodeId == SHIELD_BAR_NODE_ID)
                shieldBar = (AtkNineGridNode*)node;
            else if (node->NodeId == OVER_SHIELD_BAR_NODE_ID)
                overShieldBar = (AtkNineGridNode*)node;
            if (shieldBar != null && overShieldBar != null)
                return;
        }
    }

    private static ushort ToBarWidth(float percentage) =>
        percentage > 0f
            ? (ushort)Math.Clamp(
                (int)MathF.Round(percentage * BAR_BODY_WIDTH + 12f),
                0,
                ushort.MaxValue)
            : (ushort)0;

    private static byte ToColorByte(float value) =>
        (byte)Math.Clamp((int)MathF.Round(value * byte.MaxValue), byte.MinValue, byte.MaxValue);

    internal readonly struct ShieldMetrics
    (
        float hpPercentage,
        float shieldPercentage,
        float overShieldPercentage,
        uint  shieldAmount
    )
    {
        public float HpPercentage { get; } = hpPercentage;

        public float ShieldPercentage { get; } = shieldPercentage;

        public float OverShieldPercentage { get; } = overShieldPercentage;

        public uint ShieldAmount { get; } = shieldAmount;
    }

    #region 常量

    private const string PARAMETER_WIDGET_ADDON_NAME = "_ParameterWidget";

    private const uint SHIELD_BAR_NODE_ID = 32680;

    private const uint OVER_SHIELD_BAR_NODE_ID = 32681;

    private const float BAR_BODY_WIDTH = 148f;

    #endregion

    public sealed class Settings
    {
        public bool ShowBar { get; set; } = true;

        public Vector3 Color { get; set; } = new(1f, 1f, 0f);
    }
}
