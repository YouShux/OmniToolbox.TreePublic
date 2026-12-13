using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Utility;
using OmenTools;
using OmenTools.OmenService;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.TreePublic;

public sealed partial class HighResolutionUI
{
    private const string FONT_HTTP_CLIENT_NAME = "HighResolutionUI.FontDownload";

    private CancellationTokenSource? activeDownloadCTS;
    private string                   activeDownloadPackID = string.Empty;
    private float                    activeDownloadProgress;
    private bool                     activeDownloadExtracting;

    public override bool DrawSettings()
    {
        var changed = false;
        var helpSpacing = OmniTheme.Scale(4f);
        var helpSize = OmniControls.HelpIconSize();

        DrawStatusSummary();
        ImGui.Spacing();
        if (DrawCheckboxWithHelp("ExcludeNamePlate", ref config.ExcludeNamePlate, helpSpacing))
        {
            changed = true;
            if (IsEnabled)
            {
                ApplyTextHDSettings();
            }
        }

        DrawSectionDivider();
        changed |= DrawFontSection(helpSpacing, helpSize);

        fileDialogManager.Draw();
        return changed;
    }

    private void DrawStatusSummary()
    {
        var textColor = OmniTheme.Tokens.Text;
        var subtleColor = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.80f);

        var textStatus = IsEnabled
            ? string.Format(Text("StatusTextDetail"), SharpenedTextNodeCount)
            : Text("StatusOff");
        var iconStatus = IsEnabled
            ? string.Format(Text("StatusIconDetail"), LoadedHighResIconCount, HotUpgradedIconCount)
            : Text("StatusOff");

        string fontStatus;
        if (IsFontReloadPending)
        {
            fontStatus = Text("StatusFontReloading");
        }
        else if (IsEnabled && fontLoader.AppliedPackID.Length > 0)
        {
            var packName = ResolvePackDisplayName(fontLoader.AppliedPackID);
            fontStatus = string.Format(Text("StatusFontActive"), packName, fontLoader.AppliedRouteCount);
        }
        else if (config.EnableCustomFont && config.SelectedFontPackID.Length > 0 && !fontStore.IsInstalled(config.SelectedFontPackID))
        {
            fontStatus = Text("StatusFontMissing");
        }
        else
        {
            fontStatus = Text("StatusFontDefault");
        }

        OmniControls.TextWrapped(subtleColor, string.Format(Text("StatusSummary"), textStatus, iconStatus, fontStatus));

        if (fontLoader.PenumbraConflict)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Warning, Text("StatusPenumbraConflict"));
        }

        if (lastFontOperationError.Length > 0)
        {
            ImGui.Spacing();
            OmniControls.TextWrapped(OmniTheme.Tokens.Error, lastFontOperationError);
        }
    }

    private bool DrawFontSection(float helpSpacing, Vector2 helpSize)
    {
        var changed = false;
        var spacing = ImGui.GetStyle().ItemSpacing.X;

        OmniControls.SectionLabel(Text("SectionFont"));
        ImGui.Spacing();

        if (DrawCheckboxWithHelp("EnableCustomFont", ref config.EnableCustomFont, helpSpacing))
        {
            changed                = true;
            lastFontOperationError = string.Empty;
            if (config.EnableCustomFont &&
                (config.SelectedFontPackID.Length == 0 || !fontStore.IsInstalled(config.SelectedFontPackID)) &&
                TryPickFirstInstalledPackID(out var defaultPackID))
            {
                config.SelectedFontPackID = defaultPackID;
            }

            if (IsEnabled)
            {
                SyncFontState(triggerReload: true);
            }
        }

        var importLabel = Text("ImportLocalPack");
        var repoLabel = Text("OpenFontRepo");
        var restoreLabel = Text("RestoreDefaultFont");

        var importBtnSize = OmniControls.CompactButtonSize(importLabel);
        var repoBtnSize = OmniControls.CompactButtonSize(repoLabel);
        var restoreBtnSize = OmniControls.CompactButtonSize(restoreLabel);

        OmniControls.SameLineOrWrap(importBtnSize.X + helpSpacing + helpSize.X, spacing);
        using (ImRaii.Group())
        {
            using (ImRaii.Disabled(activeDownloadPackID.Length > 0))
            {
                if (OmniControls.SmallButton(importLabel, false, importBtnSize))
                {
                    OpenLocalPackImportDialog();
                }
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("ImportLocalPack.Help"), referenceText: importLabel);
        }

        OmniControls.SameLineOrWrap(repoBtnSize.X + helpSpacing + helpSize.X, spacing);
        using (ImRaii.Group())
        {
            if (OmniControls.SmallButton(repoLabel, false, repoBtnSize))
            {
                Util.OpenLink(FONT_REPO_URL);
            }

            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text("OpenFontRepo.Help"), referenceText: repoLabel);
        }

        if (config.SelectedFontPackID.Length > 0 || fontLoader.AppliedPackID.Length > 0)
        {
            OmniControls.SameLineOrWrap(restoreBtnSize.X + helpSpacing + helpSize.X, spacing);
            using (ImRaii.Group())
            {
                if (OmniControls.SmallButton(restoreLabel, false, restoreBtnSize))
                {
                    config.EnableCustomFont   = false;
                    config.SelectedFontPackID = string.Empty;
                    lastFontOperationError    = string.Empty;
                    changed                   = true;
                    if (IsEnabled)
                    {
                        SyncFontState(triggerReload: true);
                    }
                }

                ImGui.SameLine(0f, helpSpacing);
                OmniControls.HelpIcon(Text("RestoreDefaultFont.Help"), referenceText: restoreLabel);
            }
        }

        ImGui.Spacing();
        changed |= DrawFontPackTable();
        return changed;
    }

    private bool DrawFontPackTable()
    {
        var isChineseArch = FontPackFiles.IsChineseFontArchitecture();
        var installedPacks = fontStore.ListInstalled(fontLoader.IsPendingRemoval);
        var installedByID = installedPacks.ToDictionary(static p => p.ID, StringComparer.Ordinal);

        ReadOnlySpan<string> headers =
        [
            Text("Column.Name"),
            Text("Column.Source"),
            Text("Column.Status"),
            Text("Column.Actions")
        ];

        var downloadLabel = Text("Action.Download");
        var cancelLabel = Text("Action.Cancel");
        var applyLabel = Text("Action.Apply");
        var deleteLabel = Text("Action.Delete");

        var downloadBtnSize = OmniControls.CompactButtonSize(downloadLabel);
        var cancelBtnSize = OmniControls.CompactButtonSize(cancelLabel);
        var applyBtnSize = OmniControls.CompactButtonSize(applyLabel);
        var deleteBtnSize = OmniControls.CompactButtonSize(deleteLabel);

        var buttonGap = OmniTheme.Scale(6f);
        var dualBtnWidth = applyBtnSize.X + buttonGap + deleteBtnSize.X;
        var maxActionsWidth = MathF.Max(MathF.Max(downloadBtnSize.X, cancelBtnSize.X), dualBtnWidth) + OmniTheme.Scale(12f);

        var sourceWidth = MathF.Max(
            OmniTextMeasurements.Measure(Text("Source.Preset")).X,
            OmniTextMeasurements.Measure(Text("Source.Local")).X) + OmniTheme.Scale(16f);

        var statusWidth = MathF.Max(
            MathF.Max(
                OmniTextMeasurements.Measure(string.Format(Text("PackStatus.Downloading"), 100)).X,
                OmniTextMeasurements.Measure(Text("PackStatus.NotDownloaded")).X),
            MathF.Max(
                MathF.Max(
                    OmniTextMeasurements.Measure(Text("PackStatus.Active")).X,
                    OmniTextMeasurements.Measure(Text("PackStatus.Extracting")).X),
                OmniTextMeasurements.Measure(Text("StatusFontReloading")).X)) + OmniTheme.Scale(16f);

        var rowContentHeight = MathF.Max(downloadBtnSize.Y, ImGui.GetFrameHeight());
        var rowHeight = rowContentHeight + ImGui.GetStyle().CellPadding.Y * 2f;

        using var table = OmniControls.DataTable(
            "##highResUIFontPacks",
            headers,
            [ImGui.GetFontSize() * 10f, sourceWidth, statusWidth, maxActionsWidth],
            [ImGui.GetFontSize() * 18f, sourceWidth, statusWidth, maxActionsWidth],
            out var detailLayout,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp,
            new Vector2(ImGui.GetContentRegionAvail().X, 0f),
            stretchColumn: 0);
        if (!table)
        {
            return false;
        }

        if (!detailLayout)
        {
            OmniControls.BeginTableHeaderRow();
            foreach (var header in headers)
            {
                OmniControls.TableHeader(header);
            }
        }

        var changed = false;

        foreach (var preset in OfficialPresets)
        {
            if (preset.GetRelativePath(isChineseArch) is null)
            {
                continue;
            }

            var isInstalled = installedByID.Remove(preset.ID);
            changed |= DrawFontPackRow(
                packID: preset.ID,
                displayName: Text(preset.LocalizationKey),
                sourceLabel: Text("Source.Preset"),
                isPreset: true,
                isInstalled: isInstalled,
                preset: preset,
                detailLayout: detailLayout,
                headers: headers,
                rowContentHeight: rowContentHeight,
                rowHeight: rowHeight,
                buttonGap: buttonGap,
                downloadLabel: downloadLabel,
                downloadBtnSize: downloadBtnSize,
                cancelLabel: cancelLabel,
                cancelBtnSize: cancelBtnSize,
                applyLabel: applyLabel,
                applyBtnSize: applyBtnSize,
                deleteLabel: deleteLabel,
                deleteBtnSize: deleteBtnSize);
        }

        foreach (var localPack in installedPacks)
        {
            if (localPack.IsPreset || !installedByID.ContainsKey(localPack.ID))
            {
                continue;
            }

            changed |= DrawFontPackRow(
                packID: localPack.ID,
                displayName: localPack.DisplayName,
                sourceLabel: Text("Source.Local"),
                isPreset: false,
                isInstalled: true,
                preset: default,
                detailLayout: detailLayout,
                headers: headers,
                rowContentHeight: rowContentHeight,
                rowHeight: rowHeight,
                buttonGap: buttonGap,
                downloadLabel: downloadLabel,
                downloadBtnSize: downloadBtnSize,
                cancelLabel: cancelLabel,
                cancelBtnSize: cancelBtnSize,
                applyLabel: applyLabel,
                applyBtnSize: applyBtnSize,
                deleteLabel: deleteLabel,
                deleteBtnSize: deleteBtnSize);
        }

        return changed;
    }

    private bool DrawFontPackRow
    (
        string               packID,
        string               displayName,
        string               sourceLabel,
        bool                 isPreset,
        bool                 isInstalled,
        FontPackPreset       preset,
        bool                 detailLayout,
        ReadOnlySpan<string> headers,
        float                rowContentHeight,
        float                rowHeight,
        float                buttonGap,
        string               downloadLabel,
        Vector2              downloadBtnSize,
        string               cancelLabel,
        Vector2              cancelBtnSize,
        string               applyLabel,
        Vector2              applyBtnSize,
        string               deleteLabel,
        Vector2              deleteBtnSize
    )
    {
        var changed = false;
        var isDownloadingThis = string.Equals(activeDownloadPackID, packID, StringComparison.Ordinal);
        var isAnyDownloading = activeDownloadPackID.Length > 0;
        var isReloadingThis = IsEnabled && IsFontReloadPending && string.Equals(fontLoader.AppliedPackID, packID, StringComparison.Ordinal);
        var isApplied = IsEnabled && !isReloadingThis && string.Equals(fontLoader.AppliedPackID, packID, StringComparison.Ordinal);
        var isSelected = config.EnableCustomFont && string.Equals(config.SelectedFontPackID, packID, StringComparison.Ordinal);

        string statusText;
        Vector4? statusColor = null;
        if (isDownloadingThis)
        {
            statusText = activeDownloadExtracting
                ? Text("PackStatus.Extracting")
                : string.Format(Text("PackStatus.Downloading"), Volatile.Read(ref activeDownloadProgress) * 100f);
            statusColor = OmniTheme.Tokens.Warning;
        }
        else if (isReloadingThis)
        {
            statusText  = Text("StatusFontReloading");
            statusColor = OmniTheme.Tokens.Warning;
        }
        else if (isApplied)
        {
            statusText  = Text("PackStatus.Active");
            statusColor = OmniTheme.Tokens.Success;
        }
        else if (isSelected && isInstalled)
        {
            statusText  = Text("PackStatus.Selected");
            statusColor = OmniTheme.Tokens.Warning;
        }
        else if (isInstalled)
        {
            statusText = Text("PackStatus.Downloaded");
        }
        else
        {
            statusText  = Text("PackStatus.NotDownloaded");
            statusColor = ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
        }

        using var rowID = ImRaii.PushId(packID);
        ImGui.TableNextRow(ImGuiTableRowFlags.None, detailLayout ? 0f : rowHeight);

        OmniControls.NextTableField(headers[0], detailLayout);
        OmniControls.TableTextCentered(displayName, detailLayout ? 0f : rowContentHeight, null, centerHorizontally: false);

        OmniControls.NextTableField(headers[1], detailLayout);
        OmniControls.TableTextCentered(sourceLabel, detailLayout ? 0f : rowContentHeight);

        OmniControls.NextTableField(headers[2], detailLayout);
        OmniControls.TableTextCentered(statusText, detailLayout ? 0f : rowContentHeight, statusColor);

        OmniControls.NextTableField(headers[3], detailLayout);
        if (isDownloadingThis)
        {
            if (!detailLayout)
            {
                OmniControls.CenterTableItem(cancelBtnSize, rowContentHeight);
            }

            if (OmniControls.SmallButton($"{cancelLabel}##cancel", false, cancelBtnSize))
            {
                CancelActiveFontDownload();
            }
        }
        else if (!isInstalled && isPreset)
        {
            if (!detailLayout)
            {
                OmniControls.CenterTableItem(downloadBtnSize, rowContentHeight);
            }

            using (ImRaii.Disabled(isAnyDownloading))
            {
                if (OmniControls.SmallButton($"{downloadLabel}##dl", false, downloadBtnSize))
                {
                    StartPresetDownload(preset);
                }
            }
        }
        else
        {
            var groupWidth = applyBtnSize.X + buttonGap + deleteBtnSize.X;
            if (!detailLayout)
            {
                OmniControls.CenterTableItem(new Vector2(groupWidth, applyBtnSize.Y), rowContentHeight);
            }

            using (ImRaii.Group())
            {
                using (ImRaii.Disabled(isAnyDownloading || IsFontReloadPending || isApplied))
                {
                    if (OmniControls.SmallButton($"{applyLabel}##apply", isSelected, applyBtnSize))
                    {
                        config.EnableCustomFont   = true;
                        config.SelectedFontPackID = packID;
                        lastFontOperationError    = string.Empty;
                        changed                   = true;
                        if (IsEnabled)
                        {
                            SyncFontState(triggerReload: true);
                        }
                    }
                }

                ImGui.SameLine(0f, buttonGap);
                using (ImRaii.Disabled(isAnyDownloading || IsFontReloadPending))
                {
                    if (OmniControls.SmallButton($"{deleteLabel}##del", false, deleteBtnSize))
                    {
                        changed |= RemoveInstalledPack(packID);
                    }
                }
            }
        }

        return changed;
    }

    private void StartPresetDownload(FontPackPreset preset)
    {
        var isChineseArch = FontPackFiles.IsChineseFontArchitecture();
        var url = preset.GetDownloadURL(isChineseArch);
        if (string.IsNullOrEmpty(url))
        {
            return;
        }

        CancelActiveFontDownload();
        lastFontOperationError   = string.Empty;
        activeDownloadPackID     = preset.ID;
        activeDownloadProgress   = 0f;
        activeDownloadExtracting = false;

        var displayName = Text(preset.LocalizationKey);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(InstanceLifetime.CancellationToken);
        activeDownloadCTS = cts;
        var task = Task.Run(() => RunPresetDownloadAsync(preset.ID, displayName, preset.GitRef, url, isChineseArch, cts.Token));
        InstanceLifetime.Track(task);
    }

    private async Task RunPresetDownloadAsync
    (
        string            packID,
        string            displayName,
        string            sourceRef,
        string            url,
        bool              isChineseArch,
        CancellationToken cancellationToken
    )
    {
        Directory.CreateDirectory(fontStore.RootDirectory);
        var tempDir = Path.Combine(fontStore.RootDirectory, $".dl_{Guid.NewGuid():N}"[..12]);
        var tempTtmp2 = Path.Combine(tempDir, "font.ttmp2");

        try
        {
            Directory.CreateDirectory(tempDir);
            var client = HTTPClientHelper.Instance().Get(
                FONT_HTTP_CLIENT_NAME,
                new HTTPClientOptions
                {
                    Timeout   = TimeSpan.FromMinutes(10),
                    UserAgent = "OmniToolbox/1.0"
                });

            using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var totalBytes = response.Content.Headers.ContentLength ?? -1L;

                await using var netStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var fileStream = File.Create(tempTtmp2);

                var buffer = new byte[256 * 1024];
                var totalRead = 0L;
                int bytesRead;
                while ((bytesRead = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    totalRead += bytesRead;
                    if (totalBytes > 0L)
                    {
                        Volatile.Write(ref activeDownloadProgress, Math.Clamp((float)totalRead / totalBytes, 0f, 1f));
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            activeDownloadExtracting = true;

            var extractResult = fontStore.InstallPresetFromTtmp2(tempTtmp2, packID, displayName, sourceRef, isChineseArch);
            _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
            {
                if (!extractResult.Success)
                {
                    lastFontOperationError = FormatExtractError(extractResult);
                    return;
                }

                lastFontOperationError = string.Empty;
                if (config.SelectedFontPackID.Length == 0 ||
                    string.Equals(config.SelectedFontPackID, packID, StringComparison.Ordinal))
                {
                    config.SelectedFontPackID = packID;
                    saveConfig();
                }

                if (IsEnabled && config.EnableCustomFont &&
                    string.Equals(config.SelectedFontPackID, packID, StringComparison.Ordinal))
                {
                    SyncFontState(triggerReload: true);
                }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
                lastFontOperationError = string.Format(Text("Error.DownloadFailed"), ex.Message));
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
            }

            if (string.Equals(activeDownloadPackID, packID, StringComparison.Ordinal))
            {
                activeDownloadPackID     = string.Empty;
                activeDownloadProgress   = 0f;
                activeDownloadExtracting = false;
            }
        }
    }

    private void CancelActiveFontDownload()
    {
        var cts = Interlocked.Exchange(ref activeDownloadCTS, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
            }

            cts.Dispose();
        }

        activeDownloadPackID     = string.Empty;
        activeDownloadProgress   = 0f;
        activeDownloadExtracting = false;
    }

    private void OpenLocalPackImportDialog()
    {
        fileDialogManager.OpenFileDialog(
            Text("ImportDialogTitle"),
            ".ttmp2",
            (selected, path) =>
            {
                if (!selected || string.IsNullOrWhiteSpace(path))
                {
                    return;
                }

                var isChineseArch = FontPackFiles.IsChineseFontArchitecture();
                var importTask = Task.Run(() =>
                {
                    var result = fontStore.ImportLocalTtmp2(path, isChineseArch);
                    _ = DalamudServices.Framework.RunOnFrameworkThread(() =>
                    {
                        if (!result.Success)
                        {
                            lastFontOperationError = FormatExtractError(result);
                            return;
                        }

                        lastFontOperationError    = string.Empty;
                        config.SelectedFontPackID = result.Pack.ID;
                        saveConfig();

                        if (IsEnabled && config.EnableCustomFont)
                        {
                            SyncFontState(triggerReload: true);
                        }
                    });
                });
                InstanceLifetime.Track(importTask);
            });
    }

    private bool RemoveInstalledPack(string packID)
    {
        var configChanged = false;
        if (string.Equals(config.SelectedFontPackID, packID, StringComparison.Ordinal))
        {
            config.SelectedFontPackID = string.Empty;
            configChanged             = true;
        }

        if (IsEnabled && string.Equals(fontLoader.AppliedPackID, packID, StringComparison.Ordinal))
        {
            SyncFontState(triggerReload: true);
        }

        if (fontLoader.WasPackServedInSession(packID))
        {
            fontLoader.DeferPackRemoval(packID);
        }
        else
        {
            fontStore.DeletePack(packID);
        }

        return configChanged;
    }

    private bool TryPickFirstInstalledPackID(out string packID)
    {
        var isChineseArch = FontPackFiles.IsChineseFontArchitecture();
        foreach (var preset in OfficialPresets)
        {
            if (preset.GetRelativePath(isChineseArch) is not null &&
                !fontLoader.IsPendingRemoval(preset.ID) &&
                fontStore.IsInstalled(preset.ID))
            {
                packID = preset.ID;
                return true;
            }
        }

        var installed = fontStore.ListInstalled(fontLoader.IsPendingRemoval);
        if (installed.Count > 0)
        {
            packID = installed[0].ID;
            return true;
        }

        packID = string.Empty;
        return false;
    }

    private string ResolvePackDisplayName(string packID)
    {
        foreach (var preset in OfficialPresets)
        {
            if (string.Equals(preset.ID, packID, StringComparison.Ordinal))
            {
                return Text(preset.LocalizationKey);
            }
        }

        return fontStore.TryGetInstalled(packID)?.DisplayName ?? packID;
    }

    private string FormatExtractError(FontPackExtractResult result) => result.ErrorKind switch
    {
        FontPackErrorKind.IncompatibleArch => Text("Error.IncompatibleArch"),
        FontPackErrorKind.AtlasLimitExceeded => string.Format(
            Text("Error.AtlasLimitExceeded"), result.OffendingCount, result.LimitCount),
        FontPackErrorKind.PathTooLong => Text("Error.PathTooLong"),
        _ => string.Format(Text("Error.InvalidTtmp2"), result.Detail)
    };

    private string FormatFontError(FontPackErrorKind kind, string detail) => kind switch
    {
        FontPackErrorKind.IncompatibleArch => Text("Error.IncompatibleArch"),
        FontPackErrorKind.PathTooLong => Text("Error.PathTooLong"),
        FontPackErrorKind.None => string.Format(Text("Error.HookFailed"), detail),
        _ => string.Format(Text("Error.InvalidTtmp2"), detail)
    };

    private bool DrawCheckboxWithHelp(string key, ref bool value, float helpSpacing)
    {
        var label = Text(key);
        var changed = false;
        using (ImRaii.Group())
        {
            changed |= OmniControls.Checkbox(label, ref value);
            ImGui.SameLine(0f, helpSpacing);
            OmniControls.HelpIcon(Text($"{key}.Help"), referenceText: label);
        }

        return changed;
    }

    private static void DrawSectionDivider()
    {
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
    }
}
