namespace EgDashboard.Web.Components.Charts;

/// <summary>
/// One line of a chart. <see cref="Slot"/> is the categorical color slot (1-3, fixed per meaning,
/// never by rank). Null values leave a gap in the line.
/// </summary>
public sealed record ChartSeries(string Name, int Slot, IReadOnlyList<double?> Values);

/// <summary>Scale helpers for the charts.</summary>
public static class ChartMath
{
    /// <summary>Clean tick values from 0 to at least <paramref name="max"/> (about <paramref name="count"/> steps).</summary>
    public static IReadOnlyList<double> NiceTicks(double max, int count = 5)
    {
        if (!(max > 0) || double.IsInfinity(max))
        {
            return [0, 1];
        }

        var rough = max / count;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var step = new[] { 1d, 2d, 2.5d, 5d, 10d }.Select(f => f * magnitude).First(s => s >= rough);
        var top = Math.Ceiling(max / step) * step;
        var ticks = new List<double>();
        for (var v = 0d; v <= top + step / 2; v += step)
        {
            ticks.Add(Math.Round(v, 10));
        }

        return ticks;
    }
}
