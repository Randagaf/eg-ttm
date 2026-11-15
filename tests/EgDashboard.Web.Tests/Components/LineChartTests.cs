using Bunit;
using EgDashboard.Web.Components.Charts;

namespace EgDashboard.Web.Tests.Components;

public class LineChartTests : BunitContext
{
    private static readonly string[] Ticks = ["a", "b", "c", "d"];
    private static readonly string[] Labels = ["Day A", "Day B", "Day C", "Day D"];

    private IRenderedComponent<LineChart> Render(params ChartSeries[] series) =>
        Render<LineChart>(p => p
            .Add(c => c.Title, "Daily energy")
            .Add(c => c.Series, series)
            .Add(c => c.TickLabels, Ticks)
            .Add(c => c.TooltipLabels, Labels));

    private static ChartSeries S(string name, int slot, params double?[] values) => new(name, slot, values);

    [Fact]
    public void Draws_one_line_per_series_with_its_slot_color_class()
    {
        var cut = Render(S("Consumption", 1, 1, 2, 3, 4), S("Production", 2, 4, 3, 2, 1));

        var lines = cut.FindAll("path.line");
        Assert.Equal(2, lines.Count);
        Assert.Contains("series-1", lines[0].ClassName);
        Assert.Contains("series-2", lines[1].ClassName);
    }

    [Fact]
    public void Legend_is_shown_for_two_or_more_series_only()
    {
        Assert.Equal(2, Render(S("A", 1, 1, 2, 3, 4), S("B", 2, 1, 2, 3, 4)).FindAll(".legend li").Count);
        Assert.Empty(Render(S("A", 1, 1, 2, 3, 4)).FindAll(".legend"));
    }

    [Fact]
    public void Missing_values_leave_a_gap_in_the_line()
    {
        var cut = Render(S("A", 1, 1, 2, null, 4));

        var d = cut.Find("path.line").GetAttribute("d")!;
        Assert.Equal(1, d.Count(ch => ch == 'M')); // the line stops at the gap ...
        Assert.Equal(1, d.Count(ch => ch == 'L'));
        Assert.Single(cut.FindAll("circle.dot")); // ... and the lone value after it is a dot (also the end dot)
    }

    [Fact]
    public void An_isolated_value_gets_a_dot()
    {
        var cut = Render(S("A", 1, null, 2, null, null));

        Assert.Empty(cut.FindAll("path.line"));
        Assert.NotEmpty(cut.FindAll("circle.dot"));
    }

    [Fact]
    public void Table_view_lists_every_value_and_marks_missing_ones()
    {
        var cut = Render(S("Consumption", 1, 1.25, null, 3, 4));

        var rows = cut.FindAll(".table-view tbody tr");
        Assert.Equal(4, rows.Count);
        Assert.Contains("Day A", rows[0].TextContent);
        Assert.Contains("1.3", rows[0].TextContent);
        Assert.Contains("no data", rows[1].TextContent);
        Assert.Contains("Consumption (kWh)", cut.Find(".table-view thead").TextContent);
    }

    [Fact]
    public void Focusing_a_column_shows_crosshair_and_one_tooltip_with_every_series()
    {
        var cut = Render(S("Consumption", 1, 1, 2, 3, 4), S("Production", 2, 4, 3, null, 1));
        Assert.Empty(cut.FindAll(".tooltip"));

        cut.FindAll("rect.hit")[2].Focus();

        var tooltip = cut.Find(".tooltip");
        Assert.Contains("Day C", tooltip.TextContent);
        Assert.Contains("3.0 kWh", tooltip.TextContent);
        Assert.Contains("no data", tooltip.TextContent);
        Assert.Equal(2, tooltip.QuerySelectorAll(".tt-row").Length);
        Assert.Single(cut.FindAll("line.crosshair"));

        cut.FindAll("rect.hit")[2].Blur();
        Assert.Empty(cut.FindAll(".tooltip"));
    }

    [Fact]
    public void Every_column_is_keyboard_reachable_and_described()
    {
        var cut = Render(S("Consumption", 1, 1, 2, 3, 4));

        var hits = cut.FindAll("rect.hit");
        Assert.Equal(4, hits.Count);
        Assert.All(hits, h => Assert.Equal("0", h.GetAttribute("tabindex")));
        Assert.Equal("Day B: Consumption 2.0 kWh", hits[1].GetAttribute("aria-label"));
    }

    [Fact]
    public void End_labels_are_shown_when_the_lines_end_apart()
    {
        var cut = Render(S("Consumption", 1, 1, 2, 3, 100), S("Production", 2, 1, 2, 3, 1));

        Assert.Equal(["Consumption", "Production"], cut.FindAll("text.end-label").Select(t => t.TextContent).Order());
    }

    [Fact]
    public void End_labels_are_dropped_when_they_would_collide()
    {
        var cut = Render(S("Consumption", 1, 1, 2, 3, 50), S("Production", 2, 1, 2, 3, 50.5));

        Assert.Empty(cut.FindAll("text.end-label"));
        Assert.Equal(2, cut.FindAll(".legend li").Count); // identity stays with the legend
    }

    [Fact]
    public void Series_length_must_match_the_labels()
    {
        Assert.ThrowsAny<Exception>(() => Render(S("A", 1, 1, 2)));
    }

    [Fact]
    public void Text_never_uses_the_series_color()
    {
        var cut = Render(S("Consumption", 1, 1, 2, 3, 100), S("Production", 2, 1, 2, 3, 1));

        Assert.All(cut.FindAll("text"), t => Assert.DoesNotContain("series-", t.ClassName ?? ""));
    }

    [Theory]
    [InlineData(0, new double[] { 0, 1 })]
    [InlineData(497.9, new double[] { 0, 100, 200, 300, 400, 500 })]
    [InlineData(18.97, new double[] { 0, 5, 10, 15, 20 })]
    [InlineData(0.8, new double[] { 0, 0.2, 0.4, 0.6, 0.8 })]
    public void Nice_ticks_cover_the_maximum_with_clean_steps(double max, double[] expected)
    {
        Assert.Equal(expected, ChartMath.NiceTicks(max));
    }
}
