using Microsoft.Extensions.Time.Testing;
using EgTtm.DataCache.Testing;
using EgTtm.DataCache.Data;

namespace EgTtm.DataCache.Tests;

public class ShortTermCacheTests
{
    private readonly FakeTimeProvider _clock = new(Samples.Now);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Value_is_reused_until_the_ttl_has_passed()
    {
        var cache = new ShortTermCache(_clock);
        var fetches = 0;
        Task<int> Fetch(CancellationToken _) => Task.FromResult(++fetches);

        var first = await cache.GetOrAddAsync("k", TimeSpan.FromSeconds(60), Fetch, Ct);
        _clock.Advance(TimeSpan.FromSeconds(59));
        var second = await cache.GetOrAddAsync("k", TimeSpan.FromSeconds(60), Fetch, Ct);
        _clock.Advance(TimeSpan.FromSeconds(1));
        var third = await cache.GetOrAddAsync("k", TimeSpan.FromSeconds(60), Fetch, Ct);

        Assert.Equal((1, Samples.Now, false), first);
        Assert.Equal((1, Samples.Now, true), second);
        Assert.Equal(2, third.Value);
        Assert.False(third.Reused);
    }

    [Fact]
    public async Task Concurrent_requests_share_one_fetch()
    {
        var cache = new ShortTermCache(_clock);
        var release = new TaskCompletionSource<string>();
        var fetches = 0;

        var calls = Enumerable.Range(0, 5)
            .Select(_ => cache.GetOrAddAsync("k", TimeSpan.FromSeconds(60), _ => { Interlocked.Increment(ref fetches); return release.Task; }, Ct))
            .ToList();
        release.SetResult("value");
        var results = await Task.WhenAll(calls);

        Assert.Equal(1, fetches);
        Assert.All(results, r => Assert.Equal("value", r.Value));
        Assert.Equal(4, results.Count(r => r.Reused));
    }

    [Fact]
    public async Task Failures_are_not_cached()
    {
        var cache = new ShortTermCache(_clock);
        var attempt = 0;
        Task<string> Fetch(CancellationToken _) =>
            ++attempt == 1 ? Task.FromException<string>(new InvalidOperationException("boom")) : Task.FromResult("ok");

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), Fetch, Ct));
        var result = await cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), Fetch, Ct);

        Assert.Equal("ok", result.Value);
        Assert.Equal(2, attempt);
    }

    [Fact]
    public async Task Zero_ttl_always_fetches()
    {
        var cache = new ShortTermCache(_clock);
        var fetches = 0;

        await cache.GetOrAddAsync("k", TimeSpan.Zero, _ => Task.FromResult(++fetches), Ct);
        await cache.GetOrAddAsync("k", TimeSpan.Zero, _ => Task.FromResult(++fetches), Ct);

        Assert.Equal(2, fetches);
    }

    [Fact]
    public async Task Clear_forgets_everything()
    {
        var cache = new ShortTermCache(_clock);
        var fetches = 0;

        await cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), _ => Task.FromResult(++fetches), Ct);
        cache.Clear();
        await cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), _ => Task.FromResult(++fetches), Ct);

        Assert.Equal(2, fetches);
    }

    [Fact]
    public async Task A_caller_giving_up_does_not_cancel_the_shared_fetch()
    {
        var cache = new ShortTermCache(_clock);
        var release = new TaskCompletionSource<string>();
        using var leaving = new CancellationTokenSource();

        var first = cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), _ => release.Task, leaving.Token);
        var second = cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), _ => release.Task, Ct);
        await leaving.CancelAsync();
        release.SetResult("value");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal("value", (await second).Value);
    }
}
