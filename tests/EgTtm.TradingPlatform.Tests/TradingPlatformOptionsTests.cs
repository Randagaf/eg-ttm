using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EgTtm.TradingPlatform.Tests;

public sealed class TradingPlatformOptionsTests
{
    private static ServiceProvider Build(Dictionary<string, string?> settings) =>
        new ServiceCollection()
            .AddLogging()
            .AddTradingPlatform(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
            .BuildServiceProvider();

    [Fact]
    public async Task Client_is_disabled_by_default_and_sends_nothing()
    {
        using var services = Build([]);
        var client = services.GetRequiredService<ITradingPlatformClient>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetMarketAsync(new DateOnly(2026, 11, 28), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("http://platform.example.test", "key")]   // not HTTPS and not loopback
    [InlineData("https://platform.example.test", "")]     // no API key
    [InlineData("https://platform.example.test?x=1", "key")]
    public void Enabled_client_needs_an_https_url_and_an_api_key(string baseUrl, string apiKey)
    {
        using var services = Build(new()
        {
            ["TradingPlatform:Enabled"] = "true",
            ["TradingPlatform:BaseUrl"] = baseUrl,
            ["TradingPlatform:ApiKey"] = apiKey,
        });

        Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IOptions<TradingPlatformOptions>>().Value);
    }
}
