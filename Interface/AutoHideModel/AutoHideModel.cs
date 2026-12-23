using OmniToolbox.UI.Widgets;
using System.Diagnostics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data.Icons;
using OmenTools.Interop.Game.Models;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.UI.Theme;
using BattleNpcSubKind = Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind;
using TerritoryIntendedUse = FFXIVClientStructs.FFXIV.Client.Enums.TerritoryIntendedUse;
using ClientObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;
using OmniModuleBase = OmniToolbox.Common.Module.Abstractions.OmniModuleBase;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
internal sealed unsafe class AutoHideModel(AutoHideModelConfig config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoHideModelTitle",
            ["Description"] = "AutoHideModelDescription",
            ["Feature.AutoHideModel.Beasts"] = "Feature.AutoHideModel.Beasts",
            ["Feature.AutoHideModel.Chocobos"] = "Feature.AutoHideModel.Chocobos",
            ["Feature.AutoHideModel.HideAll"] = "Feature.AutoHideModel.HideAll",
            ["Feature.AutoHideModel.HideGroundHealingEffects"] = "Feature.AutoHideModel.HideGroundHealingEffects",
            ["Feature.AutoHideModel.HideGroundHealingEffects.Help"] = "Feature.AutoHideModel.HideGroundHealingEffects.Help",
            ["Feature.AutoHideModel.HideInCombat"] = "Feature.AutoHideModel.HideInCombat",
            ["Feature.AutoHideModel.HideUnimportantNpcs"] = "Feature.AutoHideModel.HideUnimportantNpcs",
            ["Feature.AutoHideModel.HouseSize.Large"] = "Feature.AutoHideModel.HouseSize.Large",
            ["Feature.AutoHideModel.HouseSize.Medium"] = "Feature.AutoHideModel.HouseSize.Medium",
            ["Feature.AutoHideModel.HouseSize.Small"] = "Feature.AutoHideModel.HouseSize.Small",
            ["Feature.AutoHideModel.Houses"] = "Feature.AutoHideModel.Houses",
            ["Feature.AutoHideModel.IncludeSelf"] = "Feature.AutoHideModel.IncludeSelf",
            ["Feature.AutoHideModel.Minions"] = "Feature.AutoHideModel.Minions",
            ["Feature.AutoHideModel.Pets"] = "Feature.AutoHideModel.Pets",
            ["Feature.AutoHideModel.Players"] = "Feature.AutoHideModel.Players",
            ["Feature.AutoHideModel.ReduceOnScreenPlayers"] = "Feature.AutoHideModel.ReduceOnScreenPlayers",
            ["Feature.AutoHideModel.ShowDead"] = "Feature.AutoHideModel.ShowDead",
            ["Feature.AutoHideModel.ShowFreeCompany"] = "Feature.AutoHideModel.ShowFreeCompany",
            ["Feature.AutoHideModel.ShowFriends"] = "Feature.AutoHideModel.ShowFriends",
            ["Feature.AutoHideModel.ShowParty"] = "Feature.AutoHideModel.ShowParty",
            ["Feature.AutoHideModel.ShowTargetOfTarget"] = "Feature.AutoHideModel.ShowTargetOfTarget",
            ["Feature.AutoHideModel.SpecifiedHouses"] = "Feature.AutoHideModel.SpecifiedHouses",
            ["Feature.AutoHideModel.YardObjects"] = "Feature.AutoHideModel.YardObjects",
            ["Feature.AutoHideModel.YardObjects.Help"] = "Feature.AutoHideModel.YardObjects.Help"
        });

    private static readonly string[] AsylumVfxPaths       = ["vfx/common/eff/abi_cnj022g.avfx"];
    private static readonly string[] SacredSoilVfxPaths   = ["vfx/common/eff/abi_swl053g.avfx"];
    private static readonly CompSig  GetYardPlotSignature = new(
        "40 53 48 83 EC 20 0F B7 D9 B9 ?? ?? ?? ?? 66 3B D9 75 ?? 48 8B 05");
    private delegate byte GetYardPlotDelegate(ushort furnitureIndex);
    private GetYardPlotDelegate? GetYardPlot;

    private delegate void SetYardEffectActiveDelegate
    (
        ILayoutInstance* instance,
        byte             active
    );
    private static readonly CompSig            SetLightActiveSignature = new(
        "40 53 48 83 EC 20 80 61 ?? ?? 0F B6 C2 C0 E0 04 0F B6 DA 08 41 ?? 48 8B 01 FF 90");
    private Hook<SetYardEffectActiveDelegate>? SetLightActiveHook;
    private static readonly CompSig            SetVfxActiveSignature   = new(
        "80 61 ?? ?? 0F B6 C2 C0 E0 04 08 41 ?? 48 8B 41 ?? 48 85 C0 74 ?? 80 A0 ?? ?? ?? ?? FE 08 90");
    private Hook<SetYardEffectActiveDelegate>? SetVfxActiveHook;

    private readonly HashSet<nint>                                                               hiddenObjects                    = [];
    private readonly HashSet<uint>                                                               friendPlayers                    = [];
    private readonly HashSet<uint>                                                               partyPlayers                     = [];
    private readonly HashSet<uint>                                                               partyMemberIDs                   = [];
    private readonly HashSet<uint>                                                               freeCompanyPlayers               = [];
    private readonly HashSet<uint>                                                               beastmasterPlayers               = [];
    private readonly List<Vector3>                                                               nearbyAvailableQuestNPCPositions = [];
    private readonly Dictionary<int, OutdoorPlotExteriorData>                                    hiddenHouseOriginals             = [];
    private readonly Dictionary<int, (nint Address, uint ID, short FurnitureIndex, nint Layout)> hiddenYardObjects                = [];
    private readonly Dictionary<nint, (int ObjectIndex, uint InstanceKey, uint SubID)>           hiddenYardEffects                = [];
    private (nint Address, uint Territory, sbyte Ward, byte Division)                            yardContext;
    private nint                                                                                 housingLayoutAddress;
    private Hook<ActionEffectHandler.Delegates.Receive>?                                         ActionEffectHook;
    private Hook<EventFramework.Delegates.ProcessEventPlay>?                                     EventSceneHook;
    private long                                                                                 asylumBlockUntil;
    private long                                                                                 asylumAllowUntil;
    private long                                                                                 sacredSoilBlockUntil;
    private long                                                                                 sacredSoilAllowUntil;
    private bool                                                                                 asylumResourceBlocked;
    private bool                                                                                 sacredSoilResourceBlocked;

    private long nextVisibilityWarningTick;
    private long nextEffectWarningTick;

    protected override void OnStart(FeatureLifetime activation)
    {
        var lifetime = Activation;
        lifetime.Add(() =>
        {
            Refresh();
        });
        GetYardPlot        = GetYardPlotSignature.GetDelegate<GetYardPlotDelegate>();
        SetLightActiveHook = SetLightActiveSignature.GetHook<SetYardEffectActiveDelegate>(OnSetLightActive);
        lifetime.Add(() =>
        {
            SetLightActiveHook?.Dispose();
            SetLightActiveHook = null;
        });
        lifetime.OnStopping(SetLightActiveHook.Disable);
        SetLightActiveHook.Enable();
        SetVfxActiveHook = SetVfxActiveSignature.GetHook<SetYardEffectActiveDelegate>(OnSetVfxActive);
        lifetime.Add(() =>
        {
            SetVfxActiveHook?.Dispose();
            SetVfxActiveHook = null;
        });
        lifetime.OnStopping(SetVfxActiveHook.Disable);
        SetVfxActiveHook.Enable();
        ActionEffectHook = DalamudServices.Hook.HookFromAddress<ActionEffectHandler.Delegates.Receive>(
            ActionEffectHandler.MemberFunctionPointers.Receive,
            OnActionEffect);
        lifetime.Add(() =>
        {
            ActionEffectHook?.Dispose();
            ActionEffectHook = null;
        });
        lifetime.OnStopping(ActionEffectHook.Disable);
        ActionEffectHook.Enable();
        var eventSceneAddress = EventFramework.MemberFunctionPointers.ProcessEventPlay;
        if (eventSceneAddress == null)
            throw new InvalidOperationException("无法获取游戏剧情处理入口。");
        EventSceneHook = DalamudServices.Hook.HookFromAddress<EventFramework.Delegates.ProcessEventPlay>(
            (nint)eventSceneAddress,
            OnEventScene);
        lifetime.Add(() =>
        {
            EventSceneHook?.Dispose();
            EventSceneHook = null;
        });
        lifetime.OnStopping(EventSceneHook.Disable);
        EventSceneHook.Enable();
        if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, 100))
        {
            throw new InvalidOperationException("Auto hide model update registration failed.");
        }

        lifetime.OnStopping(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));
        var clientState = DalamudServices.ClientState;
        lifetime.OnStopping(() => clientState.Logout -= OnLogout);
        clientState.Logout += OnLogout;
        lifetime.OnStopping(() => clientState.TerritoryChanged -= OnTerritoryChanged);
        clientState.TerritoryChanged += OnTerritoryChanged;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = DrawVisibilityTable(config, out var columnPositions, out var yardColumnPosition);
        changed |= DrawHouseSettings(config, columnPositions, yardColumnPosition);
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
        using (var table = OmniControls.SettingsTable(
                   "##autoHideModelOptions",
                   [OmniControls.MeasureCheckbox(OmniLoc.Get(this, "Feature.AutoHideModel.IncludeSelf")),
                    OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(OmniLoc.Get(this, "Feature.AutoHideModel.HideGroundHealingEffects")),
                        OmniControls.HelpIconSize()]),
                     OmniControls.MeasureCheckbox(OmniLoc.Get(this, "Feature.AutoHideModel.ReduceOnScreenPlayers")),
                     OmniControls.MeasureCheckbox(OmniLoc.Get(this, "Feature.AutoHideModel.ShowTargetOfTarget"))],
                    ["##includeSelf", "##groundEffects", "##reduceOnScreenPlayers", "##targetOfTarget"],
                   columnsPerRow: 4, flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            if (table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawCheckbox(
                    "Feature.AutoHideModel.IncludeSelf",
                    "includeSelf",
                    config.IncludeSelf,
                    value => config.IncludeSelf = value);

                ImGui.TableNextColumn();
                changed |= DrawCheckbox(
                    "Feature.AutoHideModel.HideGroundHealingEffects",
                    "groundEffects",
                    config.HideGroundHealingEffects,
                    value => config.HideGroundHealingEffects = value);
                OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
                OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.AutoHideModel.HideGroundHealingEffects.Help"), referenceText: OmniLoc.Get(this, "Feature.AutoHideModel.HideGroundHealingEffects"));

                ImGui.TableNextColumn();
                changed |= DrawCheckbox(
                    "Feature.AutoHideModel.ReduceOnScreenPlayers",
                    "reduceOnScreenPlayers",
                    config.ReduceOnScreenPlayers,
                    value => config.ReduceOnScreenPlayers = value);

                ImGui.TableNextColumn();
                changed |= DrawCheckbox(
                    "Feature.AutoHideModel.ShowTargetOfTarget",
                    "targetOfTarget",
                    config.ShowTargetOfTarget,
                    value => config.ShowTargetOfTarget = value);
            }
        }

        changed |= DrawCheckbox(
            "Feature.AutoHideModel.HideUnimportantNpcs",
            "playersUnimportantNpcs",
            config.HideUnimportantNpcs,
            value => config.HideUnimportantNpcs = value);
        if (!changed)
        {
            return false;
        }

        Refresh();
        return true;
    }

    private static bool DrawVisibilityTable
    (
        AutoHideModelConfig config,
        out Vector4         columnPositions,
        out float           yardColumnPosition
    )
    {
        columnPositions    = default;
        yardColumnPosition = 0f;
        var minimumWidth = MathF.Max(OmniTheme.Scale(82f), ImGui.GetFontSize() * 5f);
        var detailLayout = ImGui.GetContentRegionAvail().X < (minimumWidth + ImGui.GetStyle().CellPadding.X * 2f) * 7f;
        using var table = ImRaii.Table(
            "##autoHideModelSettings",
            detailLayout ? 1 : 7,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (!table)
        {
            return false;
        }

        ImGui.TableSetupColumn("##name", detailLayout ? ImGuiTableColumnFlags.WidthStretch : ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(78f));
        if (!detailLayout)
        {
            ImGui.TableSetupColumn("##hideAll", ImGuiTableColumnFlags.WidthFixed, minimumWidth);
            ImGui.TableSetupColumn("##combat", ImGuiTableColumnFlags.WidthFixed, minimumWidth);
            ImGui.TableSetupColumn("##party", ImGuiTableColumnFlags.WidthFixed, minimumWidth);
            ImGui.TableSetupColumn("##friend", ImGuiTableColumnFlags.WidthFixed, minimumWidth);
            ImGui.TableSetupColumn("##company", ImGuiTableColumnFlags.WidthFixed, minimumWidth);
            ImGui.TableSetupColumn("##dead", ImGuiTableColumnFlags.WidthFixed, minimumWidth);
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            DrawHeader(string.Empty);
            DrawHeader(OmniLoc.Get("Feature.AutoHideModel.HideAll"));
            DrawHeader(OmniLoc.Get("Feature.AutoHideModel.HideInCombat"));
            DrawHeader(OmniLoc.Get("Feature.AutoHideModel.ShowParty"));
            DrawHeader(OmniLoc.Get("Feature.AutoHideModel.ShowFriends"));
            DrawHeader(OmniLoc.Get("Feature.AutoHideModel.ShowFreeCompany"));
            DrawHeader(OmniLoc.Get("Feature.AutoHideModel.ShowDead"));

            for (var column = 0; column < 4; column++)
            {
                ImGui.TableSetColumnIndex(column);
                columnPositions[column] = ImGui.GetCursorPosX() +
                                          MathF.Max(0f, (ImGui.GetContentRegionAvail().X -
                                                        (column == 0 ? 0f : ImGui.GetFrameHeight())) * 0.5f);
            }
            ImGui.TableSetColumnIndex(4);
            yardColumnPosition = ImGui.GetCursorPosX() +
                                 MathF.Max(0f, (ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight()) * 0.5f);
        }

        var changed = DrawUnitRow(
            "Feature.AutoHideModel.Players",
            "players",
            config.Players,
            true);
        changed |= DrawUnitRow(
            "Feature.AutoHideModel.Pets",
            "pets",
            config.Pets,
            false);
        changed |= DrawUnitRow(
            "Feature.AutoHideModel.Beasts",
            "beasts",
            config.Beasts,
            false);
        changed |= DrawUnitRow(
            "Feature.AutoHideModel.Chocobos",
            "chocobos",
            config.Chocobos,
            false);
        changed |= DrawUnitRow(
            "Feature.AutoHideModel.Minions",
            "minions",
            config.Minions,
            false);
        return changed;
    }

    private static bool DrawHouseSettings
    (
        AutoHideModelConfig config,
        Vector4             columnPositions,
        float               yardColumnPosition
    )
    {
        var label = $"{OmniLoc.Get("Feature.AutoHideModel.Houses")}：";
        if (columnPositions != Vector4.Zero)
            ImGui.SetCursorPosX(columnPositions.X - OmniTextMeasurements.Measure(label).X * 0.5f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(OmniLoc.Get("Feature.AutoHideModel.HouseSize.Small")).X);
        if (columnPositions != Vector4.Zero)
            ImGui.SetCursorPosX(columnPositions.Y);
        var changed = DrawCheckbox(
            "Feature.AutoHideModel.HouseSize.Small",
            "housesSmall",
            config.HideSmallHouses,
            value => config.HideSmallHouses = value);
        OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(OmniLoc.Get("Feature.AutoHideModel.HouseSize.Medium")).X, OmniTheme.Scale(16f));
        if (columnPositions != Vector4.Zero)
            ImGui.SetCursorPosX(columnPositions.Z);
        changed |= DrawCheckbox(
            "Feature.AutoHideModel.HouseSize.Medium",
            "housesMedium",
            config.HideMediumHouses,
            value => config.HideMediumHouses = value);
        OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(OmniLoc.Get("Feature.AutoHideModel.HouseSize.Large")).X, OmniTheme.Scale(16f));
        if (columnPositions != Vector4.Zero)
            ImGui.SetCursorPosX(columnPositions.W);
        changed |= DrawCheckbox(
            "Feature.AutoHideModel.HouseSize.Large",
            "housesLarge",
            config.HideLargeHouses,
            value => config.HideLargeHouses = value);
        OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(OmniLoc.Get("Feature.AutoHideModel.YardObjects")).X, OmniTheme.Scale(16f));
        if (yardColumnPosition > 0f)
            ImGui.SetCursorPosX(yardColumnPosition);
        changed |= DrawCheckbox(
            "Feature.AutoHideModel.YardObjects",
            "yardObjects",
            config.HideYardObjects,
            value => config.HideYardObjects = value);
        OmniControls.HelpTooltip(OmniLoc.Get("Feature.AutoHideModel.YardObjects.Help"));
        return changed;
    }

    private static bool DrawUnitRow
    (
        string             labelKey,
        string             id,
        AutoHideUnitConfig config,
        bool               showDeadOption
    )
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.SetCursorPosX(
            ImGui.GetCursorPosX() +
            MathF.Max(0f, (ImGui.GetContentRegionAvail().X - OmniTextMeasurements.Measure(OmniLoc.Get(labelKey)).X) * 0.5f));
        ImGui.TextUnformatted(OmniLoc.Get(labelKey));
        var changed = DrawCenteredCheckbox(
            $"{id}HideAll",
            "HideAll",
            config.HideAll,
            value => config.HideAll = value);
        changed |= DrawCenteredCheckbox(
            $"{id}Combat",
            "HideInCombat",
            config.HideInCombat,
            value => config.HideInCombat = value);
        changed |= DrawCenteredCheckbox(
            $"{id}Party",
            "ShowParty",
            config.ShowParty,
            value => config.ShowParty = value);
        changed |= DrawCenteredCheckbox(
            $"{id}Friends",
            "ShowFriends",
            config.ShowFriends,
            value => config.ShowFriends = value);
        changed |= DrawCenteredCheckbox(
            $"{id}Company",
            "ShowFreeCompany",
            config.ShowFreeCompany,
            value => config.ShowFreeCompany = value);
        if (showDeadOption)
        {
            changed |= DrawCenteredCheckbox(
                $"{id}Dead",
                "ShowDead",
                config.ShowDead,
                value => config.ShowDead = value);
        }
        else
        {
            DrawDisabledCell();
        }

        return changed;
    }

    private static bool DrawCenteredCheckbox
    (
        string       id,
        string       labelKey,
        bool         value,
        Action<bool> setValue
    )
    {
        ImGui.TableNextColumn();
        if (ImGui.TableGetColumnCount() == 1)
        {
            using var wrap = ImRaii.TextWrapPos(0f);
            ImGui.TextUnformatted(OmniLoc.Get($"Feature.AutoHideModel.{labelKey}"));
            OmniControls.SameLineOrWrap(OmniTheme.CheckboxSize());
        }
        ImGui.SetCursorPosX(
            ImGui.GetCursorPosX() +
            MathF.Max(0f, (ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight()) * 0.5f));
        if (!OmniControls.Checkbox($"##autoHideModel{id}", ref value))
        {
            return false;
        }

        setValue(value);
        return true;
    }

    private static void DrawHeader(string text)
    {
        using var wrap = ImRaii.TextWrapPos(0f);
        ImGui.TableNextColumn();
        if (text.Length == 0)
        {
            return;
        }

        ImGui.SetCursorPosX(
            ImGui.GetCursorPosX() +
            MathF.Max(0f, (ImGui.GetContentRegionAvail().X - OmniTextMeasurements.Measure(text).X) * 0.5f));
        ImGui.TextUnformatted(text);
    }

    private static void DrawDisabledCell()
    {
        ImGui.TableNextColumn();
        var text = "-";
        ImGui.SetCursorPosX(
            ImGui.GetCursorPosX() +
            MathF.Max(0f, (ImGui.GetContentRegionAvail().X - OmniTextMeasurements.Measure(text).X) * 0.5f));
        ImGui.TextDisabled(text);
    }

    private static bool DrawCheckbox
    (
        string       key,
        string       id,
        bool         value,
        Action<bool> setValue
    )
    {
        if (!OmniControls.Checkbox($"{OmniLoc.Get(key)}##autoHideModel{id}", ref value))
        {
            return false;
        }

        setValue(value);
        return true;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!DalamudServices.ClientState.IsLoggedIn || DalamudServices.ObjectTable.LocalPlayer is null)
        {
            ShowAll();
            RestoreHiddenHouses();
            UpdateYardVisibility(true);
            ClearGroundEffectDecisions();
            return;
        }

        UpdateHouseVisibility();
        UpdateYardVisibility();
        RefreshGroundEffectResourceBlacklist();
        try
        {
            UpdateVisibility();
        }
        catch (Exception exception)
        {
            if (Environment.TickCount64 >= nextVisibilityWarningTick)
            {
                nextVisibilityWarningTick = Environment.TickCount64 + 10_000;
                DalamudServices.PluginLog.Warning(exception, "[AutoHideModel] UpdateVisibility failed.");
            }
            RestoreNonPlayerVisibility();
        }
    }

    private void UpdateVisibility()
    {
        var protectNPCs = !config.HideUnimportantNpcs || ShouldProtectNPCs();
        if (protectNPCs)
            RestoreNPCVisibility();

        if (ShouldSuspendByCondition())
        {
            RestoreNonPlayerVisibility();
            return;
        }

        var objectManager = GameObjectManager.Instance();
        if (objectManager == null)
        {
            return;
        }

        var localGameObject = objectManager->Objects.IndexSorted[0].Value;
        if (localGameObject == null || localGameObject->EntityId == INVALID_ENTITY_ID)
        {
            return;
        }

        if (ShouldSuspendByTerritory())
        {
            RestoreNonPlayerVisibility();
            return;
        }

        var namePlate = RaptureAtkUnitManager.Instance()->GetAddonByName("NamePlate");
        if ((namePlate == null || !namePlate->IsVisible) &&
            !DalamudServices.Condition[ConditionFlag.Performing])
        {
            return;
        }

        var localPlayer = (Character*)localGameObject;
        var isBound = !IsAllowedDutyTerritory() &&
                      DalamudServices.Condition[ConditionFlag.BoundByDuty] &&
                      localGameObject->EventId.ContentId != EventHandlerContent.TreasureHuntDirector;
        RefreshVisibilityContext(objectManager, localPlayer);
        var playerCount = 0;
        for (var index = OBJECT_SCAN_START; index < UNIMPORTANT_NPC_SCAN_END; index++)
        {
            var gameObject = objectManager->Objects.IndexSorted[index].Value;
            if (gameObject == null || gameObject == localGameObject)
            {
                continue;
            }

            if (index >= UNIMPORTANT_NPC_SCAN_START)
            {
                SetVisibility(gameObject, protectNPCs || !ShouldHideUnimportantNPC(gameObject));
                continue;
            }

            if (!gameObject->IsCharacter())
            {
                ProcessNonCharacterPet(gameObject, localPlayer, index);
                continue;
            }

            var character = (Character*)gameObject;
            if (gameObject->EntityId == INVALID_ENTITY_ID && gameObject->ObjectKind != ClientObjectKind.Companion)
            {
                continue;
            }

            switch (gameObject->ObjectKind)
            {
                case ClientObjectKind.Pc:
                    var reducePlayerCount = index < OBJECT_SCAN_END && index % 2 == 0;
                    if (reducePlayerCount)
                    {
                        playerCount++;
                    }

                    SetVisibility(
                        gameObject,
                        isBound || ShouldShowPlayer(character, reducePlayerCount ? playerCount : 0));
                    break;
                case ClientObjectKind.BattleNpc
                    when (BattleNpcSubKind)gameObject->SubKind == BattleNpcSubKind.Pet &&
                         character->NameId == EARTHLY_STAR_NAME_ID:
                    SetVisibility(gameObject, !ShouldHideGroundEffectOwner(gameObject->OwnerId, localPlayer));
                    break;
                case ClientObjectKind.BattleNpc
                    when (BattleNpcSubKind)gameObject->SubKind != BattleNpcSubKind.Buddy &&
                         beastmasterPlayers.Contains(gameObject->OwnerId):
                    ProcessOwnedObject(gameObject, gameObject->OwnerId, localPlayer, config.Beasts, false);
                    break;
                case ClientObjectKind.BattleNpc
                    when (BattleNpcSubKind)gameObject->SubKind == BattleNpcSubKind.Pet:
                    ProcessOwnedObject(gameObject, gameObject->OwnerId, localPlayer, config.Pets, isBound);
                    break;
                case ClientObjectKind.BattleNpc
                    when (BattleNpcSubKind)gameObject->SubKind == BattleNpcSubKind.Buddy:
                    ProcessOwnedObject(gameObject, gameObject->OwnerId, localPlayer, config.Chocobos, false);
                    break;
                case ClientObjectKind.Companion:
                    ProcessOwnedObject(
                        gameObject,
                        character->CompanionOwnerId,
                        localPlayer,
                        config.Minions,
                        false);
                    break;
            }
        }
    }

    private void RefreshVisibilityContext
    (
        GameObjectManager* objectManager,
        Character*         localPlayer
    )
    {
        beastmasterPlayers.Clear();
        if (localPlayer->CharacterData.ClassJob == BEASTMASTER_CLASS_JOB_ID)
        {
            beastmasterPlayers.Add(localPlayer->GameObject.EntityId);
        }
        friendPlayers.Clear();
        partyPlayers.Clear();
        partyMemberIDs.Clear();
        freeCompanyPlayers.Clear();
        nearbyAvailableQuestNPCPositions.Clear();
        var groupManager = GroupManager.Instance();
        if (groupManager != null)
        {
            var memberCount = Math.Min((int)groupManager->MainGroup.MemberCount, 8);
            for (var index = 0; index < memberCount; index++)
            {
                var member = groupManager->MainGroup.GetPartyMemberByIndex(index);
                if (member != null)
                    partyMemberIDs.Add(member->EntityId);
            }
        }

        var crossRealm = InfoProxyCrossRealm.Instance();
        if (crossRealm != null && crossRealm->IsInCrossRealmParty)
        {
            foreach (var group in crossRealm->CrossRealmGroups)
            {
                foreach (var member in group.GroupMembers)
                    partyMemberIDs.Add(member.EntityId);
            }
        }

        var needsFriends = config.Players.ShowFriends || config.Pets.ShowFriends || config.Beasts.ShowFriends ||
                           config.Chocobos.ShowFriends || config.Minions.ShowFriends;
        var needsFreeCompany = config.Players.ShowFreeCompany || config.Pets.ShowFreeCompany || config.Beasts.ShowFreeCompany ||
                               config.Chocobos.ShowFreeCompany || config.Minions.ShowFreeCompany;
        var scanEnd = config.HideUnimportantNpcs ? UNIMPORTANT_NPC_SCAN_END : OBJECT_SCAN_END;
        for (var index = OBJECT_SCAN_START; index < scanEnd; index++)
        {
            var gameObject = objectManager->Objects.IndexSorted[index].Value;
            if (gameObject == null)
                continue;

            if (config.HideUnimportantNpcs && gameObject->ObjectKind == ClientObjectKind.EventNpc &&
                gameObject->TargetableStatus.HasFlag(ObjectTargetableFlags.IsTargetable) &&
                QuestIcons.Normal.Contains(gameObject->NamePlateIconId) &&
                Vector3.DistanceSquared(gameObject->Position, localPlayer->GameObject.Position) <=
                AVAILABLE_QUEST_NPC_DISTANCE_SQUARED)
            {
                nearbyAvailableQuestNPCPositions.Add(gameObject->Position);
            }

            if (index >= OBJECT_SCAN_END ||
                !gameObject->IsCharacter() ||
                gameObject->ObjectKind != ClientObjectKind.Pc ||
                gameObject->EntityId == INVALID_ENTITY_ID)
            {
                continue;
            }

            var character = (Character*)gameObject;
            if (character->CharacterData.ClassJob == BEASTMASTER_CLASS_JOB_ID)
            {
                beastmasterPlayers.Add(gameObject->EntityId);
            }
            if (needsFriends && character->IsFriend)
            {
                friendPlayers.Add(gameObject->EntityId);
            }

            if (partyMemberIDs.Contains(gameObject->EntityId))
                partyPlayers.Add(gameObject->EntityId);

            if (needsFreeCompany && IsSameFreeCompany(character, localPlayer))
            {
                freeCompanyPlayers.Add(gameObject->EntityId);
            }
        }
    }

    private bool ShouldShowPlayer
    (
        Character* character,
        int        playerCount
    )
    {
        var entityID = character->GameObject.EntityId;
        var showByConfig = config.Players.ShowDead && character->GameObject.IsDead() ||
                           config.Players.ShowFriends && friendPlayers.Contains(entityID) ||
                           config.Players.ShowFreeCompany && freeCompanyPlayers.Contains(entityID) ||
                           config.Players.ShowParty && partyPlayers.Contains(entityID) ||
                           IsTargetOfTarget(character);
        if (ShouldHide(config.Players))
        {
            return showByConfig;
        }

        var target = TargetSystem.Instance()->Target;
        return !config.ReduceOnScreenPlayers ||
               playerCount < 10 ||
               character->GameObject.NamePlateIconId != 0 ||
               target != null && target->EntityId == entityID ||
               showByConfig;
    }

    private void ProcessOwnedObject
    (
        GameObject*        gameObject,
        uint               ownerID,
        Character*         localPlayer,
        AutoHideUnitConfig unitConfig,
        bool               forceShow
    )
    {
        if (ownerID == localPlayer->GameObject.EntityId)
        {
            SetVisibility(gameObject, !config.IncludeSelf || !unitConfig.HideAll);
            return;
        }

        SetVisibility(gameObject, forceShow || ShouldShowOwnedObject(ownerID, unitConfig));
    }

    private void ProcessNonCharacterPet
    (
        GameObject* gameObject,
        Character*  localPlayer,
        int         objectIndex
    )
    {
        if (!ShouldTreatAsNonCharacterPet(gameObject, objectIndex) || !ShouldHide(config.Minions))
        {
            Show(gameObject);
            return;
        }

        ProcessOwnedObject(gameObject, gameObject->OwnerId, localPlayer, config.Minions, false);
    }

    private bool ShouldShowOwnedObject
    (
        uint               ownerID,
        AutoHideUnitConfig unitConfig
    )
    {
        if (!ShouldHide(unitConfig))
        {
            return true;
        }

        return unitConfig.ShowFriends && friendPlayers.Contains(ownerID) ||
               unitConfig.ShowFreeCompany && freeCompanyPlayers.Contains(ownerID) ||
               unitConfig.ShowParty && partyMemberIDs.Contains(ownerID);
    }

    private bool ShouldHideGroundEffectOwner
    (
        uint       ownerID,
        Character* localPlayer
    ) =>
        config.HideGroundHealingEffects &&
        ownerID != localPlayer->GameObject.EntityId &&
        !partyMemberIDs.Contains(ownerID);

    private bool IsTargetOfTarget(Character* character)
    {
        if (!config.ShowTargetOfTarget)
        {
            return false;
        }

        var target = (Character*)TargetSystem.Instance()->Target;
        return target != null &&
               target->GameObject.IsCharacter() &&
            CharacterManager.Instance()->LookupBattleCharaByEntityId(target->TargetId.ObjectId) == character;
    }

    private void SetVisibility
    (
        GameObject* gameObject,
        bool        visible
    )
    {
        if (visible)
        {
            Show(gameObject);
        }
        else
        {
            Hide(gameObject);
        }
    }

    private void Hide(GameObject* gameObject)
    {
        var address = (nint)gameObject;
        if (!hiddenObjects.Contains(address))
        {
            if (gameObject->RenderFlags.HasFlag(INVISIBLE_FLAGS))
            {
                return;
            }

            hiddenObjects.Add(address);
        }

        gameObject->RenderFlags |= INVISIBLE_FLAGS;
    }

    private void Show(GameObject* gameObject)
    {
        var address = (nint)gameObject;
        if (!hiddenObjects.Remove(address))
        {
            return;
        }

        gameObject->RenderFlags &= ~INVISIBLE_FLAGS;
    }

    private void ShowAll()
    {
        if (hiddenObjects.Count == 0)
        {
            return;
        }

        foreach (var address in hiddenObjects)
        {
            var gameObject = FindGameObject(address);
            if (gameObject != null)
            {
                gameObject->RenderFlags &= ~INVISIBLE_FLAGS;
            }
        }

        hiddenObjects.Clear();
    }

    private void RestoreNonPlayerVisibility()
    {
        foreach (var address in hiddenObjects)
        {
            var gameObject = FindGameObject(address);
            if (gameObject != null && gameObject->ObjectKind != ClientObjectKind.Pc)
            {
                gameObject->RenderFlags &= ~INVISIBLE_FLAGS;
            }
        }
    }

    private void RestoreNPCVisibility()
    {
        if (hiddenObjects.Count == 0)
            return;

        var objectManager = GameObjectManager.Instance();
        if (objectManager == null)
            return;

        for (var index = OBJECT_SCAN_START; index < UNIMPORTANT_NPC_SCAN_END; index++)
        {
            var gameObject = objectManager->Objects.IndexSorted[index].Value;
            if (gameObject != null && gameObject->ObjectKind == ClientObjectKind.EventNpc)
                Show(gameObject);
        }
    }

    private void OnEventScene
    (
        EventFramework* framework,
        GameObject*     gameObject,
        EventId         eventID,
        short           scene,
        ulong           flags,
        uint*           parameters,
        byte            count
    )
    {
        try
        {
            RestoreNPCVisibility();
        }
        catch (Exception catchEx)
        {
            DalamudServices.PluginLog.Debug(catchEx, "Ignored exception.");
        }

        EventSceneHook?.Original(framework, gameObject, eventID, scene, flags, parameters, count);
    }

    private void OnActionEffect
    (
        uint                               casterEntityID,
        Character*                         caster,
        Vector3*                           targetPosition,
        ActionEffectHandler.Header*        header,
        ActionEffectHandler.TargetEffects* effects,
        GameObjectId*                      targetEntityIds
    )
    {
        try
        {
            if (config.HideGroundHealingEffects && header != null &&
                TryGetGroundHealingVfxKind(header->ActionId, out var kind) &&
                DalamudServices.ObjectTable.LocalPlayer is { } localPlayer)
            {
                SetGroundEffectDecision(
                    kind,
                    casterEntityID != localPlayer.EntityID && !IsObjectIDInParty(casterEntityID));
            }
        }
        catch (Exception exception)
        {
            if (Environment.TickCount64 >= nextEffectWarningTick)
            {
                nextEffectWarningTick = Environment.TickCount64 + 10_000;
                DalamudServices.PluginLog.Warning(exception, "[AutoHideModel] ActionEffect hook failed.");
            }
        }
        finally
        {
            ActionEffectHook!.Original(
                casterEntityID,
                caster,
                targetPosition,
                header,
                effects,
                targetEntityIds);
        }
    }

    private void SetGroundEffectDecision
    (
        GroundHealingVfxKind kind,
        bool                 shouldBlock
    )
    {
        var until = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 4;
        switch (kind)
        {
            case GroundHealingVfxKind.Asylum:
                if (shouldBlock)
                {
                    asylumBlockUntil = until;
                }
                else
                {
                    asylumAllowUntil = until;
                    asylumBlockUntil = 0;
                }

                break;
            case GroundHealingVfxKind.SacredSoil:
                if (shouldBlock)
                {
                    sacredSoilBlockUntil = until;
                }
                else
                {
                    sacredSoilAllowUntil = until;
                    sacredSoilBlockUntil = 0;
                }

                break;
        }

        RefreshGroundEffectResourceBlacklist(kind);
    }

    private void RefreshGroundEffectResourceBlacklist()
    {
        RefreshGroundEffectResourceBlacklist(GroundHealingVfxKind.Asylum);
        RefreshGroundEffectResourceBlacklist(GroundHealingVfxKind.SacredSoil);
    }

    private void RefreshGroundEffectResourceBlacklist(GroundHealingVfxKind kind)
    {
        var shouldBlock = ShouldBlockGroundEffectResource(kind);
        ref var registered = ref (kind == GroundHealingVfxKind.Asylum
            ? ref asylumResourceBlocked
            : ref sacredSoilResourceBlocked);
        if (registered == shouldBlock)
        {
            return;
        }

        if (shouldBlock)
        {
            GameResourceManager.Instance().AddToBlacklist(
                typeof(AutoHideModel),
                GetGroundHealingVfxPaths(kind));
        }
        else
        {
            GameResourceManager.Instance().RemoveFromBlacklist(
                typeof(AutoHideModel),
                GetGroundHealingVfxPaths(kind));
        }

        registered = shouldBlock;
    }

    private bool ShouldBlockGroundEffectResource(GroundHealingVfxKind kind)
    {
        if (!config.HideGroundHealingEffects)
        {
            return false;
        }

        var currentTick = Stopwatch.GetTimestamp();
        return kind switch
        {
            GroundHealingVfxKind.Asylum =>
                currentTick <= asylumBlockUntil && currentTick > asylumAllowUntil,
            GroundHealingVfxKind.SacredSoil =>
                currentTick <= sacredSoilBlockUntil && currentTick > sacredSoilAllowUntil,
            _ => false
        };
    }

    private void ClearGroundEffectDecisions()
    {
        asylumBlockUntil     = 0;
        asylumAllowUntil     = 0;
        sacredSoilBlockUntil = 0;
        sacredSoilAllowUntil = 0;
        if (asylumResourceBlocked)
        {
            GameResourceManager.Instance().RemoveFromBlacklist(
                typeof(AutoHideModel),
                AsylumVfxPaths);
            asylumResourceBlocked = false;
        }

        if (sacredSoilResourceBlocked)
        {
            GameResourceManager.Instance().RemoveFromBlacklist(
                typeof(AutoHideModel),
                SacredSoilVfxPaths);
            sacredSoilResourceBlocked = false;
        }
    }

    private void Refresh()
    {
        ShowAll();
        RestoreHiddenHouses();
        UpdateYardVisibility(true);
        friendPlayers.Clear();
        partyPlayers.Clear();
        partyMemberIDs.Clear();
        freeCompanyPlayers.Clear();
        nearbyAvailableQuestNPCPositions.Clear();
        ClearGroundEffectDecisions();
    }

    private void OnLogout
    (
        int _,
        int unusedReason
    ) => Refresh();

    private void OnTerritoryChanged(uint _) => Refresh();

    private void UpdateYardVisibility(bool restore = false)
    {
        hiddenYardEffects.Clear();
        restore |= !config.HideYardObjects || !IsHousingTerritory() || ShouldSuspendByCondition();
        if (restore && hiddenYardObjects.Count == 0)
        {
            return;
        }

        var manager = HousingManager.Instance();
        if (manager == null || manager->OutdoorTerritory == null || !manager->IsOutside())
        {
            hiddenYardObjects.Clear();
            yardContext = default;
            return;
        }

        var outdoor = manager->OutdoorTerritory;
        var ward = manager->GetCurrentWard();
        var division = manager->GetCurrentDivision();
        var context = ((nint)outdoor, DalamudServices.ClientState.TerritoryType, ward, division);
        if (yardContext != context)
        {
            hiddenYardObjects.Clear();
            yardContext = context;
        }

        restore |= ward < 0 || division is not (1 or 2) || GetYardPlot is null;
        var ownedPlots = restore ? 0UL : GetOwnedHousePlots(ward);
        var objects = outdoor->FurnitureManager.ObjectManager.ObjectArray.Objects;
        for (var index = 0; index < objects.Length; index++)
        {
            var gameObject = objects[index].Value;
            if (gameObject == null || gameObject->ObjectKind != ClientObjectKind.HousingEventObject)
            {
                hiddenYardObjects.Remove(index);
                continue;
            }

            var housingObject = (HousingObject*)gameObject;
            var layout = gameObject->SharedGroupLayoutInstance;
            if (layout == null)
            {
                hiddenYardObjects.Remove(index);
                continue;
            }

            var identity = ((nint)gameObject, housingObject->HousingObjectId.Id,
                housingObject->HousingFurnitureIndex, (nint)layout);
            var tracked = hiddenYardObjects.TryGetValue(index, out var original) && original == identity;
            if (!tracked)
            {
                hiddenYardObjects.Remove(index);
            }

            var shouldHide = false;
            if (!restore && housingObject->HousingObjectId.Type == HousingObjectType.YardObject &&
                housingObject->HousingFurnitureIndex >= 0 &&
                housingObject->HousingFurnitureIndex < outdoor->FurnitureManager.FurnitureMemory.Length)
            {
                var plot = GetYardPlot!((ushort)housingObject->HousingFurnitureIndex);
                shouldHide = plot < 60 && (ownedPlots & (1UL << plot)) == 0;
            }

            if (shouldHide)
            {
                if (!tracked && !layout->IsActive)
                {
                    continue;
                }

                hiddenYardObjects[index] = identity;
                TrackYardEffects(layout, index);
                // 子模型可能在父场景关闭后重新激活，仍需传播隐藏状态。
                layout->SetActive(false);
            }
            else if (tracked)
            {
                layout->SetActive(true);
                hiddenYardObjects.Remove(index);
            }
        }
    }

    private void TrackYardEffects
    (
        SharedGroupLayoutInstance* group,
        int                        objectIndex
    )
    {
        foreach (var child in group->Instances.Instances)
        {
            var instance = child.Value == null ? null : child.Value->Instance;
            if (instance == null)
            {
                continue;
            }

            if (instance->Id.Type is InstanceType.Light or InstanceType.Vfx)
            {
                hiddenYardEffects[(nint)instance] = (objectIndex, instance->Id.InstanceKey, instance->SubId);
            }
            else if (instance->Id.Type == InstanceType.SharedGroup)
            {
                TrackYardEffects((SharedGroupLayoutInstance*)instance, objectIndex);
            }
        }
    }

    private void OnSetLightActive
    (
        ILayoutInstance* instance,
        byte             active
    ) =>
        SetLightActiveHook!.Original(instance, FilterYardEffectActivation(instance, active));

    private void OnSetVfxActive
    (
        ILayoutInstance* instance,
        byte             active
    ) =>
        SetVfxActiveHook!.Original(instance, FilterYardEffectActivation(instance, active));

    private byte FilterYardEffectActivation
    (
        ILayoutInstance* instance,
        byte             active
    )
    {
        if (active != 0 && instance != null && config.HideYardObjects &&
            hiddenYardEffects.TryGetValue((nint)instance, out var effect) &&
            effect.InstanceKey == instance->Id.InstanceKey && effect.SubID == instance->SubId &&
            hiddenYardObjects.TryGetValue(effect.ObjectIndex, out var original))
        {
            var manager = HousingManager.Instance();
            if (manager != null && manager->OutdoorTerritory != null &&
                manager->CurrentTerritory == (HousingTerritory*)manager->OutdoorTerritory &&
                yardContext == ((nint)manager->OutdoorTerritory,
                    DalamudServices.ClientState.TerritoryType,
                    manager->GetCurrentWard(), manager->GetCurrentDivision()) &&
                !ShouldSuspendByCondition())
            {
                var gameObject = manager->OutdoorTerritory->FurnitureManager.ObjectManager.ObjectArray
                    .Objects[effect.ObjectIndex].Value;
                if (gameObject != null && (nint)gameObject == original.Address &&
                    gameObject->ObjectKind == ClientObjectKind.HousingEventObject &&
                    (nint)gameObject->SharedGroupLayoutInstance == original.Layout &&
                    ((HousingObject*)gameObject)->HousingObjectId.Id == original.ID &&
                    ((HousingObject*)gameObject)->HousingFurnitureIndex == original.FurnitureIndex)
                {
                    active = 0;
                }
            }
        }

        return active;
    }

    private void UpdateHouseVisibility()
    {
        var layoutWorld = LayoutWorld.Instance();
        var layout = layoutWorld == null ? null : layoutWorld->ActiveLayout;
        if ((!config.HideSmallHouses && !config.HideMediumHouses && !config.HideLargeHouses) ||
            !IsHousingTerritory() || ShouldSuspendByCondition() ||
            layout == null || layout->OutdoorExteriorData == null || layout->InitState != 7)
        {
            RestoreHiddenHouses();
            return;
        }

        var layoutAddress = (nint)layout;
        if (housingLayoutAddress != layoutAddress)
        {
            RestoreHiddenHouses();
            housingLayoutAddress = layoutAddress;
        }

        var housingManager = HousingManager.Instance();
        var currentPlot = housingManager == null ? -1 : housingManager->GetCurrentPlot();
        var currentWard = housingManager == null ? (sbyte)-1 : housingManager->GetCurrentWard();
        var ownedHousePlots = GetOwnedHousePlots(currentWard);
        var plots = layout->OutdoorExteriorData->Plots;
        var plotCount = Math.Min(60, plots.Length);
        for (var plot = 0; plot < plotCount; plot++)
        {
            var shouldHide = plot != currentPlot &&
                             (ownedHousePlots & (1UL << plot)) == 0 &&
                             ShouldHideHouse(plots[plot].Size);
            if (!shouldHide)
            {
                if (hiddenHouseOriginals.TryGetValue(plot, out var original))
                {
                    SetHouseExterior(layout, plot, original);
                    hiddenHouseOriginals.Remove(plot);
                }

                continue;
            }

            if (plots[plot].HousingExteriorIds[0] == -1)
            {
                return;
            }

            if (!hiddenHouseOriginals.ContainsKey(plot))
            {
                hiddenHouseOriginals.Add(plot, plots[plot]);
            }

            if (IsHiddenHouse(plots[plot]))
            {
                continue;
            }

            var hiddenExterior = plots[plot];
            for (var part = 0; part < 8; part++)
            {
                hiddenExterior.HousingExteriorIds[part] = 0;
                hiddenExterior.StainIds[part]           = 0;
            }

            SetHouseExterior(layout, plot, hiddenExterior);
        }
    }

    private void RestoreHiddenHouses()
    {
        if (hiddenHouseOriginals.Count == 0)
        {
            housingLayoutAddress = 0;
            return;
        }

        var layoutWorld = LayoutWorld.Instance();
        var layout = layoutWorld == null ? null : layoutWorld->ActiveLayout;
        if (layout != null && layout->OutdoorExteriorData != null &&
            (nint)layout == housingLayoutAddress)
        {
            foreach (var (plot, original) in hiddenHouseOriginals)
            {
                if (plot < layout->OutdoorExteriorData->Plots.Length)
                {
                    SetHouseExterior(layout, plot, original);
                }
            }
        }

        hiddenHouseOriginals.Clear();
        housingLayoutAddress = 0;
    }

    private static void SetHouseExterior
    (
        LayoutManager*          layout,
        int                     plot,
        OutdoorPlotExteriorData exteriorData
    )
    {
        layout->HousingLayoutDataUpdatePending = true;
        for (var part = 0; part < 8; part++)
        {
            layout->OutdoorExteriorData->Plots[plot].HousingExteriorIds[part] =
                exteriorData.HousingExteriorIds[part];
            layout->OutdoorExteriorData->Plots[plot].StainIds[part]           = exteriorData.StainIds[part];
        }
    }

    private static bool IsHiddenHouse(OutdoorPlotExteriorData exteriorData)
    {
        for (var part = 0; part < 8; part++)
        {
            if (exteriorData.HousingExteriorIds[part] != 0 || exteriorData.StainIds[part] != 0)
            {
                return false;
            }
        }

        return true;
    }

    private bool ShouldHideHouse(PlotSize size) => size switch
    {
        PlotSize.Small => config.HideSmallHouses,
        PlotSize.Medium => config.HideMediumHouses,
        PlotSize.Large => config.HideLargeHouses,
        _ => false
    };

    private static bool IsHousingTerritory() =>
        DalamudServices.ClientState.TerritoryType is 339 or 340 or 341 or 641 or 979;

    private static ulong GetOwnedHousePlots(sbyte ward)
    {
        var territory = (ushort)DalamudServices.ClientState.TerritoryType;
        if (ward < 0)
        {
            return 0;
        }

        static bool Matches
        (
            HouseId house,
            ushort  territory,
            sbyte   ward
        ) =>
            house.Id != 0 &&
            !house.IsApartment &&
            !house.IsWorkshop &&
            house.TerritoryTypeId == territory &&
            house.WardIndex == ward;

        var plots = 0UL;
        void AddHouse(HouseId house)
        {
            if (Matches(house, territory, ward))
            {
                plots |= 1UL << house.PlotIndex;
            }
        }

        AddHouse(HousingManager.GetOwnedHouseId(EstateType.PersonalEstate));
        AddHouse(HousingManager.GetOwnedHouseId(EstateType.FreeCompanyEstate));
        for (var index = 0; index < 3; index++)
        {
            AddHouse(HousingManager.GetOwnedHouseId(EstateType.SharedEstate, index));
        }

        return plots;
    }

    private bool ShouldHideUnimportantNPC(GameObject* gameObject)
    {
        if (!config.HideUnimportantNpcs ||
            gameObject->ObjectKind != ClientObjectKind.EventNpc ||
            gameObject->TargetableStatus.HasFlag(ObjectTargetableFlags.IsTargetable) ||
            gameObject->EventHandler != null)
        {
            return false;
        }

        foreach (var position in nearbyAvailableQuestNPCPositions)
        {
            if (Vector3.DistanceSquared(gameObject->Position, position) <= QUEST_NPC_NEARBY_MODEL_DISTANCE_SQUARED)
            {
                return false;
            }
        }

        return true;
    }

    private static bool ShouldProtectNPCs()
    {
        var condition = DalamudServices.Condition;
        if (ShouldSuspendByCondition() ||
            condition[ConditionFlag.OccupiedInEvent] ||
            condition[ConditionFlag.OccupiedInQuestEvent])
            return true;

        var framework = EventFramework.Instance();
        if (framework != null &&
            (framework->EventState1.EventId.Id != 0 ||
             framework->EventState2.EventId.Id != 0 ||
             framework->EventSceneModule.TaskManager.Tasks.Count != 0))
            return true;

        var targetSystem = TargetSystem.Instance();
        return targetSystem != null &&
               (IsInteractableNPC(targetSystem->Target) || IsInteractableNPC(targetSystem->SoftTarget));
    }

    private static bool IsInteractableNPC(GameObject* gameObject) =>
        gameObject != null &&
        gameObject->ObjectKind == ClientObjectKind.EventNpc &&
        gameObject->TargetableStatus.HasFlag(ObjectTargetableFlags.IsTargetable);

    private static bool ShouldHide(AutoHideUnitConfig unitConfig) =>
        unitConfig.HideAll ||
        unitConfig.HideInCombat && DalamudServices.Condition[ConditionFlag.InCombat];

    private static bool ShouldTreatAsNonCharacterPet
    (
        GameObject* gameObject,
        int         objectIndex
    ) =>
        objectIndex < OBJECT_SCAN_END &&
        objectIndex % 2 == 1 &&
        gameObject->ObjectKind != ClientObjectKind.Mount &&
        gameObject->OwnerId is not 0 and not INVALID_ENTITY_ID &&
        (gameObject->ObjectKind == ClientObjectKind.Companion || gameObject->NamePlateIconId == 0);

    private static bool ShouldSuspendByCondition()
    {
        var condition = DalamudServices.Condition;
        return condition.IsBetweenAreas ||
               condition[ConditionFlag.OccupiedInCutSceneEvent] ||
               condition.IsWatchingCutscene ||
               condition[ConditionFlag.DutyRecorderPlayback];
    }

    private static bool ShouldSuspendByTerritory()
    {
        if (IsAllowedDutyTerritory())
        {
            return false;
        }

        return GameState.ContentFinderCondition != 0 ||
               GameState.IsInPVPArea ||
               GameState.TerritoryIntendedUse == TerritoryIntendedUse.IslandSanctuary;
    }

    private static bool IsAllowedDutyTerritory() =>
        GameState.TerritoryIntendedUse is
            TerritoryIntendedUse.Eureka or
            TerritoryIntendedUse.Bozja or
            TerritoryIntendedUse.DelubrumReginae or
            TerritoryIntendedUse.DelubrumReginaeSavage or
            TerritoryIntendedUse.OccultCrescent;

    private static bool IsObjectIDInParty(uint objectID)
    {
        var groupManager = GroupManager.Instance();
        if (groupManager != null &&
            groupManager->MainGroup.MemberCount > 0 &&
            groupManager->MainGroup.IsEntityIdInParty(objectID))
        {
            return true;
        }

        var crossRealm = InfoProxyCrossRealm.Instance();
        if (crossRealm == null || !crossRealm->IsInCrossRealmParty)
        {
            return false;
        }

        foreach (var group in crossRealm->CrossRealmGroups)
        {
            for (var index = 0; index < group.GroupMembers.Length; index++)
            {
                if (group.GroupMembers[index].EntityId == objectID)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsSameFreeCompany
    (
        Character* character,
        Character* localPlayer
    )
    {
        if (localPlayer->FreeCompanyTag[0] == 0 || localPlayer->CurrentWorld != localPlayer->HomeWorld)
        {
            return false;
        }

        for (var index = 0; index < 6; index++)
        {
            if (character->FreeCompanyTag[index] != localPlayer->FreeCompanyTag[index])
            {
                return false;
            }
        }

        return true;
    }

    private static GameObject* FindGameObject(nint address)
    {
        var objectManager = GameObjectManager.Instance();
        if (objectManager == null)
        {
            return null;
        }

        for (var index = 0; index < UNIMPORTANT_NPC_SCAN_END; index++)
        {
            var gameObject = objectManager->Objects.IndexSorted[index].Value;
            if ((nint)gameObject == address)
            {
                return gameObject;
            }
        }

        return null;
    }

    private static bool TryGetGroundHealingVfxKind
    (
        uint                     actionID,
        out GroundHealingVfxKind kind
    )
    {
        switch (actionID)
        {
            case ASYLUM_ACTION_ID:
                kind = GroundHealingVfxKind.Asylum;
                return true;
            case SACRED_SOIL_ACTION_ID:
                kind = GroundHealingVfxKind.SacredSoil;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static string[] GetGroundHealingVfxPaths(GroundHealingVfxKind kind) =>
        kind == GroundHealingVfxKind.Asylum ? AsylumVfxPaths : SacredSoilVfxPaths;

    private enum GroundHealingVfxKind
    {
        Asylum,
        SacredSoil
    }

    #region 常量

    private const int OBJECT_SCAN_START = 1;

    private const int OBJECT_SCAN_END = 200;

    private const int UNIMPORTANT_NPC_SCAN_START = 489;

    private const int UNIMPORTANT_NPC_SCAN_END = 630;

    private const float AVAILABLE_QUEST_NPC_DISTANCE_SQUARED = 225f;

    private const float QUEST_NPC_NEARBY_MODEL_DISTANCE_SQUARED = 25f;

    private const uint INVALID_ENTITY_ID = 0xE0000000;

    private const uint EARTHLY_STAR_NAME_ID = 6565;

    private const byte BEASTMASTER_CLASS_JOB_ID = 43;

    private const uint ASYLUM_ACTION_ID = 3569;

    private const uint SACRED_SOIL_ACTION_ID = 188;

    private const VisibilityFlags INVISIBLE_FLAGS = (VisibilityFlags)256;

    #endregion
}
