using EgDashboard.Core;

namespace EgDashboard.Core.Tests;

public class DayProfileTests
{
    private static readonly CommunityCalendar Vienna = CommunityCalendar.Vienna();

    private static ProfileSlot Slot(string startUtc, string obis, decimal kwh) =>
        new(DateTimeOffset.Parse(startUtc, System.Globalization.CultureInfo.InvariantCulture),
            new Dictionary<string, decimal> { [obis] = kwh });

    [Fact]
    public void Profile_contains_every_slot_of_the_day_in_order()
    {
        var day = new DateOnly(2026, 10, 25);

        var profile = DayProfile.Build(Vienna, day, [Slot("2026-10-25T10:00:00Z", ObisCodes.ProductionMeasured, 1.2m)]);

        Assert.Equal(100, profile.Slots.Count);
        Assert.Equal(Vienna.SlotStarts(day), profile.Slots.Select(s => s.StartUtc));
        Assert.Equal(1.2m, profile.Slots.Single(s => s.StartUtc.Hour == 10 && s.StartUtc.Minute == 0).Kwh(ObisCodes.ProductionMeasured));
        Assert.Equal(99, profile.Slots.Count(s => s.KwhByRegister.Count == 0));
    }

    [Fact]
    public void Values_for_the_same_slot_and_register_are_added()
    {
        var day = new DateOnly(2026, 10, 6);

        var profile = DayProfile.Build(Vienna, day,
        [
            Slot("2026-10-06T08:00:00Z", ObisCodes.ConsumptionMeasured, 0.8m),
            Slot("2026-10-06T08:00:00Z", ObisCodes.ConsumptionMeasured, 0.4m),
            Slot("2026-10-06T08:00:00Z", ObisCodes.ProductionMeasured, 1.2m),
        ]);

        var slot = profile.Slots.Single(s => s.StartUtc == DateTimeOffset.Parse("2026-10-06T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1.2m, slot.Kwh(ObisCodes.ConsumptionMeasured));
        Assert.Equal(1.2m, slot.Kwh(ObisCodes.ProductionMeasured));
        Assert.Equal(0m, slot.Kwh(ObisCodes.Surplus));
    }

    [Fact]
    public void Values_outside_the_day_are_ignored()
    {
        var day = new DateOnly(2026, 10, 6);

        var profile = DayProfile.Build(Vienna, day, [Slot("2026-10-05T21:45:00Z", ObisCodes.ConsumptionMeasured, 5m)]);

        Assert.Equal(96, profile.Slots.Count);
        Assert.All(profile.Slots, s => Assert.Empty(s.KwhByRegister));
    }
}
