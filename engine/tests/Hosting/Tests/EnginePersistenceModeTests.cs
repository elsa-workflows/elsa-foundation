using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class EnginePersistenceModeTests
{
    [Fact]
    public void Uses_the_mode_of_the_workflow_and_otherwise_the_default_of_the_host()
    {
        var executable = Executable(Node("write", Types.WriteLine));
        var chosen = new WorkflowExecutable(executable.Identity, executable.RootActivity,
            executable.CreatedAt, executable.CompatibilityMetadata, executable.IncidentStrategy, executable.InputContract,
            executable.Dependencies, executable.RuntimeRequirements, executable.StorageDriverRequirements,
            persistenceMode: PersistenceMode.Ephemeral);

        Assert.Equal(PersistenceMode.Balanced, Resolver(new()).Resolve(executable));
        var configured = Resolver(new() { DefaultPersistenceMode = PersistenceMode.Durable });
        Assert.Equal(PersistenceMode.Durable, configured.Resolve(executable));
        Assert.Equal(PersistenceMode.Ephemeral, configured.Resolve(chosen));
    }

    [Fact]
    public void The_default_of_the_host_does_not_keep_the_runs_of_a_workflow_that_needs_them_recorded_in_memory()
    {
        var workflow = Executable(Node("write", Types.WriteLine));

        foreach (var recorded in new[] { WithActivationStrategy(workflow, "Singleton"), WithIncidentStrategy(workflow, IncidentStrategyBuiltIns.WaitForRetryReference) })
        {
            Assert.Equal(PersistenceMode.Balanced, Resolver(new() { DefaultPersistenceMode = PersistenceMode.Ephemeral }).Resolve(recorded));
            Assert.Equal(PersistenceMode.Durable, Resolver(new() { DefaultPersistenceMode = PersistenceMode.Durable }).Resolve(recorded));
        }
    }

    [Fact]
    public void Keeps_a_resolver_the_host_registered()
    {
        var custom = new CustomResolver();
        Assert.Same(custom, Resolver(new(), custom));
    }

    private static IRuntimePersistenceModeResolver Resolver(WorkflowsEngineFeature feature, IRuntimePersistenceModeResolver? registered = null)
    {
        var services = new ServiceCollection();
        if (registered is not null) services.AddSingleton(registered);
        feature.ConfigureServices(services);
        return services.BuildServiceProvider().GetRequiredService<IRuntimePersistenceModeResolver>();
    }

    private sealed class CustomResolver : IRuntimePersistenceModeResolver
    {
        public PersistenceMode Default => PersistenceMode.Durable;

        public PersistenceMode Resolve(WorkflowExecutable executable) => PersistenceMode.Durable;
    }
}
