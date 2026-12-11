using Elsa.Activities.Http.Connections;
using Elsa.Connections.Workflows.Features;
using Elsa.Connections.Workflows.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Elsa.Connections.Tests;

/// <summary>What the Actor HTTP Connections feature registers for the kernel host.</summary>
public sealed class ActorHttpConnectionsFeatureTests
{
    // #6396: a connector activity applies its bound connection through IHttpConnectionApplicator in its run's scope.
    [Fact]
    public void The_feature_replaces_the_unbound_connection_applicator_a_feature_registered_first()
    {
        var services = new ServiceCollection();
        services.TryAddScoped<IHttpConnectionApplicator, UnboundHttpConnectionApplicator>();

        new ActorHttpConnectionsFeature().ConfigureServices(services);

        var applicator = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHttpConnectionApplicator));
        Assert.Equal((typeof(HttpConnectionApplicator), ServiceLifetime.Scoped), (applicator.ImplementationType, applicator.Lifetime));
    }

    [Fact]
    public void An_unbound_default_registered_after_the_feature_is_not_added()
    {
        var services = new ServiceCollection();

        new ActorHttpConnectionsFeature().ConfigureServices(services);
        services.TryAddScoped<IHttpConnectionApplicator, UnboundHttpConnectionApplicator>();

        Assert.Equal(typeof(HttpConnectionApplicator),
            Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHttpConnectionApplicator)).ImplementationType);
    }

    [Fact]
    public void The_feature_keeps_the_protected_job_applier()
    {
        var services = new ServiceCollection();

        new ActorHttpConnectionsFeature().ConfigureServices(services);

        Assert.Equal(typeof(ActorHttpConnectionApplicator),
            Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IWorkflowHttpConnectionApplier)).ImplementationType);
    }
}
