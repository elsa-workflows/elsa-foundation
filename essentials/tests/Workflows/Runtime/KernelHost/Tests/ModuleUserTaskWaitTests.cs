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
        services.AddSingleton<ModuleUserTaskRuntime>().AddSingleton<IActorUserTaskRuntime>(sp => sp.GetRequiredService<ModuleUserTaskRuntime>());
        try
        {
            await using var composition = services.BuildServiceProvider();
            await using (var migration = composition.CreateAsyncScope())
                await migration.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync();
            var runtime = composition.GetRequiredService<ModuleUserTaskRuntime>();
            var taskId = UserTaskWork.Identity("exact-run", "exact-activity");
            var creation = new UserTaskCreation("exact-run", taskId, "review", taskId, "Review", null, "assignee",
                null, ["Approve"], [], null, JsonSerializer.SerializeToElement(new { }));
            var openingWork = new ActivityWorkContext(null, "exact-run", "review", "w2", "physical-open", 1);

            Assert.False(await runtime.OpenAsync(openingWork with { RunId = "isolated-run" }, creation with { WorkflowExecutionId = "isolated-run" }, default));
            waits.Status = new(WaitState.Parked);
            var parked = await Assert.ThrowsAsync<UserTaskException>(() => runtime.OpenAsync(openingWork, creation, default).AsTask());
            Assert.Equal("unavailable", parked.Code);
            waits.Status = new(WaitState.Opening);
            Assert.True(await runtime.OpenAsync(openingWork, creation, default));
            Assert.True(await runtime.OpenAsync(openingWork with { Attempt = 2 }, creation, default));

            await using var scope = await composition.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(scopeId);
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
                Assert.Equal(UserTaskWork.Key(taskId), publication.Key);
                Assert.Equal(response.CompletionId, publication.Id);
            });

            waits.Status = new(WaitState.Resumed, "different-event");
            await runtime.ReconcileAsync(accepted);
            Assert.Equal(UserTaskStatus.CompletionPending, (await journal.FindAsync(scopeId.Value, taskId))!.Status);
            Assert.Empty(waits.Acknowledged);

            waits.Status = new(WaitState.Resumed, response.CompletionId);
            var settlementWork = openingWork with { EffectKey = "physical-settle" };
            Assert.Null(await runtime.SettleAsync(settlementWork with { WaitId = "stale" }, new(taskId, response.CompletionId), default));
            Assert.Null(await runtime.SettleAsync(settlementWork, new(taskId, "different-completion"), default));
            var settled = await runtime.SettleAsync(settlementWork, new(taskId, response.CompletionId), default);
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
