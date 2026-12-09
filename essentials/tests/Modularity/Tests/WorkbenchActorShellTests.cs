using Elsa.Activities.Design.Api;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Options;
using Elsa.Activities.Design.Core.Services;
using Elsa.Workbench.Composition;
using Elsa.Workflows.Runtime.KernelHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Modularity.Tests;

/// <summary>Tests the Workbench Actor toolbox and production configuration.</summary>
public sealed class WorkbenchActorShellTests
{
    private sealed record Activity(string ActivityTypeKey) : IActivityDefinition
    {
        public string Id => ActivityTypeKey;
        public string Category => "Test";
        public string? DisplayName => null;
        public string? Description => null;
    }

    [Fact]
    public void The_kernel_registry_reads_availability_from_the_primitives_module()
    {
        var services = new ServiceCollection();
        new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        var registry = scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var readLine = Assert.Single(registry.All, item => item.Descriptor.Type == "Elsa.ReadLine");
        var writeLine = Assert.Single(registry.All, item => item.Descriptor.Type == "Elsa.WriteLine");
        Assert.Contains("no interactive console", readLine.Unavailable, StringComparison.Ordinal);
        Assert.Null(writeLine.Unavailable);
    }

    [Fact]
    public void A_shell_can_still_apply_its_configured_toolbox_rules()
    {
        var services = new ServiceCollection();
        new ActivitiesDesignApiFeature().ConfigureServices(services);
        services.Configure<ActivityAvailabilityOptions>(options =>
        {
            options.Sets["mine"] = ["Custom.Hidden"];
            options.Exclude.Sets = ["mine"];
        });
        using var shell = services.BuildServiceProvider();
        var evaluator = new DefaultActivityAvailabilityEvaluator(shell.GetRequiredService<IOptions<ActivityAvailabilityOptions>>().Value);

        var available = evaluator.FilterAddable([new Activity("Custom.Hidden"), new Activity("Custom.Shown")]);
        Assert.Equal("Custom.Shown", Assert.Single(available).ActivityTypeKey);
    }

    [Theory]
    [InlineData("WorkflowsRuntimeApi")]
    [InlineData("WorkflowsRuntimeEntityFrameworkCore")]
    public void Workbench_refuses_retired_classic_shell_selectors(string feature)
    {
        using var configuration = new ConfigurationManager();
        configuration[$"CShells:Shells:previous:Features:{feature}:Provider"] = "SQLite";
        var environment = new HostingEnvironment { EnvironmentName = Environments.Production };

        var failure = Assert.Throws<InvalidOperationException>(() => WorkbenchRuntimeProfile.Configure(configuration, environment, []));
        Assert.Contains("The classic Workbench workflow runtime has been retired", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void Production_actor_host_keeps_unselected_artifact_persistence_unconfigured(string? selection)
    {
        const string features = "CShells:Shells:default:Features";
        const string artifact = $"{features}:WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence";
        using var configuration = new ConfigurationManager();
        configuration[$"{features}:WorkflowsRuntimeKernelHosting:Provider"] = "PostgreSql";
        if (selection is not null)
            configuration[artifact] = selection;
        var environment = new HostingEnvironment { EnvironmentName = Environments.Production };

        WorkbenchRuntimeProfile.Configure(configuration, environment, []);

        Assert.Equal(selection, configuration[artifact]);
        Assert.Empty(configuration.GetSection(artifact).GetChildren());
    }
}
