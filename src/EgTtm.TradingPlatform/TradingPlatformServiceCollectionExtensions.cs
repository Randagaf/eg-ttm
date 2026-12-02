using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EgTtm.TradingPlatform;

public static class TradingPlatformServiceCollectionExtensions
{
    public static IServiceCollection AddTradingPlatform(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TradingPlatformOptions>()
            .Bind(configuration.GetSection(TradingPlatformOptions.SectionName))
            .Validate(HasValidSettings, "TradingPlatform requires an HTTPS base URL and API key when enabled.")
            .ValidateOnStart();

        services.AddHttpClient<ITradingPlatformClient, TradingPlatformClient>((provider, httpClient) =>
        {
            var options = provider.GetRequiredService<IOptions<TradingPlatformOptions>>().Value;
            if (!options.Enabled)
            {
                return;
            }

            var baseUrl = options.BaseUrl!;
            var baseUrlText = baseUrl.AbsoluteUri.EndsWith("/", StringComparison.Ordinal)
                ? baseUrl.AbsoluteUri
                : $"{baseUrl.AbsoluteUri}/";
            httpClient.BaseAddress = new Uri(baseUrlText, UriKind.Absolute);
            httpClient.Timeout = options.RequestTimeout;
        });

        return services;
    }

    private static bool HasValidSettings(TradingPlatformOptions options)
    {
        if (options.RequestTimeout <= TimeSpan.Zero || options.RequestTimeout > TimeSpan.FromMinutes(5))
        {
            return false;
        }

        if (!options.Enabled)
        {
            return true;
        }

        var baseUrl = options.BaseUrl;
        var isSecureUrl = baseUrl is { IsAbsoluteUri: true }
            && (baseUrl.Scheme == Uri.UriSchemeHttps
                || (baseUrl.Scheme == Uri.UriSchemeHttp && baseUrl.IsLoopback))
            && string.IsNullOrEmpty(baseUrl.Query)
            && string.IsNullOrEmpty(baseUrl.Fragment);

        return isSecureUrl && !string.IsNullOrWhiteSpace(options.ApiKey);
    }
}
