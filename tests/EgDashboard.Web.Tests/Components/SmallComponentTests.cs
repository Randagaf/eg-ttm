using Bunit;
using EgDashboard.Core;
using EgDashboard.Web.Components;
using EgDashboard.Web.Components.Shared;
using EgDashboard.Web.Data;
using EgTtm.DataCache.Testing;

namespace EgDashboard.Web.Tests.Components;

public class SmallComponentTests : BunitContext
{
    private static readonly DateOnly Latest = new(2026, 11, 14);

    [Fact]
    public void Stat_tile_shows_label_value_and_note()
    {
        var cut = Render<StatTile>(p => p.Add(c => c.Label, "Consumption").Add(c => c.Value, "497.9 kWh").Add(c => c.Note, "1 day"));

        Assert.Equal("Consumption", cut.Find(".tile-label").TextContent);
        Assert.Equal("497.9 kWh", cut.Find(".tile-value").TextContent);
        Assert.Equal("1 day", cut.Find(".tile-note").TextContent);
    }

    [Theory]
    [InlineData(DayQualityLevel.Complete, "good", "✓", "Complete")]
    [InlineData(DayQualityLevel.Estimated, "warning", "!", "Estimated values")]
    [InlineData(DayQualityLevel.Gaps, "serious", "▲", "Gaps")]
    [InlineData(DayQualityLevel.NoData, "critical", "✕", "No data")]
    public void Status_badge_carries_icon_and_label_not_only_color(DayQualityLevel level, string css, string icon, string label)
    {
        var (status, text) = StatusBadge.For(level);
        var cut = Render<StatusBadge>(p => p.Add(c => c.Status, status).Add(c => c.Label, text));

        Assert.Contains(css, cut.Find(".badge").ClassName);
        Assert.Equal(icon, cut.Find(".badge-icon").TextContent);
        Assert.Contains(label, cut.Find(".badge").TextContent);
    }

    [Fact]
    public void Error_banner_shows_message_and_hint_but_no_stack_trace()
    {
        var error = new DataUnavailableException(DataProblem.OctoMeshUnreachable, "OctoMesh assets.machasing.com not reachable.", "req-1", new HttpRequestException("socket"));

        var cut = Render<ErrorBanner>(p => p.Add(c => c.Error, error));

        Assert.Contains("not reachable", cut.Markup);
        Assert.Contains("FH VPN", cut.Markup);
        Assert.DoesNotContain("socket", cut.Markup);
        Assert.Equal("alert", cut.Find(".banner").GetAttribute("role"));
    }

    [Fact]
    public void Error_banner_renders_nothing_without_an_error()
    {
        Assert.Empty(Render<ErrorBanner>().Markup.Trim());
    }

    [Fact]
    public void Date_filter_presets_end_at_the_latest_frozen_day()
    {
        (DateOnly, DateOnly)? chosen = null;
        var cut = Render<DateRangeFilter>(p => p
            .Add(c => c.First, Latest.AddDays(-29)).Add(c => c.Last, Latest).Add(c => c.Latest, Latest)
            .Add(c => c.OnChange, range => chosen = range));

        Assert.Contains("selected", cut.FindAll("button")[1].ClassName); // "Last 30 days" is the current range
        cut.FindAll("button")[0].Click();

        Assert.Equal((Latest.AddDays(-6), Latest), chosen);
    }

    [Fact]
    public void Date_filter_rejects_reversed_and_too_long_ranges()
    {
        var calls = 0;
        var cut = Render<DateRangeFilter>(p => p
            .Add(c => c.First, Latest.AddDays(-6)).Add(c => c.Last, Latest).Add(c => c.Latest, Latest).Add(c => c.MaxDays, 10)
            .Add(c => c.OnChange, _ => calls++));

        var inputs = cut.FindAll("input[type=date]");
        inputs[0].Change("2026-11-14");
        cut.FindAll("input[type=date]")[1].Change("2026-11-01");
        cut.Find("button:not(.preset-group button)").Click();
        Assert.Contains("must not be after", cut.Markup);

        cut.FindAll("input[type=date]")[0].Change("2026-10-01");
        cut.FindAll("input[type=date]")[1].Change("2026-11-14");
        cut.Find("button:not(.preset-group button)").Click();
        Assert.Contains("At most 10 days", cut.Markup);
        Assert.Equal(0, calls);

        cut.FindAll("input[type=date]")[0].Change("2026-11-10");
        cut.Find("button:not(.preset-group button)").Click();
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Formatting_is_invariant_and_readable()
    {
        Assert.Equal("1,234.6 kWh", Fmt.Kwh(1234.56m));
        Assert.Equal("24.7 %", Fmt.Percent(0.2470m));
        Assert.Equal("–", Fmt.Percent(null));
        Assert.Equal("12.5K", Fmt.Tick(12_500));
        Assert.Equal("600", Fmt.Tick(600));
        Assert.Equal("0.25", Fmt.Tick(0.25));
        Assert.Equal("Mon 2026-11-02", Fmt.Day(new DateOnly(2026, 11, 2)));
        Assert.Equal("Offer (surplus)", Fmt.Position(NetPositionKind.Offer));
        Assert.Equal("2026-11-02 12:00", Fmt.Local(new DateTimeOffset(2026, 11, 2, 11, 0, 0, TimeSpan.Zero), Samples.Vienna));
    }

    [Theory]
    [InlineData(DataProblem.DataCacheUnreachable, "DataCache:BaseUrl")]
    [InlineData(DataProblem.DataCacheRefused, "DataCache:ApiKey")]
    [InlineData(DataProblem.OctoMeshAuthentication, "secret")]
    [InlineData(DataProblem.OctoMeshAuthorization, "StreamDataReader")]
    [InlineData(DataProblem.OctoMeshQuery, "log")]
    [InlineData(DataProblem.Other, "log")]
    public void Every_error_kind_has_a_hint(DataProblem kind, string expected)
    {
        Assert.Contains(expected, Fmt.Hint(new DataUnavailableException(kind, "x")));
    }

    [Fact]
    public void Origin_text_names_cache_or_live()
    {
        var at = new DateTimeOffset(2026, 11, 15, 9, 30, 0, TimeSpan.Zero);

        Assert.StartsWith("From the local cache", Fmt.Origin(new Sourced<int>(1, DataOrigin.Cache, at), Samples.Vienna));
        Assert.StartsWith("Live from OctoMesh, read 10:30:00", Fmt.Origin(new Sourced<int>(1, DataOrigin.Live, at), Samples.Vienna));
    }
}
