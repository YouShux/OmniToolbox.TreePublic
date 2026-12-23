using BattleNpcSubKind = Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind;
using TerritoryIntendedUse = FFXIVClientStructs.FFXIV.Client.Enums.TerritoryIntendedUse;
using ClientObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;
using OmniModuleBase = OmniToolbox.Common.Module.Abstractions.OmniModuleBase;

namespace OmniToolbox.TreePublic;

public sealed class AutoHideModelConfig
{
    public AutoHideUnitConfig Players { get; set; } = new()
    {
        ShowParty = true,
        ShowFriends = true,
        ShowFreeCompany = true,
        ShowDead = true
    };

    public AutoHideUnitConfig Pets { get; set; } = new()
    {
        HideAll = true,
        ShowParty = true,
        ShowFriends = true,
        ShowFreeCompany = true
    };

    public AutoHideUnitConfig Beasts { get; set; } = new()
    {
        HideAll = true,
        ShowParty = true,
        ShowFriends = true,
        ShowFreeCompany = true
    };

    public AutoHideUnitConfig Chocobos { get; set; } = new()
    {
        HideAll = true,
        ShowParty = true,
        ShowFriends = true,
        ShowFreeCompany = true
    };

    public AutoHideUnitConfig Minions { get; set; } = new()
    {
        HideAll = true,
        ShowParty = true,
        ShowFriends = true,
        ShowFreeCompany = true
    };

    public bool IncludeSelf { get; set; }

    public bool HideGroundHealingEffects { get; set; } = true;

    public bool ShowTargetOfTarget { get; set; } = true;

    public bool ReduceOnScreenPlayers { get; set; } = true;

    public bool HideUnimportantNpcs { get; set; } = true;

    public bool HideSmallHouses { get; set; }

    public bool HideMediumHouses { get; set; }

    public bool HideLargeHouses { get; set; }

    public bool HideYardObjects { get; set; } = true;
}
