using System.ComponentModel.DataAnnotations;
using EgDashboard.OctoMesh;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EgDashboard.OctoMesh.Tests;

public class OctoMeshOptionsTests
{
    private static List<ValidationResult> Validate(OctoMeshOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }

    [Theory]
    [InlineData("https://assets.machasing.com")]
    [InlineData("https://assets.machasing.com/")]
    public void GraphQl_url_is_built_from_assets_url_and_tenant(string assets)
    {
        var options = new OctoMeshOptions { Tenant = "eg-ttm", AssetsUrl = new Uri(assets) };

        Assert.Equal("https://assets.machasing.com/tenants/eg-ttm/GraphQL", options.GraphQlUrl.ToString());
    }

    [Fact]
    public void Defaults_point_to_the_lab_platform()
    {
        var options = new OctoMeshOptions();

        Assert.Equal("https://connect.machasing.com/connect/token", options.TokenUrl.ToString());
        Assert.Equal("octo_api", options.Scope);
        Assert.Equal("ec0000000000000000000a01", options.QuarterHourArchiveId);
    }

    [Fact]
    public void Complete_options_are_valid()
    {
        Assert.Empty(Validate(Test.Options()));
    }

    [Theory]
    [InlineData("../other-tenant")]
    [InlineData("EG-TTM")]
    [InlineData("eg ttm")]
    [InlineData("")]
    public void Tenant_must_be_a_plain_name(string tenant)
    {
        var options = Test.Options();
        options.Tenant = tenant;

        Assert.Contains(Validate(options), r => r.MemberNames.Contains(nameof(OctoMeshOptions.Tenant)));
    }

    [Fact]
    public void Missing_secret_is_invalid()
    {
        var options = Test.Options();
        options.ClientSecret = "";

        Assert.Contains(Validate(options), r => r.MemberNames.Contains(nameof(OctoMeshOptions.ClientSecret)));
    }

    [Fact]
    public void AddOctoMesh_binds_configuration_and_registers_one_token_provider()
    {
        using var services = Services(new Dictionary<string, string?>
        {
            ["OctoMesh:Tenant"] = "eg-ttm",
            ["OctoMesh:ClientId"] = "eg-ttm-api",
            ["OctoMesh:ClientSecret"] = "x",
            ["OctoMesh:AttemptTimeout"] = "00:00:20",
        });

        var options = services.GetRequiredService<IOptions<OctoMeshOptions>>().Value;
        Assert.Equal("eg-ttm", options.Tenant);
        Assert.Equal(TimeSpan.FromSeconds(20), options.AttemptTimeout);
        Assert.Same(services.GetRequiredService<IAccessTokenProvider>(), services.GetRequiredService<IAccessTokenProvider>());
        Assert.IsType<GraphQlClient>(services.GetRequiredService<IGraphQlClient>());
    }

    [Fact]
    public void AddOctoMesh_rejects_missing_secret_when_options_are_used()
    {
        using var services = Services(new Dictionary<string, string?>
        {
            ["OctoMesh:Tenant"] = "eg-ttm",
            ["OctoMesh:ClientId"] = "eg-ttm-api",
        });

        var ex = Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IOptions<OctoMeshOptions>>().Value);
        Assert.Contains("ClientSecret", ex.Message);
    }

    private static ServiceProvider Services(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new ServiceCollection().AddLogging().AddOctoMesh(configuration).BuildServiceProvider();
    }
}
