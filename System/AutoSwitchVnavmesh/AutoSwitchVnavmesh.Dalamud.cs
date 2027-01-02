using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TreeTools.Dalamud;

namespace OmniToolbox.TreePublic;

internal enum NavexStatus
{
    NotInstalled,
    Disabled,
    Enabled
}

internal enum NavexEnsureStatus
{
    Configured,
    AlreadyEnabled,
    Failed
}

internal readonly record struct NavexSnapshot
(
    NavexStatus Status,
    string      Version
);

internal readonly record struct NavexEnsureResult
(
    NavexEnsureStatus Status,
    string?           Error = null
);

internal readonly record struct NavexSetupResult
(
    bool    Succeeded,
    string  Version,
    string? Error = null
);

internal sealed class DalamudNavexBridge
{
    internal const string NAVEX_REPO_URL = "https://plugins.atmoomen.top/pluginmaster.json";

    private DalamudPluginInternals? internals;

    public NavexSnapshot ReadSnapshot(out string? error)
    {
        error = null;
        if (!EnsureInitialized(out error))
            return default;

        try
        {
            var navex = SelectPreferredEntry(GetInstalledNavexEntries(includeBroken: false));
            var status = navex is null
                ? NavexStatus.NotInstalled
                : navex.IsLoaded
                    ? NavexStatus.Enabled
                    : NavexStatus.Disabled;
            return new(status, navex?.VersionText ?? string.Empty);
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return default;
        }
    }

    public async Task<NavexEnsureResult> EnsureEnabledAsync(CancellationToken cancellationToken)
    {
        if (!EnsureInitialized(out var initError))
            return new(NavexEnsureStatus.Failed, initError);

        try
        {
            ThrowIfStopping(cancellationToken);
            await WaitForStableStateAsync(cancellationToken).ConfigureAwait(false);

            var allEntries  = GetInstalledNavexEntries(includeBroken: true);
            var usableEntry = SelectPreferredEntry(allEntries.Where(static item => item.IsUsable));

            if (usableEntry is not null)
            {
                if (usableEntry.IsLoaded)
                {
                    await EvictBrokenEntriesAsync(
                        allEntries.Where(item => item.WorkingPluginID != usableEntry.WorkingPluginID && !item.IsLoaded && !item.IsUsable),
                        cancellationToken).ConfigureAwait(false);
                    return new(NavexEnsureStatus.AlreadyEnabled);
                }

                if (CheckDLLExists(usableEntry.LocalPlugin))
                {
                    await EvictBrokenEntriesAsync(
                        allEntries.Where(item => item.WorkingPluginID != usableEntry.WorkingPluginID && !item.IsLoaded && !item.IsUsable),
                        cancellationToken).ConfigureAwait(false);

                    await EnableAndLoadEntryAsync(usableEntry, cancellationToken).ConfigureAwait(false);
                    if (ReadIsLoaded(usableEntry.LocalPlugin))
                        return new(NavexEnsureStatus.Configured);
                    if (CheckDLLExists(usableEntry.LocalPlugin))
                        return new(NavexEnsureStatus.Failed, "Navex did not finish loading.");
                }
            }

            if (allEntries.Any(static item => item.IsUnloadError))
                return new(NavexEnsureStatus.Failed, "Existing Navex failed to unload previously; please restart Dalamud.");

            var remote = await ResolveRemoteManifestAsync(refreshIfPresent: false, cancellationToken).ConfigureAwait(false);
            if (remote is null)
                return new(NavexEnsureStatus.Failed, $"Cannot fetch Navex manifest from {NAVEX_REPO_URL}.");

            if (internals!.InstallPluginMethod is null)
                return new(NavexEnsureStatus.Failed, "Dalamud plugin installation method is unavailable.");

            await EvictBrokenEntriesAsync(
                GetInstalledNavexEntries(includeBroken: true).Where(static item => !item.IsLoaded && !item.IsUsable),
                cancellationToken).ConfigureAwait(false);

            await internals.InstallPluginAsync(remote.Manifest, false, internals.InstallerLoadReason, cancellationToken)
                .ConfigureAwait(false);
            await WaitForStableStateAsync(cancellationToken).ConfigureAwait(false);

            var freshEntry = SelectPreferredEntry(GetInstalledNavexEntries(includeBroken: false));
            if (freshEntry is null)
                return new(NavexEnsureStatus.Failed, "Navex did not finish installing.");

            if (!freshEntry.IsLoaded && CheckDLLExists(freshEntry.LocalPlugin))
                await EnableAndLoadEntryAsync(freshEntry, cancellationToken).ConfigureAwait(false);

            return ReadIsLoaded(freshEntry.LocalPlugin)
                ? new(NavexEnsureStatus.Configured)
                : new(NavexEnsureStatus.Failed, "Navex did not finish loading.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new(NavexEnsureStatus.Failed, exception.GetBaseException().Message);
        }
    }

    public async Task<NavexSetupResult> SetupOrUpdateAsync(CancellationToken cancellationToken)
    {
        if (!EnsureInitialized(out var initError))
            return new(false, string.Empty, initError);

        try
        {
            ThrowIfStopping(cancellationToken);
            if (internals!.InstallPluginMethod is null ||
                internals.UpdateSinglePluginMethod is null ||
                internals.AvailablePluginUpdateCtor is null)
                return new(false, string.Empty, "Dalamud plugin installation methods are unavailable.");

            await WaitForStableStateAsync(cancellationToken).ConfigureAwait(false);
            var initialEntries = GetInstalledNavexEntries(includeBroken: true);
            if (initialEntries.Any(static entry => entry.IsUnloadError))
                return new(false, string.Empty, "Existing Navex failed to unload previously; please restart Dalamud.");

            var remote = await ResolveRemoteManifestAsync(refreshIfPresent: true, cancellationToken).ConfigureAwait(false);
            if (remote is null)
                return new(false, string.Empty, $"Cannot fetch Navex manifest from {NAVEX_REPO_URL}.");

            await EvictBrokenEntriesAsync(
                GetInstalledNavexEntries(includeBroken: true).Where(static item => !item.IsLoaded && !item.IsUsable),
                cancellationToken).ConfigureAwait(false);

            var installed = SelectPreferredEntry(GetInstalledNavexEntries(includeBroken: false));
            if (installed is null)
            {
                await internals.InstallPluginAsync(remote.Manifest, false, internals.InstallerLoadReason, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (remote.Version is not null && (installed.Version is null || installed.Version < remote.Version))
            {
                var updateMetadata = internals.AvailablePluginUpdateCtor.Invoke([installed.LocalPlugin, remote.Manifest, false]);
                await internals.UpdateSinglePluginAsync(updateMetadata, false, false, cancellationToken)
                    .ConfigureAwait(false);
            }

            await WaitForStableStateAsync(cancellationToken).ConfigureAwait(false);
            var finalEntry = SelectPreferredEntry(GetInstalledNavexEntries(includeBroken: false));
            if (finalEntry is null)
                return new(false, string.Empty, "Navex was not detected after setup.");

            if (!finalEntry.IsLoaded && CheckDLLExists(finalEntry.LocalPlugin))
                await EnableAndLoadEntryAsync(finalEntry, cancellationToken).ConfigureAwait(false);

            var snapshot = ReadSnapshot(out _);
            var version = !string.IsNullOrEmpty(snapshot.Version)
                ? snapshot.Version
                : remote.Version?.ToString() ?? NavexNavigation.INTERNAL_NAME;
            return snapshot.Status == NavexStatus.Enabled
                ? new(true, version)
                : new(false, version, "Navex did not finish loading.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new(false, string.Empty, exception.GetBaseException().Message);
        }
    }

    private async Task<RemoteNavexEntry?> ResolveRemoteManifestAsync
    (
        bool              refreshIfPresent,
        CancellationToken cancellationToken
    )
    {
        var remote = FindLatestRemoteManifest();
        if (remote is null && internals!.WaitForReposMethod is not null)
        {
            await InvokeTaskAsync(internals.WaitForReposMethod, internals.PluginManager, null).ConfigureAwait(false);
            ThrowIfStopping(cancellationToken);
            remote = FindLatestRemoteManifest();
        }

        if (remote is null)
        {
            await EnsureRepositoryEnabledAndReloadedAsync(NAVEX_REPO_URL, cancellationToken).ConfigureAwait(false);
            return FindLatestRemoteManifest();
        }

        if (refreshIfPresent)
        {
            await ReloadMatchingRepositoryAsync(remote.RepoURL ?? NAVEX_REPO_URL, cancellationToken).ConfigureAwait(false);
            remote = FindLatestRemoteManifest() ?? remote;
        }

        return remote;
    }

    private async Task EnableAndLoadEntryAsync
    (
        LocalNavexEntry   targetEntry,
        CancellationToken cancellationToken
    )
    {
        ThrowIfStopping(cancellationToken);
        await WaitForProfileManagerIdleAsync(cancellationToken).ConfigureAwait(false);

        await internals!.SetPluginWantStateAsync(targetEntry.WorkingPluginID, targetEntry.InternalName, true)
            .ConfigureAwait(false);

        await InvokeTaskAsync(internals.ApplyAllWantStatesMethod, internals.ProfileManager,
            ["OmniToolbox.AutoSwitchVnavmesh.Enable"]).ConfigureAwait(false);

        if (!ReadIsLoaded(targetEntry.LocalPlugin))
        {
            ThrowIfStopping(cancellationToken);
            if (!CheckDLLExists(targetEntry.LocalPlugin))
                return;
            if (string.Equals(ReadPluginState(targetEntry.LocalPlugin), "UnloadError", StringComparison.Ordinal))
                throw new InvalidOperationException("Navex failed to unload previously; please restart Dalamud.");

            await InvokeTaskAsync(internals.LocalLoadMethod, targetEntry.LocalPlugin,
                [internals.InstallerLoadReason, false, cancellationToken]).ConfigureAwait(false);
        }
    }

    private async Task EnsureRepositoryEnabledAndReloadedAsync
    (
        string            targetURL,
        CancellationToken cancellationToken
    )
    {
        var changed = false;
        await DalamudServices.RunOnFramework(() =>
        {
            var catalog = new DalamudRepositoryCatalog();
            var states  = catalog.ReadStates(out var readError);
            if (readError is not null)
                throw new InvalidOperationException(readError);

            var nextStates = states.Select(static state => state.Clone()).ToList();
            var normalized = DalamudRepositoryCatalog.NormalizeURL(targetURL);
            var existing = nextStates.FirstOrDefault(state =>
                DalamudRepositoryCatalog.NormalizeURL(state.URL).Equals(normalized, StringComparison.OrdinalIgnoreCase));
            var mutated = false;
            if (existing is not null)
            {
                if (!existing.IsEnabled)
                {
                    existing.IsEnabled = true;
                    mutated            = true;
                }
            }
            else
            {
                nextStates.Add(new()
                {
                    URL       = targetURL,
                    IsEnabled = true,
                    Index     = nextStates.Count
                });
                mutated = true;
            }

            if (mutated)
            {
                catalog.RestoreStates(nextStates, out var restoreError);
                if (restoreError is not null)
                    throw new InvalidOperationException(restoreError);
                if (!catalog.Save(states, out var saveError))
                    throw new InvalidOperationException(saveError ?? "Failed to save Dalamud repository configuration.");
            }

            changed = mutated;
        }).ConfigureAwait(false);

        if (changed)
            await InvokeTaskAsync(internals!.SetPluginReposMethod, internals.PluginManager, [false]).ConfigureAwait(false);

        await ReloadMatchingRepositoryAsync(targetURL, cancellationToken, onlyWhenNotSuccess: changed).ConfigureAwait(false);
    }

    private async Task ReloadMatchingRepositoryAsync
    (
        string            targetURL,
        CancellationToken cancellationToken,
        bool              onlyWhenNotSuccess = false
    )
    {
        if (internals!.WaitForReposMethod is not null)
            await InvokeTaskAsync(internals.WaitForReposMethod, internals.PluginManager, null).ConfigureAwait(false);

        if (internals.ReposProperty?.GetValue(internals.PluginManager) is not IEnumerable repos ||
            internals.ReloadRepoMethod is null)
            return;

        var normalizedTarget = DalamudRepositoryCatalog.NormalizeURL(targetURL);
        if (normalizedTarget.Length == 0)
            return;

        foreach (var repo in repos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (repo is null)
                continue;
            if (internals.RepoIsEnabledProperty?.GetValue(repo) as bool? == false)
                continue;
            var repoURL = internals.RepoMasterURLProperty?.GetValue(repo) as string;
            if (string.IsNullOrWhiteSpace(repoURL))
                continue;
            if (!DalamudRepositoryCatalog.NormalizeURL(repoURL).Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
                continue;
            if (onlyWhenNotSuccess &&
                string.Equals(internals.RepoStateProperty?.GetValue(repo)?.ToString(), "Success", StringComparison.Ordinal))
                continue;
            await InvokeTaskAsync(internals.ReloadRepoMethod, internals.PluginManager, [repo]).ConfigureAwait(false);
        }
    }

    private RemoteNavexEntry? FindLatestRemoteManifest()
    {
        if (internals!.ReposProperty?.GetValue(internals.PluginManager) is not IEnumerable repos)
            return null;

        RemoteNavexEntry? best = null;
        foreach (var repo in repos)
        {
            if (repo is null)
                continue;
            if (internals.RepoIsEnabledProperty?.GetValue(repo) as bool? == false)
                continue;
            if (!string.Equals(internals.RepoStateProperty?.GetValue(repo)?.ToString(), "Success", StringComparison.Ordinal))
                continue;
            if (internals.RepoPluginMasterProperty?.GetValue(repo) is not IEnumerable manifests)
                continue;

            var repoURL = internals.RepoMasterURLProperty?.GetValue(repo) as string;
            foreach (var manifest in manifests)
            {
                if (manifest is null)
                    continue;
                var internalName = internals.RemoteInternalNameProperty?.GetValue(manifest) as string;
                if (!string.Equals(internalName, NavexNavigation.INTERNAL_NAME, StringComparison.OrdinalIgnoreCase))
                    continue;

                var version = internals.RemoteAssemblyVersionProperty?.GetValue(manifest) as Version;
                if (best is null || (version is not null && (best.Version is null || version > best.Version)))
                    best = new(manifest, version, repoURL);
            }
        }

        return best;
    }

    private async Task EvictBrokenEntriesAsync
    (
        IEnumerable<LocalNavexEntry> entries,
        CancellationToken            cancellationToken
    )
    {
        var list = entries.ToList();
        if (list.Count == 0)
            return;

        foreach (var entry in list)
        {
            ThrowIfStopping(cancellationToken);
            if (ReadIsLoaded(entry.LocalPlugin))
                continue;

            var state = ReadPluginState(entry.LocalPlugin);
            if (state is "Loading" or "Unloading" or "UnloadError")
                continue;

            var dllExists = CheckDLLExists(entry.LocalPlugin);
            if (dllExists && state == "Unloaded" && !entry.IsScheduledForDeletion)
                continue;

            await internals!.RemovePluginFromProfilesAsync(entry.WorkingPluginID, entry.InternalName, fallbackToDisable: true, cancellationToken)
                .ConfigureAwait(false);
            await RemoveLocalPluginEntryAsync(entry.LocalPlugin, state).ConfigureAwait(false);
        }
    }

    private async Task RemoveLocalPluginEntryAsync(object localPlugin, string state)
    {
        var hasEverStartedLoad = internals!.LocalHasEverStartedLoadProperty?.GetValue(localPlugin) as bool? == true;
        var removed            = false;

        if (internals.RemovePluginMethod is not null && (state == "Unloaded" || !hasEverStartedLoad))
        {
            try
            {
                var result = internals.RemovePluginMethod.Invoke(internals.PluginManager, [localPlugin]);
                if (result is Task removeTask)
                    await removeTask.ConfigureAwait(false);
                removed = true;
            }
            catch
            {
                removed = false;
            }
        }

        // LoadError / DependencyResolutionFailed 实例会被官方 RemovePlugin 拒绝移除，需在列表锁内移除后才能同路径重装。
        if (!removed && state is "LoadError" or "DependencyResolutionFailed" &&
            internals.InstalledPluginsListField?.GetValue(internals.PluginManager) is IList installedList)
        {
            var listLock = internals.PluginListLockField?.GetValue(internals.PluginManager);
            if (listLock is Lock typedLock)
            {
                using (typedLock.EnterScope())
                {
                    if (installedList.Contains(localPlugin))
                    {
                        installedList.Remove(localPlugin);
                        removed = true;
                    }
                }
            }
            else if (listLock is not null)
            {
                lock (listLock)
                {
                    if (installedList.Contains(localPlugin))
                    {
                        installedList.Remove(localPlugin);
                        removed = true;
                    }
                }
            }

            if (removed)
            {
                internals.NotifyInstalledPluginsChangedMethod?.Invoke(internals.PluginManager, null);
                internals.NotifyAvailablePluginsChangedMethod?.Invoke(internals.PluginManager, null);
            }
        }

        if (removed)
            await DisposeLocalPluginAsync(localPlugin).ConfigureAwait(false);
    }

    private async Task DisposeLocalPluginAsync(object localPlugin)
    {
        if (internals!.LocalDisposeAsyncMethod is null)
            return;

        try
        {
            var result = internals.LocalDisposeAsyncMethod.Invoke(localPlugin, null);
            if (result is ValueTask valueTask)
                await valueTask.ConfigureAwait(false);
            else if (result is Task task)
                await task.ConfigureAwait(false);
        }
        catch
        {
            // 残留损坏实例的释放异常不阻断清理流程。
        }
    }

    private async Task WaitForStableStateAsync(CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (Environment.TickCount64 < deadline)
        {
            ThrowIfStopping(cancellationToken);
            var busy          = internals!.ProfileManagerIsBusyProperty?.GetValue(internals.ProfileManager) as bool? == true;
            var transitioning = GetInstalledNavexEntries(includeBroken: true).Any(static item => item.IsTransitioning);
            if (!busy && !transitioning)
                return;
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WaitForProfileManagerIdleAsync(CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + 5_000;
        while (Environment.TickCount64 < deadline)
        {
            ThrowIfStopping(cancellationToken);
            if (internals!.ProfileManagerIsBusyProperty?.GetValue(internals.ProfileManager) as bool? != true)
                return;
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void ThrowIfStopping(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (DalamudServices.IsUnloading)
            throw new OperationCanceledException(cancellationToken);
    }

    private static LocalNavexEntry? SelectPreferredEntry(IEnumerable<LocalNavexEntry> entries) => entries
        .OrderByDescending(static item => item.IsLoaded)
        .ThenByDescending(static item => item.IsUsable)
        .ThenByDescending(static item => item.Version)
        .FirstOrDefault();

    private List<LocalNavexEntry> GetInstalledNavexEntries(bool includeBroken = false)
    {
        var result = new List<LocalNavexEntry>(2);
        if (internals!.InstalledPluginsProperty.GetValue(internals.PluginManager) is not IEnumerable plugins)
            return result;

        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;
            var internalName = internals.LocalInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(internalName, NavexNavigation.INTERNAL_NAME, StringComparison.OrdinalIgnoreCase))
                continue;
            if (internals.LocalIsBannedProperty?.GetValue(plugin) as bool? == true ||
                internals.LocalIsDecommissionedProperty?.GetValue(plugin) as bool? == true)
                continue;

            var manifest = internals.LocalManifestProperty?.GetValue(plugin);
            var isScheduledForDeletion = manifest is not null &&
                                         internals.ManifestScheduledForDeletionProperty?.GetValue(manifest) as bool? == true;
            if (!includeBroken && isScheduledForDeletion)
                continue;

            if (internals.LocalWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            var version   = internals.LocalEffectiveVersionProperty?.GetValue(plugin) as Version;
            var isLoaded  = ReadIsLoaded(plugin);
            var dllExists = CheckDLLExists(plugin);
            var state     = ReadPluginState(plugin);
            var entry = new LocalNavexEntry(
                plugin,
                workingID,
                internalName!,
                isLoaded,
                dllExists,
                state,
                isScheduledForDeletion,
                version,
                version?.ToString() ?? string.Empty);

            if (!includeBroken && !entry.IsUsable)
                continue;

            result.Add(entry);
        }

        return result;
    }

    private bool CheckDLLExists(object localPlugin)
    {
        if (internals!.LocalDLLFileProperty is null)
            return true;
        if (internals.LocalDLLFileProperty.GetValue(localPlugin) is not FileInfo dllFile)
            return false;
        dllFile.Refresh();
        return dllFile.Exists;
    }

    private string ReadPluginState(object localPlugin) =>
        internals!.LocalStateProperty?.GetValue(localPlugin)?.ToString() ?? string.Empty;

    private bool ReadIsLoaded(object localPlugin) =>
        internals!.LocalIsLoadedProperty?.GetValue(localPlugin) as bool? == true;

    private static async Task InvokeTaskAsync(MethodInfo? method, object? instance, object?[]? parameters)
    {
        if (method is null || instance is null)
            throw new InvalidOperationException("Required Dalamud method is unavailable.");
        if (method.Invoke(instance, parameters) is Task task)
            await task.ConfigureAwait(false);
    }

    private bool EnsureInitialized(out string? error)
    {
        error = null;
        if (internals is not null)
            return true;

        return DalamudPluginInternals.TryGet(out internals, out error);
    }

    private sealed record LocalNavexEntry
    (
        object   LocalPlugin,
        Guid     WorkingPluginID,
        string   InternalName,
        bool     IsLoaded,
        bool     DLLExists,
        string   State,
        bool     IsScheduledForDeletion,
        Version? Version,
        string   VersionText
    )
    {
        public bool IsUnloadError => string.Equals(State, "UnloadError", StringComparison.Ordinal);

        public bool IsFaulted => State is "LoadError" or "UnloadError" or "DependencyResolutionFailed";

        public bool IsTransitioning => State is "Loading" or "Unloading";

        public bool IsUsable => IsLoaded || (DLLExists && !IsFaulted && !IsScheduledForDeletion);
    }

    private sealed record RemoteNavexEntry
    (
        object   Manifest,
        Version? Version,
        string?  RepoURL
    );
}
