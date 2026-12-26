using Elsa.Workflows.Runtime.Http.Routes;
using Xunit;

namespace Elsa.Workflows.Runtime.Http.Tests;

public sealed class UpdateRouteTableStartupTaskTests
{
    [Fact]
    public async Task Startup_loads_the_reserved_routes()
    {
        var reserved = new ReservedRoutes();
        var routeTable = new FakeRouteTable();
        reserved.Reserve("orders/{id}");
        reserved.Reserve("products", "POST");

        await new UpdateRouteTableStartupTask(Synchronizers.Build(reserved, routeTable)).ExecuteAsync(CancellationToken.None);

        Assert.Equal(["orders/{id}", "products"], routeTable.RouteTemplates.Order(StringComparer.Ordinal));
    }
}
