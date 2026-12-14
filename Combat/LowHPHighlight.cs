using System.Diagnostics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;
using KamiToolKit.Core.Enums;
using KamiToolKit.Services.Controllers;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.Parts;
using OmenTools;
using OmenTools.Extensions;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeToolKit;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class LowHPHighlight(LowHPHighlight.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat,
        PreviewImageURL =
            "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Combat/LowHPHighlight-1.png"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "LowHPHighlightTitle",
            ["Description"] = "LowHPHighlightDescription",
            ["Feature.LowHPHighlight.Threshold"] = "Feature.LowHPHighlight.Threshold",
            ["Feature.LowHPHighlight.Threshold.Help"] = "Feature.LowHPHighlight.Threshold.Help",
            ["Feature.LowHPHighlight.CombatOnly"] = "Feature.LowHPHighlight.CombatOnly",
            ["Feature.LowHPHighlight.ShowPulseBorder"] = "Feature.LowHPHighlight.ShowPulseBorder"
        });

    private readonly BarColorSnapshot[]            barSnapshots = new BarColorSnapshot[TOTAL_SLOT_COUNT];
    private readonly SlotPulsePair[]               slotPulses   = new SlotPulsePair[TOTAL_SLOT_COUNT];
    private AddonController<AddonPartyList>?       addonController;
    private ResNode?                               pulseContainer;
    private nint                                   attachedAddonAddress;
    private long                                   pulseStartTimestamp;
    private bool                                   hasActiveEffects;

    public override bool HasSettings => true;

    protected override void OnStart(FeatureLifetime activation)
    {
        AbandonState();
        pulseStartTimestamp = Stopwatch.GetTimestamp();

        addonController = new()
        {
            AddonName             = PARTY_LIST_ADDON_NAME,
            OnPostSetup           = OnPartyListSync,
            OnPostRequestedUpdate = OnPartyListSync,
            OnPreUpdate           = OnPartyListSync,
            OnPreDraw             = OnPartyListSync,
            OnPreHide             = OnPartyListHide,
            OnFinalize            = OnPartyListFinalize
        };
        activation.Add(() =>
        {
            addonController?.Dispose();
            addonController = null;
            AbandonState();
        });
        activation.OnStopping(() => addonController?.Disable());
        addonController.Enable();
    }

    public override bool DrawSettings()
    {
        var changed = false;
        var threshold = Math.Clamp(config.ThresholdPercent, MIN_THRESHOLD_PERCENT, MAX_THRESHOLD_PERCENT);
        var thresholdLabel = OmniLoc.Get(this, "Feature.LowHPHighlight.Threshold");
        var combatOnlyLabel = OmniLoc.Get(this, "Feature.LowHPHighlight.CombatOnly");
        var showPulseLabel = OmniLoc.Get(this, "Feature.LowHPHighlight.ShowPulseBorder");
        var sliderWidth = OmniTheme.Scale(110f);
        var colorWidth = ImGui.GetFrameHeight();
        var helpWidth = OmniControls.HelpIconSize().X;
        var itemGap = OmniTheme.Scale(6f);
        var helpGap = OmniTheme.Scale(4f);
        var thresholdGroupSize = OmniControls.MeasureGroup(
        [
            OmniTextMeasurements.Measure(thresholdLabel),
            new(sliderWidth, colorWidth),
            new(colorWidth, colorWidth),
            OmniControls.HelpIconSize()
        ], itemGap);

        using var table = OmniControls.SettingsTable(
            "##lowHPHighlightSettings",
            [
                thresholdGroupSize,
                OmniControls.MeasureCheckbox(combatOnlyLabel),
                OmniControls.MeasureCheckbox(showPulseLabel)
            ],
            ["##lowHPHighlightThresholdCol", "##lowHPHighlightCombatOnlyCol", "##lowHPHighlightShowPulseCol"],
            columnsPerRow: 4,
            flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
        if (!table)
        {
            return false;
        }

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(thresholdLabel);
        OmniControls.SameLineOrWrap(sliderWidth + itemGap + colorWidth + helpGap + helpWidth, itemGap);
        if (OmniControls.SliderInt(
                "##lowHPHighlightThreshold",
                ref threshold,
                MIN_THRESHOLD_PERCENT,
                MAX_THRESHOLD_PERCENT,
                "%d%%",
                sliderWidth))
        {
            config.ThresholdPercent = Math.Clamp(threshold, MIN_THRESHOLD_PERCENT, MAX_THRESHOLD_PERCENT);
        }

        changed |= ImGui.IsItemDeactivatedAfterEdit();
        ImGui.SameLine(0f, itemGap);
        using (ImRaii.Disabled(config.ThresholdPercent == 0))
        {
            var color = config.BarColor;
            if (OmniControls.ColorEdit("##lowHPHighlightBarColor", ref color))
            {
                config.BarColor = color;
            }

            changed |= ImGui.IsItemDeactivatedAfterEdit();
        }

        ImGui.SameLine(0f, helpGap);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.LowHPHighlight.Threshold.Help"), referenceText: thresholdLabel);

        ImGui.TableNextColumn();
        var combatOnly = config.CombatOnly;
        if (OmniControls.Checkbox($"{combatOnlyLabel}##lowHPHighlightCombatOnly", ref combatOnly))
        {
            config.CombatOnly = combatOnly;
            changed           = true;
        }

        ImGui.TableNextColumn();
        var showPulse = config.ShowPulseBorder;
        if (OmniControls.Checkbox($"{showPulseLabel}##lowHPHighlightShowPulse", ref showPulse))
        {
            config.ShowPulseBorder = showPulse;
            changed                = true;
        }

        return changed;
    }

    internal static SlotVisualDecision EvaluateSlotVisuals
    (
        int  currentHealth,
        int  maxHealth,
        int  thresholdPercent,
        bool showPulseBorder
    )
    {
        if (currentHealth <= 0 || maxHealth <= 0)
        {
            return default;
        }

        var clampedThreshold = Math.Clamp(thresholdPercent, MIN_THRESHOLD_PERCENT, MAX_THRESHOLD_PERCENT);
        if (clampedThreshold == 0)
        {
            return new(false, showPulseBorder && currentHealth < maxHealth);
        }

        var isLow = (long)currentHealth * 100L <= (long)maxHealth * clampedThreshold;
        return new(isLow, isLow && showPulseBorder);
    }

    internal static PulseFrame ComputePulseFrame(double elapsedSeconds)
    {
        var wrapped = elapsedSeconds % PULSE_CYCLE_SECONDS;
        if (wrapped < 0d)
        {
            wrapped += PULSE_CYCLE_SECONDS;
        }

        var phase = wrapped / PULSE_CYCLE_SECONDS;
        var forwardPart = (ushort)Math.Clamp((int)(phase * PULSE_FRAME_COUNT), 0, PULSE_FRAME_COUNT - 1);
        var reversePart = (ushort)(PULSE_FRAME_COUNT - 1 - forwardPart);
        var reverseAlpha = (byte)Math.Clamp((int)MathF.Round((float)phase * byte.MaxValue), byte.MinValue, byte.MaxValue);
        return new(forwardPart, reversePart, reverseAlpha);
    }

    internal static byte ToMultiplyByte(float value) =>
        (byte)Math.Clamp((int)MathF.Round(value * byte.MaxValue), byte.MinValue, byte.MaxValue);

    private void OnPartyListSync(AddonPartyList* addon)
    {
        if (addon == null || !addon->IsFullyLoaded() || addon->RootNode == null)
        {
            return;
        }

        if (attachedAddonAddress != nint.Zero && attachedAddonAddress != (nint)addon)
        {
            // 旧 _PartyList 实例未走常规 PreFinalize 即重建时，放弃旧托管引用，避免解引用已释放内存。
            AbandonState();
        }

        attachedAddonAddress = (nint)addon;

        if (!ShouldEvaluate(addon))
        {
            if (hasActiveEffects)
            {
                ClearVisualEffects(addon);
            }

            return;
        }

        var numberArray = PartyListNumberArray.Instance();
        var partyCount = numberArray != null ? Math.Clamp(numberArray->PartyListCount, 0, PARTY_SLOT_COUNT) : 0;
        var trustCount = numberArray != null ? Math.Clamp(numberArray->TrustCount, 0, TRUST_SLOT_COUNT) : 0;
        var threshold = Math.Clamp(config.ThresholdPercent, MIN_THRESHOLD_PERCENT, MAX_THRESHOLD_PERCENT);
        var tintRed = ToMultiplyByte(config.BarColor.X);
        var tintGreen = ToMultiplyByte(config.BarColor.Y);
        var tintBlue = ToMultiplyByte(config.BarColor.Z);
        var pulseFrame = config.ShowPulseBorder
            ? ComputePulseFrame(Stopwatch.GetElapsedTime(pulseStartTimestamp).TotalSeconds)
            : default;

        var anyBarTinted = false;
        var anyPulseVisible = false;

        for (var index = 0; index < PARTY_SLOT_COUNT; index++)
        {
            var member = addon->PartyMembers.GetPointer(index);
            var numberMember = numberArray != null && index < partyCount
                ? numberArray->PartyMembers.GetPointer(index)
                : null;
            UpdateSlot(
                addon,
                index,
                member,
                numberMember,
                threshold,
                tintRed,
                tintGreen,
                tintBlue,
                pulseFrame,
                ref anyBarTinted,
                ref anyPulseVisible);
        }

        for (var index = 0; index < TRUST_SLOT_COUNT; index++)
        {
            var member = addon->TrustMembers.GetPointer(index);
            var numberMember = numberArray != null && index < trustCount
                ? numberArray->TrustMembers.GetPointer(index)
                : null;
            UpdateSlot(
                addon,
                PARTY_SLOT_COUNT + index,
                member,
                numberMember,
                threshold,
                tintRed,
                tintGreen,
                tintBlue,
                pulseFrame,
                ref anyBarTinted,
                ref anyPulseVisible);
        }

        if (pulseContainer is not null && pulseContainer.IsVisible != anyPulseVisible)
        {
            pulseContainer.IsVisible = anyPulseVisible;
            if (anyPulseVisible)
            {
                pulseContainer.MarkDirty();
            }
        }

        hasActiveEffects = anyBarTinted || anyPulseVisible;
    }

    private void OnPartyListHide(AddonPartyList* addon)
    {
        if (addon == null || attachedAddonAddress != (nint)addon)
        {
            return;
        }

        ClearVisualEffects(addon);
    }

    private void OnPartyListFinalize(AddonPartyList* addon)
    {
        if (addon != null && attachedAddonAddress == (nint)addon && addon->IsFullyLoaded())
        {
            RestoreAllBarColors(addon);
        }

        if (pulseContainer is not null)
        {
            NativeNodeDetach.DetachAndDispose(pulseContainer);
            pulseContainer = null;
        }

        AbandonState();
    }

    private void UpdateSlot
    (
        AddonPartyList*                                addon,
        int                                            slotIndex,
        AddonPartyList.PartyListMemberStruct*          member,
        PartyListNumberArray.PartyListMemberNumberArray* numberMember,
        int                                            threshold,
        byte                                           tintRed,
        byte                                           tintGreen,
        byte                                           tintBlue,
        PulseFrame                                     pulseFrame,
        ref bool                                       anyBarTinted,
        ref bool                                       anyPulseVisible
    )
    {
        var decision = TryGetSlotHealth(member, numberMember, out var currentHealth, out var maxHealth)
            ? EvaluateSlotVisuals(currentHealth, maxHealth, threshold, config.ShowPulseBorder)
            : default;

        if (decision.HighlightBar)
        {
            if (ApplySlotBarColor(slotIndex, member->HPGaugeBar, tintRed, tintGreen, tintBlue))
            {
                anyBarTinted = true;
            }
        }
        else
        {
            RestoreSlotBarColor(slotIndex, member->HPGaugeBar);
        }

        if (decision.ShowPulse &&
            TryGetHpBarRectInRoot(&addon->AtkUnitBase, member, out var barPos, out var barSize))
        {
            if (UpdateSlotPulse(addon, slotIndex, barPos, barSize, pulseFrame))
            {
                anyPulseVisible = true;
            }
        }
        else
        {
            HideSlotPulse(slotIndex);
        }
    }

    private bool ApplySlotBarColor
    (
        int                   slotIndex,
        AtkComponentGaugeBar* hpGaugeBar,
        byte                  red,
        byte                  green,
        byte                  blue
    )
    {
        if (!TryGetGaugeNodes(hpGaugeBar, out var mainFill, out var backdrop))
        {
            return false;
        }

        ref var snapshot = ref barSnapshots[slotIndex];
        if (!snapshot.HasSnapshot ||
            snapshot.MainFillPtr != (nint)mainFill ||
            snapshot.BackdropPtr != (nint)backdrop)
        {
            snapshot = new()
            {
                HasSnapshot = true,
                MainFillPtr = (nint)mainFill,
                MainRed     = mainFill != null ? mainFill->AtkResNode.MultiplyRed : DEFAULT_MULTIPLY_CHANNEL,
                MainGreen   = mainFill != null ? mainFill->AtkResNode.MultiplyGreen : DEFAULT_MULTIPLY_CHANNEL,
                MainBlue    = mainFill != null ? mainFill->AtkResNode.MultiplyBlue : DEFAULT_MULTIPLY_CHANNEL,
                BackdropPtr = (nint)backdrop,
                BackRed     = backdrop != null ? backdrop->AtkResNode.MultiplyRed : DEFAULT_MULTIPLY_CHANNEL,
                BackGreen   = backdrop != null ? backdrop->AtkResNode.MultiplyGreen : DEFAULT_MULTIPLY_CHANNEL,
                BackBlue    = backdrop != null ? backdrop->AtkResNode.MultiplyBlue : DEFAULT_MULTIPLY_CHANNEL
            };
        }

        if (mainFill != null)
        {
            SetMultiplyColor(&mainFill->AtkResNode, red, green, blue);
        }

        if (backdrop != null)
        {
            SetMultiplyColor(&backdrop->AtkResNode, red, green, blue);
        }

        snapshot.Applied = true;
        return true;
    }

    private void RestoreSlotBarColor
    (
        int                   slotIndex,
        AtkComponentGaugeBar* hpGaugeBar
    )
    {
        ref var snapshot = ref barSnapshots[slotIndex];
        if (!snapshot.Applied)
        {
            return;
        }

        if (TryGetGaugeNodes(hpGaugeBar, out var mainFill, out var backdrop))
        {
            if (mainFill != null && snapshot.MainFillPtr == (nint)mainFill)
            {
                SetMultiplyColor(&mainFill->AtkResNode, snapshot.MainRed, snapshot.MainGreen, snapshot.MainBlue);
            }

            if (backdrop != null && snapshot.BackdropPtr == (nint)backdrop)
            {
                SetMultiplyColor(&backdrop->AtkResNode, snapshot.BackRed, snapshot.BackGreen, snapshot.BackBlue);
            }
        }

        snapshot.Applied = false;
    }

    private void RestoreAllBarColors(AddonPartyList* addon)
    {
        for (var index = 0; index < PARTY_SLOT_COUNT; index++)
        {
            RestoreSlotBarColor(index, addon->PartyMembers.GetPointer(index)->HPGaugeBar);
        }

        for (var index = 0; index < TRUST_SLOT_COUNT; index++)
        {
            RestoreSlotBarColor(PARTY_SLOT_COUNT + index, addon->TrustMembers.GetPointer(index)->HPGaugeBar);
        }
    }

    private void ClearVisualEffects(AddonPartyList* addon)
    {
        RestoreAllBarColors(addon);
        HideAllPulses();
        hasActiveEffects = false;
    }

    private bool UpdateSlotPulse
    (
        AddonPartyList* addon,
        int             slotIndex,
        Vector2         barPos,
        Vector2         barSize,
        PulseFrame      pulseFrame
    )
    {
        EnsurePulseContainer(&addon->AtkUnitBase);
        if (pulseContainer is null)
        {
            return false;
        }

        ref var pair = ref slotPulses[slotIndex];
        if (pair.Outer is not { } outer || pair.Inner is not { } inner)
        {
            outer = CreatePulseImageNode(OUTER_ADD_RED, OUTER_ADD_GREEN, OUTER_ADD_BLUE);
            inner = CreatePulseImageNode(INNER_ADD_RED, INNER_ADD_GREEN, INNER_ADD_BLUE);
            outer.AttachNode(pulseContainer, NodePosition.AsLastChild);
            inner.AttachNode(pulseContainer, NodePosition.AsLastChild);
            NativeNodeDetach.UpdateNodeLists(&addon->AtkUnitBase);
            pair = new(outer, inner);
        }

        var center = barPos + barSize * 0.5f;
        var position = center - PulseOrigin;
        var scale = new Vector2(
            barSize.X / CASTBAR_FRAME_WIDTH * PULSE_SCALE_X,
            barSize.Y / CASTBAR_FRAME_HEIGHT * PULSE_SCALE_Y);

        SyncPulseNode(outer, position, scale, pulseFrame.ForwardPart, byte.MaxValue);
        SyncPulseNode(inner, position, scale, pulseFrame.ReversePart, pulseFrame.ReverseAlpha);
        return true;
    }

    private void EnsurePulseContainer(AtkUnitBase* addon)
    {
        var root = addon->RootNode;
        if (root == null)
        {
            return;
        }

        var rootSize = new Vector2(root->Width, root->Height);
        if (pulseContainer is null)
        {
            pulseContainer = new()
            {
                Position  = Vector2.Zero,
                Size      = rootSize,
                IsVisible = false
            };
            pulseContainer.RemoveNodeFlags(NodeFlags.RespondToMouse, NodeFlags.EmitsEvents, NodeFlags.HasCollision);
            // 挂在 Addon 根节点末尾（AsLastChild），渲染于所有队员行之上且不破坏原生子节点索引。
            pulseContainer.AttachNode(addon, NodePosition.AsLastChild);
            NativeNodeDetach.UpdateNodeLists(addon);
            return;
        }

        if (pulseContainer.Size != rootSize)
        {
            pulseContainer.Size = rootSize;
        }

        if (pulseContainer.Position != Vector2.Zero)
        {
            pulseContainer.Position = Vector2.Zero;
        }
    }

    private void HideSlotPulse(int slotIndex)
    {
        var pair = slotPulses[slotIndex];
        if (pair.Outer is not null && pair.Outer.IsVisible)
        {
            pair.Outer.IsVisible = false;
        }

        if (pair.Inner is not null && pair.Inner.IsVisible)
        {
            pair.Inner.IsVisible = false;
        }
    }

    private void HideAllPulses()
    {
        for (var index = 0; index < slotPulses.Length; index++)
        {
            HideSlotPulse(index);
        }

        if (pulseContainer is not null && pulseContainer.IsVisible)
        {
            pulseContainer.IsVisible = false;
        }
    }

    private void AbandonState()
    {
        pulseContainer       = null;
        attachedAddonAddress = nint.Zero;
        hasActiveEffects     = false;
        Array.Clear(slotPulses);
        Array.Clear(barSnapshots);
    }

    private bool ShouldEvaluate(AddonPartyList* addon)
    {
        if (!DalamudServices.ClientState.IsLoggedIn ||
            DalamudServices.Condition.IsBetweenAreas ||
            !UIModule.IsScreenReady())
        {
            return false;
        }

        if (config.CombatOnly && !DalamudServices.Condition[ConditionFlag.InCombat])
        {
            return false;
        }

        if (config.ThresholdPercent <= 0 && !config.ShowPulseBorder)
        {
            return false;
        }

        var unitManager = RaptureAtkUnitManager.Instance();
        if (unitManager != null && unitManager->IsEditingHudLayout)
        {
            return false;
        }

        return addon->IsVisible &&
               addon->RootNode->IsVisible() &&
               (addon->VisibilityFlags & 5) == 0;
    }

    private static ImageNode CreatePulseImageNode
    (
        short addRed,
        short addGreen,
        short addBlue
    )
    {
        var node = new ImageNode
        {
            Size      = PulseTextureSize,
            Origin    = PulseOrigin,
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
                Size               = PulseTextureSize,
                TextureCoordinates = new Vector2(PULSE_FRAME_WIDTH * column, PULSE_FRAME_HEIGHT * row)
            });
        }

        var resNode = &node.Node->AtkResNode;
        resNode->MultiplyRed   = DEFAULT_MULTIPLY_CHANNEL;
        resNode->MultiplyGreen = DEFAULT_MULTIPLY_CHANNEL;
        resNode->MultiplyBlue  = DEFAULT_MULTIPLY_CHANNEL;
        resNode->AddRed        = addRed;
        resNode->AddGreen      = addGreen;
        resNode->AddBlue       = addBlue;
        resNode->DrawFlags |= 1;
        return node;
    }

    private static void SyncPulseNode
    (
        ImageNode node,
        Vector2   position,
        Vector2   scale,
        ushort    partID,
        byte      alpha
    )
    {
        var resNode = &node.Node->AtkResNode;
        if (Vector2.DistanceSquared(node.Position, position) > POSITION_EPSILON_SQUARED)
        {
            node.Position = position;
        }

        if (Vector2.DistanceSquared(node.Scale, scale) > SCALE_EPSILON_SQUARED)
        {
            node.Scale = scale;
        }

        if (node.PartId != partID)
        {
            node.PartId = partID;
            resNode->DrawFlags |= 1;
        }

        if (resNode->Color.A != alpha)
        {
            resNode->SetAlpha(alpha);
        }

        if (!node.IsVisible)
        {
            node.IsVisible = true;
            resNode->DrawFlags |= 1;
        }
    }

    private static bool TryGetSlotHealth
    (
        AddonPartyList.PartyListMemberStruct*            member,
        PartyListNumberArray.PartyListMemberNumberArray* numberMember,
        out int                                          currentHealth,
        out int                                          maxHealth
    )
    {
        currentHealth = 0;
        maxHealth     = 0;
        if (member == null ||
            member->PartyMemberComponent == null ||
            member->PartyMemberComponent->OwnerNode == null ||
            !member->PartyMemberComponent->OwnerNode->AtkResNode.IsVisible() ||
            member->HPGaugeBar == null ||
            member->HPGaugeBar->OwnerNode == null ||
            !member->HPGaugeBar->OwnerNode->AtkResNode.IsVisible())
        {
            return false;
        }

        if (numberMember != null)
        {
            if (numberMember->MaxHealth <= 0 || numberMember->EntityId is 0 or INVALID_ENTITY_ID)
            {
                return false;
            }

            currentHealth = numberMember->CurrentHealth;
            maxHealth     = numberMember->MaxHealth;
            return true;
        }

        var gaugeMax = member->HPGaugeBar->MaxValue;
        if (gaugeMax > 0)
        {
            currentHealth = member->HPGaugeBar->Values[0].ValueInt;
            maxHealth     = gaugeMax;
            return true;
        }

        return false;
    }

    private static bool TryGetGaugeNodes
    (
        AtkComponentGaugeBar* hpGaugeBar,
        out AtkNineGridNode*  mainFill,
        out AtkImageNode*     backdrop
    )
    {
        mainFill = null;
        backdrop = null;
        if (hpGaugeBar == null)
        {
            return false;
        }

        mainFill = hpGaugeBar->PrimaryFill.MainFillNode != null
            ? hpGaugeBar->PrimaryFill.MainFillNode
            : hpGaugeBar->GetNineGridNodeById(HP_GAUGE_MAIN_FILL_NODE_ID);
        backdrop = hpGaugeBar->BackdropImageNode != null
            ? hpGaugeBar->BackdropImageNode
            : hpGaugeBar->GetImageNodeById(HP_GAUGE_BACKDROP_NODE_ID);
        return mainFill != null || backdrop != null;
    }

    private static void SetMultiplyColor
    (
        AtkResNode* node,
        byte        red,
        byte        green,
        byte        blue
    )
    {
        if (node->MultiplyRed == red && node->MultiplyGreen == green && node->MultiplyBlue == blue)
        {
            return;
        }

        node->MultiplyRed   = red;
        node->MultiplyGreen = green;
        node->MultiplyBlue  = blue;
        node->DrawFlags |= 1;
    }

    private static bool TryGetHpBarRectInRoot
    (
        AtkUnitBase*                          addon,
        AddonPartyList.PartyListMemberStruct* member,
        out Vector2                           position,
        out Vector2                           size
    )
    {
        position = Vector2.Zero;
        size     = Vector2.Zero;
        if (addon == null ||
            addon->RootNode == null ||
            member == null ||
            member->HPGaugeBar == null ||
            !TryGetGaugeNodes(member->HPGaugeBar, out var mainFill, out var backdrop))
        {
            return false;
        }

        var barNode = backdrop != null ? &backdrop->AtkResNode : &mainFill->AtkResNode;
        if (barNode == null || barNode->Width == 0 || barNode->Height == 0)
        {
            return false;
        }

        var root = addon->RootNode;
        var addonScale = addon->Scale > 0.001f ? addon->Scale : 1f;
        var localScale = barNode->GetScale();
        var width = barNode->Width * (localScale.X > 0.001f ? localScale.X : 1f);
        var height = barNode->Height * (localScale.Y > 0.001f ? localScale.Y : 1f);
        if (width <= 0f || height <= 0f)
        {
            return false;
        }

        if (float.IsFinite(barNode->ScreenX) &&
            float.IsFinite(barNode->ScreenY) &&
            float.IsFinite(root->ScreenX) &&
            float.IsFinite(root->ScreenY) &&
            (barNode->ScreenX != 0f || barNode->ScreenY != 0f || root->ScreenX != 0f || root->ScreenY != 0f))
        {
            position = new Vector2(
                (barNode->ScreenX - root->ScreenX) / addonScale,
                (barNode->ScreenY - root->ScreenY) / addonScale);
            size = new Vector2(width, height);
            return true;
        }

        if (member->PartyMemberComponent == null ||
            member->PartyMemberComponent->OwnerNode == null ||
            member->HPGaugeComponent == null ||
            member->HPGaugeComponent->OwnerNode == null ||
            member->HPGaugeBar->OwnerNode == null ||
            !TryGetTransformInTree(&member->PartyMemberComponent->OwnerNode->AtkResNode, root, out var currentPos, out var currentScale))
        {
            return false;
        }

        ComposeComponentTransform(&member->HPGaugeComponent->OwnerNode->AtkResNode, ref currentPos, ref currentScale);
        ComposeComponentTransform(&member->HPGaugeBar->OwnerNode->AtkResNode, ref currentPos, ref currentScale);
        ComposeComponentTransform(barNode, ref currentPos, ref currentScale);

        width  = barNode->Width * currentScale.X;
        height = barNode->Height * currentScale.Y;
        if (width <= 0f || height <= 0f)
        {
            return false;
        }

        position = currentPos;
        size     = new Vector2(width, height);
        return true;
    }

    private static void ComposeComponentTransform
    (
        AtkResNode* node,
        ref Vector2 position,
        ref Vector2 scale
    )
    {
        if (!TryGetTransformInTree(node, null, out var localPos, out var localScale))
        {
            return;
        }

        position += localPos * scale;
        scale    *= localScale;
    }

    private static bool TryGetTransformInTree
    (
        AtkResNode* node,
        AtkResNode* stopNode,
        out Vector2 position,
        out Vector2 scale
    )
    {
        position = Vector2.Zero;
        scale    = Vector2.One;
        if (node == null)
        {
            return false;
        }

        var pos = new Vector2(node->X, node->Y) -
                  new Vector2(node->OriginX * (node->ScaleX - 1f), node->OriginY * (node->ScaleY - 1f));
        var localScale = new Vector2(node->ScaleX, node->ScaleY);
        var parent = node->ParentNode;
        while (parent != null && parent != stopNode)
        {
            pos        *= new Vector2(parent->ScaleX, parent->ScaleY);
            pos        += new Vector2(parent->X, parent->Y);
            pos        -= new Vector2(parent->OriginX * (parent->ScaleX - 1f), parent->OriginY * (parent->ScaleY - 1f));
            localScale *= new Vector2(parent->ScaleX, parent->ScaleY);
            parent     =  parent->ParentNode;
        }

        if (stopNode != null && parent != stopNode)
        {
            return false;
        }

        position = pos;
        scale    = localScale;
        return true;
    }

    private struct BarColorSnapshot
    {
        public bool HasSnapshot;
        public bool Applied;
        public nint MainFillPtr;
        public byte MainRed;
        public byte MainGreen;
        public byte MainBlue;
        public nint BackdropPtr;
        public byte BackRed;
        public byte BackGreen;
        public byte BackBlue;
    }

    private readonly record struct SlotPulsePair
    (
        ImageNode? Outer,
        ImageNode? Inner
    );

    internal readonly record struct SlotVisualDecision
    (
        bool HighlightBar,
        bool ShowPulse
    );

    internal readonly record struct PulseFrame
    (
        ushort ForwardPart,
        ushort ReversePart,
        byte   ReverseAlpha
    );

    #region 常量

    private const string PARTY_LIST_ADDON_NAME      = "_PartyList";
    private const string INTERRUPT_TEXTURE_PATH     = "ui/uld/Interrupt.tex";
    private const uint   INVALID_ENTITY_ID          = 0xE0000000;
    private const uint   HP_GAUGE_MAIN_FILL_NODE_ID = 11;
    private const uint   HP_GAUGE_BACKDROP_NODE_ID  = 12;
    private const int    PARTY_SLOT_COUNT           = 8;
    private const int    TRUST_SLOT_COUNT           = 7;
    private const int    TOTAL_SLOT_COUNT           = PARTY_SLOT_COUNT + TRUST_SLOT_COUNT;
    private const int    MIN_THRESHOLD_PERCENT      = 0;
    private const int    MAX_THRESHOLD_PERCENT      = 99;
    private const byte   DEFAULT_MULTIPLY_CHANNEL   = 100;

    // 对应 ui/uld/Interrupt.tex（464x224，2 列 × 7 行）与 TargetInfoCastBar.uld 帧段 21..45（60 FPS 下 0.40s）。
    private const int    PULSE_FRAME_COUNT     = 14;
    private const int    PULSE_TEXTURE_COLUMNS = 2;
    private const float  PULSE_FRAME_WIDTH     = 232f;
    private const float  PULSE_FRAME_HEIGHT    = 32f;
    private const double PULSE_CYCLE_SECONDS   = 24d / 60d;
    private const float  CASTBAR_FRAME_WIDTH   = 204f;
    private const float  CASTBAR_FRAME_HEIGHT  = 20f;
    private const float  PULSE_SCALE_X         = 1.20f;
    private const float  PULSE_SCALE_Y         = 1.33f;

    private const short OUTER_ADD_RED   = 255;
    private const short OUTER_ADD_GREEN = 0;
    private const short OUTER_ADD_BLUE  = -80;
    private const short INNER_ADD_RED   = 255;
    private const short INNER_ADD_GREEN = -80;
    private const short INNER_ADD_BLUE  = 0;

    private const float POSITION_EPSILON_SQUARED = 0.01f;
    private const float SCALE_EPSILON_SQUARED    = 0.0001f;

    private static readonly Vector2 PulseTextureSize = new(PULSE_FRAME_WIDTH, PULSE_FRAME_HEIGHT);
    private static readonly Vector2 PulseOrigin      = new(PULSE_FRAME_WIDTH * 0.5f, PULSE_FRAME_HEIGHT * 0.5f);

    #endregion

    public sealed class Settings
    {
        public int ThresholdPercent { get; set; } = 30;

        public bool CombatOnly { get; set; } = true;

        public Vector3 BarColor { get; set; } = new(1f, 32f / 255f, 32f / 255f);

        public bool ShowPulseBorder { get; set; } = true;
    }
}
