using System.Globalization;
using OmniToolbox.Game.Crafting;
using OmniToolbox.Game.Crafting.SirenCraft;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoIshgardRestoration
{
    private bool craftStartedByModule;

    private int craftCycleStartingItemCount;

    private void StartCraftingCycle
    (
        RecipeOption recipe,
        string       reason
    )
    {
        if (TryBeginAutoScripPurchase()) return;

        var snapshot = ReadInventory(recipe.ItemID);
        if (ShouldStop(snapshot, ReadSkybuildersScrips(), out var stopReason))
        {
            BeginSubmission(stopReason);
            return;
        }

        if (!OmniCraftService.IsAvailable)
        {
            FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanUnavailable"));
            return;
        }

        if (OmniCraftService.IsBusy)
        {
            FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanBusy"));
            return;
        }

        craftCycleStartingItemCount = snapshot.ItemCount;
        var craftRequest = new OmniCraftRequest
        {
            RecipeID                  = recipe.RecipeID,
            Count                     = 9999,
            Goal                      = CraftGoal.Best,
            RequireHQ                 = false,
            HQMaterialPolicy          = CraftHQMaterialPolicy.AutoMinimal,
            SpecialistPolicy          = CraftSpecialistPolicy.ExpertOnly,
            Owner                     = nameof(AutoIshgardRestoration),
            ShouldStopBeforeNextCraft = () => ShouldStop(ReadInventory(recipe.ItemID), ReadSkybuildersScrips(), out _)
        };
        if (!OmniCraftService.TryStart(craftRequest, out _))
        {
            FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanUnavailable"));
            return;
        }

        craftStartedByModule = true;
        EnterPhase(AutomationPhase.WaitArtisanStart);
        status = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanStarting"), reason, recipe.ItemName);
    }

    private void RequestArtisanStop()
    {
        if (!craftStartedByModule)
        {
            return;
        }

        OmniCraftService.RequestStop();
    }

    private void CompleteArtisanCycle() =>
        craftStartedByModule = false;

    private void StopOwnedArtisan()
    {
        RequestArtisanStop();
        craftStartedByModule = false;
    }
}
