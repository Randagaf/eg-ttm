using EgDashboard.Core;
using EgDashboard.OctoMesh;
using EgDashboard.Web.Data;
using Microsoft.Extensions.DependencyInjection;

namespace EgDashboard.IntegrationTests;

/// <summary>The whole chain (service → OctoMesh client → HTTP → fake OctoMesh → SQLite cache) in the real app.</summary>
public sealed class ReadThroughTests : IDisposable
{
    private static readonly DateOnly FrozenDay = new(2026, 11, 2);
    private static readonly DateOnly Today = new(2026, 11, 15);

    private readonly FakeOctoMeshFactory _app = new();

    public void Dispose() => _app.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A fresh scope per call, like a new page view.</summary>
    private async Task<T> InScope<T>(Func<EnergyDataService, Task<T>> action)
    {
        using var scope = _app.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<EnergyDataService>());
    }

    [Fact]
    public async Task Second_request_for_a_frozen_day_does_not_call_octomesh()
    {
        var first = await InScope(s => s.GetDailyBalanceAsync(FrozenDay, Ct));
        _app.Services.GetRequiredService<ShortTermCache>().Clear();
        var second = await InScope(s => s.GetDailyBalanceAsync(FrozenDay, Ct));

        Assert.Equal(DataOrigin.Live, first.Origin);
        Assert.Equal(DataOrigin.Cache, second.Origin);
        Assert.Equal(1, _app.OctoMesh.Requests("DaySums"));
        Assert.Equal(497.873857m, second.Value.Consumption);
        Assert.Equal(450.396546m, second.Value.Production);
        Assert.True(File.Exists(Path.Combine(_app.TempRoot, "cache.db")));
    }

    [Fact]
    public async Task Requests_for_an_open_day_go_to_octomesh_again_after_the_short_cache()
    {
        await InScope(s => s.GetDailyBalanceAsync(Today, Ct));
        _app.Clock.Advance(TimeSpan.FromSeconds(61));
        await InScope(s => s.GetDailyBalanceAsync(Today, Ct));

        Assert.Equal(2, _app.OctoMesh.Requests("DaySums"));
    }

    [Fact]
    public async Task Frozen_day_without_allocation_is_not_cached()
    {
        _app.OctoMesh.AnswerDaySums(allocated: false);

        await InScope(s => s.GetDailyBalanceAsync(FrozenDay, Ct));
        _app.Services.GetRequiredService<ShortTermCache>().Clear();
        var again = await InScope(s => s.GetDailyBalanceAsync(FrozenDay, Ct));

        Assert.Equal(DataOrigin.Live, again.Origin);
        Assert.False(again.Value.IsAllocated);
        Assert.Equal(2, _app.OctoMesh.Requests("DaySums"));
    }

    [Fact]
    public async Task One_token_is_used_for_all_requests_and_sent_as_bearer()
    {
        await InScope(s => s.GetMeteringPointsAsync(Ct));
        await InScope(s => s.GetDailyBalanceAsync(Today, Ct));

        Assert.Equal(1, _app.OctoMesh.TokenRequests);
        Assert.All(_app.OctoMesh.Authorizations, a => Assert.Equal($"Bearer {FakeOctoMesh.Token}", a));
    }

    [Fact]
    public async Task Master_data_and_quality_come_through_the_whole_chain()
    {
        var points = await InScope(s => s.GetMeteringPointsAsync(Ct));

        Assert.Equal(2, points.Value.Count);
        Assert.Equal("20023", points.Value.Single(p => p.Kind == MeteringPointKind.Consumer).CustomerNumber);
        Assert.Equal(5, points.Value.Sum(p => p.Anchors.Count));
    }

    [Fact]
    public async Task Graphql_error_reaches_the_caller_and_the_status()
    {
        _app.OctoMesh.FailDaySums();

        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => InScope(s => s.GetDailyBalanceAsync(Today, Ct)));

        Assert.Equal(OctoMeshErrorKind.GraphQl, ex.Kind);
        Assert.Equal("ASSET1004", ex.ErrorCode);
        var status = _app.Services.GetRequiredService<OctoMeshStatus>();
        Assert.False(status.Reachable);
        Assert.Equal(OctoMeshErrorKind.GraphQl, status.LastFailure?.ErrorKind);
    }

    [Fact]
    public async Task Cached_frozen_days_stay_available_when_the_identity_service_is_down()
    {
        await InScope(s => s.GetDailyBalanceAsync(FrozenDay, Ct));
        _app.Services.GetRequiredService<ShortTermCache>().Clear();
        _app.Services.GetRequiredService<IAccessTokenProvider>().Invalidate();
        _app.OctoMesh.FailTokens();

        var cached = await InScope(s => s.GetDailyBalanceAsync(FrozenDay, Ct));
        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => InScope(s => s.GetDailyBalanceAsync(Today, Ct)));

        Assert.Equal(DataOrigin.Cache, cached.Origin);
        Assert.Equal(OctoMeshErrorKind.Unreachable, ex.Kind); // identity answered 503
    }
}
