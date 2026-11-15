using System.ComponentModel.DataAnnotations;

namespace EgDashboard.OctoMesh;

/// <summary>
/// Connection settings for OctoMesh (configuration section <c>OctoMesh</c>).
/// Everything except <see cref="ClientSecret"/> may be in appsettings.json; the secret comes from
/// user-secrets (local), an environment variable (<c>OctoMesh__ClientSecret</c>) or a Kubernetes Secret.
/// </summary>
public sealed class OctoMeshOptions
{
    public const string SectionName = "OctoMesh";

    /// <summary>Tenant of our community, e.g. <c>eg-ttm</c>. Bound into every token via <c>acr_values</c>.</summary>
    [Required]
    [RegularExpression("^[a-z0-9][a-z0-9-]*$", ErrorMessage = "Tenant may only contain lower-case letters, digits and '-'.")]
    public string Tenant { get; set; } = "";

    [Required]
    public string ClientId { get; set; } = "";

    /// <summary>Client secret. Never logged, never in the repo.</summary>
    [Required]
    public string ClientSecret { get; set; } = "";

    [Required]
    public Uri TokenUrl { get; set; } = new("https://connect.machasing.com/connect/token");

    /// <summary>Base URL of the asset repository; GraphQL is at <c>{AssetsUrl}/tenants/{Tenant}/GraphQL</c>.</summary>
    [Required]
    public Uri AssetsUrl { get; set; } = new("https://assets.machasing.com");

    [Required]
    public string Scope { get; set; } = "octo_api";

    /// <summary>Stream-data archive with the 15-minute values (<c>energy-measurements</c>).</summary>
    [Required]
    public string QuarterHourArchiveId { get; set; } = "ec0000000000000000000a01";

    /// <summary>Timeout of one HTTP attempt.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Timeout of one call including retries.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:10:00")]
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>Retries of a failed HTTP attempt (network errors, 5xx, 408, 429).</summary>
    [Range(1, 10)]
    public int RetryAttempts { get; set; } = 3;

    /// <summary>Base delay between retries (exponential with jitter).</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:01:00")]
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>After a failed token request, further requests fail at once for this long (no retry storm).</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:05:00")]
    public TimeSpan TokenFailureCooldown { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>A token is renewed this long before it expires.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:10:00")]
    public TimeSpan TokenRefreshMargin { get; set; } = TimeSpan.FromSeconds(60);

    public Uri GraphQlUrl => new($"{AssetsUrl.AbsoluteUri.TrimEnd('/')}/tenants/{Uri.EscapeDataString(Tenant)}/GraphQL");
}
