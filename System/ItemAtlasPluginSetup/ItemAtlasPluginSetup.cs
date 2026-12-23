using System.Threading;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using OmenTools.OmenService;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Notifications;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

/// <summary>
///     树树妙妙屋公开模块（无需验证即可使用）：
///     按需配置物品百科前置插件（Navex / Artisan / AutoHook），
///     行为与「一键切换寻路插件」一致：补齐库链、清理冲突/旧版或损坏实例、按最新版安装更新并启用。
/// </summary>
[ModuleApiVersion(1)]
public sealed class ItemAtlasPluginSetup
(
    ItemAtlasPluginSetup.Settings config,
    Action                        saveConfig,
    AutoLogin                     autoLogin
) : OmniModuleBase
{
    private readonly DalamudItemAtlasPluginBridge bridge = new();
    private readonly List<string>                logs   = [];
    private readonly object                      logLock = new();

    private ItemAtlasPluginSnapshot[] cachedSnapshots = [];
    private string?                  cachedSnapshotError;
    private long                     nextSnapshotRefresh;
    private int                      operationActive;
    private bool                     isRunningSetup;
    private string                   lastError = string.Empty;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System,
        Commands = [new("CommandHelp", OmniCommandCatalog.Format("itematlassetup"))]
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "Feature.ItemAtlasPluginSetup.Title",
            ["Description"] = "Feature.ItemAtlasPluginSetup.Description",
            ["CommandHelp"] = "Feature.ItemAtlasPluginSetup.CommandHelp",
            ["RunNow"] = "Feature.ItemAtlasPluginSetup.RunNow",
            ["Running"] = "Feature.ItemAtlasPluginSetup.Running",
            ["Status.InstalledNoReplace"] = "Feature.ItemAtlasPluginSetup.Status.InstalledNoReplace",
            ["Status.InstalledDisabled"] = "Feature.ItemAtlasPluginSetup.Status.InstalledDisabled",
            ["Status.Missing"] = "Feature.ItemAtlasPluginSetup.Status.Missing",
            ["Status.WrongVariant"] = "Feature.ItemAtlasPluginSetup.Status.WrongVariant",
            ["Col.Plugin"] = "Feature.ItemAtlasPluginSetup.Col.Plugin",
            ["Col.Source"] = "Feature.ItemAtlasPluginSetup.Col.Source",
            ["Col.Status"] = "Feature.ItemAtlasPluginSetup.Col.Status",
            ["Col.Required"] = "Feature.ItemAtlasPluginSetup.Col.Required",
            ["DoneSuccess"] = "Feature.ItemAtlasPluginSetup.DoneSuccess",
            ["DoneFailed"] = "Feature.ItemAtlasPluginSetup.DoneFailed",
            ["Busy"] = "Feature.ItemAtlasPluginSetup.Busy"
        });

    public override bool HasSettings => true;

    internal Settings Config => config;

    internal bool IsRunningSetup => isRunningSetup;

    internal string LastError => lastError;

    internal IReadOnlyList<string> GetLogsSnapshot()
    {
        lock (logLock)
            return logs.ToArray();
    }

    internal ItemAtlasPluginSnapshot[] GetSnapshots(bool force = false)
    {
        RefreshSnapshots(force);
        return cachedSnapshots;
    }

    internal bool IsPluginRequirementSatisfied(string internalName)
    {
        RefreshSnapshots(force: false);
        for (var i = 0; i < cachedSnapshots.Length; i++)
        {
            if (string.Equals(cachedSnapshots[i].Spec.InternalName, internalName, StringComparison.OrdinalIgnoreCase))
                return cachedSnapshots[i].State == ItemAtlasPluginInstallState.InstalledAndEnabled;
        }
        return PluginDependencies.IsLoaded(internalName);
    }

    internal bool IsPluginRequired(string internalName) => internalName.ToLowerInvariant() switch
    {
        "navex" => config.RequireNavex,
        "artisan" => config.RequireArtisan,
        "autohook" => config.RequireAutoHook,
        _ => false
    };

    internal void SetPluginRequired(string internalName, bool required)
    {
        var changed = false;
        switch (internalName.ToLowerInvariant())
        {
            case "navex":
                if (config.RequireNavex != required) { config.RequireNavex = required; changed = true; }
                break;
            case "artisan":
                if (config.RequireArtisan != required) { config.RequireArtisan = required; changed = true; }
                break;
            case "autohook":
                if (config.RequireAutoHook != required) { config.RequireAutoHook = required; changed = true; }
                break;
        }
        if (changed)
            saveConfig();
    }

    internal void SaveConfiguration() => saveConfig();

    internal void RequestAutoConfigure(bool notify = true)
    {
        if (DalamudServices.IsUnloading || !IsEnabled || Activation.IsStopping)
            return;

        StartConfigure(Activation, notify);
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        lastError           = string.Empty;
        nextSnapshotRefresh = 0;
        DalamudServices.PluginInterface.ActivePluginsChanged += OnActivePluginsChanged;
        activation.OnStopping(() => DalamudServices.PluginInterface.ActivePluginsChanged -= OnActivePluginsChanged);

        RefreshSnapshots(force: true);
    }

    protected override void OnStop()
    {
        isRunningSetup = false;
        lastError      = string.Empty;
    }

    public override bool TryHandleCommand(string arguments)
    {
        if (!IsEnabled || Activation.IsStopping)
            return false;

        StartConfigure(Activation, notify: true);
        return true;
    }

    public override bool DrawSettings()
    {
        RefreshSnapshots(force: false);
        var changed = false;

        var runLabel = Text(isRunningSetup ? "Running" : "RunNow");
        using (ImRaii.Disabled(!IsEnabled || isRunningSetup))
        {
            if (OmniControls.SmallButton(runLabel, false))
                StartConfigure(Activation, notify: true);
        }

        ImGui.Spacing();
        DrawManagedPluginsTable(ref changed);

        var err = !string.IsNullOrEmpty(lastError) ? lastError : cachedSnapshotError;
        if (!string.IsNullOrEmpty(err))
        {
            ImGui.Spacing();
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Error))
                ImGui.TextWrapped(err);
        }

        return changed;
    }

    public override bool ResetSettings()
    {
        config.RequireItemAtlasPluginSetup   = true;
        config.RequireAutoLogin             = true;
        config.RequireDisconnectProtection  = true;
        config.RequireVoidMarketBoard       = true;
        config.RequireCrossWorldTravel      = false;
        config.RequireVoidNPCShop           = false;
        config.RequireAutoStore             = false;
        config.RequireNavex                 = true;
        config.RequireArtisan               = true;
        config.RequireAutoHook              = true;
        return true;
    }

    private void DrawManagedPluginsTable(ref bool changed)
    {
        if (cachedSnapshots.Length == 0)
            return;

        using var table = ImRaii.Table(
            "##itemAtlasManagedPlugins",
            4,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp);
        if (!table)
            return;

        ImGui.TableSetupColumn(Text("Col.Plugin"), ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(110f));
        ImGui.TableSetupColumn(Text("Col.Source"), ImGuiTableColumnFlags.WidthStretch, 1.0f);
        ImGui.TableSetupColumn(Text("Col.Status"), ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn(Text("Col.Required"), ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(68f));
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        OmniControls.TableHeader(Text("Col.Plugin"));
        OmniControls.TableHeader(Text("Col.Source"));
        OmniControls.TableHeader(Text("Col.Status"));
        OmniControls.TableHeader(Text("Col.Required"));

        var checkboxSize = MathF.Max(ImGui.GetTextLineHeight(), OmniTheme.CheckboxSize());
        for (var i = 0; i < cachedSnapshots.Length; i++)
        {
            var snap = cachedSnapshots[i];
            using var id = ImRaii.PushId(i);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            DrawCenteredCellText(snap.Spec.DisplayName);

            ImGui.TableNextColumn();
            DrawCenteredCellText(snap.Spec.SourceLabel, OmniTheme.Tokens.Text with { W = 0.6f });

            ImGui.TableNextColumn();
            var (statusText, statusColor) = snap.State switch
            {
                ItemAtlasPluginInstallState.InstalledAndEnabled =>
                    (string.Format(Text("Status.InstalledNoReplace"), snap.InstalledVersion), OmniTheme.Tokens.Success),
                ItemAtlasPluginInstallState.InstalledDisabled =>
                    (string.Format(Text("Status.InstalledDisabled"), snap.InstalledVersion), OmniTheme.Tokens.Warning),
                ItemAtlasPluginInstallState.WrongVariant =>
                    (string.Format(Text("Status.WrongVariant"), snap.InstalledVersion), OmniTheme.Tokens.Error),
                _ => (Text("Status.Missing"), OmniTheme.Tokens.Warning)
            };
            DrawCenteredCellText(statusText, statusColor);

            ImGui.TableNextColumn();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - checkboxSize) * 0.5f));
            var req = IsPluginRequired(snap.Spec.InternalName);
            if (OmniControls.Checkbox($"##req_{snap.Spec.InternalName}", ref req, checkboxSize))
            {
                SetPluginRequired(snap.Spec.InternalName, req);
                changed = true;
            }
        }
    }

    private static void DrawCenteredCellText(string text, Vector4? color = null)
    {
        var textWidth = OmniTextMeasurements.Measure(text).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - textWidth) * 0.5f));
        ImGui.AlignTextToFramePadding();
        if (color is { } c)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, c))
                ImGui.TextUnformatted(text);
        }
        else
        {
            ImGui.TextUnformatted(text);
        }
    }

    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs _) => nextSnapshotRefresh = 0;

    private void RefreshSnapshots(bool force)
    {
        var now = Environment.TickCount64;
        if (!force && now < nextSnapshotRefresh)
            return;

        nextSnapshotRefresh = now + 1_500;
        cachedSnapshots = bridge.ReadSnapshots(out cachedSnapshotError);
    }

    private void StartConfigure(FeatureLifetime activation, bool notify)
    {
        if (Interlocked.CompareExchange(ref operationActive, 1, 0) != 0)
        {
            if (notify)
                OmniNotifier.Popup(Title, Text("Busy"), NotificationType.Warning);
            return;
        }

        isRunningSetup = true;
        lastError      = string.Empty;

        activation.RunBackground(async token =>
        {
            ItemAtlasSetupRunResult result;
            try
            {
                result = await bridge.EnsureRequiredPluginsConfiguredAsync(
                    spec => IsPluginRequired(spec.InternalName) || notify,
                    token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                isRunningSetup = false;
                return;
            }
            finally
            {
                Interlocked.Exchange(ref operationActive, 0);
            }

            await DalamudServices.RunOnFramework(() =>
            {
                isRunningSetup = false;
                if (autoLogin.IsEnabled && config.RequireAutoLogin && DalamudServices.ObjectTable.LocalPlayer is not null)
                    autoLogin.TryEnsureCurrentCharacterEnabled();

                RefreshSnapshots(force: true);
                lock (logLock)
                {
                    logs.Clear();
                    logs.AddRange(result.Logs);
                }

                if (DalamudServices.IsUnloading || !IsEnabled)
                    return;

                if (result.Succeeded)
                {
                    if (notify || result.Changed)
                        OmniNotifier.Popup(Title, Text("DoneSuccess"), NotificationType.Success);
                }
                else
                {
                    lastError = result.Error ?? string.Empty;
                    OmniNotifier.Popup(Title, string.Format(Text("DoneFailed"), lastError), NotificationType.Error);
                }
            }).ConfigureAwait(false);
        });
    }

    private string Text(string key) => OmniLoc.Get(this, key);

    public sealed class Settings
    {
        public bool RequireItemAtlasPluginSetup  = true;
        public bool RequireAutoLogin            = true;
        public bool RequireDisconnectProtection = true;
        public bool RequireVoidMarketBoard      = true;
        public bool RequireCrossWorldTravel     = false;
        public bool RequireVoidNPCShop          = false;
        public bool RequireAutoStore            = false;
        public bool RequireNavex                = true;
        public bool RequireArtisan              = true;
        public bool RequireAutoHook             = true;
    }
}
