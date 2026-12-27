namespace OmniToolbox.TreePublic;

public sealed partial class MacroRedirection
{
    private bool acrRedirectionDisabled;
    private bool acrExecuting;

    private void RegisterIPC(FeatureLifetime activation)
    {
        var pluginInterface = DalamudServices.PluginInterface;

        var retargetedActions = pluginInterface.GetIpcProvider<uint[]>("MacroRedirection.RetargetedActions");
        retargetedActions.RegisterFunc(GetRetargetedActions);
        activation.Add(retargetedActions.UnregisterFunc);

        var isActionRetargeted = pluginInterface.GetIpcProvider<uint, bool>("MacroRedirection.IsActionRetargeted");
        isActionRetargeted.RegisterFunc(IsActionRetargeted);
        activation.Add(isActionRetargeted.UnregisterFunc);

        var getActionTargets = pluginInterface.GetIpcProvider<uint, string[]>("MacroRedirection.GetActionTargets");
        getActionTargets.RegisterFunc(GetActionTargets);
        activation.Add(getActionTargets.UnregisterFunc);

        var ping = pluginInterface.GetIpcProvider<string>("MacroRedirection.Ping");
        ping.RegisterFunc(GetVersionString);
        activation.Add(ping.UnregisterFunc);

        var openConfig = pluginInterface.GetIpcProvider<object?>("MacroRedirection.OpenConfig");
        openConfig.RegisterFunc(() =>
        {
            OpenConfigWindow();
            return null;
        });
        activation.Add(openConfig.UnregisterFunc);

        var setACRDisabled = pluginInterface.GetIpcProvider<bool, bool>("MacroRedirection.SetACRRedirectionDisabled");
        setACRDisabled.RegisterFunc(disabled =>
        {
            acrRedirectionDisabled = disabled;
            return true;
        });
        activation.Add(setACRDisabled.UnregisterFunc);

        var setACRExecuting = pluginInterface.GetIpcProvider<bool, bool>("MacroRedirection.SetACRExecuting");
        setACRExecuting.RegisterFunc(executing =>
        {
            acrExecuting = executing;
            return true;
        });
        activation.Add(setACRExecuting.UnregisterFunc);
    }

    private string GetVersionString() =>
        typeof(MacroRedirection).Assembly.GetName().Version?.ToString() ?? string.Empty;

    private uint[] GetRetargetedActions()
    {
        var actionIDs = new HashSet<uint>();
        foreach (var entry in config.Redirections)
        {
            actionIDs.Add(entry.ActionID);
        }

        return [.. actionIDs];
    }

    private bool IsActionRetargeted(uint actionID) =>
        config.Redirections.Any(entry => entry.ActionID == actionID);

    private string[] GetActionTargets(uint actionID)
    {
        var entry = config.Redirections.FirstOrDefault(item => item.ActionID == actionID);
        if (entry is null)
        {
            return [];
        }

        var result = new string[entry.TargetPriority.Count];
        for (var index = 0; index < entry.TargetPriority.Count; index++)
        {
            result[index] = ToExternalTargetName(entry.TargetPriority[index]);
        }

        return result;
    }
}
