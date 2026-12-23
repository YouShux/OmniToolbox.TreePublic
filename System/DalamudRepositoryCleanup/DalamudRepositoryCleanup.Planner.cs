using System.Diagnostics;

namespace OmniToolbox.TreePublic;

internal enum RepositoryCleanupReason
{
    Duplicate,
    Unused,
    Dead,
    Inaccessible,
    Unreachable
}

internal sealed class RepositoryCleanupCandidate
{
    public string URL { get; init; } = string.Empty;

    public int? PluginCount { get; init; }

    public RepositoryCleanupReason Reason { get; init; } = RepositoryCleanupReason.Duplicate;

    public int HTTPStatus { get; init; }

    public bool Selected { get; set; } = true;

    public bool IsDefaultSelected => Reason is RepositoryCleanupReason.Duplicate or RepositoryCleanupReason.Dead;
}

internal sealed class RepositoryCleanupAnalysis
{
    public int LoadedCount { get; init; }

    public List<RepositoryCleanupCandidate> Candidates { get; init; } = [];
}

internal static class RepositoryCleanupPlanner
{
    static RepositoryCleanupPlanner()
    {
#if DEBUG
        SelfCheck();
#endif
    }

    public static RepositoryCleanupAnalysis Analyze(
        IReadOnlyList<RepositoryState> states,
        IReadOnlyList<LoadedRepositorySnapshot> repositories,
        IReadOnlyList<InstalledPluginSnapshot> installedPlugins,
        bool includeUnused = false,
        IReadOnlyDictionary<string, RepositoryProbeResult>? probes = null)
    {
        var installedSources = installedPlugins.Select(static plugin => plugin.SourceURL)
                                              .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var installedNames = installedPlugins.Select(static plugin => plugin.InternalName)
                                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loadedByURL = repositories
            .GroupBy(repository => DalamudRepositoryCatalog.NormalizeURL(repository.URL), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var snapshots = new List<RepositorySnapshot>();

        foreach (var state in states.Where(static state => state.IsEnabled))
        {
            if (!loadedByURL.TryGetValue(DalamudRepositoryCatalog.NormalizeURL(state.URL), out var repository) ||
                !repository.IsThirdParty || repository.Plugins.Count == 0)
            {
                continue;
            }

            snapshots.Add(new(state.URL, PreparePlugins(repository.Plugins)));
        }

        var active = snapshots.ToDictionary(static snapshot => snapshot.URL, StringComparer.OrdinalIgnoreCase);
        var candidates = new List<RepositoryCleanupCandidate>();
        var candidateURLs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var snapshot in snapshots.OrderBy(DirectSourceRatio).ThenBy(static snapshot => snapshot.Plugins.Count)
                     .ThenBy(static snapshot => snapshot.URL, StringComparer.OrdinalIgnoreCase))
        {
            if (installedSources.Contains(DalamudRepositoryCatalog.NormalizeURL(snapshot.URL)))
                continue;

            if (!CanBeCovered(snapshot, active))
                continue;

            candidates.Add(new()
            {
                URL = snapshot.URL,
                PluginCount = snapshot.Plugins.Count
            });
            candidateURLs.Add(DalamudRepositoryCatalog.NormalizeURL(snapshot.URL));
            active.Remove(snapshot.URL);
        }

        if (includeUnused)
        {
            foreach (var snapshot in snapshots)
            {
                if (!active.ContainsKey(snapshot.URL) ||
                    installedSources.Contains(DalamudRepositoryCatalog.NormalizeURL(snapshot.URL)) ||
                    snapshot.Plugins.Any(plugin => installedNames.Contains(plugin.InternalName)))
                    continue;

                var key = DalamudRepositoryCatalog.NormalizeURL(snapshot.URL);
                if (probes is not null && probes.TryGetValue(key, out var probe) &&
                    probe.Status != RepositoryProbeStatus.Alive)
                    continue;

                candidates.Add(new()
                {
                    URL = snapshot.URL,
                    PluginCount = snapshot.Plugins.Count,
                    Reason = RepositoryCleanupReason.Unused,
                    Selected = false
                });
                candidateURLs.Add(key);
            }
        }

        if (probes is not null)
        {
            foreach (var state in states)
            {
                var key = DalamudRepositoryCatalog.NormalizeURL(state.URL);
                if (state.IsProtected || key.Length == 0 || candidateURLs.Contains(key) ||
                    !probes.TryGetValue(key, out var probe) || probe.Status == RepositoryProbeStatus.Alive)
                    continue;

                var reason = probe.Status switch
                {
                    RepositoryProbeStatus.Dead => RepositoryCleanupReason.Dead,
                    RepositoryProbeStatus.Inaccessible => RepositoryCleanupReason.Inaccessible,
                    _ => RepositoryCleanupReason.Unreachable
                };
                candidates.Add(new()
                {
                    URL = state.URL,
                    PluginCount = loadedByURL.TryGetValue(key, out var loaded) ? loaded.Plugins.Count : null,
                    Reason = reason,
                    HTTPStatus = probe.HTTPStatus,
                    Selected = reason == RepositoryCleanupReason.Dead
                });
                candidateURLs.Add(key);
            }
        }

        candidates.Sort(static (left, right) => string.Compare(left.URL, right.URL, StringComparison.OrdinalIgnoreCase));
        return new()
        {
            LoadedCount = snapshots.Count,
            Candidates = candidates
        };
    }

    private static IReadOnlyList<RepositoryPluginSnapshot> PreparePlugins(IReadOnlyList<RepositoryPluginSnapshot> plugins) =>
        plugins
            .GroupBy(static plugin => plugin.InternalName, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(static plugin => plugin.Version ?? new Version())
                .ThenByDescending(static plugin => plugin.InstallURL.Length)
                .First())
            .ToArray();

    private static bool CanBeCovered(
        RepositorySnapshot candidate,
        IReadOnlyDictionary<string, RepositorySnapshot> active)
    {
        foreach (var plugin in candidate.Plugins)
        {
            var covered = active.Values
                .Where(repository => !repository.URL.Equals(candidate.URL, StringComparison.OrdinalIgnoreCase))
                .SelectMany(static repository => repository.Plugins)
                .Any(other => other.InternalName.Equals(plugin.InternalName, StringComparison.OrdinalIgnoreCase) &&
                              Covers(plugin, other));
            if (!covered)
                return false;
        }

        return true;
    }

    private static bool Covers(RepositoryPluginSnapshot source, RepositoryPluginSnapshot replacement)
    {
        if (source.Version is { } sourceVersion && replacement.Version is { } replacementVersion)
        {
            return replacementVersion > sourceVersion ||
                   replacementVersion == sourceVersion && SamePackage(source, replacement);
        }

        return source.Version is null &&
               source.VersionText.Equals(replacement.VersionText, StringComparison.OrdinalIgnoreCase) &&
               SamePackage(source, replacement);
    }

    private static bool SamePackage(RepositoryPluginSnapshot left, RepositoryPluginSnapshot right) =>
        !string.IsNullOrWhiteSpace(left.InstallURL) &&
        left.InstallURL.Equals(right.InstallURL, StringComparison.Ordinal) &&
        left.UpdateURL.Equals(right.UpdateURL, StringComparison.Ordinal);

    private static double DirectSourceRatio(RepositorySnapshot repository)
    {
        if (repository.Plugins.Count == 0)
            return 0;

        var repositoryKey = SourceKey(repository.URL);
        var matches = repository.Plugins.Count(plugin =>
            SourceKey(plugin.RepositoryURL).Equals(repositoryKey, StringComparison.OrdinalIgnoreCase) ||
            SourceKey(plugin.InstallURL).Equals(repositoryKey, StringComparison.OrdinalIgnoreCase));
        return matches / (double)repository.Plugins.Count;
    }

    private static string SourceKey(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return string.Empty;

        if ((uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segments.Length >= 2 ? $"{segments[0]}/{segments[1]}".ToLowerInvariant() : uri.Host.ToLowerInvariant();
        }

        return uri.Host.ToLowerInvariant();
    }

    private static void SelfCheck()
    {
        RepositoryState[] states =
        [
            new() { URL = "https://a.example/old", IsEnabled = true },
            new() { URL = "https://b.example/new", IsEnabled = true }
        ];
        LoadedRepositorySnapshot[] repositories =
        [
            new("https://a.example/old", true,
                [new("Demo", new(1, 0), "1.0", "https://a.example/old.zip", "https://a.example/old.zip", string.Empty)]),
            new("https://b.example/new", true,
                [new("Demo", new(2, 0), "2.0", "https://b.example/new.zip", "https://b.example/new.zip", string.Empty)])
        ];

        var analysis = Analyze(states, repositories, []);
        Debug.Assert(analysis.Candidates is [{ URL: "https://a.example/old" }]);

        analysis = Analyze(states, repositories,
            [new("Demo", "https://a.example/old")]);
        Debug.Assert(analysis.Candidates.Count == 0);

        repositories[1] = new("https://b.example/new", true,
            [new("Demo", new(1, 0), "1.0", "https://a.example/old.zip", "https://a.example/old.zip", string.Empty)]);
        analysis = Analyze(states, repositories, []);
        Debug.Assert(analysis.Candidates.Count == 1);

        analysis = Analyze(
            [new() { URL = "https://dead.example/repo", IsEnabled = true }],
            [],
            [],
            false,
            new Dictionary<string, RepositoryProbeResult>
            {
                ["https://dead.example/repo"] = new(RepositoryProbeStatus.Dead, 404)
            });
        Debug.Assert(analysis.Candidates is [{ Reason: RepositoryCleanupReason.Dead, HTTPStatus: 404, Selected: true }]);

        analysis = Analyze(
            [new() { URL = "https://dead.example/repo", IsEnabled = true }],
            [],
            [],
            false,
            new Dictionary<string, RepositoryProbeResult>
            {
                ["https://dead.example/repo"] = new(RepositoryProbeStatus.Unreachable, 0)
            });
        Debug.Assert(analysis.Candidates is [{ Reason: RepositoryCleanupReason.Unreachable, Selected: false }]);

        analysis = Analyze(
            [new() { URL = "https://dead.example/repo", IsEnabled = true }],
            [
                new("https://dead.example/repo", true,
                    [new("Demo", new(1, 0), "1.0", "https://dead.example/repo/plugin.zip",
                        "https://dead.example/repo/plugin.zip", string.Empty)])
            ],
            [],
            true,
            new Dictionary<string, RepositoryProbeResult>
            {
                ["https://dead.example/repo"] = new(RepositoryProbeStatus.Dead, 404)
            });
        Debug.Assert(analysis.Candidates is [{ Reason: RepositoryCleanupReason.Dead, Selected: true }]);

        analysis = Analyze(
            [new() { URL = "https://dead.example/repo", IsEnabled = true, IsProtected = true }],
            [],
            [],
            false,
            new Dictionary<string, RepositoryProbeResult>
            {
                ["https://dead.example/repo"] = new(RepositoryProbeStatus.Dead, 404)
            });
        Debug.Assert(analysis.Candidates.Count == 0);
    }

    private sealed record RepositorySnapshot(string URL, IReadOnlyList<RepositoryPluginSnapshot> Plugins);
}
