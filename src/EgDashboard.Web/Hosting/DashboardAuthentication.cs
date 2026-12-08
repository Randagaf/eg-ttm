using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace EgDashboard.Web.Hosting;

/// <summary>
/// Login of people via OctoMesh Identity (OIDC), section <c>Authentication</c>. Off by default: the
/// infra team has not issued an OIDC client yet, so the dashboard runs without an Ingress and is
/// reached with kubectl port-forward (docu/decisions.md #26). When on, every endpoint except the
/// probes <c>/healthz</c> and <c>/readyz</c> needs a login (infra AAA rule).
/// </summary>
public sealed class DashboardAuthenticationOptions : IValidatableObject
{
    public const string SectionName = "Authentication";

    public bool Enabled { get; set; }

    /// <summary>OctoMesh Identity, the issuer of the OIDC discovery document.</summary>
    public Uri Authority { get; set; } = new("https://connect.machasing.com");

    /// <summary>Tenant the user must log in to; sent as <c>acr_values=tenant:&lt;tenant&gt;</c>.</summary>
    public string Tenant { get; set; } = "eg-ttm";

    public string? ClientId { get; set; }

    /// <summary>Secret: user-secrets, environment variable or Kubernetes Secret, never in a repo file.</summary>
    public string? ClientSecret { get; set; }

    public string Scopes { get; set; } = "openid profile";

    /// <summary>Only tests against a local fake identity server switch this off.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Enabled)
        {
            yield break;
        }

        if (string.IsNullOrWhiteSpace(ClientId))
        {
            yield return new ValidationResult("Authentication:ClientId is required when the login is enabled.", [nameof(ClientId)]);
        }

        if (string.IsNullOrWhiteSpace(ClientSecret))
        {
            yield return new ValidationResult("Authentication:ClientSecret is required when the login is enabled.", [nameof(ClientSecret)]);
        }

        if (string.IsNullOrWhiteSpace(Tenant))
        {
            yield return new ValidationResult("Authentication:Tenant is required when the login is enabled.", [nameof(Tenant)]);
        }

        if (RequireHttpsMetadata && Authority.Scheme != Uri.UriSchemeHttps)
        {
            yield return new ValidationResult("Authentication:Authority must use HTTPS.", [nameof(Authority)]);
        }
    }
}

public static class DashboardAuthenticationExtensions
{
    /// <summary>Path of the logout endpoint (form POST from the layout).</summary>
    public const string LogoutPath = "/logout";

    /// <summary>
    /// Registers the login when <c>Authentication:Enabled</c> is true. Nothing of it is registered
    /// otherwise: ASP.NET Core adds the authentication middleware by itself as soon as schemes exist.
    /// The decision is kept in <see cref="DashboardAuthenticationMode"/>; <see cref="UseDashboardAuthentication"/>
    /// refuses to start when the final configuration disagrees with it (never silently without login).
    /// </summary>
    public static IServiceCollection AddDashboardAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DashboardAuthenticationOptions>()
            .Bind(configuration.GetSection(DashboardAuthenticationOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Keys that protect the login cookie and Blazor circuits survive a pod restart when they
        // are stored on the volume (DataProtection:KeysPath, e.g. /data/keys in Kubernetes).
        services.AddDataProtection().SetApplicationName("eg-ttm-dashboard");
        services.AddOptions<KeyManagementOptions>()
            .Configure<IConfiguration, ILoggerFactory>((options, config, loggers) =>
            {
                var keysPath = config["DataProtection:KeysPath"];
                if (!string.IsNullOrWhiteSpace(keysPath))
                {
                    options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(keysPath), loggers);
                }
            });

        services.AddCascadingAuthenticationState();

        var enabled = configuration.GetValue<bool>($"{DashboardAuthenticationOptions.SectionName}:{nameof(DashboardAuthenticationOptions.Enabled)}");
        services.AddSingleton(new DashboardAuthenticationMode(enabled));
        if (!enabled)
        {
            services.AddAuthorization();
            return services;
        }

        services.AddAuthentication(options =>
            {
                options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
            })
            .AddCookie(options =>
            {
                options.Cookie.Name = "eg-ttm-dashboard";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = true;
            })
            .AddOpenIdConnect();

        services.AddOptions<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme)
            .Configure<IOptions<DashboardAuthenticationOptions>>((oidc, auth) => ConfigureOpenIdConnect(oidc, auth.Value));

        // Everything needs a logged-in user unless an endpoint allows anonymous access (only the probes do).
        services.AddAuthorization(options => options.FallbackPolicy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .Build());

        // Behind the Ingress TLS ends at the proxy; the redirect URI must still be https.
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        return services;
    }

    private static void ConfigureOpenIdConnect(OpenIdConnectOptions oidc, DashboardAuthenticationOptions auth)
    {
        oidc.Authority = auth.Authority.ToString().TrimEnd('/');
        oidc.ClientId = auth.ClientId;
        oidc.ClientSecret = auth.ClientSecret;
        oidc.RequireHttpsMetadata = auth.RequireHttpsMetadata;
        oidc.ResponseType = OpenIdConnectResponseType.Code;
        oidc.UsePkce = true;
        oidc.SaveTokens = false; // the dashboard never calls an API with the user's token
        oidc.GetClaimsFromUserInfoEndpoint = true;
        oidc.MapInboundClaims = false;
        oidc.TokenValidationParameters.NameClaimType = "name";
        oidc.Scope.Clear();
        foreach (var scope in auth.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            oidc.Scope.Add(scope);
        }

        var acrValues = $"tenant:{auth.Tenant}";
        oidc.Events.OnRedirectToIdentityProvider = context =>
        {
            // OctoMesh Identity logs users in per tenant (like the service token's acr_values).
            context.ProtocolMessage.AcrValues = acrValues;
            return Task.CompletedTask;
        };
    }

    /// <summary>Middleware order: forwarded headers first, then authentication and authorisation.</summary>
    public static WebApplication UseDashboardAuthentication(this WebApplication app)
    {
        var mode = app.Services.GetRequiredService<DashboardAuthenticationMode>();
        // Read from the configuration, not the options: their validation (e.g. missing client
        // secret) runs at host start, where Program reports it with a clear message.
        var configured = app.Configuration.GetValue<bool>($"{DashboardAuthenticationOptions.SectionName}:{nameof(DashboardAuthenticationOptions.Enabled)}");
        if (configured != mode.Enabled)
        {
            // Configuration that arrives after the services were registered cannot switch the login.
            throw new InvalidOperationException(
                "Authentication:Enabled changed after start-up registration; set it in appsettings or the environment.");
        }

        if (mode.Enabled)
        {
            app.UseForwardedHeaders();
            app.UseAuthentication();
        }

        app.UseAuthorization();
        return app;
    }

    /// <summary><c>POST /logout</c>: ends the cookie session and the session at OctoMesh Identity.</summary>
    public static WebApplication MapDashboardLogout(this WebApplication app)
    {
        if (app.Services.GetRequiredService<DashboardAuthenticationMode>().Enabled)
        {
            app.MapPost(LogoutPath, () => TypedResults.SignOut(
                new AuthenticationProperties { RedirectUri = "/" },
                [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]));
        }

        return app;
    }
}

/// <summary>Whether the login was registered at start-up (see <see cref="DashboardAuthenticationExtensions.AddDashboardAuthentication"/>).</summary>
public sealed record DashboardAuthenticationMode(bool Enabled);
