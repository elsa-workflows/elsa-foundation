using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Xunit;
using Elsa.Activities.Testing;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpEndpointConformanceTests
{
    private static readonly ActivityExecutionContext Context = new("run", "endpoint", "-", 0, "effect");

    [Fact]
    public Task Endpoint_replays_distinct_method_waits_and_returns_the_received_request() => Check(async run =>
    {
        var suspended = await run.ExecuteAsync(Context);
        Assert.Equal(ActivityTransitionKind.Suspend, suspended.Kind);
        var waits = suspended.Waits!.Select(wait => Assert.IsType<Wait.Event>(wait)).ToArray();
        Assert.Equal(["http:GET=orders/7", "http:POST=orders/7"], waits.Select(wait => wait.Key));
        Assert.All(waits, wait => Assert.Equal("orders/{id}", wait.MatchStamp));

        var request = JsonSerializer.SerializeToElement(new { method = "POST", path = "/orders/7", routeValues = new { id = "7" }, body = new { quantity = 3 } });
        var completed = await run.ResumeAsync(Context, request);
        Assert.Equal(ActivityTransitionKind.Complete, completed.Kind);
        var result = Assert.IsType<JsonElement>(completed.Result);
        Assert.Equal("7", result.GetProperty("routeData").GetProperty("id").GetString());
        Assert.Equal(3, result.GetProperty("parsedContent").GetProperty("quantity").GetInt32());
        Assert.Null(completed.Waits);
    });

    [Theory]
    [InlineData(true, null, "http:GET[]=orders/7")]
    [InlineData(true, "clerks", "http:GET[clerks]=orders/7")]
    [InlineData(false, "clerks", "http:GET[clerks]=orders/7")]
    public Task A_protected_endpoint_waits_on_a_key_that_an_open_route_does_not_reach(bool authorize, string? policy, string key) =>
        Check(async run =>
        {
            var wait = Assert.IsType<Wait.Event>(Assert.Single((await run.ExecuteAsync(Context)).Waits!));
            Assert.Equal(key, wait.Key);
        }, endpoint =>
        {
            endpoint.SupportedMethods = ["GET"];
            endpoint.Authorize = authorize;
            endpoint.Policy = policy;
        });

    [Fact]
    public Task Endpoint_refuses_an_invalid_request_on_resume() => Check(async run =>
    {
        Assert.Equal(ActivityTransitionKind.Suspend, (await run.ExecuteAsync(Context)).Kind);
        var faulted = await run.ResumeAsync(Context, JsonSerializer.SerializeToElement(new { }));
        Assert.Equal(ActivityTransitionKind.Fault, faulted.Kind);
        Assert.Equal("http.request.invalid", faulted.Fault?.Code);
        Assert.Null(faulted.Waits);
    });

    [Fact]
    public Task Endpoint_cancels_without_returning_a_request_or_effects() => Check(async run =>
    {
        Assert.Equal(ActivityTransitionKind.Suspend, (await run.ExecuteAsync(Context)).Kind);
        Assert.Null(await run.CancelAsync(Context));
        Assert.Null(run.State);
    });

    private static Task Check(Func<ActivityScenarioRun<HttpEndpoint>, Task> scenario, Action<HttpEndpoint>? configure = null) =>
        ActivityConformance.Check(new ActivityScenario<HttpEndpoint>(
            () => new HttpEndpoint(), scenario, (activity, _) =>
            {
                activity.Path = "/orders/{id}";
                activity.CanStartWorkflow = false;
                activity.RouteValues = new Dictionary<string, string> { ["id"] = "7" };
                activity.SupportedMethods = ["GET", "POST"];
                configure?.Invoke(activity);
            }));
}
