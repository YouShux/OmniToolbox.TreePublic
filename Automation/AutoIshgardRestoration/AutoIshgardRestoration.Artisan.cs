using System.Globalization;
using OmniToolbox.Game.IPC;

namespace OmniToolbox.TreePublic;

public sealed partial class AutoIshgardRestoration
{
    private ArtisanIPC.StopRequestState artisanStopState;

    private bool artisanStartedByModule;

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

        if (!ArtisanIPC.IsAvailable())
        {
            FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanUnavailable"));
            return;
        }

        if (ArtisanIPC.IsBusy())
        {
            FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanBusy"));
            return;
        }

        if (!artisanStopState.CaptureAndClear())
        {
            FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanUnavailable"));
            return;
        }

        craftCycleStartingItemCount = snapshot.ItemCount;
        if (!ArtisanIPC.TryCraftItem((ushort)recipe.RecipeID, 9999))
        {
            FailAutomation(OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanUnavailable"));
            return;
        }

        artisanStartedByModule = true;
        EnterPhase(AutomationPhase.WaitArtisanStart);
        status = string.Format(CultureInfo.InvariantCulture, OmniLoc.Get(this, "Feature.AutoIshgardRestoration.UI.ArtisanStarting"), reason, recipe.ItemName);
    }

    private void RequestArtisanStop()
    {
        if (!artisanStartedByModule)
        {
            return;
        }

        artisanStopState.RequestStop();
    }

    private void CompleteArtisanCycle()
    {
        artisanStartedByModule = false;
        artisanStopState.Restore();
    }

    private void StopOwnedArtisan()
    {
        RequestArtisanStop();
        artisanStartedByModule = false;
        if (!ArtisanIPC.IsBusyOrUnknown())
        {
            artisanStopState.Restore();
        }
    }
}
