using CShells;
using Elsa.Api.AspNetCore;
using Elsa.Http.Core.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Elsa.Http.Tests;

public sealed class RouteTableTests
{
    [Fact]
    public void Replacing_the_routes_removes_the_old_ones()
    {
        var table = CreateTable();
        table.Replace([Get("orders/webhook"), Get("invoices/{id}")]);

        table.Replace([Get("payments")]);

        Assert.Equal([Get("payments")], table.Routes);
        Assert.Null(table.Match("GET", "orders/webhook"));
    }

    [Fact]
    public async Task A_request_never_sees_a_half_replaced_table()
    {
        var table = CreateTable();
        HttpRoute[] first = [Get("shared"), Get("a/1"), Get("a/2")];
        HttpRoute[] second = [Get("b/1"), Get("b/2"), Get("b/3"), Get("shared")];
        table.Replace(first);

        using var stop = new CancellationTokenSource();
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
                Assert.NotNull(table.Match("GET", "shared"));
        });
        for (var i = 0; i < 2000 && !reader.IsCompleted; i++)
            table.Replace(i % 2 == 0 ? second : first);

        await stop.CancelAsync();
        await reader;
    }

    [Theory]
    [InlineData("orders/list", "orders/{id}")]
    [InlineData("orders/{id}", "{*path}")]
    [InlineData("orders/file.txt", "orders/file.{extension}")]
    public void The_most_specific_route_serves_the_request(string specific, string general)
    {
        var path = specific.Replace("{id}", "42");
        foreach (var routes in new HttpRoute[][] { [Get(specific), Get(general)], [Get(general), Get(specific)] })
        {
            var table = CreateTable();
            table.Replace(routes);

            Assert.Equal(specific, table.Match("GET", path)?.Route.Template);
        }
    }

    [Fact]
    public void A_match_has_the_values_from_the_path_and_the_defaults()
    {
        var table = CreateTable();
        table.Replace([Get("orders/{id}/{page=1}")]);

        var match = table.Match("get", "orders/42");

        Assert.NotNull(match);
        Assert.Equal("42", match.RouteValues["ID"]);
        Assert.Equal("1", match.RouteValues["page"]);
    }

    // ASP.NET reads a leading ~/ as "from the application root" and drops it.
    [Fact]
    public void A_leading_tilde_is_part_of_the_address()
    {
        var table = CreateTable();
        table.Replace([Get("~/orders"), Get("~/{*path}")]);

        Assert.Equal("~/orders", table.Match("GET", "~/orders")?.Route.Template);
        Assert.Null(table.Match("GET", "orders"));
    }

    [Fact]
    public void Each_method_can_have_its_own_route_at_one_address()
    {
        var table = CreateTable();
        var post = new HttpRoute("orders/{name}", "POST", "trigger 2");
        table.Replace([Get("orders/{id}"), post]);

        Assert.Equal(post, table.Match("POST", "orders/42")?.Route);
        Assert.Null(table.Match("DELETE", "orders/42"));
    }

    [Theory]
    [InlineData("GET")]
    [InlineData(null)]
    public void Two_routes_at_one_address_are_refused_and_the_old_routes_stay(string? method)
    {
        var table = CreateTable();
        table.Replace([Get("safe")]);

        var refusal = Assert.Throws<InvalidOperationException>(() =>
            table.Replace([new("orders/{id}", "GET", "trigger 1"), new("orders/{name}", method, "trigger 2")]));

        Assert.Contains("trigger 1", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("trigger 2", refusal.Message, StringComparison.Ordinal);
        Assert.Equal([Get("safe")], table.Routes);
    }

    [Theory]
    [InlineData("/workflows/http")]
    [InlineData("/hooks")]
    public void A_route_at_the_address_of_a_host_endpoint_is_refused(string basePath)
    {
        var table = CreateTable(basePath, Endpoint($"{basePath}/orders/{{name}}", "POST", EndpointOwnershipMetadata.Module("Elsa.Orders")));
        table.Replace([Get("orders/{id}")]);

        var refusal = Assert.Throws<InvalidOperationException>(() => table.Replace([new("orders/{id}", "POST", "trigger 1")]));

        Assert.Contains($"POST {basePath}/orders/{{id}}", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("trigger 1", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Elsa.Orders", refusal.Message, StringComparison.Ordinal);
        Assert.Equal([Get("orders/{id}")], table.Routes);
    }

    [Theory]
    [InlineData("/workflows/http/catalog/v{version:int}/{page=1}/{slug?}")]
    [InlineData("/workflows/http/catalog/v{version:int}/{**path}")]
    public void A_host_endpoint_built_without_template_text_is_compared_as_well(string template)
    {
        var pattern = RoutePatternFactory.Pattern(RoutePatternFactory.Parse(template).PathSegments);
        Assert.Null(pattern.RawText);
        var table = CreateTable("/workflows/http", Endpoint(pattern, "GET"));

        Assert.Throws<InvalidOperationException>(() => table.Replace([Get(template["/workflows/http".Length..])]));
    }

    [Fact]
    public void Endpoints_elsewhere_and_those_of_another_shell_do_not_conflict()
    {
        var table = CreateTable("/workflows/http",
            Endpoint("/orders/{id}", "GET"),
            Endpoint("/workflows/http/orders/{id}", "GET", new ShellEndpointMetadata("another-shell")));

        table.Replace([Get("orders/{id}")]);

        Assert.NotNull(table.Match("GET", "orders/42"));
    }

    private static HttpRoute Get(string template) => new(template, "GET", "a trigger");

    private static IRouteTable CreateTable(string basePath = "/workflows/http", params Endpoint[] endpoints)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new ShellSettings { Id = new ShellId("orders-shell") });
        services.AddSingleton<EndpointDataSource>(new HostEndpoints(endpoints));
        services.Configure<HttpRoutePublicationOptions>(options => options.BasePath = basePath);
        new HttpFeature().ConfigureServices(services);
        return services.BuildServiceProvider().GetRequiredService<IRouteTable>();
    }

    private static Endpoint Endpoint(string template, string method, params object[] metadata) =>
        Endpoint(RoutePatternFactory.Parse(template), method, metadata);

    private static Endpoint Endpoint(RoutePattern pattern, string method, params object[] metadata) =>
        new RouteEndpoint(_ => Task.CompletedTask, pattern, 0, new EndpointMetadataCollection([.. metadata, new HttpMethodMetadata([method])]), null);

    private sealed class HostEndpoints(IReadOnlyList<Endpoint> endpoints) : EndpointDataSource
    {
        public override IReadOnlyList<Endpoint> Endpoints => endpoints;
        public override IChangeToken GetChangeToken() => NullChangeToken.Singleton;
    }

    // CShells marks its endpoints with an internal type of this name.
    private sealed record ShellEndpointMetadata(string ShellId);
}
