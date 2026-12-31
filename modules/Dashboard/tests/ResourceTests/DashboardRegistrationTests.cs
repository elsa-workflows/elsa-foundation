using Elsa.Studio.Dashboard.Core;
using Elsa.Studio.Dashboard.Core.Query;
using Elsa.Studio.Dashboard.Core.Resources;
using Elsa.Studio.Dashboard.Management;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Studio.Dashboard.ResourceTests;

public sealed class DashboardRegistrationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_shell_and_plain_DI_preserve_a_single_scoped_host_selection(bool hostFirst)
    {
        var services = new ServiceCollection();
        var feature = new DashboardManagementFeature();
        if (!hostFirst)
            feature.ConfigureServices(services);

        services.UseDashboardQueryService<DashboardQueryExecutionFixture>();
        services.UseDashboardDefinitionValidator<ResourceValidator>();
        if (hostFirst)
            feature.ConfigureServices(services);
        services.AddDashboardManagement();
        services.ValidateDashboardManagement();

        using var provider = services.BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var query = Assert.Single(first.ServiceProvider.GetServices<IDashboardQueryService>());
        Assert.IsType<DashboardQueryExecutionFixture>(query);
        Assert.Same(query, first.ServiceProvider.GetRequiredService<IDashboardQueryService>());
        Assert.NotSame(query, second.ServiceProvider.GetRequiredService<IDashboardQueryService>());
        Assert.IsType<ResourceValidator>(Assert.Single(first.ServiceProvider.GetServices<IDashboardDefinitionValidator>()));
    }

    [Fact]
    public void A_conflicting_selection_leaves_the_host_policy_and_keyed_services_intact()
    {
        var services = new ServiceCollection();
        services.AddKeyedScoped<IDashboardDefinitionValidator, ResourceValidator>("preview");
        services.AddDashboardResources();
        services.UseDashboardDefinitionValidator<ResourceValidator>();
        services.AddDashboardManagement();
        var original = services.ToArray();

        Assert.Throws<InvalidOperationException>(() => services.UseDashboardDefinitionValidator<ResourceValidator>());

        Assert.Equal(original, services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<IDashboardDefinitionValidator>();
        var preview = scope.ServiceProvider.GetRequiredKeyedService<IDashboardDefinitionValidator>("preview");
        Assert.IsType<ResourceValidator>(validator);
        Assert.NotSame(preview, validator);
    }

    [Fact]
    public void A_host_validator_can_replace_the_unavailable_default_before_management_is_enabled()
    {
        var services = new ServiceCollection();
        services.AddDashboardResources();
        var validator = new ResourceValidator();
        services.AddSingleton<IDashboardDefinitionValidator>(validator);

        services.AddDashboardManagement();

        using var provider = services.BuildServiceProvider();
        Assert.Same(validator, Assert.Single(provider.GetServices<IDashboardDefinitionValidator>()));
    }
}
