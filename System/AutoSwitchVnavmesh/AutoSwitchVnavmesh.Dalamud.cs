using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OmenTools.Dalamud;
using TreeTools.Dalamud;

namespace OmniToolbox.TreePublic;

internal enum VnavmeshVariant
{
    None,
    Original,
    Navex
}

internal enum VnavmeshSwitchStatus
{
    Switched,
    AlreadyActive,
    TargetNotInstalled,
    Failed
}

internal readonly record struct VnavmeshSnapshot
(
    bool            HasOriginal,
    bool            HasNavex,
    bool            IsOriginalLoaded,
    bool            IsNavexLoaded,
    bool            IsLegacyCNLoaded,
    string          OriginalVersion,
    string          NavexVersion,
    VnavmeshVariant ActiveVariant
);

internal readonly record struct VnavmeshSwitchResult
(
    VnavmeshSwitchStatus Status,
    VnavmeshVariant      Target,
    string?              Error = null
);

internal readonly record struct VnavmeshSetupResult
(
    bool    Succeeded,
    string  OriginalVersion,
    string  NavexVersion,
    string? Error = null
);

internal sealed partial class DalamudVnavmeshBridge
{
    private const string VNAVMESH_INTERNAL_NAME = "vnavmesh";

    internal const string ORIGINAL_REPO_URL = "https://puni.sh/api/repository/veyn";
    internal const string NAVEX_REPO_URL    = "https://plugins.atmoomen.top/pluginmaster.json";

    private DalamudPluginInternals? internals;

    public bool CanAutoRestoreVariant(VnavmeshVariant variant)
    {
        if (variant is not (VnavmeshVariant.Navex or VnavmeshVariant.Original))
            return false;
        if (!EnsureInitialized(out _))
            return false;

        try
        {
            return FindLatestRemoteManifest(variant) is not null;
        }
        catch
        {
            return false;
        }
    }

    public VnavmeshSnapshot ReadSnapshot(out string? error)
    {
        error = null;
        if (!EnsureInitialized(out error))
            return default;

        try
        {
            var entries = GetInstalledVnavmeshEntries(includeBroken: false);
            var original = SelectPreferredEntry(entries, VnavmeshVariant.Original);
            var navex = SelectPreferredEntry(entries, VnavmeshVariant.Navex);
            var isOriginalLoaded = original is { IsLoaded: true };
            var isNavexLoaded = navex is { IsLoaded: true };
            var isLegacyCNLoaded = entries.Any(static entry => entry.IsLegacyCN && entry.IsLoaded);
            var active = isNavexLoaded ? VnavmeshVariant.Navex
                : isOriginalLoaded ? VnavmeshVariant.Original
                : VnavmeshVariant.None;
            return new(
                original is not null,
                navex is not null,
                isOriginalLoaded,
                isNavexLoaded,
                isLegacyCNLoaded,
                original?.VersionText ?? string.Empty,
                navex?.VersionText ?? string.Empty,
                active);
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return default;
        }
    }

    public async Task<VnavmeshSwitchResult> SwitchAsync(VnavmeshVariant target, CancellationToken cancellationToken)
    {
        if (target is not (VnavmeshVariant.Navex or VnavmeshVariant.Original))
            return new(VnavmeshSwitchStatus.Failed, target, "Invalid target variant.");

        if (!EnsureInitialized(out var initError))
            return new(VnavmeshSwitchStatus.Failed, target, initError);

        try
        {
            ThrowIfStopping(cancellationToken);
            await WaitForStableStateAsync(cancellationToken).ConfigureAwait(false);

            var allEntries = GetInstalledVnavmeshEntries(includeBroken: true);
            var targetEntry = SelectPreferredEntry(allEntries.Where(static item => item.IsUsable), target);

            if (targetEntry is not null)
            {
                var others = allEntries.Where(item => item.WorkingPluginID != targetEntry.WorkingPluginID).ToList();
                var anyOtherLoaded = others.Any(static item => item.IsLoaded);
                if (targetEntry.IsLoaded && !anyOtherLoaded)
                {
                    await EvictBrokenEntriesAsync(others.Where(static item => !item.IsLoaded && !item.IsUsable), cancellationToken)
                        .ConfigureAwait(false);
                    return new(VnavmeshSwitchStatus.AlreadyActive, target);
                }

                // 卸载当前正在运行的版本前先再次确认目标 DLL 仍在磁盘上，避免多开/清理导致文件缺失后把当前版本也卸掉。
                if (targetEntry.IsLoaded || CheckDLLExists(targetEntry.LocalPlugin))
                {
                    var othersToDisable = others.Where(static item => item.IsLoaded || item.IsUsable).ToList();
                    if (othersToDisable.Count > 0)
                        await DisableAndUnloadEntriesAsync(othersToDisable, cancellationToken).ConfigureAwait(false);

                    await EvictBrokenEntriesAsync(
                        allEntries.Where(item => item.WorkingPluginID != targetEntry.WorkingPluginID && !ReadIsLoaded(item.LocalPlugin)),
                        cancellationToken).ConfigureAwait(false);

                    ThrowIfStopping(cancellationToken);
                    if (ReadIsLoaded(targetEntry.LocalPlugin) || CheckDLLExists(targetEntry.LocalPlugin))
                    {
                        if (!ReadIsLoaded(targetEntry.LocalPlugin))
                            await ActivateVariantStorageAsync(target, cancellationToken).ConfigureAwait(false);

                        await EnableAndLoadEntryAsync(targetEntry, cancellationToken).ConfigureAwait(false);
                        if (ReadIsLoaded(targetEntry.LocalPlugin))
                            return new(VnavmeshSwitchStatus.Switched, target);
                        if (CheckDLLExists(targetEntry.LocalPlugin))
                            return new(VnavmeshSwitchStatus.Failed, target, "Target vnavmesh plugin did not finish loading.");
                    }
                }
            }

            // 目标版本未安装或磁盘 DLL 已被 Dalamud CleanupPlugins（重启/多开）清理：
            // 先在不卸载当前运行版本的前提下尝试从已启用库链预下载并自愈重装。
            return await RestoreAndSwitchVariantAsync(target, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new(VnavmeshSwitchStatus.Failed, target, exception.GetBaseException().Message);
        }
    }

    /// <summary>
    /// 添加/启用原版 vnavmesh 与 Navex 库链，刷新后依次安装或更新两者至最新，并仅启用 Navex。
    /// </summary>
    public async Task<VnavmeshSetupResult> EnsureBothInstalledAndLatestAsync(CancellationToken cancellationToken)
    {
        if (!EnsureInitialized(out var initError))
            return new(false, string.Empty, string.Empty, initError);

        try
        {
            ThrowIfStopping(cancellationToken);
            if (internals!.InstallPluginMethod is null ||
                internals.UpdateSinglePluginMethod is null ||
                internals.AvailablePluginUpdateCtor is null)
                return new(false, string.Empty, string.Empty, "Dalamud plugin installation methods are unavailable.");

            await WaitForStableStateAsync(cancellationToken).ConfigureAwait(false);
            var initialEntries = GetInstalledVnavmeshEntries(includeBroken: true);
            if (initialEntries.Any(static entry => entry.IsUnloadError))
                return new(false, string.Empty, string.Empty, "Existing navigation plugin failed to unload previously; please restart Dalamud.");

            // 1. 检查并补齐原版 vnavmesh 与 Navex 对应的第三方插件库链。
            var origManifest = FindLatestRemoteManifest(VnavmeshVariant.Original);
            var navexManifest = FindLatestRemoteManifest(VnavmeshVariant.Navex);
            var reposToEnsure = new List<string>(2);
            if (origManifest is null)
                reposToEnsure.Add(ORIGINAL_REPO_URL);
            if (navexManifest is null)
                reposToEnsure.Add(NAVEX_REPO_URL);

            if (reposToEnsure.Count > 0)
            {
                await EnsureRepositoriesEnabledAndReloadedAsync(reposToEnsure, cancellationToken).ConfigureAwait(false);
                var existingReposToRefresh = new List<string>(2);
                if (!reposToEnsure.Contains(ORIGINAL_REPO_URL))
                    existingReposToRefresh.Add(origManifest?.RepoURL ?? ORIGINAL_REPO_URL);
                if (!reposToEnsure.Contains(NAVEX_REPO_URL))
                    existingReposToRefresh.Add(navexManifest?.RepoURL ?? NAVEX_REPO_URL);

                if (existingReposToRefresh.Count > 0)
                    await ReloadMatchingRepositoriesAsync(existingReposToRefresh, cancellationToken).ConfigureAwait(false);

                origManifest = FindLatestRemoteManifest(VnavmeshVariant.Original);
                navexManifest = FindLatestRemoteManifest(VnavmeshVariant.Navex);
            }
            else
            {
                var reposToRefresh = new List<string>(2)
                {
                    origManifest?.RepoURL ?? ORIGINAL_REPO_URL,
                    navexManifest?.RepoURL ?? NAVEX_REPO_URL
                };
                await ReloadMatchingRepositoriesAsync(reposToRefresh, cancellationToken).ConfigureAwait(false);
                origManifest = FindLatestRemoteManifest(VnavmeshVariant.Original) ?? origManifest;
                navexManifest = FindLatestRemoteManifest(VnavmeshVariant.Navex) ?? navexManifest;
            }

            if (origManifest is null)
                return new(false, string.Empty, string.Empty, $"Cannot fetch original vnavmesh manifest from {ORIGINAL_REPO_URL}.");
            if (navexManifest is null)
                return new(false, string.Empty, string.Empty, $"Cannot fetch Navex manifest from {NAVEX_REPO_URL}.");

            // 2. 先卸载全部已加载的寻路插件（含残留旧版 vnavmesh CN），并清理损坏实例。
            var existingEntries = GetInstalledVnavmeshEntries(includeBroken: true);
            var loadedEntries = existingEntries.Where(static entry => entry.IsLoaded).ToList();
            if (loadedEntries.Count > 0)
                await DisableAndUnloadEntriesAsync(loadedEntries, cancellationToken).ConfigureAwait(false);

            await EvictBrokenEntriesAsync(
                GetInstalledVnavmeshEntries(includeBroken: true).Where(static entry => !entry.IsLoaded && !entry.IsUsable),
                cancellationToken).ConfigureAwait(false);

            // 3. 先安装或更新原版 vnavmesh，完成后立即停用卸载。
            await InstallOrUpdateVariantAsync(VnavmeshVariant.Original, origManifest, cancellationToken).ConfigureAwait(false);
            var afterOriginal = GetInstalledVnavmeshEntries(includeBroken: false);
            var originalEntries = afterOriginal.Where(static entry => entry.Variant == VnavmeshVariant.Original).ToList();
            if (originalEntries.Count == 0)
                return new(false, string.Empty, string.Empty, "Original vnavmesh installation did not complete.");
            await DisableAndUnloadEntriesAsync(originalEntries, cancellationToken).ConfigureAwait(false);

            // 4. 再安装或更新 Navex。
            await InstallOrUpdateVariantAsync(VnavmeshVariant.Navex, navexManifest, cancellationToken).ConfigureAwait(false);

            // 5. 最终切换为 Navex（确保原版 vnavmesh 与残留旧版 CN 保持停用、Navex 保持启用）。
            var finalSwitch = await SwitchAsync(VnavmeshVariant.Navex, cancellationToken).ConfigureAwait(false);
            var snapshot = ReadSnapshot(out _);
            if (!snapshot.HasOriginal || !snapshot.HasNavex)
                return new(false, snapshot.OriginalVersion, snapshot.NavexVersion,
                    "Both original vnavmesh and Navex were not detected after setup.");
            if (finalSwitch.Status == VnavmeshSwitchStatus.Failed)
                return new(false, snapshot.OriginalVersion, snapshot.NavexVersion, finalSwitch.Error);

            return new(true, snapshot.OriginalVersion, snapshot.NavexVersion);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new(false, string.Empty, string.Empty, exception.GetBaseException().Message);
        }
    }

    private async Task<VnavmeshSwitchResult> RestoreAndSwitchVariantAsync
    (
        VnavmeshVariant   target,
        CancellationToken cancellationToken
    )
    {
        ThrowIfStopping(cancellationToken);

        var allEntries = GetInstalledVnavmeshEntries(includeBroken: true);
        if (allEntries.Any(item => item.Variant == target && item.IsUnloadError))
            return new(VnavmeshSwitchStatus.Failed, target, "Target vnavmesh failed to unload previously; please restart Dalamud.");

        var remote = FindLatestRemoteManifest(target);
        if (remote is null && internals!.WaitForReposMethod is not null)
        {
            await InvokeTaskAsync(internals.WaitForReposMethod, internals.PluginManager, null).ConfigureAwait(false);
            ThrowIfStopping(cancellationToken);
            remote = FindLatestRemoteManifest(target);
        }

        if (remote is null)
        {
            await EvictBrokenEntriesAsync(
                allEntries.Where(item => item.Variant == target && !item.IsLoaded && !item.IsUsable),
                cancellationToken).ConfigureAwait(false);
            return new(VnavmeshSwitchStatus.TargetNotInstalled, target);
        }

        if (internals!.InstallPluginMethod is null && internals.InstallPluginInternalMethod is null)
            return new(VnavmeshSwitchStatus.Failed, target, "Dalamud plugin installation methods are unavailable.");

        if (internals.DownloadPluginMethod is not null && internals.InstallPluginInternalMethod is not null)
        {
            // 先完成下载再卸载当前版本，避免离线或网络失败导致原运行中的 vnavmesh 被误停。
            using var zipStream = await DownloadPluginStreamAsync(remote.Manifest, cancellationToken).ConfigureAwait(false);
            ThrowIfStopping(cancellationToken);
            await PrepareForTargetReinstallAsync(target, cancellationToken).ConfigureAwait(false);
            ThrowIfStopping(cancellationToken);
            await InvokeTaskAsync(internals.InstallPluginInternalMethod, internals.PluginManager,
                [remote.Manifest, false, internals.InstallerLoadReason, zipStream, null]).ConfigureAwait(false);
        }
        else
        {
            await PrepareForTargetReinstallAsync(target, cancellationToken).ConfigureAwait(false);
            ThrowIfStopping(cancellationToken);
            await InvokeTaskAsync(internals.InstallPluginMethod, internals.PluginManager,
                [remote.Manifest, false, internals.InstallerLoadReason]).ConfigureAwait(false);
        }

        await WaitForStableStateAsync(cancellationToken).ConfigureAwait(false);
        var freshTarget = SelectPreferredEntry(GetInstalledVnavmeshEntries(includeBroken: false), target);
        if (freshTarget is null)
            return new(VnavmeshSwitchStatus.Failed, target, "Target vnavmesh plugin did not finish installing.");

        if (!freshTarget.IsLoaded && CheckDLLExists(freshTarget.LocalPlugin))
            await EnableAndLoadEntryAsync(freshTarget, cancellationToken).ConfigureAwait(false);

        return ReadIsLoaded(freshTarget.LocalPlugin)
            ? new(VnavmeshSwitchStatus.Switched, target)
            : new(VnavmeshSwitchStatus.Failed, target, "Target vnavmesh plugin did not finish loading.");
    }

    private async Task PrepareForTargetReinstallAsync
    (
        VnavmeshVariant   target,
        CancellationToken cancellationToken
    )
    {
        var entries = GetInstalledVnavmeshEntries(includeBroken: true);
        var toDisable = entries.Where(item => item.IsLoaded || item.Variant != target).ToList();
        if (toDisable.Count > 0)
            await DisableAndUnloadEntriesAsync(toDisable, cancellationToken).ConfigureAwait(false);

        await EvictBrokenEntriesAsync(
            GetInstalledVnavmeshEntries(includeBroken: true).Where(static item => !item.IsLoaded && !item.IsUsable),
            cancellationToken).ConfigureAwait(false);

        await ActivateVariantStorageAsync(target, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnableAndLoadEntryAsync
    (
        LocalVnavmeshEntry targetEntry,
        CancellationToken  cancellationToken
    )
    {
        ThrowIfStopping(cancellationToken);
        await WaitForProfileManagerIdleAsync(cancellationToken).ConfigureAwait(false);

        // 同步更新默认配置方案与显式禁用该插件的活跃方案。
        var profiles = GetProfiles();
        var defaultProfile = internals!.DefaultProfileProperty.GetValue(internals.ProfileManager);
        foreach (var profile in profiles)
        {
            var isDefault = ReferenceEquals(profile, defaultProfile) ||
                            internals.ProfileIsDefaultProperty?.GetValue(profile) as bool? == true;
            var isEnabled = internals.ProfileIsEnabledProperty?.GetValue(profile) as bool? == true;
            var wants = internals.ProfileWantsPluginMethod?.Invoke(profile, [targetEntry.WorkingPluginID]) as bool?;
            if (!isDefault && (!isEnabled || wants != false))
                continue;
            internals.ProfileClearEphemeralOverrideMethod?.Invoke(profile, [targetEntry.WorkingPluginID]);
            await InvokeTaskAsync(internals.ProfileAddOrUpdateMethod, profile,
                [targetEntry.WorkingPluginID, targetEntry.InternalName, true, false]).ConfigureAwait(false);
        }

        await InvokeTaskAsync(internals.ApplyAllWantStatesMethod, internals.ProfileManager,
            ["OmniToolbox.AutoSwitchVnavmesh.Enable"]).ConfigureAwait(false);

        if (!ReadIsLoaded(targetEntry.LocalPlugin))
        {
            ThrowIfStopping(cancellationToken);
            if (!CheckDLLExists(targetEntry.LocalPlugin))
                return;
            if (string.Equals(ReadPluginState(targetEntry.LocalPlugin), "UnloadError", StringComparison.Ordinal))
                throw new InvalidOperationException("Target vnavmesh failed to unload previously; please restart Dalamud.");

            await InvokeTaskAsync(internals.LocalLoadMethod, targetEntry.LocalPlugin,
                [internals.InstallerLoadReason, false, cancellationToken]).ConfigureAwait(false);
        }
    }

    private async Task InstallOrUpdateVariantAsync
    (
        VnavmeshVariant     variant,
        RemoteVnavmeshEntry remote,
        CancellationToken   cancellationToken
    )
    {
        ThrowIfStopping(cancellationToken);
        var allForVariant = GetInstalledVnavmeshEntries(includeBroken: true)
            .Where(item => item.Variant == variant)
            .ToList();
        await EvictBrokenEntriesAsync(allForVariant.Where(static item => !item.IsLoaded && !item.IsUsable), cancellationToken)
            .ConfigureAwait(false);

        var installed = GetInstalledVnavmeshEntries(includeBroken: false)
            .Where(item => item.Variant == variant)
            .OrderByDescending(static item => item.Version)
            .FirstOrDefault();

        if (installed is null)
        {
            await ActivateVariantStorageAsync(variant, cancellationToken).ConfigureAwait(false);
            await InvokeTaskAsync(internals!.InstallPluginMethod, internals.PluginManager,
                [remote.Manifest, false, internals.InstallerLoadReason]).ConfigureAwait(false);
            return;
        }

        if (remote.Version is not null && (installed.Version is null || installed.Version < remote.Version))
        {
            await ActivateVariantStorageAsync(variant, cancellationToken).ConfigureAwait(false);
            var updateMetadata = internals!.AvailablePluginUpdateCtor!.Invoke([installed.LocalPlugin, remote.Manifest, false]);
            await InvokeTaskAsync(internals.UpdateSinglePluginMethod, internals.PluginManager,
                [updateMetadata, false, false]).ConfigureAwait(false);
        }
    }

    private async Task EnsureRepositoriesEnabledAndReloadedAsync
    (
        IReadOnlyList<string> urls,
        CancellationToken     cancellationToken
    )
    {
        var changed = false;
        await DalamudServices.RunOnFramework(() =>
        {
            var catalog = new DalamudRepositoryCatalog();
            var states = catalog.ReadStates(out var readError);
            if (readError is not null)
                throw new InvalidOperationException(readError);

            var nextStates = states.Select(static state => state.Clone()).ToList();
            var mutated = false;
            foreach (var targetURL in urls)
            {
                var normalized = DalamudRepositoryCatalog.NormalizeURL(targetURL);
                var existing = nextStates.FirstOrDefault(state =>
                    DalamudRepositoryCatalog.NormalizeURL(state.URL).Equals(normalized, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    if (!existing.IsEnabled)
                    {
                        existing.IsEnabled = true;
                        mutated = true;
                    }
                }
                else
                {
                    nextStates.Add(new()
                    {
                        URL = targetURL,
                        IsEnabled = true,
                        Index = nextStates.Count
                    });
                    mutated = true;
                }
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

        await ReloadMatchingRepositoriesAsync(urls, cancellationToken, onlyWhenNotSuccess: changed).ConfigureAwait(false);
    }

    private async Task ReloadMatchingRepositoriesAsync
    (
        IReadOnlyList<string> urls,
        CancellationToken     cancellationToken,
        bool                  onlyWhenNotSuccess = false
    )
    {
        if (internals!.WaitForReposMethod is not null)
            await InvokeTaskAsync(internals.WaitForReposMethod, internals.PluginManager, null).ConfigureAwait(false);

        if (internals.ReposProperty?.GetValue(internals.PluginManager) is not IEnumerable repos ||
            internals.ReloadRepoMethod is null)
            return;

        var normalizedTargets = urls
            .Select(DalamudRepositoryCatalog.NormalizeURL)
            .Where(static value => value.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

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
            if (!normalizedTargets.Contains(DalamudRepositoryCatalog.NormalizeURL(repoURL)))
                continue;
            if (onlyWhenNotSuccess &&
                string.Equals(internals.RepoStateProperty?.GetValue(repo)?.ToString(), "Success", StringComparison.Ordinal))
                continue;
            await InvokeTaskAsync(internals.ReloadRepoMethod, internals.PluginManager, [repo]).ConfigureAwait(false);
        }
    }

    private RemoteVnavmeshEntry? FindLatestRemoteManifest(VnavmeshVariant variant)
    {
        if (internals!.ReposProperty?.GetValue(internals.PluginManager) is not IEnumerable repos)
            return null;

        RemoteVnavmeshEntry? best = null;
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
                var name = internals.RemoteNameProperty?.GetValue(manifest) as string ?? string.Empty;
                var author = internals.RemoteAuthorProperty?.GetValue(manifest) as string ?? string.Empty;
                var matchedVariant = ClassifyRemotePlugin(internalName, name, author);
                if (matchedVariant != variant)
                    continue;

                var version = internals.RemoteAssemblyVersionProperty?.GetValue(manifest) as Version;
                if (best is null || (version is not null && (best.Version is null || version > best.Version)))
                    best = new(manifest, version, repoURL);
            }
        }

        return best;
    }

    private static VnavmeshVariant ClassifyRemotePlugin(string? internalName, string name, string author)
    {
        if (string.Equals(internalName, NavexNavigation.INTERNAL_NAME, StringComparison.OrdinalIgnoreCase))
            return VnavmeshVariant.Navex;
        if (string.Equals(internalName, VNAVMESH_INTERNAL_NAME, StringComparison.OrdinalIgnoreCase) &&
            !IsLegacyCNMetadata(name, author))
            return VnavmeshVariant.Original;
        return VnavmeshVariant.None;
    }

    private async Task DisableAndUnloadEntriesAsync
    (
        IReadOnlyList<LocalVnavmeshEntry> entries,
        CancellationToken                 cancellationToken
    )
    {
        ThrowIfStopping(cancellationToken);
        await WaitForProfileManagerIdleAsync(cancellationToken).ConfigureAwait(false);

        var profiles = GetProfiles();
        foreach (var entry in entries)
        {
            ThrowIfStopping(cancellationToken);
            foreach (var profile in profiles)
            {
                var isDefault = internals!.ProfileIsDefaultProperty?.GetValue(profile) as bool? == true;
                var wants = internals.ProfileWantsPluginMethod?.Invoke(profile, [entry.WorkingPluginID]) as bool?;
                if (!isDefault && wants != true)
                    continue;
                internals.ProfileClearEphemeralOverrideMethod?.Invoke(profile, [entry.WorkingPluginID]);
                await InvokeTaskAsync(internals.ProfileAddOrUpdateMethod, profile,
                    [entry.WorkingPluginID, entry.InternalName, false, false]).ConfigureAwait(false);
            }
        }

        await InvokeTaskAsync(internals!.ApplyAllWantStatesMethod, internals.ProfileManager,
            ["OmniToolbox.AutoSwitchVnavmesh.Disable"]).ConfigureAwait(false);

        foreach (var entry in entries)
        {
            ThrowIfStopping(cancellationToken);
            if (ReadIsLoaded(entry.LocalPlugin))
                await InvokeTaskAsync(internals.LocalUnloadMethod, entry.LocalPlugin, [internals.WaitBeforeDisposeMode]).ConfigureAwait(false);
        }

        // 若刚卸载的实例磁盘 DLL 已经丢失，立即从 PluginManager 与配置方案移除残留项，
        // 防止插件安装器删除时报错或后续切换误尝试加载不存在的 DLL。
        await EvictBrokenEntriesAsync(
            entries.Where(entry => !ReadIsLoaded(entry.LocalPlugin) && !CheckDLLExists(entry.LocalPlugin)),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task EvictBrokenEntriesAsync
    (
        IEnumerable<LocalVnavmeshEntry> entries,
        CancellationToken               cancellationToken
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

            await RemoveFromProfilesAsync(entry.WorkingPluginID, entry.InternalName, cancellationToken).ConfigureAwait(false);
            await RemoveLocalPluginEntryAsync(entry.LocalPlugin, state).ConfigureAwait(false);
        }
    }

    private async Task RemoveFromProfilesAsync(Guid workingPluginID, string internalName, CancellationToken cancellationToken)
    {
        var profiles = GetProfiles();
        var defaultProfile = internals!.DefaultProfileProperty.GetValue(internals.ProfileManager);
        var orderedProfiles = profiles
            .OrderBy(profile => ReferenceEquals(profile, defaultProfile) ||
                                internals.ProfileIsDefaultProperty?.GetValue(profile) as bool? == true ? 1 : 0)
            .ToList();

        foreach (var profile in orderedProfiles)
        {
            ThrowIfStopping(cancellationToken);
            var wants = internals.ProfileWantsPluginMethod?.Invoke(profile, [workingPluginID]) as bool?;
            if (!wants.HasValue)
                continue;

            internals.ProfileClearEphemeralOverrideMethod?.Invoke(profile, [workingPluginID]);
            if (internals.ProfileRemoveMethod is not null)
            {
                try
                {
                    await InvokeTaskAsync(internals.ProfileRemoveMethod, profile, [workingPluginID, false, false]).ConfigureAwait(false);
                    continue;
                }
                catch
                {
                    // 忽略已不在方案中的条目，必要时退回禁用状态写入。
                }
            }

            try
            {
                await InvokeTaskAsync(internals.ProfileAddOrUpdateMethod, profile,
                    [workingPluginID, internalName, false, false]).ConfigureAwait(false);
            }
            catch
            {
                // 清理残留配置条目失败时不影响后续自愈重装。
            }
        }
    }

    private async Task RemoveLocalPluginEntryAsync(object localPlugin, string state)
    {
        var hasEverStartedLoad = internals!.LocalHasEverStartedLoadProperty?.GetValue(localPlugin) as bool? == true;
        var removed = false;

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

        // 若旧实例已因缺失 DLL 落入 LoadError / DependencyResolutionFailed，LoadAsync catch 已释放其资源；
        // 此时官方 RemovePlugin 会拒绝移除，需在锁内移除并通知列表刷新以便同路径重新安装。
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

    private async Task<Stream> DownloadPluginStreamAsync(object remoteManifest, CancellationToken cancellationToken)
    {
        ThrowIfStopping(cancellationToken);
        if (internals?.DownloadPluginMethod is null)
            throw new InvalidOperationException("Dalamud plugin download method is unavailable.");

        if (internals.DownloadPluginMethod.Invoke(internals.PluginManager, [remoteManifest, false]) is not Task<Stream> task)
            throw new InvalidOperationException("Unexpected return value from DownloadPluginAsync.");

        return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task WaitForStableStateAsync(CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (Environment.TickCount64 < deadline)
        {
            ThrowIfStopping(cancellationToken);
            var busy = internals!.ProfileManagerIsBusyProperty?.GetValue(internals.ProfileManager) as bool? == true;
            var transitioning = GetInstalledVnavmeshEntries(includeBroken: true).Any(static item => item.IsTransitioning);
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

    private static LocalVnavmeshEntry? SelectPreferredEntry
    (
        IEnumerable<LocalVnavmeshEntry> entries,
        VnavmeshVariant                 variant
    ) => entries
        .Where(item => item.Variant == variant)
        .OrderByDescending(static item => item.IsLoaded)
        .ThenByDescending(static item => item.IsUsable)
        .ThenByDescending(static item => item.Version)
        .FirstOrDefault();

    private List<LocalVnavmeshEntry> GetInstalledVnavmeshEntries(bool includeBroken = false)
    {
        var result = new List<LocalVnavmeshEntry>(3);
        if (internals!.InstalledPluginsProperty.GetValue(internals.PluginManager) is not IEnumerable plugins)
            return result;

        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;
            var internalName = internals.LocalInternalNameProperty?.GetValue(plugin) as string;
            var isNavex = string.Equals(internalName, NavexNavigation.INTERNAL_NAME, StringComparison.OrdinalIgnoreCase);
            var isVnavmesh = string.Equals(internalName, VNAVMESH_INTERNAL_NAME, StringComparison.OrdinalIgnoreCase);
            if (!isNavex && !isVnavmesh)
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

            var name = internals.LocalNameProperty?.GetValue(plugin) as string ?? string.Empty;
            var author = manifest is null ? string.Empty : internals.ManifestAuthorProperty?.GetValue(manifest) as string ?? string.Empty;
            var isLegacyCN = isVnavmesh && IsLegacyCNMetadata(name, author);
            var variant = isNavex
                ? VnavmeshVariant.Navex
                : isLegacyCN
                    ? VnavmeshVariant.None
                    : VnavmeshVariant.Original;
            var version = internals.LocalEffectiveVersionProperty?.GetValue(plugin) as Version;
            var isLoaded = ReadIsLoaded(plugin);
            var dllExists = CheckDLLExists(plugin);
            var state = ReadPluginState(plugin);
            var entry = new LocalVnavmeshEntry(
                plugin,
                workingID,
                internalName!,
                variant,
                isLegacyCN,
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

    private static bool IsLegacyCNMetadata(string name, string author) =>
        string.Equals(name, "vnavmesh CN", StringComparison.OrdinalIgnoreCase) ||
        author.Contains("AtmoOmen", StringComparison.OrdinalIgnoreCase);

    private List<object> GetProfiles()
    {
        var list = new List<object>();
        var defaultProfile = internals!.DefaultProfileProperty.GetValue(internals.ProfileManager);
        if (defaultProfile is not null)
            list.Add(defaultProfile);
        if (internals.ProfilesProperty.GetValue(internals.ProfileManager) is IEnumerable profiles)
        {
            foreach (var profile in profiles)
            {
                if (profile is not null && !list.Any(existing => ReferenceEquals(existing, profile)))
                    list.Add(profile);
            }
        }
        return list;
    }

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

    private sealed record LocalVnavmeshEntry
    (
        object          LocalPlugin,
        Guid            WorkingPluginID,
        string          InternalName,
        VnavmeshVariant Variant,
        bool            IsLegacyCN,
        bool            IsLoaded,
        bool            DLLExists,
        string          State,
        bool            IsScheduledForDeletion,
        Version?        Version,
        string          VersionText
    )
    {
        public bool IsUnloadError => string.Equals(State, "UnloadError", StringComparison.Ordinal);

        public bool IsFaulted => State is "LoadError" or "UnloadError" or "DependencyResolutionFailed";

        public bool IsTransitioning => State is "Loading" or "Unloading";

        public bool IsUsable => IsLoaded || (DLLExists && !IsFaulted && !IsScheduledForDeletion);
    }

    private sealed record RemoteVnavmeshEntry
    (
        object   Manifest,
        Version? Version,
        string?  RepoURL
    );
}
