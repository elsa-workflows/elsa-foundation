using System.Net;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Protected HTTP Endpoints of published workflows, called over HTTP on a whole host with its own policies.</summary>
public sealed class EngineHttpEndpointAuthorizationTests
{
    private const string Clerks = "clerks";

    [Fact]
    public Task Only_permitted_callers_start_and_resume_a_workflow_on_Sqlite() => CheckCallersAsync(server: false);

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task Only_permitted_callers_start_and_resume_a_workflow_on_PostgreSql()
    {
        ServerTestDatabase.RequireServer();
        return CheckCallersAsync(server: true);
    }

    private static async Task CheckCallersAsync(bool server)
    {
        await using var stores = await EngineTestStores.CreateAsync(server, CancellationToken.None);
        await using var host = await EngineHttpHost.StartAsync(stores, Clerks);
        await host.PublishAsync(Workflow("order", "order",
            Endpoint("start", "orders", starts: true, Literal("Authorize", true, "Boolean")),
            Endpoint("approve", "approvals", starts: false, Literal("Policy", Clerks, "String"))));

        Assert.Equal(HttpStatusCode.Unauthorized, await host.PostAsync("orders", role: null));
        await host.StartAsync("orders", role: "guest");

        Assert.Equal(HttpStatusCode.Unauthorized, await host.PostAsync("approvals", role: null));
        Assert.Equal(HttpStatusCode.Forbidden, await host.PostAsync("approvals", role: "guest"));
        Assert.Equal(HttpStatusCode.NoContent, await host.PostAsync("approvals", role: "clerk"));
        Assert.Equal(HttpStatusCode.NotFound, await host.PostAsync("approvals", role: "clerk"));
    }

    [Fact]
    public async Task A_version_without_protection_does_not_open_the_runs_that_wait_behind_it()
    {
        await using var stores = await EngineTestStores.CreateAsync(server: false, CancellationToken.None);
        await using var host = await EngineHttpHost.StartAsync(stores, Clerks);
        WorkflowExecutable Order(string version, params RuntimeInputBinding[] protection) => Workflow("order-" + version, "order",
            Endpoint("start", "orders", starts: true), Endpoint("approve", "approvals", starts: false, protection));
        await host.PublishAsync(Order("1", Literal("Policy", Clerks, "String")));
        await host.StartAsync("orders", role: null);

        await host.PublishAsync(Order("2"));

        Assert.Equal(HttpStatusCode.NotFound, await host.PostAsync("approvals", role: null));
        await host.PublishAsync(Order("3", Literal("Policy", Clerks, "String")));
        Assert.Equal(HttpStatusCode.NoContent, await host.PostAsync("approvals", role: "clerk"));
    }

    [Fact]
    public async Task A_policy_that_the_host_does_not_have_is_refused_at_publish_and_closes_the_endpoint_when_it_disappears_later()
    {
        await using var stores = await EngineTestStores.CreateAsync(server: false, CancellationToken.None);
        await using (var host = await EngineHttpHost.StartAsync(stores, Clerks))
        {
            var refused = await host.TryPublishAsync(Workflow("typo", "typo", Endpoint("start", "typo", starts: true, Literal("Policy", "clerk", "String"))));
            Assert.False(refused.Succeeded);
            Assert.Contains("http.route.unknown-policy", refused.Diagnostic, StringComparison.Ordinal);
            Assert.Contains("'clerk'", refused.Diagnostic, StringComparison.Ordinal);

            await host.PublishAsync(Workflow("order", "order", Endpoint("start", "orders", starts: true, Literal("Policy", Clerks, "String"))));
            await host.PublishAsync(Workflow("status", "status", Endpoint("start", "status", starts: true)));
        }

        await using var restarted = await EngineHttpHost.StartAsync(stores, policy: "renamed");

        Assert.Equal(HttpStatusCode.InternalServerError, await restarted.PostAsync("orders", role: "clerk"));
        Assert.Equal(HttpStatusCode.Accepted, await restarted.PostAsync("status", role: null));
    }

    private static WorkflowExecutable Workflow(string artifact, string definition, params ExecutableNode[] activities) =>
        ExecutableOf(artifact, definition, Sequence("sequence", activities));

    private static ExecutableNode Endpoint(string id, string path, bool starts, params RuntimeInputBinding[] protection) => Node(id, Types.HttpEndpoint,
    [
        Literal("Path", path, "String"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", starts, "Boolean"),
        Literal("ResponseMode", starts ? "Async" : "Sync", "String"), .. protection
    ]);
}
