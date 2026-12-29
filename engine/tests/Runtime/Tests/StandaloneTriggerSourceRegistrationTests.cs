using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class StandaloneTriggerSourceRegistrationTests
{
    private static StandaloneTriggerSourceDescriptor Descriptor(string family = "First.Event") => new("event", 1, family, new ValueTypeDescriptor("Test.Event", schemaVersion: 1));

    [Fact]
    public void Producer_registration_replays_exactly_and_refuses_conflicting_identity_or_family()
    {
        var services = new ServiceCollection();
        services.AddStandaloneTriggerIngress<FirstSource>(Descriptor());
        var count = services.Count;
        services.AddStandaloneTriggerIngress<FirstSource>(Descriptor());
        Assert.Equal(count, services.Count);
        Assert.Throws<InvalidOperationException>(() => services.AddStandaloneTriggerIngress<FirstSource>(Descriptor("Changed.Event")));
        Assert.Throws<InvalidOperationException>(() => services.AddStandaloneTriggerIngress<SecondSource>(Descriptor()));
        services.AddStandaloneTriggerIngress<SecondSource>(Descriptor("Second.Event"));
        Assert.Equal(2, services.Count(item => item.ServiceType == typeof(StandaloneTriggerSourceDescriptor) && !item.IsKeyedService));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, false)]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    public void Capability_requires_one_authorizing_context_without_invoking_callbacks(int contextCount, bool authorizes, bool expected)
    {
        var services = new ServiceCollection();
        services.AddStandaloneTriggerIngress<FirstSource>(Descriptor());
        for (var i = 0; i < contextCount; i++) services.AddScoped<IStandaloneTriggerSourceContext<FirstSource>>(_ => new Context<FirstSource>(authorizes));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Equal(expected, scope.ServiceProvider.GetRequiredService<StandaloneTriggerSourceCapability>().SupportsResourceAuthorization);
    }

    [Fact]
    public void Distinct_producers_resolve_their_own_typed_factory_port()
    {
        var services = new ServiceCollection();
        services.AddStandaloneTriggerIngress<FirstSource>(Descriptor());
        services.AddStandaloneTriggerIngress<SecondSource>(Descriptor("Second.Event"));
        services.AddScoped<IStandaloneTriggerIngressFactory, CapturingFactory>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var first = Assert.IsType<CapturedPort<FirstSource>>(scope.ServiceProvider.GetRequiredService<IStandaloneTriggerIngress<FirstSource>>());
        var second = Assert.IsType<CapturedPort<SecondSource>>(scope.ServiceProvider.GetRequiredService<IStandaloneTriggerIngress<SecondSource>>());
        Assert.Equal("First.Event", first.Descriptor.SourceFamily);
        Assert.Equal("Second.Event", second.Descriptor.SourceFamily);
        Assert.Same(first, scope.ServiceProvider.GetRequiredService<IStandaloneTriggerIngress<FirstSource>>());
    }

    private sealed class FirstSource;
    private sealed class SecondSource;
    private sealed class Context<TSource>(bool authorizes) : IStandaloneTriggerSourceContext<TSource> where TSource : class
    {
        public bool SupportsResourceAuthorization => authorizes;
        public ValueTask<StandaloneTriggerInvocationContext> GetAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("Registration must not invoke a source.");
        public ValueTask<bool> AuthorizeAsync(StandaloneTrigger trigger, StandaloneTriggerSignal signal, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Discovery must not invoke policy.");
    }
    private sealed class CapturingFactory(IServiceProvider services) : IStandaloneTriggerIngressFactory
    {
        public IStandaloneTriggerIngress<TSource> Create<TSource>() where TSource : class => new CapturedPort<TSource>(services.GetRequiredKeyedService<StandaloneTriggerSourceDescriptor>(typeof(TSource)));
    }
    private sealed class CapturedPort<TSource>(StandaloneTriggerSourceDescriptor descriptor) : IStandaloneTriggerIngress<TSource> where TSource : class
    {
        internal StandaloneTriggerSourceDescriptor Descriptor => descriptor;
        public ValueTask<StandaloneTriggerIngressResult> AdmitAsync(StandaloneTriggerSignal signal, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Registration must not admit work.");
    }
}
