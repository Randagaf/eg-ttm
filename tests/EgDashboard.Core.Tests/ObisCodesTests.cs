using EgDashboard.Core;

namespace EgDashboard.Core.Tests;

public class ObisCodesTests
{
    [Theory]
    [InlineData("1-1:1.9.0 G.01", "Consumption")]
    [InlineData("1-1:2.9.0 G.01", "Production")]
    [InlineData("1-1:2.9.0 G.03", "Covered in community")]
    [InlineData("1-1:2.9.0 G.01T", "Production contributed")]
    [InlineData("1-1:2.9.0 P.01T", "Surplus")]
    [InlineData("1-1:2.9.0 G.02", "Static share")]
    public void Known_registers_have_labels(string code, string label)
    {
        Assert.True(ObisCodes.IsKnown(code));
        Assert.Equal(label, ObisCodes.Describe(code));
    }

    [Theory]
    [InlineData("1-1:9.9.9 X.99")]
    [InlineData("")]
    [InlineData(null)]
    public void Unknown_registers_are_reported_as_such(string? code)
    {
        Assert.False(ObisCodes.IsKnown(code));
    }

    [Fact]
    public void Unknown_register_label_is_the_code()
    {
        Assert.Equal("1-1:9.9.9 X.99", ObisCodes.Describe("1-1:9.9.9 X.99"));
    }

    [Fact]
    public void Allocation_registers_are_a_subset_of_all()
    {
        Assert.All(ObisCodes.Allocation, code => Assert.Contains(code, ObisCodes.All));
        Assert.DoesNotContain(ObisCodes.ConsumptionMeasured, ObisCodes.Allocation);
        Assert.DoesNotContain(ObisCodes.ProductionMeasured, ObisCodes.Allocation);
    }

    [Fact]
    public void Metering_point_finds_its_anchor_by_register()
    {
        var point = new MeteringPoint
        {
            RtId = "mp1",
            Number = "AT0099980000000000000000000000081",
            Name = "Battery charge",
            Kind = MeteringPointKind.Consumer,
            Anchors = [new RegisterAnchor("a1", ObisCodes.ConsumptionMeasured), new RegisterAnchor("a2", ObisCodes.Covered)],
        };

        Assert.Equal("a2", point.AnchorFor(ObisCodes.Covered)?.RtId);
        Assert.Null(point.AnchorFor(ObisCodes.Surplus));
    }
}
