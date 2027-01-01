using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using Lumina.Excel.Sheets;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Info.Game.Enums;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed class AutoFateSync : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new() { Category = ModuleCategory.Daily };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "Feature.AutoFateSync.Title",
            ["Description"] = "Feature.AutoFateSync.Description"
        });

    private ushort currentFateID;
    private bool syncedInCurrentFate;
    private long nextSyncAttempt;

    public Func<bool>? IsAutomationRunning { get; set; }

    protected override void OnStart(FeatureLifetime activation)
    {
        SetCurrentFate(0);
        var framework = FrameworkManager.Instance();
        if (!framework.Reg(OnUpdate, 100))
            throw new InvalidOperationException("FATE level sync update registration failed.");
        activation.OnStopping(() => framework.Unreg(OnUpdate));

        var executeCommand = ExecuteCommandManager.Instance();
        if (!executeCommand.RegPost(OnPostExecuteCommand))
            throw new InvalidOperationException("FATE level sync command hook registration failed.");
        activation.OnStopping(() => executeCommand.Unreg(OnPostExecuteCommand));
    }

    private unsafe void OnUpdate(IFramework framework)
    {
        if (!IsEnabled || Activation.IsStopping) return;

        var condition = DalamudServices.Condition;
        if (!DalamudServices.ClientState.IsLoggedIn || condition.IsBetweenAreas ||
            DalamudServices.ObjectTable.LocalPlayer is null)
        {
            SetCurrentFate(0);
            return;
        }

        var manager = FateManager.Instance();
        var fate = manager == null ? null : manager->CurrentFate;
        if (fate == null || fate->FateId == 0 || fate->State is not (FateState.Preparing or FateState.Running))
        {
            SetCurrentFate(0);
            return;
        }

        if (currentFateID != fate->FateId)
            SetCurrentFate(fate->FateId);
        if (syncedInCurrentFate)
            return;
        if (manager->IsSyncedToFate(fate))
        {
            syncedInCurrentFate = true;
            return;
        }
        if (IsAutomationRunning?.Invoke() == true)
        {
            nextSyncAttempt = 0;
            return;
        }
        if (TargetManager.Target is IBattleNPC { IsDead: false } target && target.FateID == currentFateID)
            EnsureTargetLevel(target, ref nextSyncAttempt, out _);
    }

    private unsafe void OnPostExecuteCommand(ExecuteCommandFlag command, uint param1, uint param2, uint param3, uint param4)
    {
        if (!IsEnabled || Activation.IsStopping) return;
        // 避免两次轮询间隔内同步后立即手动取消同步时被再次强制同步。
        if (command != ExecuteCommandFlag.SyncToFateLevel || param2 != 0 ||
            currentFateID == 0 || param1 != currentFateID)
            return;

        var manager = FateManager.Instance();
        var fate = manager == null ? null : manager->CurrentFate;
        if (fate == null || fate->FateId != currentFateID)
            SetCurrentFate(0);
        else
            syncedInCurrentFate = true;
    }

    // 自动流程直接使用同一同步逻辑，无需启用面向手动战斗的模块。
    public static unsafe bool EnsureTargetLevel(IBattleNPC target, ref long nextAttempt, out bool requested)
    {
        requested = false;
        var fateID = target.FateID;
        if (fateID == 0) return true;
        var condition = DalamudServices.Condition;
        var manager = FateManager.Instance();
        if (manager == null || !DalamudServices.ClientState.IsLoggedIn || condition.IsBetweenAreas ||
            DalamudServices.ObjectTable.LocalPlayer is not { } player)
            return false;

        var fate = manager->GetFateById(fateID);
        if (fate == null || fate->State is not (FateState.Preparing or FateState.Running) || fate->MaxLevel == 0)
            return false;
        if (!NeedsLevelSync(fate, player) || manager->IsSyncedToFate(fate))
            return true;
        if (manager->GetCurrentFateId() != fateID || condition.IsOnMount ||
            condition[ConditionFlag.InFlight] || condition[ConditionFlag.Unconscious] ||
            (fate->RequiredClassJobCategory != 0 &&
             !ClassJobCategory.IsClassJobInCategory(player.ClassJob.RowId, fate->RequiredClassJobCategory)))
            return false;

        var now = Environment.TickCount64;
        if (now >= nextAttempt)
        {
            nextAttempt = now + 1_000;
            FateCommand.SyncLevel(fateID);
            requested = true;
        }
        return false;
    }

    private static unsafe bool NeedsLevelSync(FateContext* fate, IPlayerCharacter player) =>
        fate->FateMode switch
        {
            0 or 2 or 4 => player.Level > fate->MaxLevel,
            1 or 3      => player.ForayLevel > fate->MaxLevel,
            _           => false
        };

    private void SetCurrentFate(ushort fateID)
    {
        currentFateID = fateID;
        syncedInCurrentFate = false;
        nextSyncAttempt = 0;
    }
}
