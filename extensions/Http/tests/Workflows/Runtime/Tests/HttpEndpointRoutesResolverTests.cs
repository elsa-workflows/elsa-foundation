using Elsa.Http.Core.Models;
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

        var routes = (await _resolver.ResolveRouteSetAsync()).Routes;

        Assert.Equal(["DELETE products", "GET orders/{id}", "POST orders/{id}"],
            routes.Select(route => $"{Assert.Single(route.Methods)} {route.Route}").Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("False", HttpRouteSecurityDispositionKind.Public)]
    [InlineData("True", HttpRouteSecurityDispositionKind.HostPolicy)]
    [InlineData("unreadable", HttpRouteSecurityDispositionKind.HostPolicy)]
    public async Task Only_an_explicitly_anonymous_trigger_is_listed_as_public(string sourceAccess, HttpRouteSecurityDispositionKind expected)
    {
        _reserved.Reserve("orders", sourceAccess: sourceAccess);

        var route = Assert.Single((await _resolver.ResolveRouteSetAsync()).Routes);

        Assert.Equal(expected, Assert.IsType<HttpRouteSecurityDispositionMetadata>(Assert.Single(route.Metadata)).Kind);
    }

    [Fact]
    public async Task The_fingerprint_moves_with_a_new_revision_and_returns_with_the_same_rows()
    {
        var empty = await Fingerprint();
        _reserved.Reserve("orders");
        var first = await Fingerprint();
        Assert.Equal(first, await Fingerprint());

        _reserved.Reserve("orders", revision: 2);
        Assert.NotEqual(first, await Fingerprint());

        _reserved.Release("orders");
        Assert.Equal(empty, await Fingerprint());
    }

    [Fact]
    public async Task A_shell_without_a_reservation_store_has_no_routes() =>
        Assert.Empty((await new HttpEndpointRoutesResolver().ResolveRouteSetAsync()).Routes);

    private async Task<string> Fingerprint() => (await _resolver.ResolveRouteSetAsync()).Fingerprint;
}
