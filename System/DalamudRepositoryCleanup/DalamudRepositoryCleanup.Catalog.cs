using System.Collections;
using System.Reflection;
using System.Threading.Tasks;
using Dalamud.Plugin;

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
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly string[] ProtectedRepositoryURLs =
    [
        "https://dalamud.youshuomni.com/Pluginmaster.json"
    ];

    private Type? configurationType;
    private object? configuration;
    private IList? repositoryList;
    private Type? repositorySettingsType;
    private PropertyInfo? repositoryURLProperty;
    private PropertyInfo? repositoryEnabledProperty;
    private MethodInfo? queueSave;

    private Type? managerType;
    private object? manager;
    private PropertyInfo? repositoriesProperty;
    private PropertyInfo? repositoryMasterURLProperty;
    private PropertyInfo? repositoryIsThirdPartyProperty;
    private PropertyInfo? repositoryStateProperty;
    private PropertyInfo? repositoryPluginMasterProperty;

    private PropertyInfo? internalNameProperty;
    private PropertyInfo? assemblyVersionProperty;
    private PropertyInfo? installURLProperty;
    private PropertyInfo? updateURLProperty;
    private PropertyInfo? repositoryURLPropertyOnManifest;
    private MethodInfo? setRepositoriesMethod;

    public List<RepositoryState> ReadStates(out string? error)
    {
        error = null;
        var result = new List<RepositoryState>();
        if (!EnsureConfiguration(out error))
            return result;

        try
        {
            var protectedRepositoryURLs = GetProtectedRepositoryURLs();
            for (var index = 0; index < repositoryList!.Count; index++)
            {
                var entry = repositoryList[index];
                if (entry is null)
                    continue;

                var url = repositoryURLProperty?.GetValue(entry) as string;
                if (string.IsNullOrWhiteSpace(url))
                    continue;

                result.Add(new()
                {
                    URL = url,
                    IsEnabled = repositoryEnabledProperty?.GetValue(entry) as bool? == true,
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
            if (repositoriesProperty?.GetValue(manager) is not IEnumerable repositories)
            {
                error = "Dalamud returned no repository collection.";
                return result;
            }

            foreach (var repository in repositories)
            {
                if (repository is null || repositoryStateProperty!.GetValue(repository)?.ToString() != "Success")
                    continue;

                var url = repositoryMasterURLProperty?.GetValue(repository) as string;
                if (string.IsNullOrWhiteSpace(url))
                    continue;

                var plugins = new List<RepositoryPluginSnapshot>();
                if (repositoryPluginMasterProperty?.GetValue(repository) is IEnumerable manifests)
                {
                    foreach (var manifest in manifests)
                    {
                        if (manifest is null)
                            continue;

                        var internalName = internalNameProperty?.GetValue(manifest) as string;
                        if (string.IsNullOrWhiteSpace(internalName))
                            continue;

                        var version = assemblyVersionProperty?.GetValue(manifest) as Version;
                        plugins.Add(new(
                            internalName,
                            version,
                            version?.ToString() ?? string.Empty,
                            installURLProperty?.GetValue(manifest) as string ?? string.Empty,
                            updateURLProperty?.GetValue(manifest) as string ?? string.Empty,
                            repositoryURLPropertyOnManifest?.GetValue(manifest) as string ?? string.Empty));
                    }
                }

                result.Add(new(
                    url,
                    (repositoryIsThirdPartyProperty is null ||
                     repositoryIsThirdPartyProperty.GetValue(repository) as bool? == true) &&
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

                var manifest = plugin.GetType().GetProperty("Manifest", InstanceFlags)?.GetValue(plugin)
                    ?? throw new InvalidOperationException($"Installed manifest is unavailable: {plugin.InternalName}");
                var sourceProperty = manifest.GetType().GetProperty("InstalledFromUrl", InstanceFlags)
                    ?? throw new InvalidOperationException("InstalledFromUrl is unavailable.");
                if (string.IsNullOrWhiteSpace(plugin.InternalName))
                    throw new InvalidOperationException("An installed plugin has no InternalName.");
                result.Add(new(plugin.InternalName, NormalizeURL(sourceProperty.GetValue(manifest) as string)));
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
            var changed = 0;
            for (var index = repositoryList!.Count - 1; index >= 0; index--)
            {
                var entry = repositoryList[index];
                if (entry is null || repositoryURLProperty?.GetValue(entry) is not string url ||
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
            var snapshot = states.ToArray();
            var lookup = snapshot
                .GroupBy(static state => NormalizeURL(state.URL), StringComparer.OrdinalIgnoreCase)
                .Where(static group => group.Key.Length > 0)
                .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.OrdinalIgnoreCase);
            var changed = 0;
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in repositoryList!)
            {
                if (entry is null || repositoryURLProperty?.GetValue(entry) is not string url)
                    continue;

                var key = NormalizeURL(url);
                if (key.Length > 0)
                    existing.Add(key);
                if (!lookup.TryGetValue(key, out var state))
                    continue;
                if ((repositoryEnabledProperty?.GetValue(entry) as bool? == true) == state.IsEnabled)
                    continue;

                repositoryEnabledProperty?.SetValue(entry, state.IsEnabled);
                changed++;
            }

            if (repositorySettingsType is null || repositoryURLProperty is null || repositoryEnabledProperty is null)
                throw new InvalidOperationException("ThirdPartyRepoSettings members are unavailable.");

            foreach (var state in snapshot.OrderBy(static state => state.Index))
            {
                var key = NormalizeURL(state.URL);
                if (key.Length == 0 || !existing.Add(key))
                    continue;

                var entry = Activator.CreateInstance(repositorySettingsType)
                            ?? throw new InvalidOperationException("Could not create ThirdPartyRepoSettings.");
                repositoryURLProperty.SetValue(entry, state.URL);
                repositoryEnabledProperty.SetValue(entry, state.IsEnabled);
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
            if (queueSave is null)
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
            if (changedURLs.Count > 0)
            {
                (settingsTab, settingsListField, var currentSettingsList) = GetSettingsRepositories();
                settingsList = Activator.CreateInstance(currentSettingsList.GetType()) as IList
                    ?? throw new InvalidOperationException("Could not create settings repository list.");

                // 仅同步本次变更，保留设置页内其他尚未保存的库链编辑。
                foreach (var entry in currentSettingsList)
                    if (entry is not null && repositoryURLProperty!.GetValue(entry) is string url &&
                        !changedURLs.Contains(NormalizeURL(url)))
                        settingsList.Add(entry);

                foreach (var state in currentStates)
                {
                    if (!changedURLs.Contains(NormalizeURL(state.URL)))
                        continue;

                    var entry = Activator.CreateInstance(repositorySettingsType!)
                        ?? throw new InvalidOperationException("Could not create ThirdPartyRepoSettings.");
                    repositoryURLProperty!.SetValue(entry, state.URL);
                    repositoryEnabledProperty!.SetValue(entry, state.IsEnabled);
                    settingsList.Insert(Math.Clamp(state.Index, 0, settingsList.Count), entry);
                }
            }

            queueSave.Invoke(configuration, null);
            if (settingsList is not null)
                settingsListField!.SetValue(settingsTab, settingsList);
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
            var result = setRepositoriesMethod?.Invoke(manager, [true]) as Task;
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

    private static (object Tab, FieldInfo ListField, IList Repositories) GetSettingsRepositories()
    {
        var interfaceType = typeof(IDalamudPluginInterface).Assembly.GetType("Dalamud.Interface.Internal.DalamudInterface", true)!;
        var dalamudInterface = DalamudServices.PluginInterface.GetService(interfaceType)
            ?? throw new InvalidOperationException("DalamudInterface is unavailable.");
        var window = interfaceType.GetField("settingsWindow", InstanceFlags)?.GetValue(dalamudInterface)
            ?? throw new InvalidOperationException("Dalamud settings window is unavailable.");
        var tabs = window.GetType().GetField("tabs", InstanceFlags)?.GetValue(window) as IEnumerable
            ?? throw new InvalidOperationException("Dalamud settings tabs are unavailable.");
        var tab = tabs.Cast<object>().FirstOrDefault(static tab =>
            tab.GetType().FullName == "Dalamud.Interface.Internal.Windows.Settings.Tabs.SettingsTabPlugin")
            ?? throw new InvalidOperationException("Dalamud plugin settings tab is unavailable.");
        var listField = tab.GetType().GetField("repoList", InstanceFlags)
            ?? tab.GetType().GetField("thirdRepoList", InstanceFlags)
            ?? throw new InvalidOperationException("Dalamud settings repository list is unavailable.");
        var repositories = listField.GetValue(tab) as IList
            ?? throw new InvalidOperationException("Dalamud settings repository list is unavailable.");
        return (tab, listField, repositories);
    }

    private bool EnsureConfiguration(out string? error)
    {
        error = null;
        try
        {
            var dal = typeof(IDalamudPluginInterface).Assembly;
            configurationType ??= dal.GetType("Dalamud.Configuration.Internal.DalamudConfiguration", true);
            var serviceType = dal.GetType("Dalamud.Service`1", true)!.MakeGenericType(configurationType!);
            configuration = serviceType.GetMethod("Get", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)
                ?.Invoke(null, null) ?? throw new InvalidOperationException("DalamudConfiguration is unavailable.");
            repositoryList = (configurationType!.GetProperty("RepoList", InstanceFlags)
                              ?? configurationType.GetProperty("ThirdRepoList", InstanceFlags))?.GetValue(configuration) as IList
                ?? throw new InvalidOperationException("RepoList is unavailable.");
            queueSave = configurationType.GetMethod("QueueSave", InstanceFlags);

            repositorySettingsType = dal.GetType("Dalamud.Configuration.Internal.PluginRepoSettings", false)
                                     ?? dal.GetType("Dalamud.Configuration.ThirdPartyRepoSettings", false)
                                     ?? dal.GetType("Dalamud.Configuration.Internal.ThirdPartyRepoSettings", true);
            repositoryURLProperty = repositorySettingsType!.GetProperty("Url", InstanceFlags);
            repositoryEnabledProperty = repositorySettingsType.GetProperty("IsEnabled", InstanceFlags);
            return repositoryURLProperty is not null && repositoryEnabledProperty is not null;
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return false;
        }
    }

    private HashSet<string> GetProtectedRepositoryURLs()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var url in ProtectedRepositoryURLs)
            Add(url);

        if (configuration is not null && configurationType is not null)
        {
            foreach (var name in (string[])["MigratedFromMainRepoUrl", "LegacyMainRepoUrl", "MainRepoUrl"])
            {
                if (configurationType.GetProperty(name, InstanceFlags)?.GetValue(configuration) is string url)
                    Add(url);
            }
        }

        var repositoryType = typeof(IDalamudPluginInterface).Assembly.GetType(
            "Dalamud.Plugin.Internal.Types.PluginRepository", false);
        if (repositoryType is not null)
        {
            foreach (var name in (string[])["DEFAULT_SOIL_REPO_URL", "MainRepoUrl"])
            {
                var field = repositoryType.GetField(name,
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (field is { IsLiteral: true } && field.GetRawConstantValue() is string url)
                    Add(url);
            }
        }

        return keys;

        void Add(string url)
        {
            var key = NormalizeURL(url);
            if (key.Length > 0)
                keys.Add(key);
        }
    }

    private bool EnsureManager(out string? error)
    {
        error = null;
        if (manager is not null && repositoriesProperty is not null)
            return true;

        try
        {
            var dal = typeof(IDalamudPluginInterface).Assembly;
            managerType ??= dal.GetType("Dalamud.Plugin.Internal.PluginManager", true);
            var serviceType = dal.GetType("Dalamud.Service`1", true)!.MakeGenericType(managerType!);
            manager = serviceType.GetMethod("Get", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)
                ?.Invoke(null, null) ?? throw new InvalidOperationException("PluginManager is unavailable.");
            repositoriesProperty = managerType!.GetProperty("Repos", InstanceFlags);
            setRepositoriesMethod = managerType.GetMethod(
                "SetPluginReposFromConfigAsync",
                InstanceFlags,
                null,
                [typeof(bool)],
                null);

            var repositoryType = dal.GetType("Dalamud.Plugin.Internal.Types.PluginRepository", true);
            repositoryMasterURLProperty = repositoryType!.GetProperty("PluginMasterUrl", InstanceFlags);
            repositoryIsThirdPartyProperty = repositoryType.GetProperty("IsThirdParty", InstanceFlags);
            repositoryStateProperty = repositoryType.GetProperty("State", InstanceFlags)
                ?? throw new InvalidOperationException("PluginRepository.State is unavailable.");
            repositoryPluginMasterProperty = repositoryType.GetProperty("PluginMaster", InstanceFlags);

            var manifestType = dal.GetType("Dalamud.Plugin.Internal.Types.Manifest.RemotePluginManifest", true);
            internalNameProperty = manifestType!.GetProperty("InternalName", InstanceFlags);
            assemblyVersionProperty = manifestType.GetProperty("AssemblyVersion", InstanceFlags);
            installURLProperty = manifestType.GetProperty("DownloadLinkInstall", InstanceFlags);
            updateURLProperty = manifestType.GetProperty("DownloadLinkUpdate", InstanceFlags);
            repositoryURLPropertyOnManifest = manifestType.GetProperty("RepoUrl", InstanceFlags);
            return repositoriesProperty is not null && setRepositoriesMethod is not null;
        }
        catch (Exception exception)
        {
            error = exception.GetBaseException().Message;
            return false;
        }
    }
}
