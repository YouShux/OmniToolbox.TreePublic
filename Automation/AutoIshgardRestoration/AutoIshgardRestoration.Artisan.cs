using System.Globalization;
using OmniToolbox.Game.Crafting;
using OmniToolbox.Game.Crafting.SirenCraft;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoIshgardRestoration
{
    private bool craftStartedByModule;

    private string craftOperationID = string.Empty;

    private int craftCycleStartingItemCount;

    private string FormatCraftFailure(string? code) =>
        string.IsNullOrWhiteSpace(code)
            ? OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanUnavailable")
            : PluginDependencies.DescribeFailure(code) ?? code;

    private void StartCraftingCycle
    (
        RecipeOption recipe,
        string       reason
    )
    {
        if (TryBeginAutoScripPurchase(recipe)) return;

        var snapshot = ReadInventory(recipe.ItemID);
        if (ShouldStop(recipe, snapshot, ReadSkybuildersScrips(), out var stopReason))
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

        var maxCraftable = OmniCraftService.GetMaxCraftable(recipe.RecipeID);
        if (maxCraftable <= 0)
        {
            if (snapshot.ItemCount > 0)
            {
                BeginSubmission(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.ArtisanCycleEnded"));
                return;
            }

            if (turnInGeneration > 0)
                CompleteAutomation(string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.CannotContinueCrafting"), recipe.ItemName));
            else
                FailAutomation(FormatCraftFailure("materials_insufficient"));
            return;
        }

        craftCycleStartingItemCount = snapshot.ItemCount;
        var batchCount = Math.Min(maxCraftable, Math.Max(1, snapshot.FreeSlots - MIN_FREE_SLOTS));
        var craftRequest = new OmniCraftRequest
        {
            RecipeID                  = recipe.RecipeID,
            Count                     = batchCount,
            Goal                      = CraftGoal.Best,
            RequireHQ                 = false,
            HQMaterialPolicy          = CraftHQMaterialPolicy.AutoMinimal,
            Owner                     = nameof(AutoIshgardRestoration),
            ShouldStopBeforeNextCraft = () => ShouldStop(recipe, ReadInventory(recipe.ItemID), ReadSkybuildersScrips(), out _)
        };
        if (!OmniCraftService.TryStart(craftRequest, out var operationID, out var startError))
        {
            FailAutomation(FormatCraftFailure(startError));
            return;
        }

        craftOperationID     = operationID;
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

    private void CompleteArtisanCycle()
    {
        craftStartedByModule = false;
        craftOperationID     = string.Empty;
    }

    private void StopOwnedArtisan()
    {
        RequestArtisanStop();
        craftStartedByModule = false;
        craftOperationID     = string.Empty;
    }
}
