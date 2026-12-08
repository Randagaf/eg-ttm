using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace EgDashboard.IntegrationTests.E2E;

/// <summary>The dashboard on real Kestrel with its static files (incl. blazor.web.js), reading the data cache against the fake OctoMesh.</summary>
public sealed class BrowserAppFactory : DashboardFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseStaticWebAssets(); // serve the framework scripts outside Development, as the published app does
    }
}

/// <summary>
/// Clicks through the dashboard in a real browser (the installed Microsoft Edge, headless), so the
/// interactive Blazor connection is part of the test. Opt-in: EG_E2E_TESTS=1.
/// </summary>
[Trait("Category", "E2E")]
public sealed class BrowserTests : IAsyncLifetime
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("EG_E2E_TESTS") == "1";

    private BrowserAppFactory? _app;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private string _baseUrl = "";

    public async ValueTask InitializeAsync()
    {
        if (!Enabled)
        {
            return;
        }

        _app = new BrowserAppFactory();
        _app.UseKestrel(0);
        _app.StartServer();
        _baseUrl = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge", Headless = true });
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();
        _app?.Dispose();
    }

    private async Task<IPage> Open(string path)
    {
        Assert.SkipUnless(Enabled, "Browser test: set EG_E2E_TESTS=1 to run it (needs Microsoft Edge).");
        var page = await _browser!.NewPageAsync();
        await page.GotoAsync(_baseUrl + path);
        return page;
    }

    /// <summary>
    /// Clicks until the expected effect shows: right after loading, the page is prerendered HTML and
    /// clicks do nothing until the interactive connection is up.
    /// </summary>
    private static async Task ClickUntil(ILocator target, Func<Task<bool>> done, int seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            await target.ClickAsync();
            for (var i = 0; i < 5; i++)
            {
                if (await done())
                {
                    return;
                }

                await Task.Delay(100);
            }
        }

        Assert.Fail("The page did not react to the click (no interactive Blazor connection?).");
    }

    [Fact]
    public async Task Framework_script_loads_so_the_page_can_become_interactive()
    {
        var page = await Open("/status");

        var response = await page.Context.APIRequest.GetAsync(_baseUrl + "/" + await page.Locator("script[src*='blazor.web']").GetAttributeAsync("src"));

        Assert.Equal(200, response.Status);
    }

    [Fact]
    public async Task Overview_preset_button_changes_the_date_range()
    {
        var page = await Open("/");

        await ClickUntil(page.GetByRole(AriaRole.Button, new() { Name = "Last 7 days" }),
            () => Task.FromResult(page.Url.Contains("from=2026-11-08", StringComparison.Ordinal)));

        Assert.Contains("to=2026-11-14", page.Url);
        await Assertions.Expect(page.Locator(".table-view tbody tr")).ToHaveCountAsync(7);
    }

    [Fact]
    public async Task Day_profile_previous_day_button_navigates()
    {
        var page = await Open("/day?date=2026-11-02");

        await ClickUntil(page.GetByRole(AriaRole.Button, new() { Name = "Previous day" }),
            () => Task.FromResult(page.Url.Contains("date=2026-11-01", StringComparison.Ordinal)));

        await Assertions.Expect(page.Locator("figcaption")).ToContainTextAsync("Sun 2026-11-01");
    }

    [Fact]
    public async Task Hovering_the_chart_shows_the_tooltip()
    {
        var page = await Open("/day?date=2026-11-02");
        var column = page.Locator("rect.hit").Nth(48); // 12:00-12:15 Vienna = 11:00Z, the slot with values

        var until = DateTime.UtcNow.AddSeconds(20);
        while (await page.Locator(".tooltip").CountAsync() == 0 && DateTime.UtcNow < until)
        {
            await page.Mouse.MoveAsync(0, 0);
            await column.HoverAsync(new() { Force = true });
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        await Assertions.Expect(page.Locator(".tooltip")).ToContainTextAsync("12:00");
        await Assertions.Expect(page.Locator(".tooltip")).ToContainTextAsync("19.0 kWh");
    }

    [Fact]
    public async Task Metering_point_type_filter_filters_the_table()
    {
        var page = await Open("/metering-points");
        await Assertions.Expect(page.Locator("tbody tr")).ToHaveCountAsync(2);

        var until = DateTime.UtcNow.AddSeconds(20);
        while (await page.Locator("tbody tr").CountAsync() != 1 && DateTime.UtcNow < until)
        {
            await page.Locator("select").SelectOptionAsync("");
            await page.Locator("select").SelectOptionAsync("Producer");
            await Task.Delay(300, TestContext.Current.CancellationToken);
        }

        await Assertions.Expect(page.Locator("tbody tr")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("tbody")).ToContainTextAsync("PV-Anlage 002");
    }
}
