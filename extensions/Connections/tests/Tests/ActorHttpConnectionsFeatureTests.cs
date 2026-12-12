using Elsa.Activities.Http;
using Elsa.Activities.Http.Connections;
using Elsa.Activities.Http.Constants;
using Elsa.Connections.Http;
using Elsa.Connections.Workflows.Extensions;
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

    // A connector activity's named client must not follow a redirect natively: that keeps an api-key header or query value
    // on a hop to another origin. The redirect handler follows instead and strips what a connection applied.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_named_client_follows_redirects_through_the_connection_redirect_handler(bool primaryFirst)
    {
        var services = new ServiceCollection().AddLogging();
        if (primaryFirst) AddKernelPrimaryHandler(services);
        new ActorHttpConnectionsFeature().ConfigureServices(services);
        if (!primaryFirst) AddKernelPrimaryHandler(services);
        using var provider = services.BuildServiceProvider();

        var chain = Chain(provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(HttpActivityConstants.HttpClientName)).ToList();

        Assert.Contains(chain, handler => handler is HttpConnectionRedirectHandler);
        Assert.False(Assert.Single(chain.OfType<HttpClientHandler>()).AllowAutoRedirect);
    }

    [Fact]
    public void A_shell_that_also_composes_AddConnectionsWorkflows_gets_one_redirect_handler()
    {
        var services = new ServiceCollection().AddLogging();
        AddKernelPrimaryHandler(services);
        services.AddConnectionsWorkflows();
        new ActorHttpConnectionsFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        var chain = Chain(provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(HttpActivityConstants.HttpClientName));

        Assert.Single(chain, handler => handler is HttpConnectionRedirectHandler);
    }

    [Fact]
    public void A_primary_handler_whose_transport_cannot_be_reached_fails_the_client_build()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddHttpClient(HttpActivityConstants.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new OpaqueTransport());
        new ActorHttpConnectionsFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        var refused = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(HttpActivityConstants.HttpClientName));
        Assert.Contains(nameof(OpaqueTransport), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_primary_handler_that_wraps_a_transport_has_the_transport_stop_following_redirects()
    {
        var transport = new HttpClientHandler { AllowAutoRedirect = true };
        var services = new ServiceCollection().AddLogging();
        services.AddHttpClient(HttpActivityConstants.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Wrapper(transport));
        new ActorHttpConnectionsFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(HttpActivityConstants.HttpClientName);

        Assert.False(transport.AllowAutoRedirect);
    }

    // The named client as the kernel's HTTP activities feature registers it: a primary handler that follows redirects itself.
    private static void AddKernelPrimaryHandler(IServiceCollection services) =>
        new KernelActivitiesHttpFeature().ConfigureServices(services);

    private sealed class OpaqueTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Wrapper(HttpMessageHandler inner) : DelegatingHandler(inner);

    private static IEnumerable<HttpMessageHandler> Chain(HttpMessageHandler? handler)
    {
        for (; handler is not null; handler = (handler as DelegatingHandler)?.InnerHandler)
            yield return handler;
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
