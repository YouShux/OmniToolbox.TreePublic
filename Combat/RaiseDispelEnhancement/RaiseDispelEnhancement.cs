using System.Collections.Frozen;
using Dalamud.Hooking;
using OmniToolbox.UI.Widgets;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Game;
using OmniToolbox.UI.Theme;
using LuminaAction = Lumina.Excel.Sheets.Action;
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
            ["Feature.RaiseDispelEnhancement.CastingLimitBreak"] = "Feature.RaiseDispelEnhancement.CastingLimitBreak",
            ["Feature.RaiseDispelEnhancement.CastingLimitBreakWithCaster"] = "Feature.RaiseDispelEnhancement.CastingLimitBreakWithCaster",
            ["Feature.RaiseDispelEnhancement.CastingRaise"] = "Feature.RaiseDispelEnhancement.CastingRaise",
            ["Feature.RaiseDispelEnhancement.CastingRaiseWithCaster"] = "Feature.RaiseDispelEnhancement.CastingRaiseWithCaster",
            ["Feature.RaiseDispelEnhancement.Dispel"] = "Feature.RaiseDispelEnhancement.Dispel",
            ["Feature.RaiseDispelEnhancement.DispelListColor"] = "Feature.RaiseDispelEnhancement.DispelListColor",
            ["Feature.RaiseDispelEnhancement.DisplayRange"] = "Feature.RaiseDispelEnhancement.DisplayRange",
            ["Feature.RaiseDispelEnhancement.DisplayRange.All"] = "Feature.RaiseDispelEnhancement.DisplayRange.All",
            ["Feature.RaiseDispelEnhancement.DisplayRange.Partial"] = "Feature.RaiseDispelEnhancement.DisplayRange.Partial",
            ["Feature.RaiseDispelEnhancement.DisplayRangeHelp"] = "Feature.RaiseDispelEnhancement.DisplayRangeHelp",
            ["Feature.RaiseDispelEnhancement.IconScale"] = "Feature.RaiseDispelEnhancement.IconScale",
            ["Feature.RaiseDispelEnhancement.LimitBreak"] = "Feature.RaiseDispelEnhancement.LimitBreak",
            ["Feature.RaiseDispelEnhancement.LimitBreakListColor"] = "Feature.RaiseDispelEnhancement.LimitBreakListColor",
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
    private static readonly string[]                                  DisplayColumns     =
        ["Party", "Alliance", "ShowWorldIcon", "ShowWorldText", "CasterName", "CastProgress", "List"];
    private readonly Dictionary<ulong, ActorState>                    states             = [];
    private readonly Dictionary<ulong, string>                        names              = [];
    private readonly Dictionary<ulong, (int Index, ulong ObjectID)>   actorObjects       = [];
    private readonly Dictionary<ulong, WorldAnchorState>              worldAnchors       = [];
    private readonly Dictionary<uint, long>                           activeLimitBreaks  = [];
    private readonly Dictionary<uint, byte>                           actionCategories   = [];
    private readonly Dictionary<uint, ISharedImmediateTexture>        statusIconTextures = [];
    private readonly Dictionary<uint, (bool CanDispel, uint IconID)>  statusMetadata     = [];
    private ISharedImmediateTexture?                                  dispelIcon;
    private ISharedImmediateTexture?                                  limitBreakIcon;
    private uint                                                      defaultRaiseIconID;

    private Hook<ActionEffectHandler.Delegates.Receive>? ReceiveHook;

    protected override void OnStart(FeatureLifetime activation)
    {
        dispelIcon         ??= DalamudServices.TextureProvider.GetFromGameIcon(new GameIconLookup(DISPEL_ICON_ID));
        limitBreakIcon     ??= DalamudServices.TextureProvider.GetFromGameIcon(new GameIconLookup(LIMIT_BREAK_ICON_ID));
        defaultRaiseIconID =   LuminaGetter.TryGetRow<LuminaStatus>(RAISE_STATUS_ID, out var status) ? status.Icon : 0;
        var lifetime = Activation;
        lifetime.Add(() =>
        {
            Clear();
            statusMetadata.Clear();
            actionCategories.Clear();
            CombatCharacterSnapshot.Clear();
        });
        ReceiveHook = DalamudServices.Hook.HookFromAddress<ActionEffectHandler.Delegates.Receive>(
            ActionEffectHandler.MemberFunctionPointers.Receive,
            ReceiveDetour);
        lifetime.Add(() =>
        {
            ReceiveHook.Dispose();
            ReceiveHook = null;
        });
        lifetime.OnStopping(() => ReceiveHook?.Disable());
        ReceiveHook.Enable();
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
        var kindWidth = MathF.Max(
            OmniTheme.Scale(78f),
            MathF.Ceiling(MathF.Max(
                OmniTextMeasurements.Measure(OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.Raise")).X,
                MathF.Max(
                    OmniTextMeasurements.Measure(OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.Dispel")).X,
                    OmniTextMeasurements.Measure(OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.LimitBreak")).X)) +
                OmniTheme.Scale(12f)));
        var detailLayout = ImGui.GetContentRegionAvail().X <
                           kindWidth + (matrixWidth + ImGui.GetStyle().CellPadding.X * 2f) * DisplayColumns.Length;
        using (var table = ImRaii.Table("##raiseDispelMatrix", detailLayout ? 1 : 8,
                   ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchSame,
                   new Vector2(ImGui.GetContentRegionAvail().X, 0f)))
        {
            if (table)
            {
                ImGui.TableSetupColumn("##kind", detailLayout ? ImGuiTableColumnFlags.WidthStretch : ImGuiTableColumnFlags.WidthFixed, kindWidth);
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
                changed |= DrawReminderRow("LimitBreak", config.GetLimitBreakOptions());
                changed |= DrawMatrixCheckbox("limitBreakList", config.ShowLimitBreakOnList, value => config.ShowLimitBreakOnList = value);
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
        ReadOnlySpan<string> colorLabels =
        [
            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.RaiseListColor"),
            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.DispelListColor"),
            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.LimitBreakListColor"),
            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.SelfRaiseWorldColor"),
            OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.OtherRaiseWorldColor")
        ];
        var colorSize = new Vector2(ImGui.GetFrameHeight());
        Span<Vector2> colorGroups = stackalloc Vector2[colorLabels.Length];
        for (var index = 0; index < colorLabels.Length; index++)
            colorGroups[index] = OmniControls.MeasureGroup([OmniTextMeasurements.Measure(colorLabels[index]), colorSize], OmniTheme.Scale(8f));
        using (var table = OmniControls.SettingsTable("##raiseDispelColors", colorGroups, colorLabels, columnsPerRow: 3))
        {
            if (table)
            {
                ImGui.TableNextColumn();
                changed |= DrawColorEdit(config.RaiseListColor, "Feature.RaiseDispelEnhancement.RaiseListColor", "RaiseListColor",
                    value => config.RaiseListColor = value);
                ImGui.TableNextColumn();
                changed |= DrawColorEdit(config.DispelListColor, "Feature.RaiseDispelEnhancement.DispelListColor", "DispelListColor",
                    value => config.DispelListColor = value);
                ImGui.TableNextColumn();
                changed |= DrawColorEdit(config.LimitBreakListColor, "Feature.RaiseDispelEnhancement.LimitBreakListColor", "LimitBreakListColor",
                    value => config.LimitBreakListColor = value);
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
                "raiseList" or "dispelList" or "limitBreakList" => "List",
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
            worldAnchors.Clear();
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

                var currentFrame = ImGui.GetFrameCount();
                var drawList = ImGui.GetWindowDrawList();
                foreach (var pair in states)
                {
                    DrawActor(drawList, pair.Key, pair.Value, currentFrame);
                }

                if (worldAnchors.Count > 0)
                {
                    PruneStaleWorldAnchors(currentFrame);
                }
            }
            finally
            {
                ImGui.End();
            }
        }
        catch (Exception catchEx)
        {
            DalamudServices.PluginLog.Debug(catchEx, "Ignored exception.");
        }
    }

    private void DrawActor
    (
        ImDrawListPtr drawList,
        ulong         actorKey,
        ActorState    state,
        int           currentFrame
    )
    {
        var drawRaise = config.GetRaiseOptions().Enabled && (state.HasRaisedStatus || state.Type == CastType.Raise);
        var drawDispel = config.GetDispelOptions().Enabled && (state.HasDispellableStatus || state.Type == CastType.Dispel);
        var drawLimitBreak = config.GetLimitBreakOptions().Enabled && state.IsUsingLimitBreak;
        if (!drawRaise && !drawDispel && !drawLimitBreak)
        {
            return;
        }

        if (TryGetListColor(actorKey, state, out var listColor, out var listType, out var hudPosition))
        {
            DrawFrameMarker(drawList, actorKey, state, listColor, listType, hudPosition);
        }

        if (!actorObjects.TryGetValue(actorKey, out var actor))
        {
            return;
        }

        var gameObject = DalamudServices.ObjectTable[actor.Index];
        if (gameObject != null && gameObject.GameObjectID == actor.ObjectID &&
            DalamudServices.GameGUI.WorldToScreen(gameObject.Position, out var screenPosition) &&
            float.IsFinite(screenPosition.X) && float.IsFinite(screenPosition.Y))
        {
            DrawWorldMarker(drawList, actorKey, screenPosition, state, currentFrame);
        }
    }

    private void DrawWorldMarker
    (
        ImDrawListPtr drawList,
        ulong         actorKey,
        Vector2       screenPosition,
        ActorState    state,
        int           currentFrame
    )
    {
        var (type, text) = GetWorldText(actorKey, state);
        if (type == CastType.None)
        {
            return;
        }

        var anchor = StabilizeWorldAnchor(actorKey, screenPosition, currentFrame);
        var options = GetDisplayOptions(type);
        var scale = Math.Clamp(config.IconScale <= 0f ? 1f : config.IconScale, 0.3f, 3f) * ImGui.GetIO().FontGlobalScale;
        var rawIconSize = (type == CastType.LimitBreak ? new Vector2(48f, 48f) : new Vector2(40.5f, 54.3f)) * scale;
        var iconSize = new Vector2(MathF.Max(2f, MathF.Round(rawIconSize.X * 0.5f) * 2f), MathF.Max(2f, MathF.Round(rawIconSize.Y)));
        if (options.ShowWorldIcon)
        {
            var iconHandle = GetWorldIconHandle(type, state);
            if (iconHandle != nint.Zero)
            {
                var bottomGap = type == CastType.LimitBreak ? MathF.Round(3f * scale) : 0f;
                var iconMin = new Vector2(anchor.X - iconSize.X * 0.5f, anchor.Y - iconSize.Y - bottomGap);
                drawList.AddImage(iconHandle, iconMin, iconMin + iconSize);
            }
        }

        if (!options.ShowWorldText)
        {
            return;
        }

        var textScale = Math.Clamp(config.WorldTextScale <= 0f ? 1f : config.WorldTextScale, 0.3f, 3f);
        var font = ImGui.GetFont();
        var fontSize = MathF.Max(1f, MathF.Round(ImGui.GetFontSize() * textScale));
        var measuredTextSize = OmniTextMeasurements.MeasureAtSize(text, font, fontSize);
        var textWidth = MathF.Ceiling(measuredTextSize.X);
        var textHeight = MathF.Ceiling(measuredTextSize.Y);
        var rawPadding = ImGui.GetStyle().FramePadding * textScale;
        var padX = MathF.Round(rawPadding.X);
        var padY = MathF.Round(rawPadding.Y);
        var halfBoxWidth = MathF.Ceiling((textWidth + padX * 2f) * 0.5f);
        var textMin = new Vector2(anchor.X - halfBoxWidth, anchor.Y);
        var textMax = new Vector2(anchor.X + halfBoxWidth, anchor.Y + textHeight + padY * 2f);
        var textPosition = new Vector2(textMin.X + MathF.Floor((halfBoxWidth * 2f - textWidth) * 0.5f), textMin.Y + padY);
        var backgroundColor = type == CastType.Raise && state.Caster == 0 && state.HasRaisedStatus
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
        DrawShadowedText(drawList, font, fontSize, text, textPosition);
    }

    private Vector2 StabilizeWorldAnchor
    (
        ulong   actorKey,
        Vector2 rawPosition,
        int     currentFrame
    )
    {
        if (!worldAnchors.TryGetValue(actorKey, out var previous) || previous.LastFrame != currentFrame - 1)
        {
            var initial = new Vector2(MathF.Round(rawPosition.X), MathF.Round(rawPosition.Y));
            worldAnchors[actorKey] = new(rawPosition, initial, currentFrame);
            return initial;
        }

        var distance = Vector2.Distance(previous.Smoothed, rawPosition);
        Vector2 smoothed;
        if (distance > OmniTheme.Scale(180f))
        {
            smoothed = rawPosition;
        }
        else
        {
            var deltaTime = ImGui.GetIO().DeltaTime;
            if (deltaTime <= 0f)
            {
                deltaTime = 1f / 60f;
            }

            // 极限技镜头震屏与静止浮点噪声用 45ms 低通加 0.75px 迟滞锁死像素，主动转视角时平滑收紧时间常数消除拖影。
            var blend = Math.Clamp((distance - 3f) / 21f, 0f, 1f);
            var tau = 0.045f + (0.008f - 0.045f) * blend;
            var alpha = Math.Clamp(1f - MathF.Exp(-deltaTime / tau), 0.05f, 1f);
            smoothed = Vector2.Lerp(previous.Smoothed, rawPosition, alpha);
        }

        var snapped = new Vector2(
            SnapPixelWithHysteresis(smoothed.X, previous.Snapped.X),
            SnapPixelWithHysteresis(smoothed.Y, previous.Snapped.Y));
        worldAnchors[actorKey] = new(smoothed, snapped, currentFrame);
        return snapped;
    }

    private void PruneStaleWorldAnchors(int currentFrame)
    {
        Span<ulong> stale = stackalloc ulong[16];
        var staleCount = 0;
        foreach (var pair in worldAnchors)
        {
            if (pair.Value.LastFrame == currentFrame)
            {
                continue;
            }

            stale[staleCount++] = pair.Key;
            if (staleCount == stale.Length)
            {
                break;
            }
        }

        for (var index = 0; index < staleCount; index++)
        {
            worldAnchors.Remove(stale[index]);
        }
    }

    private static float SnapPixelWithHysteresis
    (
        float value,
        float previousPixel
    ) =>
        MathF.Abs(value - previousPixel) <= 0.75f ? previousPixel : MathF.Round(value);

    private void DrawFrameMarker
    (
        ImDrawListPtr     drawList,
        ulong             actorKey,
        ActorState        state,
        uint              color,
        CastType          type,
        PartyListPosition position
    )
    {
        var options = GetDisplayOptions(type);
        var casterName = type switch
        {
            CastType.LimitBreak => options.ShowCasterName ? GetActorDisplayName(actorKey) : string.Empty,
            _ => state.Type == type && options.ShowCasterName ? GetCasterDisplayName(state) : string.Empty
        };
        var progress = type switch
        {
            CastType.LimitBreak => options.ShowCastProgress ? state.LimitBreakPercentage : (byte)100,
            _ => state.Type == type && options.ShowCastProgress ? state.Percentage : (byte)100
        };
        switch (position.GroupNumber)
        {
            case 0 when options.ShowPartyFrame:
                DrawPartyRect(drawList, position.MemberIndex, color, progress, casterName);
                break;
            case 1 when options.ShowAllianceFrame:
                DrawAllianceRect(drawList, "_AllianceList1", position.MemberIndex, color, progress, casterName);
                break;
            case 2 when options.ShowAllianceFrame:
                DrawAllianceRect(drawList, "_AllianceList2", position.MemberIndex, color, progress, casterName);
                break;
            default:
                if (position.CrossWorld && options.ShowAllianceFrame)
                {
                    DrawCrossWorldAllianceRect(
                        drawList,
                        position.GroupNumber,
                        position.MemberIndex,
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
        if (!PartyListHelper.IsVisiblePartySlot(partyList, index))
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
        if (!PartyListHelper.IsVisibleAllianceSlot(allianceList, index))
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
        if (!PartyListHelper.IsVisibleCrossWorldAllianceSlot(allianceList, allianceIndex, memberIndex))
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
            MathF.Round(min.X + MathF.Max(2f, size.X - textSize.X - 6f)),
            MathF.Round(min.Y + (size.Y - textSize.Y) * 0.5f));
        DrawShadowedText(drawList, ImGui.GetFont(), ImGui.GetFontSize(), text, position);
    }

    private static void DrawShadowedText
    (
        ImDrawListPtr drawList,
        ImFontPtr     font,
        float         fontSize,
        string        text,
        Vector2       position
    )
    {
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

    private void ReceiveDetour
    (
        uint                               casterEntityID,
        Character*                         caster,
        Vector3*                           targetPosition,
        ActionEffectHandler.Header*        header,
        ActionEffectHandler.TargetEffects* effects,
        GameObjectId*                      targetEntityIDs
    )
    {
        try
        {
            if (casterEntityID is not (0 or INVALID_ENTITY_ID) &&
                header != null &&
                (ActionType)header->ActionType == ActionType.Action &&
                caster != null &&
                (caster->ObjectKind == ObjectKind.Pc ||
                 caster->ObjectKind == ObjectKind.BattleNpc && caster->BattleNpcSubKind == BattleNpcSubKind.NpcPartyMember))
            {
                var category = GetActionCategory(header->ActionId);
                if (category == LIMIT_BREAK_ACTION_CATEGORY)
                {
                    if (config.GetLimitBreakOptions().Enabled)
                    {
                        activeLimitBreaks[casterEntityID] =
                            Environment.TickCount64 + GetLimitBreakLockDurationMilliseconds(header->ActionId);
                    }
                }
                else if (activeLimitBreaks.Count > 0 && category is >= 2 and <= 4)
                {
                    activeLimitBreaks.Remove(casterEntityID);
                }
            }
        }
        catch (Exception catchEx)
        {
            DalamudServices.PluginLog.Debug(catchEx, "Ignored exception.");
        }

        ReceiveHook!.Original(casterEntityID, caster, targetPosition, header, effects, targetEntityIDs);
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
            ScanActors();
        }
        catch (Exception catchEx)
        {
            DalamudServices.PluginLog.Debug(catchEx, "Ignored exception.");
        }
    }

    private void ScanActors()
    {
        states.Clear();
        names.Clear();
        actorObjects.Clear();

        var localPlayer = DalamudServices.ObjectTable.LocalPlayer;
        var allowRaiseDispel = config.DisplayRange == RaiseDispelDisplayRange.All ||
                               PartialDisplayJobs.Contains(localPlayer?.ClassJob.RowId ?? 0);
        var raiseEnabled = allowRaiseDispel && config.GetRaiseOptions().Enabled;
        var dispelEnabled = allowRaiseDispel && config.GetDispelOptions().Enabled;
        var limitBreakEnabled = config.GetLimitBreakOptions().Enabled;
        if (!raiseEnabled && !dispelEnabled && !limitBreakEnabled)
        {
            activeLimitBreaks.Clear();
            return;
        }

        var now = Environment.TickCount64;
        if (!limitBreakEnabled)
        {
            activeLimitBreaks.Clear();
        }
        else if (activeLimitBreaks.Count > 0)
        {
            PruneExpiredLimitBreaks(now);
        }

        CombatCharacterSnapshot.Refresh();
        var localPlayerEntityID = localPlayer?.EntityID ?? 0;
        var localPlayerKey = localPlayer != null ? GetActorKey(localPlayer) : 0;
        foreach (var player in CombatCharacterSnapshot.Players)
        {
            ScanCharacter(player, localPlayerEntityID, localPlayerKey, raiseEnabled, dispelEnabled, limitBreakEnabled, now);
            if (states.Count >= 96)
            {
                return;
            }
        }

        var groupManager = GroupManager.Instance();
        var infoProxy = InfoProxyCrossRealm.Instance();
        var agentHud = AgentHUD.Instance();
        if (groupManager == null || infoProxy == null || agentHud == null ||
            groupManager->MainGroup.MemberCount > 0 || infoProxy->IsCrossRealm || agentHud->PartyMemberCount <= 0)
        {
            return;
        }

        var count = Math.Min((int)agentHud->PartyMemberCount, 8);
        for (var index = 0; index < count; index++)
        {
            var member = agentHud->PartyMembers[index];
            if (member.EntityId is 0 or INVALID_ENTITY_ID || member.EntityId == localPlayerEntityID ||
                CombatCharacterSnapshot.Find(0, member.EntityId) is not IBattleChara npcAlly ||
                npcAlly is IPlayerCharacter)
            {
                continue;
            }

            ScanCharacter(npcAlly, localPlayerEntityID, localPlayerKey, raiseEnabled, dispelEnabled, limitBreakEnabled, now);
            if (states.Count >= 96)
            {
                break;
            }
        }
    }

    private void ScanCharacter
    (
        IBattleChara character,
        uint         localPlayerEntityID,
        ulong        localPlayerKey,
        bool         raiseEnabled,
        bool         dispelEnabled,
        bool         limitBreakEnabled,
        long         now
    )
    {
        var actorKey = GetActorKey(character);
        names[actorKey]        = character.Name;
        actorObjects[actorKey] = (character.ObjectIndex, character.GameObjectID);

        if (character.IsDead)
        {
            if (character.EntityID != 0 && activeLimitBreaks.Count > 0)
            {
                activeLimitBreaks.Remove(character.EntityID);
            }

            if (raiseEnabled && TryGetRaiseStatus(character, out var raiseIconID, out var raiseSourceID))
            {
                MarkRaised(
                    actorKey,
                    raiseIconID,
                    localPlayerEntityID != 0 && raiseSourceID == localPlayerEntityID);
            }

            return;
        }

        if (dispelEnabled && HasDispellableStatus(character))
        {
            MarkDispellable(actorKey);
        }

        var castType = character.IsCasting ? GetCastType(character.CastActionType, character.CastActionID) : CastType.None;
        if (character.IsCasting)
        {
            if (castType == CastType.LimitBreak)
            {
                if (limitBreakEnabled && IsLimitBreakEligibleActor(actorKey, localPlayerKey))
                {
                    var percentage = GetCastPercentage(character);
                    MarkLimitBreak(actorKey, percentage);
                    if (character.EntityID != 0 && percentage >= 85)
                    {
                        var graceExpire = now + 400;
                        if (!activeLimitBreaks.TryGetValue(character.EntityID, out var currentExpire) || currentExpire < graceExpire)
                        {
                            activeLimitBreaks[character.EntityID] = graceExpire;
                        }
                    }
                }

                return;
            }

            if (character.EntityID != 0 && activeLimitBreaks.Count > 0)
            {
                activeLimitBreaks.Remove(character.EntityID);
            }

            if (castType == CastType.Raise && raiseEnabled || castType == CastType.Dispel && dispelEnabled)
            {
                var targetKey = GetCastTargetKey(character);
                if (targetKey != 0)
                {
                    MarkCast(targetKey, actorKey, castType, GetCastPercentage(character));
                }
            }
        }
        else if (limitBreakEnabled && character.EntityID != 0 &&
                 activeLimitBreaks.TryGetValue(character.EntityID, out var expireTick))
        {
            if (expireTick > now)
            {
                if (IsLimitBreakEligibleActor(actorKey, localPlayerKey))
                {
                    MarkLimitBreak(actorKey, 100);
                }
            }
            else
            {
                activeLimitBreaks.Remove(character.EntityID);
            }
        }
    }

    private void PruneExpiredLimitBreaks(long now)
    {
        Span<uint> expired = stackalloc uint[16];
        var expiredCount = 0;
        foreach (var pair in activeLimitBreaks)
        {
            if (pair.Value > now)
            {
                continue;
            }

            expired[expiredCount++] = pair.Key;
            if (expiredCount == expired.Length)
            {
                break;
            }
        }

        for (var index = 0; index < expiredCount; index++)
        {
            activeLimitBreaks.Remove(expired[index]);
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

    private void MarkLimitBreak
    (
        ulong actorKey,
        byte  percentage
    )
    {
        var state = GetState(actorKey);
        states[actorKey] = state with
        {
            IsUsingLimitBreak = true,
            LimitBreakPercentage = percentage
        };
    }

    private ActorState GetState(ulong actorKey) =>
        states.TryGetValue(actorKey, out var state)
            ? state
            : new(0, CastType.None, false, false, false, false, 100, 100, 0);

    private RaiseDispelDisplayOptions GetDisplayOptions(CastType type) =>
        type switch
        {
            CastType.LimitBreak => config.GetLimitBreakOptions(),
            CastType.Dispel => config.GetDispelOptions(),
            _ => config.GetRaiseOptions()
        };

    private bool IsLimitBreakEligibleActor
    (
        ulong actorKey,
        ulong localPlayerKey
    ) =>
        actorKey != 0 && (actorKey == localPlayerKey || GetHudPosition(actorKey) is not null);

    private bool TryGetListColor
    (
        ulong                 actorKey,
        ActorState            state,
        out uint              color,
        out CastType          type,
        out PartyListPosition hudPosition
    )
    {
        if (GetHudPosition(actorKey) is not { } hud)
        {
            hudPosition = default;
            type        = CastType.None;
            color       = 0;
            return false;
        }

        hudPosition = hud;
        var isParty = hud.GroupNumber == 0;
        var limitBreak = config.GetLimitBreakOptions();
        if (config.ShowLimitBreakOnList &&
            (isParty ? limitBreak.ShowPartyFrame : limitBreak.ShowAllianceFrame) &&
            state.IsUsingLimitBreak)
        {
            type  = CastType.LimitBreak;
            color = config.LimitBreakListColor;
            return true;
        }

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
        if (type == CastType.LimitBreak)
        {
            return limitBreakIcon?.GetWrapOrDefault()?.Handle ?? default;
        }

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

    private (CastType Type, string Text) GetWorldText
    (
        ulong      actorKey,
        ActorState state
    )
    {
        var limitBreakOptions = config.GetLimitBreakOptions();
        if (state.IsUsingLimitBreak && (limitBreakOptions.ShowWorldIcon || limitBreakOptions.ShowWorldText))
        {
            var lbCasterName = limitBreakOptions.ShowCasterName ? GetActorDisplayName(actorKey) : string.Empty;
            return (
                CastType.LimitBreak,
                string.IsNullOrWhiteSpace(lbCasterName)
                    ? OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.CastingLimitBreak")
                    : string.Format(
                        OmniLoc.Get(this, "Feature.RaiseDispelEnhancement.CastingLimitBreakWithCaster"),
                        lbCasterName));
        }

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

    private string GetActorDisplayName(ulong actorKey) =>
        actorKey != 0 && names.TryGetValue(actorKey, out var name) ? name : string.Empty;

    private string GetCasterDisplayName(ActorState state) =>
        GetActorDisplayName(state.Caster);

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
        else if (agentHud->PartyMemberCount > 0)
        {
            var count = Math.Min((int)agentHud->PartyMemberCount, 8);
            for (var index = 0; index < count; index++)
            {
                var member = agentHud->PartyMembers[index];
                if (member.EntityId is not (0 or INVALID_ENTITY_ID) &&
                    (actorKey == member.ContentId || actorKey == member.EntityId))
                {
                    return new(false, 0, member.Index < 8 ? member.Index : index);
                }
            }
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

    private byte GetActionCategory(uint actionID)
    {
        if (actionCategories.TryGetValue(actionID, out var category))
            return category;
        category = LuminaGetter.TryGetRow<LuminaAction>(actionID, out var row)
            ? (byte)row.ActionCategory.RowId
            : (byte)0;
        actionCategories[actionID] = category;
        return category;
    }

    private bool IsLimitBreakAction(uint actionID) =>
        actionID != 0 && GetActionCategory(actionID) == LIMIT_BREAK_ACTION_CATEGORY;

    private CastType GetCastType(ActionType actionType, uint actionID)
    {
        if (actionType != ActionType.Action)
        {
            return CastType.None;
        }

        if (IsLimitBreakAction(actionID))
        {
            return CastType.LimitBreak;
        }

        return actionID switch
        {
            173 or 125 or 3603 or 18317 or 7523 or 22345 or 20730 or 12996 or 24287 or 41634 => CastType.Raise,
            7568 or 3561 or 18318 => CastType.Dispel,
            _ => CastType.None
        };
    }

    private static long GetLimitBreakLockDurationMilliseconds(uint actionID) =>
        actionID switch
        {
            197 => 1930,
            206 => 2100,
            203 or 4238 or 4239 or 17993 or 17994 or 17995 => 3100,
            202 or 4242 or 4243 or 4244 or 4245 or 7801 or 7861 or 17106 or 24858 or 34866 => 3700,
            198 or 199 or 200 or 201 or 4240 or 4241 or 17105 or 17997 or 17998 => 3860,
            204 or 17996 => 5100,
            207 => 5130,
            205 or 208 or 4246 or 4247 or 4248 or 7862 or 24859 or 25529 or 34867 => 8100,
            _ => 3700
        };

    private ulong GetCastTargetKey(IBattleChara player)
    {
        if (player.CastTargetObjectID == 0 ||
            CombatCharacterSnapshot.Find(player.CastTargetObjectID, 0) is not IBattleChara target)
        {
            return 0;
        }

        var targetKey = GetActorKey(target);
        return target is IPlayerCharacter || GetHudPosition(targetKey) is not null ? targetKey : 0;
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

    private void Clear()
    {
        states.Clear();
        names.Clear();
        actorObjects.Clear();
        worldAnchors.Clear();
        activeLimitBreaks.Clear();
    }

    private enum CastType : byte
    {
        None,
        Raise,
        Dispel,
        LimitBreak
    }

    private readonly record struct WorldAnchorState
    (
        Vector2 Smoothed,
        Vector2 Snapped,
        int     LastFrame
    );

    private readonly record struct ActorState
    (
        ulong    Caster,
        CastType Type,
        bool     HasRaisedStatus,
        bool     RaisedByLocalPlayer,
        bool     HasDispellableStatus,
        bool     IsUsingLimitBreak,
        byte     Percentage,
        byte     LimitBreakPercentage,
        uint     RaiseIconID
    );

    #region 常量

    private const byte LIMIT_BREAK_ACTION_CATEGORY = 9;

    private const uint RAISE_STATUS_ID = 148;

    private const uint DISPEL_ICON_ID = 215530;

    private const uint LIMIT_BREAK_ICON_ID = 103;

    private const uint INVALID_ENTITY_ID = 0xE0000000;

    #endregion
}
