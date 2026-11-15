using EgDashboard.OctoMesh;
using EgDashboard.Web.Data;
using EgDashboard.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// OctoMesh client for tenant/client from appsettings.json. The client secret comes from
// user-secrets (Development) or the environment variable OctoMesh__ClientSecret; without it the
// app does not start (options are validated on start-up).
builder.Services.AddOctoMesh(builder.Configuration);

// Read-through layer: frozen, complete days are kept in a local SQLite file (section "Data").
builder.Services.AddDashboardData(builder.Configuration);

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// No HTTPS redirection/HSTS: the dashboard only runs locally over http://localhost for now
// (see docu/offline-dashboard-plan.md). TLS comes with the Kubernetes Ingress later.
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

/// <summary>Entry point; public so that integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;
