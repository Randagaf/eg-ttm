using System.ComponentModel.DataAnnotations;
using System.Net;
using EgTtm.DataCache.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace EgTtm.DataCache.Api;

/// <summary>
/// Section <c>InternalApi:Tokens</c>: callers that authenticate with an OctoMesh access token instead
/// of a key (decision #41: AIT with our client <c>eg-ttm-ait</c>). <c>Clients</c> maps the caller name
/// to the OctoMesh client ID (<c>InternalApi:Tokens:Clients:ait</c> = <c>eg-ttm-ait</c>); client IDs
/// are not secret. Without a client every bearer token is rejected (deny by default).
/// </summary>
public sealed class OctoMeshTokenOptions : IValidatableObject
{
    public const string SectionName = InternalApiOptions.SectionName + ":Tokens";

    /// <summary>Callers that may use a token. Our own services use keys.</summary>
    public static readonly IReadOnlySet<string> TokenCallers = new HashSet<string>(StringComparer.Ordinal) { DataCacheApi.Callers.Ait };

    /// <summary>Issuer of the tokens (<c>iss</c>, exactly as in the discovery document); the signing keys come from its discovery.</summary>
    public string Issuer { get; set; } = "";

    /// <summary>Our tenant: the token's tenant claim must have this value.</summary>
    public string Tenant { get; set; } = "";

    /// <summary>Required <c>aud</c> value; empty = the audience is not checked (the client ID is).</summary>
    public string? Audience { get; set; }

    public string TenantClaim { get; set; } = "tenant_id";

    public string ClientIdClaim { get; set; } = "client_id";

    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromMinutes(1);

    public Dictionary<string, string> Clients { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Configured callers with a client ID (empty entries switch a caller off).</summary>
    public IReadOnlyDictionary<string, string> ActiveClients =>
        Clients.Where(c => !string.IsNullOrWhiteSpace(c.Value)).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);

    public bool Enabled => ActiveClients.Count > 0;

    /// <summary>The caller name for an OctoMesh client ID, or null.</summary>
    public string? CallerFor(string clientId) =>
        ActiveClients.FirstOrDefault(c => string.Equals(c.Value, clientId, StringComparison.Ordinal)).Key;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var active = ActiveClients;
        foreach (var (name, clientId) in active)
        {
            if (!TokenCallers.Contains(name))
            {
                yield return new ValidationResult($"{SectionName}:Clients:{name} is not a caller that may use a token ({string.Join(", ", TokenCallers)}).");
            }
            else if (Tenant.Length > 0 && !clientId.StartsWith(Tenant + "-", StringComparison.Ordinal))
            {
                // Course page 13: our clients' IDs start with the tenant.
                yield return new ValidationResult($"{SectionName}:Clients:{name} must be a client of tenant {Tenant} ({Tenant}-…).");
            }
        }

        if (active.Values.Distinct(StringComparer.Ordinal).Count() < active.Count)
        {
            yield return new ValidationResult($"{SectionName}: every caller needs its own client.");
        }

        if (!Enabled)
        {
            yield break;
        }

        if (!Uri.TryCreate(Issuer, UriKind.Absolute, out var issuer)
            || !(issuer.Scheme == Uri.UriSchemeHttps || (issuer.Scheme == Uri.UriSchemeHttp && IsLoopback(issuer))))
        {
            yield return new ValidationResult($"{SectionName}:Issuer must be an https URL (http only on loopback, for tests).");
        }

        if (string.IsNullOrWhiteSpace(Tenant))
        {
            yield return new ValidationResult($"{SectionName}:Tenant is required.");
        }

        if (string.IsNullOrWhiteSpace(TenantClaim) || string.IsNullOrWhiteSpace(ClientIdClaim))
        {
            yield return new ValidationResult($"{SectionName}:TenantClaim and ClientIdClaim are required.");
        }

        if (ClockSkew < TimeSpan.Zero || ClockSkew > TimeSpan.FromMinutes(5))
        {
            yield return new ValidationResult($"{SectionName}:ClockSkew must be between 0 and 5 minutes.");
        }
    }

    internal static bool IsLoopback(Uri uri) =>
        uri.IsLoopback || (IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip));
}

/// <summary>
/// Checks an OctoMesh access token (JWT) locally: signature with the issuer's keys from its discovery
/// document (RS256 only), issuer, lifetime, optionally audience (<see cref="JwtBearerHandler"/>), then
/// our tenant and a configured client. Never logs or stores the token.
/// </summary>
internal static class OctoMeshTokens
{
    public const string Scheme = "OctoMeshToken";

    /// <summary>Result of a token check: the caller, or why it was refused; <c>Unavailable</c> when the signing keys could not be fetched.</summary>
    public readonly record struct Outcome(string? Caller, string Reason, bool Unavailable = false);

    public static IServiceCollection AddOctoMeshTokens(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OctoMeshTokenOptions>()
            .Bind(configuration.GetSection(OctoMeshTokenOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddAuthentication().AddJwtBearer(Scheme, _ => { });
        services.AddOptions<JwtBearerOptions>(Scheme).Configure<IOptions<OctoMeshTokenOptions>>((jwt, tokens) =>
        {
            var t = tokens.Value;
            if (!t.Enabled)
            {
                return; // never used: the API refuses every token before asking the handler
            }

            var issuer = new Uri(t.Issuer);
            jwt.Authority = t.Issuer;
            jwt.MetadataAddress = t.Issuer.TrimEnd('/') + "/.well-known/openid-configuration";
            jwt.RequireHttpsMetadata = issuer.Scheme == Uri.UriSchemeHttps; // validation allows http only on loopback
            jwt.MapInboundClaims = false; // keep tenant_id, client_id as they are
            jwt.SaveToken = false;
            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = t.Issuer,
                ValidateIssuer = true,
                ValidateAudience = !string.IsNullOrWhiteSpace(t.Audience),
                ValidAudience = string.IsNullOrWhiteSpace(t.Audience) ? null : t.Audience,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                RequireExpirationTime = true,
                ValidateLifetime = true,
                ClockSkew = t.ClockSkew,
                NameClaimType = t.ClientIdClaim,
            };
        });
        return services;
    }

    public static async Task<Outcome> AuthenticateAsync(HttpContext context, OctoMeshTokenOptions options)
    {
        if (!options.Enabled)
        {
            return new(null, "tokens are not accepted (no token caller configured)");
        }

        AuthenticateResult result;
        try
        {
            // Fetch (or take from its cache) the discovery document and keys first: the handler would
            // report missing keys only as "signature key not found", like a forged token.
            var jwt = context.RequestServices.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(Scheme);
            if (jwt.ConfigurationManager is { } configuration)
            {
                await configuration.GetConfigurationAsync(context.RequestAborted);
            }

            result = await context.AuthenticateAsync(Scheme);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(null, $"signing keys of {options.Issuer} not available ({ex.GetType().Name})", Unavailable: true);
        }

        if (!result.Succeeded)
        {
            return new(null, result.Failure is { } failure ? Describe(failure) : "no token");
        }

        var tenant = result.Principal.FindFirst(options.TenantClaim)?.Value;
        if (!string.Equals(tenant, options.Tenant, StringComparison.Ordinal))
        {
            return new(null, $"token of tenant {tenant ?? "(none)"}");
        }

        var clientId = result.Principal.FindFirst(options.ClientIdClaim)?.Value;
        return options.CallerFor(clientId ?? "") is { } caller
            ? new(caller, "token")
            : new(null, $"token of client {clientId ?? "(none)"}");
    }

    private static string Describe(Exception failure) => failure switch
    {
        SecurityTokenExpiredException => "token expired",
        SecurityTokenNotYetValidException => "token not yet valid",
        SecurityTokenNoExpirationException => "token without expiry",
        SecurityTokenInvalidIssuerException => "wrong issuer",
        SecurityTokenInvalidAudienceException => "wrong audience",
        SecurityTokenInvalidAlgorithmException => "algorithm not allowed",
        SecurityTokenSignatureKeyNotFoundException or SecurityTokenInvalidSignatureException => "signature not valid",
        SecurityTokenMalformedException => "malformed token",
        _ => $"token not valid ({failure.GetType().Name})",
    };
}
