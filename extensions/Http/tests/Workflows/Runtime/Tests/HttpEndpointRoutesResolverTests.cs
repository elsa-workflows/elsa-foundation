using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Http.Services;
using Xunit;

namespace Elsa.Workflows.Runtime.Http.Tests;

public sealed class HttpEndpointRoutesResolverTests
{
    private readonly ReservedRoutes _reserved = new();
    private readonly HttpEndpointRoutesResolver _resolver;

    public HttpEndpointRoutesResolverTests() => _resolver = new(_reserved, _reserved);

    [Fact]
    public async Task Every_standalone_reservation_becomes_a_route_for_its_method()
    {
        _reserved.Reserve("orders/{id}", "GET");
        _reserved.Reserve("orders/{id}", "POST");
        _reserved.Reserve("published", ownerKind: RuntimeIngressReservation.PublicationSlotOwner);
        _reserved.Reserve("products", "DELETE");

        var routes = await _resolver.ResolveAsync();

        Assert.Equal(["DELETE products", "GET orders/{id}", "POST orders/{id}"],
            routes.Select(route => $"{route.Method} {route.Template}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_shell_without_a_reservation_store_has_no_routes() =>
        Assert.Empty(await new HttpEndpointRoutesResolver().ResolveAsync());
}
