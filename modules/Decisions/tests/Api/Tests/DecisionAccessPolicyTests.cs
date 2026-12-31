using Elsa.Decisions.Design;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Decisions.Api.Tests;

public sealed class DecisionAccessPolicyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_host_can_select_a_scoped_policy_before_or_after_HTTP_registration(bool hostFirst)
    {
        var services = new ServiceCollection();
        var api = new DecisionsApiFeature();
        if (hostFirst)
            services.UseDecisionsAccessPolicy<HostPolicy>();
        api.ConfigureServices(services);
        if (!hostFirst)
            services.UseDecisionsAccessPolicy<HostPolicy>();

        using var provider = services.BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var policy = Assert.Single(first.ServiceProvider.GetServices<IDecisionAccessPolicy>());
        Assert.IsType<HostPolicy>(policy);
        Assert.Same(policy, first.ServiceProvider.GetRequiredService<IDecisionAccessPolicy>());
        Assert.NotSame(policy, second.ServiceProvider.GetRequiredService<IDecisionAccessPolicy>());
    }

    [Fact]
    public void Competing_explicit_policies_are_rejected_without_replacing_the_first()
    {
        var services = new ServiceCollection().UseDecisionsAccessPolicy<HostPolicy>();
        var original = services.ToArray();

        Assert.Throws<InvalidOperationException>(() => services.UseDecisionsAccessPolicy<HttpDecisionAccessPolicy>());
        Assert.Equal(original, services);
    }

    [Fact]
    public void A_host_factory_survives_HTTP_registration_and_rejects_another_explicit_selection()
    {
        var services = new ServiceCollection();
        var hostPolicy = new HostPolicy();
        services.AddScoped<IDecisionAccessPolicy>(_ => hostPolicy);

        new DecisionsApiFeature().ConfigureServices(services);
        Assert.Throws<InvalidOperationException>(() => services.UseDecisionsAccessPolicy<HttpDecisionAccessPolicy>());

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Same(hostPolicy, Assert.Single(scope.ServiceProvider.GetServices<IDecisionAccessPolicy>()));
    }

    [Fact]
    public void Repeating_the_same_adapter_preserves_keyed_policies_and_refuses_a_competing_default()
    {
        var services = new ServiceCollection();
        var keyedPolicy = new HostPolicy();
        services.AddKeyedSingleton<IDecisionAccessPolicy>("audit", keyedPolicy);

        services.AddDecisionsDesign<HttpDecisionAccessPolicy>();
        services.AddDecisionsDesign<HttpDecisionAccessPolicy>();
        Assert.Throws<InvalidOperationException>(() => services.AddDecisionsDesign<HostPolicy>());

        var policy = Assert.Single(services, descriptor =>
            !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IDecisionAccessPolicy));
        Assert.Equal(typeof(HttpDecisionAccessPolicy), policy.ImplementationType);
        using var provider = services.BuildServiceProvider();
        Assert.Same(keyedPolicy, provider.GetRequiredKeyedService<IDecisionAccessPolicy>("audit"));
    }

    private sealed class HostPolicy : IDecisionAccessPolicy
    {
        public ValueTask<bool> IsAllowedAsync(DecisionCaller caller, string permission, object? resource = null,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    }
}
