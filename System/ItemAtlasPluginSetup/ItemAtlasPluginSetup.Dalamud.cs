using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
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
    internal static readonly ItemAtlasPluginSpec[] ManagedSpecs =
    [
        new(NavexNavigation.INTERNAL_NAME, "Navex", "https://plugins.atmoomen.top/pluginmaster.json", "AtmoOmen 源", DetectLegacyVnavmeshCN: true),
        new("Artisan", "Artisan", "https://love.puni.sh/ment.json", "Puni.sh 源"),
        new("AutoHook", "AutoHook", "https://love.puni.sh/ment.json", "Puni.sh 源")
    ];

    private DalamudPluginInternals? internals;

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
            if (internals!.InstallPluginMethod is null)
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

                    await InvokeTaskAsync(internals.InstallPluginMethod, internals.PluginManager,
                        [remote, false, internals.InstallerLoadReason]).ConfigureAwait(false);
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

                    if (internals.UpdateSinglePluginMethod is not null && internals.AvailablePluginUpdateCtor is not null)
                    {
                        var updateMetadata = internals.AvailablePluginUpdateCtor.Invoke([local.LocalPlugin, remote!, false]);
                        await InvokeTaskAsync(internals.UpdateSinglePluginMethod, internals.PluginManager,
                            [updateMetadata, false, false]).ConfigureAwait(false);
                    }
                    else
                    {
                        await RemoveLocalEntriesAsync([local], cancellationToken).ConfigureAwait(false);
                        await InvokeTaskAsync(internals.InstallPluginMethod, internals.PluginManager,
                            [remote!, false, internals.InstallerLoadReason]).ConfigureAwait(false);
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
        if (internals!.InstalledPluginsProperty.GetValue(internals.PluginManager) is not IEnumerable plugins)
            return null;

        LocalPluginRef? best = null;
        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;

            var name = internals.LocalInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(name, internalName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (internals.LocalIsBannedProperty?.GetValue(plugin) as bool? == true ||
                internals.LocalIsDecommissionedProperty?.GetValue(plugin) as bool? == true)
                continue;

            var manifest = internals.LocalManifestProperty?.GetValue(plugin);
            if (manifest is not null && internals.ManifestScheduledForDeletionProperty?.GetValue(manifest) as bool? == true)
                continue;

            if (internals.LocalWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            if (!CheckDLLExists(plugin))
                continue;

            var stateText = internals.LocalStateProperty?.GetValue(plugin)?.ToString() ?? string.Empty;
            if (string.Equals(stateText, "UnloadError", StringComparison.Ordinal))
                continue;

            var isLoaded = internals.LocalIsLoadedProperty?.GetValue(plugin) as bool? == true;
            var version = internals.LocalEffectiveVersionProperty?.GetValue(plugin) as Version;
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
        if (internals!.InstalledPluginsProperty.GetValue(internals.PluginManager) is not IEnumerable plugins)
            return list;

        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;
            var internalName = internals.LocalInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(internalName, "vnavmesh", StringComparison.OrdinalIgnoreCase))
                continue;

            var displayName = internals.LocalNameProperty?.GetValue(plugin) as string ?? string.Empty;
            var manifest = internals.LocalManifestProperty?.GetValue(plugin);
            var author = manifest is null ? string.Empty : internals.ManifestAuthorProperty?.GetValue(manifest) as string ?? string.Empty;
            var isLegacyCN = string.Equals(displayName, "vnavmesh CN", StringComparison.OrdinalIgnoreCase) ||
                             author.Contains("AtmoOmen", StringComparison.OrdinalIgnoreCase);
            if (!isLegacyCN)
                continue;

            if (internals.LocalWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            var isLoaded = internals.LocalIsLoadedProperty?.GetValue(plugin) as bool? == true;
            var version = internals.LocalEffectiveVersionProperty?.GetValue(plugin) as Version;
            list.Add(new(plugin, workingID, internalName!, isLoaded, version, version?.ToString() ?? string.Empty));
        }

        return list;
    }

    private List<LocalPluginRef> FindConflictingVnavmeshEntries()
    {
        var list = new List<LocalPluginRef>();
        if (internals!.InstalledPluginsProperty.GetValue(internals.PluginManager) is not IEnumerable plugins)
            return list;

        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;
            var internalName = internals.LocalInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(internalName, "vnavmesh", StringComparison.OrdinalIgnoreCase))
                continue;

            if (internals.LocalWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            var isLoaded = internals.LocalIsLoadedProperty?.GetValue(plugin) as bool? == true;
            var version = internals.LocalEffectiveVersionProperty?.GetValue(plugin) as Version;
            list.Add(new(plugin, workingID, internalName!, isLoaded, version, version?.ToString() ?? string.Empty));
        }

        return list;
    }

    private List<LocalPluginRef> FindBrokenLocalEntries(string internalName)
    {
        var list = new List<LocalPluginRef>();
        if (internals!.InstalledPluginsProperty.GetValue(internals.PluginManager) is not IEnumerable plugins)
            return list;

        foreach (var plugin in plugins)
        {
            if (plugin is null)
                continue;
            var name = internals.LocalInternalNameProperty?.GetValue(plugin) as string;
            if (!string.Equals(name, internalName, StringComparison.OrdinalIgnoreCase))
                continue;

            var isLoaded = internals.LocalIsLoadedProperty?.GetValue(plugin) as bool? == true;
            if (isLoaded)
                continue;

            var stateText = internals.LocalStateProperty?.GetValue(plugin)?.ToString() ?? string.Empty;
            if (stateText is "Loading" or "Unloading" or "UnloadError")
                continue;

            var manifest = internals.LocalManifestProperty?.GetValue(plugin);
            var scheduledDelete = manifest is not null && internals.ManifestScheduledForDeletionProperty?.GetValue(manifest) as bool? == true;
            var dllExists = CheckDLLExists(plugin);
            if (dllExists && !scheduledDelete && stateText == "Unloaded")
                continue;

            if (internals.LocalWorkingIDProperty?.GetValue(plugin) is not Guid workingID || workingID == Guid.Empty)
                continue;

            var version = internals.LocalEffectiveVersionProperty?.GetValue(plugin) as Version;
            list.Add(new(plugin, workingID, name!, false, version, version?.ToString() ?? string.Empty));
        }

        return list;
    }

    private async Task RemoveLocalEntriesAsync(IReadOnlyList<LocalPluginRef> entries, CancellationToken cancellationToken)
    {
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (internals!.LocalIsLoadedProperty?.GetValue(entry.LocalPlugin) as bool? == true)
                continue;

            foreach (var profile in GetProfiles())
            {
                internals.ProfileClearEphemeralOverrideMethod?.Invoke(profile, [entry.WorkingPluginID]);
                if (internals.ProfileRemoveMethod is not null)
                {
                    try
                    {
                        await InvokeTaskAsync(internals.ProfileRemoveMethod, profile, [entry.WorkingPluginID, false, false]).ConfigureAwait(false);
                        continue;
                    }
                    catch
                    {
                    }
                }
            }

            if (internals.RemovePluginMethod is not null)
            {
                try
                {
                    var result = internals.RemovePluginMethod.Invoke(internals.PluginManager, [entry.LocalPlugin]);
                    if (result is Task task)
                        await task.ConfigureAwait(false);
                    continue;
                }
                catch
                {
                }
            }

            if (internals.LocalHasEverStartedLoadProperty?.GetValue(entry.LocalPlugin) as bool? == true &&
                internals.LocalDisposeAsyncMethod is not null)
            {
                try
                {
                    var disposeResult = internals.LocalDisposeAsyncMethod.Invoke(entry.LocalPlugin, null);
                    if (disposeResult is ValueTask valueTask)
                        await valueTask.ConfigureAwait(false);
                    else if (disposeResult is Task disposeTask)
                        await disposeTask.ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (internals.InstalledPluginsListField?.GetValue(internals.PluginManager) is IList list)
            {
                var syncObj = internals.PluginListLockField?.GetValue(internals.PluginManager);
                if (syncObj is Lock typedLock)
                {
                    using (typedLock.EnterScope())
                        list.Remove(entry.LocalPlugin);
                }
                else if (syncObj is not null)
                {
                    lock (syncObj)
                        list.Remove(entry.LocalPlugin);
                }
                else
                {
                    list.Remove(entry.LocalPlugin);
                }
            }

            internals.NotifyInstalledPluginsChangedMethod?.Invoke(internals.PluginManager, null);
            internals.NotifyAvailablePluginsChangedMethod?.Invoke(internals.PluginManager, null);
        }
    }

    private object? FindRemoteManifest(string internalName, out Version? bestVersion)
    {
        bestVersion = null;
        if (internals!.ReposProperty?.GetValue(internals.PluginManager) is not IEnumerable repos)
            return null;

        object? bestManifest = null;
        foreach (var repo in repos)
        {
            if (repo is null || internals.RepoIsEnabledProperty?.GetValue(repo) as bool? == false)
                continue;
            if (!string.Equals(internals.RepoStateProperty?.GetValue(repo)?.ToString(), "Success", StringComparison.Ordinal))
                continue;
            if (internals.RepoPluginMasterProperty?.GetValue(repo) is not IEnumerable manifests)
                continue;

            foreach (var manifest in manifests)
            {
                if (manifest is null)
                    continue;
                var name = internals.RemoteInternalNameProperty?.GetValue(manifest) as string;
                if (!string.Equals(name, internalName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var version = internals.RemoteAssemblyVersionProperty?.GetValue(manifest) as Version;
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
            await InvokeTaskAsync(internals!.SetPluginReposMethod, internals.PluginManager, [false]).ConfigureAwait(false);

        if (internals!.WaitForReposMethod is not null)
            await InvokeTaskAsync(internals.WaitForReposMethod, internals.PluginManager, null).ConfigureAwait(false);

        if (internals.ReposProperty?.GetValue(internals.PluginManager) is not IEnumerable repos ||
            internals.ReloadRepoMethod is null)
            return;

        var normalizedTargets = urls.Select(DalamudRepositoryCatalog.NormalizeURL).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in repos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (repo is null || internals.RepoIsEnabledProperty?.GetValue(repo) as bool? == false)
                continue;
            var repoURL = internals.RepoMasterURLProperty?.GetValue(repo) as string;
            if (string.IsNullOrWhiteSpace(repoURL) || !normalizedTargets.Contains(DalamudRepositoryCatalog.NormalizeURL(repoURL)))
                continue;
            await InvokeTaskAsync(internals.ReloadRepoMethod, internals.PluginManager, [repo]).ConfigureAwait(false);
        }
    }

    private async Task EnableAndLoadEntryAsync(LocalPluginRef targetEntry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await WaitForProfileManagerIdleAsync(cancellationToken).ConfigureAwait(false);

        var defaultProfile = internals!.DefaultProfileProperty.GetValue(internals.ProfileManager);
        foreach (var profile in GetProfiles())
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
            ["OmniToolbox.ItemAtlasPluginSetup.Enable"]).ConfigureAwait(false);

        if (internals.LocalIsLoadedProperty?.GetValue(targetEntry.LocalPlugin) as bool? != true &&
            CheckDLLExists(targetEntry.LocalPlugin))
        {
            await InvokeTaskAsync(internals.LocalLoadMethod, targetEntry.LocalPlugin,
                [internals.InstallerLoadReason, false, cancellationToken]).ConfigureAwait(false);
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
                internals!.ProfileClearEphemeralOverrideMethod?.Invoke(profile, [entry.WorkingPluginID]);
                await InvokeTaskAsync(internals.ProfileAddOrUpdateMethod, profile,
                    [entry.WorkingPluginID, entry.InternalName, false, false]).ConfigureAwait(false);
            }
        }

        await InvokeTaskAsync(internals!.ApplyAllWantStatesMethod, internals.ProfileManager,
            ["OmniToolbox.ItemAtlasPluginSetup.DisableLegacy"]).ConfigureAwait(false);
        foreach (var entry in entries)
        {
            if (internals.LocalIsLoadedProperty?.GetValue(entry.LocalPlugin) as bool? == true &&
                internals.LocalUnloadMethod is not null)
                await InvokeTaskAsync(internals.LocalUnloadMethod, entry.LocalPlugin, [internals.WaitBeforeDisposeMode]).ConfigureAwait(false);
        }
    }

    private async Task WaitForProfileManagerIdleAsync(CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + 5_000;
        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (internals!.ProfileManagerIsBusyProperty?.GetValue(internals.ProfileManager) as bool? != true)
                return;
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }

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

    private bool CheckDLLExists(object localPlugin)
    {
        if (internals!.LocalDLLFileProperty is null)
            return true;
        if (internals.LocalDLLFileProperty.GetValue(localPlugin) is not FileInfo dllFile)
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
        if (internals is not null)
            return true;

        return DalamudPluginInternals.TryGet(out internals, out error);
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
