using System.Collections;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using TreeTools.Dalamud;

namespace OmniToolbox.TreePublic;

internal sealed class RepositoryState
{
    public string URL { get; set; } = string.Empty;

    public bool IsEnabled { get; set; }

    public int Index { get; set; }

    public bool IsProtected { get; set; }

    public RepositoryState Clone() => new()
    {
        URL = URL,
        IsEnabled = IsEnabled,
        Index = Index,
        IsProtected = IsProtected
    };
}

internal sealed record RepositoryPluginSnapshot(
    string InternalName,
    Version? Version,
    string VersionText,
    string InstallURL,
    string UpdateURL,
    string RepositoryURL);

internal sealed record LoadedRepositorySnapshot(
    string URL,
    bool IsThirdParty,
    IReadOnlyList<RepositoryPluginSnapshot> Plugins);

internal sealed record InstalledPluginSnapshot(string InternalName, string SourceURL);

internal sealed class DalamudRepositoryCatalog
{
    private const BindingFlags INSTANCE_FLAGS = DalamudPluginInternals.INSTANCE_FLAGS;

    private static readonly Lock MetadataLock = new();
    private static readonly string[] ProtectedRepositoryURLs =
    [
        "https://dalamud.youshuomni.com/Pluginmaster.json"
    ];

    private static ConfigurationMetadata?      cachedConfigMetadata;
    private static SettingsRepositoryMetadata? cachedSettingsMetadata;
    private static FieldInfo?                  cachedWindowTabsField;
    private static FieldInfo?                  cachedTabRepoListField;

    private ConfigurationMetadata?  configMetadata;
    private object?                 configuration;
    private IList?                  repositoryList;
    private DalamudPluginInternals? internals;

    public List<RepositoryState> ReadStates(out string? error)
    {
        error = null;
        var result = new List<RepositoryState>();
        if (!EnsureConfiguration(out error))
            return result;

        try
        {
            var metadata = configMetadata!;
            var protectedRepositoryURLs = GetProtectedRepositoryURLs();
            for (var index = 0; index < repositoryList!.Count; index++)
            {
                var entry = repositoryList[index];
                if (entry is null)
                    continue;

                var url = metadata.RepositoryURLProperty?.GetValue(entry) as string;
                if (string.IsNullOrWhiteSpace(url))
                    continue;

                result.Add(new()
                {
                    URL = url,
                    IsEnabled = metadata.RepositoryEnabledProperty?.GetValue(entry) as bool? == true,
                    Index = index,
                    IsProtected = protectedRepositoryURLs.Contains(NormalizeURL(url))
                });
            }
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
        }

        return result;
    }

    public IReadOnlyList<LoadedRepositorySnapshot> ReadLoadedRepositories(out string? error)
    {
        error = null;
        var result = new List<LoadedRepositorySnapshot>();
        if (!EnsureManager(out error) || !EnsureConfiguration(out error))
            return result;

        try
        {
            var protectedRepositoryURLs = GetProtectedRepositoryURLs();
            if (internals!.ReposProperty?.GetValue(internals.PluginManager) is not IEnumerable repositories)
            {
                error = "Dalamud returned no repository collection.";
                return result;
            }

            foreach (var repository in repositories)
            {
                if (repository is null || internals.RepoStateProperty!.GetValue(repository)?.ToString() != "Success")
                    continue;

                var url = internals.RepoMasterURLProperty?.GetValue(repository) as string;
                if (string.IsNullOrWhiteSpace(url))
                    continue;

                var plugins = new List<RepositoryPluginSnapshot>();
                if (internals.RepoPluginMasterProperty?.GetValue(repository) is IEnumerable manifests)
                {
                    foreach (var manifest in manifests)
                    {
                        if (manifest is null)
                            continue;

                        var internalName = internals.RemoteInternalNameProperty?.GetValue(manifest) as string;
                        if (string.IsNullOrWhiteSpace(internalName))
                            continue;

                        var version = internals.RemoteAssemblyVersionProperty?.GetValue(manifest) as Version;
                        plugins.Add(new(
                            internalName,
                            version,
                            version?.ToString() ?? string.Empty,
                            internals.RemoteDownloadLinkInstallProperty?.GetValue(manifest) as string ?? string.Empty,
                            internals.RemoteDownloadLinkUpdateProperty?.GetValue(manifest) as string ?? string.Empty,
                            internals.RemoteRepoURLProperty?.GetValue(manifest) as string ?? string.Empty));
                    }
                }

                result.Add(new(
                    url,
                    (internals.RepoIsThirdPartyProperty is null ||
                     internals.RepoIsThirdPartyProperty.GetValue(repository) as bool? == true) &&
                    !protectedRepositoryURLs.Contains(NormalizeURL(url)),
                    plugins));
            }
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
        }

        return result;
    }

    public IReadOnlyList<InstalledPluginSnapshot> ReadInstalledPlugins(out string? error)
    {
        error = null;
        var result = new List<InstalledPluginSnapshot>();
        try
        {
            foreach (var plugin in DalamudServices.PluginInterface.InstalledPlugins)
            {
                if (plugin is null)
                    continue;

                var sourceURL = DalamudPluginInternals.GetInstalledFromURL(plugin);
                if (string.IsNullOrWhiteSpace(plugin.InternalName))
                    throw new InvalidOperationException("An installed plugin has no InternalName.");
                result.Add(new(plugin.InternalName, NormalizeURL(sourceURL)));
            }
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
        }

        return result;
    }

    public int Remove(IEnumerable<string> urls, out string? error)
    {
        error = null;
        var targets = new HashSet<string>(urls.Select(NormalizeURL), StringComparer.OrdinalIgnoreCase);
        if (!EnsureConfiguration(out error))
            return 0;

        try
        {
            var urlProperty = configMetadata!.RepositoryURLProperty;
            var changed = 0;
            for (var index = repositoryList!.Count - 1; index >= 0; index--)
            {
                var entry = repositoryList[index];
                if (entry is null || urlProperty?.GetValue(entry) is not string url ||
                    !targets.Contains(NormalizeURL(url)))
                    continue;

                repositoryList.RemoveAt(index);
                changed++;
            }

            return changed;
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return 0;
        }
    }

    public int RestoreStates(IEnumerable<RepositoryState> states, out string? error)
    {
        error = null;
        if (!EnsureConfiguration(out error))
            return 0;

        try
        {
            var metadata = configMetadata!;
            var urlProperty = metadata.RepositoryURLProperty;
            var enabledProperty = metadata.RepositoryEnabledProperty;
            var snapshot = states.ToArray();
            var lookup = snapshot
                .GroupBy(static state => NormalizeURL(state.URL), StringComparer.OrdinalIgnoreCase)
                .Where(static group => group.Key.Length > 0)
                .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.OrdinalIgnoreCase);
            var changed = 0;
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in repositoryList!)
            {
                if (entry is null || urlProperty?.GetValue(entry) is not string url)
                    continue;

                var key = NormalizeURL(url);
                if (key.Length > 0)
                    existing.Add(key);
                if (!lookup.TryGetValue(key, out var state))
                    continue;
                if ((enabledProperty?.GetValue(entry) as bool? == true) == state.IsEnabled)
                    continue;

                enabledProperty?.SetValue(entry, state.IsEnabled);
                changed++;
            }

            if (urlProperty is null || enabledProperty is null)
                throw new InvalidOperationException("ThirdPartyRepoSettings members are unavailable.");

            foreach (var state in snapshot.OrderBy(static state => state.Index))
            {
                var key = NormalizeURL(state.URL);
                if (key.Length == 0 || !existing.Add(key))
                    continue;

                var entry = Activator.CreateInstance(metadata.RepositorySettingsType)
                            ?? throw new InvalidOperationException("Could not create ThirdPartyRepoSettings.");
                urlProperty.SetValue(entry, state.URL);
                enabledProperty.SetValue(entry, state.IsEnabled);
                repositoryList.Insert(Math.Clamp(state.Index, 0, repositoryList.Count), entry);
                changed++;
            }

            return changed;
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return 0;
        }
    }

    public bool Save(IReadOnlyList<RepositoryState> previousStates, out string? error)
    {
        error = null;
        if (!EnsureConfiguration(out error))
            return false;

        try
        {
            var metadata = configMetadata!;
            if (metadata.QueueSaveMethod is null)
            {
                error = "DalamudConfiguration.QueueSave is unavailable.";
                return false;
            }

            var currentStates = ReadStates(out error);
            if (error is not null)
                throw new InvalidOperationException(error);

            var changedStates = previousStates.Select(static state => (state.URL, state.IsEnabled)).ToHashSet();
            changedStates.SymmetricExceptWith(currentStates.Select(static state => (state.URL, state.IsEnabled)));
            var changedURLs = changedStates.Select(static state => NormalizeURL(state.URL))
                                          .ToHashSet(StringComparer.OrdinalIgnoreCase);

            object? settingsTab = null;
            FieldInfo? settingsListField = null;
            IList? settingsList = null;
            if (changedURLs.Count > 0 &&
                TryGetSettingsRepositories(out settingsTab, out settingsListField, out var currentSettingsList))
            {
                settingsList = Activator.CreateInstance(currentSettingsList.GetType()) as IList
                    ?? throw new InvalidOperationException("Could not create settings repository list.");

                // 仅同步本次变更，保留设置页内其他尚未保存的库链编辑。
                foreach (var entry in currentSettingsList)
                    if (entry is not null && metadata.RepositoryURLProperty!.GetValue(entry) is string url &&
                        !changedURLs.Contains(NormalizeURL(url)))
                        settingsList.Add(entry);

                foreach (var state in currentStates)
                {
                    if (!changedURLs.Contains(NormalizeURL(state.URL)))
                        continue;

                    var entry = Activator.CreateInstance(metadata.RepositorySettingsType)
                        ?? throw new InvalidOperationException("Could not create ThirdPartyRepoSettings.");
                    metadata.RepositoryURLProperty!.SetValue(entry, state.URL);
                    metadata.RepositoryEnabledProperty!.SetValue(entry, state.IsEnabled);
                    settingsList.Insert(Math.Clamp(state.Index, 0, settingsList.Count), entry);
                }
            }

            metadata.QueueSaveMethod.Invoke(configuration, null);
            if (settingsList is not null && settingsListField is not null && settingsTab is not null)
                settingsListField.SetValue(settingsTab, settingsList);
            return true;
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return false;
        }
    }

    public Task? Reload(out string? error)
    {
        error = null;
        if (!EnsureManager(out error))
            return null;

        try
        {
            var result = internals!.SetPluginReposMethod?.Invoke(internals.PluginManager, [true]) as Task;
            if (result is null)
                error = "Dalamud did not return a repository reload task.";
            return result;
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return null;
        }
    }

    internal static string NormalizeURL(string? url)
    {
        var text = (url ?? string.Empty).Trim();
        if (text.Length == 0)
            return string.Empty;

        foreach (var prefix in (string[])["https://gh.atmoomen.top/", "https://gh-proxy.org/"])
        {
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            text = text[prefix.Length..];
            if (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                break;
            if (text.StartsWith("raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase))
            {
                text = "https://" + text;
                break;
            }
        }

        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
            uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 5 && segments[2].Equals("raw", StringComparison.OrdinalIgnoreCase))
                text = $"https://raw.githubusercontent.com/{segments[0]}/{segments[1]}/{segments[3]}/{string.Join('/', segments[4..])}";
        }

        text = text.TrimEnd('/');
        if (!Uri.TryCreate(text, UriKind.Absolute, out uri))
            return text.ToLowerInvariant();

        var port = uri.IsDefaultPort ? string.Empty : ":" + uri.Port;
        return $"{uri.Scheme.ToLowerInvariant()}://{uri.Host.ToLowerInvariant()}{port}{uri.AbsolutePath.TrimEnd('/')}";
    }

    private static bool TryGetSettingsRepositories
    (
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out object?    tab,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out FieldInfo? listField,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IList?     repositories
    )
    {
        tab          = null;
        listField    = null;
        repositories = null;

        var metadata = GetOrCreateSettingsMetadata();
        var dalamudInterface = DalamudPluginInternals.GetInternalService("Dalamud.Interface.Internal.DalamudInterface")
            ?? DalamudServices.PluginInterface.GetService(metadata.InterfaceType);
        var window = dalamudInterface is not null ? metadata.SettingsWindowField?.GetValue(dalamudInterface) : null;
        var tabsField = metadata.WindowTabsField
            ?? (window is not null ? cachedWindowTabsField ??= window.GetType().GetField("tabs", INSTANCE_FLAGS) : null);
        if (window is null || tabsField?.GetValue(window) is not IEnumerable tabs)
            return false;

        object? matchedTab = null;
        foreach (var candidate in tabs)
        {
            if (candidate is null)
                continue;

            var isPluginTab = metadata.SettingsTabPluginType is not null
                ? metadata.SettingsTabPluginType.IsInstanceOfType(candidate)
                : candidate.GetType().FullName == "Dalamud.Interface.Internal.Windows.Settings.Tabs.SettingsTabPlugin";
            if (isPluginTab)
            {
                matchedTab = candidate;
                break;
            }
        }

        if (matchedTab is null)
            return false;

        // Dalamud 15.0.5 起设置页直接读取 Config.RepoList，不再维护独立的 repoList 副本。
        var resolvedListField = metadata.TabRepositoryListField
            ?? (cachedTabRepoListField ??= matchedTab.GetType().GetField("repoList", INSTANCE_FLAGS)
                ?? matchedTab.GetType().GetField("thirdRepoList", INSTANCE_FLAGS));
        if (resolvedListField?.GetValue(matchedTab) is not IList resolvedRepositories)
            return false;

        tab          = matchedTab;
        listField    = resolvedListField;
        repositories = resolvedRepositories;
        return true;
    }

    private bool EnsureConfiguration(out string? error)
    {
        error = null;
        try
        {
            var metadata = GetOrCreateConfigurationMetadata();
            configuration = DalamudPluginInternals.GetInternalService("Dalamud.Configuration.Internal.DalamudConfiguration")
                ?? throw new InvalidOperationException("DalamudConfiguration is unavailable.");
            repositoryList = metadata.RepositoryListProperty?.GetValue(configuration) as IList
                ?? throw new InvalidOperationException("RepoList is unavailable.");
            configMetadata = metadata;
            return metadata.RepositoryURLProperty is not null && metadata.RepositoryEnabledProperty is not null;
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return false;
        }
    }

    private HashSet<string> GetProtectedRepositoryURLs()
    {
        var metadata = configMetadata ?? GetOrCreateConfigurationMetadata();
        var keys = new HashSet<string>(metadata.StaticProtectedRepositoryURLs, StringComparer.OrdinalIgnoreCase);
        if (configuration is not null)
        {
            foreach (var property in metadata.MainRepoURLProperties)
            {
                if (property.GetValue(configuration) is string url)
                {
                    var key = NormalizeURL(url);
                    if (key.Length > 0)
                        keys.Add(key);
                }
            }
        }

        return keys;
    }

    private bool EnsureManager(out string? error)
    {
        if (internals is not null)
        {
            error = null;
            return true;
        }

        if (!DalamudPluginInternals.TryGet(out var resolved, out error))
            return false;

        if (resolved.RepoStateProperty is null)
        {
            error = "PluginRepository.State is unavailable.";
            return false;
        }

        if (resolved.ReposProperty is null || resolved.SetPluginReposMethod is null)
            return false;

        internals = resolved;
        return true;
    }

    private static ConfigurationMetadata GetOrCreateConfigurationMetadata()
    {
        if (cachedConfigMetadata is { } existing)
            return existing;

        lock (MetadataLock)
        {
            if (cachedConfigMetadata is { } initialized)
                return initialized;

            var dal = typeof(IDalamudPluginInterface).Assembly;
            var configurationType = dal.GetType("Dalamud.Configuration.Internal.DalamudConfiguration", true)!;
            var repositoryListProperty = configurationType.GetProperty("RepoList", INSTANCE_FLAGS)
                ?? configurationType.GetProperty("ThirdRepoList", INSTANCE_FLAGS);
            var queueSaveMethod = configurationType.GetMethod("QueueSave", INSTANCE_FLAGS);
            var mainRepoURLProperties = ((string[])["MigratedFromMainRepoUrl", "LegacyMainRepoUrl", "MainRepoUrl"])
                .Select(name => configurationType.GetProperty(name, INSTANCE_FLAGS))
                .OfType<PropertyInfo>()
                .ToArray();

            var repositorySettingsType = dal.GetType("Dalamud.Configuration.Internal.PluginRepoSettings", false)
                ?? dal.GetType("Dalamud.Configuration.ThirdPartyRepoSettings", false)
                ?? dal.GetType("Dalamud.Configuration.Internal.ThirdPartyRepoSettings", true)!;
            var repositoryURLProperty = repositorySettingsType.GetProperty("Url", INSTANCE_FLAGS);
            var repositoryEnabledProperty = repositorySettingsType.GetProperty("IsEnabled", INSTANCE_FLAGS);

            var staticProtected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var url in ProtectedRepositoryURLs)
            {
                var key = NormalizeURL(url);
                if (key.Length > 0)
                    staticProtected.Add(key);
            }

            var repositoryType = dal.GetType("Dalamud.Plugin.Internal.Types.PluginRepository", false);
            if (repositoryType is not null)
            {
                foreach (var name in (string[])["DEFAULT_SOIL_REPO_URL", "MainRepoUrl"])
                {
                    var field = repositoryType.GetField(name, DalamudPluginInternals.STATIC_FLAGS);
                    if (field is { IsLiteral: true } && field.GetRawConstantValue() is string url)
                    {
                        var key = NormalizeURL(url);
                        if (key.Length > 0)
                            staticProtected.Add(key);
                    }
                }
            }

            cachedConfigMetadata = new(
                repositoryListProperty,
                queueSaveMethod,
                mainRepoURLProperties,
                repositorySettingsType,
                repositoryURLProperty,
                repositoryEnabledProperty,
                [.. staticProtected]);
            return cachedConfigMetadata;
        }
    }

    private static SettingsRepositoryMetadata GetOrCreateSettingsMetadata()
    {
        if (cachedSettingsMetadata is { } existing)
            return existing;

        lock (MetadataLock)
        {
            if (cachedSettingsMetadata is { } initialized)
                return initialized;

            var dal = typeof(IDalamudPluginInterface).Assembly;
            var interfaceType = dal.GetType("Dalamud.Interface.Internal.DalamudInterface", true)!;
            var settingsWindowField = interfaceType.GetField("settingsWindow", INSTANCE_FLAGS);
            var windowTabsField = settingsWindowField?.FieldType.GetField("tabs", INSTANCE_FLAGS);
            var settingsTabPluginType = dal.GetType("Dalamud.Interface.Internal.Windows.Settings.Tabs.SettingsTabPlugin", false);
            var tabRepoListField = settingsTabPluginType?.GetField("repoList", INSTANCE_FLAGS)
                ?? settingsTabPluginType?.GetField("thirdRepoList", INSTANCE_FLAGS);

            cachedSettingsMetadata = new(
                interfaceType,
                settingsWindowField,
                windowTabsField,
                settingsTabPluginType,
                tabRepoListField);
            return cachedSettingsMetadata;
        }
    }

    private sealed record ConfigurationMetadata
    (
        PropertyInfo?  RepositoryListProperty,
        MethodInfo?    QueueSaveMethod,
        PropertyInfo[] MainRepoURLProperties,
        Type           RepositorySettingsType,
        PropertyInfo?  RepositoryURLProperty,
        PropertyInfo?  RepositoryEnabledProperty,
        string[]       StaticProtectedRepositoryURLs
    );

    private sealed record SettingsRepositoryMetadata
    (
        Type       InterfaceType,
        FieldInfo? SettingsWindowField,
        FieldInfo? WindowTabsField,
        Type?      SettingsTabPluginType,
        FieldInfo? TabRepositoryListField
    );
}
