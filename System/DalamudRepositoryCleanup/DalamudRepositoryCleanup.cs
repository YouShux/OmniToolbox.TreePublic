using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using OmenTools.OmenService;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using OmniToolbox.Notifications;
using OmniToolbox.UI.Theme;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed class DalamudRepositoryCleanup : OmniModuleBase
{
    private Settings config = new();
    private readonly DalamudRepositoryCatalog catalog = new();
    private RepositoryCleanupStorage? storage;
    private RepositoryCleanupAnalysis? analysis;
    private IReadOnlyDictionary<string, RepositoryProbeResult> probes =
        new Dictionary<string, RepositoryProbeResult>(StringComparer.OrdinalIgnoreCase);
    private Task<IReadOnlyDictionary<string, RepositoryProbeResult>>? scanTask;
    private CancellationTokenSource? scanCancellation;
    private string status = string.Empty;
    private bool statusIsError;
    private bool hasBackup;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "DalamudRepositoryCleanupTitle",
            ["Description"] = "DalamudRepositoryCleanupDescription",
            ["Scan"] = "Feature.DalamudRepositoryCleanup.Scan",
            ["Scanning"] = "Feature.DalamudRepositoryCleanup.Scanning",
            ["LinkCopied"] = "Feature.DalamudRepositoryCleanup.LinkCopied",
            ["Apply"] = "Feature.DalamudRepositoryCleanup.Apply",
            ["Restore"] = "Feature.DalamudRepositoryCleanup.Restore",
            ["OpenBackups"] = "Feature.DalamudRepositoryCleanup.OpenBackups",
            ["IncludeUnused"] = "Feature.DalamudRepositoryCleanup.IncludeUnused",
            ["IncludeUnusedHint"] = "Feature.DalamudRepositoryCleanup.IncludeUnusedHint",
            ["Repository"] = "Feature.DalamudRepositoryCleanup.Repository",
            ["Plugins"] = "Feature.DalamudRepositoryCleanup.Plugins",
            ["Result"] = "Feature.DalamudRepositoryCleanup.Result",
            ["Replaceable"] = "Feature.DalamudRepositoryCleanup.Replaceable",
            ["Dead"] = "Feature.DalamudRepositoryCleanup.Dead",
            ["Inaccessible"] = "Feature.DalamudRepositoryCleanup.Inaccessible",
            ["Unreachable"] = "Feature.DalamudRepositoryCleanup.Unreachable",
            ["Summary"] = "Feature.DalamudRepositoryCleanup.Summary",
            ["SummaryWithUnused"] = "Feature.DalamudRepositoryCleanup.SummaryWithUnused",
            ["Unused"] = "Feature.DalamudRepositoryCleanup.Unused",
            ["SelectionChanged"] = "Feature.DalamudRepositoryCleanup.SelectionChanged",
            ["NoCandidates"] = "Feature.DalamudRepositoryCleanup.NoCandidates",
            ["SelectAtLeastOne"] = "Feature.DalamudRepositoryCleanup.SelectAtLeastOne",
            ["Applied"] = "Feature.DalamudRepositoryCleanup.Applied",
            ["Restored"] = "Feature.DalamudRepositoryCleanup.Restored",
            ["NothingToRestore"] = "Feature.DalamudRepositoryCleanup.NothingToRestore",
            ["Failed"] = "Feature.DalamudRepositoryCleanup.Failed"
        });

    protected override void OnStart(FeatureLifetime activation)
    {
        activation.OnStopping(() =>
        {
            FrameworkManager.Instance().Unreg(CollectScan);
            scanCancellation?.Cancel();
        });
        analysis = null;
        probes = new Dictionary<string, RepositoryProbeResult>(StringComparer.OrdinalIgnoreCase);
        status = string.Empty;
        statusIsError = false;

        var directory = Path.Combine(
            DalamudServices.PluginInterface.GetPluginConfigDirectory(),
            "TreeHouse",
            nameof(DalamudRepositoryCleanup));
        storage = new(directory, FindLauncherConfigPath());
        RefreshAvailability();
    }

    protected override void OnStop()
    {
        scanCancellation?.Dispose();
        scanCancellation = null;
        scanTask = null;
        probes = new Dictionary<string, RepositoryProbeResult>(StringComparer.OrdinalIgnoreCase);
        analysis = null;
        storage = null;
        status = string.Empty;
        statusIsError = false;
        hasBackup = false;
    }

    public override bool HasSettings => true;

    public override bool DrawSettings()
    {
        var busy = scanTask is not null;
        var selectedCount = analysis?.Candidates.Count(static entry => entry.Selected) ?? 0;

        using (ImRaii.Disabled(busy))
            if (OmniControls.SmallButton(Text("Scan"), false))
                Scan();

        var applyLabel = Text("Apply");
        OmniControls.SameLineOrWrap(OmniControls.CompactButtonSize(applyLabel).X);
        using (ImRaii.Disabled(selectedCount == 0 || busy))
            if (OmniControls.SmallButton(applyLabel, false))
                ApplySelected();

        var restoreLabel = Text("Restore");
        OmniControls.SameLineOrWrap(OmniControls.CompactButtonSize(restoreLabel).X);
        using (ImRaii.Disabled(!hasBackup))
            if (OmniControls.SmallButton(restoreLabel, false))
                RestoreLatest();

        var backupFolderLabel = Text("OpenBackups");
        OmniControls.SameLineOrWrap(OmniControls.CompactButtonSize(backupFolderLabel).X);
        using (ImRaii.Disabled(storage is null))
            if (OmniControls.SmallButton(backupFolderLabel, false))
                OpenBackupDirectory();

        var includeUnusedLabel = Text("IncludeUnused");
        OmniControls.SameLineOrWrap(OmniControls.MeasureCheckbox(includeUnusedLabel).X +
                                   ImGui.GetStyle().ItemSpacing.X + OmniControls.HelpIconSize().X);
        var changed = OmniControls.Checkbox(includeUnusedLabel, ref config.IncludeUnusedRepositories);
        ImGui.SameLine();
        OmniControls.HelpIcon(Text("IncludeUnusedHint"));
        if (changed && analysis is not null)
            RefreshAnalysis();

        DrawStatus();
        DrawAnalysis();
        return changed;
    }

    private void Scan()
    {
        if (scanTask is not null)
            return;

        try
        {
            var states = catalog.ReadStates(out var error);
            ThrowIfError(error);
            var urls = states.Where(static state => !state.IsProtected).Select(static state => state.URL).ToArray();
            analysis = null;
            if (!FrameworkManager.Instance().Reg(CollectScan, 100))
                throw new InvalidOperationException("Repository cleanup scan registration failed.");
            scanCancellation?.Dispose();
            scanCancellation = new();
            var cancellationToken = scanCancellation.Token;
            scanTask = Task.Run(() => RepositoryCleanupProbe.ProbeAsync(urls, cancellationToken), cancellationToken);
            Activation.Track(scanTask);
            status = Text("Scanning");
            statusIsError = false;
        }
        catch (Exception exception)
        {
            FrameworkManager.Instance().Unreg(CollectScan);
            analysis = null;
            Fail(exception);
        }
    }

    private void CollectScan(IFramework? _ = null)
    {
        if (scanTask is not { IsCompleted: true } completed)
            return;

        scanTask = null;
        try
        {
            if (completed.IsCanceled)
                throw new OperationCanceledException();
            probes = completed.Result;
            RefreshAnalysis();
        }
        catch (OperationCanceledException)
        {
            analysis = null;
            status = string.Empty;
        }
        catch (Exception exception)
        {
            analysis = null;
            Fail(exception);
        }
        finally
        {
            FrameworkManager.Instance().Unreg(CollectScan);
            scanCancellation?.Dispose();
            scanCancellation = null;
        }
    }

    private void RefreshAnalysis()
    {
        try
        {
            var states = catalog.ReadStates(out var error);
            ThrowIfError(error);
            analysis = AnalyzeRepositories(states);
            status = analysis.Candidates.Count == 0 ? Text("NoCandidates") : string.Empty;
            statusIsError = false;
        }
        catch (Exception exception)
        {
            analysis = null;
            Fail(exception);
        }
    }

    private RepositoryCleanupAnalysis AnalyzeRepositories(IReadOnlyList<RepositoryState> states)
    {
        var repositories = catalog.ReadLoadedRepositories(out var error);
        ThrowIfError(error);
        var installedPlugins = catalog.ReadInstalledPlugins(out error);
        ThrowIfError(error);
        return RepositoryCleanupPlanner.Analyze(states, repositories, installedPlugins,
            config.IncludeUnusedRepositories, probes);
    }

    private void ApplySelected()
    {
        var selected = analysis?.Candidates
            .Where(static entry => entry.Selected)
            .Select(static entry => entry.URL)
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        if (selected.Length == 0)
        {
            SetStatus(Text("SelectAtLeastOne"), true);
            return;
        }

        try
        {
            var states = catalog.ReadStates(out var error);
            ThrowIfError(error);
            var current = AnalyzeRepositories(states);
            var confirmedOptionalURLs = analysis!.Candidates.Where(static entry => entry.Selected && !entry.IsDefaultSelected)
                                                 .Select(static entry => entry.URL).ToHashSet(StringComparer.Ordinal);
            var eligibleURLs = current.Candidates.Where(entry => entry.IsDefaultSelected || confirmedOptionalURLs.Contains(entry.URL))
                                      .Select(static entry => entry.URL).ToHashSet(StringComparer.Ordinal);
            if (selected.Any(url => !eligibleURLs.Contains(url)))
            {
                foreach (var entry in current.Candidates)
                    entry.Selected = eligibleURLs.Contains(entry.URL) && selected.Contains(entry.URL, StringComparer.Ordinal);
                analysis = current;
                SetStatus(Text("SelectionChanged"), true);
                OmniNotifier.Popup(Title, status, NotificationType.Warning);
                return;
            }

            var targets = states
                .Where(state => selected.Contains(state.URL, StringComparer.Ordinal))
                .Select(static state => state.Clone())
                .ToArray();
            if (storage is null)
                throw new InvalidOperationException("Repository cleanup storage is unavailable.");
            var backupPath = storage.CreateBackup(states, out error);
            ThrowIfError(error);
            var changed = catalog.Remove(targets.Select(static state => state.URL), out error);
            ThrowIfError(error);
            if (!catalog.Save(states, out error))
            {
                catalog.RestoreStates(states, out _);
                catalog.Save(states, out _);
                throw new InvalidOperationException(error);
            }

            var reload = catalog.Reload(out error);
            if (reload is not null)
                Activation.Track(reload);

            analysis = null;
            RefreshAvailability();
            SetStatus(string.Format(Text("Applied"), changed, Path.GetFileName(backupPath))
                      + (error is null ? string.Empty : " " + error), error is not null);
            OmniNotifier.Popup(Title, status, error is null ? NotificationType.Success : NotificationType.Warning);
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private void RestoreLatest()
    {
        try
        {
            if (storage is null)
                throw new InvalidOperationException("Repository cleanup storage is unavailable.");
            var backup = storage.ReadLatestBackup(out var error);
            ThrowIfError(error);
            if (backup is null)
            {
                SetStatus(Text("NothingToRestore"), false);
                RefreshAvailability();
                return;
            }

            var states = catalog.ReadStates(out error);
            ThrowIfError(error);
            catalog.RestoreStates(backup.Repositories, out error);
            ThrowIfError(error);
            if (!catalog.Save(states, out error))
            {
                var previousURLs = states.Select(static state => DalamudRepositoryCatalog.NormalizeURL(state.URL))
                                         .ToHashSet(StringComparer.OrdinalIgnoreCase);
                catalog.Remove(backup.Repositories
                                     .Where(state => !previousURLs.Contains(DalamudRepositoryCatalog.NormalizeURL(state.URL)))
                                     .Select(static state => state.URL), out _);
                catalog.RestoreStates(states, out _);
                catalog.Save(states, out _);
                throw new InvalidOperationException(error);
            }

            var reload = catalog.Reload(out error);
            if (reload is not null)
                Activation.Track(reload);

            analysis = null;
            RefreshAvailability();
            SetStatus(Text("Restored") + (error is null ? string.Empty : " " + error), error is not null);
            OmniNotifier.Popup(Title, status, error is null ? NotificationType.Success : NotificationType.Warning);
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private void OpenBackupDirectory()
    {
        try
        {
            var directory = storage?.DirectoryPath
                ?? throw new InvalidOperationException("Repository cleanup storage is unavailable.");
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private void DrawAnalysis()
    {
        if (analysis is not { } current || current.Candidates.Count == 0)
            return;

        var replaceableCount = current.Candidates.Count(static entry => entry.Reason == RepositoryCleanupReason.Duplicate);
        var abnormalCount = current.Candidates.Count(static entry =>
            entry.Reason is RepositoryCleanupReason.Dead or RepositoryCleanupReason.Inaccessible or
                RepositoryCleanupReason.Unreachable);
        var unusedCount = current.Candidates.Count(static entry => entry.Reason == RepositoryCleanupReason.Unused);
        var selectedCount = current.Candidates.Count(static entry => entry.Selected);
        ImGui.TextWrapped(config.IncludeUnusedRepositories
            ? string.Format(Text("SummaryWithUnused"), current.LoadedCount, replaceableCount, abnormalCount, unusedCount,
                selectedCount)
            : string.Format(Text("Summary"), current.LoadedCount, replaceableCount, abnormalCount, selectedCount));

        var checkboxSize = OmniControls.MeasureCheckbox(string.Empty);
        var rowContentHeight = MathF.Max(checkboxSize.Y, ImGui.GetFrameHeight());
        var rowHeight = rowContentHeight + ImGui.GetStyle().CellPadding.Y * 2f;
        var extraChrome = ImGui.GetStyle().ScrollbarSize + ImGui.GetStyle().ChildBorderSize * 2f;
        var height = OmniControls.AdaptiveInlineTableHeight(
            (current.Candidates.Count + 1) * rowHeight + extraChrome,
            rowHeight * 5f + extraChrome);

        using var table = ImRaii.Table(
            "##repositoryCleanupCandidates",
            4,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.ScrollX | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp |
            ImGuiTableFlags.NoSavedSettings,
            new Vector2(0, height));
        if (!table)
            return;

        ImGui.TableSetupColumn(string.Empty, ImGuiTableColumnFlags.WidthFixed, checkboxSize.X);
        ImGui.TableSetupColumn(Text("Repository"), ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn(Text("Plugins"), ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(72f));
        ImGui.TableSetupColumn(Text("Result"), ImGuiTableColumnFlags.WidthFixed, OmniTheme.Scale(150f));
        ImGui.TableSetupScrollFreeze(1, 1);

        OmniControls.BeginTableHeaderRow(rowContentHeight);
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
        var selectAll = selectedCount == current.Candidates.Count;
        OmniControls.CenterTableItem(checkboxSize, rowContentHeight);
        if (OmniControls.Checkbox("##selectAll", ref selectAll))
        {
            foreach (var entry in current.Candidates)
                entry.Selected = selectAll;
        }

        OmniControls.TableHeader(Text("Repository"), rowContentHeight);
        OmniControls.TableHeader(Text("Plugins"), rowContentHeight);
        OmniControls.TableHeader(Text("Result"), rowContentHeight);

        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(current.Candidates.Count, rowHeight);
            while (clipper.Step())
            {
                for (var index = clipper.DisplayStart; index < clipper.DisplayEnd; index++)
                {
                    var entry = current.Candidates[index];
                    using var id = ImRaii.PushId(index);
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowContentHeight);
                    ImGui.TableNextColumn();
                    OmniControls.CenterTableItem(checkboxSize, rowContentHeight);
                    var selected = entry.Selected;
                    if (OmniControls.Checkbox("##selected", ref selected))
                        entry.Selected = selected;

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(entry.URL);
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                    {
                        ImGui.SetClipboardText(entry.URL);
                        OmniNotifier.Popup(Title, Text("LinkCopied"), NotificationType.Success);
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        using var tooltip = ImRaii.Tooltip();
                        ImGui.TextUnformatted(entry.URL);
                    }

                    ImGui.TableNextColumn();
                    OmniControls.TableTextCentered(entry.PluginCount?.ToString() ?? "—", rowContentHeight);
                    ImGui.TableNextColumn();
                    OmniControls.TableTextCentered(ReasonText(entry), rowContentHeight);
                }
            }
        }
        finally
        {
            clipper.End();
            clipper.Destroy();
        }
    }

    private string ReasonText(RepositoryCleanupCandidate entry) => entry.Reason switch
    {
        RepositoryCleanupReason.Duplicate => Text("Replaceable"),
        RepositoryCleanupReason.Unused => Text("Unused"),
        RepositoryCleanupReason.Dead => string.Format(Text("Dead"), entry.HTTPStatus),
        RepositoryCleanupReason.Inaccessible => string.Format(Text("Inaccessible"), entry.HTTPStatus),
        _ => Text("Unreachable")
    };

    private void DrawStatus()
    {
        if (status.Length == 0)
            return;

        using var color = ImRaii.PushColor(ImGuiCol.Text, statusIsError ? OmniTheme.Tokens.Error : OmniTheme.Tokens.Text);
        ImGui.TextWrapped(status);
    }

    private void RefreshAvailability()
    {
        hasBackup = storage?.HasBackup == true;
    }

    private void Fail(Exception exception)
    {
        SetStatus(string.Format(Text("Failed"), exception.GetBaseException().Message), true);
        OmniNotifier.Popup(Title, status, NotificationType.Error);
    }

    private void SetStatus(string value, bool isError)
    {
        status = value;
        statusIsError = isError;
    }

    private void ThrowIfError(string? error)
    {
        if (!string.IsNullOrEmpty(error))
            throw new InvalidOperationException(error);
    }

    private string Text(string key) => OmniLoc.Get(this, key);

    private static string? FindLauncherConfigPath()
    {
        var configDirectory = new DirectoryInfo(DalamudServices.PluginInterface.GetPluginConfigDirectory());
        var pluginConfigs = configDirectory.Name.Equals("pluginConfigs", StringComparison.OrdinalIgnoreCase)
            ? configDirectory
            : configDirectory.Parent;
        if (pluginConfigs is null ||
            !pluginConfigs.Name.Equals("pluginConfigs", StringComparison.OrdinalIgnoreCase))
            return null;

        var path = Path.Combine(pluginConfigs.Parent?.FullName ?? string.Empty, "dalamudConfig.json");
        return File.Exists(path) ? path : null;
    }

    public sealed class Settings
    {
        public bool IncludeUnusedRepositories;
    }
}
