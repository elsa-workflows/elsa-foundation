using Elsa.Workflows.Runtime.Http.Services;
using Xunit;

namespace Elsa.Workflows.Runtime.Http.Tests;

/// <summary>
/// A node picks up triggers another node changed, which reach it only through the shared store. The check must rebuild
/// exactly when the routes changed: a missed rebuild is a silent 404, a needless one runs on every node, every tick.
/// </summary>
[Collection(RouteTableTelemetryCollection.Name)]
public sealed class HttpEndpointRouteTableConvergenceTests
{
    private readonly ReservedRoutes _reserved = new();
    private readonly FakeRouteTable _routeTable = new();
    private readonly HttpEndpointRouteTableSynchronizer _synchronizer;

    public HttpEndpointRouteTableConvergenceTests() => _synchronizer = Synchronizers.Build(_reserved, _routeTable);

    [Fact]
    public async Task The_first_check_loads_the_table()
    {
        _reserved.Reserve("orders");

        Assert.True(await _synchronizer.ConvergeAsync());
        Assert.Equal(["orders"], _routeTable.RouteTemplates);
    }

    [Fact]
    public async Task A_check_without_changes_leaves_the_table_alone()
    {
        _reserved.Reserve("orders");
        await _synchronizer.ConvergeAsync();

        Assert.False(await _synchronizer.ConvergeAsync());
        Assert.False(await _synchronizer.ConvergeAsync());
        Assert.Equal(1, _routeTable.Replacements);
    }

    [Fact]
    public async Task A_check_picks_up_added_and_removed_routes()
    {
        await _synchronizer.ConvergeAsync();

        _reserved.Reserve("orders");
        Assert.True(await _synchronizer.ConvergeAsync());
        Assert.Equal(["orders"], _routeTable.RouteTemplates);

        _reserved.Release("orders");
        Assert.True(await _synchronizer.ConvergeAsync());
        Assert.Empty(_routeTable.RouteTemplates);
    }

    [Fact]
    public async Task A_new_revision_of_the_same_route_leaves_the_table_alone()
    {
        _reserved.Reserve("orders");
        await _synchronizer.ConvergeAsync();

        _reserved.Reserve("orders", revision: 2);

        Assert.False(await _synchronizer.ConvergeAsync());
    }

    [Fact]
    public async Task A_check_tries_refused_routes_again()
    {
        await _synchronizer.ConvergeAsync();
        _reserved.Reserve("orders");
        _routeTable.RefuseNext = true;
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _synchronizer.ConvergeAsync());

        Assert.True(await _synchronizer.ConvergeAsync());
        Assert.Equal(["orders"], _routeTable.RouteTemplates);
    }

    [Fact]
    public async Task A_failed_read_reaches_the_caller_and_the_next_check_catches_up()
    {
        await _synchronizer.ConvergeAsync();
        _reserved.Reserve("orders");

        _reserved.FailNextRead = true;
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _synchronizer.ConvergeAsync());
        Assert.Empty(_routeTable.RouteTemplates);

        Assert.True(await _synchronizer.ConvergeAsync());
        Assert.Equal(["orders"], _routeTable.RouteTemplates);
    }
}
