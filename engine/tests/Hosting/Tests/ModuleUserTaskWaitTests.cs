using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Testing;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.UserTasks;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class ModuleUserTaskWaitTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ActivityExecutionContext Context = new("run", "review", "0", 1, "review-0");

    [Fact]
    public Task Rehydrated_activity_replays_opening_and_settlement_for_the_exact_response() => CheckTask(async run =>
    {
        var opening = await run.ExecuteAsync(Context);
        Assert.Equal(ActivityTransitionKind.Suspend, opening.Kind);
        var work = Assert.IsType<Wait.Job>(Assert.Single(opening.Waits!));
        Assert.Equal("user-task.open", work.Name);
        Assert.True(work.OpensTrackedWait);
        Assert.True(work.Timeout > TimeSpan.FromDays(30), "The time counts while no host runs, so it must outlast an outage.");
        var taskId = opening.State!.Value.GetProperty("taskId").GetString()!;
        Assert.Equal(taskId, work.Arguments!.Value.GetProperty("operationKey").GetString());

        var retry = await run.ResumeAsync(Context, Payload(new { retry = true }));
        var repeated = Assert.IsType<Wait.Job>(Assert.Single(retry.Waits!));
        Assert.Equal(work.Name, repeated.Name);
        Assert.Equal(work.Timeout, repeated.Timeout);
        Assert.True(repeated.OpensTrackedWait);
        Assert.Equal(work.Arguments.Value.GetRawText(), repeated.Arguments!.Value.GetRawText());
        var live = await run.ResumeAsync(Context, Payload(new { value = true }));
        Assert.Equal($"user-task:{taskId}", Assert.IsType<Wait.Event>(Assert.Single(live.Waits!)).Key);

        var settling = await run.ResumeAsync(Context, Payload(new { taskId, completionId = "ok" }));
        var settlement = Assert.IsType<Wait.Job>(Assert.Single(settling.Waits!));
        Assert.Equal("user-task.settle", settlement.Name);
        Assert.False(settlement.OpensTrackedWait);
        Assert.Equal(work.Timeout, settlement.Timeout);
        Assert.Equal(taskId, settlement.Arguments!.Value.GetProperty("taskId").GetString());
        Assert.Equal("ok", settlement.Arguments.Value.GetProperty("completionId").GetString());
        var delayed = await run.ResumeAsync(Context, Payload(new { retry = true }));
        Assert.Equal(TimeSpan.FromSeconds(5), Assert.IsType<Wait.Delay>(Assert.Single(delayed.Waits!)).Duration);
        var resumed = await run.ResumeAsync(Context);
        var attempted = Assert.IsType<Wait.Job>(Assert.Single(resumed.Waits!));
        Assert.Equal(settlement.Name, attempted.Name);
        Assert.Equal(settlement.Timeout, attempted.Timeout);
        Assert.False(attempted.OpensTrackedWait);
        Assert.Equal(settlement.Arguments!.Value.GetRawText(), attempted.Arguments!.Value.GetRawText());
        var data = Payload(new { approved = true });
        var response = new UserTaskResponse(taskId, "ok", "Approve", data);
        var done = await run.ResumeAsync(Context, Payload(new { value = response }));
        Assert.Equal(ActivityTransitionKind.Complete, done.Kind);
        Assert.Equal("Approve", done.Outcome);
        var result = Assert.IsType<JsonElement>(done.Result);
        Assert.Equal(taskId, result.GetProperty("taskId").GetString());
        Assert.Equal("ok", result.GetProperty("completionId").GetString());
        Assert.True(JsonElement.DeepEquals(data, result.GetProperty("data")));
        Assert.Null(done.Waits);
    });

    [Theory]
    [InlineData("opening", "user-task.open-refused")]
    [InlineData("event", "user-task.response-invalid")]
    [InlineData("settlement", "user-task.response-invalid")]
    public Task Rehydrated_activity_refuses_unaccepted_task_responses(string stage, string code) => CheckTask(async run =>
    {
        var taskId = (await run.ExecuteAsync(Context)).State!.Value.GetProperty("taskId").GetString()!;
        if (stage == "opening")
            Assert.Equal(ActivityTransitionKind.Suspend, (await run.ResumeAsync(Context, Payload(new { retry = true }))).Kind);
        else
            Assert.Equal(ActivityTransitionKind.Suspend, (await run.ResumeAsync(Context, Payload(new { value = true }))).Kind);
        if (stage == "settlement")
        {
            Assert.Equal(ActivityTransitionKind.Suspend, (await run.ResumeAsync(Context, Payload(new { taskId, completionId = "ok" }))).Kind);
            Assert.IsType<Wait.Delay>(Assert.Single((await run.ResumeAsync(Context, Payload(new { retry = true }))).Waits!));
            Assert.IsType<Wait.Job>(Assert.Single((await run.ResumeAsync(Context)).Waits!));
        }

        var payload = stage switch
        {
            "opening" => Payload(new { value = false }),
            "event" => Payload(new { taskId = "other", completionId = "ok" }),
            "settlement" => Payload(new { value = new UserTaskResponse(taskId, "other", "Approve", Payload(new { })) }),
            _ => throw new ArgumentOutOfRangeException(nameof(stage))
        };
        var faulted = await run.ResumeAsync(Context, payload);
        Assert.Equal(ActivityTransitionKind.Fault, faulted.Kind);
        Assert.Equal(code, faulted.Fault?.Code);
        Assert.Null(faulted.Waits);
        Assert.Null(faulted.Effects);
    });

    [Fact]
    public Task Rehydrated_activity_cancels_the_exact_live_task() => CheckTask(async run =>
    {
        var taskId = (await run.ExecuteAsync(Context)).State!.Value.GetProperty("taskId").GetString();
        var live = await run.ResumeAsync(Context, Payload(new { value = true }));
        Assert.Equal($"user-task:{taskId}", Assert.IsType<Wait.Event>(Assert.Single(live.Waits!)).Key);
        var cancelled = await run.CancelAsync(Context);
        var close = Assert.IsType<Effect.Job>(Assert.Single(cancelled!.Effects!));
        Assert.Equal("user-task.close", close.Name);
        Assert.Equal(taskId, close.Arguments!.Value.GetProperty("taskId").GetString());
        Assert.Null(run.State);
    });

    [Theory]
    [InlineData(Silence.UntilCancelled)]
    [InlineData(Silence.Forever)]
    public async Task An_opening_that_gets_no_answer_gives_up_after_a_minute_and_asks_to_be_repeated(Silence silence)
    {
        var clock = new FakeTimeProvider();
        var waits = new Waits { Silence = silence };
        await using var provider = ComposeSilent(waits, clock);
        await using var scope = provider.CreateAsyncScope();
        var opening = OpenAsync(scope.ServiceProvider, CancellationToken.None);
        var asked = await waits.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30));

        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(opening.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));

        var result = await opening.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(result()!.Value.GetProperty("retry").GetBoolean());
        Assert.True(asked.IsCancellationRequested);
    }

    [Fact]
    public async Task An_opening_that_its_host_cancels_has_no_result()
    {
        await using var provider = ComposeSilent(new Waits { Silence = Silence.UntilCancelled }, new FakeTimeProvider());
        await using var scope = provider.CreateAsyncScope();
        using var stop = new CancellationTokenSource();
        var opening = OpenAsync(scope.ServiceProvider, stop.Token);

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    private static ServiceProvider ComposeSilent(Waits waits, TimeProvider clock) =>
        Compose("unused.db", new("module-test"), waits, new Events(), new PermitAssignment())
            .AddSingleton(clock).BuildServiceProvider();

    private static Task<Func<JsonElement?>> OpenAsync(IServiceProvider services, CancellationToken token)
    {
        var creation = new UserTaskCreation("run", "task", "review", "task", "Review", null, "assignee", null, ["Approve"], [], null, Payload(new { }));
        return services.GetServices<JobRegistration>().Single(job => job.Name == "user-task.open")
            .RunAsync(services, Payload(creation), new("run", "review", "w1", "effect", 1), token).AsTask();
    }

    private static async Task CheckTask(Func<ActivityScenarioRun<CreateUserTask>, Task> scenario)
    {
        var services = new ServiceCollection();
        new UserTasksRuntimeFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All);
        Assert.Equal(CreateUserTask.ActivityType, registration.Descriptor.Type);
        await ActivityConformance.Check(new ActivityScenario<CreateUserTask>(
            () => Assert.IsType<CreateUserTask>(registration.Create(scope.ServiceProvider)), scenario,
            (activity, _) => activity.AssigneeId = "reviewer"));
    }

    private static JsonElement Payload<T>(T value) => JsonSerializer.SerializeToElement(value, Json);

    [Fact]
    public async Task Earlier_completion_waits_for_the_opening_handle_and_acknowledges_only_the_exact_response()
    {
        var path = Path.Combine(Path.GetTempPath(), $"elsa-user-task-module-{Guid.NewGuid():N}.db");
        var scopeId = new PersistenceScope("module-test");
        var waits = new Waits();
        var events = new Events();
        var services = Compose(path, scopeId, waits, events, new PermitAssignment());
        try
        {
            await using var composition = services.BuildServiceProvider();
            await using (var migration = composition.CreateAsyncScope())
                await migration.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync();
            var runtime = composition.GetRequiredService<IActorUserTaskRuntime>();
            await using var scope = await composition.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(scopeId);
            var jobs = scope.ServiceProvider.GetServices<JobRegistration>().ToDictionary(job => job.Name);
            var firstWait = (Run: "exact-run", Handle: "w2");
            var taskId = $"t{new string('a', 63)}";
            var creation = new UserTaskCreation(firstWait.Run, taskId, "review", taskId, "Review", null, "assignee",
                null, ["Approve"], [], null, JsonSerializer.SerializeToElement(new { }));
            var opening = new JobContext(firstWait.Run, "review", firstWait.Handle, "physical-open", 1);

            Assert.False((await OpenAsync(opening with { RunId = "isolated-run" }, creation with { WorkflowExecutionId = "isolated-run" })).GetProperty("value").GetBoolean());
            waits.Statuses[firstWait] = new(WaitState.Parked);
            Assert.True((await OpenAsync(opening, creation)).GetProperty("retry").GetBoolean());
            waits.Statuses[firstWait] = new(WaitState.Opening);
            Assert.True((await OpenAsync(opening, creation)).GetProperty("value").GetBoolean());
            Assert.True((await OpenAsync(opening with { Attempt = 2 }, creation)).GetProperty("value").GetBoolean());

            var journal = Assert.IsAssignableFrom<IActorUserTaskJournal>(scope.ServiceProvider.GetRequiredService<IUserTaskStore>());
            var opened = Assert.IsType<UserTaskRecord>(await journal.FindAsync(scopeId.Value, taskId));
            Assert.Equal(opening.WaitId, opened.ActorRecipient!.WaitId);
            var response = new UserTaskResponse(taskId, "accepted-event", "Approve", JsonSerializer.SerializeToElement(new { }));
            var accepted = opened with
            {
                Status = UserTaskStatus.CompletionPending, Revision = 2,
                Decision = new("request", "assignee", response, DateTimeOffset.UtcNow)
            };
            Assert.True(await journal.TryWriteAsync(accepted, 1));
            await runtime.ReconcileAsync(accepted);
            waits.Statuses[firstWait] = new(WaitState.Parked);
            await runtime.ReconcileAsync(accepted);
            Assert.Empty(events.Publications);

            waits.Statuses[firstWait] = new(WaitState.Live);
            await runtime.ReconcileAsync(accepted);
            await runtime.ReconcileAsync(accepted);
            Assert.Equal(2, events.Publications.Count);
            Assert.All(events.Publications, publication =>
            {
                Assert.Equal($"user-task:{taskId}", publication.Key);
                Assert.Equal(response.CompletionId, publication.Id);
            });

            waits.Statuses[firstWait] = new(WaitState.Resumed, "different-event");
            await runtime.ReconcileAsync(accepted);
            Assert.Equal(UserTaskStatus.CompletionPending, (await journal.FindAsync(scopeId.Value, taskId))!.Status);
            Assert.Empty(waits.Acknowledged);

            waits.Statuses[firstWait] = new(WaitState.Resumed, response.CompletionId);
            Assert.Equal(JsonValueKind.Null,
                (await SettleAsync("stale", response.CompletionId)).GetProperty("value").ValueKind);
            Assert.Equal(JsonValueKind.Null,
                (await SettleAsync(firstWait.Handle, "different-completion")).GetProperty("value").ValueKind);
            var settled = (await SettleAsync(firstWait.Handle, response.CompletionId))
                .GetProperty("value").Deserialize<UserTaskResponse>(Json);
            Assert.NotNull(settled);
            Assert.Equal(response.CompletionId, settled.CompletionId);
            await runtime.ReconcileAsync(accepted);
            var completed = Assert.IsType<UserTaskRecord>(await journal.FindAsync(scopeId.Value, taskId));
            Assert.Equal(UserTaskStatus.Completed, completed.Status);
            Assert.Empty(waits.Acknowledged);
            // A stale receipt cannot release a committed decision. Only the exact event may be acknowledged.
            waits.Statuses[firstWait] = new(WaitState.Resumed, "unrelated");
            await runtime.ReconcileAsync(completed);
            Assert.Empty(waits.Acknowledged);
            // The run-local handle can recur. Terminating another run must leave the first receipt pending.
            var otherWait = (Run: "terminated-run", Handle: firstWait.Handle);
            var otherId = $"t{new string('b', 63)}";
            var other = creation with { WorkflowExecutionId = otherWait.Run, InvocationId = otherId, OperationKey = otherId };
            var pendingReceipt = new WaitStatus(WaitState.Resumed, response.CompletionId);
            waits.Statuses[firstWait] = pendingReceipt;
            waits.Statuses[otherWait] = new(WaitState.Opening);
            Assert.True((await OpenAsync(new(otherWait.Run, "review", otherWait.Handle, "other-physical-open", 1), other)).GetProperty("value").GetBoolean());
            var orphan = Assert.IsType<UserTaskRecord>(await journal.FindAsync(scopeId.Value, otherId));
            Assert.Equal(otherWait.Run, orphan.ActorRecipient!.ActorId);
            Assert.Equal(otherWait.Handle, orphan.ActorRecipient.WaitId);
            waits.Statuses[otherWait] = new(WaitState.Gone);

            await runtime.ReconcileAsync(orphan);
            await runtime.ReconcileAsync(orphan);
            var closed = Assert.IsType<UserTaskRecord>(await journal.FindAsync(scopeId.Value, otherId));
            Assert.Equal(UserTaskStatus.Cancelled, closed.Status);
            Assert.Equal(orphan.Revision + 1, closed.Revision);
            Assert.Single(closed.History, entry => entry.Operation == "cancelled");
            await runtime.ReconcileAsync(closed);

            var retained = Assert.IsType<UserTaskRecord>(await journal.FindAsync(scopeId.Value, taskId));
            Assert.Equal(UserTaskStatus.Completed, retained.Status);
            Assert.Equal(completed.Revision, retained.Revision);
            Assert.Equal(completed.History.ToArray(), retained.History.ToArray());
            Assert.False(retained.ActorAcknowledged);
            Assert.Equal(pendingReceipt, await waits.FindAsync(firstWait.Run, firstWait.Handle));
            Assert.Empty(waits.Acknowledged);
            Assert.Equal(2, events.Publications.Count);

            await runtime.ReconcileAsync(retained);
            await runtime.ReconcileAsync(retained);
            Assert.Equal((firstWait.Run, firstWait.Handle, response.CompletionId), Assert.Single(waits.Acknowledged));
            Assert.Equal(WaitState.Gone, (await waits.FindAsync(firstWait.Run, firstWait.Handle)).State);
            Assert.True((await journal.FindAsync(scopeId.Value, taskId))!.ActorAcknowledged);
            var stillClosed = Assert.IsType<UserTaskRecord>(await journal.FindAsync(scopeId.Value, otherId));
            Assert.Equal(UserTaskStatus.Cancelled, stillClosed.Status);
            Assert.Equal(closed.Revision, stillClosed.Revision);
            Assert.Equal(closed.History.ToArray(), stillClosed.History.ToArray());

            Task<JsonElement> OpenAsync(JobContext context, UserTaskCreation request) => RunAsync("user-task.open", context, Payload(request));

            Task<JsonElement> SettleAsync(string waitId, string completionId) =>
                RunAsync("user-task.settle", opening with { WaitId = waitId, EffectKey = "physical-settle" }, Payload(new { taskId, completionId }));

            async Task<JsonElement> RunAsync(string job, JobContext context, JsonElement arguments) =>
                (await jobs[job].RunAsync(scope.ServiceProvider, arguments, context, CancellationToken.None))()!.Value;
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("bob", null)]
    [InlineData(null, "approvers")]
    public async Task A_manager_moves_a_claimed_task_to_another_person_or_group(string? assignee, string? group)
    {
        var path = Path.Combine(Path.GetTempPath(), $"elsa-user-task-reassign-{Guid.NewGuid():N}.db");
        var scopeId = new PersistenceScope("module-test");
        var waits = new Waits();
        var access = new SignedInUser(scopeId.Value);
        try
        {
            await using var composition = Compose(path, scopeId, waits, new Events(), access).BuildServiceProvider();
            await using (var migration = composition.CreateAsyncScope())
                await migration.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync();
            await using var scope = await composition.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(scopeId);
            var journal = Assert.IsAssignableFrom<IActorUserTaskJournal>(scope.ServiceProvider.GetRequiredService<IUserTaskStore>());
            var tasks = scope.ServiceProvider.GetRequiredService<IUserTaskOperations>();
            var id = $"t{new string('c', 63)}";
            waits.Statuses[("run", "w1")] = new(WaitState.Live);
            var opened = new UserTaskRecord(id, scopeId.Value, "run", id, "review", id, "Review", null, null, "reviewers", null,
                ["Approve"], [], null, JsonSerializer.SerializeToElement(new { }), UserTaskStatus.Open, 1,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [])
            {
                ActorRecipient = new("run", id, "w1")
            };
            Assert.True(await journal.TryWriteAsync(opened, null));
            access.SignIn("alice", "reviewers");
            await tasks.ClaimAsync(id, new(1, "claim"));

            var assignment = new UserTaskAssignment(2, "reassign", assignee, group);
            Assert.Equal("forbidden", (await Assert.ThrowsAsync<UserTaskException>(async () => await tasks.ReassignAsync(id, assignment))).Code);
            access.SignInManager("manager");
            var moved = await tasks.ReassignAsync(id, assignment);
            Assert.Equal((assignee, group, null, UserTaskStatus.Open), (moved.AssigneeId, moved.GroupId, moved.ClaimantId, moved.Status));
            Assert.Equal(new UserTaskHistory("reassigned", "manager", moved.UpdatedAt, null, assignee, group), moved.History[^1]);
            Assert.Equal("conflict", (await Assert.ThrowsAsync<UserTaskException>(async () => await tasks.ReassignAsync(id, assignment))).Code);

            access.SignIn("alice", "reviewers");
            Assert.Equal("missing", (await Assert.ThrowsAsync<UserTaskException>(async () => await tasks.GetAsync(id))).Code);
            access.SignIn("bob", "approvers");
            var current = await tasks.GetAsync(id);
            if (group is not null) current = await tasks.ClaimAsync(id, new(current.Revision, "claim-again"));
            var completed = await tasks.CompleteAsync(id, new(current.Revision, "complete", "Approve", JsonSerializer.SerializeToElement(new { })));
            Assert.Equal("bob", completed.Decision!.ActorId);

            access.SignInManager("manager");
            var late = assignment with { Revision = completed.Revision };
            Assert.Equal("conflict", (await Assert.ThrowsAsync<UserTaskException>(async () => await tasks.ReassignAsync(id, late))).Code);
            Assert.Equal("conflict", (await Assert.ThrowsAsync<UserTaskException>(async () => await journal.TryWriteAsync(
                completed with { AssigneeId = "carol", GroupId = null, Status = UserTaskStatus.Completed, Revision = completed.Revision + 1 },
                completed.Revision))).Code);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IServiceCollection Compose(string path, PersistenceScope scope, Waits waits, Events events, IUserTaskAccess access)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(scope).AddSingleton(TimeProvider.System);
        services.AddSingleton<IWorkflowWaits>(waits).AddSingleton<IWorkflowEvents>(events).AddSingleton(access);
        services.Configure<UserTaskOptions>(options => options.CursorEncryptionKey = Convert.ToBase64String(new byte[32]));
        new RuntimeArtifactsEntityFrameworkCoreFeature { ConnectionString = $"Data Source={path};Pooling=False" }.ConfigureServices(services);
        new RuntimeUserTaskArchiveEntityFrameworkCoreFeature().ConfigureServices(services);
        new UserTasksRuntimeFeature().ConfigureServices(services);
        return services;
    }

    public enum Silence { None, UntilCancelled, Forever }

    private sealed class Waits : IWorkflowWaits
    {
        internal Dictionary<(string Run, string Handle), WaitStatus> Statuses { get; } = [];
        internal List<(string Run, string Handle, string Event)> Acknowledged { get; } = [];
        internal Silence Silence { get; init; }
        internal TaskCompletionSource<CancellationToken> Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<WaitStatus> FindAsync(string runId, string waitId, CancellationToken cancellationToken = default)
        {
            Asked.TrySetResult(cancellationToken);
            if (Silence != Silence.None) await Task.Delay(Timeout.Infinite, Silence == Silence.UntilCancelled ? cancellationToken : CancellationToken.None);
            return Statuses.GetValueOrDefault((runId, waitId), new(WaitState.Gone));
        }

        public ValueTask AcknowledgeAsync(string runId, string waitId, string eventId, CancellationToken cancellationToken = default)
        {
            Acknowledged.Add((runId, waitId, eventId));
            Statuses.Remove((runId, waitId));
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

    private sealed class SignedInUser(string tenantId) : IUserTaskAccess
    {
        private UserTaskActor? _actor;

        internal void SignIn(string userId, params string[] groups) =>
            _actor = new(tenantId, userId, groups.ToHashSet(), CanRead: true, CanAct: true, CanManage: false, CanManageForms: false);

        internal void SignInManager(string userId) =>
            _actor = new(tenantId, userId, new HashSet<string>(), CanRead: true, CanAct: false, CanManage: true, CanManageForms: false);

        public ValueTask<UserTaskActor> GetActorAsync(CancellationToken cancellationToken = default) => new(_actor!);
        public ValueTask AuthorizeAsync(UserTaskRecord task, string operation, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask ValidateAssignmentAsync(string tenantId, string? assigneeId, string? groupId, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
