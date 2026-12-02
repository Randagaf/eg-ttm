using EgDashboard.OctoMesh;
using EgDashboard.Web.Components;
using EgDashboard.Web.Data;
using EgDashboard.Web.Hosting;
using EgDashboard.Web.TradingPlatform;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// All logs go to stdout (JSON lines; readable single lines in Development).
builder.AddStdoutLogging();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// OctoMesh client for tenant/client from appsettings.json. The client secret comes from
// user-secrets (Development) or the environment variable OctoMesh__ClientSecret; without it the
// app does not start (options are validated on start-up).
builder.Services.AddOctoMesh(builder.Configuration);

// Trading is opt-in until the API host and credentials are available. Nothing is submitted
// automatically; the client is exercised against a local WireMock server in integration tests.
builder.Services.AddTradingPlatform(builder.Configuration);

// Read-through layer: frozen, complete days are kept in a local SQLite file (section "Data").
builder.Services.AddDashboardData(builder.Configuration);

// Login via OctoMesh Identity (OIDC), off by default (section "Authentication").
builder.Services.AddDashboardAuthentication(builder.Configuration);

builder.Services.AddDashboardHealthChecks();
builder.Services.AddDashboardTelemetry(builder.Configuration);

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// No HTTPS redirection/HSTS in the app: TLS ends at the Kubernetes Ingress (with force-ssl-redirect);
// without an Ingress the dashboard is reached through kubectl port-forward on localhost.
app.UseDashboardAuthentication();
app.UseAntiforgery();

app.MapOperationsEndpoints();
app.MapDashboardLogout();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

try
{
    await app.RunAsync();
    return 0;
}
catch (Exception ex) when (ValidationFailures(ex) is { Count: > 0 } failures)
{
    // Missing or invalid settings (e.g. no client secret): one clear log line on stdout, exit code 1.
    app.Logger.LogCritical("Invalid configuration, the dashboard does not start: {Failures}", string.Join("; ", failures));
    await app.DisposeAsync(); // flushes the console logger
    return 1;
}

// Validation errors arrive alone or, at host start, wrapped in an AggregateException.
static List<string> ValidationFailures(Exception ex) => ex switch
{
    OptionsValidationException validation => [.. validation.Failures],
    AggregateException aggregate => [.. aggregate.Flatten().InnerExceptions.OfType<OptionsValidationException>().SelectMany(v => v.Failures).Distinct()],
    _ => [],
};

/// <summary>Entry point; public so that integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;
