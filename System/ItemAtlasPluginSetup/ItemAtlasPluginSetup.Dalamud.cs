using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using TreeTools.Dalamud;

namespace OmniToolbox.TreePublic;

internal enum ItemAtlasPluginInstallState
{
    Missing,
    WrongVariant,
    InstalledDisabled,
    InstalledAndEnabled
}

internal readonly record struct ItemAtlasPluginSpec
(
    string InternalName,
    string DisplayName,
    string RepoURL,
    string SourceLabel,
    bool   DetectLegacyVnavmeshCN = false
);

internal readonly record struct ItemAtlasPluginSnapshot
(
    ItemAtlasPluginSpec         Spec,
    ItemAtlasPluginInstallState State,
    string                     InstalledVersion,
    bool                       IsPreservedNormalInstall
);

internal readonly record struct ItemAtlasSetupRunResult
(
    bool                  Succeeded,
    IReadOnlyList<string> Logs,
    string?               Error   = null,
    bool                  Changed = false
);

/// <summary>
///     复用与 AutoSwitchVnavmesh 一致的 Dalamud PluginManager / ProfileManager 反射机制：
///     补齐库链、卸载冲突/旧版与损坏实例、按远端最新版安装或更新目标插件并启用加载。
/// </summary>
internal sealed class DalamudItemAtlasPluginBridge
{
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static readonly ItemAtlasPluginSpec[] ManagedSpecs =
    [
        new(NavexNavigation.INTERNAL_NAME, "Navex", "https://plugins.atmoomen.top/pluginmaster.json", "AtmoOmen 源", DetectLegacyVnavmeshCN: true),
        new("Artisan", "Artisan", "https://love.puni.sh/ment.json", "Puni.sh 源"),
        new("AutoHook", "AutoHook", "https://love.puni.sh/ment.json", "Puni.sh 源")
    ];

    private object?          pluginManager;
    private object?          profileManager;
    private PropertyInfo?    installedPluginsProperty;
    private FieldInfo?       installedPluginsListField;
    private FieldInfo?       pluginListLockField;
    private PropertyInfo?    reposProperty;
    private MethodInfo?      setPluginReposMethod;
    private MethodInfo?      reloadRepoMethod;
    private MethodInfo?      waitForReposMethod;
    private MethodInfo?      installPluginMethod;
    private MethodInfo?      updateSinglePluginMethod;
    private MethodInfo?      removePluginMethod;
    private MethodInfo?      notifyInstalledPluginsChangedMethod;
    private MethodInfo?      notifyAvailablePluginsChangedMethod;
    private PropertyInfo?    repoMasterURLProperty;
    private PropertyInfo?    repoIsEnabledProperty;
    private PropertyInfo?    repoStateProperty;
    private PropertyInfo?    repoPluginMasterProperty;
    private PropertyInfo?    remoteInternalNameProperty;
    private PropertyInfo?    remoteAssemblyVersionProperty;
    private ConstructorInfo? availablePluginUpdateCtor;
    private PropertyInfo?    defaultProfileProperty;
    private PropertyInfo?    profilesProperty;
    private PropertyInfo?    profileManagerIsBusyProperty;
    private MethodInfo?      applyAllWantStatesMethod;
    private PropertyInfo?    profileIsEnabledProperty;
    private PropertyInfo?    profileIsDefaultProperty;
    private MethodInfo?      profileWantsPluginMethod;
    private MethodInfo?      profileClearEphemeralOverrideMethod;
    private MethodInfo?      profileAddOrUpdateMethod;
    private MethodInfo?      profileRemoveMethod;
    private PropertyInfo?    localInternalNameProperty;
    private PropertyInfo?    localNameProperty;
    private PropertyInfo?    localDLLFileProperty;
    private PropertyInfo?    localStateProperty;
    private PropertyInfo?    localIsLoadedProperty;
    private PropertyInfo?    localHasEverStartedLoadProperty;
    private PropertyInfo?    localIsBannedProperty;
    private PropertyInfo?    localIsDecommissionedProperty;
    private PropertyInfo?    localWorkingIDProperty;
    private PropertyInfo?    localEffectiveVersionProperty;
    private PropertyInfo?    localManifestProperty;
    private MethodInfo?      localLoadMethod;
    private MethodInfo?      localUnloadMethod;
    private MethodInfo?      localDisposeAsyncMethod;
    private PropertyInfo?    manifestAuthorProperty;
    private PropertyInfo?    manifestScheduledForDeletionProperty;
    private object?          installerLoadReason;
    private object?          waitBeforeDisposeMode;

    public ItemAtlasPluginSnapshot[] ReadSnapshots(out string? error)
    {
        error = null;
        if (!EnsureInitialized(out error))
            return ManagedSpecs.Select(static s => new ItemAtlasPluginSnapshot(s, ItemAtlasPluginInstallState.Missing, string.Empty, false)).ToArray();

        try
        {
            var result = new ItemAtlasPluginSnapshot[ManagedSpecs.Length];
            for (var i = 0; i < ManagedSpecs.Length; i++)
                result[i] = InspectSpec(ManagedSpecs[i]);
            return result;
        }
        catch (Exception ex)
        {
            error = ex.GetBaseException().Message;
            return ManagedSpecs.Select(static s => new ItemAtlasPluginSnapshot(s, ItemAtlasPluginInstallState.Missing, string.Empty, false)).ToArray();
        }
    }

    public async Task<ItemAtlasSetupRunResult> EnsureRequiredPluginsConfiguredAsync
    (
        Func<ItemAtlasPluginSpec, bool> shouldInstallIfMissing,
        CancellationToken              cancellationToken
    )
    {
        var logs = new List<string>(8);
        var anyChanged = false;
        if (!EnsureInitialized(out var initError))
            return new(false, logs, initError);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (installPluginMethod is null)
                return new(false, logs, "Dalamud plugin installation method is unavailable.");

            var targetSpecs = new List<ItemAtlasPluginSpec>(ManagedSpecs.Length);
            var reposToEnsure = new List<string>(ManagedSpecs.Length);

            foreach (var spec in ManagedSpecs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!shouldInstallIfMissing(spec))
                {
                    logs.Add($"[跳过] {spec.DisplayName} 当前未纳入配置范围。");
                    continue;
                }

                targetSpecs.Add(spec);
                if (!reposToEnsure.Contains(spec.RepoURL, StringComparer.OrdinalIgnoreCase))
                    reposToEnsure.Add(spec.RepoURL);
            }

            if (targetSpecs.Count == 0)
                return new(true, logs);

            // 1. 补齐并刷新对应第三方插件库链，确保获取到最新远端清单（与一键切换寻路插件一致）。
            await EnsureRepositoriesEnabledAndReloadedAsync(reposToEnsure, cancellationToken).ConfigureAwait(false);

            // 2. 逐项清理冲突/损坏实例、按最新版安装或更新并启用加载。
            foreach (var spec in targetSpecs)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // 对 Navex：先停用并卸载冲突的原版 vnavmesh 与旧版 vnavmesh CN。
                if (spec.DetectLegacyVnavmeshCN)
                {
                    var conflictNav = FindConflictingVnavmeshEntries();
                    if (conflictNav.Count > 0)
                    {
                        await DisableAndUnloadAsync(conflictNav, cancellationToken).ConfigureAwait(false);
                        await RemoveLocalEntriesAsync(conflictNav, cancellationToken).ConfigureAwait(false);
                        anyChanged = true;
                        logs.Add($"[清理冲突] 已卸载 {conflictNav.Count} 个冲突的旧版/原版 vnavmesh 实例。");
                    }
                }

                // 驱逐同名损坏或待删除残留实例。
                var broken = FindBrokenLocalEntries(spec.InternalName);
                if (broken.Count > 0)
                {
                    await RemoveLocalEntriesAsync(broken, cancellationToken).ConfigureAwait(false);
                    anyChanged = true;
                    logs.Add($"[清理残留] 已移除 {broken.Count} 个损坏的 {spec.DisplayName} 实例。");
                }

                var remote = FindRemoteManifest(spec.InternalName, out var remoteVersion);
                var local = FindNormalLocalEntry(spec.InternalName);

                if (local is null)
                {
                    if (remote is null)
                    {
                        logs.Add($"[警告] 未在仓库 {spec.RepoURL} 中找到 {spec.DisplayName} 清单，请检查网络或库链。");
                        continue;
                    }

                    await InvokeTaskAsync(installPluginMethod, pluginManager, [remote, false, installerLoadReason!]).ConfigureAwait(false);
                    if (FindNormalLocalEntry(spec.InternalName) is { IsLoaded: false } installed)
                        await EnableAndLoadEntryAsync(installed, cancellationToken).ConfigureAwait(false);

                    anyChanged = true;
                    var after = InspectSpec(spec);
                    logs.Add(after.State == ItemAtlasPluginInstallState.InstalledAndEnabled
                        ? $"[安装新版] 已安装并启用 {spec.DisplayName} ({after.InstalledVersion})。"
                        : $"[提示] 已触发 {spec.DisplayName} 安装，当前状态：{after.State}。");
                    continue;
                }

                var needsUpdate = remote is not null && remoteVersion is not null &&
                                  (local.Version is null || local.Version < remoteVersion);
                if (needsUpdate)
                {
                    if (local.IsLoaded)
                        await DisableAndUnloadAsync([local], cancellationToken).ConfigureAwait(false);

                    if (updateSinglePluginMethod is not null && availablePluginUpdateCtor is not null)
                    {
                        var updateMetadata = availablePluginUpdateCtor.Invoke([local.LocalPlugin, remote!, false]);
                        await InvokeTaskAsync(updateSinglePluginMethod, pluginManager, [updateMetadata, false, false]).ConfigureAwait(false);
                    }
                    else
                    {
                        await RemoveLocalEntriesAsync([local], cancellationToken).ConfigureAwait(false);
                        await InvokeTaskAsync(installPluginMethod, pluginManager, [remote!, false, installerLoadReason!]).ConfigureAwait(false);
                    }

                    if (FindNormalLocalEntry(spec.InternalName) is { IsLoaded: false } updated)
                        await EnableAndLoadEntryAsync(updated, cancellationToken).ConfigureAwait(false);

                    anyChanged = true;
                    var afterUpdate = InspectSpec(spec);
                    logs.Add($"[更新新版] {spec.DisplayName} 已更新至 {afterUpdate.InstalledVersion} 并启用。");
                    continue;
                }

                if (!local.IsLoaded)
                {
                    await EnableAndLoadEntryAsync(local, cancellationToken).ConfigureAwait(false);
                    anyChanged = true;
                    logs.Add($"[已启用] {spec.DisplayName} ({local.VersionText}) 已为最新并已启用。");
                }
                else
                {
                    logs.Add($"[已就绪] {spec.DisplayName} ({local.VersionText}) 已为最新版并运行中。");
                }
            }

            return new(true, logs, Changed: anyChanged);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var err = ex.GetBaseException().Message;
            logs.Add($"[错误] {err}");
            return new(false, logs, err);
        }
    }

    private ItemAtlasPluginSnapshot InspectSpec(ItemAtlasPluginSpec spec)
    {
        if (FindNormalLocalEntry(spec.InternalName) is { } normal)
        {
            var state = normal.IsLoaded
                ? ItemAtlasPluginInstallState.InstalledAndEnabled
                : ItemAtlasPluginInstallState.InstalledDisabled;
            return new(spec, state, normal.VersionText, IsPreservedNormalInstall: true);
        }

        // 兜底：若插件已通过 dev 或公开 InstalledPlugins 列表正常加载，绝不误判为未安装。
        var loadedInfo = DalamudServices.PluginInterface.InstalledPlugins.FirstOrDefault(p =>
            p.IsLoaded && string.Equals(p.InternalName, spec.InternalName, StringComparison.OrdinalIgnoreCase));
        if (loadedInfo is not null)
            return new(spec, ItemAtlasPluginInstallState.InstalledAndEnabled, loadedInfo.Version.ToString(), IsPreservedNormalInstall: true);

        if (spec.DetectLegacyVnavmeshCN)
        {
            var legacy = FindLegacyVnavmeshCNEntries().FirstOrDefault();
            if (legacy is not null)
                return new(spec, ItemAtlasPluginInstallState.WrongVariant, $"vnavmesh CN {legacy.VersionText}", false);
        }

        return new(spec, ItemAtlasPluginInstallState.Missing, string.Empty, false);
    }

    private LocalPluginRef? FindNormalLocalEntry(string internalName)
    {
        if (installedPluginsProperty?.GetValue(pluginManager) is not IEnumerable plugins)
            return null;

        LocalPluginRef? best = null;
        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;

            var name = localInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(name, internalName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (localIsBannedProperty?.GetValue(plugin) as bool? == true ||
                localIsDecommissionedProperty?.GetValue(plugin) as bool? == true)
                continue;

            var manifest = localManifestProperty?.GetValue(plugin);
            if (manifest is not null && manifestScheduledForDeletionProperty?.GetValue(manifest) as bool? == true)
                continue;

            if (localWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            if (!CheckDLLExists(plugin))
                continue;

            var stateText = localStateProperty?.GetValue(plugin)?.ToString() ?? string.Empty;
            if (string.Equals(stateText, "UnloadError", StringComparison.Ordinal))
                continue;

            var isLoaded = localIsLoadedProperty?.GetValue(plugin) as bool? == true;
            var version = localEffectiveVersionProperty?.GetValue(plugin) as Version;
            var candidate = new LocalPluginRef(plugin, workingID, name!, isLoaded, version, version?.ToString() ?? string.Empty);
            if (best is null || (candidate.IsLoaded && !best.IsLoaded) ||
                (candidate.IsLoaded == best.IsLoaded && candidate.Version is not null && (best.Version is null || candidate.Version > best.Version)))
            {
                best = candidate;
            }
        }

        return best;
    }

    private List<LocalPluginRef> FindLegacyVnavmeshCNEntries()
    {
        var list = new List<LocalPluginRef>();
        if (installedPluginsProperty?.GetValue(pluginManager) is not IEnumerable plugins)
            return list;

        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;
            var internalName = localInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(internalName, "vnavmesh", StringComparison.OrdinalIgnoreCase))
                continue;

            var displayName = localNameProperty?.GetValue(plugin) as string ?? string.Empty;
            var manifest = localManifestProperty?.GetValue(plugin);
            var author = manifest is null ? string.Empty : manifestAuthorProperty?.GetValue(manifest) as string ?? string.Empty;
            var isLegacyCN = string.Equals(displayName, "vnavmesh CN", StringComparison.OrdinalIgnoreCase) ||
                             author.Contains("AtmoOmen", StringComparison.OrdinalIgnoreCase);
            if (!isLegacyCN)
                continue;

            if (localWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            var isLoaded = localIsLoadedProperty?.GetValue(plugin) as bool? == true;
            var version = localEffectiveVersionProperty?.GetValue(plugin) as Version;
            list.Add(new(plugin, workingID, internalName!, isLoaded, version, version?.ToString() ?? string.Empty));
        }

        return list;
    }

    private List<LocalPluginRef> FindConflictingVnavmeshEntries()
    {
        var list = new List<LocalPluginRef>();
        if (installedPluginsProperty?.GetValue(pluginManager) is not IEnumerable plugins)
            return list;

        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;
            var internalName = localInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(internalName, "vnavmesh", StringComparison.OrdinalIgnoreCase))
                continue;

            if (localWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            var isLoaded = localIsLoadedProperty?.GetValue(plugin) as bool? == true;
            var version = localEffectiveVersionProperty?.GetValue(plugin) as Version;
            list.Add(new(plugin, workingID, internalName!, isLoaded, version, version?.ToString() ?? string.Empty));
        }

        return list;
    }

    private List<LocalPluginRef> FindBrokenLocalEntries(string internalName)
    {
        var list = new List<LocalPluginRef>();
        if (installedPluginsProperty?.GetValue(pluginManager) is not IEnumerable plugins)
            return list;

        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;
            var name = localInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(name, internalName, StringComparison.OrdinalIgnoreCase))
                continue;

            var isLoaded = localIsLoadedProperty?.GetValue(plugin) as bool? == true;
            if (isLoaded)
                continue;

            var stateText = localStateProperty?.GetValue(plugin)?.ToString() ?? string.Empty;
            if (stateText is "Loading" or "Unloading" or "UnloadError")
                continue;

            var manifest = localManifestProperty?.GetValue(plugin);
            var scheduledDelete = manifest is not null && manifestScheduledForDeletionProperty?.GetValue(manifest) as bool? == true;
            var dllExists = CheckDLLExists(plugin);
            if (dllExists && !scheduledDelete && stateText == "Unloaded")
                continue;

            if (localWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            var version = localEffectiveVersionProperty?.GetValue(plugin) as Version;
            list.Add(new(plugin, workingID, name!, false, version, version?.ToString() ?? string.Empty));
        }

        return list;
    }

    private async Task RemoveLocalEntriesAsync(IReadOnlyList<LocalPluginRef> entries, CancellationToken cancellationToken)
    {
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (localIsLoadedProperty?.GetValue(entry.LocalPlugin) as bool? == true)
                continue;

            foreach (var profile in GetProfiles())
            {
                profileClearEphemeralOverrideMethod?.Invoke(profile, [entry.WorkingPluginID]);
                if (profileRemoveMethod is not null)
                {
                    try
                    {
                        await InvokeTaskAsync(profileRemoveMethod, profile, [entry.WorkingPluginID, false, false]).ConfigureAwait(false);
                        continue;
                    }
                    catch
                    {
                    }
                }
            }

            if (removePluginMethod is not null)
            {
                try
                {
                    var result = removePluginMethod.Invoke(pluginManager, [entry.LocalPlugin]);
                    if (result is Task task)
                        await task.ConfigureAwait(false);
                    continue;
                }
                catch
                {
                }
            }

            if (localHasEverStartedLoadProperty?.GetValue(entry.LocalPlugin) as bool? == true &&
                localDisposeAsyncMethod is not null)
            {
                try
                {
                    await InvokeTaskAsync(localDisposeAsyncMethod, entry.LocalPlugin, null).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (installedPluginsListField?.GetValue(pluginManager) is IList list)
            {
                var syncObj = pluginListLockField?.GetValue(pluginManager);
                if (syncObj is not null)
                {
                    lock (syncObj)
                        list.Remove(entry.LocalPlugin);
                }
                else
                {
                    list.Remove(entry.LocalPlugin);
                }
            }

            notifyInstalledPluginsChangedMethod?.Invoke(pluginManager, null);
            notifyAvailablePluginsChangedMethod?.Invoke(pluginManager, null);
        }
    }

    private object? FindRemoteManifest(string internalName, out Version? bestVersion)
    {
        bestVersion = null;
        if (reposProperty?.GetValue(pluginManager) is not IEnumerable repos)
            return null;

        object? bestManifest = null;
        foreach (var repo in repos)
        {
            if (repo is null || repoIsEnabledProperty?.GetValue(repo) as bool? == false)
                continue;
            if (!string.Equals(repoStateProperty?.GetValue(repo)?.ToString(), "Success", StringComparison.Ordinal))
                continue;
            if (repoPluginMasterProperty?.GetValue(repo) is not IEnumerable manifests)
                continue;

            foreach (var manifest in manifests)
            {
                if (manifest is null)
                    continue;
                var name = remoteInternalNameProperty?.GetValue(manifest) as string;
                if (!string.Equals(name, internalName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var version = remoteAssemblyVersionProperty?.GetValue(manifest) as Version;
                if (bestManifest is null || (version is not null && (bestVersion is null || version > bestVersion)))
                {
                    bestManifest = manifest;
                    bestVersion  = version;
                }
            }
        }

        return bestManifest;
    }

    private async Task EnsureRepositoriesEnabledAndReloadedAsync(IReadOnlyList<string> urls, CancellationToken cancellationToken)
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
                    nextStates.Add(new() { URL = targetURL, IsEnabled = true, Index = nextStates.Count });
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

        if (waitForReposMethod is not null)
            await InvokeTaskAsync(waitForReposMethod, pluginManager, null).ConfigureAwait(false);

        if (reposProperty?.GetValue(pluginManager) is not IEnumerable repos || reloadRepoMethod is null)
            return;

        var normalizedTargets = urls.Select(DalamudRepositoryCatalog.NormalizeURL).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in repos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (repo is null || repoIsEnabledProperty?.GetValue(repo) as bool? == false)
                continue;
            var repoURL = repoMasterURLProperty?.GetValue(repo) as string;
            if (string.IsNullOrWhiteSpace(repoURL) || !normalizedTargets.Contains(DalamudRepositoryCatalog.NormalizeURL(repoURL)))
                continue;
            await InvokeTaskAsync(reloadRepoMethod, pluginManager, [repo]).ConfigureAwait(false);
        }
    }

    private async Task EnableAndLoadEntryAsync(LocalPluginRef targetEntry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await WaitForProfileManagerIdleAsync(cancellationToken).ConfigureAwait(false);

        foreach (var profile in GetProfiles())
        {
            var defaultProfile = defaultProfileProperty?.GetValue(profileManager);
            var isDefault = ReferenceEquals(profile, defaultProfile) ||
                            profileIsDefaultProperty?.GetValue(profile) as bool? == true;
            var isEnabled = profileIsEnabledProperty?.GetValue(profile) as bool? == true;
            var wants = profileWantsPluginMethod?.Invoke(profile, [targetEntry.WorkingPluginID]) as bool?;
            if (!isDefault && (!isEnabled || wants != false))
                continue;

            profileClearEphemeralOverrideMethod?.Invoke(profile, [targetEntry.WorkingPluginID]);
            await InvokeTaskAsync(profileAddOrUpdateMethod, profile,
                [targetEntry.WorkingPluginID, targetEntry.InternalName, true, false]).ConfigureAwait(false);
        }

        await InvokeTaskAsync(applyAllWantStatesMethod, profileManager, ["OmniToolbox.ItemAtlasPluginSetup.Enable"]).ConfigureAwait(false);

        if (localIsLoadedProperty?.GetValue(targetEntry.LocalPlugin) as bool? != true && CheckDLLExists(targetEntry.LocalPlugin))
        {
            await InvokeTaskAsync(localLoadMethod, targetEntry.LocalPlugin,
                [installerLoadReason!, false, cancellationToken]).ConfigureAwait(false);
        }
    }

    private async Task DisableAndUnloadAsync(IReadOnlyList<LocalPluginRef> entries, CancellationToken cancellationToken)
    {
        await WaitForProfileManagerIdleAsync(cancellationToken).ConfigureAwait(false);
        var profiles = GetProfiles();
        foreach (var entry in entries)
        {
            foreach (var profile in profiles)
            {
                profileClearEphemeralOverrideMethod?.Invoke(profile, [entry.WorkingPluginID]);
                await InvokeTaskAsync(profileAddOrUpdateMethod, profile,
                    [entry.WorkingPluginID, entry.InternalName, false, false]).ConfigureAwait(false);
            }
        }

        await InvokeTaskAsync(applyAllWantStatesMethod, profileManager, ["OmniToolbox.ItemAtlasPluginSetup.DisableLegacy"]).ConfigureAwait(false);
        foreach (var entry in entries)
        {
            if (localIsLoadedProperty?.GetValue(entry.LocalPlugin) as bool? == true && localUnloadMethod is not null)
                await InvokeTaskAsync(localUnloadMethod, entry.LocalPlugin, [waitBeforeDisposeMode!]).ConfigureAwait(false);
        }
    }

    private async Task WaitForProfileManagerIdleAsync(CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + 5_000;
        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (profileManagerIsBusyProperty?.GetValue(profileManager) as bool? != true)
                return;
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }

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

    private bool CheckDLLExists(object localPlugin)
    {
        if (localDLLFileProperty is null)
            return true;
        if (localDLLFileProperty.GetValue(localPlugin) is not FileInfo dllFile)
            return false;
        dllFile.Refresh();
        return dllFile.Exists;
    }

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
        if (pluginManager is not null && profileManager is not null && installedPluginsProperty is not null)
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
            var availableUpdateType = dal.GetType("Dalamud.Plugin.Internal.Types.AvailablePluginUpdate", false);
            var repositoryType = dal.GetType("Dalamud.Plugin.Internal.Types.PluginRepository", true)!;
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

            installedPluginsProperty = pluginManagerType.GetProperty("InstalledPlugins", InstanceFlags);
            installedPluginsListField = pluginManagerType.GetField("installedPlugins", InstanceFlags);
            pluginListLockField = pluginManagerType.GetField("pluginListLock", InstanceFlags);
            reposProperty = pluginManagerType.GetProperty("Repos", InstanceFlags);
            setPluginReposMethod = pluginManagerType.GetMethod("SetPluginReposFromConfigAsync", InstanceFlags, null, [typeof(bool)], null);
            reloadRepoMethod = pluginManagerType.GetMethod("ReloadRepoAsync", InstanceFlags, null, [repositoryType], null);
            waitForReposMethod = pluginManagerType.GetMethod("WaitForReposAsync", InstanceFlags, null, Type.EmptyTypes, null);
            installPluginMethod = pluginManagerType.GetMethod("InstallPluginAsync", InstanceFlags, null, [remoteManifestType, typeof(bool), loadReasonType], null);
            if (availableUpdateType is not null)
            {
                availablePluginUpdateCtor = availableUpdateType.GetConstructor(InstanceFlags, null, [localPluginType, remoteManifestType, typeof(bool)], null);
                updateSinglePluginMethod = pluginManagerType.GetMethod("UpdateSinglePluginAsync", InstanceFlags, null, [availableUpdateType, typeof(bool), typeof(bool)], null);
            }
            removePluginMethod = pluginManagerType.GetMethod("RemovePlugin", InstanceFlags, null, [localPluginType], null)
                ?? pluginManagerType.GetMethod("RemovePluginAsync", InstanceFlags, null, [localPluginType], null);
            notifyInstalledPluginsChangedMethod = pluginManagerType.GetMethod("NotifyInstalledPluginsChanged", InstanceFlags, null, Type.EmptyTypes, null);
            notifyAvailablePluginsChangedMethod = pluginManagerType.GetMethod("NotifyAvailablePluginsChanged", InstanceFlags, null, Type.EmptyTypes, null);

            repoMasterURLProperty = repositoryType.GetProperty("PluginMasterUrl", InstanceFlags);
            repoIsEnabledProperty = repositoryType.GetProperty("IsEnabled", InstanceFlags);
            repoStateProperty = repositoryType.GetProperty("State", InstanceFlags);
            repoPluginMasterProperty = repositoryType.GetProperty("PluginMaster", InstanceFlags);

            remoteInternalNameProperty = remoteManifestType.GetProperty("InternalName", InstanceFlags);
            remoteAssemblyVersionProperty = remoteManifestType.GetProperty("AssemblyVersion", InstanceFlags);

            defaultProfileProperty = profileManagerType.GetProperty("DefaultProfile", InstanceFlags);
            profilesProperty = profileManagerType.GetProperty("Profiles", InstanceFlags);
            profileManagerIsBusyProperty = profileManagerType.GetProperty("IsBusy", InstanceFlags);
            applyAllWantStatesMethod = profileManagerType.GetMethod("ApplyAllWantStatesAsync", InstanceFlags, null, [typeof(string)], null);

            profileIsEnabledProperty = profileType.GetProperty("IsEnabled", InstanceFlags);
            profileIsDefaultProperty = profileType.GetProperty("IsDefaultProfile", InstanceFlags);
            profileWantsPluginMethod = profileType.GetMethod("WantsPlugin", InstanceFlags, null, [typeof(Guid)], null);
            profileClearEphemeralOverrideMethod = profileType.GetMethod("ClearEphemeralOverride", InstanceFlags, null, [typeof(Guid)], null);
            profileAddOrUpdateMethod = profileType.GetMethod("AddOrUpdateAsync", InstanceFlags, null, [typeof(Guid), typeof(string), typeof(bool), typeof(bool)], null);
            profileRemoveMethod = profileType.GetMethod("RemovePluginAsync", InstanceFlags, null, [typeof(Guid), typeof(bool), typeof(bool)], null);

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
            localLoadMethod = localPluginType.GetMethod("LoadAsync", InstanceFlags, null, [loadReasonType, typeof(bool), typeof(CancellationToken)], null);
            localUnloadMethod = localPluginType.GetMethod("UnloadAsync", InstanceFlags, null, [disposalModeType], null);
            localDisposeAsyncMethod = localPluginType.GetMethod("DisposeAsync", InstanceFlags, null, Type.EmptyTypes, null);

            manifestAuthorProperty = manifestType.GetProperty("Author", InstanceFlags);
            manifestScheduledForDeletionProperty = manifestType.GetProperty("ScheduledForDeletion", InstanceFlags);

            installerLoadReason = Enum.Parse(loadReasonType, "Installer");
            waitBeforeDisposeMode = Enum.Parse(disposalModeType, "WaitBeforeDispose");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetBaseException().Message;
            return false;
        }
    }

    private sealed record LocalPluginRef
    (
        object   LocalPlugin,
        Guid     WorkingPluginID,
        string   InternalName,
        bool     IsLoaded,
        Version? Version,
        string   VersionText
    );
}
