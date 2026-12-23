using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Items;
using OmniToolbox.UI.Theme;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed partial class RealItemIcon
(
    RealItemIconConfig       config,
    IInventorySnapshotReader inventoryService
) : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Item,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "RealItemIconTitle",
            ["Description"] = "RealItemIconDescription",
            ["Feature.RealItemIcon.Scope"] = "Feature.RealItemIcon.Scope",
            ["Feature.RealItemIcon.RealIcons"] = "Feature.RealItemIcon.RealIcons",
            ["Feature.RealItemIcon.Shops"] = "Feature.RealItemIcon.Shops",
            ["Feature.RealItemIcon.Inventory"] = "Feature.RealItemIcon.Inventory",
            ["Feature.RealItemIcon.Saddlebag"] = "Feature.RealItemIcon.Saddlebag",
            ["Feature.RealItemIcon.Retainer"] = "Feature.RealItemIcon.Retainer",
            ["Feature.RealItemIcon.RetainerMarket"] = "Feature.RealItemIcon.RetainerMarket",
            ["Feature.RealItemIcon.FreeCompanyChest"] = "Feature.RealItemIcon.FreeCompanyChest",
            ["Feature.RealItemIcon.Mail"] = "Feature.RealItemIcon.Mail",
            ["Feature.RealItemIcon.MarketBoard"] = "Feature.RealItemIcon.MarketBoard",
            ["Feature.RealItemIcon.ItemTooltip"] = "Feature.RealItemIcon.ItemTooltip",
            ["Feature.RealItemIcon.TryonGlasses"] = "Feature.RealItemIcon.TryonGlasses",
            ["Feature.RealItemIcon.FacewearGlasses"] = "Feature.RealItemIcon.FacewearGlasses",
            ["Feature.RealItemIcon.Hairstyles"] = "Feature.RealItemIcon.Hairstyles",
            ["Feature.RealItemIcon.MountWhistles"] = "Feature.RealItemIcon.MountWhistles",
            ["Feature.RealItemIcon.EmoteBooks"] = "Feature.RealItemIcon.EmoteBooks",
            ["Feature.RealItemIcon.Desynthesis"] = "Feature.RealItemIcon.Desynthesis",
            ["Feature.RealItemIcon.Repair"] = "Feature.RealItemIcon.Repair",
            ["Feature.RealItemIcon.GrandCompanySupply"] = "Feature.RealItemIcon.GrandCompanySupply"
        });

    public override string ModuleName => nameof(RealItemIcon);

    private RealItemIconNativeUI? nativeUI;

    protected override void OnStart(FeatureLifetime activation)
    {
        nativeUI = new(config, inventoryService);
        activation.Add(DisposeNativeUI);
    }

    protected override void OnStop() => DisposeNativeUI();

    public override bool ResetSettings()
    {
        var defaults = new RealItemIconConfig();
        config.Shops            = defaults.Shops;
        config.Inventory        = defaults.Inventory;
        config.Saddlebag        = defaults.Saddlebag;
        config.Retainer         = defaults.Retainer;
        config.RetainerMarket   = defaults.RetainerMarket;
        config.FreeCompanyChest = defaults.FreeCompanyChest;
        config.Mail             = defaults.Mail;
        config.MarketBoard      = defaults.MarketBoard;
        config.ItemTooltip      = defaults.ItemTooltip;
        config.TryonGlasses     = defaults.TryonGlasses;
        config.FacewearGlasses  = defaults.FacewearGlasses;
        config.Hairstyles       = defaults.Hairstyles;
        config.MountWhistles      = defaults.MountWhistles;
        config.EmoteBooks         = defaults.EmoteBooks;
        config.Desynthesis        = defaults.Desynthesis;
        config.Repair             = defaults.Repair;
        config.GrandCompanySupply = defaults.GrandCompanySupply;
        nativeUI?.OnConfigurationChanged();
        return true;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var changed = DrawScopeSettings();
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
        changed |= DrawRealIconSettings();
        if (changed)
        {
            nativeUI?.OnConfigurationChanged();
        }

        return changed;
    }

    private void DisposeNativeUI()
    {
        var ui = nativeUI;
        nativeUI = null;
        ui?.Dispose();
    }

    private bool DrawScopeSettings()
    {
        OmniControls.SectionLabel(OmniLoc.Get(this, "Feature.RealItemIcon.Scope"));
        ImGui.Spacing();
        return DrawCheckboxGrid(
            "##realItemIconScopeSettings",
            "scope",
            [
                new("Feature.RealItemIcon.Shops", "realItemIconShops", config.Shops, value => config.Shops = value),
                new("Feature.RealItemIcon.Inventory", "realItemIconInventory", config.Inventory, value => config.Inventory = value),
                new("Feature.RealItemIcon.Saddlebag", "realItemIconSaddlebag", config.Saddlebag, value => config.Saddlebag = value),
                new("Feature.RealItemIcon.Retainer", "realItemIconRetainer", config.Retainer, value => config.Retainer = value),
                new("Feature.RealItemIcon.RetainerMarket", "realItemIconRetainerMarket", config.RetainerMarket, value => config.RetainerMarket = value),
                new("Feature.RealItemIcon.FreeCompanyChest", "realItemIconFreeCompanyChest", config.FreeCompanyChest, value => config.FreeCompanyChest = value),
                new("Feature.RealItemIcon.Mail", "realItemIconMail", config.Mail, value => config.Mail = value),
                new("Feature.RealItemIcon.MarketBoard", "realItemIconMarketBoard", config.MarketBoard, value => config.MarketBoard = value),
                new("Feature.RealItemIcon.ItemTooltip", "realItemIconItemTooltip", config.ItemTooltip, value => config.ItemTooltip = value),
                new("Feature.RealItemIcon.TryonGlasses", "realItemIconTryonGlasses", config.TryonGlasses, value => config.TryonGlasses = value),
                new("Feature.RealItemIcon.Desynthesis", "realItemIconDesynthesis", config.Desynthesis, value => config.Desynthesis = value),
                new("Feature.RealItemIcon.Repair", "realItemIconRepair", config.Repair, value => config.Repair = value),
                new("Feature.RealItemIcon.GrandCompanySupply", "realItemIconGrandCompanySupply", config.GrandCompanySupply, value => config.GrandCompanySupply = value)
            ]);
    }

    private bool DrawRealIconSettings()
    {
        OmniControls.SectionLabel(OmniLoc.Get(this, "Feature.RealItemIcon.RealIcons"));
        ImGui.Spacing();
        return DrawCheckboxGrid(
            "##realItemIconTypeSettings",
            "iconType",
            [
                new("Feature.RealItemIcon.FacewearGlasses", "realItemIconFacewearGlasses", config.FacewearGlasses, value => config.FacewearGlasses = value),
                new("Feature.RealItemIcon.Hairstyles", "realItemIconHairstyles", config.Hairstyles, value => config.Hairstyles = value),
                new("Feature.RealItemIcon.MountWhistles", "realItemIconMountWhistles", config.MountWhistles, value => config.MountWhistles = value),
                new("Feature.RealItemIcon.EmoteBooks", "realItemIconEmoteBooks", config.EmoteBooks, value => config.EmoteBooks = value)
            ]);
    }

    private bool DrawCheckboxGrid
    (
        string                       tableID,
        string                       columnPrefix,
        ReadOnlySpan<CheckboxOption> options
    )
    {
        var minimumWidth = 0f;
        for (var index = 0; index < options.Length; index++)
        {
            minimumWidth = MathF.Max(
                minimumWidth,
                OmniControls.MeasureCheckbox(OmniLoc.Get(this, options[index].LabelKey)).X);
        }

        var columns = OmniControls.ColumnsThatFit(4, minimumWidth);
        using var table = ImRaii.Table(
            tableID,
            columns,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f));
        if (!table)
        {
            return false;
        }

        for (var column = 0; column < columns; column++)
        {
            ImGui.TableSetupColumn($"##{columnPrefix}{column + 1}", ImGuiTableColumnFlags.WidthStretch, 1f);
        }

        var changed = false;
        for (var index = 0; index < options.Length; index++)
        {
            if (index % columns == 0)
            {
                ImGui.TableNextRow();
            }

            ImGui.TableNextColumn();
            var option = options[index];
            var value = option.Value;
            if (OmniControls.Checkbox($"{OmniLoc.Get(this, option.LabelKey)}##{option.ControlID}", ref value))
            {
                option.Apply(value);
                changed = true;
            }
        }

        return changed;
    }

    private readonly record struct CheckboxOption
    (
        string       LabelKey,
        string       ControlID,
        bool         Value,
        Action<bool> Apply
    );
}
