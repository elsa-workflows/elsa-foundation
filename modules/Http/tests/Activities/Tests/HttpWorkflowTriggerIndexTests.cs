using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Elsa.Activities.Http.Routing;
using Elsa.Activities.Http.StandaloneTriggers;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpWorkflowTriggerIndexTests
{
    private readonly HttpWorkflowTriggerIndex _routes = new(new RuntimeTriggerCapabilities(true)
    {
        ServedRequestStarts = true,
        ServedRequestWaits = true
    }, HttpEndpointAuthorizationFixture.Create());

    [Theory]
    [InlineData("missing", "http.route.missing-path")]
    [InlineData("computed", "http.route.computed-input")]
    [InlineData("null", "http.route.null-path")]
    public void Refuses_distinct_unauditable_route_bindings(string kind, string code)
    {
        var path = kind == "null" ? JsonSerializer.SerializeToElement<object?>(null) : (JsonElement?)null;

        var result = _routes.Check([Candidate("incoming", path, kind != "missing", true)], []);

        Assert.Equal(code, Assert.Single(result.Refusals).Code);
        Assert.Empty(result.Starts);
    }

    [Fact]
    public void A_host_installed_claim_reserves_the_same_method_and_shape_as_a_publication()
    {
        var host = Candidate("built-in", JsonSerializer.SerializeToElement("orders/{id}"), true, true);
        var publication = Candidate("published", JsonSerializer.SerializeToElement("orders/{order}"), true, true);

        var result = _routes.Check([publication], [host]);

        Assert.Equal("http.route.conflict", Assert.Single(result.Refusals).Code);
        Assert.Empty(result.Starts);
    }

    [Fact]
    public void Refuses_async_mode_for_a_waiting_endpoint()
    {
        var waiting = Candidate("waiting", JsonSerializer.SerializeToElement("orders"), true, false);

        var result = _routes.Check([With(waiting, nameof(HttpEndpoint.ResponseMode), "Async")], []);

        Assert.Equal("http.route.invalid-response-mode", Assert.Single(result.Refusals).Code);
        Assert.Empty(result.Starts);
    }

    [Fact]
    public async Task One_start_serves_every_method_it_names()
    {
        var start = Candidate("orders", ["post", "GET", "POST"]);

        var result = _routes.Check([start], []);

        Assert.Empty(result.Refusals);
        var key = Assert.Single(result.Starts).Value;
        Assert.Equal("http:GET,POST:orders", key.Key);
        await _routes.ApplyAsync([start with { Start = key, ServedStart = "served" }], 1);
        Assert.Equal("GET", _routes.Match("get", "/orders")!.Method);
        Assert.Equal("POST", _routes.Match("POST", "/orders")!.Method);
        Assert.Null(_routes.Match("DELETE", "/orders"));
    }

    [Theory]
    [InlineData("DELETE", null)]
    [InlineData("POST", "http.route.conflict")]
    public void Two_starts_on_one_route_conflict_when_they_share_a_method(string method, string? code)
    {
        var result = _routes.Check([Candidate("second", [method, "PUT"])], [Candidate("first", ["GET", "POST"])]);

        Assert.Equal(code, result.Refusals.SingleOrDefault()?.Code);
    }

    [Theory]
    [InlineData("GET,POST")]
    [InlineData(" ")]
    public void Refuses_a_method_that_is_not_a_word(string method)
    {
        var result = _routes.Check([Candidate("orders", [method])], []);

        Assert.Equal("http.route.invalid-method", Assert.Single(result.Refusals).Code);
    }

    [Fact]
    public void No_method_means_get()
    {
        var result = _routes.Check([Candidate("orders", [])], []);

        Assert.Equal("http:GET:orders", Assert.Single(result.Starts).Value.Key);
    }

    [Theory]
    [InlineData(nameof(HttpEndpoint.Authorize))]
    [InlineData(nameof(HttpEndpoint.Policy))]
    public void Refuses_protection_that_is_only_known_while_the_workflow_runs(string input)
    {
        var endpoint = Candidate("orders", ["GET"]);

        var result = _routes.Check([endpoint with { BoundInputs = endpoint.BoundInputs.Append(input).ToHashSet() }], []);

        Assert.Equal("http.route.computed-input", Assert.Single(result.Refusals).Code);
    }

    [Fact]
    public void Two_waits_on_one_route_conflict_when_their_protection_differs()
    {
        var open = Candidate("open", JsonSerializer.SerializeToElement("orders"), true, false);

        var result = _routes.Check([With(open, nameof(HttpEndpoint.Policy), "clerks")], [open]);

        Assert.Equal("http.route.conflict", Assert.Single(result.Refusals).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_waiting_endpoint_keeps_a_host_without_request_waits_from_a_standalone_request(bool starts)
    {
        var endpoint = Candidate("orders", JsonSerializer.SerializeToElement("orders"), true, starts);
        var check = _routes.Check([endpoint], []);
        await _routes.ApplyAsync([starts ? endpoint with { Start = check.Starts["entry"], ServedStart = "served" } : endpoint], 1);
        var request = new RuntimeIngressWaitCandidate("http", "route-match",
            JsonSerializer.SerializeToElement(new { method = "GET", path = "orders" }), new Dictionary<string, string>());

        Assert.Equal(starts, new HttpPreparedRequestTransport(_routes).QualifiesAcceptedRoute(request, requireIndependentTarget: true));
    }

    private static ServedTrigger Candidate(string id, string[] methods) =>
        With(Candidate(id, JsonSerializer.SerializeToElement("orders"), true, true), nameof(HttpEndpoint.SupportedMethods), methods);

    private static ServedTrigger With(ServedTrigger candidate, string input, object value) => candidate with
    {
        LiteralInputs = new Dictionary<string, JsonElement>(candidate.LiteralInputs) { [input] = JsonSerializer.SerializeToElement(value) }
    };

    private static ServedTrigger Candidate(string id, JsonElement? path, bool bound, bool starts)
    {
        var inputs = new Dictionary<string, JsonElement>
        {
            [nameof(HttpEndpoint.CanStartWorkflow)] = JsonSerializer.SerializeToElement(starts)
        };
        if (path is { } value) inputs[nameof(HttpEndpoint.Path)] = value;
        var bindings = inputs.Keys.ToHashSet(StringComparer.Ordinal);
        if (bound) bindings.Add(nameof(HttpEndpoint.Path));
        return new(id, id, "entry", HttpEndpoint.ActivityType, inputs, bindings, starts);
    }
}
