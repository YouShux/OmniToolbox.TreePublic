using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Interop.Game.Helpers;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class LargeConfigWindow(LargeConfigWindow.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "LargeConfigWindowTitle",
            ["Description"] = "LargeConfigWindowDescription",
            ["Feature.LargeConfigWindow.SystemAdditionalHeight"] = "Feature.LargeConfigWindow.SystemAdditionalHeight",
            ["Feature.LargeConfigWindow.CharacterAdditionalHeight"] = "Feature.LargeConfigWindow.CharacterAdditionalHeight",
            ["Feature.LargeConfigWindow.ScrollSpeedMultiplier"] = "Feature.LargeConfigWindow.ScrollSpeedMultiplier"
        });

    private readonly Dictionary<nint, WindowState>       windowStates   = [];
    private readonly Dictionary<nint, ChildState>        childStates    = [];
    private readonly Dictionary<nint, short>             wheelSpeeds    = [];

    protected override void OnStart(FeatureLifetime activation)
    {
        var events = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        activation.OnStopping(events.Dispose);
        activation.Add(RestoreAllOpenAddons);

        events.Register(AddonEvent.PostSetup, CONFIG_SYSTEM_ADDON, OnSystemSetup);
        events.Register(AddonEvent.PreFinalize, CONFIG_SYSTEM_ADDON, OnSystemFinalize);
        events.Register(AddonEvent.PostSetup, CONFIG_CHARACTER_ADDON, OnCharacterSetup);
        events.Register(AddonEvent.PreFinalize, CONFIG_CHARACTER_ADDON, OnCharacterFinalize);

        foreach (var childName in CharacterChildAddons)
        {
            events.Register(AddonEvent.PostSetup, childName, OnCharacterChildSetup);
            events.Register(AddonEvent.PreFinalize, childName, OnCharacterChildFinalize);
        }

        ApplyToAllOpenAddons();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = false;
        var systemLabel = OmniLoc.Get(this, "Feature.LargeConfigWindow.SystemAdditionalHeight");
        var characterLabel = OmniLoc.Get(this, "Feature.LargeConfigWindow.CharacterAdditionalHeight");
        var scrollLabel = OmniLoc.Get(this, "Feature.LargeConfigWindow.ScrollSpeedMultiplier");
        var sliderWidth = OmniTheme.Scale(140f);
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var sliderSize = new Vector2(sliderWidth, ImGui.GetFrameHeight());

        using var table = OmniControls.SettingsTable(
            "##largeConfigWindowSettings",
            [
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(systemLabel), sliderSize], spacing),
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(characterLabel), sliderSize], spacing),
                OmniControls.MeasureGroup([OmniTextMeasurements.Measure(scrollLabel), sliderSize], spacing)
            ],
            ["##largeConfigSystemHeight", "##largeConfigCharacterHeight", "##largeConfigScrollSpeed"],
            columnsPerRow: 3,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
        if (!table)
            return false;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(systemLabel);
        OmniControls.SameLineOrWrap(sliderWidth, spacing);
        var systemHeight = Math.Clamp(config.SystemConfigAdditionalHeight, 0, MAX_ADDITIONAL_HEIGHT);
        if (OmniControls.SliderInt("##largeConfigSystemSlider", ref systemHeight, 0, MAX_ADDITIONAL_HEIGHT, "%d px", sliderWidth))
        {
            config.SystemConfigAdditionalHeight = Math.Clamp(systemHeight, 0, MAX_ADDITIONAL_HEIGHT);
            if (IsEnabled)
                ApplyToAllOpenAddons();
        }
        changed |= ImGui.IsItemDeactivatedAfterEdit();

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(characterLabel);
        OmniControls.SameLineOrWrap(sliderWidth, spacing);
        var characterHeight = Math.Clamp(config.CharacterConfigAdditionalHeight, 0, MAX_ADDITIONAL_HEIGHT);
        if (OmniControls.SliderInt("##largeConfigCharacterSlider", ref characterHeight, 0, MAX_ADDITIONAL_HEIGHT, "%d px", sliderWidth))
        {
            config.CharacterConfigAdditionalHeight = Math.Clamp(characterHeight, 0, MAX_ADDITIONAL_HEIGHT);
            if (IsEnabled)
                ApplyToAllOpenAddons();
        }
        changed |= ImGui.IsItemDeactivatedAfterEdit();

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(scrollLabel);
        OmniControls.SameLineOrWrap(sliderWidth, spacing);
        var scrollSpeed = ClampScrollMultiplier(config.ScrollSpeedMultiplier);
        if (OmniControls.SliderFloat("##largeConfigScrollSpeedSlider", ref scrollSpeed, MIN_SCROLL_MULTIPLIER, MAX_SCROLL_MULTIPLIER, "%.1fx", sliderWidth))
        {
            config.ScrollSpeedMultiplier = ClampScrollMultiplier(scrollSpeed);
            if (IsEnabled)
                ApplyToAllOpenAddons();
        }
        changed |= ImGui.IsItemDeactivatedAfterEdit();

        return changed;
    }

    public override bool ResetSettings()
    {
        var defaults = new Settings();
        if (config.SystemConfigAdditionalHeight == defaults.SystemConfigAdditionalHeight &&
            config.CharacterConfigAdditionalHeight == defaults.CharacterConfigAdditionalHeight &&
            MathF.Abs(config.ScrollSpeedMultiplier - defaults.ScrollSpeedMultiplier) < 0.001f)
            return false;

        config.SystemConfigAdditionalHeight    = defaults.SystemConfigAdditionalHeight;
        config.CharacterConfigAdditionalHeight = defaults.CharacterConfigAdditionalHeight;
        config.ScrollSpeedMultiplier           = defaults.ScrollSpeedMultiplier;
        if (IsEnabled)
            ApplyToAllOpenAddons();
        return true;
    }

    private void OnSystemSetup(AddonEvent _, AddonArgs args)
        => ApplySystemAddon((AtkUnitBase*)args.Addon.Address);

    private void OnSystemFinalize(AddonEvent _, AddonArgs args)
        => RestoreSystemAddon((AtkUnitBase*)args.Addon.Address);

    private void OnCharacterSetup(AddonEvent _, AddonArgs args)
        => ApplyCharacterAddon((AtkUnitBase*)args.Addon.Address);

    private void OnCharacterFinalize(AddonEvent _, AddonArgs args)
        => RestoreCharacterAddon((AtkUnitBase*)args.Addon.Address);

    private void OnCharacterChildSetup(AddonEvent _, AddonArgs args)
        => ApplyCharacterChildAddon((AtkUnitBase*)args.Addon.Address, args.AddonName);

    private void OnCharacterChildFinalize(AddonEvent _, AddonArgs args)
        => RestoreCharacterChildAddon((AtkUnitBase*)args.Addon.Address, args.AddonName);

    private void ApplyToAllOpenAddons()
    {
        if (AddonHelper.TryGetByName(CONFIG_SYSTEM_ADDON, out AtkUnitBase* systemAddon) && systemAddon->IsReady)
            ApplySystemAddon(systemAddon);

        if (AddonHelper.TryGetByName(CONFIG_CHARACTER_ADDON, out AtkUnitBase* characterAddon) && characterAddon->IsReady)
            ApplyCharacterAddon(characterAddon);

        foreach (var childName in CharacterChildAddons)
        {
            if (AddonHelper.TryGetByName(childName, out AtkUnitBase* childAddon) && childAddon->IsReady)
                ApplyCharacterChildAddon(childAddon, childName);
        }
    }

    private void RestoreAllOpenAddons()
    {
        foreach (var childName in CharacterChildAddons)
        {
            if (AddonHelper.TryGetByName(childName, out AtkUnitBase* childAddon))
                RestoreCharacterChildAddon(childAddon, childName);
        }

        if (AddonHelper.TryGetByName(CONFIG_CHARACTER_ADDON, out AtkUnitBase* characterAddon))
            RestoreCharacterAddon(characterAddon);

        if (AddonHelper.TryGetByName(CONFIG_SYSTEM_ADDON, out AtkUnitBase* systemAddon))
            RestoreSystemAddon(systemAddon);

        childStates.Clear();
        windowStates.Clear();
        wheelSpeeds.Clear();
    }

    private void ApplySystemAddon(AtkUnitBase* addon)
    {
        if (addon == null || addon->WindowNode == null)
            return;

        var key = (nint)addon;
        if (!windowStates.TryGetValue(key, out var state))
            state = new WindowState(0f, addon->Y, false);

        var targetDelta = ComputeClampedHeightDelta(addon, state.AppliedDelta, config.SystemConfigAdditionalHeight);
        var stepDelta = targetDelta - state.AppliedDelta;

        if (MathF.Abs(stepDelta) >= 0.5f)
        {
            ResizeAddonHeight(addon, stepDelta);

            foreach (var scrollBarID in SystemScrollBarIDs)
            {
                var scrollBar = GetScrollBarByID(addon, scrollBarID);
                if (scrollBar != null)
                    ResizeScrollBarHeight(scrollBar, stepDelta);
            }

            ShiftNodeY(addon->GetNodeById(SYSTEM_BUTTONS_NODE_ID), stepDelta);
            ResizeNodeHeight(addon->GetNodeById(SYSTEM_DIVIDER_NODE_ID), stepDelta);

            state.AppliedDelta = targetDelta;
        }

        foreach (var scrollBarID in SystemScrollBarIDs)
        {
            var scrollBar = GetScrollBarByID(addon, scrollBarID);
            if (scrollBar != null)
                ApplyWheelSpeed(scrollBar, ClampScrollMultiplier(config.ScrollSpeedMultiplier));
        }

        ClampWindowInsideViewport(addon, ref state);
        windowStates[key] = state;
    }

    private void RestoreSystemAddon(AtkUnitBase* addon)
    {
        if (addon == null)
            return;

        var key = (nint)addon;
        if (!windowStates.Remove(key, out var state))
            return;

        foreach (var scrollBarID in SystemScrollBarIDs)
        {
            var scrollBar = GetScrollBarByID(addon, scrollBarID);
            if (scrollBar != null)
                RestoreWheelSpeed(scrollBar);
        }

        if (MathF.Abs(state.AppliedDelta) >= 0.5f)
        {
            var delta = -state.AppliedDelta;
            ResizeAddonHeight(addon, delta);

            foreach (var scrollBarID in SystemScrollBarIDs)
            {
                var scrollBar = GetScrollBarByID(addon, scrollBarID);
                if (scrollBar != null)
                    ResizeScrollBarHeight(scrollBar, delta);
            }

            ShiftNodeY(addon->GetNodeById(SYSTEM_BUTTONS_NODE_ID), delta);
            ResizeNodeHeight(addon->GetNodeById(SYSTEM_DIVIDER_NODE_ID), delta);
        }

        if (state.ShiftedY)
            addon->SetPosition(addon->X, state.OriginalY);
    }

    private void ApplyCharacterAddon(AtkUnitBase* addon)
    {
        if (addon == null || addon->WindowNode == null)
            return;

        var key = (nint)addon;
        if (!windowStates.TryGetValue(key, out var state))
            state = new WindowState(0f, addon->Y, false);

        var targetDelta = ComputeClampedHeightDelta(addon, state.AppliedDelta, config.CharacterConfigAdditionalHeight);
        var stepDelta = targetDelta - state.AppliedDelta;

        if (MathF.Abs(stepDelta) >= 0.5f)
        {
            ResizeAddonHeight(addon, stepDelta);
            ShiftNodeY(addon->GetNodeById(CHARACTER_BUTTONS_NODE_ID), stepDelta);
            ResizeNodeHeight(addon->GetNodeById(CHARACTER_DIVIDER_NODE_ID), stepDelta);
            state.AppliedDelta = targetDelta;
        }

        ClampWindowInsideViewport(addon, ref state);
        windowStates[key] = state;
    }

    private void RestoreCharacterAddon(AtkUnitBase* addon)
    {
        if (addon == null)
            return;

        var key = (nint)addon;
        if (!windowStates.Remove(key, out var state))
            return;

        if (MathF.Abs(state.AppliedDelta) >= 0.5f)
        {
            var delta = -state.AppliedDelta;
            ResizeAddonHeight(addon, delta);
            ShiftNodeY(addon->GetNodeById(CHARACTER_BUTTONS_NODE_ID), delta);
            ResizeNodeHeight(addon->GetNodeById(CHARACTER_DIVIDER_NODE_ID), delta);
        }

        if (state.ShiftedY)
            addon->SetPosition(addon->X, state.OriginalY);
    }

    private void ApplyCharacterChildAddon
    (
        AtkUnitBase* addon,
        string       addonName
    )
    {
        if (addon == null)
            return;

        var scrollBar = FindPrimaryScrollBar(addon);
        if (scrollBar == null)
            return;

        var key = (nint)addon;
        if (!childStates.TryGetValue(key, out var state))
        {
            var node9 = addon->GetNodeById(NAMEPLATE_SEPARATOR_NODE_ID);
            state = new ChildState(0f, node9 != null && node9->IsVisible(), node9 != null);
        }

        var targetDelta = ResolveCharacterTargetDelta();
        var stepDelta = targetDelta - state.AppliedDelta;

        if (MathF.Abs(stepDelta) >= 0.5f)
        {
            ResizeScrollBarHeight(scrollBar, stepDelta);
            if (!ShouldSkipChildBottomStop(addonName))
                ShiftNodeY(addon->GetNodeById(CHARACTER_CHILD_STOP_NODE_ID), stepDelta);

            state.AppliedDelta = targetDelta;
        }

        if (ShouldHideNameplateSeparator(addonName) && state.HasNode9)
        {
            var node9 = addon->GetNodeById(NAMEPLATE_SEPARATOR_NODE_ID);
            if (node9 != null)
                node9->ToggleVisibility(state.AppliedDelta < 0.5f && state.Node9WasVisible);
        }

        ApplyWheelSpeed(scrollBar, ClampScrollMultiplier(config.ScrollSpeedMultiplier));
        childStates[key] = state;
    }

    private void RestoreCharacterChildAddon
    (
        AtkUnitBase* addon,
        string       addonName
    )
    {
        if (addon == null)
            return;

        var key = (nint)addon;
        if (!childStates.Remove(key, out var state))
            return;

        var scrollBar = FindPrimaryScrollBar(addon);
        if (scrollBar != null)
        {
            RestoreWheelSpeed(scrollBar);
            if (MathF.Abs(state.AppliedDelta) >= 0.5f)
                ResizeScrollBarHeight(scrollBar, -state.AppliedDelta);
        }

        if (MathF.Abs(state.AppliedDelta) >= 0.5f && !ShouldSkipChildBottomStop(addonName))
            ShiftNodeY(addon->GetNodeById(CHARACTER_CHILD_STOP_NODE_ID), -state.AppliedDelta);

        if (ShouldHideNameplateSeparator(addonName) && state.HasNode9)
        {
            var node9 = addon->GetNodeById(NAMEPLATE_SEPARATOR_NODE_ID);
            if (node9 != null)
                node9->ToggleVisibility(state.Node9WasVisible);
        }
    }

    private float ResolveCharacterTargetDelta()
    {
        if (AddonHelper.TryGetByName(CONFIG_CHARACTER_ADDON, out AtkUnitBase* parentAddon) &&
            windowStates.TryGetValue((nint)parentAddon, out var parentState))
            return parentState.AppliedDelta;

        return Math.Clamp(config.CharacterConfigAdditionalHeight, 0, MAX_ADDITIONAL_HEIGHT);
    }

    private void ApplyWheelSpeed
    (
        AtkComponentScrollBar* scrollBar,
        float                  multiplier
    )
    {
        var key = (nint)scrollBar;
        if (!wheelSpeeds.TryGetValue(key, out var baseSpeed))
        {
            baseSpeed = scrollBar->MouseWheelSpeed;
            wheelSpeeds[key] = baseSpeed;
        }

        if (baseSpeed <= 0)
            return;

        scrollBar->MouseWheelSpeed = (short)Math.Clamp((int)MathF.Round(baseSpeed * multiplier), 1, short.MaxValue);
    }

    private void RestoreWheelSpeed(AtkComponentScrollBar* scrollBar)
    {
        if (wheelSpeeds.Remove((nint)scrollBar, out var baseSpeed))
            scrollBar->MouseWheelSpeed = baseSpeed;
    }

    private static float ComputeClampedHeightDelta
    (
        AtkUnitBase* addon,
        float        currentAppliedDelta,
        int          requestedDelta
    )
    {
        var requested = Math.Clamp(requestedDelta, 0, MAX_ADDITIONAL_HEIGHT);
        if (requested == 0)
            return 0f;

        ushort width = 0;
        ushort height = 0;
        addon->GetSize(&width, &height, false);
        var baseHeight = MathF.Max(1f, height - currentAppliedDelta);
        var stage = AtkStage.Instance();
        if (stage == null || stage->ScreenSize.Height == 0)
            return requested;

        var scale = addon->Scale > 0.001f ? addon->Scale : 1f;
        var maxLogicalHeight = MathF.Floor((stage->ScreenSize.Height - SCREEN_HEIGHT_MARGIN) / scale);
        var maxDelta = MathF.Max(0f, maxLogicalHeight - baseHeight);
        return MathF.Min(requested, maxDelta);
    }

    private static void ClampWindowInsideViewport
    (
        AtkUnitBase*    addon,
        ref WindowState state
    )
    {
        var stage = AtkStage.Instance();
        if (stage == null || stage->ScreenSize.Height == 0)
            return;

        ushort width = 0;
        ushort height = 0;
        addon->GetSize(&width, &height, false);
        var scale = addon->Scale > 0.001f ? addon->Scale : 1f;
        var scaledHeight = height * scale;
        var maxY = (short)Math.Max(8, (int)MathF.Floor(stage->ScreenSize.Height - scaledHeight - 8f));
        if (addon->Y > maxY)
        {
            addon->SetPosition(addon->X, maxY);
            state.ShiftedY = true;
        }
    }

    private static void ResizeAddonHeight
    (
        AtkUnitBase* addon,
        float        deltaHeight
    )
    {
        if (addon == null || addon->WindowNode == null)
            return;

        ushort width = 0;
        ushort height = 0;
        addon->GetSize(&width, &height, false);
        var newHeight = (ushort)Math.Clamp((int)MathF.Round(height + deltaHeight), 1, ushort.MaxValue);

        addon->WindowNode->SetWidth(width);
        addon->WindowNode->SetHeight(newHeight);
        if (addon->WindowHeaderCollisionNode != null && width > 14)
            addon->WindowHeaderCollisionNode->SetWidth((ushort)(width - 14));

        addon->SetSize(width, newHeight);
        if (addon->WindowNode->Component != null)
            addon->WindowNode->Component->UldManager.UpdateDrawNodeList();
        addon->UpdateCollisionNodeList(false);
    }

    private static void ResizeScrollBarHeight
    (
        AtkComponentScrollBar* scrollBar,
        float                  deltaHeight
    )
    {
        var scrollBarNode = scrollBar->OwnerNode;
        if (scrollBarNode == null || scrollBarNode->ParentNode == null)
            return;

        ResizeNodeHeight(scrollBarNode->ParentNode, deltaHeight);
        ResizeNodeHeight(&scrollBarNode->AtkResNode, deltaHeight);

        if (scrollBar->ContentNode != null && scrollBar->ContentNode->ParentNode != null)
            ResizeNodeHeight(scrollBar->ContentNode->ParentNode, deltaHeight);

        if (scrollBar->ContentCollisionNode != null)
            ResizeNodeHeight(&scrollBar->ContentCollisionNode->AtkResNode, deltaHeight);

        var deltaInt = (int)MathF.Round(deltaHeight);
        scrollBar->EmptyLength += deltaInt;
        scrollBar->ScrollMaxPosition -= deltaInt;
        scrollBar->ContentNodeOffScreenLength = (short)(scrollBar->ContentNodeOffScreenLength - deltaInt);
        scrollBar->ScrollbarLength = (short)(scrollBar->ScrollbarLength - deltaInt);

        scrollBarNode->AtkResNode.ToggleVisibility(scrollBar->ScrollMaxPosition > 0);
        if (scrollBar->ScrollMaxPosition <= 0 || scrollBar->ScrollPosition > scrollBar->ScrollMaxPosition)
            scrollBar->SetScrollPosition(0);
    }

    private static AtkComponentScrollBar* GetScrollBarByID
    (
        AtkUnitBase* addon,
        uint         nodeID
    )
    {
        var component = addon->GetComponentByNodeId(nodeID);
        return component != null && component->GetComponentType() == ComponentType.ScrollBar
            ? (AtkComponentScrollBar*)component
            : null;
    }

    private static AtkComponentScrollBar* FindPrimaryScrollBar(AtkUnitBase* addon)
    {
        var list = addon->UldManager.NodeList;
        var count = addon->UldManager.NodeListCount;
        if (list == null)
            return null;

        for (var i = 0; i < count; i++)
        {
            var node = list[i];
            if (node == null)
                continue;

            var componentNode = node->GetAsAtkComponentNode();
            if (componentNode == null || componentNode->Component == null)
                continue;

            if (componentNode->Component->GetComponentType() == ComponentType.ScrollBar)
                return (AtkComponentScrollBar*)componentNode->Component;
        }

        return null;
    }

    private static void ShiftNodeY
    (
        AtkResNode* node,
        float       deltaY
    )
    {
        if (node != null)
            node->SetPositionFloat(node->X, node->Y + deltaY);
    }

    private static void ResizeNodeHeight
    (
        AtkResNode* node,
        float       deltaHeight
    )
    {
        if (node == null)
            return;

        var newHeight = (ushort)Math.Clamp((int)MathF.Round(node->Height + deltaHeight), 1, ushort.MaxValue);
        node->SetHeight(newHeight);
    }

    // ConfigCharaChatLogRing 的节点 5 为实际内容区，NamePlate 子窗的节点 5 为预设下方分割线，均不随底边下移。
    private static bool ShouldSkipChildBottomStop(string addonName)
        => addonName is "ConfigCharaChatLogRing" or "ConfigCharaNamePlateOthers" or "ConfigCharaNamePlateNpc";

    private static bool ShouldHideNameplateSeparator(string addonName)
        => addonName is "ConfigCharaNamePlateOthers" or "ConfigCharaNamePlateNpc";

    private static float ClampScrollMultiplier(float value)
        => float.IsFinite(value) ? Math.Clamp(value, MIN_SCROLL_MULTIPLIER, MAX_SCROLL_MULTIPLIER) : 1.5f;

    public sealed class Settings
    {
        public int SystemConfigAdditionalHeight { get; set; } = 200;

        public int CharacterConfigAdditionalHeight { get; set; } = 200;

        public float ScrollSpeedMultiplier { get; set; } = 1.5f;
    }

    private struct WindowState
    (
        float appliedDelta,
        short originalY,
        bool  shiftedY
    )
    {
        public float AppliedDelta = appliedDelta;
        public short OriginalY    = originalY;
        public bool  ShiftedY     = shiftedY;
    }

    private struct ChildState
    (
        float appliedDelta,
        bool  node9WasVisible,
        bool  hasNode9
    )
    {
        public float AppliedDelta    = appliedDelta;
        public bool  Node9WasVisible = node9WasVisible;
        public bool  HasNode9        = hasNode9;
    }

    #region 常量

    private const string CONFIG_SYSTEM_ADDON         = "ConfigSystem";
    private const string CONFIG_CHARACTER_ADDON      = "ConfigCharacter";
    private const uint   SYSTEM_DIVIDER_NODE_ID      = 15;
    private const uint   SYSTEM_BUTTONS_NODE_ID      = 588;
    private const uint   CHARACTER_DIVIDER_NODE_ID   = 34;
    private const uint   CHARACTER_BUTTONS_NODE_ID   = 35;
    private const uint   CHARACTER_CHILD_STOP_NODE_ID = 5;
    private const uint   NAMEPLATE_SEPARATOR_NODE_ID = 9;
    private const int    MAX_ADDITIONAL_HEIGHT       = 2000;
    private const float  SCREEN_HEIGHT_MARGIN        = 24f;
    private const float  MIN_SCROLL_MULTIPLIER       = 1f;
    private const float  MAX_SCROLL_MULTIPLIER       = 4f;

    private static readonly uint[] SystemScrollBarIDs = [17, 89, 286, 507];

    private static readonly string[] CharacterChildAddons =
    [
        "ConfigCharaOpeGeneral",
        "ConfigCharaOpeTarget",
        "ConfigCharaOpeCircle",
        "ConfigCharaOpeChara",
        "ConfigCharaItem",
        "ConfigCharacterHudGeneral",
        "ConfigCharacterHudHud",
        "ConfigCharaNamePlateOthers",
        "ConfigCharaNamePlateNpc",
        "ConfigCharaNamePlateGen",
        "ConfigCharaHotbarDisplay",
        "ConfigCharaHotbarXHB",
        "ConfigCharaHotbarXHBCustom",
        "ConfigCharaChatLogGen",
        "ConfigCharaChatLogDetail",
        "ConfigCharaChatLogRing",
        "ConfigCharacterChatLogMiniTalk"
    ];

    #endregion
}
