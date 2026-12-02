using Bunit;
using EgDashboard.Core;
using EgDashboard.OctoMesh;
using EgDashboard.Web.Components.Pages;
using EgDashboard.Web.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EgDashboard.Web.Tests.Components;

/// <summary>The pages rendered with bUnit against the read-through service and a fake data source.</summary>
public sealed class PageTests : BunitContext
{
    private readonly ServiceHarness _h = new();

    public PageTests()
    {
        Services.AddSingleton(_h.Service());
        Services.AddSingleton(_h.Status);
        Services.AddSingleton(Options.Create(new OctoMeshOptions { Tenant = "eg-ttm", ClientId = "eg-ttm-api", ClientSecret = "never-shown" }));
        Services.AddSingleton(Options.Create(_h.Options));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _h.Dispose();
    }

    private IRenderedComponent<T> Page<T>(string url) where T : IComponent
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(url);
        return Render<T>();
    }

    [Fact]
    public void Overview_shows_key_figures_chart_and_origin()
    {
        var cut = Page<Overview>("/?from=2026-11-01&to=2026-11-02");

        cut.WaitForAssertion(() => Assert.Contains("995.7 kWh", cut.Find(".tiles").TextContent)); // 2 × 497.87
        Assert.Contains("24.7 %", cut.Find(".tiles").TextContent);
        Assert.Contains("Demand (deficit)", cut.Markup);
        Assert.Equal(3, cut.FindAll("path.line").Count);
        Assert.Contains("from OctoMesh", cut.Find(".origin").TextContent);
    }

    [Fact]
    public void Overview_flags_days_without_allocation_and_leaves_them_out_of_the_ratios()
    {
        _h.Source.IsAllocated = day => day != new DateOnly(2026, 11, 2);

        var cut = Page<Overview>("/?from=2026-11-01&to=2026-11-02");

        cut.WaitForAssertion(() => Assert.Contains("1 of 2 days without D+1 allocation", cut.Markup));
        Assert.Contains("1 allocated days", cut.Markup);
        Assert.Contains("no data", cut.Find(".table-view").TextContent); // covered is a gap on that day
    }

    [Fact]
    public void Overview_lists_days_that_failed_and_still_shows_the_rest()
    {
        _h.Source.FailWith = (_, day) => day == new DateOnly(2026, 11, 2)
            ? new OctoMeshException(OctoMeshErrorKind.Unreachable, "OctoMesh assets.machasing.com not reachable.")
            : null;

        var cut = Page<Overview>("/?from=2026-11-01&to=2026-11-02");

        cut.WaitForAssertion(() => Assert.Contains("1 of 2 days could not be loaded", cut.Markup));
        Assert.Contains("2026-11-02", cut.Find(".banner.warning").TextContent);
        Assert.Contains("497.9 kWh", cut.Find(".tiles").TextContent);
    }

    [Fact]
    public void Overview_refuses_a_too_long_range_with_a_message()
    {
        var cut = Page<Overview>("/?from=2026-01-01&to=2026-11-14");

        cut.WaitForAssertion(() => Assert.Contains("At most 92 days", cut.Find(".banner").TextContent));
    }

    [Fact]
    public void Overview_defaults_to_the_last_30_frozen_days()
    {
        var cut = Page<Overview>("/");

        cut.WaitForAssertion(() => Assert.Equal(30, cut.FindAll(".table-view tbody tr").Count));
        Assert.Contains("Sat 2026-11-14", cut.Find(".table-view tbody").TextContent);
    }

    [Fact]
    public void Day_profile_shows_the_day_and_marks_an_open_day()
    {
        var cut = Page<DayProfilePage>("/day?date=2026-11-15");

        cut.WaitForAssertion(() => Assert.Contains("is not frozen yet", cut.Markup));
        Assert.Equal(96, cut.FindAll(".table-view tbody tr").Count);
        Assert.Contains("Live from OctoMesh", cut.Find(".origin").TextContent);
    }

    [Fact]
    public void Day_profile_shows_a_readable_error_when_octomesh_fails()
    {
        _h.Source.FailWith = (_, _) => new OctoMeshException(OctoMeshErrorKind.Authentication, "Token request rejected: HTTP 400 (invalid_client).");

        var cut = Page<DayProfilePage>("/day?date=2026-11-02");

        cut.WaitForAssertion(() => Assert.Contains("invalid_client", cut.Find(".banner").TextContent));
        Assert.Contains("check client id and secret", cut.Find(".banner").TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(cut.FindAll("svg"));
    }

    [Fact]
    public void Metering_points_can_be_filtered_by_type_and_search()
    {
        var cut = Page<MeteringPoints>("/metering-points");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tbody tr").Count));

        cut.Find("select").Change("Producer");
        Assert.Single(cut.FindAll("tbody tr"));
        Assert.Contains("PV p1", cut.Find("tbody").TextContent);

        cut.Find("select").Change("");
        cut.Find("input[type=search]").Input("haushalt");
        Assert.Single(cut.FindAll("tbody tr"));
        Assert.Contains("Haushalt c1", cut.Find("tbody").TextContent);
    }

    [Fact]
    public void Metering_point_detail_shows_registers_and_gaps()
    {
        _h.Source.Gaps = 4;

        Services.GetRequiredService<NavigationManager>().NavigateTo("/metering-points/c1?date=2026-11-02");
        var cut = Render<MeteringPointDetail>(p => p.Add(c => c.RtId, "c1"));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("table.data tbody tr").Count - cut.FindAll(".table-view tbody tr").Count));
        Assert.Contains("4 quarter hours", cut.Markup);
        Assert.Contains("Consumption", cut.Markup);
    }

    [Fact]
    public void Unknown_metering_point_says_so()
    {
        var cut = Render<MeteringPointDetail>(p => p.Add(c => c.RtId, "nope"));

        cut.WaitForAssertion(() => Assert.Contains("Unknown metering point", cut.Markup));
    }

    [Fact]
    public void Quality_page_shows_a_badge_per_day()
    {
        _h.Source.Points.RemoveAll(p => p.Kind == MeteringPointKind.Producer); // counts in the samples cover the consumer
        _h.Source.IsAllocated = day => day != new DateOnly(2026, 11, 2);

        var cut = Page<Quality>("/quality?from=2026-11-01&to=2026-11-02");

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tbody tr").Count));
        Assert.Contains("Gaps", cut.FindAll("tbody tr")[0].TextContent);     // 02.11. first (newest), no allocation
        Assert.Contains("Complete", cut.FindAll("tbody tr")[1].TextContent);
    }

    [Fact]
    public void Quality_page_checks_the_allocation_of_every_frozen_day()
    {
        _h.Source.CoveredOffset = day => day == new DateOnly(2026, 11, 2) ? 5m : 0m;

        var cut = Page<Quality>("/quality?from=2026-11-01&to=2026-11-02");

        cut.WaitForAssertion(() => Assert.Contains("Δ 5.000 kWh", cut.FindAll("tbody tr")[0].TextContent));
        Assert.Contains("Consistent", cut.FindAll("tbody tr")[1].TextContent);
        Assert.Contains("day?date=2026-11-02#allocation-check", cut.FindAll("tbody tr")[0].InnerHtml);
        Assert.Contains("Inconsistent allocation", cut.Find(".tiles").TextContent);
    }

    [Fact]
    public void Day_profile_shows_inconsistent_quarter_hours_and_a_report_text_without_secrets()
    {
        _h.Source.CoveredOffset = _ => 5m;

        var cut = Page<DayProfilePage>("/day?date=2026-11-02");

        cut.WaitForAssertion(() => Assert.Contains("Inconsistent D+1 allocation", cut.Markup));
        var report = cut.Find("pre.report").TextContent;
        Assert.Contains("tenant eg-ttm, day 2026-11-02", report);
        Assert.Contains("- 00:00:", report); // the first quarter hour, Vienna time
        Assert.DoesNotContain("never-shown", cut.Markup);
    }

    [Fact]
    public void Day_profile_confirms_a_consistent_allocation_and_skips_open_days()
    {
        var frozen = Page<DayProfilePage>("/day?date=2026-11-02");
        frozen.WaitForAssertion(() => Assert.Contains("within the rounding tolerance", frozen.Find("#allocation-check").TextContent));
        Assert.Empty(frozen.FindAll("pre.report"));

        var open = Page<DayProfilePage>("/day?date=2026-11-15");
        open.WaitForAssertion(() => Assert.Contains("is not frozen yet", open.Markup));
        Assert.Empty(open.FindAll("#allocation-check"));
    }

    [Fact]
    public async Task Status_page_clears_the_cache_after_confirmation_and_never_shows_the_secret()
    {
        await _h.Service().GetDailyBalanceAsync(Samples.FrozenDay, Xunit.TestContext.Current.CancellationToken);

        var cut = Render<Status>();
        cut.WaitForAssertion(() => Assert.Contains("1 entries", cut.Markup));
        Assert.DoesNotContain("never-shown", cut.Markup);
        Assert.Contains("eg-ttm-api", cut.Markup);

        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Clear cache")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Yes, clear")).Click();

        cut.WaitForAssertion(() => Assert.Contains("1 entries removed", cut.Markup));
        Assert.Contains("0 entries", cut.Markup);
    }
}
