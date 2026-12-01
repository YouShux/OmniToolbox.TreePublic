using System.Collections.Frozen;
using OmniToolbox.UI.Widgets;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Game;
using OmniToolbox.UI.Theme;
using LuminaStatus = Lumina.Excel.Sheets.Status;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class RaiseDispelEnhancement(RaiseDispelEnhancementConfig config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat,
        PreviewImageURL =
            "https://raw.githubusercontent.com/YouShux/OmniToolbox.Common/main/Assets/previews/Combat/RaiseDispelEnhancement-1.png"
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "RaiseDispelEnhancementTitle",
            ["Description"] = "RaiseDispelEnhancementDescription",
            ["Feature.RaiseDispelEnhancement.Alliance"] = "Feature.RaiseDispelEnhancement.Alliance",
            ["Feature.RaiseDispelEnhancement.CastProgress"] = "Feature.RaiseDispelEnhancement.CastProgress",
            ["Feature.RaiseDispelEnhancement.CasterName"] = "Feature.RaiseDispelEnhancement.CasterName",
            ["Feature.RaiseDispelEnhancement.CastingDispel"] = "Feature.RaiseDispelEnhancement.CastingDispel",
            ["Feature.RaiseDispelEnhancement.CastingDispelWithCaster"] = "Feature.RaiseDispelEnhancement.CastingDispelWithCaster",
            ["Feature.RaiseDispelEnhancement.CastingRaise"] = "Feature.RaiseDispelEnhancement.CastingRaise",
            ["Feature.RaiseDispelEnhancement.CastingRaiseWithCaster"] = "Feature.RaiseDispelEnhancement.CastingRaiseWithCaster",
            ["Feature.RaiseDispelEnhancement.Dispel"] = "Feature.RaiseDispelEnhancement.Dispel",
            ["Feature.RaiseDispelEnhancement.DispelListColor"] = "Feature.RaiseDispelEnhancement.DispelListColor",
            ["Feature.RaiseDispelEnhancement.DisplayRange"] = "Feature.RaiseDispelEnhancement.DisplayRange",
            ["Feature.RaiseDispelEnhancement.DisplayRange.All"] = "Feature.RaiseDispelEnhancement.DisplayRange.All",
            ["Feature.RaiseDispelEnhancement.DisplayRange.Partial"] = "Feature.RaiseDispelEnhancement.DisplayRange.Partial",
            ["Feature.RaiseDispelEnhancement.DisplayRangeHelp"] = "Feature.RaiseDispelEnhancement.DisplayRangeHelp",
            ["Feature.RaiseDispelEnhancement.IconScale"] = "Feature.RaiseDispelEnhancement.IconScale",
            ["Feature.RaiseDispelEnhancement.List"] = "Feature.RaiseDispelEnhancement.List",
            ["Feature.RaiseDispelEnhancement.NeedDispel"] = "Feature.RaiseDispelEnhancement.NeedDispel",
            ["Feature.RaiseDispelEnhancement.OtherRaiseWorldColor"] = "Feature.RaiseDispelEnhancement.OtherRaiseWorldColor",
            ["Feature.RaiseDispelEnhancement.Party"] = "Feature.RaiseDispelEnhancement.Party",
            ["Feature.RaiseDispelEnhancement.Raise"] = "Feature.RaiseDispelEnhancement.Raise",
            ["Feature.RaiseDispelEnhancement.RaiseListColor"] = "Feature.RaiseDispelEnhancement.RaiseListColor",
            ["Feature.RaiseDispelEnhancement.Raised"] = "Feature.RaiseDispelEnhancement.Raised",
            ["Feature.RaiseDispelEnhancement.SelfRaiseWorldColor"] = "Feature.RaiseDispelEnhancement.SelfRaiseWorldColor",
            ["Feature.RaiseDispelEnhancement.ShowCastProgress"] = "Feature.RaiseDispelEnhancement.ShowCastProgress",
            ["Feature.RaiseDispelEnhancement.ShowCasterName"] = "Feature.RaiseDispelEnhancement.ShowCasterName",
            ["Feature.RaiseDispelEnhancement.ShowDispel"] = "Feature.RaiseDispelEnhancement.ShowDispel",
            ["Feature.RaiseDispelEnhancement.ShowDispelOnList"] = "Feature.RaiseDispelEnhancement.ShowDispelOnList",
            ["Feature.RaiseDispelEnhancement.ShowRaise"] = "Feature.RaiseDispelEnhancement.ShowRaise",
            ["Feature.RaiseDispelEnhancement.ShowRaiseOnList"] = "Feature.RaiseDispelEnhancement.ShowRaiseOnList",
            ["Feature.RaiseDispelEnhancement.ShowWorldIcon"] = "Feature.RaiseDispelEnhancement.ShowWorldIcon",
            ["Feature.RaiseDispelEnhancement.ShowWorldText"] = "Feature.RaiseDispelEnhancement.ShowWorldText",
            ["Feature.RaiseDispelEnhancement.WorldTextScale"] = "Feature.RaiseDispelEnhancement.WorldTextScale"
        });

    private static readonly FrozenSet<uint>                           PartialDisplayJobs =
        new uint[] { 23, 24, 25, 27, 28, 31, 33, 35, 36, 40 }.ToFrozenSet();
    private static readonly string[]                                DisplayColumns     =
        ["Party", "Alliance", "ShowWorldIcon", "ShowWorldText", "CasterName", "CastProgress", "List"];
    private readonly Dictionary<ulong, ActorState>                  states             = [];
    private readonly Dictionary<ulong, string>                      names              = [];
    private readonly Dictionary<ulong, (int Index, ulong ObjectID)> actorObjects       = [];
    private readonly Dictionary<uint, ISharedImmediateTexture>      statusIconTextures = [];
    private readonly Dictionary<uint, (bool CanDispel, uint IconID)> statusMetadata     = [];
    private ISharedImmediateTexture?                                dispelIcon;
    private uint                                                    defaultRaiseIconID;

    protected override void OnStart(FeatureLifetime activation)
    {
        dispelIcon ??= DalamudServices.TextureProvider.GetFromGameIcon(new GameIconLookup(DISPEL_ICON_ID));
        defaultRaiseIconID = LuminaGetter.TryGetRow<LuminaStatus>(RAISE_STATUS_ID, out var status) ? status.Icon : 0;
        var lifetime = Activation;
        lifetime.Add(() =>
        {
            Clear();
            statusMetadata.Clear();
            CombatCharacterSnapshot.Clear();
        });
        if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, 80))
        {
            throw new InvalidOperationException("Raise/dispel enhancement update registration failed.");
        }

        lifetime.OnStopping(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));
        lifetime.OnStopping(() => DalamudServices.PluginInterface.UiBuilder.Draw -= DrawOverlay);
        DalamudServices.PluginInterface.UiBuilder.Draw += DrawOverlay;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = false;
        var matrixWidth = ImGui.GetFontSize() * 5f;
        foreach (var key in DisplayColumns)
            matrixWidth = MathF.Max(matrixWidth, OmniTextMeasurements.Measure(OmniLoc.Get(this, $"Feature.RaiseDispelEnhancement.{key}")).X);
        var detailLayout = ImGui.GetContentRegionAvail().X < (matrixWidth + ImGui.GetStyle().CellPadding.X * 2f) * 8f;
        using (var table = ImRaii.Table("##raiseDispelMatrix", detailLayout ? 1 : 8,
                   ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchSame,
                   new Vector2(ImGui.GetContentRegionAvail().X, 0f)))
        {
            if (table)
            {
                ImGui.TableSetupColumn("##kind", detailLayout ? ImGuiTableColumnFlags.WidthStretch : ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(78f));
                if (!detailLayout)
                {
                    foreach (var key in DisplayColumns)
                    {
                        ImGui.TableSetupColumn(OmniLoc.Get(this, $"Feature.RaiseDispelEnhancement.{key}"));
                    }
                    ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
                    DrawMatrixLabel(string.Empty);
                    foreach (var key in DisplayColumns)
                    {
                        DrawMatrixLabel(OmniLoc.Get(this, $"Feature.RaiseDispelEnhancement.{key}"));
                    }
                }
                changed |= DrawReminderRow("Raise", config.GetRaiseOptions());
                changed |= DrawMatrixCheckbox("raiseList", config.ShowRaiseOnList, value => config.ShowRaiseOnList = value);
                changed |= DrawReminderRow("Dispel", config.GetDispelOptions());
                changed |= DrawMatrixCheckbox("dispelList", config.ShowDispelOnList, value => config.ShowDispelOnList = value);
            }
        }

        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
        using (var table = ImRaii.Table("##raiseDispelScales", OmniControls.ColumnsThatFit(3, ImGui.GetFontSize() * 16f), ImGuiTableFlags.SizingStretchSame,
                   new Vector2(ImGui.GetContentRegionAvail().X, 0f)))
        {
            if (table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.DisplayRange"));
                OmniControls.SameLineOrWrap(OmniControls.MeasureCombo(OmniLoc.Get(this, $"Feature.RaiseDispelEnhancement.DisplayRange.{config.DisplayRange}")).X, OmniTheme.Scale(8f));
                var range = config.DisplayRange;
                if (OmniControls.BeginCombo("##raiseDispelDisplayRange",
                        OmniLoc.Get(this, $"Feature.RaiseDispelEnhancement.DisplayRange.{range}"),
                        MathF.Max(1f, ImGui.GetContentRegionAvail().X - OmniControls.HelpIconSize().X - OmniTheme.Scale(4f))))
                {
                    foreach (var option in Enum.GetValues<RaiseDispelDisplayRange>())
                    {
                        var selected = range == option;
                        if (ImGui.Selectable(
                                OmniLoc.Get(this, $"Feature.RaiseDispelEnhancement.DisplayRange.{option}"), selected))
                        {
                            config.DisplayRange = option;
                            changed             = true;
                        }

                        if (selected)
                        {
                            ImGui.SetItemDefaultFocus();
                        }
                    }

                    ImGui.EndCombo();
                }
                ImGui.SameLine(0f, OmniTheme.Scale(4f));
                OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.DisplayRangeHelp"), referenceText: OmniLoc.Get(this, $"Feature.RaiseDispelEnhancement.DisplayRange.{range}"));
                ImGui.TableNextColumn();
                changed |= DrawScaleSlider(config.IconScale, "Feature.RaiseDispelEnhancement.IconScale", "IconScale",
                    value => config.IconScale = value);
                ImGui.TableNextColumn();
                changed |= DrawScaleSlider(config.WorldTextScale, "Feature.RaiseDispelEnhancement.WorldTextScale", "WorldTextScale",
                    value => config.WorldTextScale = value);
            }
        }
        ReadOnlySpan<string> colorLabels = [OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.RaiseListColor"),
            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.DispelListColor"),
            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.SelfRaiseWorldColor"),
            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.OtherRaiseWorldColor")];
        var colorSize = new Vector2(ImGui.GetFrameHeight());
        Span<Vector2> colorGroups = stackalloc Vector2[colorLabels.Length];
        for (var index = 0; index < colorLabels.Length; index++)
            colorGroups[index] = OmniControls.MeasureGroup([OmniTextMeasurements.Measure(colorLabels[index]), colorSize], OmniTheme.Scale(8f));
        using (var table = OmniControls.SettingsTable("##raiseDispelColors", colorGroups, colorLabels, columnsPerRow: 4))
        {
            if (table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawColorEdit(config.RaiseListColor, "Feature.RaiseDispelEnhancement.RaiseListColor", "RaiseListColor",
                    value => config.RaiseListColor = value);
                ImGui.TableNextColumn();
                changed |= DrawColorEdit(config.DispelListColor, "Feature.RaiseDispelEnhancement.DispelListColor", "DispelListColor",
                    value => config.DispelListColor = value);
                ImGui.TableNextColumn();
                changed |= DrawColorEdit(config.SelfRaiseBackgroundColor, "Feature.RaiseDispelEnhancement.SelfRaiseWorldColor", "SelfRaiseBackgroundColor",
                    value => config.SelfRaiseBackgroundColor = value);
                ImGui.TableNextColumn();
                changed |= DrawColorEdit(config.OtherRaiseBackgroundColor, "Feature.RaiseDispelEnhancement.OtherRaiseWorldColor", "OtherRaiseBackgroundColor",
                    value => config.OtherRaiseBackgroundColor = value);
            }
        }
        return changed;
    }

    private static void DrawMatrixLabel(string label)
    {
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() +
            MathF.Max(0f, (ImGui.GetContentRegionAvail().X - OmniTextMeasurements.Measure(label).X) * 0.5f));
        ImGui.TextUnformatted(label);
    }

    private static bool DrawReminderRow
    (
        string                    kind,
        RaiseDispelDisplayOptions options
    )
    {
        using var id = ImRaii.PushId(kind);
        ImGui.TableNextRow();
        DrawMatrixLabel(OmniLoc.Get($"Feature.RaiseDispelEnhancement.{kind}"));
        var changed = false;
        changed |= DrawMatrixCheckbox("ShowPartyFrame", options.ShowPartyFrame, value => options.ShowPartyFrame = value);
        changed |= DrawMatrixCheckbox("ShowAllianceFrame", options.ShowAllianceFrame, value => options.ShowAllianceFrame = value);
        changed |= DrawMatrixCheckbox("ShowWorldIcon", options.ShowWorldIcon, value => options.ShowWorldIcon = value);
        changed |= DrawMatrixCheckbox("ShowWorldText", options.ShowWorldText, value => options.ShowWorldText = value);
        changed |= DrawMatrixCheckbox("ShowCasterName", options.ShowCasterName, value => options.ShowCasterName = value);
        changed |= DrawMatrixCheckbox("ShowCastProgress", options.ShowCastProgress, value => options.ShowCastProgress = value);
        return changed;
    }

    private static bool DrawMatrixCheckbox
    (
        string       id,
        bool         value,
        Action<bool> setter
    )
    {
        ImGui.TableNextColumn();
        if (ImGui.TableGetColumnCount() == 1)
        {
            var key = id switch
            {
                "ShowPartyFrame" => "Party",
                "ShowAllianceFrame" => "Alliance",
                "ShowCasterName" => "CasterName",
                "ShowCastProgress" => "CastProgress",
                "raiseList" or "dispelList" => "List",
                _ => id
            };
            using var wrap = ImRaii.TextWrapPos(0f);
            ImGui.TextUnformatted(OmniLoc.Get($"Feature.RaiseDispelEnhancement.{key}"));
            OmniControls.SameLineOrWrap(OmniTheme.CheckboxSize());
        }
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() +
            MathF.Max(0f, (ImGui.GetContentRegionAvail().X - OmniTheme.CheckboxSize()) * 0.5f));
        if (!OmniControls.Checkbox($"##{id}", ref value))
        {
            return false;
        }
        setter(value);
        return true;
    }

    private static bool DrawColorEdit
    (
        uint         current,
        string       labelKey,
        string       id,
        Action<uint> setter
    )
    {
        var color = ImGui.ColorConvertU32ToFloat4(current);
        ImGui.AlignTextToFramePadding();
        using (ImRaii.TextWrapPos(0f))
            ImGui.TextUnformatted(OmniLoc.Get(labelKey));
        OmniControls.SameLineOrWrap(ImGui.GetFrameHeight(), OmniTheme.Scale(8f));
        if (OmniControls.ColorEdit($"##raiseDispel{id}", ref color))
            setter(ImGui.ColorConvertFloat4ToU32(color));
        return ImGui.IsItemDeactivatedAfterEdit();
    }

    private static bool DrawScaleSlider
    (
        float         current,
        string        labelKey,
        string        id,
        Action<float> setter
    )
    {
        var value = Math.Clamp(current <= 0f ? 1f : current, 0.3f, 3f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(OmniLoc.Get(labelKey));
        OmniControls.SameLineOrWrap(OmniControls.MeasureFloatInput(value, "%.2f").X, OmniTheme.Scale(8f));
        var changed = OmniControls.SliderFloat(
            $"##raiseDispel{id}",
            ref value,
            0.3f,
            3f,
            "%.2f",
            MathF.Max(1f, ImGui.GetContentRegionAvail().X));
        if (changed)
        {
            setter(value);
        }

        return ImGui.IsItemDeactivatedAfterEdit();
    }

    private void DrawOverlay()
    {
        if (states.Count == 0)
        {
            return;
        }

        if (!DalamudServices.ClientState.IsLoggedIn || GameState.IsInPVPArea)
        {
            Clear();
            return;
        }

        try
        {
            const ImGuiWindowFlags FLAGS =
                ImGuiWindowFlags.NoDecoration |
                ImGuiWindowFlags.NoSavedSettings |
                ImGuiWindowFlags.NoMove |
                ImGuiWindowFlags.NoMouseInputs |
                ImGuiWindowFlags.NoFocusOnAppearing |
                ImGuiWindowFlags.NoBackground |
                ImGuiWindowFlags.NoNav;
            ImGuiHelpers.ForceNextWindowMainViewport();
            ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
            ImGui.SetNextWindowPos(ImGui.GetMainViewport().Pos);
            ImGui.SetNextWindowSize(ImGui.GetMainViewport().Size);
            var windowOpen = ImGui.Begin("##omniRaiseDispelEnhancementOverlay", FLAGS);
            try
            {
                if (!windowOpen)
                {
                    return;
                }

                var drawList = ImGui.GetWindowDrawList();
                foreach (var pair in states)
                {
                    DrawActor(drawList, pair.Key, pair.Value);
                }
            }
            finally
            {
                ImGui.End();
            }
        }
        catch (Exception)
        {
        }
    }

    private void DrawActor
    (
        ImDrawListPtr drawList,
        ulong         actorKey,
        ActorState    state
    )
    {
        var drawRaise = config.GetRaiseOptions().Enabled && (state.HasRaisedStatus || state.Type == CastType.Raise);
        var drawDispel = config.GetDispelOptions().Enabled && (state.HasDispellableStatus || state.Type == CastType.Dispel);
        if (!drawRaise && !drawDispel)
        {
            return;
        }

        if (TryGetListColor(actorKey, state, out var listColor, out var listType))
        {
            DrawFrameMarker(drawList, actorKey, state, listColor, listType);
        }

        if (!actorObjects.TryGetValue(actorKey, out var actor))
        {
            return;
        }

        var gameObject = DalamudServices.ObjectTable[actor.Index];
        if (gameObject != null && gameObject.GameObjectID == actor.ObjectID &&
            DalamudServices.GameGUI.WorldToScreen(gameObject.Position, out var screenPosition))
        {
            DrawWorldMarker(drawList, screenPosition, state);
        }
    }

    private void DrawWorldMarker
    (
        ImDrawListPtr drawList,
        Vector2       screenPosition,
        ActorState    state
    )
    {
        var (type, text) = GetWorldText(state);
        if (type == CastType.None)
        {
            return;
        }

        var options = type == CastType.Raise ? config.GetRaiseOptions() : config.GetDispelOptions();
        var scale = Math.Clamp(config.IconScale <= 0f ? 1f : config.IconScale, 0.3f, 3f) * ImGui.GetIO().FontGlobalScale;
        var iconSize = new Vector2(40.5f, 54.3f) * scale;
        if (options.ShowWorldIcon)
        {
            var iconHandle = GetWorldIconHandle(type, state);
            if (iconHandle != nint.Zero)
            {
                var iconMin = new Vector2(screenPosition.X - iconSize.X / 2f, screenPosition.Y - iconSize.Y);
                drawList.AddImage(iconHandle, iconMin, iconMin + iconSize);
            }
        }

        if (!options.ShowWorldText)
        {
            return;
        }

        var textScale = Math.Clamp(config.WorldTextScale <= 0f ? 1f : config.WorldTextScale, 0.3f, 3f);
        var textSize = OmniTextMeasurements.Measure(text) * textScale;
        var padding = ImGui.GetStyle().FramePadding * textScale;
        var textMin = new Vector2(
            screenPosition.X - textSize.X / 2f - padding.X,
            screenPosition.Y);
        var textMax = textMin + textSize + padding * 2f;
        var backgroundColor = state.Caster == 0 && state.HasRaisedStatus
            ? state.RaisedByLocalPlayer
                ? config.SelfRaiseBackgroundColor
                : config.OtherRaiseBackgroundColor
            : ImGui.ColorConvertFloat4ToU32(new(0.15f, 0.13f, 0.23f, 0.96f));
        drawList.AddRectFilled(
            textMin,
            textMax,
            backgroundColor,
            6f * textScale);
        drawList.AddRect(
            textMin,
            textMax,
            type == CastType.Dispel ? config.DispelWorldColor : config.RaiseWorldColor,
            6f * textScale,
            ImDrawFlags.None,
            1.5f * textScale);
        DrawShadowedText(drawList, text, textMin + padding, textScale);
    }

    private void DrawFrameMarker
    (
        ImDrawListPtr drawList,
        ulong         actorKey,
        ActorState    state,
        uint          color,
        CastType      type
    )
    {
        var position = GetHudPosition(actorKey);
        if (position is null)
        {
            return;
        }

        var options = type == CastType.Raise ? config.GetRaiseOptions() : config.GetDispelOptions();
        var matchingCast = state.Type == type;
        var casterName = matchingCast && options.ShowCasterName ? GetCasterDisplayName(state) : string.Empty;
        var progress = matchingCast && options.ShowCastProgress ? state.Percentage : (byte)100;
        switch (position.Value.GroupNumber)
        {
            case 0 when options.ShowPartyFrame:
                DrawPartyRect(drawList, position.Value.MemberIndex, color, progress, casterName);
                break;
            case 1 when options.ShowAllianceFrame:
                DrawAllianceRect(drawList, "_AllianceList1", position.Value.MemberIndex, color, progress, casterName);
                break;
            case 2 when options.ShowAllianceFrame:
                DrawAllianceRect(drawList, "_AllianceList2", position.Value.MemberIndex, color, progress, casterName);
                break;
            default:
                if (position.Value.CrossWorld && options.ShowAllianceFrame)
                {
                    DrawCrossWorldAllianceRect(
                        drawList,
                        position.Value.GroupNumber,
                        position.Value.MemberIndex,
                        color,
                        progress,
                        casterName);
                }

                break;
        }
    }

    private static void DrawPartyRect
    (
        ImDrawListPtr drawList,
        int           index,
        uint          color,
        byte          progress,
        string        casterName
    )
    {
        var partyList = OmenTools.Interop.Game.Helpers.AddonHelper.GetByName<AddonPartyList>("_PartyList");
        if (index is < 0 or > 7 || partyList == null || !IsActuallyVisible(&partyList->AtkUnitBase))
        {
            return;
        }

        var member = partyList->PartyMembers[index];
        AtkResNode* node = null;
        if (member.TargetGlow != null)
        {
            node = (AtkResNode*)member.TargetGlow;
        }
        else if (member.PartyMemberComponent != null && member.PartyMemberComponent->OwnerNode != null)
        {
            node = &member.PartyMemberComponent->OwnerNode->AtkResNode;
        }

        if (node == null)
        {
            return;
        }

        var min = GetNodePosition(node) +
                  new Vector2(5f, 5f) * partyList->Scale +
                  ImGui.GetMainViewport().Pos;
        var size = new Vector2(node->Width, node->Height) * partyList->Scale -
                   new Vector2(8f, 10f) * partyList->Scale;
        DrawProgressRect(drawList, min, min + size, color, progress, 8f * partyList->Scale);
        DrawCasterName(drawList, min, size, casterName);
    }

    private static void DrawAllianceRect
    (
        ImDrawListPtr drawList,
        string        addonName,
        int           index,
        uint          color,
        byte          progress,
        string        casterName
    )
    {
        var allianceList = OmenTools.Interop.Game.Helpers.AddonHelper.GetByName<AddonAllianceListX>(addonName);
        if (index is < 0 or > 7 || allianceList == null || !IsActuallyVisible(&allianceList->AtkUnitBase))
        {
            return;
        }

        var member = allianceList->AllianceMembers[index];
        var node = member.ComponentBase != null ? member.ComponentBase->OwnerNode : null;
        if (node == null)
        {
            return;
        }

        var min = GetNodePosition(&node->AtkResNode) +
                  new Vector2(5f, 4f) * allianceList->Scale +
                  ImGui.GetMainViewport().Pos;
        var size = new Vector2(node->AtkResNode.Width, node->AtkResNode.Height) * allianceList->Scale -
                   new Vector2(8f, 8f) * allianceList->Scale;
        DrawProgressRect(drawList, min, min + size, color, progress, 6f * allianceList->Scale);
        DrawCasterName(drawList, min, size, casterName);
    }

    private static void DrawCrossWorldAllianceRect
    (
        ImDrawListPtr drawList,
        int           allianceIndex,
        int           memberIndex,
        uint          color,
        byte          progress,
        string        casterName
    )
    {
        var allianceList = OmenTools.Interop.Game.Helpers.AddonHelper.GetByName<AddonAlliance48>("Alliance48");
        if (allianceIndex is < 1 or > 5 ||
            memberIndex is < 0 or > 7 ||
            allianceList == null ||
            !IsActuallyVisible(&allianceList->AtkUnitBase))
        {
            return;
        }

        var member = allianceList->Alliances[allianceIndex - 1].Members[memberIndex];
        var node = member.AtkComponentBase != null ? member.AtkComponentBase->OwnerNode : null;
        if (node == null)
        {
            return;
        }

        var min = GetNodePosition(&node->AtkResNode) +
                  new Vector2(5f, 4f) * allianceList->Scale +
                  ImGui.GetMainViewport().Pos;
        var size = new Vector2(node->AtkResNode.Width, node->AtkResNode.Height) * allianceList->Scale -
                   new Vector2(8f, 8f) * allianceList->Scale;
        DrawProgressRect(drawList, min, min + size, color, progress, 6f * allianceList->Scale);
        DrawCasterName(drawList, min, size, casterName);
    }

    private static void DrawProgressRect
    (
        ImDrawListPtr drawList,
        Vector2       min,
        Vector2       max,
        uint          color,
        byte          progress,
        float         rounding
    )
    {
        progress = Math.Clamp(progress, (byte)0, (byte)100);
        if (progress >= 100)
        {
            drawList.AddRectFilled(min, max, color, rounding);
            drawList.AddRect(min, max, color | 0xFF000000, rounding, ImDrawFlags.None, 1.5f);
            return;
        }

        var splitX = min.X + (max.X - min.X) * progress / 100f;
        drawList.AddRectFilled(
            min,
            new Vector2(splitX, max.Y),
            color,
            rounding,
            ImDrawFlags.RoundCornersLeft);
        drawList.AddRectFilled(
            new Vector2(splitX, min.Y),
            max,
            ((color / 2) & 0xFF000000) | (color & 0x00FFFFFF),
            rounding,
            ImDrawFlags.RoundCornersRight);
        drawList.AddRect(min, max, color | 0xFF000000, rounding, ImDrawFlags.None, 1.5f);
    }

    private static void DrawCasterName
    (
        ImDrawListPtr drawList,
        Vector2       min,
        Vector2       size,
        string        text
    )
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var textSize = OmniTextMeasurements.Measure(text);
        var position = new Vector2(
            min.X + MathF.Max(2f, size.X - textSize.X - 6f),
            min.Y + (size.Y - textSize.Y) * 0.5f);
        DrawShadowedText(drawList, text, position, 1f);
    }

    private static void DrawShadowedText
    (
        ImDrawListPtr drawList,
        string        text,
        Vector2       position,
        float         scale
    )
    {
        var font = ImGui.GetFont();
        var fontSize = ImGui.GetFontSize() * MathF.Max(0.1f, scale);
        const float SHADOW_OFFSET = 1f;
        for (var x = -1; x <= 1; x++)
        {
            for (var y = -1; y <= 1; y++)
            {
                if (x == 0 && y == 0)
                {
                    continue;
                }

                drawList.AddText(
                    font,
                    fontSize,
                    position + new Vector2(x, y) * SHADOW_OFFSET,
                    0xBB000000,
                    text);
            }
        }

        drawList.AddText(font, fontSize, position, 0xFFFFFFFF, text);
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!DalamudServices.ClientState.IsLoggedIn || GameState.IsInPVPArea)
        {
            Clear();
            return;
        }

        try
        {
            if (config.DisplayRange == RaiseDispelDisplayRange.Partial &&
                !PartialDisplayJobs.Contains(DalamudServices.ObjectTable.LocalPlayer?.ClassJob.RowId ?? 0))
            {
                Clear();
                return;
            }
            ScanActors();
        }
        catch (Exception)
        {
        }
    }

    private void ScanActors()
    {
        states.Clear();
        names.Clear();
        actorObjects.Clear();

        var raiseEnabled = config.GetRaiseOptions().Enabled;
        var dispelEnabled = config.GetDispelOptions().Enabled;
        if (!raiseEnabled && !dispelEnabled)
            return;

        CombatCharacterSnapshot.Refresh();
        var localPlayerEntityID = DalamudServices.ObjectTable.LocalPlayer?.EntityID ?? 0;
        foreach (var player in CombatCharacterSnapshot.Players)
        {
            var actorKey = GetActorKey(player);
            names[actorKey]        = player.Name;
            actorObjects[actorKey] = (player.ObjectIndex, player.GameObjectID);

            if (player.IsDead)
            {
                if (raiseEnabled && TryGetRaiseStatus(player, out var raiseIconID, out var raiseSourceID))
                {
                    MarkRaised(
                        actorKey,
                        raiseIconID,
                        localPlayerEntityID != 0 && raiseSourceID == localPlayerEntityID);
                }
            }
            else
            {
                if (dispelEnabled && HasDispellableStatus(player))
                {
                    MarkDispellable(actorKey);
                }

                var castType = player.IsCasting ? GetCastType(player.CastActionType, player.CastActionID) : CastType.None;
                if (player.IsCasting &&
                    (castType == CastType.Raise && raiseEnabled || castType == CastType.Dispel && dispelEnabled))
                {
                    var targetKey = GetCastTargetKey(player);
                    if (targetKey != 0)
                    {
                        MarkCast(targetKey, actorKey, castType, GetCastPercentage(player));
                    }
                }
            }

            if (states.Count >= 96)
            {
                break;
            }
        }
    }

    private void MarkRaised
    (
        ulong actorKey,
        uint  iconID,
        bool  raisedByLocalPlayer
    )
    {
        var state = GetState(actorKey);
        states[actorKey] = state with
        {
            HasRaisedStatus = true,
            RaisedByLocalPlayer = raisedByLocalPlayer,
            RaiseIconID = iconID == 0 ? state.RaiseIconID : iconID
        };
    }

    private void MarkDispellable(ulong actorKey)
    {
        var state = GetState(actorKey);
        states[actorKey] = state with
        {
            HasDispellableStatus = true
        };
    }

    private void MarkCast
    (
        ulong    actorKey,
        ulong    casterKey,
        CastType type,
        byte     percentage
    )
    {
        var state = GetState(actorKey);
        states[actorKey] = state with
        {
            Caster = casterKey,
            Type = type,
            Percentage = percentage
        };
    }

    private ActorState GetState(ulong actorKey) =>
        states.TryGetValue(actorKey, out var state)
            ? state
            : new(0, CastType.None, false, false, false, 100, 0);

    private bool TryGetListColor
    (
        ulong        actorKey,
        ActorState   state,
        out uint     color,
        out CastType type
    )
    {
        var hud = GetHudPosition(actorKey);
        var isParty = hud?.GroupNumber == 0;
        var dispel = config.GetDispelOptions();
        var raise = config.GetRaiseOptions();
        if (config.ShowDispelOnList && (isParty ? dispel.ShowPartyFrame : dispel.ShowAllianceFrame) && (state.HasDispellableStatus || state.Type == CastType.Dispel))
        {
            type  = CastType.Dispel;
            color = config.DispelListColor;
            return true;
        }

        if (config.ShowRaiseOnList && (isParty ? raise.ShowPartyFrame : raise.ShowAllianceFrame) && (state.HasRaisedStatus || state.Type == CastType.Raise))
        {
            type  = CastType.Raise;
            color = config.RaiseListColor;
            return true;
        }

        type  = CastType.None;
        color = 0;
        return false;
    }

    private ImTextureID GetWorldIconHandle
    (
        CastType   type,
        ActorState state
    )
    {
        var iconID = type == CastType.Dispel
            ? DISPEL_ICON_ID
            : state.RaiseIconID != 0 ? state.RaiseIconID : defaultRaiseIconID;
        if (iconID == 0)
        {
            return default;
        }

        ISharedImmediateTexture? texture;
        if (iconID == DISPEL_ICON_ID)
        {
            texture = dispelIcon;
        }
        else if (!statusIconTextures.TryGetValue(iconID, out texture))
        {
            texture                    = DalamudServices.TextureProvider.GetFromGameIcon(new GameIconLookup(iconID));
            statusIconTextures[iconID] = texture;
        }

        return texture?.GetWrapOrDefault()?.Handle ?? default;
    }

    private (CastType Type, string Text) GetWorldText(ActorState state)
    {
        var options = state.Type == CastType.Raise ? config.GetRaiseOptions() : config.GetDispelOptions();
        var casterName = options.ShowCasterName ? GetCasterDisplayName(state) : string.Empty;
        if (state.Caster != 0)
        {
            if (state.Type == CastType.Raise && (config.GetRaiseOptions().ShowWorldIcon || config.GetRaiseOptions().ShowWorldText))
            {
                return (
                    CastType.Raise,
                    string.IsNullOrWhiteSpace(casterName)
                        ? OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.CastingRaise")
                        : string.Format(
                            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.CastingRaiseWithCaster"),
                            casterName));
            }

            if (state.Type == CastType.Dispel && (config.GetDispelOptions().ShowWorldIcon || config.GetDispelOptions().ShowWorldText))
            {
                return (
                    CastType.Dispel,
                    string.IsNullOrWhiteSpace(casterName)
                        ? OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.CastingDispel")
                        : string.Format(
                            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.CastingDispelWithCaster"),
                            casterName));
            }
        }

        if (state.HasDispellableStatus && (config.GetDispelOptions().ShowWorldIcon || config.GetDispelOptions().ShowWorldText))
        {
            return (CastType.Dispel, OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.NeedDispel"));
        }

        if (state.HasRaisedStatus && (config.GetRaiseOptions().ShowWorldIcon || config.GetRaiseOptions().ShowWorldText))
        {
            return (CastType.Raise, OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.Raised"));
        }

        return (CastType.None, string.Empty);
    }

    private string GetCasterDisplayName(ActorState state) =>
        state.Caster != 0 && names.TryGetValue(state.Caster, out var name) ? name : string.Empty;

    private PartyListPosition? GetHudPosition(ulong actorKey)
    {
        var infoProxy = InfoProxyCrossRealm.Instance();
        var groupManager = GroupManager.Instance();
        var agentHud = AgentHUD.Instance();
        if (infoProxy == null || groupManager == null || agentHud == null)
        {
            return null;
        }

        if (groupManager->MainGroup.MemberCount > 0)
        {
            for (var index = 0; index < 8; index++)
            {
                var member = agentHud->PartyMembers[index];
                if (actorKey == member.ContentId || actorKey == member.EntityId)
                {
                    return new(false, 0, index);
                }
            }

            for (var index = 0; index < 40; index++)
            {
                if (actorKey == agentHud->RaidMemberIds[index])
                {
                    return new(false, index / 8 + 1, index % 8);
                }
            }
        }
        else if (infoProxy->IsCrossRealm)
        {
            var member = InfoProxyCrossRealm.GetMemberByContentId(actorKey);
            if (member == null)
            {
                member = InfoProxyCrossRealm.GetMemberByEntityId((uint)actorKey);
            }

            if (member == null)
            {
                return null;
            }

            return new(
                !infoProxy->IsInAllianceRaid,
                member->GroupIndex,
                member->MemberIndex);
        }

        return null;
    }

    private bool TryGetRaiseStatus
    (
        IBattleChara player,
        out uint     iconID,
        out uint     sourceID
    )
    {
        iconID   = 0;
        sourceID = 0;
        foreach (var status in player.StatusList)
        {
            if (status.StatusID is not (RAISE_STATUS_ID or 1140) ||
                !TryGetStatusMetadata(status.StatusID, out var metadata))
            {
                continue;
            }

            iconID   = metadata.IconID;
            sourceID = status.SourceID;
            return true;
        }

        return false;
    }

    private bool HasDispellableStatus(IBattleChara player)
    {
        foreach (var status in player.StatusList)
        {
            if (status.StatusID == 0 || !TryGetStatusMetadata(status.StatusID, out var metadata))
            {
                continue;
            }

            if (metadata.CanDispel)
            {
                return true;
            }
        }

        return false;
    }

    private bool TryGetStatusMetadata(uint statusID, out (bool CanDispel, uint IconID) metadata)
    {
        if (statusMetadata.TryGetValue(statusID, out metadata))
            return true;
        if (!LuminaGetter.TryGetRow<LuminaStatus>(statusID, out var row))
            return false;

        metadata = (row.CanDispel && !row.Name.IsEmpty, row.Icon);
        statusMetadata.Add(statusID, metadata);
        return true;
    }

    private static CastType GetCastType(ActionType actionType, uint actionID) =>
        actionType != ActionType.Action
            ? CastType.None
            : actionID switch
            {
                173 or 125 or 3603 or 18317 or 208 or 4247 or 4248 or 24859 or 7523 or 22345 or 20730 or 12996 or 24287 or 41634 => CastType.Raise,
                7568 or 3561 or 18318 => CastType.Dispel,
                _ => CastType.None
            };

    private static ulong GetCastTargetKey(IBattleChara player)
    {
        if (player.CastTargetObjectID == 0 ||
            CombatCharacterSnapshot.Find(player.CastTargetObjectID, 0) is not IPlayerCharacter target)
        {
            return 0;
        }

        return GetActorKey(target);
    }

    private static byte GetCastPercentage(IBattleChara player)
    {
        if (player.TotalCastTime <= 0f)
        {
            return 100;
        }

        return (byte)Math.Clamp(
            (int)MathF.Round(player.CurrentCastTime * 100f / player.TotalCastTime),
            0,
            100);
    }

    private static ulong GetActorKey(IBattleChara player)
    {
        var localPlayer = DalamudServices.ObjectTable.LocalPlayer;
        var contentID = DalamudServices.PlayerState.ContentId;
        if (contentID != 0 && localPlayer != null && player.EntityID == localPlayer.EntityID)
        {
            return contentID;
        }

        return player.EntityID != 0 ? player.EntityID : player.GameObjectID;
    }

    private static Vector2 GetNodePosition(AtkResNode* node)
    {
        var position = new Vector2(node->X, node->Y);
        var parent = node->ParentNode;
        while (parent != null)
        {
            position *= new Vector2(parent->ScaleX, parent->ScaleY);
            position += new Vector2(parent->X, parent->Y);
            parent = parent->ParentNode;
        }

        return position;
    }

    private static bool IsActuallyVisible(AtkUnitBase* addon) =>
        addon != null &&
        addon->IsVisible &&
        addon->RootNode != null &&
        addon->RootNode->IsVisible() &&
        (addon->VisibilityFlags & 5) == 0;

    private void Clear()
    {
        states.Clear();
        names.Clear();
        actorObjects.Clear();
    }

    private enum CastType : byte
    {
        None,
        Raise,
        Dispel
    }

    private readonly record struct ActorState
    (
        ulong    Caster,
        CastType Type,
        bool     HasRaisedStatus,
        bool     RaisedByLocalPlayer,
        bool     HasDispellableStatus,
        byte     Percentage,
        uint     RaiseIconID
    );

    private readonly struct PartyListPosition
    (
        bool crossWorld,
        int  groupNumber,
        int  memberIndex
    )
    {
        public bool CrossWorld { get; } = crossWorld;

        public int GroupNumber { get; } = groupNumber;

        public int MemberIndex { get; } = memberIndex;
    }

    #region 常量

    private const uint RAISE_STATUS_ID = 148;

    private const uint DISPEL_ICON_ID = 215530;

    #endregion
}
