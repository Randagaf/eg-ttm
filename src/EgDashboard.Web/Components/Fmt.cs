using System.Globalization;
using EgDashboard.Core;
using EgDashboard.Web.Data;

namespace EgDashboard.Web.Components;

/// <summary>Formatting for the pages: English, invariant numbers, community-local times.</summary>
public static class Fmt
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Kwh(decimal value) => value.ToString("#,##0.0", Inv) + " kWh";

    public static string Number(decimal value, int decimals = 1) => value.ToString(decimals == 0 ? "#,##0" : "#,##0." + new string('0', decimals), Inv);

    public static string Percent(decimal? ratio) => ratio is null ? "–" : (ratio.Value * 100).ToString("0.0", Inv) + " %";

    public static string Day(DateOnly day) => day.ToString("ddd yyyy-MM-dd", Inv);

    public static string ShortDay(DateOnly day) => day.ToString("MMM dd", Inv);

    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", Inv);

    /// <summary>An instant in the community's local time (Europe/Vienna).</summary>
    public static string Local(DateTimeOffset instant, CommunityCalendar calendar, string format = "yyyy-MM-dd HH:mm") =>
        TimeZoneInfo.ConvertTime(instant, calendar.TimeZone).ToString(format, Inv);

    public static string Position(NetPositionKind kind) => kind switch
    {
        NetPositionKind.Offer => "Offer (surplus)",
        NetPositionKind.Demand => "Demand (deficit)",
        _ => "Balanced",
    };

    public static string Kind(MeteringPointKind kind) => kind == MeteringPointKind.Consumer ? "Consumer" : "Producer";

    /// <summary>Compact axis tick: 0 / 250 / 1,000 / 12K.</summary>
    public static string Tick(double value) => Math.Abs(value) >= 10_000
        ? (value / 1000).ToString("#,##0.#", Inv) + "K"
        : value.ToString(Math.Abs(value) < 10 && value % 1 != 0 ? "0.##" : "#,##0", Inv);

    public static string Origin<T>(Sourced<T> data, CommunityCalendar calendar) => data.Origin switch
    {
        DataOrigin.Cache => $"From the local cache (stored {Local(data.RetrievedAt, calendar)})",
        DataOrigin.Memory => $"From OctoMesh, read {Local(data.RetrievedAt, calendar, "HH:mm:ss")}",
        _ => $"Live from OctoMesh, read {Local(data.RetrievedAt, calendar, "HH:mm:ss")}",
    };

    /// <summary>A sentence for a failure, with a hint what to check. No stack trace, no secret.</summary>
    public static string Hint(DataUnavailableException error) => error.Kind switch
    {
        DataProblem.DataCacheUnreachable => "The data cache service could not be reached. Check DataCache:BaseUrl and whether it runs.",
        DataProblem.DataCacheRefused => "The data cache refused the request: check DataCache:ApiKey (the data cache's key for caller 'dashboard').",
        DataProblem.OctoMeshUnreachable => "The data cache could not reach OctoMesh. Check the network (FH VPN?) and the URLs on the status page.",
        DataProblem.OctoMeshAuthentication => "The data cache got no token: check its client id and secret and the tenant.",
        DataProblem.OctoMeshAuthorization => "OctoMesh refused the data cache's request: the client may lack the role StreamDataReader.",
        DataProblem.OctoMeshQuery => "OctoMesh rejected the query. Details are in the data cache's log.",
        _ => "Unexpected answer. Details are in the log." + (error.RequestId is { } id ? $" Request {id}." : string.Empty),
    };
}
