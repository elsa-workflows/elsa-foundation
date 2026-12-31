using Elsa.Actors.Core;
using Elsa.Actors.Hosting;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A workflow that starts more children than it may have at the same time, and waits for all of them.</summary>
public sealed class WaitForChildrenTests
{
    private const int Children = 40;

    [Theory]
    [InlineData(PersistenceMode.Balanced)]
    [InlineData(PersistenceMode.Durable)]
    public async Task A_batch_ends_after_all_its_children_on_Sqlite(PersistenceMode mode)
    {
        var directory = Directory.CreateTempSubdirectory("elsa-wait-for-children-").FullName;
        try
        {
            await RunAsync(new("host", $"Data Source={Path.Combine(directory, "runtime.db")};Pooling=False", Provider: "Sqlite",
                EngineDatabase: Path.Combine(directory, "engine.db")), mode);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(PersistenceMode.Balanced)]
    [InlineData(PersistenceMode.Durable)]
    public async Task A_batch_ends_after_all_its_children_on_PostgreSql(PersistenceMode mode)
    {
        ServerTestDatabase.RequireServer();
        await using var database = await ServerTestDatabase.CreateAsync("wait_for_children", CancellationToken.None);
        await RunAsync(new("host", database.ConnectionString), mode);
    }

    private static async Task RunAsync(EngineWorkerClusterNode.Settings settings, PersistenceMode mode)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var child = Workflow("child", mode, Sequence("sequence", WriteLine("line", Literal("text", "child"))));
        var batch = Workflow("batch", mode, Node("bulk", BulkDispatchWorkflowsConstants.ActivityType,
            [Literal("Items", Enumerable.Range(0, Children).ToArray(), "Object")],
            Structure(BulkDispatchWorkflowsConstants.StructureKind, new { dispatch = "call" }),
            [Slot(BulkDispatchWorkflowsConstants.DispatchSlotName,
                Node("call", Types.Dispatch, [Literal("WorkflowDefinitionId", "child", "String"), Literal("WaitForCompletion", true, "Boolean")]))], version: "1.1.1"));
        await EngineWorkerClusterNode.PublishAsync(settings, [child, batch], token);
        await using var app = EngineWorkerClusterNode.Build(settings);
        var shell = app.Services.GetRequiredService<EngineShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var run = new ActorRef((await EngineWorkerClusterNode.ExecuteAsync(http, "batch", token)).WorkflowExecutionId!);

            var read = await shell.ReadAsync(token);
            var tenant = EmbeddedActorTenant.Bind(EngineWorkerClusterNode.Scope.Value);
            while ((await read.GetAsync(tenant, run, token))?.Header.Status is null or ActorStatus.Running) await Task.Delay(20, token);

            Assert.Equal(ActorStatus.Finished, (await read.GetAsync(tenant, run, token))!.Header.Status);
            var ended = 0;
            PageToken? after = null;
            do
            {
                var page = await read.ListAsync(tenant, new(Status: ActorStatus.Finished), after, cancellationToken: token);
                (ended, after) = (ended + page.Items.Count, page.Next);
            } while (after is not null);
            Assert.Equal(Children + 1, ended);
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    private static WorkflowExecutable Workflow(string id, PersistenceMode mode, ExecutableNode root)
    {
        var workflow = ExecutableOf(id, id, root);
        return new(workflow.Identity, workflow.RootActivity, workflow.CreatedAt, workflow.CompatibilityMetadata, workflow.IncidentStrategy,
            new(WorkflowExecutableInputContract.CurrentVersion, []), workflow.Dependencies, workflow.RuntimeRequirements, workflow.StorageDriverRequirements, persistenceMode: mode);
    }
}
