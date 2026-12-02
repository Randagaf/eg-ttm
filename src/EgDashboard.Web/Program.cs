using EgDashboard.Web.Components;
using EgDashboard.Web.Data;
using EgDashboard.Web.Hosting;
using EgDashboard.Web.Trading;
using EgTtm.Hosting;

var builder = WebApplication.CreateBuilder(args);

// All logs go to stdout (JSON lines; readable single lines in Development).
builder.AddStdoutLogging();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// All community data comes from the data cache service (section "DataCache"); the dashboard has no
// OctoMesh access of its own. Without DataCache:BaseUrl and ApiKey it does not start.
builder.Services.AddDashboardData(builder.Configuration);

// Login via OctoMesh Identity (OIDC), off by default (section "Authentication").
builder.Services.AddDashboardAuthentication(builder.Configuration);

// Read client of the trader service (page "Trading"); without TraderApi:BaseUrl the page says so.
builder.Services.AddTraderClient(builder.Configuration);

builder.Services.AddDashboardHealthChecks();
builder.Services.AddServiceTelemetry(builder.Configuration, HostingExtensions.ServiceName);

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

return await app.RunServiceAsync("dashboard");

/// <summary>Entry point; public so that integration tests can use <c>WebApplicationFactory</c>.</summary>
public partial class Program;
