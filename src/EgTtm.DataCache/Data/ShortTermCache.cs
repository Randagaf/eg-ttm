using EgDashboard.Core;
using System.Collections.Concurrent;

namespace EgTtm.DataCache.Data;

/// <summary>
/// Small in-memory cache with a time-to-live. Concurrent requests for the same key share one
/// fetch (Blazor renders a page twice when prerendering). Failed fetches are not kept.
/// </summary>
public sealed class ShortTermCache([FromKeyedServices(DataCacheServiceCollectionExtensions.ClockKey)] TimeProvider time)
{
    private sealed record Entry(Task<(object Value, DateTimeOffset CreatedAt)> Fetch, DateTimeOffset Created, TimeSpan Ttl);

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    /// <summary>The cached or freshly fetched value; <c>Reused</c> is true when no new fetch was started.</summary>
    public async Task<(T Value, DateTimeOffset CreatedAt, bool Reused)> GetOrAddAsync<T>(
        string key, TimeSpan ttl, Func<CancellationToken, Task<T>> fetch, CancellationToken cancellationToken)
        where T : notnull
    {
        var now = time.GetUtcNow();
        var started = false;
        var entry = _entries.AddOrUpdate(
            key,
            _ => Start(),
            (_, existing) => existing.Fetch.IsFaulted || existing.Fetch.IsCanceled || now - existing.Created >= existing.Ttl ? Start() : existing);

        try
        {
            var (value, createdAt) = await entry.Fetch.WaitAsync(cancellationToken).ConfigureAwait(false);
            return ((T)value, createdAt, !started);
        }
        catch
        {
            _entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
            throw;
        }

        Entry Start()
        {
            started = true;
            // The shared fetch must not be cancelled by the first caller leaving.
            return new Entry(RunAsync(), now, ttl);
        }

        async Task<(object, DateTimeOffset)> RunAsync() =>
            (await fetch(CancellationToken.None).ConfigureAwait(false), time.GetUtcNow());
    }

    public void Clear() => _entries.Clear();
}
