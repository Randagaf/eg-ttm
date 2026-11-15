using EgDashboard.OctoMesh;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EgDashboard.IntegrationTests.Live;

/// <summary>
/// Read-only smoke tests against the real tenant eg-ttm. Opt-in: they run only with the environment
/// variable EG_LIVE_TESTS=1 and a client secret in user-secrets (or OctoMesh__ClientSecret).
/// They use the app's real configuration (Development environment).
/// </summary>
[Trait("Category", "Live")]
public sealed class OctoMeshLiveTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory = new();

    public void Dispose() => _factory.Dispose();

    private IGraphQlClient Client()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EG_LIVE_TESTS") == "1",
            "Live test against OctoMesh: set EG_LIVE_TESTS=1 to run it.");

        var secret = new ConfigurationBuilder()
            .AddUserSecrets(typeof(Program).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build()["OctoMesh:ClientSecret"];
        Assert.SkipWhen(string.IsNullOrEmpty(secret), "No client secret configured (dotnet user-secrets, see README).");

        return _factory.Services.GetRequiredService<IGraphQlClient>();
    }

    [Fact]
    public async Task Token_and_master_data_query_work()
    {
        var data = await Client().QueryAsync("live-consumers",
            "query { runtime { energyCommunityConsumer(first: 1) { totalCount } energyCommunityProducer(first: 1) { totalCount } } }",
            null, TestContext.Current.CancellationToken);

        var runtime = data.GetProperty("runtime");
        Assert.True(runtime.GetProperty("energyCommunityConsumer").GetProperty("totalCount").GetInt32() > 0);
        Assert.True(runtime.GetProperty("energyCommunityProducer").GetProperty("totalCount").GetInt32() > 0);
    }

    [Fact]
    public async Task Quarter_hour_archive_is_the_base_archive()
    {
        var data = await Client().QueryAsync("live-coverage",
            """query { streamData { coverageFor(rtId: "ec0000000000000000000a01") { archiveRtId rtWellKnownName isBase bucketSizeMs } } }""",
            null, TestContext.Current.CancellationToken);

        var archives = data.GetProperty("streamData").GetProperty("coverageFor").EnumerateArray().ToList();
        var quarterHour = Assert.Single(archives, a => a.GetProperty("archiveRtId").GetString() == "ec0000000000000000000a01");
        Assert.True(quarterHour.GetProperty("isBase").GetBoolean());
        Assert.Equal(900_000, quarterHour.GetProperty("bucketSizeMs").GetInt64());
        Assert.Contains(archives, a => a.GetProperty("rtWellKnownName").GetString() == "energy-measurements-daily");
    }

    [Fact]
    public async Task Mutations_are_refused_locally_even_with_a_write_role()
    {
        var ex = await Assert.ThrowsAsync<OctoMeshException>(() => Client().QueryAsync("live-mutation",
            "mutation { __typename }", null, TestContext.Current.CancellationToken));

        Assert.Equal(OctoMeshErrorKind.Rejected, ex.Kind);
    }
}
