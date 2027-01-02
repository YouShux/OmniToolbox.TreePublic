using System.Threading;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Notifications;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed class AutoSwitchVnavmesh(AutoSwitchVnavmesh.Settings config) : OmniModuleBase
{
    private const string SETUP_CONFIRM_POPUP_ID = "##autoSwitchVnavmeshSetupConfirm";
    private const long   AUTO_RETRY_COOLDOWN_MS = 30_000;

    private readonly DalamudNavexBridge bridge = new();

    private NavexSnapshot cachedSnapshot;
    private string?       cachedSnapshotError;
    private long          nextSnapshotRefresh;
    private long          nextAutoAttemptAt;
    private int           operationActive;
    private bool          wasAutomationRunning;
    private bool          wasAutoDutyCNLoaded;
    private bool          isConfiguring;
    private string        errorMessage = string.Empty;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"]                   = "Feature.AutoSwitchVnavmesh.Title",
            ["Description"]             = "Feature.AutoSwitchVnavmesh.Description",
            ["AutoOnAutomation"]        = "Feature.AutoSwitchVnavmesh.AutoOnAutomation",
            ["AutoOnAutomationHelp"]    = "Feature.AutoSwitchVnavmesh.AutoOnAutomation.Help",
            ["PopupNotify"]             = "Feature.AutoSwitchVnavmesh.PopupNotify",
            ["ChatNotify"]              = "Feature.AutoSwitchVnavmesh.ChatNotify",
            ["SetupNow"]                = "Feature.AutoSwitchVnavmesh.SetupNow",
            ["Configuring"]             = "Feature.AutoSwitchVnavmesh.Configuring",
            ["SetupConfirmTitle"]       = "Feature.AutoSwitchVnavmesh.SetupConfirmTitle",
            ["SetupConfirmDescription"] = "Feature.AutoSwitchVnavmesh.SetupConfirmDescription",
            ["Confirm"]                 = "Feature.AutoSwitchVnavmesh.Confirm",
            ["Cancel"]                  = "Feature.AutoSwitchVnavmesh.Cancel",
            ["SetupSuccess"]            = "Feature.AutoSwitchVnavmesh.SetupSuccess",
            ["SetupFailed"]             = "Feature.AutoSwitchVnavmesh.SetupFailed",
            ["CurrentStatus"]           = "Feature.AutoSwitchVnavmesh.CurrentStatus",
            ["StatusEnabled"]           = "Feature.AutoSwitchVnavmesh.StatusEnabled",
            ["StatusDisabled"]          = "Feature.AutoSwitchVnavmesh.StatusDisabled",
            ["StatusNotInstalled"]      = "Feature.AutoSwitchVnavmesh.StatusNotInstalled",
            ["AutoConfigured"]          = "Feature.AutoSwitchVnavmesh.AutoSwitchedToNavex",
            ["Busy"]                    = "Feature.AutoSwitchVnavmesh.Busy",
            ["Failed"]                  = "Feature.AutoSwitchVnavmesh.Failed"
        });

    internal Func<bool>? IsAnyAutomationRunning { get; set; }

    public override bool HasSettings => true;

    protected override void OnStart(FeatureLifetime activation)
    {
        errorMessage         = string.Empty;
        nextSnapshotRefresh  = 0;
        nextAutoAttemptAt    = 0;
        wasAutomationRunning = IsAnyAutomationRunning?.Invoke() == true;
        wasAutoDutyCNLoaded  = PluginDependencies.IsAutoDutyCNEnabled();

        DalamudServices.PluginInterface.ActivePluginsChanged += OnActivePluginsChanged;
        activation.OnStopping(() => DalamudServices.PluginInterface.ActivePluginsChanged -= OnActivePluginsChanged);

        if (!FrameworkManager.Instance().Reg(OnFrameworkUpdate, 500))
            throw new InvalidOperationException(ModuleName);
        activation.OnStopping(() => FrameworkManager.Instance().Unreg(OnFrameworkUpdate));

        RefreshSnapshot(force: true);
    }

    protected override void OnStop()
    {
        wasAutomationRunning = false;
        wasAutoDutyCNLoaded  = false;
        isConfiguring        = false;
        nextAutoAttemptAt    = 0;
        errorMessage         = string.Empty;
    }

    internal void NotifyAutomationModuleEnabled(OmniModuleBase module)
    {
        if (!IsEnabled || Activation.IsStopping || !config.AutoSwitchOnAutomationStart ||
            ReferenceEquals(module, this))
            return;

        RequestAutoEnsureNavex(Activation);
    }

    public override bool DrawSettings()
    {
        RefreshSnapshot(force: false);
        var changed         = false;
        var spacing         = OmniTheme.Scale(10f);
        var openSetupConfirm = false;

        var setupLabel = Text(isConfiguring ? "Configuring" : "SetupNow");
        using (ImRaii.Disabled(!IsEnabled || isConfiguring))
        {
            if (OmniControls.SmallButton(setupLabel, false))
                openSetupConfirm = true;
        }

        var statusText = string.Format(Text("CurrentStatus"), FormatNavexStatus(cachedSnapshot));
        OmniControls.SameLineOrWrap(OmniTextMeasurements.Measure(statusText).X, spacing);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(statusText);

        if (openSetupConfirm)
            ImGui.OpenPopup(SETUP_CONFIRM_POPUP_ID);
        DrawSetupConfirmation();

        ImGui.Spacing();

        var chatLabel       = Text("ChatNotify");
        var popupLabel      = Text("PopupNotify");
        var automationLabel = Text("AutoOnAutomation");
        using (var settingsTable = OmniControls.SettingsTable(
                   "##autoSwitchVnavmeshSettings",
                   [
                       OmniControls.MeasureCheckbox(chatLabel),
                       OmniControls.MeasureCheckbox(popupLabel),
                       OmniControls.MeasureGroup([OmniControls.MeasureCheckbox(automationLabel), OmniControls.HelpIconSize()])
                   ],
                   ["##autoSwitchVnavChat", "##autoSwitchVnavPopup", "##autoSwitchVnavAutomation"],
                   flags: ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX,
                   columnsPerRow: 4))
        {
            if (settingsTable)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= OmniControls.Checkbox(chatLabel, ref config.EnableChatNotification);

                ImGui.TableNextColumn();
                changed |= OmniControls.Checkbox(popupLabel, ref config.EnablePopupNotification);

                ImGui.TableNextColumn();
                changed |= OmniControls.CheckboxWithHelp(automationLabel, ref config.AutoSwitchOnAutomationStart,
                    Text("AutoOnAutomationHelp"), automationLabel);
            }
        }

        var displayError = !string.IsNullOrEmpty(errorMessage) ? errorMessage : cachedSnapshotError;
        if (!string.IsNullOrEmpty(displayError))
        {
            ImGui.Spacing();
            using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Error))
                ImGui.TextWrapped(displayError);
        }

        return changed;
    }

    private void DrawSetupConfirmation()
    {
        using var popupStyles = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, OmniTheme.PopupPadding())
            .Push(ImGuiStyleVar.PopupRounding, OmniTheme.Scale(OmniTheme.Tokens.BorderRadius))
            .Push(ImGuiStyleVar.PopupBorderSize, 0f);
        var title        = Text("SetupConfirmTitle");
        var message      = Text("SetupConfirmDescription");
        var confirmLabel = Text("Confirm");
        var cancelLabel  = Text("Cancel");
        var confirmSize  = OmniControls.CompactButtonSize(confirmLabel);
        var cancelSize   = OmniControls.CompactButtonSize(cancelLabel);
        var actionsSize  = OmniControls.MeasureGroup([confirmSize, cancelSize]);
        var maxLineWidth = OmniTextMeasurements.Measure(title).X;
        foreach (var line in message.Split('\n'))
            maxLineWidth = MathF.Max(maxLineWidth, OmniTextMeasurements.Measure(line).X);
        var viewportSize = OmniWindowPlacement.GetWorkArea().Size;
        var width = MathF.Min(MathF.Floor(viewportSize.X), MathF.Ceiling(
            MathF.Max(maxLineWidth, actionsSize.X) + ImGui.GetStyle().WindowPadding.X * 2f));
        OmniControls.SetNextAutoResizeWindowSizeConstraints(new Vector2(width, 1f), new Vector2(width, viewportSize.Y));
        using var background = ImRaii.PushColor(ImGuiCol.PopupBg, OmniTheme.Tokens.Surface);
        using var popup      = ImRaii.Popup(SETUP_CONFIRM_POPUP_ID, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoSavedSettings);
        if (!popup)
            return;

        OmniControls.DrawPopupBackground();

        using var textWrap = ImRaii.TextWrapPos(maxLineWidth <= ImGui.GetContentRegionAvail().X ? -1f : 0f);
        ImGui.TextUnformatted(title);
        ImGui.Spacing();
        ImGui.TextUnformatted(message);
        ImGui.Spacing();

        var actionsFit = actionsSize.X <= ImGui.GetContentRegionAvail().X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f,
            (ImGui.GetContentRegionAvail().X - (actionsFit ? actionsSize.X : confirmSize.X)) * 0.5f));
        using (ImRaii.Disabled(!IsEnabled || isConfiguring))
        {
            if (OmniControls.SmallButton(confirmLabel, false, confirmSize))
            {
                StartManualSetup(Activation);
                ImGui.CloseCurrentPopup();
            }
        }

        if (actionsFit)
            OmniControls.SameLineOrWrap(cancelSize.X);
        else
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f,
                (ImGui.GetContentRegionAvail().X - cancelSize.X) * 0.5f));
        if (OmniControls.SmallButton(cancelLabel, false, cancelSize))
            ImGui.CloseCurrentPopup();
    }

    public override bool ResetSettings()
    {
        if (config.AutoSwitchOnAutomationStart &&
            config.EnablePopupNotification && config.EnableChatNotification)
            return false;

        config.AutoSwitchOnAutomationStart = true;
        config.EnablePopupNotification     = true;
        config.EnableChatNotification      = true;
        return true;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!IsEnabled || Activation.IsStopping)
            return;

        var runningNow = IsAnyAutomationRunning?.Invoke() == true;
        if (runningNow && !wasAutomationRunning && config.AutoSwitchOnAutomationStart)
            RequestAutoEnsureNavex(Activation);
        wasAutomationRunning = runningNow;
    }

    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs _)
    {
        nextSnapshotRefresh = 0;
        if (!IsEnabled || Activation.IsStopping)
            return;

        var autoDutyCNLoaded = PluginDependencies.IsAutoDutyCNEnabled();
        if (autoDutyCNLoaded && !wasAutoDutyCNLoaded && config.AutoSwitchOnAutomationStart &&
            !TreeTools.Dalamud.NavexNavigation.IsPluginEnabled())
            RequestAutoEnsureNavex(Activation);
        wasAutoDutyCNLoaded = autoDutyCNLoaded;
    }

    private void RequestAutoEnsureNavex(FeatureLifetime activation)
    {
        RefreshSnapshot(force: true);
        if (cachedSnapshot.Status == NavexStatus.Enabled)
            return;
        if (Environment.TickCount64 < nextAutoAttemptAt)
            return;

        StartAutoEnsure(activation);
    }

    private void StartManualSetup(FeatureLifetime activation)
    {
        if (DalamudServices.IsUnloading || !IsEnabled || activation.IsStopping)
            return;
        if (Interlocked.CompareExchange(ref operationActive, 1, 0) != 0)
        {
            Report(Text("Busy"), isError: true, NotificationType.Warning);
            return;
        }

        isConfiguring     = true;
        nextAutoAttemptAt = 0;
        errorMessage      = string.Empty;

        activation.RunBackground(async token =>
        {
            NavexSetupResult result;
            try
            {
                result = await bridge.SetupOrUpdateAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                isConfiguring = false;
                return;
            }
            finally
            {
                Interlocked.Exchange(ref operationActive, 0);
            }

            await DalamudServices.RunOnFramework(() =>
            {
                isConfiguring = false;
                RefreshSnapshot(force: true);
                if (DalamudServices.IsUnloading || !IsEnabled)
                    return;

                if (result.Succeeded)
                {
                    Report(string.Format(Text("SetupSuccess"), result.Version),
                        isError: false, NotificationType.Success);
                }
                else
                {
                    DalamudServices.PluginLog.Warning(
                        "[AutoSwitchVnavmesh] one-click Navex setup failed: {Error}",
                        result.Error ?? string.Empty);
                    Report(string.Format(Text("SetupFailed"), result.Error ?? string.Empty),
                        isError: true, NotificationType.Error);
                }
            }).ConfigureAwait(false);
        });
    }

    private void StartAutoEnsure(FeatureLifetime activation)
    {
        if (DalamudServices.IsUnloading || !IsEnabled || activation.IsStopping)
            return;
        if (Interlocked.CompareExchange(ref operationActive, 1, 0) != 0)
            return;

        isConfiguring = true;
        errorMessage  = string.Empty;

        activation.RunBackground(async token =>
        {
            NavexEnsureResult result;
            try
            {
                result = await bridge.EnsureEnabledAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                isConfiguring = false;
                return;
            }
            finally
            {
                Interlocked.Exchange(ref operationActive, 0);
            }

            await DalamudServices.RunOnFramework(() =>
            {
                isConfiguring = false;
                RefreshSnapshot(force: true);
                if (DalamudServices.IsUnloading || !IsEnabled)
                    return;

                switch (result.Status)
                {
                    case NavexEnsureStatus.Configured:
                        nextAutoAttemptAt = 0;
                        Report(Text("AutoConfigured"), isError: false, NotificationType.Success);
                        break;
                    case NavexEnsureStatus.AlreadyEnabled:
                        nextAutoAttemptAt = 0;
                        break;
                    default:
                        nextAutoAttemptAt = Environment.TickCount64 + AUTO_RETRY_COOLDOWN_MS;
                        DalamudServices.PluginLog.Warning(
                            "[AutoSwitchVnavmesh] auto Navex setup failed: {Error}",
                            result.Error ?? string.Empty);
                        Report(string.Format(Text("Failed"), result.Error ?? string.Empty),
                            isError: true, NotificationType.Error);
                        break;
                }
            }).ConfigureAwait(false);
        });
    }

    private void Report(string message, bool isError, NotificationType notificationType)
    {
        errorMessage = isError ? message : string.Empty;

        if (config.EnablePopupNotification)
            OmniNotifier.Popup(Title, message, notificationType);
        if (config.EnableChatNotification)
        {
            if (isError)
                OmniNotifier.ChatError(message);
            else
                OmniNotifier.Chat(message);
        }
    }

    private void RefreshSnapshot(bool force)
    {
        var now = Environment.TickCount64;
        if (!force && now < nextSnapshotRefresh)
            return;

        nextSnapshotRefresh = now + 1_000;
        cachedSnapshot      = bridge.ReadSnapshot(out cachedSnapshotError);
    }

    private string FormatNavexStatus(NavexSnapshot snapshot)
    {
        var statusLabel = snapshot.Status switch
        {
            NavexStatus.Enabled  => Text("StatusEnabled"),
            NavexStatus.Disabled => Text("StatusDisabled"),
            _                    => Text("StatusNotInstalled")
        };

        return string.IsNullOrEmpty(snapshot.Version)
            ? statusLabel
            : $"{statusLabel} ({snapshot.Version})";
    }

    private string Text(string key) => OmniLoc.Get(this, key);

    public sealed class Settings
    {
        public bool AutoSwitchOnAutomationStart = true;
        public bool EnablePopupNotification     = true;
        public bool EnableChatNotification      = true;
    }
}
