using OmniToolbox.UI.Widgets;
using System.Threading.Tasks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Client.UI;
using AddonToolkit.Nodes;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.NativeUI;
using OmniToolbox.UI.Theme;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed partial class MoreMinimapInformation(MoreMinimapInformation.Settings config) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "MoreMinimapInformationTitle",
            ["Description"] = "MoreMinimapInformationDescription",
            ["Feature.MoreMinimapInformation.AetherCurrents"] = "Feature.MoreMinimapInformation.AetherCurrents",
            ["Feature.MoreMinimapInformation.AetherCurrents.Help"] = "Feature.MoreMinimapInformation.AetherCurrents.Help",
            ["Feature.MoreMinimapInformation.Enemies"] = "Feature.MoreMinimapInformation.Enemies",
            ["Feature.MoreMinimapInformation.Enemies.Help"] = "Feature.MoreMinimapInformation.Enemies.Help",
            ["Feature.MoreMinimapInformation.Friends"] = "Feature.MoreMinimapInformation.Friends",
            ["Feature.MoreMinimapInformation.Friends.Help"] = "Feature.MoreMinimapInformation.Friends.Help",
            ["Feature.MoreMinimapInformation.GatheringPoints"] = "Feature.MoreMinimapInformation.GatheringPoints",
            ["Feature.MoreMinimapInformation.HideKey"] = "Feature.MoreMinimapInformation.HideKey",
            ["Feature.MoreMinimapInformation.IconScale"] = "Feature.MoreMinimapInformation.IconScale",
            ["Feature.MoreMinimapInformation.Players"] = "Feature.MoreMinimapInformation.Players",
            ["Feature.MoreMinimapInformation.Players.Help"] = "Feature.MoreMinimapInformation.Players.Help",
            ["Feature.MoreMinimapInformation.PlayersOpacity"] = "Feature.MoreMinimapInformation.PlayersOpacity",
            ["Feature.MoreMinimapInformation.TreasureChests"] = "Feature.MoreMinimapInformation.TreasureChests"
        });

    public override string ModuleName => nameof(MoreMinimapInformation);

    private NativeMapOverlayController?      mapController;
    private AddonEventRegistry?              addonEvents;
    private ResNode?                         minimapRoot;
    private ResNode?                         minimapPlayerLayer;
    private ResNode?                         minimapOtherLayer;
    private ResNode?                         minimapFriendLayer;
    private bool                             areaMapOrderDirty;
    private IDalamudTextureWrap?             playerMarkerTexture;
    private readonly Dictionary<int, Marker> objectMarkers        = [];
    private readonly List<Marker>            aetherCurrentMarkers = [];
    private readonly Dictionary<uint, uint>  gatheringIcons       = [];
    private readonly HashSet<uint>           enemyHaters          = [];
    private readonly Dictionary<nint, byte>  hiddenEnemyNodes     = [];
    private List<AetherCurrentLocation>?     aetherCurrentLocations;
    private string                          aetherCurrentDataVersion = string.Empty;
    private Task?                           aetherCurrentTask;
    private uint                            aetherCurrentMapID;
    private uint                            aetherSelectedMapID;

    protected override void OnStart(FeatureLifetime activation)
    {
        activation.OnStopping(() => addonEvents?.Dispose());

        playerMarkerTexture = CreatePlayerMarkerTexture();
        activation.Add(playerMarkerTexture);
        mapController = new NativeMapOverlayController(DalamudServices.KeyState)
        {
            HideKey = config.HideKey
        };
        activation.Add(mapController);
        activation.OnStopping(mapController.Disable);
        if (config.AetherCurrents)
            activation.TrackStartup(aetherCurrentTask = LoadAetherCurrentsAsync(activation));
        UpdateMarkers(DalamudServices.Framework);
        mapController.Enable();
        addonEvents = new AddonEventRegistry(DalamudServices.AddonLifecycle);
        addonEvents.Register(AddonEvent.PreUpdate, MINIMAP_ADDON_NAME, OnMinimapPreUpdate);
        addonEvents.Register(AddonEvent.PostUpdate, MINIMAP_ADDON_NAME, OnMinimapUpdate);
        addonEvents.Register(AddonEvent.PreFinalize, MINIMAP_ADDON_NAME, OnMinimapFinalize);
        addonEvents.Register(AddonEvent.PreDraw, AREA_MAP_ADDON_NAME, OnAreaMapPreDraw);
        addonEvents.Register(AddonEvent.PreFinalize, AREA_MAP_ADDON_NAME, OnAreaMapFinalize);
        Activation.OnStopping(() => DalamudServices.Framework.Update -= UpdateMarkers);
        DalamudServices.Framework.Update += UpdateMarkers;

    }

    protected override unsafe void OnStop()
    {
        addonEvents = null;
        var unitManager = RaptureAtkUnitManager.Instance();
        RestoreNativeEnemyMarkers(unitManager is null ? null : (AddonNaviMap*)unitManager->GetAddonByName(MINIMAP_ADDON_NAME));
        NativeNodeDetach.DetachAndDispose(minimapRoot);
        minimapRoot         = null;
        minimapPlayerLayer  = null;
        minimapOtherLayer   = null;
        minimapFriendLayer  = null;
        areaMapOrderDirty   = false;
        mapController       = null;
        playerMarkerTexture = null;
        aetherCurrentTask     = null;
        aetherCurrentMapID    = 0;
        aetherSelectedMapID   = 0;
        nextObjectScanTick    = 0;
        lastObjectScanMapID   = 0;
        lastObjectScanCanShow = false;
        objectMarkers.Clear();
        aetherCurrentMarkers.Clear();
        gatheringIcons.Clear();
        enemyHaters.Clear();
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var friendsLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.Friends");
        var playersLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.Players");
        var enemiesLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.Enemies");
        var aetherCurrentsLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.AetherCurrents");
        var gatheringPointsLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.GatheringPoints");
        var treasureChestsLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.TreasureChests");
        var hideKeyLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.HideKey");
        var playersOpacityLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.PlayersOpacity");

        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var frameH = ImGui.GetFrameHeight();
        var sliderMinWidth = OmniTheme.Scale(96f);
        var hideKeySize = OmniControls.MeasureCombo(GetHideKeyName(config.HideKey), OmniTheme.Scale(140f));

        Span<Vector2> sizes =
        [
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(friendsLabel), OmniControls.HelpIconSize()]),
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(playersLabel), OmniControls.HelpIconSize()]),
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(enemiesLabel), OmniControls.HelpIconSize()]),
            OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(aetherCurrentsLabel), OmniControls.HelpIconSize()]),
            OmniControls.MeasureCheckbox(gatheringPointsLabel),
            OmniControls.MeasureCheckbox(treasureChestsLabel),
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(hideKeyLabel), hideKeySize], spacing),
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(playersOpacityLabel), new(sliderMinWidth, frameH)], spacing)
        ];

        var changed = false;
        var visualChanged = false;
        using (var table = OmniControls.SettingsTable(
                   "##moreMinimapInformation", sizes,
                   ["##friends", "##players", "##enemies", "##aetherCurrents", "##gatheringPoints", "##treasureChests", "##hideKey", "##playersOpacity"],
                   columnsPerRow: 4, flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
        {
            if (!table)
                return false;

            using var rowStyle = ImRaii.PushStyle(
                ImGuiStyleVar.FramePadding,
                new Vector2(
                    ImGui.GetStyle().FramePadding.X,
                    MathF.Max(0f, (OmniTheme.CheckboxSize() - ImGui.GetTextLineHeight()) * 0.5f)));
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var toggleChanged = OmniControls.Checkbox(friendsLabel, ref config.Friends);
            OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
            OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MoreMinimapInformation.Friends.Help"), referenceText: friendsLabel);

            ImGui.TableNextColumn();
            toggleChanged |= OmniControls.Checkbox(playersLabel, ref config.Players);
            OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
            OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MoreMinimapInformation.Players.Help"), referenceText: playersLabel);

            ImGui.TableNextColumn();
            toggleChanged |= OmniControls.Checkbox(enemiesLabel, ref config.Enemies);
            OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
            OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MoreMinimapInformation.Enemies.Help"), referenceText: enemiesLabel);

            ImGui.TableNextColumn();
            toggleChanged |= OmniControls.Checkbox(aetherCurrentsLabel, ref config.AetherCurrents);
            OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
            OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MoreMinimapInformation.AetherCurrents.Help"), referenceText: aetherCurrentsLabel);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            toggleChanged |= OmniControls.Checkbox(gatheringPointsLabel, ref config.GatheringPoints);
            ImGui.TableNextColumn();
            toggleChanged |= OmniControls.Checkbox(treasureChestsLabel, ref config.TreasureChests);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(hideKeyLabel);
            OmniControls.SameLineOrWrap(hideKeySize.X, spacing);
            using (var combo = OmniControls.Combo("##moreMapInformationHideKey", GetHideKeyName(config.HideKey),
                       MathF.Min(hideKeySize.X, MathF.Max(1f, ImGui.GetContentRegionAvail().X))))
            {
                if (combo)
                {
                    ReadOnlySpan<VirtualKey> hideKeys = [VirtualKey.SHIFT, VirtualKey.MENU, VirtualKey.CONTROL];
                    foreach (var key in hideKeys)
                    {
                        if (!ImGui.Selectable(GetHideKeyName(key), config.HideKey == key))
                            continue;

                        config.HideKey = key;
                        if (mapController is not null)
                            mapController.HideKey = key;
                        toggleChanged = true;
                    }
                }
            }

            ImGui.TableNextColumn();
            using (ImRaii.Disabled(!config.Players))
            {
                var opacityPercent = (int)MathF.Round(SanitizeOpacity(config.PlayersOpacity) * 100f);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(playersOpacityLabel);
                OmniControls.SameLineOrWrap(sliderMinWidth, spacing);
                if (OmniControls.SliderInt(
                        "##moreMapInformationPlayersOpacity",
                        ref opacityPercent,
                        MIN_OPACITY_PERCENT,
                        MAX_OPACITY_PERCENT,
                        "%d%%",
                        MathF.Max(1f, ImGui.GetContentRegionAvail().X)))
                {
                    config.PlayersOpacity = opacityPercent / 100f;
                    visualChanged         = true;
                }

                changed |= ImGui.IsItemDeactivatedAfterEdit();
            }

            changed       |= toggleChanged;
            visualChanged |= toggleChanged;
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextUnformatted(OmniLoc.Get(this, "Feature.MoreMinimapInformation.IconScale"));

        Span<Vector2> scaleSizes =
        [
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(friendsLabel), new(sliderMinWidth, frameH)], spacing),
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(playersLabel), new(sliderMinWidth, frameH)], spacing),
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(enemiesLabel), new(sliderMinWidth, frameH)], spacing),
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(aetherCurrentsLabel), new(sliderMinWidth, frameH)], spacing),
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(gatheringPointsLabel), new(sliderMinWidth, frameH)], spacing),
            OmniControls.MeasureGroup([OmniTextMeasurements.Measure(treasureChestsLabel), new(sliderMinWidth, frameH)], spacing)
        ];
        using (var scaleTable = OmniControls.SettingsTable(
                   "##moreMinimapInformationScales", scaleSizes,
                   ["##friendsScale", "##playersScale", "##enemiesScale", "##aetherCurrentsScale", "##gatheringPointsScale", "##treasureChestsScale"],
                   columnsPerRow: 3, flags: ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoPadOuterX))
        {
            if (scaleTable)
            {
                ImGui.TableNextRow();
                changed |= DrawScaleSlider(friendsLabel, "##moreMapFriendsScale", config.Friends, ref config.FriendsScale, sliderMinWidth, spacing, ref visualChanged);
                changed |= DrawScaleSlider(playersLabel, "##moreMapPlayersScale", config.Players, ref config.PlayersScale, sliderMinWidth, spacing, ref visualChanged, DEFAULT_PLAYERS_SCALE);
                changed |= DrawScaleSlider(enemiesLabel, "##moreMapEnemiesScale", config.Enemies, ref config.EnemiesScale, sliderMinWidth, spacing, ref visualChanged);

                ImGui.TableNextRow();
                changed |= DrawScaleSlider(aetherCurrentsLabel, "##moreMapAetherCurrentsScale", config.AetherCurrents, ref config.AetherCurrentsScale, sliderMinWidth, spacing, ref visualChanged);
                changed |= DrawScaleSlider(gatheringPointsLabel, "##moreMapGatheringPointsScale", config.GatheringPoints, ref config.GatheringPointsScale, sliderMinWidth, spacing, ref visualChanged);
                changed |= DrawScaleSlider(treasureChestsLabel, "##moreMapTreasureChestsScale", config.TreasureChests, ref config.TreasureChestsScale, sliderMinWidth, spacing, ref visualChanged);
            }
        }

        if (visualChanged)
        {
            nextObjectScanTick = 0;
            UpdateAetherCurrentSizes();
        }
        if (changed && config.AetherCurrents && mapController is not null &&
            aetherCurrentLocations is null && aetherCurrentTask is not { IsCompleted: false })
            Activation.Track(aetherCurrentTask = LoadAetherCurrentsAsync(Activation));

        return changed;
    }

    private static bool DrawScaleSlider
    (
        string    label,
        string    id,
        bool      enabled,
        ref float scale,
        float     sliderMinWidth,
        float     spacing,
        ref bool  visualChanged,
        float     defaultScale = 1f
    )
    {
        ImGui.TableNextColumn();
        using var disabled = ImRaii.Disabled(!enabled);
        var percent = (int)MathF.Round(SanitizeScale(scale, defaultScale) * 100f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        OmniControls.SameLineOrWrap(sliderMinWidth, spacing);
        if (OmniControls.SliderInt(
                id,
                ref percent,
                MIN_SCALE_PERCENT,
                MAX_SCALE_PERCENT,
                "%d%%",
                MathF.Max(1f, ImGui.GetContentRegionAvail().X)))
        {
            scale         = percent / 100f;
            visualChanged = true;
        }

        return ImGui.IsItemDeactivatedAfterEdit();
    }

    private static float SanitizeScale(float value, float defaultScale = 1f) =>
        float.IsFinite(value) && value > 0f
            ? Math.Clamp(value, MIN_SCALE_PERCENT / 100f, MAX_SCALE_PERCENT / 100f)
            : defaultScale;

    private static float SanitizeOpacity(float value) =>
        float.IsFinite(value) && value > 0f
            ? Math.Clamp(value, MIN_OPACITY_PERCENT / 100f, MAX_OPACITY_PERCENT / 100f)
            : 1f;

    private static string GetHideKeyName(VirtualKey key) => key switch
    {
        VirtualKey.MENU => "Alt",
        VirtualKey.CONTROL => "Ctrl",
        _ => "Shift"
    };

    public sealed class Settings
    {
        public bool       Friends              = true;
        public bool       Players;
        public bool       Enemies;
        public bool       AetherCurrents       = true;
        public bool       GatheringPoints      = true;
        public bool       TreasureChests       = true;
        public VirtualKey HideKey              = VirtualKey.SHIFT;
        public float      FriendsScale         = 1f;
        public float      PlayersScale         = DEFAULT_PLAYERS_SCALE;
        public float      EnemiesScale         = 1f;
        public float      AetherCurrentsScale  = 1f;
        public float      GatheringPointsScale = 1f;
        public float      TreasureChestsScale  = 1f;
        public float      PlayersOpacity       = 1f;
    }

    #region 常量

    private const string AREA_MAP_ADDON_NAME    = "AreaMap";
    private const string MINIMAP_ADDON_NAME     = "_NaviMap";
    private const uint   ENEMY_ICON_ID          = 60422;
    private const float  PLAYER_BASE_SIZE       = 16f;
    private const float  DEFAULT_PLAYERS_SCALE  = 0.7f;
    private const float  ENEMY_BASE_SIZE        = 48f;
    private const float  WORLD_MARKER_BASE_SIZE = 24f;
    private const int    MIN_SCALE_PERCENT      = 25;
    private const int    MAX_SCALE_PERCENT      = 200;
    private const int    MIN_OPACITY_PERCENT    = 10;
    private const int    MAX_OPACITY_PERCENT    = 100;

    #endregion
}
