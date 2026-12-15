using System.Text.Json;
using Elsa.Activities;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.UserTasks;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class ModuleUserTaskWaitTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Earlier_completion_waits_for_the_opening_handle_and_acknowledges_only_the_exact_response()
    {
        var path = Path.Combine(Path.GetTempPath(), $"elsa-user-task-module-{Guid.NewGuid():N}.db");
        var scopeId = new PersistenceScope("module-test");
        var waits = new Waits();
        var events = new Events();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(scopeId).AddSingleton(TimeProvider.System);
        services.AddSingleton<IWorkflowWaits>(waits).AddSingleton<IWorkflowEvents>(events);
        services.AddScoped<IUserTaskAccess, PermitAssignment>();
        new RuntimeArtifactsEntityFrameworkCoreFeature { ConnectionString = $"Data Source={path};Pooling=False" }.ConfigureServices(services);
        new RuntimeUserTaskArchiveEntityFrameworkCoreFeature().ConfigureServices(services);
        new UserTasksRuntimeFeature().ConfigureServices(services);
        try
        {
            await using var composition = services.BuildServiceProvider();
            await using (var migration = composition.CreateAsyncScope())
                await migration.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync();
            var runtime = composition.GetRequiredService<IActorUserTaskRuntime>();
            await using var scope = await composition.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(scopeId);
            var jobs = scope.ServiceProvider.GetServices<IActivityWork>().ToDictionary(work => work.Name);
            var open = jobs["user-task.open"];
            var settle = jobs["user-task.settle"];
            var taskId = $"t{new string('a', 63)}";
            var creation = new UserTaskCreation("exact-run", taskId, "review", taskId, "Review", null, "assignee",
                null, ["Approve"], [], null, JsonSerializer.SerializeToElement(new { }));
            var openingWork = new ActivityWorkContext(JsonSerializer.SerializeToElement(creation, Json),
                "exact-run", "review", "w2", "physical-open", 1);

            var isolatedWork = openingWork with
            {
                RunId = "isolated-run",
                Arguments = JsonSerializer.SerializeToElement(creation with { WorkflowExecutionId = "isolated-run" }, Json)
            };
            Assert.False((await open.RunAsync(isolatedWork, default))!.Value.GetProperty("value").GetBoolean());
            waits.Status = new(WaitState.Parked);
            Assert.True((await open.RunAsync(openingWork, default))!.Value.GetProperty("retry").GetBoolean());
            waits.Status = new(WaitState.Opening);
            Assert.True((await open.RunAsync(openingWork, default))!.Value.GetProperty("value").GetBoolean());
            Assert.True((await open.RunAsync(openingWork with { Attempt = 2 }, default))!.Value.GetProperty("value").GetBoolean());

            var journal = Assert.IsAssignableFrom<IActorUserTaskJournal>(scope.ServiceProvider.GetRequiredService<IUserTaskStore>());
            var opened = Assert.IsType<UserTaskRecord>(await journal.FindAsync(scopeId.Value, taskId));
            Assert.Equal(openingWork.WaitId, opened.ActorRecipient!.WaitId);
            var response = new UserTaskResponse(taskId, "accepted-event", "Approve", JsonSerializer.SerializeToElement(new { }));
            var accepted = opened with
            {
                Status = UserTaskStatus.CompletionPending, Revision = 2,
                Decision = new("request", "assignee", response, DateTimeOffset.UtcNow)
            };
            Assert.True(await journal.TryWriteAsync(accepted, 1));
            await runtime.ReconcileAsync(accepted);
            waits.Status = new(WaitState.Parked);
            await runtime.ReconcileAsync(accepted);
            Assert.Empty(events.Publications);

            waits.Status = new(WaitState.Live);
            await runtime.ReconcileAsync(accepted);
            await runtime.ReconcileAsync(accepted);
            Assert.Equal(2, events.Publications.Count);
            Assert.All(events.Publications, publication =>
            {
                Assert.Equal($"user-task:{taskId}", publication.Key);
                Assert.Equal(response.CompletionId, publication.Id);
            });

            waits.Status = new(WaitState.Resumed, "different-event");
            await runtime.ReconcileAsync(accepted);
            Assert.Equal(UserTaskStatus.CompletionPending, (await journal.FindAsync(scopeId.Value, taskId))!.Status);
            Assert.Empty(waits.Acknowledged);

            waits.Status = new(WaitState.Resumed, response.CompletionId);
            ActivityWorkContext Settlement(string waitId, string completionId) => openingWork with
            {
                EffectKey = "physical-settle",
                WaitId = waitId,
                Arguments = JsonSerializer.SerializeToElement(new { taskId, completionId }, Json)
            };
            Assert.Equal(JsonValueKind.Null,
                (await settle.RunAsync(Settlement("stale", response.CompletionId), default))!.Value.GetProperty("value").ValueKind);
            Assert.Equal(JsonValueKind.Null,
                (await settle.RunAsync(Settlement("w2", "different-completion"), default))!.Value.GetProperty("value").ValueKind);
            var settled = (await settle.RunAsync(Settlement("w2", response.CompletionId), default))!.Value
                .GetProperty("value").Deserialize<UserTaskResponse>(Json);
            Assert.NotNull(settled);
            Assert.Equal(response.CompletionId, settled.CompletionId);
            await runtime.ReconcileAsync(accepted);
            var completed = Assert.IsType<UserTaskRecord>(await journal.FindAsync(scopeId.Value, taskId));
            Assert.Equal(UserTaskStatus.Completed, completed.Status);
            Assert.Empty(waits.Acknowledged);
            await runtime.ReconcileAsync(completed);
            Assert.Equal(("exact-run", "w2", response.CompletionId), Assert.Single(waits.Acknowledged));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class Waits : IWorkflowWaits
    {
        internal WaitStatus Status { get; set; } = new(WaitState.Gone);
        internal List<(string Run, string Handle, string Event)> Acknowledged { get; } = [];

        public ValueTask<WaitStatus> FindAsync(string runId, string waitId, CancellationToken cancellationToken = default) =>
            new((runId, waitId) == ("exact-run", "w2") ? Status : new(WaitState.Gone));

        public ValueTask AcknowledgeAsync(string runId, string waitId, string eventId, CancellationToken cancellationToken = default)
        {
            Acknowledged.Add((runId, waitId, eventId));
            Status = new(WaitState.Gone);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Events : IWorkflowEvents
    {
        internal List<(string Key, string Id)> Publications { get; } = [];

        public ValueTask PublishAsync(string key, JsonElement? payload, PublishOptions options, CancellationToken cancellationToken = default)
        {
            Publications.Add((key, options.EventId));
            return ValueTask.CompletedTask;
        }

        public ValueTask<EventReply> RequestAsync(string key, JsonElement? payload, RequestOptions options, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class PermitAssignment : IUserTaskAccess
    {
        public ValueTask<UserTaskActor> GetActorAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask AuthorizeAsync(UserTaskRecord task, string operation, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask ValidateAssignmentAsync(string tenantId, string? assigneeId, string? groupId, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
