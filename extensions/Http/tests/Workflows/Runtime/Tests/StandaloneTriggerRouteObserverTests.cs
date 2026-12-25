using Elsa.Events.Core.Contracts;
using Elsa.Http.Core.Routing;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Http.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.Http.Tests;

public sealed class StandaloneTriggerRouteObserverTests
{
    [Fact]
    public async Task Committed_HTTP_changes_update_the_route_table_without_waiting_for_a_pump_tick()
    {
        using var fixture = new Fixture();
        Assert.Empty(fixture.Routes.Routes);
        await fixture.Handler.Handle(Notification("http"), default);
        Assert.Equal("orders", Assert.Single(fixture.Routes.Routes).Template);
        fixture.Resolver.Template = "changed-orders";
        await fixture.Handler.Handle(Notification("http"), default);
        Assert.Equal("changed-orders", Assert.Single(fixture.Routes.Routes).Template);
    }

    [Fact]
    public async Task Other_resource_types_do_not_read_or_refresh_HTTP_routes()
    {
        using var fixture = new Fixture();
        await fixture.Handler.Handle(Notification("event"), default);
        Assert.Equal(0, fixture.Resolver.Reads);
        Assert.Empty(fixture.Routes.Routes);
    }

    [Fact]
    public async Task Read_failure_is_reported_and_replay_can_repair_the_same_committed_change()
    {
        using var fixture = new Fixture();
        fixture.Resolver.Fail = true;
        var failure = await Assert.ThrowsAsync<TriggerOperationException>(() => fixture.Handler.Handle(Notification("http"), default));
        Assert.Equal("unavailable", failure.Code);
        Assert.IsType<IOException>(failure.InnerException);
        Assert.Equal("Committed", failure.Fields!["commitState"]);
        Assert.Equal("shell", failure.Fields["scope"]);
        Assert.Equal("tenant", failure.Fields["tenantId"]);
        Assert.Equal("trigger", failure.Fields["triggerId"]);
        Assert.Equal("2", failure.Fields["revision"]);
        Assert.Empty(fixture.Routes.Routes);
        fixture.Resolver.Fail = false;
        await fixture.Handler.Handle(Notification("http"), default);
        Assert.Equal("orders", Assert.Single(fixture.Routes.Routes).Template);
    }

    [Fact]
    public async Task Requested_cancellation_is_preserved_without_becoming_a_projection_failure()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Handler.Handle(Notification("http"), cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Empty(fixture.Routes.Routes);
    }

    private static StandaloneTriggerResourceCommitted Notification(string type) => new(new(new("shell"), "tenant"), "trigger", type, 2);
    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider provider;
        private readonly IServiceScope scope;
        internal readonly Resolver Resolver = new();
        internal IRouteTable Routes { get; }
        internal IEventHandler<StandaloneTriggerResourceCommitted> Handler { get; }
        internal Fixture()
        {
            Routes = new FakeRouteTable();
            var services = new ServiceCollection().AddLogging();
            new WorkflowsRuntimeStandaloneHttpFeature().ConfigureServices(services);
            services.AddSingleton(Routes);
            services.AddSingleton<IHttpEndpointRoutesResolver>(Resolver);
            provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            scope = provider.CreateScope();
            Handler = scope.ServiceProvider.GetRequiredService<IEventHandler<StandaloneTriggerResourceCommitted>>();
        }
        public void Dispose() { scope.Dispose(); provider.Dispose(); }
    }
    private sealed class Resolver : IHttpEndpointRoutesResolver
    {
        internal string Template = "orders";
        internal bool Fail;
        internal int Reads;
        public ValueTask<IReadOnlyList<HttpRoute>> ResolveAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            if (Fail) throw new IOException("Owned committed-route read failure");
            return ValueTask.FromResult<IReadOnlyList<HttpRoute>>([new(Template, "GET", "a trigger")]);
        }
    }
}
