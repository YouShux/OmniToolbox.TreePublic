using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Interop.Windows.Helpers;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe class AutoQTE : OmniModuleBase
{
    // 动态演练结束后的短暂窗口内屏蔽副本按键输入，防止空格连带触发跳跃或确认。
    private const long INPUT_COOLDOWN_MILLISECONDS = 1_000;

    private long blockInputUntil;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Combat
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "AutoQTETitle",
            ["Description"] = "AutoQTEDescription"
        });

    protected override void OnStart(FeatureLifetime activation)
    {
        blockInputUntil = 0;

        var framework = FrameworkManager.Instance();
        var input = InputIDManager.Instance();
        activation.OnStopping(() => framework.Unreg(OnFrameworkUpdate));
        activation.OnStopping(() => input.UnregPrePressed(OnPreInputPressed));

        if (!input.RegPrePressed(OnPreInputPressed) ||
            !framework.Reg(OnFrameworkUpdate))
            throw new InvalidOperationException("Auto QTE registration failed.");
    }

    protected override void OnStop() => blockInputUntil = 0;

    private void OnPreInputPressed
    (
        ref bool?   overrideResult,
        ref InputId id
    )
    {
        if (GameState.ContentFinderCondition != 0 && Environment.TickCount64 < blockInputUntil)
            overrideResult = false;
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (!IsEnabled || Activation.IsStopping || DalamudServices.IsUnloading || !DalamudServices.ClientState.IsLoggedIn)
            return;

        var atkModule = RaptureAtkModule.Instance();
        if (atkModule == null || !atkModule->QTEActive)
            return;

        blockInputUntil = Environment.TickCount64 + INPUT_COOLDOWN_MILLISECONDS;
        KeyEmulationHelper.SendKeypress((int)VirtualKey.SPACE);

        var stage = AtkStage.Instance();
        if (stage != null)
            stage->ClearFocus();
    }
}
