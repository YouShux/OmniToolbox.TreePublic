using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using OmenTools.Dalamud;

namespace OmniToolbox.TreePublic;

internal enum VnavmeshVariant
{
    None,
    Original,
    CN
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
    bool            HasCN,
    bool            IsOriginalLoaded,
    bool            IsCNLoaded,
    string          OriginalVersion,
    string          CNVersion,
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
    string  CNVersion,
    string? Error = null
);

internal sealed partial class DalamudVnavmeshBridge
{
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal const string OriginalRepoURL = "https://puni.sh/api/repository/veyn";
    internal const string CNRepoURL = "https://raw.githubusercontent.com/AtmoOmen/DalamudPlugins/main/pluginmaster.json";
    internal const string CNMirrorRepoURL = "https://gh.atmoomen.top/raw.githubusercontent.com/AtmoOmen/DalamudPlugins/main/pluginmaster.json";

    private object? pluginManager;
    private object? profileManager;

    private PropertyInfo? installedPluginsProperty;
    private FieldInfo?    installedPluginsListField;
    private FieldInfo?    pluginListLockField;
    private PropertyInfo? reposProperty;
    private MethodInfo?   setPluginReposMethod;
    private MethodInfo?   reloadRepoMethod;
    private MethodInfo?   waitForReposMethod;
    private MethodInfo?   downloadPluginMethod;
    private MethodInfo?   installPluginMethod;
    private MethodInfo?   installPluginInternalMethod;
    private MethodInfo?   updateSinglePluginMethod;
    private MethodInfo?   removePluginMethod;
    private MethodInfo?   notifyInstalledPluginsChangedMethod;
    private MethodInfo?   notifyAvailablePluginsChangedMethod;

    private PropertyInfo? repoMasterURLProperty;
    private PropertyInfo? repoIsEnabledProperty;
    private PropertyInfo? repoStateProperty;
    private PropertyInfo? repoPluginMasterProperty;

    private PropertyInfo? remoteInternalNameProperty;
    private PropertyInfo? remoteNameProperty;
    private PropertyInfo? remoteAuthorProperty;
    private PropertyInfo? remoteAssemblyVersionProperty;
    private ConstructorInfo? availablePluginUpdateCtor;

    private PropertyInfo? defaultProfileProperty;
    private PropertyInfo? profilesProperty;
    private PropertyInfo? profileManagerIsBusyProperty;
    private MethodInfo?   applyAllWantStatesMethod;

    private PropertyInfo? profileIsEnabledProperty;
    private PropertyInfo? profileIsDefaultProperty;
    private MethodInfo?   profileWantsPluginMethod;
    private MethodInfo?   profileClearEphemeralOverrideMethod;
    private MethodInfo?   profileAddOrUpdateMethod;
    private MethodInfo?   profileRemoveMethod;

    private PropertyInfo? localInternalNameProperty;
    private PropertyInfo? localNameProperty;
    private PropertyInfo? localDLLFileProperty;
    private PropertyInfo? localStateProperty;
    private PropertyInfo? localIsLoadedProperty;
    private PropertyInfo? localHasEverStartedLoadProperty;
    private PropertyInfo? localIsBannedProperty;
    private PropertyInfo? localIsDecommissionedProperty;
    private PropertyInfo? localWorkingIDProperty;
    private PropertyInfo? localEffectiveVersionProperty;
    private PropertyInfo? localManifestProperty;
    private MethodInfo?   localLoadMethod;
    private MethodInfo?   localUnloadMethod;
    private MethodInfo?   localDisposeAsyncMethod;

    private PropertyInfo? manifestAuthorProperty;
    private PropertyInfo? manifestScheduledForDeletionProperty;

    private object? installerLoadReason;
    private object? waitBeforeDisposeMode;

    public bool CanAutoRestoreVariant(VnavmeshVariant variant)
    {
        if (variant is not (VnavmeshVariant.CN or VnavmeshVariant.Original))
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
            var cn = SelectPreferredEntry(entries, VnavmeshVariant.CN);
            var isOriginalLoaded = original is { IsLoaded: true };
            var isCNLoaded = cn is { IsLoaded: true };
            var active = isCNLoaded ? VnavmeshVariant.CN
                : isOriginalLoaded ? VnavmeshVariant.Original
                : VnavmeshVariant.None;
            return new(
                original is not null,
                cn is not null,
                isOriginalLoaded,
                isCNLoaded,
                original?.VersionText ?? string.Empty,
                cn?.VersionText ?? string.Empty,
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
        if (target is not (VnavmeshVariant.CN or VnavmeshVariant.Original))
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
    /// 添加/启用原版与 CN 版 vnavmesh 库链，刷新后依次安装或更新两个版本至最新，并启用 vnavmesh CN。
    /// </summary>
    public async Task<VnavmeshSetupResult> EnsureBothInstalledAndLatestAsync(CancellationToken cancellationToken)
    {
        if (!EnsureInitialized(out var initError))
            return new(false, string.Empty, string.Empty, initError);

        try
        {
            ThrowIfStopping(cancellationToken);
            if (installPluginMethod is null || updateSinglePluginMethod is null || availablePluginUpdateCtor is null)
                return new(false, string.Empty, string.Empty, "Dalamud plugin installation methods are unavailable.");

            await WaitForStableStateAsync(cancellationToken).ConfigureAwait(false);
            var initialEntries = GetInstalledVnavmeshEntries(includeBroken: true);
            if (initialEntries.Any(static entry => entry.IsUnloadError))
                return new(false, string.Empty, string.Empty, "Existing vnavmesh failed to unload previously; please restart Dalamud.");

            // 1. 检查并补齐两个版本对应的第三方插件库链（避免重复添加规范化后相同的库链）。
            var origManifest = FindLatestRemoteManifest(VnavmeshVariant.Original);
            var cnManifest = FindLatestRemoteManifest(VnavmeshVariant.CN);
            var reposToEnsure = new List<string>(2);
            if (origManifest is null)
                reposToEnsure.Add(OriginalRepoURL);
            if (cnManifest is null)
                reposToEnsure.Add(CNRepoURL);

            if (reposToEnsure.Count > 0)
            {
                await EnsureRepositoriesEnabledAndReloadedAsync(reposToEnsure, cancellationToken).ConfigureAwait(false);
                var existingReposToRefresh = new List<string>(2);
                if (!reposToEnsure.Contains(OriginalRepoURL))
                    existingReposToRefresh.Add(OriginalRepoURL);
                if (!reposToEnsure.Contains(CNRepoURL))
                {
                    existingReposToRefresh.Add(CNRepoURL);
                    existingReposToRefresh.Add(CNMirrorRepoURL);
                }

                if (existingReposToRefresh.Count > 0)
                    await ReloadMatchingRepositoriesAsync(existingReposToRefresh, cancellationToken).ConfigureAwait(false);

                origManifest = FindLatestRemoteManifest(VnavmeshVariant.Original);
                cnManifest = FindLatestRemoteManifest(VnavmeshVariant.CN);

                // 若直连 GitHub 无法拉取 CN 库链，自动切换为 AtmoOmen 国内镜像库链再刷新一次。
                if (cnManifest is null)
                {
                    await ReplaceRepositoryAndReloadAsync(CNRepoURL, CNMirrorRepoURL, cancellationToken).ConfigureAwait(false);
                    cnManifest = FindLatestRemoteManifest(VnavmeshVariant.CN);
                }
            }
            else
            {
                // 两个库链均已存在时，定向刷新对应仓库以确保拿到最新版本清单。
                await ReloadMatchingRepositoriesAsync([OriginalRepoURL, CNRepoURL, CNMirrorRepoURL], cancellationToken)
                    .ConfigureAwait(false);
                origManifest = FindLatestRemoteManifest(VnavmeshVariant.Original) ?? origManifest;
                cnManifest = FindLatestRemoteManifest(VnavmeshVariant.CN) ?? cnManifest;
            }

            if (origManifest is null)
                return new(false, string.Empty, string.Empty, $"Cannot fetch original vnavmesh manifest from {OriginalRepoURL}.");
            if (cnManifest is null)
                return new(false, string.Empty, string.Empty, $"Cannot fetch vnavmesh CN manifest from {CNRepoURL}.");

            // 2. 先卸载全部已加载的 vnavmesh，并清理磁盘文件已丢失或加载失败的残留实例，避免同路径重复加载报错。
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

            // 4. 再安装或更新 vnavmesh CN。
            await InstallOrUpdateVariantAsync(VnavmeshVariant.CN, cnManifest, cancellationToken).ConfigureAwait(false);

            // 5. 最终切换为 vnavmesh CN（确保原版保持禁用、CN 版保持启用）。
            var finalSwitch = await SwitchAsync(VnavmeshVariant.CN, cancellationToken).ConfigureAwait(false);
            var snapshot = ReadSnapshot(out _);
            if (!snapshot.HasOriginal || !snapshot.HasCN)
                return new(false, snapshot.OriginalVersion, snapshot.CNVersion,
                    "Both vnavmesh variants were not detected after setup.");
            if (finalSwitch.Status == VnavmeshSwitchStatus.Failed)
                return new(false, snapshot.OriginalVersion, snapshot.CNVersion, finalSwitch.Error);

            return new(true, snapshot.OriginalVersion, snapshot.CNVersion);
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
        if (remote is null && waitForReposMethod is not null)
        {
            await InvokeTaskAsync(waitForReposMethod, pluginManager, null).ConfigureAwait(false);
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

        if (installPluginMethod is null && installPluginInternalMethod is null)
            return new(VnavmeshSwitchStatus.Failed, target, "Dalamud plugin installation methods are unavailable.");

        if (downloadPluginMethod is not null && installPluginInternalMethod is not null)
        {
            // 先完成下载再卸载当前版本，避免离线或网络失败导致原运行中的 vnavmesh 被误停。
            using var zipStream = await DownloadPluginStreamAsync(remote.Manifest, cancellationToken).ConfigureAwait(false);
            ThrowIfStopping(cancellationToken);
            await PrepareForTargetReinstallAsync(target, cancellationToken).ConfigureAwait(false);
            ThrowIfStopping(cancellationToken);
            await InvokeTaskAsync(installPluginInternalMethod, pluginManager,
                [remote.Manifest, false, installerLoadReason!, zipStream, null]).ConfigureAwait(false);
        }
        else
        {
            await PrepareForTargetReinstallAsync(target, cancellationToken).ConfigureAwait(false);
            ThrowIfStopping(cancellationToken);
            await InvokeTaskAsync(installPluginMethod, pluginManager,
                [remote.Manifest, false, installerLoadReason!]).ConfigureAwait(false);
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
        var defaultProfile = defaultProfileProperty?.GetValue(profileManager);
        foreach (var profile in profiles)
        {
            var isDefault = ReferenceEquals(profile, defaultProfile) ||
                            profileIsDefaultProperty?.GetValue(profile) as bool? == true;
            var isEnabled = profileIsEnabledProperty?.GetValue(profile) as bool? == true;
            var wants = profileWantsPluginMethod?.Invoke(profile, [targetEntry.WorkingPluginID]) as bool?;
            if (!isDefault && (!isEnabled || wants != false))
                continue;
            profileClearEphemeralOverrideMethod?.Invoke(profile, [targetEntry.WorkingPluginID]);
            await InvokeTaskAsync(profileAddOrUpdateMethod, profile,
                [targetEntry.WorkingPluginID, vnavmeshIPC.INTERNAL_NAME, true, false]).ConfigureAwait(false);
        }

        await InvokeTaskAsync(applyAllWantStatesMethod, profileManager,
            ["OmniToolbox.AutoSwitchVnavmesh.Enable"]).ConfigureAwait(false);

        if (!ReadIsLoaded(targetEntry.LocalPlugin))
        {
            ThrowIfStopping(cancellationToken);
            if (!CheckDLLExists(targetEntry.LocalPlugin))
                return;
            if (string.Equals(ReadPluginState(targetEntry.LocalPlugin), "UnloadError", StringComparison.Ordinal))
                throw new InvalidOperationException("Target vnavmesh failed to unload previously; please restart Dalamud.");

            await InvokeTaskAsync(localLoadMethod, targetEntry.LocalPlugin,
                [installerLoadReason!, false, cancellationToken]).ConfigureAwait(false);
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
            await InvokeTaskAsync(installPluginMethod, pluginManager,
                [remote.Manifest, false, installerLoadReason!]).ConfigureAwait(false);
            return;
        }

        if (remote.Version is not null && (installed.Version is null || installed.Version < remote.Version))
        {
            await ActivateVariantStorageAsync(variant, cancellationToken).ConfigureAwait(false);
            var updateMetadata = availablePluginUpdateCtor!.Invoke([installed.LocalPlugin, remote.Manifest, false]);
            await InvokeTaskAsync(updateSinglePluginMethod, pluginManager,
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
            await InvokeTaskAsync(setPluginReposMethod, pluginManager, [false]).ConfigureAwait(false);

        await ReloadMatchingRepositoriesAsync(urls, cancellationToken, onlyWhenNotSuccess: changed).ConfigureAwait(false);
    }

    private async Task ReplaceRepositoryAndReloadAsync
    (
        string            failedURL,
        string            replacementURL,
        CancellationToken cancellationToken
    )
    {
        var changed = false;
        await DalamudServices.RunOnFramework(() =>
        {
            var catalog = new DalamudRepositoryCatalog();
            var states = catalog.ReadStates(out var readError);
            if (readError is not null)
                throw new InvalidOperationException(readError);

            // 若当前已经启用了目标镜像地址则不重复改写。
            if (states.Any(state =>
                    state.IsEnabled &&
                    state.URL.Trim().Equals(replacementURL, StringComparison.OrdinalIgnoreCase)))
                return;

            var failedNormalized = DalamudRepositoryCatalog.NormalizeURL(failedURL);
            var existingIndex = states.FindIndex(state =>
                DalamudRepositoryCatalog.NormalizeURL(state.URL).Equals(failedNormalized, StringComparison.OrdinalIgnoreCase));

            if (existingIndex >= 0)
            {
                catalog.Remove([failedURL], out var removeError);
                if (removeError is not null)
                    throw new InvalidOperationException(removeError);
            }

            var nextStates = catalog.ReadStates(out var postRemoveError);
            if (postRemoveError is not null)
                throw new InvalidOperationException(postRemoveError);

            nextStates.Add(new()
            {
                URL = replacementURL,
                IsEnabled = true,
                Index = existingIndex >= 0 ? existingIndex : nextStates.Count
            });

            catalog.RestoreStates(nextStates, out var restoreError);
            if (restoreError is not null)
                throw new InvalidOperationException(restoreError);
            if (!catalog.Save(states, out var saveError))
                throw new InvalidOperationException(saveError ?? "Failed to save Dalamud repository configuration.");
            changed = true;
        }).ConfigureAwait(false);

        if (changed)
            await InvokeTaskAsync(setPluginReposMethod, pluginManager, [false]).ConfigureAwait(false);

        await ReloadMatchingRepositoriesAsync([replacementURL], cancellationToken, onlyWhenNotSuccess: changed).ConfigureAwait(false);
    }

    private async Task ReloadMatchingRepositoriesAsync
    (
        IReadOnlyList<string> urls,
        CancellationToken     cancellationToken,
        bool                  onlyWhenNotSuccess = false
    )
    {
        if (waitForReposMethod is not null)
            await InvokeTaskAsync(waitForReposMethod, pluginManager, null).ConfigureAwait(false);

        if (reposProperty?.GetValue(pluginManager) is not IEnumerable repos || reloadRepoMethod is null)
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
            if (repoIsEnabledProperty?.GetValue(repo) as bool? == false)
                continue;
            var repoURL = repoMasterURLProperty?.GetValue(repo) as string;
            if (string.IsNullOrWhiteSpace(repoURL))
                continue;
            if (!normalizedTargets.Contains(DalamudRepositoryCatalog.NormalizeURL(repoURL)))
                continue;
            if (onlyWhenNotSuccess &&
                string.Equals(repoStateProperty?.GetValue(repo)?.ToString(), "Success", StringComparison.Ordinal))
                continue;
            await InvokeTaskAsync(reloadRepoMethod, pluginManager, [repo]).ConfigureAwait(false);
        }
    }

    private RemoteVnavmeshEntry? FindLatestRemoteManifest(VnavmeshVariant variant)
    {
        if (reposProperty?.GetValue(pluginManager) is not IEnumerable repos)
            return null;

        RemoteVnavmeshEntry? best = null;
        foreach (var repo in repos)
        {
            if (repo is null)
                continue;
            if (repoIsEnabledProperty?.GetValue(repo) as bool? == false)
                continue;
            if (!string.Equals(repoStateProperty?.GetValue(repo)?.ToString(), "Success", StringComparison.Ordinal))
                continue;
            if (repoPluginMasterProperty?.GetValue(repo) is not IEnumerable manifests)
                continue;

            foreach (var manifest in manifests)
            {
                if (manifest is null)
                    continue;
                var internalName = remoteInternalNameProperty?.GetValue(manifest) as string;
                if (!string.Equals(internalName, vnavmeshIPC.INTERNAL_NAME, StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = remoteNameProperty?.GetValue(manifest) as string ?? string.Empty;
                var author = remoteAuthorProperty?.GetValue(manifest) as string ?? string.Empty;
                var isCN = IsCNMetadata(name, author);
                var matchedVariant = isCN ? VnavmeshVariant.CN : VnavmeshVariant.Original;
                if (matchedVariant != variant)
                    continue;

                var version = remoteAssemblyVersionProperty?.GetValue(manifest) as Version;
                if (best is null || (version is not null && (best.Version is null || version > best.Version)))
                    best = new(manifest, version);
            }
        }

        return best;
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
                var isDefault = profileIsDefaultProperty?.GetValue(profile) as bool? == true;
                var wants = profileWantsPluginMethod?.Invoke(profile, [entry.WorkingPluginID]) as bool?;
                if (!isDefault && wants != true)
                    continue;
                profileClearEphemeralOverrideMethod?.Invoke(profile, [entry.WorkingPluginID]);
                await InvokeTaskAsync(profileAddOrUpdateMethod, profile,
                    [entry.WorkingPluginID, vnavmeshIPC.INTERNAL_NAME, false, false]).ConfigureAwait(false);
            }
        }

        await InvokeTaskAsync(applyAllWantStatesMethod, profileManager,
            ["OmniToolbox.AutoSwitchVnavmesh.Disable"]).ConfigureAwait(false);

        foreach (var entry in entries)
        {
            ThrowIfStopping(cancellationToken);
            if (ReadIsLoaded(entry.LocalPlugin))
                await InvokeTaskAsync(localUnloadMethod, entry.LocalPlugin, [waitBeforeDisposeMode!]).ConfigureAwait(false);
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

            await RemoveFromProfilesAsync(entry.WorkingPluginID, cancellationToken).ConfigureAwait(false);
            await RemoveLocalPluginEntryAsync(entry.LocalPlugin, state).ConfigureAwait(false);
        }
    }

    private async Task RemoveFromProfilesAsync(Guid workingPluginID, CancellationToken cancellationToken)
    {
        var profiles = GetProfiles();
        var defaultProfile = defaultProfileProperty?.GetValue(profileManager);
        var orderedProfiles = profiles
            .OrderBy(profile => ReferenceEquals(profile, defaultProfile) ||
                                profileIsDefaultProperty?.GetValue(profile) as bool? == true ? 1 : 0)
            .ToList();

        foreach (var profile in orderedProfiles)
        {
            ThrowIfStopping(cancellationToken);
            var wants = profileWantsPluginMethod?.Invoke(profile, [workingPluginID]) as bool?;
            if (!wants.HasValue)
                continue;

            profileClearEphemeralOverrideMethod?.Invoke(profile, [workingPluginID]);
            if (profileRemoveMethod is not null)
            {
                try
                {
                    await InvokeTaskAsync(profileRemoveMethod, profile, [workingPluginID, false, false]).ConfigureAwait(false);
                    continue;
                }
                catch
                {
                    // 忽略已不在方案中的条目，必要时退回禁用状态写入。
                }
            }

            try
            {
                await InvokeTaskAsync(profileAddOrUpdateMethod, profile,
                    [workingPluginID, vnavmeshIPC.INTERNAL_NAME, false, false]).ConfigureAwait(false);
            }
            catch
            {
                // 清理残留配置条目失败时不影响后续自愈重装。
            }
        }
    }

    private async Task RemoveLocalPluginEntryAsync(object localPlugin, string state)
    {
        var hasEverStartedLoad = localHasEverStartedLoadProperty?.GetValue(localPlugin) as bool? == true;
        var removed = false;

        if (removePluginMethod is not null && (state == "Unloaded" || !hasEverStartedLoad))
        {
            try
            {
                removePluginMethod.Invoke(pluginManager, [localPlugin]);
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
            installedPluginsListField?.GetValue(pluginManager) is IList installedList)
        {
            var listLock = pluginListLockField?.GetValue(pluginManager);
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
                notifyInstalledPluginsChangedMethod?.Invoke(pluginManager, null);
                notifyAvailablePluginsChangedMethod?.Invoke(pluginManager, null);
            }
        }

        if (removed)
            await DisposeLocalPluginAsync(localPlugin).ConfigureAwait(false);
    }

    private async Task DisposeLocalPluginAsync(object localPlugin)
    {
        if (localDisposeAsyncMethod is null)
            return;

        try
        {
            var result = localDisposeAsyncMethod.Invoke(localPlugin, null);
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
        if (downloadPluginMethod is null || pluginManager is null)
            throw new InvalidOperationException("Dalamud plugin download method is unavailable.");

        if (downloadPluginMethod.Invoke(pluginManager, [remoteManifest, false]) is not Task<Stream> task)
            throw new InvalidOperationException("Unexpected return value from DownloadPluginAsync.");

        return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task WaitForStableStateAsync(CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (Environment.TickCount64 < deadline)
        {
            ThrowIfStopping(cancellationToken);
            var busy = profileManagerIsBusyProperty?.GetValue(profileManager) as bool? == true;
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
            if (profileManagerIsBusyProperty?.GetValue(profileManager) as bool? != true)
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
        var result = new List<LocalVnavmeshEntry>(2);
        if (installedPluginsProperty?.GetValue(pluginManager) is not IEnumerable plugins)
            return result;

        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;
            var internalName = localInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(internalName, vnavmeshIPC.INTERNAL_NAME, StringComparison.OrdinalIgnoreCase))
                continue;
            if (localIsBannedProperty?.GetValue(plugin) as bool? == true ||
                localIsDecommissionedProperty?.GetValue(plugin) as bool? == true)
                continue;

            var manifest = localManifestProperty?.GetValue(plugin);
            var isScheduledForDeletion = manifest is not null &&
                                         manifestScheduledForDeletionProperty?.GetValue(manifest) as bool? == true;
            if (!includeBroken && isScheduledForDeletion)
                continue;

            if (localWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            var name = localNameProperty?.GetValue(plugin) as string ?? string.Empty;
            var author = manifest is null ? string.Empty : manifestAuthorProperty?.GetValue(manifest) as string ?? string.Empty;
            var isCN = IsCNMetadata(name, author);
            var version = localEffectiveVersionProperty?.GetValue(plugin) as Version;
            var isLoaded = ReadIsLoaded(plugin);
            var dllExists = CheckDLLExists(plugin);
            var state = ReadPluginState(plugin);
            var entry = new LocalVnavmeshEntry(
                plugin,
                workingID,
                isCN ? VnavmeshVariant.CN : VnavmeshVariant.Original,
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
        if (localDLLFileProperty is null)
            return true;
        if (localDLLFileProperty.GetValue(localPlugin) is not FileInfo dllFile)
            return false;
        dllFile.Refresh();
        return dllFile.Exists;
    }

    private string ReadPluginState(object localPlugin) =>
        localStateProperty?.GetValue(localPlugin)?.ToString() ?? string.Empty;

    private static bool IsCNMetadata(string name, string author) =>
        string.Equals(name, "vnavmesh CN", StringComparison.OrdinalIgnoreCase) ||
        author.Contains("AtmoOmen", StringComparison.OrdinalIgnoreCase);

    private List<object> GetProfiles()
    {
        var list = new List<object>();
        var defaultProfile = defaultProfileProperty?.GetValue(profileManager);
        if (defaultProfile is not null)
            list.Add(defaultProfile);
        if (profilesProperty?.GetValue(profileManager) is IEnumerable profiles)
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
        localIsLoadedProperty?.GetValue(localPlugin) as bool? == true;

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
        if (pluginManager is not null && profileManager is not null &&
            installedPluginsProperty is not null && profileAddOrUpdateMethod is not null &&
            applyAllWantStatesMethod is not null)
            return true;

        try
        {
            var dal = typeof(IDalamudPluginInterface).Assembly;
            var pluginManagerType = dal.GetType("Dalamud.Plugin.Internal.PluginManager", true)!;
            var profileManagerType = dal.GetType("Dalamud.Plugin.Internal.Profiles.ProfileManager", true)!;
            var profileType = dal.GetType("Dalamud.Plugin.Internal.Profiles.Profile", true)!;
            var localPluginType = dal.GetType("Dalamud.Plugin.Internal.Types.LocalPlugin", true)!;
            var manifestType = dal.GetType("Dalamud.Plugin.Internal.Types.Manifest.LocalPluginManifest", true)!;
            var remoteManifestType = dal.GetType("Dalamud.Plugin.Internal.Types.Manifest.RemotePluginManifest", true)!;
            var repositoryType = dal.GetType("Dalamud.Plugin.Internal.Types.PluginRepository", true)!;
            var availableUpdateType = dal.GetType("Dalamud.Plugin.Internal.Types.AvailablePluginUpdate", false)
                                      ?? dal.GetTypes().FirstOrDefault(static type => type.Name == "AvailablePluginUpdate");
            var loadReasonType = dal.GetType("Dalamud.Plugin.PluginLoadReason", true)!;
            var disposalModeType = dal.GetType("Dalamud.Plugin.Internal.Types.PluginLoaderDisposalMode", true)!;
            var serviceGenericType = dal.GetType("Dalamud.Service`1", true)!;

            pluginManager = serviceGenericType.MakeGenericType(pluginManagerType)
                .GetMethod("Get", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)
                ?.Invoke(null, null)
                ?? throw new InvalidOperationException("Dalamud PluginManager is unavailable.");

            profileManager = pluginManagerType.GetField("profileManager", InstanceFlags)?.GetValue(pluginManager)
                ?? serviceGenericType.MakeGenericType(profileManagerType)
                    .GetMethod("Get", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)
                    ?.Invoke(null, null)
                ?? throw new InvalidOperationException("Dalamud ProfileManager is unavailable.");

            installedPluginsProperty = pluginManagerType.GetProperty("InstalledPlugins", InstanceFlags)
                ?? throw new InvalidOperationException("PluginManager.InstalledPlugins is unavailable.");
            installedPluginsListField = pluginManagerType.GetField("installedPluginsList", InstanceFlags);
            pluginListLockField = pluginManagerType.GetField("pluginListLock", InstanceFlags);
            reposProperty = pluginManagerType.GetProperty("Repos", InstanceFlags);
            setPluginReposMethod = pluginManagerType.GetMethod(
                "SetPluginReposFromConfigAsync", InstanceFlags, null, [typeof(bool)], null);
            reloadRepoMethod = pluginManagerType.GetMethod(
                "ReloadRepoAsync", InstanceFlags, null, [repositoryType], null);
            waitForReposMethod = pluginManagerType.GetMethod(
                "WaitForReposAsync", InstanceFlags, null, Type.EmptyTypes, null);
            downloadPluginMethod = pluginManagerType.GetMethod(
                "DownloadPluginAsync", InstanceFlags, null, [remoteManifestType, typeof(bool)], null);
            installPluginMethod = pluginManagerType.GetMethod(
                "InstallPluginAsync", InstanceFlags, null, [remoteManifestType, typeof(bool), loadReasonType], null);
            installPluginInternalMethod = pluginManagerType.GetMethod(
                "InstallPluginInternalAsync", InstanceFlags, null,
                [remoteManifestType, typeof(bool), loadReasonType, typeof(Stream), localPluginType], null);
            removePluginMethod = pluginManagerType.GetMethod(
                "RemovePlugin", InstanceFlags, null, [localPluginType], null);
            notifyInstalledPluginsChangedMethod = pluginManagerType.GetMethod(
                "NotifyInstalledPluginsChanged", InstanceFlags, null, Type.EmptyTypes, null);
            notifyAvailablePluginsChangedMethod = pluginManagerType.GetMethod(
                "NotifyAvailablePluginsChanged", InstanceFlags, null, Type.EmptyTypes, null);
            if (availableUpdateType is not null)
            {
                availablePluginUpdateCtor = availableUpdateType.GetConstructor(
                    InstanceFlags, null, [localPluginType, remoteManifestType, typeof(bool)], null);
                updateSinglePluginMethod = pluginManagerType.GetMethod(
                    "UpdateSinglePluginAsync", InstanceFlags, null, [availableUpdateType, typeof(bool), typeof(bool)], null);
            }

            repoMasterURLProperty = repositoryType.GetProperty("PluginMasterUrl", InstanceFlags);
            repoIsEnabledProperty = repositoryType.GetProperty("IsEnabled", InstanceFlags);
            repoStateProperty = repositoryType.GetProperty("State", InstanceFlags);
            repoPluginMasterProperty = repositoryType.GetProperty("PluginMaster", InstanceFlags);

            remoteInternalNameProperty = remoteManifestType.GetProperty("InternalName", InstanceFlags);
            remoteNameProperty = remoteManifestType.GetProperty("Name", InstanceFlags);
            remoteAuthorProperty = remoteManifestType.GetProperty("Author", InstanceFlags);
            remoteAssemblyVersionProperty = remoteManifestType.GetProperty("AssemblyVersion", InstanceFlags);

            defaultProfileProperty = profileManagerType.GetProperty("DefaultProfile", InstanceFlags)
                ?? throw new InvalidOperationException("ProfileManager.DefaultProfile is unavailable.");
            profilesProperty = profileManagerType.GetProperty("Profiles", InstanceFlags)
                ?? throw new InvalidOperationException("ProfileManager.Profiles is unavailable.");
            profileManagerIsBusyProperty = profileManagerType.GetProperty("IsBusy", InstanceFlags);
            applyAllWantStatesMethod = profileManagerType.GetMethod(
                "ApplyAllWantStatesAsync", InstanceFlags, null, [typeof(string)], null)
                ?? throw new InvalidOperationException("ProfileManager.ApplyAllWantStatesAsync is unavailable.");

            profileIsEnabledProperty = profileType.GetProperty("IsEnabled", InstanceFlags);
            profileIsDefaultProperty = profileType.GetProperty("IsDefaultProfile", InstanceFlags);
            profileWantsPluginMethod = profileType.GetMethod(
                "WantsPlugin", InstanceFlags, null, [typeof(Guid)], null);
            profileClearEphemeralOverrideMethod = profileType.GetMethod(
                "ClearEphemeralOverride", InstanceFlags, null, [typeof(Guid)], null);
            profileAddOrUpdateMethod = profileType.GetMethod(
                "AddOrUpdateAsync", InstanceFlags, null, [typeof(Guid), typeof(string), typeof(bool), typeof(bool)], null)
                ?? throw new InvalidOperationException("Profile.AddOrUpdateAsync is unavailable.");
            profileRemoveMethod = profileType.GetMethod(
                "RemoveAsync", InstanceFlags, null, [typeof(Guid), typeof(bool), typeof(bool)], null);

            localInternalNameProperty = localPluginType.GetProperty("InternalName", InstanceFlags);
            localNameProperty = localPluginType.GetProperty("Name", InstanceFlags);
            localDLLFileProperty = localPluginType.GetProperty("DllFile", InstanceFlags);
            localStateProperty = localPluginType.GetProperty("State", InstanceFlags);
            localIsLoadedProperty = localPluginType.GetProperty("IsLoaded", InstanceFlags);
            localHasEverStartedLoadProperty = localPluginType.GetProperty("HasEverStartedLoad", InstanceFlags);
            localIsBannedProperty = localPluginType.GetProperty("IsBanned", InstanceFlags);
            localIsDecommissionedProperty = localPluginType.GetProperty("IsDecommissioned", InstanceFlags);
            localWorkingIDProperty = localPluginType.GetProperty("EffectiveWorkingPluginId", InstanceFlags);
            localEffectiveVersionProperty = localPluginType.GetProperty("EffectiveVersion", InstanceFlags);
            localManifestProperty = localPluginType.GetProperty("Manifest", InstanceFlags);
            localLoadMethod = localPluginType.GetMethod(
                "LoadAsync", InstanceFlags, null, [loadReasonType, typeof(bool), typeof(CancellationToken)], null);
            localUnloadMethod = localPluginType.GetMethod(
                "UnloadAsync", InstanceFlags, null, [disposalModeType], null);
            localDisposeAsyncMethod = localPluginType.GetMethod(
                "DisposeAsync", InstanceFlags, null, Type.EmptyTypes, null);

            manifestAuthorProperty = manifestType.GetProperty("Author", InstanceFlags);
            manifestScheduledForDeletionProperty = manifestType.GetProperty("ScheduledForDeletion", InstanceFlags);

            installerLoadReason = Enum.Parse(loadReasonType, "Installer");
            waitBeforeDisposeMode = Enum.Parse(disposalModeType, "WaitBeforeDispose");
            return true;
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return false;
        }
    }

    private sealed record LocalVnavmeshEntry
    (
        object          LocalPlugin,
        Guid            WorkingPluginID,
        VnavmeshVariant Variant,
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
        Version? Version
    );
}
