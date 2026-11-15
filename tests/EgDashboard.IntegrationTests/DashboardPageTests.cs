using System.Net;

namespace EgDashboard.IntegrationTests;

/// <summary>The pages as a browser gets them (prerendered HTML), through the whole chain to the fake OctoMesh.</summary>
public sealed class DashboardPageTests : IClassFixture<FakeOctoMeshFactory>
{
    private readonly FakeOctoMeshFactory _app;

    public DashboardPageTests(FakeOctoMeshFactory app) => _app = app;

    private async Task<string> Get(string path)
    {
        var response = await _app.CreateClient().GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Overview_shows_the_day_totals()
    {
        var html = await Get("/?from=2026-11-02&to=2026-11-02");

        Assert.Contains("497.9 kWh", html);
        Assert.Contains("24.7 %", html);
        Assert.Contains("<svg", html);
    }

    [Fact]
    public async Task Day_profile_has_96_rows_for_a_normal_day()
    {
        var html = await Get("/day?date=2026-11-02");

        Assert.Contains("Quarter-hour energy on Mon 2026-11-02", html);
        Assert.Equal(96, System.Text.RegularExpressions.Regex.Matches(html, @"<td>\d\d:\d\d(–|&#x2013;)\d\d:\d\d</td>").Count);
    }

    [Fact]
    public async Task Metering_points_lists_master_data()
    {
        var html = await Get("/metering-points");

        Assert.Contains("AT0099990000001021000000000000023", html);
        Assert.Contains("PV-Anlage 002", html);
        Assert.Contains("30 kWp", html);
    }

    [Fact]
    public async Task Metering_point_detail_shows_gaps()
    {
        var html = await Get("/metering-points/c1?date=2026-11-02");

        Assert.Contains("Haushalt 023", html);
        Assert.Contains("95 quarter hours", html); // one value delivered, 95 missing
    }

    [Fact]
    public async Task Quality_page_reports_a_complete_day()
    {
        var html = await Get("/quality?from=2026-11-02&to=2026-11-02");

        Assert.Contains("Complete", html);
        Assert.Contains("480", html); // 5 anchors × 96
    }

    [Fact]
    public async Task Status_page_shows_settings_but_never_the_secret()
    {
        var html = await Get("/status");

        Assert.Contains("eg-ttm-api", html);
        Assert.DoesNotContain(DashboardFactory.FakeSecret, html);
    }
}
