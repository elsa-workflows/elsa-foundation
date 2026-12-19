using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Http.Kernel;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpWorkflowTriggerIndexTests
{
    private readonly HttpWorkflowTriggerIndex _routes = new(new RuntimeTriggerCapabilities(true)
    {
        ServedRequestStarts = true,
        ServedRequestWaits = true
    });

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
        var inputs = waiting.LiteralInputs.ToDictionary();
        inputs[nameof(HttpEndpoint.ResponseMode)] = JsonSerializer.SerializeToElement("Async");

        var result = _routes.Check([waiting with { LiteralInputs = inputs }], []);

        Assert.Equal("http.route.invalid-response-mode", Assert.Single(result.Refusals).Code);
        Assert.Empty(result.Starts);
    }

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
