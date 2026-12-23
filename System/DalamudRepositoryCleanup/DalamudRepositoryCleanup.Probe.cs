using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace OmniToolbox.TreePublic;

internal enum RepositoryProbeStatus
{
    Alive,
    Dead,
    Inaccessible,
    Unreachable
}

internal sealed record RepositoryProbeResult(RepositoryProbeStatus Status, int HTTPStatus);

internal static class RepositoryCleanupProbe
{
    private const int Concurrency = 6;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(12);

    public static async Task<IReadOnlyDictionary<string, RepositoryProbeResult>> ProbeAsync(
        IReadOnlyList<string> urls,
        CancellationToken cancellationToken)
    {
        var targets = urls
            .Select(static url => (URL: url, Key: DalamudRepositoryCatalog.NormalizeURL(url)))
            .Where(static target => target.Key.Length > 0)
            .GroupBy(static target => target.Key, StringComparer.OrdinalIgnoreCase)
            .Select(static group => (group.Key, group.First().URL))
            .ToArray();
        if (targets.Length == 0)
            return new Dictionary<string, RepositoryProbeResult>(StringComparer.OrdinalIgnoreCase);

        using var handler = new SocketsHttpHandler();
        handler.AutomaticDecompression = DecompressionMethods.All;
        handler.ConnectTimeout = TimeSpan.FromSeconds(10);
        handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5);
        handler.MaxConnectionsPerServer = Concurrency;
        using var client = new HttpClient(handler);
        client.Timeout = Timeout.InfiniteTimeSpan;
        using var gate = new SemaphoreSlim(Concurrency, Concurrency);
        var results = new ConcurrentDictionary<string, RepositoryProbeResult>(StringComparer.OrdinalIgnoreCase);
        var tasks = targets.Select(async target =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                results[target.Key] = await ProbeOneAsync(client, target.URL, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    private static async Task<RepositoryProbeResult> ProbeOneAsync(
        HttpClient client,
        string url,
        CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = BuildChannels(url).Select(channel => FetchAsync(client, channel, linked.Token, cancellationToken)).ToList();
        var failures = new List<ProbeAttempt>(tasks.Count);
        while (tasks.Count > 0)
        {
            var finished = await Task.WhenAny(tasks).ConfigureAwait(false);
            tasks.Remove(finished);
            ProbeAttempt attempt;
            try
            {
                attempt = await finished.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                continue;
            }

            if (attempt.Success)
            {
                linked.Cancel();
                return new(RepositoryProbeStatus.Alive, attempt.Status);
            }

            failures.Add(attempt);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var dead = failures.FirstOrDefault(static failure => failure.Status is 404 or 410);
        if (dead is not null)
            return new(RepositoryProbeStatus.Dead, dead.Status);

        var blocked = failures.FirstOrDefault(static failure => failure.Status is 401 or 403 or 429);
        if (blocked is not null)
            return new(RepositoryProbeStatus.Inaccessible, blocked.Status);

        var failed = failures.FirstOrDefault(static failure => failure.Status > 0);
        return new(RepositoryProbeStatus.Unreachable, failed?.Status ?? 0);
    }

    private static async Task<ProbeAttempt> FetchAsync(
        HttpClient client,
        string url,
        CancellationToken channelToken,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(channelToken);
            timeout.CancelAfter(RequestTimeout);
            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            return new((int)response.StatusCode, response.IsSuccessStatusCode);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw;
            return new(0, false);
        }
        catch (Exception)
        {
            return new(0, false);
        }
    }

    private static IEnumerable<string> BuildChannels(string url)
    {
        yield return url;

        if (url.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
        {
            yield return "https://gh.atmoomen.top/" + url["https://".Length..];
            yield return "https://gh-proxy.org/" + url;
        }
        else if (url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            yield return "https://gh-proxy.org/" + url;
        }
    }

    private sealed record ProbeAttempt(int Status, bool Success);
}
