using Elsa.Workflows.Runtime.Http.Contracts;
using Elsa.Workflows.Runtime.Http.Models;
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
        await _synchronizer.RefreshAsync();

        Assert.False(await _synchronizer.ConvergeAsync());
        Assert.False(await _synchronizer.ConvergeAsync());
        Assert.Equal(1, _routeTable.RefreshCount);
    }

    [Fact]
    public async Task A_check_picks_up_added_and_removed_routes()
    {
        await _synchronizer.RefreshAsync();

        _reserved.Reserve("orders");
        Assert.True(await _synchronizer.ConvergeAsync());
        Assert.Equal(["orders"], _routeTable.RouteTemplates);

        _reserved.Release("orders");
        Assert.True(await _synchronizer.ConvergeAsync());
        Assert.Empty(_routeTable.RouteTemplates);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_check_rebuilds_after_a_failed_load_even_without_changes(bool failDuringCheck)
    {
        _reserved.Reserve("orders");
        await _synchronizer.RefreshAsync();
        if (failDuringCheck)
            _reserved.Reserve("orders", revision: 2);

        _routeTable.FailNextRefresh = true;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (failDuringCheck)
                await _synchronizer.ConvergeAsync();
            else
                await _synchronizer.RefreshAsync();
        });

        Assert.True(await _synchronizer.ConvergeAsync());
        Assert.Equal(2, _routeTable.RefreshCount);
    }

    [Fact]
    public async Task A_failed_read_reaches_the_caller_and_the_next_check_catches_up()
    {
        await _synchronizer.RefreshAsync();
        _reserved.Reserve("orders");

        _reserved.FailNextRead = true;
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _synchronizer.ConvergeAsync());
        Assert.Empty(_routeTable.RouteTemplates);

        Assert.True(await _synchronizer.ConvergeAsync());
        Assert.Equal(["orders"], _routeTable.RouteTemplates);
    }

    [Fact]
    public async Task A_refresh_waits_for_a_running_check()
    {
        var checkEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var synchronizer = Synchronizers.Build(new GatedResolver(checkEntered, releaseCheck.Task), _routeTable);

        var check = synchronizer.ConvergeAsync().AsTask();
        await checkEntered.Task;
        var refresh = synchronizer.RefreshAsync().AsTask();

        Assert.NotSame(refresh, await Task.WhenAny(refresh, Task.Delay(200)));
        releaseCheck.SetResult();
        await Task.WhenAll(check, refresh);
        Assert.Equal(2, _routeTable.RefreshCount);
    }

    private sealed class GatedResolver(TaskCompletionSource entered, Task released) : IHttpEndpointRoutesResolver
    {
        public async ValueTask<HttpEndpointRouteSet> ResolveRouteSetAsync(CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            await released;
            return new([new("orders")], "orders");
        }
    }
}
