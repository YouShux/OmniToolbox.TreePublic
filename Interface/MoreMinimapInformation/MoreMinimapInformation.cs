using OmniToolbox.UI.Widgets;
using System.Threading.Tasks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Client.UI;
using AddonToolkit.Nodes;
using OmenTools;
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
            ["Feature.MoreMinimapInformation.Players"] = "Feature.MoreMinimapInformation.Players",
            ["Feature.MoreMinimapInformation.Players.Help"] = "Feature.MoreMinimapInformation.Players.Help",
            ["Feature.MoreMinimapInformation.TreasureChests"] = "Feature.MoreMinimapInformation.TreasureChests"
        });

    public override string ModuleName => nameof(MoreMinimapInformation);

    private NativeMapOverlayController?      mapController;
    private AddonEventRegistry?              addonEvents;
    private ResNode?                         minimapRoot;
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
        ReadOnlySpan<string> keys = ["Friends", "Players", "Enemies", "AetherCurrents", "GatheringPoints", "TreasureChests"];
        Span<Vector2> sizes = stackalloc Vector2[keys.Length + 1];
        for (var index = 0; index < keys.Length; index++)
        {
            sizes[index] = OmniControls.MeasureCheckbox(OmniLoc.Get(this, $"Feature.MoreMinimapInformation.{keys[index]}"));
            if (index < 4)
                sizes[index] = OmniControls.MeasureGroup([sizes[index], OmniControls.HelpIconSize()]);
        }
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var hideKeyLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.HideKey");
        var hideKeySize = OmniControls.MeasureCombo(GetHideKeyName(config.HideKey), OmniTheme.Scale(140f));
        sizes[^1] = OmniControls.MeasureGroup([OmniTextMeasurements.Measure(hideKeyLabel), hideKeySize], spacing);

        using var table = OmniControls.SettingsTable(
            "##moreMinimapInformation", sizes,
            ["##friends", "##players", "##enemies", "##aetherCurrents", "##gatheringPoints", "##treasureChests", "##hideKey"],
            columnsPerRow: 4, flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
        if (!table)
            return false;

        using var rowStyle = ImRaii.PushStyle(
            ImGuiStyleVar.FramePadding,
            new Vector2(
                ImGui.GetStyle().FramePadding.X,
                MathF.Max(0f, (OmniTheme.CheckboxSize() - ImGui.GetTextLineHeight()) * 0.5f)));
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var friendsLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.Friends");
        var changed = OmniControls.Checkbox(friendsLabel, ref config.Friends);
        OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MoreMinimapInformation.Friends.Help"), referenceText: friendsLabel);

        ImGui.TableNextColumn();
        var playersLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.Players");
        changed |= OmniControls.Checkbox(playersLabel, ref config.Players);
        OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MoreMinimapInformation.Players.Help"), referenceText: playersLabel);

        ImGui.TableNextColumn();
        var enemiesLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.Enemies");
        changed |= OmniControls.Checkbox(enemiesLabel, ref config.Enemies);
        OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MoreMinimapInformation.Enemies.Help"), referenceText: enemiesLabel);

        ImGui.TableNextColumn();
        var aetherCurrentsLabel = OmniLoc.Get(this, "Feature.MoreMinimapInformation.AetherCurrents");
        changed |= OmniControls.Checkbox(aetherCurrentsLabel, ref config.AetherCurrents);
        OmniControls.SameLineOrWrap(OmniControls.HelpIconSize().X);
        OmniControls.HelpIcon(OmniLoc.Get(this, "Feature.MoreMinimapInformation.AetherCurrents.Help"), referenceText: aetherCurrentsLabel);

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox(OmniLoc.Get(this, "Feature.MoreMinimapInformation.GatheringPoints"), ref config.GatheringPoints);
        ImGui.TableNextColumn();
        changed |= OmniControls.Checkbox(OmniLoc.Get(this, "Feature.MoreMinimapInformation.TreasureChests"), ref config.TreasureChests);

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
                    changed = true;
                }
            }
        }
        if (changed)
            nextObjectScanTick = 0;
        if (changed && config.AetherCurrents && mapController is not null &&
            aetherCurrentLocations is null && aetherCurrentTask is not { IsCompleted: false })
            Activation.Track(aetherCurrentTask = LoadAetherCurrentsAsync(Activation));

        return changed;
    }

    private static string GetHideKeyName(VirtualKey key) => key switch
    {
        VirtualKey.MENU => "Alt",
        VirtualKey.CONTROL => "Ctrl",
        _ => "Shift"
    };

    public sealed class Settings
    {
        public bool       Friends         = true;
        public bool       Players;
        public bool       Enemies;
        public bool       AetherCurrents  = true;
        public bool       GatheringPoints = true;
        public bool       TreasureChests  = true;
        public VirtualKey HideKey         = VirtualKey.SHIFT;
    }

    #region 常量

    private const string MINIMAP_ADDON_NAME = "_NaviMap";
    private const uint   ENEMY_ICON_ID      = 60422;

    #endregion
}
