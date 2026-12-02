namespace EgDashboard.Web.TradingPlatform;

public sealed class TradingPlatformOptions
{
    public const string SectionName = "TradingPlatform";

    public bool Enabled { get; set; }

    public Uri? BaseUrl { get; set; }

    public string? ApiKey { get; set; }

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
