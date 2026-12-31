using System.Text.Json;
using Elsa.Actors.Core;
using Elsa.Actors.Jobs;
using static Elsa.Actors.Persistence.Conformance.Context;
using JobFinished = Elsa.Actors.Durable.JobFinished;
using Kinds = Elsa.Actors.Durable.Kinds;

namespace Elsa.Actors.Persistence.Conformance;

/// <summary>
/// What an <see cref="IWorkerAssignmentStore"/> must do for <see cref="WorkerJobs"/>. The cases let workers take the background jobs of
/// workflows that run on the same store. The checks of the hosts (engine/tests/Model/Checks) cover jobs that a workflow started on behalf of
/// another one, jobs whose deadline passes, and jobs that are offered to another scheduler.
/// </summary>
public static class JobChecks
{
    public const string Tenant = "acme";
    private static readonly JobQueue Queue = new(Tenant, JobPool.Default);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30), ShortLease = TimeSpan.FromSeconds(1);

    public static IReadOnlyList<Case> Cases(Func<string, Func<JobHost, Task>, Case> create)
    {
        Case New(string name, Func<JobHost, Task> body) => create("jobs: " + name, body);
        return
        [
            New("one of many workers gets a waiting job", ConcurrentWorkers),
            New("the jobs of a workflow share its slots", Slots),
            New("a workflow gets the result of its job once", Result),
            New("a result goes to the workflow without being saved first", DirectResult),
            New("a workflow takes a result from memory and ends the job in the same commit", HandedInResult),
            New("many workflows take their results from memory at once", HandedInTogether),
            New("results that are handed in with one of a lost worker can still be saved", HandedInBesideLostWorker),
            New("only the attempt that has the job can hand in its result", HandedInByAnother),
            New("a lost worker can't hand in its result once another has the job", HandedInByLostWorker),
            New("a result that is stored while the workflow takes it counts once", HandedInAndStored),
            New("a result that is stored while the workflow is busy is accepted at once", HandedInToBusyWorkflow),
            New("a result that waits in memory past its deadline gives way to the timeout", HandedInPastDeadline),
            New("a workflow that fails on a result after its worker is lost keeps it", HandedInLongFailure),
            New("a turn that outlasts the worker still ends the job", HandedInToLongTurn),
            New("a workflow that ends gives back the results that wait for it", HandedInWhileEnding),
            New("an owner that stops gives back the results that wait for it", HandedInWhileStopping),
            New("a suspended workflow gives a handed-in result back", HandedInWhileSuspended),
            New("a workflow that fails on a handed-in result keeps it", HandedInFailure),
            New("a commit gives its job to the host that commits", host => OwnJob(host, ofLaterTurn: false)),
            New("a commit gives its job to the host that commits, also in a later turn", host => OwnJob(host, ofLaterTurn: true)),
            New("a commit gives a host no more jobs than the workflow may run", OwnJobsWithinLimit),
            New("workflows that ask for jobs at once each keep to their own limit", OwnJobsTogether),
            New("a host that can't run its own job gives it back uncounted", OwnJobReturned),
            New("a job that its host doesn't start waits again when the lease ends", OwnJobOfLostHost),
            New("the receipt of a result goes once its time is over", ExpiredReceipt),
            New("the job of a lost worker waits again", LostWorker),
            New("an attempt that never ran is not counted", UnusedAttempt),
            New("a worker keeps its job while it renews its lease", RenewedLease),
            New("a failed job waits for its next attempt", Retry),
            New("a suspended workflow starts no job, but keeps those that run", Suspended),
            New("a job ends with its workflow", EndedWorkflow),
            New("a workflow does not end while a worker takes its job", NoEndMeanwhile),
            New("the job of a child starts only while its parent has the child", JobOfChild),
            New("jobs are found page by page", Pages),
        ];
    }

    private static async Task ConcurrentWorkers(JobHost host)
    {
        await StartAsync(host, "order", "mail");
        var (job, dispatch) = await FindAsync(host, "mail");
        Equal(("arguments of mail", 0), (dispatch.Arguments, job.PriorAttempt), "what the worker gets to run");
        var grants = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => host.Jobs.TryGrantDispatchedWorkerJobAsync(dispatch, "worker " + i, 4, Lease, default)));
        var grant = grants.Single(grant => grant is not null)!;
        Equal((1, 1), (grant.AttemptNumber, grant.Slot), "the attempt and its slot");
        Equal(0, (await WaitingAsync(host)).Length, "jobs that still wait");
        Equal(new(0, 1), await host.Jobs.CountWorkerJobsAsync(Queue, 10, null, default), "the counts");
    }

    private static async Task Slots(JobHost host)
    {
        await StartAsync(host, "order", "1", "2", "3");
        Equal(2, (await host.Jobs.CountWorkerJobsAsync(Queue, 10, jobsPerWorkflow: 2, default)).Waiting, "jobs that can start");
        var dispatches = await Task.WhenAll((await WaitingAsync(host)).Select(async job => (await host.Jobs.ReadQueuedWorkerDispatchAsync(job, null, default))!));
        var grants = await Task.WhenAll(dispatches.Select(dispatch => host.Jobs.TryGrantDispatchedWorkerJobAsync(dispatch, "worker", 2, Lease, default)));
        // Two workers that see the same free slot can both lose it to a third one, so a worker tries again.
        foreach (var dispatch in dispatches) grants = [.. grants, await host.Jobs.TryGrantDispatchedWorkerJobAsync(dispatch, "worker", 2, Lease, default)];
        var granted = grants.OfType<WorkerJobGrant>().OrderBy(grant => grant.Slot).ToArray();
        Equal("1 2", string.Join(' ', granted.Select(grant => grant.Slot)), "the slots");
        Equal(new(0, 2), await host.Jobs.CountWorkerJobsAsync(Queue, 10, jobsPerWorkflow: 2, default), "the counts");

        That(await host.Jobs.TryReleaseWorkerGrantAsync(granted[0], default), "the worker could not give its job back");
        var next = (await WaitingAsync(host)).Single(waiting => waiting.Job != granted[0].Job);
        Equal(1, (await GrantAsync(host, next)).Slot, "the slot of the job that was given back");
    }

    private static async Task Result(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        Equal(StageWorkerCompletion.Refused, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "a result before the job began");
        That((await EnterAsync(host, grant, dispatch)).Entered is { FailedAttempts: 0 }, "the job did not begin");
        That((await EnterAsync(host, grant, dispatch)).Entered is null, "the job began twice");

        Equal(0, (await host.Jobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 10, default)).Grants.Length, "saved results before there is one");
        Equal(StageWorkerCompletion.Staged, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "the result");
        Equal(StageWorkerCompletion.AlreadyStaged, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "the repeat of the result");
        Equal(StageWorkerCompletion.Refused, await host.Jobs.StageWorkerCompletionAsync(grant, Sent with { Result = "\"lost\"" }, default), "another result");
        Equal(grant.Attempt, (await host.Jobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 10, default)).Grants.Single().Attempt, "the attempt whose result is saved");

        Equal(WorkerResultDisposition.Accepted, await host.AcceptAsync(grant), "the saved result");
        Equal(WorkerResultDisposition.AlreadyAccepted, await host.AcceptAsync(grant, Sent), "the accepted result");
        Equal(WorkerResultDisposition.Refused, await host.AcceptAsync(grant, Sent with { Result = "\"lost\"" }), "another result after the accepted one");
        Equal(StageWorkerCompletion.AlreadyAccepted, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "the accepted result, saved again");
        Equal(new(0, 0), await host.Jobs.CountWorkerJobsAsync(Queue, 10, null, default), "the counts");
        await ReceivesAsync(host, workflow, "sent");
    }

    private static async Task DirectResult(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        Equal(WorkerResultDisposition.Refused, await host.AcceptAsync(grant, Sent), "a result before the job began");
        await EnterAsync(host, grant, dispatch);
        Equal(WorkerResultDisposition.Refused, await host.AcceptAsync(grant with { Attempt = "another" }, Sent), "the result of another attempt");
        Equal(WorkerResultDisposition.Accepted, await host.AcceptAsync(grant, Sent), "the result");
        await ReceivesAsync(host, workflow, "sent");
    }

    private static async Task HandedInResult(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail", "print");
        foreach (var key in new[] { "mail", "print" })
        {
            var (grant, dispatch) = await TakeAsync(host, key);
            await EnterAsync(host, grant, dispatch);
            That(await host.HandInAsync(grant, Sent with { Key = key }), "the workflow did not take the result");
            Equal(StageWorkerCompletion.Refused, await host.Jobs.StageWorkerCompletionAsync(grant, Sent with { Key = key }, default), "the result, saved after all");
            That(!await host.HandInAsync(grant, Sent with { Key = key }), "the workflow took the result twice");
        }
        Equal(new(0, 0), await host.Jobs.CountWorkerJobsAsync(Queue, 10, null, default), "the counts");
        Equal(2, host.ReceivedBy(workflow).Count(message => message.Kind == Kinds.JobFinished), "the results that the workflow received");
    }

    private static async Task HandedInTogether(JobHost host)
    {
        var running = await RunJobsOfManyAsync(host);
        That((await HandInAllAsync(host, running)).All(taken => taken), "a workflow did not take its result");
        Equal(new(0, 0), await host.Jobs.CountWorkerJobsAsync(Queue, 100, null, default), "the counts");
        foreach (var (workflow, _) in running) await ReceivesAsync(host, workflow, "sent");
    }

    private static async Task HandedInBesideLostWorker(JobHost host)
    {
        var running = await RunJobsOfManyAsync(host);
        var lost = running[3].Grant;
        That(await host.Jobs.TryReleaseWorkerGrantAsync(lost, default), "the job was not taken from the worker");
        await TakeAsync(host, "mail");

        var taken = await HandInAllAsync(host, running);
        That(!taken[3], "the workflow took the result of the lost worker");
        for (var index = 0; index < running.Count; index++)
            if (!taken[index])
                Equal(index == 3 ? StageWorkerCompletion.Refused : StageWorkerCompletion.Staged,
                    await host.Jobs.StageWorkerCompletionAsync(running[index].Grant, Sent, default), $"the result of job {index}, saved after all");
    }

    /// <summary>Runs a job for each of more workflows than the databases compare one by one in a commit.</summary>
    private static async Task<List<(Admission Workflow, WorkerJobGrant Grant)>> RunJobsOfManyAsync(JobHost host)
    {
        var running = new List<(Admission, WorkerJobGrant)>();
        for (var index = 0; index < 12; index++)
        {
            var workflow = await StartAsync(host, "order " + index, "mail");
            var (grant, dispatch) = await TakeAsync(host, "mail");
            await EnterAsync(host, grant, dispatch);
            running.Add((workflow, grant));
        }
        return running;
    }

    private static async Task<bool[]> HandInAllAsync(JobHost host, List<(Admission Workflow, WorkerJobGrant Grant)> running)
    {
        await host.RunAsync();
        var taken = Task.WhenAll(running.Select(item => host.HandIn(item.Grant, Sent)));
        await host.RunUntilAsync(() => taken.IsCompleted);
        return await taken;
    }

    private static async Task HandedInByAnother(JobHost host)
    {
        await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, grant, dispatch);
        That(!await host.HandInAsync(grant with { Attempt = "another" }, Sent), "the workflow took the result of another attempt");
        Equal(StageWorkerCompletion.Staged, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "the result of the attempt that has the job");
    }

    private static async Task HandedInByLostWorker(JobHost host)
    {
        await StartAsync(host, "order", "mail");
        var (lost, dispatch) = await TakeAsync(host, "mail", ShortLease);
        await EnterAsync(host, lost, dispatch);
        await Task.Delay(ShortLease);
        That(await host.Jobs.TryExpireWorkerGrantAsync(lost, default), "the job was not taken from the lost worker");
        var (next, nextDispatch) = await TakeAsync(host, "mail");
        That(!await host.HandInAsync(lost, Sent), "the workflow took the result of the lost worker");
        await EnterAsync(host, next, nextDispatch);
        Equal(StageWorkerCompletion.Staged, await host.Jobs.StageWorkerCompletionAsync(next, Sent, default), "the result of the next worker");
    }

    private static async Task HandedInAndStored(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, grant, dispatch);
        var (taken, gate) = await BeginResultTurnAsync(host, workflow, grant);
        Equal(StageWorkerCompletion.Staged, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "the result, saved during the turn");
        Equal(WorkerResultDisposition.Refused, await host.AcceptAsync(grant), "the saved result during the turn");
        gate.SetResult();
        await host.RunUntilAsync(() => taken.IsCompleted);
        That(await taken, "the turn did not end the job");
        Equal(WorkerResultDisposition.Refused, await host.AcceptAsync(grant), "the saved result after the turn");
        Equal(new(0, 0), await host.Jobs.CountWorkerJobsAsync(Queue, 10, null, default), "the counts");
        await ReceivesAsync(host, workflow, "sent");
    }

    private static async Task HandedInToBusyWorkflow(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail", "print");
        var (first, firstDispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, first, firstDispatch);
        var (second, secondDispatch) = await TakeAsync(host, "print");
        await EnterAsync(host, second, secondDispatch);
        var (_, gate) = await BeginResultTurnAsync(host, workflow, first);

        var printed = Sent with { Key = "print" };
        var taken = host.HandIn(second, printed);
        await host.RunAsync();
        That(!taken.IsCompleted, "the result did not wait for the turn");
        Equal(StageWorkerCompletion.Staged, await host.Jobs.StageWorkerCompletionAsync(second, printed, default), "the result, saved meanwhile");
        Equal(WorkerResultDisposition.Accepted, await host.AcceptAsync(second), "the saved result during the turn");
        That(!await taken, "the owner kept the result in memory as well");
        Equal(new(0, 1), await host.Jobs.CountWorkerJobsAsync(Queue, 10, null, default), "the counts during the turn");
        gate.SetResult();
        await host.RunUntilAsync(() => host.ReceivedBy(workflow).Count(message => message.Kind == Kinds.JobFinished) == 2);
        await host.RunAsync();
        Equal(2, host.ReceivedBy(workflow).Count(message => message.Kind == Kinds.JobFinished), "the results that the workflow received");
    }

    private static async Task HandedInPastDeadline(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail", host.ShortJob);
        var (first, firstDispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, first, firstDispatch);
        var (late, lateDispatch) = await TakeAsync(host, host.ShortJob);
        await EnterAsync(host, late, lateDispatch);
        var (taken, gate) = await BeginResultTurnAsync(host, workflow, first);
        var waits = host.HandIn(late, Sent with { Key = host.ShortJob });
        await host.RunAsync();
        That(!waits.IsCompleted, "the result did not wait for the turn");
        await Task.Delay(TimeSpan.FromSeconds(2));
        gate.SetResult();
        await host.RunUntilAsync(() => host.ReceivedBy(workflow).Count(message => message.Kind == Kinds.JobFinished) == 2);
        That(await taken, "the turn did not end the first job");
        That(!await waits, "the workflow took the late result");
        await host.RunAsync();
        var results = host.ReceivedBy(workflow).Where(message => message.Kind == Kinds.JobFinished).ToArray();
        That(results is [_, { Payload: { } payload }] && payload.Contains(JobResultEncoding.DeadlineError), "the workflow did not get the timeout once");
    }

    private static async Task HandedInLongFailure(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail", ShortLease);
        await EnterAsync(host, grant, dispatch);
        var (taken, gate) = await BeginResultTurnAsync(host, workflow, grant, Sent with { Result = "\"fail\"" });
        await Task.Delay(ShortLease);
        That(await host.Jobs.TryExpireWorkerGrantAsync(grant, default), "the job was not taken from its worker");
        gate.SetResult();
        await host.RunUntilAsync(async () => await host.ReadStatusAsync(Tenant, workflow.Actor!.Value.Id, default) is ActorStatus.Faulted);
        That(await taken, "the workflow did not keep the result");
        Equal(0, (await WaitingAsync(host)).Length, "jobs that wait");
    }

    private static async Task HandedInToLongTurn(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail", ShortLease);
        await EnterAsync(host, grant, dispatch);
        var (taken, gate) = await BeginResultTurnAsync(host, workflow, grant);
        await Task.Delay(ShortLease);
        That(await host.Jobs.TryExpireWorkerGrantAsync(grant, default), "the job was not taken from its worker");
        gate.SetResult();
        await host.RunUntilAsync(() => taken.IsCompleted);
        That(await taken, "the turn did not end the job");
        Equal(0, (await WaitingAsync(host)).Length, "jobs that wait");
        await ReceivesAsync(host, workflow, "sent");
    }

    private static async Task HandedInWhileEnding(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, grant, dispatch);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Gate = gate.Task;
        await host.SendStopAsync(workflow, "stop", host.EndKind);
        await host.RunUntilAsync(() => host.ReceivedBy(workflow).Any(message => message.Kind == host.EndKind));
        var taken = host.HandIn(grant, Sent);
        await host.RunAsync();
        That(!taken.IsCompleted, "the result did not wait for the turn");
        gate.SetResult();
        await host.RunUntilAsync(() => taken.IsCompleted);
        That(!await taken, "the ended workflow took the result");
        Equal(new(0, 0), await host.Jobs.CountWorkerJobsAsync(Queue, 10, null, default), "the counts");
    }

    private static async Task HandedInWhileStopping(JobHost host)
    {
        await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, grant, dispatch);
        var taken = host.HandIn(grant, Sent);
        await host.DisposeAsync();
        That(taken.IsCompleted && !await taken, "the stopped owner kept the result");
        Equal(StageWorkerCompletion.Staged, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "the result, saved for the next owner");
    }

    private static async Task HandedInWhileSuspended(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, grant, dispatch);
        await host.ControlAsync(workflow, "suspend", Kinds.Suspend);
        await host.RunAsync();
        That(!await host.HandInAsync(grant, Sent), "the suspended workflow took the result");

        Equal(StageWorkerCompletion.Staged, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "the result, saved by its worker");
        await host.ControlAsync(workflow, "resume", Kinds.Resume);
        await host.RunUntilAsync(async () => (await host.Jobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 10, default)).Grants.Length == 1);
        Equal(WorkerResultDisposition.Accepted, await host.AcceptAsync(grant), "the result afterwards");
        await ReceivesAsync(host, workflow, "sent");
    }

    private static async Task HandedInFailure(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, grant, dispatch);
        var broken = Sent with { Result = "\"fail\"" };
        That(await host.HandInAsync(grant, broken), "the workflow that parks on the result did not keep it");
        await host.RunUntilAsync(async () => await host.ReadStatusAsync(Tenant, workflow.Actor!.Value.Id, default) is ActorStatus.Faulted);
        Equal(StageWorkerCompletion.AlreadyAccepted, await host.Jobs.StageWorkerCompletionAsync(grant, broken, default), "the result that the workflow keeps");
        Equal(new(0, 0), await host.Jobs.CountWorkerJobsAsync(Queue, 10, null, default), "the counts");
    }

    private static async Task OwnJob(JobHost host, bool ofLaterTurn)
    {
        var starter = new RecordingStarter(limit: 2);
        host.Starter = starter.Starter;
        var workflow = await StartAsync(host, "order");
        if (ofLaterTurn)
            await host.RunUntilAsync(async () => await host.ReadStatusAsync(Tenant, workflow.Actor!.Value.Id, default) is not null);
        await host.TellAsync(workflow, "mail", host.JobKind);
        var (start, told) = starter.Started.Single();
        Equal(0, (await WaitingAsync(host)).Length, "jobs that wait for a worker");

        var started = await host.Jobs.ReadStartedWorkerJobAsync(start, null, default);
        That(started is { Grant.AttemptNumber: 1, Work: not null }, "the host did not get its job");
        That(told is { Work: not null }, "the commit did not tell what it gave to the host");
        Equal(started!.Grant, told!.Grant, "the attempt that the commit told");
        Equal(JsonSerializer.Serialize(started.Work!.Value.Dispatch), JsonSerializer.Serialize(told.Work!.Value.Dispatch), "the job that the commit told");
        Equal(JsonSerializer.Serialize(started.Work.Value.Entry), JsonSerializer.Serialize(told.Work.Value.Entry), "the entry that the commit told");
        That(await host.HandInAsync(started.Grant, Sent), "the workflow did not take the result");
        await ReceivesAsync(host, workflow, "sent");
    }

    private static async Task OwnJobsWithinLimit(JobHost host)
    {
        var starter = new RecordingStarter(limit: 1);
        host.Starter = starter.Starter;
        await StartAsync(host, "order", "mail", "invoice");
        var ((mail, toldMail), (invoice, toldInvoice)) = (starter.Started[0], starter.Started[1]);
        That(await host.Jobs.ReadStartedWorkerJobAsync(mail, null, default) is not null &&
            await host.Jobs.ReadStartedWorkerJobAsync(invoice, null, default) is null, "the host got more jobs than one, or none");
        That(toldMail is not null && toldInvoice is null, "the commit did not tell which job it gave to the host");
        Equal("invoice", (await WaitingAsync(host)).Single().Job.Key, "the job that waits");
    }

    private static async Task OwnJobsTogether(JobHost host)
    {
        var starter = new RecordingStarter(limit: 1);
        host.Starter = starter.Starter;
        var busy = await StartAsync(host, "busy", "mail");
        var free = await StartAsync(host, "free");
        await host.RunUntilAsync(async () => await host.ReadStatusAsync(Tenant, free.Actor!.Value.Id, default) is not null);
        await host.SendStopAsync(busy, "invoice", host.JobKind);
        await host.SendStopAsync(free, "print", host.JobKind);
        await host.RunUntilAsync(() => starter.Started.Count == 3);
        Equal("mail print", string.Join(' ', starter.Started.Where(job => job.Told is not null).Select(job => job.Start.Job.Key).Order(StringComparer.Ordinal)),
            "the jobs that the host got");
        Equal("invoice", (await WaitingAsync(host)).Single().Job.Key, "the job that waits");
    }

    private static async Task OwnJobReturned(JobHost host)
    {
        var starter = new RecordingStarter(limit: 2);
        host.Starter = starter.Starter;
        await StartAsync(host, "order", "mail");
        That(await host.Jobs.TryReturnStartedWorkerJobAsync(starter.Started.Single().Start, default), "the host could not give the job back");
        Equal(1, (await TakeAsync(host, "mail")).Grant.AttemptNumber, "the first attempt that can run");
    }

    private static async Task OwnJobOfLostHost(JobHost host)
    {
        var starter = new RecordingStarter(limit: 2, ShortLease);
        host.Starter = starter.Starter;
        await StartAsync(host, "order", "mail");
        await Task.Delay(ShortLease);
        var lost = (await ExpiredAsync(host)).Single();
        Equal(starter.Started.Single().Start.Attempt, lost.Attempt, "the lost job");
        That(await host.Jobs.TryExpireWorkerGrantAsync(lost, default), "the job was not taken from the lost host");
        Equal(2, (await TakeAsync(host, "mail")).Grant.AttemptNumber, "the next attempt");
    }

    /// <summary>Asks for every job, and leaves it to the case to run it.</summary>
    private sealed class RecordingStarter(int limit, TimeSpan? lease = null)
    {
        internal JobStarter Starter => new(Reserve, (start, told) => Started.Add((start, told)), _ => throw new ConformanceException("the job was not created"));
        internal List<(JobStart Start, StartedJob? Told)> Started { get; } = [];

        private IReadOnlyList<JobStart> Reserve(TurnOutcome turn) =>
            [.. turn.Sent.Where(message => message is { Kind: Kinds.Job, InboxScope: > 0 }).Select(message => new JobStart(
                new(Tenant, message.Target.Partition, turn.Instance, turn.Row!.Creation, message.Read<JobTicket>().Key, message.JobGeneration),
                JobPool.Default, "host", Guid.NewGuid().ToString("N"), lease ?? Lease, limit))];
    }

    private static async Task ExpiredReceipt(JobHost host)
    {
        await StartAsync(host, "order", "mail", "print");
        foreach (var (key, retention) in new[] { ("mail", TimeSpan.FromMilliseconds(1)), ("print", TimeSpan.FromMinutes(5)) })
        {
            var (grant, dispatch) = await TakeAsync(host, key);
            await EnterAsync(host, grant, dispatch);
            Equal(WorkerResultDisposition.Accepted, await host.AcceptAsync(grant, Sent with { Key = key }, retention), $"the result of {key}");
            await Task.Delay(20);
            Equal(key == "mail" ? WorkerResultDisposition.Refused : WorkerResultDisposition.AlreadyAccepted, await host.AcceptAsync(grant, Sent with { Key = key }),
                $"the repeat of the result of {key}");
        }
        Equal(0, await host.Jobs.SweepWorkerReceiptsAsync("other", 10, default), "receipts of another tenant");
        Equal(1, await host.Jobs.SweepWorkerReceiptsAsync(Tenant, 10, default), "receipts whose time is over");
        Equal(0, await host.Jobs.SweepWorkerReceiptsAsync(Tenant, 10, default), "receipts that are left");
    }

    private static async Task LostWorker(JobHost host)
    {
        await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail", ShortLease);
        await EnterAsync(host, grant, dispatch);
        Equal(0, (await ExpiredAsync(host)).Length, "lost jobs while the lease lasts");
        That(!await host.Jobs.TryExpireWorkerGrantAsync(grant, default), "the job was taken from its worker during the lease");
        await Task.Delay(ShortLease);
        Equal(grant.Attempt, (await ExpiredAsync(host)).Single().Attempt, "the lost job");
        That(await host.Jobs.TryExpireWorkerGrantAsync(grant, default), "the job was not taken from the lost worker");
        That(!await host.Jobs.TryExpireWorkerGrantAsync(grant, default), "the job was taken from the lost worker twice");

        var (next, nextDispatch) = await TakeAsync(host, "mail");
        Equal(2, next.AttemptNumber, "the next attempt");
        That((await EnterAsync(host, next, nextDispatch)).Entered is { FailedAttempts: 0 }, "the lost attempt counted as a failure");
        That(await host.Jobs.TryRenewWorkerGrantAsync(grant, Lease, default) is null, "the lost worker renewed its lease");
        Equal(StageWorkerCompletion.Refused, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "the result of the lost worker");
        That(!await host.Jobs.TryReleaseWorkerGrantAsync(grant, default), "the lost worker gave the job back");
    }

    private static async Task UnusedAttempt(JobHost host)
    {
        await StartAsync(host, "order", "mail");
        var (returned, _) = await TakeAsync(host, "mail");
        That(await host.Jobs.TryReleaseWorkerGrantAsync(returned, default), "the worker could not give the job back");
        var (lost, _) = await TakeAsync(host, "mail", ShortLease);
        await Task.Delay(ShortLease);
        That(await host.Jobs.TryExpireWorkerGrantAsync(lost, default), "the job was not taken from the lost worker");
        Equal(1, (await TakeAsync(host, "mail")).Grant.AttemptNumber, "the first attempt that can run");
        That(!await host.Jobs.TryReleaseWorkerGrantAsync(returned, default), "an earlier worker gave the job back once more");
    }

    private static async Task RenewedLease(JobHost host)
    {
        await StartAsync(host, "order", "mail");
        var (grant, _) = await TakeAsync(host, "mail", ShortLease);
        var renewed = (await host.Jobs.TryRenewWorkerGrantAsync(grant, Lease, default))!;
        That(renewed.LeaseUntil > grant.LeaseUntil, "the lease did not get longer");
        Equal(renewed, await host.Jobs.TryRenewWorkerGrantAsync(grant, Lease, default), "the repeat of the renewal");
        await Task.Delay(ShortLease);
        Equal(0, (await ExpiredAsync(host)).Length, "lost jobs after the renewal");
    }

    private static async Task Retry(JobHost host)
    {
        await StartAsync(host, "order", "mail");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, grant, dispatch);
        Equal(RetryWorkerJob.TooLate, await host.Jobs.TryRetryWorkerJobAsync(grant, TimeSpan.FromHours(2), default), "a retry after the deadline");
        Equal(RetryWorkerJob.Retried, await host.Jobs.TryRetryWorkerJobAsync(grant, TimeSpan.FromSeconds(1), default), "the retry");
        Equal(RetryWorkerJob.Refused, await host.Jobs.TryRetryWorkerJobAsync(grant, TimeSpan.FromSeconds(1), default), "the repeat of the retry");
        Equal(0, (await WaitingAsync(host)).Length, "jobs that can start before their time");
        Equal(0, (await host.Jobs.CountWorkerJobsAsync(Queue, 10, jobsPerWorkflow: 1, default)).Waiting, "the count of jobs that can start before their time");
        await Task.Delay(1000);
        var (next, nextDispatch) = await TakeAsync(host, "mail");
        Equal(2, next.AttemptNumber, "the next attempt");
        That((await EnterAsync(host, next, nextDispatch)).Entered is { FailedAttempts: 1 }, "the failure did not count");
    }

    private static async Task Suspended(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail", "print");
        var (running, dispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, running, dispatch);
        var (waiting, _) = await FindAsync(host, "print");
        await host.ControlAsync(workflow, "suspend", Kinds.Suspend);
        await host.RunUntilAsync(async () => await host.Jobs.ReadQueuedWorkerDispatchAsync(waiting, null, default) is null);

        var renewed = await host.Jobs.TryRenewWorkerGrantAsync(running, Lease * 2, default);
        That(renewed is not null, "the running job lost its worker");
        Equal(StageWorkerCompletion.Staged, await host.Jobs.StageWorkerCompletionAsync(running, Sent, default), "the result of the running job");
        Equal(0, (await host.Jobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, null, 10, default)).Grants.Length, "results that the suspended workflow takes");
        Equal(WorkerResultDisposition.Refused, await host.AcceptAsync(running), "the result while the workflow is suspended");

        await host.ControlAsync(workflow, "resume", Kinds.Resume);
        await host.RunUntilAsync(async () => await host.Jobs.ReadQueuedWorkerDispatchAsync(waiting, null, default) is not null);
        Equal(WorkerResultDisposition.Accepted, await host.AcceptAsync(running), "the result afterwards");
        await ReceivesAsync(host, workflow, "sent");
    }

    private static async Task EndedWorkflow(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail", "print");
        var (grant, dispatch) = await TakeAsync(host, "mail");
        await EnterAsync(host, grant, dispatch);
        await host.TellAsync(workflow, "stop", host.EndKind);
        Equal(0, (await WaitingAsync(host)).Length, "jobs that wait");
        That(await host.Jobs.TryRenewWorkerGrantAsync(grant, Lease, default) is null, "the worker kept the job");
        Equal(StageWorkerCompletion.Refused, await host.Jobs.StageWorkerCompletionAsync(grant, Sent, default), "the result of the job");
        Equal(new(0, 0), await host.Jobs.CountWorkerJobsAsync(Queue, 10, null, default), "the counts");
    }

    private static async Task NoEndMeanwhile(JobHost host)
    {
        var workflow = await StartAsync(host, "order", "mail");
        var (job, _) = await FindAsync(host, "mail");
        var mayEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Gate = mayEnd.Task;
        await host.SendStopAsync(workflow, "stop", host.EndKind);
        await host.RunUntilAsync(() => host.ReceivedBy(workflow).Any(message => message.Kind == host.EndKind));
        Task? ends = null;
        await host.JobStore.WriteAsync(async (jobs, token) =>
        {
            That(await jobs.HoldJobAsync(job.Job, token) is { Actor.State.StartsJobs: true }, "the job is not there");
            mayEnd.TrySetResult();
            // This read takes no lock, so only the commit of the workflow waits for the worker.
            ends ??= Task.Run(() => host.RunUntilAsync(async () =>
                await host.ReadStatusAsync(Tenant, workflow.Actor!.Value.Id, default) is ActorStatus.Finished), token);
            await Task.WhenAny(ends, Task.Delay(300, token));
            That(!ends.IsCompleted, "the workflow ended while a worker held its job");
            return true;
        }, default);
        await ends!;
    }

    private static async Task JobOfChild(JobHost host)
    {
        var parent = await host.StartJobActorAsync("order");
        await host.TellAsync(parent, "1", host.ChildKind, "mail");
        await host.RunUntilAsync(async () => (await WaitingAsync(host)).Length == 1);
        var (_, dispatch) = await FindAsync(host, "mail");
        That(dispatch.Binding.Generated?.Parent is { } attached && attached.Reference == parent.Actor!.Value.Id, "the worker did not hear of the parent");
        var stranger = dispatch with
        {
            Binding = dispatch.Binding with { Generated = dispatch.Binding.Generated! with { Parent = dispatch.Binding.Generated.Parent! with { Fingerprint = "another" } } }
        };
        That(await host.Jobs.TryGrantDispatchedWorkerJobAsync(stranger, "worker", 4, Lease, default) is null, "the job started for another parent");
        var grant = (await host.Jobs.TryGrantDispatchedWorkerJobAsync(dispatch, "worker", 4, Lease, default))!;
        That((await EnterAsync(host, grant, dispatch)).Entered is not null, "the job did not begin");
    }

    private static async Task Pages(JobHost host)
    {
        await StartAsync(host, "first", "1", "2", "3");
        await StartAsync(host, "second", "4", "5");
        Equal("1 2 3 4 5", Keys(await AllWaitingAsync()), "the jobs that wait");
        Equal(5, (await host.Jobs.ReadSparseWorkerScopesAsync(Tenant, WorkerScan.Queued(JobPool.Default), default))!.Length, "the partitions of the jobs that wait");
        Equal(0, (await host.Jobs.ReadSparseWorkerScopesAsync(Tenant, WorkerScan.Queued("another"), default))!.Length, "the partitions of another pool");
        Equal("0", string.Join(' ', await host.Jobs.ReadWorkerScopesAsync(Tenant, [0, 1], WorkerScan.Queued(JobPool.Default), default)), "the partitions with jobs");
        Equal(0, (await host.Jobs.ReadWorkerScopesAsync("other", [0], WorkerScan.Queued(JobPool.Default), default)).Length, "the partitions of another tenant");
        Equal(new(3, 0), await host.Jobs.CountWorkerJobsAsync(Queue, 3, null, default), "a count that stops at its limit");

        foreach (var key in new[] { "1", "2", "3", "4", "5" })
        {
            var (grant, dispatch) = await TakeAsync(host, key, ShortLease);
            if (key == "5") continue;
            await EnterAsync(host, grant, dispatch);
            await host.Jobs.StageWorkerCompletionAsync(grant, Sent with { Key = key }, default);
        }
        await Task.Delay(ShortLease);
        Equal("1 2 3 4", Keys(await AllStagedAsync()), "the jobs with a saved result");
        Equal("5", Keys((await ExpiredAsync(host)).Select(grant => grant.Job)), "the lost jobs");

        async Task<List<WorkerJobIdentity>> AllWaitingAsync()
        {
            var (jobs, after) = (new List<WorkerJobIdentity>(), default(WorkerJobIdentity));
            do
            {
                var page = await host.Jobs.ReadQueuedWorkerJobsAsync(Queue, 0, after, 2, default);
                That(page.Jobs.Length <= 2, "a page was too long");
                jobs.AddRange(page.Jobs.Select(job => job.Job));
                after = page.Next;
            } while (after is not null);
            return jobs;
        }

        async Task<List<WorkerJobIdentity>> AllStagedAsync()
        {
            var (jobs, after) = (new List<WorkerJobIdentity>(), default(WorkerJobIdentity));
            do
            {
                var page = await host.Jobs.ReadStagedWorkerCompletionsAsync(Tenant, 0, after, 2, default);
                That(page.Grants.Length <= 2, "a page was too long");
                jobs.AddRange(page.Grants.Select(grant => grant.Job));
                after = page.Next;
            } while (after is not null);
            return jobs;
        }

        static string Keys(IEnumerable<WorkerJobIdentity> jobs) => string.Join(' ', jobs.Select(job => job.Key).Order(StringComparer.Ordinal));
    }

    private static readonly JobFinished Sent = new("mail", "\"sent\"", null);

    /// <summary>Starts a workflow that asks for these jobs.</summary>
    private static async Task<Admission> StartAsync(JobHost host, string operation, params string[] jobs)
    {
        var workflow = await host.StartJobActorAsync(operation);
        foreach (var job in jobs) await host.TellAsync(workflow, job, host.JobKind);
        return workflow;
    }

    private static async Task<QueuedWorkerJob[]> WaitingAsync(JobHost host) => (await host.Jobs.ReadQueuedWorkerJobsAsync(Queue, 0, null, 100, default)).Jobs;

    private static async Task<(QueuedWorkerJob Job, QueuedWorkerDispatch Dispatch)> FindAsync(JobHost host, string key)
    {
        var job = (await WaitingAsync(host)).Single(job => job.Job.Key == key);
        return (job, (await host.Jobs.ReadQueuedWorkerDispatchAsync(job, null, default))!);
    }

    /// <summary>Has the workflow begin the turn that takes this result. The turn goes on when the gate is opened.</summary>
    private static async Task<(Task<bool> Taken, TaskCompletionSource Gate)> BeginResultTurnAsync(JobHost host, Admission workflow, WorkerJobGrant grant,
        JobFinished? result = null)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Gate = gate.Task;
        await host.RunAsync();
        var taken = host.HandIn(grant, result ?? Sent);
        await host.RunUntilAsync(() => host.ReceivedBy(workflow).Any(message => message.Kind == Kinds.JobFinished));
        return (taken, gate);
    }

    private static async Task<(WorkerJobGrant Grant, QueuedWorkerDispatch Dispatch)> TakeAsync(JobHost host, string key, TimeSpan? lease = null)
    {
        var (job, dispatch) = await FindAsync(host, key);
        return (await GrantAsync(host, job, lease), dispatch);
    }

    private static async Task<WorkerJobGrant> GrantAsync(JobHost host, QueuedWorkerJob job, TimeSpan? lease = null) =>
        await host.Jobs.TryGrantDispatchedWorkerJobAsync((await host.Jobs.ReadQueuedWorkerDispatchAsync(job, null, default))!, "worker", 4, lease ?? Lease, default) ??
        throw new ConformanceException($"the worker did not get the job {job.Job.Key}");

    private static Task<WorkerEntryResult> EnterAsync(JobHost host, WorkerJobGrant grant, QueuedWorkerDispatch dispatch) =>
        host.Jobs.TryEnterAsync(grant, dispatch.Binding, dispatch.TicketPayload, default);

    /// <summary>The first page of the jobs whose worker is lost.</summary>
    private static async Task<WorkerJobGrant[]> ExpiredAsync(JobHost host) =>
        (await host.Jobs.ReadExpiredWorkerGrantsAsync(Tenant, 0, null, 100, default)).Grants;

    private static async Task ReceivesAsync(JobHost host, Admission workflow, string result)
    {
        await host.RunUntilAsync(() => host.ReceivedBy(workflow).Any(message => message.Kind == Kinds.JobFinished));
        await host.RunAsync();
        That(host.ReceivedBy(workflow).Where(message => message.Kind == Kinds.JobFinished).ToArray() is [{ Payload: { } payload }] && payload.Contains(result),
            "the workflow did not get the result once");
    }
}
