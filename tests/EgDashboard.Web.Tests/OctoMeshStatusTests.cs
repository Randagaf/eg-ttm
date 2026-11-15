using EgDashboard.OctoMesh;
using EgDashboard.Web.Data;

namespace EgDashboard.Web.Tests;

public class OctoMeshStatusTests
{
    private static readonly OctoMeshException Down = new(OctoMeshErrorKind.Unreachable, "down");

    [Fact]
    public void Unknown_before_the_first_call()
    {
        var status = new OctoMeshStatus();

        Assert.Null(status.Reachable);
        Assert.Null(status.LastSuccess);
        Assert.Null(status.LastFailure);
    }

    [Fact]
    public void The_most_recent_call_decides()
    {
        var status = new OctoMeshStatus();

        status.RecordFailure(Samples.Now, "balance", Down);
        Assert.False(status.Reachable);

        status.RecordSuccess(Samples.Now.AddSeconds(1), "balance");
        Assert.True(status.Reachable);
        Assert.Equal("down", status.LastFailure?.Message);

        status.RecordFailure(Samples.Now.AddSeconds(2), "profile", Down);
        Assert.False(status.Reachable);
        Assert.Equal("profile", status.LastFailure?.Operation);
    }
}
