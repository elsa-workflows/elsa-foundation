using System.Net;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A route has one owner: a published workflow that starts on it, or a standalone HTTP trigger.</summary>
public sealed class EngineHttpRouteOwnershipTests
{
    [Fact]
    public Task A_workflow_that_starts_on_the_route_of_a_standalone_trigger_is_refused_on_Sqlite() => CheckTriggerFirstAsync(server: false);

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task A_workflow_that_starts_on_the_route_of_a_standalone_trigger_is_refused_on_a_server()
    {
        ServerTestDatabase.RequireServer();
        return CheckTriggerFirstAsync(server: true);
    }

    [Fact]
    public Task A_standalone_trigger_on_the_route_of_a_published_workflow_is_refused_on_Sqlite() => CheckWorkflowFirstAsync(server: false);

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task A_standalone_trigger_on_the_route_of_a_published_workflow_is_refused_on_a_server()
    {
        ServerTestDatabase.RequireServer();
        return CheckWorkflowFirstAsync(server: true);
    }

    private static async Task CheckTriggerFirstAsync(bool server)
    {
        await using var stores = await EngineTestStores.CreateAsync(server, CancellationToken.None);
        await using var host = await EngineHttpHost.StartAsync(stores);
        await host.PublishAsync(Target);
        await host.EnableTriggerAsync("trigger", "orders/{id}", Target);

        var published = await host.TryPublishAsync(StartsOn("orders/{number}"));

        Assert.False(published.Succeeded);
        Assert.Equal(WorkflowActivationStep.ServingCheck, published.FailedStep);
        Assert.StartsWith("A standalone trigger already serves POST /orders/{number}.", published.Diagnostic, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Accepted, await host.PostAsync("orders/7", role: null));
        await host.PublishAsync(StartsOn("orders/{number}", version: "2", method: "PUT"));
    }

    private static async Task CheckWorkflowFirstAsync(bool server)
    {
        await using var stores = await EngineTestStores.CreateAsync(server, CancellationToken.None);
        await using var host = await EngineHttpHost.StartAsync(stores);
        await host.PublishAsync(Target);
        await host.PublishAsync(StartsOn("orders/{id}"));

        var refused = await Assert.ThrowsAsync<TriggerOperationException>(() => host.EnableTriggerAsync("trigger", "orders/{number}", Target));

        Assert.Equal("route-conflict", refused.Code);
        Assert.StartsWith("A published workflow already serves POST /orders/{id}.", refused.Message, StringComparison.Ordinal);
        await host.StartAsync("orders/7", role: null);
    }

    [Fact]
    public async Task A_workflow_gives_its_route_up_when_it_moves_to_another_route_or_is_unpublished()
    {
        await using var stores = await EngineTestStores.CreateAsync(server: false, CancellationToken.None);
        await using var host = await EngineHttpHost.StartAsync(stores);
        await host.PublishAsync(Target);
        await host.PublishAsync(StartsOn("orders", version: "1"));
        await host.PublishAsync(StartsOn("orders", version: "2"));
        await Assert.ThrowsAsync<TriggerOperationException>(() => host.EnableTriggerAsync("orders", "orders", Target));

        var moved = StartsOn("purchases", version: "3");
        await host.PublishAsync(moved);
        await host.EnableTriggerAsync("orders", "orders", Target);
        await Assert.ThrowsAsync<TriggerOperationException>(() => host.EnableTriggerAsync("purchases", "purchases", Target));

        await host.UnpublishAsync(moved);
        await host.EnableTriggerAsync("purchases", "purchases", Target);
    }

    [Theory]
    [InlineData("orders/new", "orders/{id}", "orders/new", true)]
    [InlineData("orders/new", "orders/{id}", "orders/7", false)]
    [InlineData("orders/{id}", "orders/special", "orders/special", false)]
    [InlineData("orders/{id}", "orders/special", "orders/7", true)]
    [InlineData("orders/{id}", "orders/{id?}", "orders/7", true)]
    [InlineData("orders/{id}", "{*rest}", "orders/7", true)]
    [InlineData("{group}/{id}", "orders/{*rest}", "orders/7", false)]
    public async Task The_more_specific_route_takes_a_request_that_two_owners_match(string trigger, string workflow, string path, bool triggerTakesIt)
    {
        await using var stores = await EngineTestStores.CreateAsync(server: false, CancellationToken.None);
        await using var host = await EngineHttpHost.StartAsync(stores);
        await host.PublishAsync(Target);
        await host.EnableTriggerAsync("trigger", trigger, Target);
        await host.PublishAsync(StartsOn(workflow));

        Assert.Equal(triggerTakesIt, await host.PostToTriggerAsync(path));
    }

    [Theory]
    [InlineData("/", "")]
    [InlineData("~user", "~user")]
    public async Task A_workflow_can_start_on_an_unusual_route(string route, string path)
    {
        await using var stores = await EngineTestStores.CreateAsync(server: false, CancellationToken.None);
        await using var host = await EngineHttpHost.StartAsync(stores);
        await host.PublishAsync(StartsOn(route));
        await host.StartAsync(path, role: null);
    }

    [Fact]
    public async Task A_route_that_no_request_can_have_is_refused()
    {
        await using var stores = await EngineTestStores.CreateAsync(server: false, CancellationToken.None);
        await using var host = await EngineHttpHost.StartAsync(stores);

        var refused = await host.TryPublishAsync(StartsOn("orders/what?"));

        Assert.False(refused.Succeeded);
        Assert.Contains("the path of a request ends there", refused.Diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_version_leaves_the_published_one_on_its_route()
    {
        await using var stores = await EngineTestStores.CreateAsync(server: false, CancellationToken.None);
        await using var host = await EngineHttpHost.StartAsync(stores);
        await host.PublishAsync(Target);
        await host.PublishAsync(StartsOn("orders", version: "1"));
        await host.EnableTriggerAsync("trigger", "purchases", Target);

        Assert.False((await host.TryPublishAsync(StartsOn("purchases", version: "2"))).Succeeded);

        await host.StartAsync("orders", role: null);
        await Assert.ThrowsAsync<TriggerOperationException>(() => host.EnableTriggerAsync("orders", "orders", Target));
    }

    private static WorkflowExecutable Target { get; } = WithInputContract(ExecutableOf("target", "target",
        Node("write", Types.WriteLine, [Literal("Text", "started", "String")])));

    /// <summary>A workflow that starts on the route and then waits for an approval.</summary>
    private static WorkflowExecutable StartsOn(string path, string version = "1", string method = "POST") => ExecutableOf("order-" + version, "order", Sequence("sequence",
        Node("start", Types.HttpEndpoint, [Literal("Path", path), Literal("SupportedMethods", new[] { method }), Literal("CanStartWorkflow", true, "Boolean"),
            Literal("ResponseMode", "Async", "String")]),
        Node("approve", Types.HttpEndpoint, [Literal("Path", "approvals"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", false, "Boolean")])));

    /// <summary>A standalone trigger only starts a workflow that states its inputs.</summary>
    private static WorkflowExecutable WithInputContract(WorkflowExecutable executable) => new(executable.Identity, executable.RootActivity, executable.CreatedAt,
        executable.CompatibilityMetadata, executable.IncidentStrategy, new(WorkflowExecutableInputContract.CurrentVersion, []), executable.Dependencies);
}
