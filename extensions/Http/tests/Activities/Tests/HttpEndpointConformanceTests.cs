extern alias ActivityKit;

using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Http.Core.Contracts;
using Elsa.Http.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpEndpointConformanceTests
{
    private static readonly Contract.ActivityExecutionContext Context = new("run", "endpoint", "-", 0, "effect");

    [Fact]
    public Task Endpoint_replays_distinct_method_waits_and_returns_the_received_request() => Check(async run =>
    {
        var suspended = await run.ExecuteAsync(Context);
        Assert.Equal(Contract.ActivityTransitionKind.Suspend, suspended.Kind);
        var waits = suspended.Waits!.Select(wait => Assert.IsType<Contract.Wait.Event>(wait)).ToArray();
        Assert.Equal(["http:GET=orders/7", "http:POST=orders/7"], waits.Select(wait => wait.Key));
        Assert.All(waits, wait => Assert.Equal("orders/{id}", wait.MatchStamp));

        var request = JsonSerializer.SerializeToElement(new { method = "POST", path = "/orders/7", routeValues = new { id = "7" }, body = new { quantity = 3 } });
        var completed = await run.ResumeAsync(Context, request);
        Assert.Equal(Contract.ActivityTransitionKind.Complete, completed.Kind);
        var result = Assert.IsType<JsonElement>(completed.Result);
        Assert.Equal("7", result.GetProperty("routeData").GetProperty("id").GetString());
        Assert.Equal(3, result.GetProperty("parsedContent").GetProperty("quantity").GetInt32());
        Assert.Null(completed.Waits);
    });

    [Fact]
    public Task Endpoint_refuses_an_invalid_request_on_resume() => Check(async run =>
    {
        Assert.Equal(Contract.ActivityTransitionKind.Suspend, (await run.ExecuteAsync(Context)).Kind);
        var faulted = await run.ResumeAsync(Context, JsonSerializer.SerializeToElement(new { }));
        Assert.Equal(Contract.ActivityTransitionKind.Fault, faulted.Kind);
        Assert.Equal("http.request.invalid", faulted.Fault?.Code);
        Assert.Null(faulted.Waits);
    });

    [Fact]
    public Task Endpoint_cancels_without_returning_a_request_or_effects() => Check(async run =>
    {
        Assert.Equal(Contract.ActivityTransitionKind.Suspend, (await run.ExecuteAsync(Context)).Kind);
        Assert.Null(await run.CancelAsync(Context));
        Assert.Null(run.State);
    });

    private static async Task Check(Func<Kit.ActivityScenarioRun<HttpEndpoint>, Task> scenario)
    {
        var services = new ServiceCollection().AddSingleton<IHttpRequestBodyParser, HttpRequestBodyParser>();
        new KernelActivitiesHttpFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var registration = Assert.Single(provider.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == typeof(HttpEndpoint));
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<HttpEndpoint>(
            () => (HttpEndpoint)ActivatorUtilities.CreateInstance(provider, registration.ActivityType), scenario, (activity, _) =>
            {
                activity.Path = "/orders/{id}";
                activity.CanStartWorkflow = false;
                activity.RouteValues = new Dictionary<string, string> { ["id"] = "7" };
                activity.SupportedMethods = ["GET", "POST"];
            }));
    }
}
