using System.Diagnostics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Interop.Game.Helpers;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.NativeUI;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class InterruptibleCastHighlight(InterruptibleCastHighlight.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat,
        PreviewImageURL =
            "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Combat/InterruptibleCastHighlight-1.png"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "InterruptibleCastHighlightTitle",
            ["Description"] = "InterruptibleCastHighlightDescription",
            ["Feature.InterruptibleCastHighlight.HighlightCastBar"] = "Feature.InterruptibleCastHighlight.HighlightCastBar",
            ["Feature.InterruptibleCastHighlight.HighlightHotbarAction"] = "Feature.InterruptibleCastHighlight.HighlightHotbarAction",
            ["Feature.InterruptibleCastHighlight.OnlyWhenReady"] = "Feature.InterruptibleCastHighlight.OnlyWhenReady"
        });

    private readonly CastBarSlot[]                             castBarSlots = new CastBarSlot[CastBarSpecs.Length];
    private Hook<ActionManager.Delegates.IsActionHighlighted>? IsActionHighlightedHook;
    private long                                               pulseStartTimestamp;

    protected override void OnStart(FeatureLifetime activation)
    {
        Array.Clear(castBarSlots);
        pulseStartTimestamp = Stopwatch.GetTimestamp();

        var events = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        IsActionHighlightedHook = DalamudServices.Hook.HookFromAddress<ActionManager.Delegates.IsActionHighlighted>(
            ActionManager.MemberFunctionPointers.IsActionHighlighted,
            OnIsActionHighlighted);

        activation.OnStopping(() =>
        {
            events.Dispose();
            IsActionHighlightedHook?.Disable();
        });
        activation.Add(() =>
        {
            RestoreAllCastBars();
            IsActionHighlightedHook?.Dispose();
            IsActionHighlightedHook = null;
        });

        for (var i = 0; i < CastBarSpecs.Length; i++)
        {
            var addonName = CastBarSpecs[i].AddonName;
            events.Register(AddonEvent.PostSetup, addonName, OnCastBarSetup);
            events.Register(AddonEvent.PreDraw, addonName, OnCastBarPreDraw);
            events.Register(AddonEvent.PreFinalize, addonName, OnCastBarFinalize);
        }

        IsActionHighlightedHook.Enable();
        ApplyToAllOpenCastBars();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = false;
        var castBarLabel = OmniLoc.Get(this, "Feature.InterruptibleCastHighlight.HighlightCastBar");
        var hotbarLabel = OmniLoc.Get(this, "Feature.InterruptibleCastHighlight.HighlightHotbarAction");
        var readyOnlyLabel = OmniLoc.Get(this, "Feature.InterruptibleCastHighlight.OnlyWhenReady");

        using var table = OmniControls.SettingsTable(
            "##interruptibleCastHighlightSettings",
            [
                OmniControls.MeasureCheckbox(castBarLabel),
                OmniControls.MeasureCheckbox(hotbarLabel),
                OmniControls.MeasureCheckbox(readyOnlyLabel)
            ],
            ["##icCol1", "##icCol2", "##icCol3"],
            columnsPerRow: 4,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
        if (!table)
            return false;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{castBarLabel}##icCastBar", ref config.HighlightCastBar);

        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox($"{hotbarLabel}##icHotbar", ref config.HighlightHotbarAction);

        ImGui.TableNextColumn();
        using (ImRaii.Disabled(!config.HighlightHotbarAction))
            changed |= OmniControls.Checkbox($"{readyOnlyLabel}##icReadyOnly", ref config.OnlyWhenReady);

        if (changed && IsEnabled)
            ApplyToAllOpenCastBars();

        return changed;
    }

    public override bool ResetSettings()
    {
        var defaults = new Settings();
        if (config.HighlightCastBar == defaults.HighlightCastBar &&
            config.HighlightHotbarAction == defaults.HighlightHotbarAction &&
            config.OnlyWhenReady == defaults.OnlyWhenReady)
            return false;

        config.HighlightCastBar      = defaults.HighlightCastBar;
        config.HighlightHotbarAction = defaults.HighlightHotbarAction;
        config.OnlyWhenReady         = defaults.OnlyWhenReady;
        if (IsEnabled)
            ApplyToAllOpenCastBars();
        return true;
    }

    private void OnCastBarSetup(AddonEvent _, AddonArgs args)
    {
        var slotIndex = FindCastBarSpecIndex(args.AddonName);
        if (slotIndex >= 0)
            SyncCastBarSlot(slotIndex, (AtkUnitBase*)args.Addon.Address);
    }

    private void OnCastBarPreDraw(AddonEvent _, AddonArgs args)
    {
        var slotIndex = FindCastBarSpecIndex(args.AddonName);
        if (slotIndex >= 0)
            SyncCastBarSlot(slotIndex, (AtkUnitBase*)args.Addon.Address);
    }

    private void OnCastBarFinalize(AddonEvent _, AddonArgs args)
    {
        var slotIndex = FindCastBarSpecIndex(args.AddonName);
        if (slotIndex >= 0)
            RestoreCastBarSlot(slotIndex, (AtkUnitBase*)args.Addon.Address);
    }

    private bool OnIsActionHighlighted
    (
        ActionManager* thisPtr,
        ActionType     actionType,
        uint           actionID
    )
    {
        try
        {
            if (config.HighlightHotbarAction &&
                actionType == ActionType.Action &&
                IsInterruptActionID(actionID) &&
                TryGetPrimaryInterruptibleCastRemaining(out var remainingCast) &&
                (!config.OnlyWhenReady || IsInterruptActionReady(thisPtr, actionID, remainingCast)))
                return true;
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Error(ex, "InterruptibleCastHighlight IsActionHighlighted failed.");
        }

        return IsActionHighlightedHook!.Original(thisPtr, actionType, actionID);
    }

    private void ApplyToAllOpenCastBars()
    {
        for (var i = 0; i < CastBarSpecs.Length; i++)
        {
            if (AddonHelper.TryGetByName(CastBarSpecs[i].AddonName, out AtkUnitBase* addon) && addon->IsReady)
                SyncCastBarSlot(i, addon);
        }
    }

    private void RestoreAllCastBars()
    {
        for (var i = 0; i < CastBarSpecs.Length; i++)
        {
            if (AddonHelper.TryGetByName(CastBarSpecs[i].AddonName, out AtkUnitBase* addon))
                RestoreCastBarSlot(i, addon);
            else
                castBarSlots[i] = default;
        }
    }

    private void SyncCastBarSlot
    (
        int          slotIndex,
        AtkUnitBase* addon
    )
    {
        if (addon == null || !addon->IsReady)
            return;

        if (!config.HighlightCastBar)
        {
            RestoreCastBarSlot(slotIndex, addon);
            return;
        }

        var spec = CastBarSpecs[slotIndex];
        var existingPulseNode = addon->GetImageNodeById(spec.PulseNodeID);
        if (existingPulseNode == null)
            return;

        ref var slot = ref castBarSlots[slotIndex];
        var addonAddress = (nint)addon;
        if (slot.AddonAddress != nint.Zero && slot.AddonAddress != addonAddress)
            slot = default;

        if (!slot.HasOriginalScale)
        {
            slot.OriginalScaleX   = existingPulseNode->AtkResNode.ScaleX;
            slot.OriginalScaleY   = existingPulseNode->AtkResNode.ScaleY;
            slot.HasOriginalScale = true;
        }

        var active = IsSlotInterruptibleActive(addon, spec, existingPulseNode);
        var targetScaleX = active ? PULSE_SCALE_X : slot.OriginalScaleX;
        var targetScaleY = active ? PULSE_SCALE_Y : slot.OriginalScaleY;
        if (MathF.Abs(existingPulseNode->AtkResNode.ScaleX - targetScaleX) > 0.001f ||
            MathF.Abs(existingPulseNode->AtkResNode.ScaleY - targetScaleY) > 0.001f)
        {
            existingPulseNode->AtkResNode.ScaleX = targetScaleX;
            existingPulseNode->AtkResNode.ScaleY = targetScaleY;
            existingPulseNode->AtkResNode.DrawFlags |= 1;
        }

        slot.AddonAddress = addonAddress;
        if (!active)
        {
            if (slot.ExtraPulseNode is { IsVisible: true })
                slot.ExtraPulseNode.IsVisible = false;
            return;
        }

        if (slot.ExtraPulseNode is null)
        {
            slot.ExtraPulseNode = CreateExtraPulseNode();
            slot.ExtraPulseNode.AttachNode(existingPulseNode, NodePosition.BeforeTarget);
            NativeNodeDetach.UpdateNodeLists(addon);
        }

        var extra = slot.ExtraPulseNode;
        var resNode = &extra.Node->AtkResNode;
        var frame = ComputePulseFrame(Stopwatch.GetElapsedTime(pulseStartTimestamp).TotalSeconds);
        var position = new Vector2(existingPulseNode->AtkResNode.X, existingPulseNode->AtkResNode.Y);
        if (Vector2.DistanceSquared(extra.Position, position) > POSITION_EPSILON_SQUARED)
            extra.Position = position;

        if (Vector2.DistanceSquared(extra.Scale, PulseScale) > SCALE_EPSILON_SQUARED)
            extra.Scale = PulseScale;

        if (extra.PartID != frame.ReversePart)
        {
            extra.PartID = frame.ReversePart;
            resNode->DrawFlags |= 1;
        }

        if (resNode->Color.A != frame.ReverseAlpha)
            resNode->SetAlpha(frame.ReverseAlpha);

        if (!extra.IsVisible)
        {
            extra.IsVisible = true;
            resNode->DrawFlags |= 1;
        }
    }

    private void RestoreCastBarSlot
    (
        int          slotIndex,
        AtkUnitBase* addon
    )
    {
        ref var slot = ref castBarSlots[slotIndex];
        if (addon != null && slot.AddonAddress == (nint)addon)
        {
            if (slot.ExtraPulseNode is not null)
            {
                NativeNodeDetach.DetachAndDispose(slot.ExtraPulseNode);
                NativeNodeDetach.UpdateNodeLists(addon);
            }

            if (slot.HasOriginalScale)
            {
                var existingPulseNode = addon->GetImageNodeById(CastBarSpecs[slotIndex].PulseNodeID);
                if (existingPulseNode != null)
                {
                    existingPulseNode->AtkResNode.ScaleX = slot.OriginalScaleX;
                    existingPulseNode->AtkResNode.ScaleY = slot.OriginalScaleY;
                    existingPulseNode->AtkResNode.DrawFlags |= 1;
                }
            }
        }

        slot = default;
    }

    private static bool IsSlotInterruptibleActive
    (
        AtkUnitBase*  addon,
        CastBarSpec   spec,
        AtkImageNode* existingPulseNode
    )
    {
        if (!addon->IsVisible || addon->RootNode == null || !addon->RootNode->IsVisible())
            return false;

        var parent = existingPulseNode->AtkResNode.ParentNode;
        if (parent != null && !parent->IsVisible())
            return false;

        var targets = TargetSystem.Instance();
        if (targets == null)
            return false;

        var target = spec.IsFocusTarget ? targets->FocusTarget : GetPrimaryTarget(targets);
        return TryReadInterruptibleCast(target, out _, out _);
    }

    private static bool TryGetPrimaryInterruptibleCastRemaining(out float remainingCast)
    {
        remainingCast = 0f;
        var targets = TargetSystem.Instance();
        if (targets == null)
            return false;

        if (!TryReadInterruptibleCast(GetPrimaryTarget(targets), out var currentCastTime, out var totalCastTime))
            return false;

        remainingCast = MathF.Max(0f, totalCastTime - currentCastTime);
        return true;
    }

    private static GameObject* GetPrimaryTarget(TargetSystem* targets)
        => targets->Target != null ? targets->Target : targets->SoftTarget;

    private static bool TryReadInterruptibleCast
    (
        GameObject* obj,
        out float   currentCastTime,
        out float   totalCastTime
    )
    {
        currentCastTime = 0f;
        totalCastTime   = 0f;
        if (obj == null || !obj->IsCharacter())
            return false;

        var character = (Character*)obj;
        if (character->VirtualTable == null)
            return false;

        var castInfo = character->GetCastInfo();
        if (castInfo == null || !castInfo->IsCasting || !castInfo->Interruptible)
            return false;

        currentCastTime = castInfo->CurrentCastTime;
        totalCastTime   = castInfo->TotalCastTime;
        return true;
    }

    private static bool IsInterruptActionReady
    (
        ActionManager* manager,
        uint           actionID,
        float          remainingCastTime
    )
    {
        if (manager == null)
            return false;

        var recastGroup = manager->GetRecastGroup((int)ActionType.Action, actionID);
        if (recastGroup < 0)
            return true;

        var detail = manager->GetRecastGroupDetail(recastGroup);
        if (detail == null || !detail->IsActive)
            return true;

        var remainingCD = MathF.Max(0f, detail->Total - detail->Elapsed);
        return remainingCD < remainingCastTime;
    }

    private static ImageNode CreateExtraPulseNode()
    {
        var node = new ImageNode
        {
            Size      = PulseFrameSize,
            Position  = PulseFramePosition,
            Scale     = PulseScale,
            Origin    = PulseFrameOrigin,
            Color     = Vector4.One,
            IsVisible = false
        };
        node.RemoveNodeFlags(NodeFlags.RespondToMouse, NodeFlags.EmitsEvents, NodeFlags.HasCollision);

        for (var index = 0; index < PULSE_FRAME_COUNT; index++)
        {
            var row = index / PULSE_TEXTURE_COLUMNS;
            var column = index % PULSE_TEXTURE_COLUMNS;
            node.AddPart(new Part
            {
                TexturePath        = INTERRUPT_TEXTURE_PATH,
                Size               = PulseFrameSize,
                TextureCoordinates = new Vector2(PULSE_FRAME_WIDTH * column, PULSE_FRAME_HEIGHT * row)
            });
        }

        // 原生脉冲节点已提供外层正向光晕（Add 255/0/-80），附加层复用低血量脉冲的内层反向参数。
        var resNode = &node.Node->AtkResNode;
        resNode->MultiplyRed   = DEFAULT_MULTIPLY_CHANNEL;
        resNode->MultiplyGreen = DEFAULT_MULTIPLY_CHANNEL;
        resNode->MultiplyBlue  = DEFAULT_MULTIPLY_CHANNEL;
        resNode->AddRed        = INNER_ADD_RED;
        resNode->AddGreen      = INNER_ADD_GREEN;
        resNode->AddBlue       = INNER_ADD_BLUE;
        resNode->DrawFlags |= 1;
        return node;
    }

    private static PulseFrame ComputePulseFrame(double elapsedSeconds)
    {
        var wrapped = elapsedSeconds % PULSE_CYCLE_SECONDS;
        if (wrapped < 0d)
            wrapped += PULSE_CYCLE_SECONDS;

        var phase = wrapped / PULSE_CYCLE_SECONDS;
        var forwardPart = (ushort)Math.Clamp((int)(phase * PULSE_FRAME_COUNT), 0, PULSE_FRAME_COUNT - 1);
        var reversePart = (ushort)(PULSE_FRAME_COUNT - 1 - forwardPart);
        var reverseAlpha = (byte)Math.Clamp((int)MathF.Round((float)phase * byte.MaxValue), byte.MinValue, byte.MaxValue);
        return new PulseFrame(reversePart, reverseAlpha);
    }

    private static int FindCastBarSpecIndex(string addonName)
    {
        for (var i = 0; i < CastBarSpecs.Length; i++)
        {
            if (CastBarSpecs[i].AddonName == addonName)
                return i;
        }

        return -1;
    }

    private static bool IsInterruptActionID(uint actionID)
        => actionID is ACTION_INTERJECT or ACTION_HEAD_GRAZE or ACTION_FLYING_SARDINE;

    public sealed class Settings
    {
        public bool HighlightCastBar = true;

        public bool HighlightHotbarAction = true;

        public bool OnlyWhenReady = true;
    }

    private readonly record struct CastBarSpec
    (
        string AddonName,
        uint   PulseNodeID,
        bool   IsFocusTarget
    );

    private readonly record struct PulseFrame
    (
        ushort ReversePart,
        byte   ReverseAlpha
    );

    private struct CastBarSlot
    {
        public nint       AddonAddress;
        public bool       HasOriginalScale;
        public float      OriginalScaleX;
        public float      OriginalScaleY;
        public ImageNode? ExtraPulseNode;
    }

    #region 常量

    private const string INTERRUPT_TEXTURE_PATH   = "ui/uld/Interrupt.tex";
    private const uint   ACTION_INTERJECT         = 7538;
    private const uint   ACTION_HEAD_GRAZE        = 7551;
    private const uint   ACTION_FLYING_SARDINE    = 11401;
    private const byte   DEFAULT_MULTIPLY_CHANNEL = 100;

    // 对应 ui/uld/Interrupt.tex（464x224，2 列 × 7 行）与 TargetInfoCastBar.uld 帧段 21..45（60 FPS 下 0.40s）。
    private const int    PULSE_FRAME_COUNT        = 14;
    private const int    PULSE_TEXTURE_COLUMNS    = 2;
    private const float  PULSE_FRAME_WIDTH        = 232f;
    private const float  PULSE_FRAME_HEIGHT       = 32f;
    private const double PULSE_CYCLE_SECONDS      = 24d / 60d;
    private const float  PULSE_SCALE_X            = 1.20f;
    private const float  PULSE_SCALE_Y            = 1.33f;
    private const short  INNER_ADD_RED            = 255;
    private const short  INNER_ADD_GREEN          = -80;
    private const short  INNER_ADD_BLUE           = 0;
    private const float  POSITION_EPSILON_SQUARED = 0.01f;
    private const float  SCALE_EPSILON_SQUARED    = 0.0001f;

    private static readonly Vector2 PulseFrameSize     = new(PULSE_FRAME_WIDTH, PULSE_FRAME_HEIGHT);
    private static readonly Vector2 PulseFrameOrigin   = new(PULSE_FRAME_WIDTH * 0.5f, PULSE_FRAME_HEIGHT * 0.5f);
    private static readonly Vector2 PulseFramePosition = new(-12f, -6f);
    private static readonly Vector2 PulseScale         = new(PULSE_SCALE_X, PULSE_SCALE_Y);

    private static readonly CastBarSpec[] CastBarSpecs =
    [
        new("_TargetInfoCastBar", 6, false),
        new("_TargetInfo", 14, false),
        new("_FocusTargetInfo", 7, true)
    ];

    #endregion
}
