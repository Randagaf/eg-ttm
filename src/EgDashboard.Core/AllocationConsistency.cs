using System.Globalization;
using System.Text;

namespace EgDashboard.Core;

/// <summary>A quarter hour where Σ G.03 and Σ (G.01T − P.01T) differ by more than the rounding allows.</summary>
public sealed record SlotDeviation(DateTimeOffset StartUtc, decimal CoveredKwh, decimal NetContributedKwh)
{
    public decimal DifferenceKwh => CoveredKwh - NetContributedKwh;
}

/// <summary>Result of the consistency check of one day's D+1 allocation.</summary>
public sealed record AllocationCheck(
    DateOnly Day,
    bool Checked,
    decimal CoveredKwh,
    decimal NetContributedKwh,
    decimal ToleranceKwh,
    int Anchors,
    IReadOnlyList<SlotDeviation> SlotDeviations)
{
    public decimal DifferenceKwh => CoveredKwh - NetContributedKwh;

    /// <summary>True when not checked (no allocation yet) or when day and quarter hours are within the tolerance.</summary>
    public bool IsConsistent => !Checked || (Math.Abs(DifferenceKwh) <= ToleranceKwh && SlotDeviations.Count == 0);
}

/// <summary>
/// Consistency of the D+1 allocation: per quarter hour the community's covered consumption equals the
/// contributed production that found a taker, Σ G.03 = Σ (G.01T − P.01T) (course page 3). Detecting,
/// showing and reporting a violation is the community's job (course page 8, "Zuständigkeiten").
/// The allocation rounds every value down to 0.001 kWh per quarter hour and anchor (course page 4),
/// so each anchor may move a quarter hour's sums by less than 0.001 kWh: that is the tolerance.
/// </summary>
public static class AllocationConsistency
{
    public const decimal RoundingStepKwh = 0.001m;

    /// <summary>Checks the day totals and, when a profile is given, every quarter hour.</summary>
    public static AllocationCheck Check(DailyBalance balance, DayProfile? profile = null)
    {
        ArgumentNullException.ThrowIfNull(balance);
        if (!balance.IsAllocated || balance.Slots == 0)
        {
            return new AllocationCheck(balance.Day, false, balance.Covered, 0m, 0m, 0, []);
        }

        // Anchors per register = values / quarter hours (rounded up: a register may have gaps).
        var anchors = new[] { ObisCodes.Covered, ObisCodes.ProductionContributed, ObisCodes.Surplus }
            .Sum(code => (balance.ValueCount(code) + balance.Slots - 1) / balance.Slots);
        var slotTolerance = RoundingStepKwh * Math.Max(anchors, 1);
        var netContributed = balance.Contributed - balance.Surplus;

        var deviations = new List<SlotDeviation>();
        if (profile is not null)
        {
            foreach (var slot in profile.Slots.Where(s => s.KwhByRegister.Count > 0))
            {
                var deviation = new SlotDeviation(
                    slot.StartUtc,
                    slot.Kwh(ObisCodes.Covered),
                    slot.Kwh(ObisCodes.ProductionContributed) - slot.Kwh(ObisCodes.Surplus));
                if (Math.Abs(deviation.DifferenceKwh) > slotTolerance)
                {
                    deviations.Add(deviation);
                }
            }
        }

        return new AllocationCheck(balance.Day, true, balance.Covered, netContributed, slotTolerance * balance.Slots, anchors, deviations);
    }

    /// <summary>
    /// Text for the report to the course staff: day, tenant, registers and the affected quarter hours
    /// (Vienna time). Contains no token or other secret.
    /// </summary>
    public static string Report(AllocationCheck check, string tenant, CommunityCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(calendar);
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder()
            .Append(inv, $"Inconsistent D+1 allocation, tenant {tenant}, day {check.Day:yyyy-MM-dd}.").AppendLine()
            .Append(inv, $"Sum {ObisCodes.Covered} = {check.CoveredKwh:0.000} kWh, sum ({ObisCodes.ProductionContributed} - {ObisCodes.Surplus}) = {check.NetContributedKwh:0.000} kWh, ")
            .Append(inv, $"difference {check.DifferenceKwh:0.000} kWh (rounding tolerance {check.ToleranceKwh:0.000} kWh, {check.Anchors} anchors).").AppendLine();
        if (check.SlotDeviations.Count > 0)
        {
            text.Append(inv, $"Quarter hours (Europe/Vienna) with a difference: {check.SlotDeviations.Count}").AppendLine();
            foreach (var slot in check.SlotDeviations.Take(20))
            {
                var local = TimeZoneInfo.ConvertTime(slot.StartUtc, calendar.TimeZone);
                text.Append(inv, $"- {local:HH:mm}: {ObisCodes.Covered} {slot.CoveredKwh:0.000} kWh, {ObisCodes.ProductionContributed} - {ObisCodes.Surplus} {slot.NetContributedKwh:0.000} kWh").AppendLine();
            }

            if (check.SlotDeviations.Count > 20)
            {
                text.Append(inv, $"- ... {check.SlotDeviations.Count - 20} more").AppendLine();
            }
        }

        return text.ToString();
    }
}
