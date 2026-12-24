using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

internal static partial class SqliteHostLifetimeChecks
{
    private static async Task CheckGatedJobShutdownAsync(string path, Contract.BoundScope scope, bool fenceInBatch,
        bool cancelStop, CancellationToken token)
    {
        await InstallFoundationAsync(path, TimedJobKind, token);
        var ingress = await SqliteEmbeddedHosting.OpenFoundationAsync(path, TimedJobKind, cancellationToken: token);
        var definitions = new SqliteAdmissionDefinitions();
        var store = new EfStore(() => OpenFoundationDb(path, definitions), postgres: false, fenceInBatch);
        await using var db = OpenFoundationDb(path);
        using var releaseJob = new ManualResetEventSlim();
        var actor = new GatedJobActor(releaseJob);
        var log = new LifetimeLog();
        var escalations = 0;
        await using var service = SqliteEmbeddedHostedService.ForFoundation(path, "gated-job-node", actor,
            _ => Interlocked.Increment(ref escalations), Loops, fenceInBatch, log);
        await service.StartAsync(token);

        try
        {
            var job = await AdmitAsync("job");
            await actor.JobEntered.Task.WaitAsync(token);
            var pending = await store.ReadFirstRootAsync(scope.Tenant, job.Id, token);
            Require(pending is { Status: InstanceStatus.Running, Revision: 1, Jobs: not null },
                "the gated job belongs to a committed running actor");

            var independent = await AdmitAsync("independent");
            using (var turnBudget = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                turnBudget.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await WaitForFinishedAsync(independent, 1, turnBudget.Token);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new InvalidOperationException("The independent actor did not commit while the synchronous job held its gate.");
                }
            }
            Require(!actor.JobExited.Task.IsCompleted, "an independently admitted actor commits while the job remains gated");

            if (!cancelStop)
            {
                releaseJob.Set();
                await WaitForFinishedAsync(job, 3, token);
                using var deadline = NewDeadline();
                await service.StopAsync(deadline.Token);
                Require(service.LastError is null && Volatile.Read(ref escalations) == 0 && log.Kills == 0 &&
                    await db.Partitions.AsNoTracking().AllAsync(row => row.Owner == null, token),
                    "a normal stop completes and returns SQLite ownership");
                Require(actor.ResultsApplied == 1 && (await ReadJobRowsAsync(pending!.Actor.Id)).Length == 0,
                    "the successful job settles once and retires its ticket and deadline");
                return;
            }

            var before = await ReadJobRowsAsync(pending!.Actor.Id);
            Require(before.Length == 2 && before.Any(row => row.Kind == Kinds.Job) && before.Any(row => row.Kind == Kinds.JobDeadline),
                "the original job ticket and its deadline exist before the stop");
            using (var deadline = NewDeadline())
                await RequireCancellationAsync(service.StopAsync(deadline.Token), deadline.Token, token);

            Require(!actor.JobExited.Task.IsCompleted && service.LastError is null && Volatile.Read(ref escalations) == 0 && log.Kills == 1,
                "the deadline cancels the caller without escalating while the gated job is still blocked");
            await service.StopAsync(token); // Join the underlying stop while the callback remains blocked.
            Require(await db.Partitions.AsNoTracking().AllAsync(row => row.Owner == "gated-job-node", token),
                "the killed owner leaves its partition to expire");

            releaseJob.Set();
            Require(await actor.JobExited.Task.WaitAsync(token), "the late callback observes the original job cancellation token");
            var settled = await store.ReadFirstRootAsync(scope.Tenant, job.Id, token);
            var after = await ReadJobRowsAsync(pending.Actor.Id);
            Require(settled is { Status: InstanceStatus.Running, Revision: 1, Jobs: not null } &&
                actor.ResultsApplied == 0 && before.SequenceEqual(after),
                "the cancelled owner's late return keeps the original durable job and deadline without settling a result");
        }
        finally
        {
            releaseJob.Set();
        }

        static CancellationTokenSource NewDeadline() => new(TimeSpan.FromSeconds(5));

        async Task<Contract.ActorRef> AdmitAsync(string definition)
        {
            var result = await ingress.SendAsync(scope, new Contract.Target.Start(new(TimedJobKind, definition)),
                definition, Contract.Kinds.Start, cancellationToken: token);
            Require(result is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "the SQLite owner admits a durable actor");
            return result.Actor!.Value;
        }

        async Task WaitForFinishedAsync(Contract.ActorRef reference, long revision, CancellationToken wait)
        {
            while (await store.ReadFirstRootAsync(scope.Tenant, reference.Id, wait) is not
                { Status: InstanceStatus.Finished, Revision: var observed } || observed != revision)
            {
                if (service.LastError is { } fault) throw new InvalidOperationException("The SQLite job fixture failed.", fault);
                await Task.Delay(20, wait);
            }
        }

        async Task<JobRow[]> ReadJobRowsAsync(string id) =>
            await db.Messages.AsNoTracking().Where(row => row.Target == id && row.InboxScope == EfStore.RootTimedJobScope)
                .OrderBy(row => row.Seq).Select(row => new JobRow(row.Id, row.Kind, row.JobGeneration, row.Due, row.Done)).ToArrayAsync(token);
    }

    private sealed record JobRow(string Id, string Kind, long Generation, long Due, bool Done);

    private sealed class GatedJobActor(ManualResetEventSlim releaseJob) : Contract.IActorType
    {
        internal TaskCompletionSource JobEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> JobExited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int ResultsApplied { get; private set; }

        public string Type => TimedJobKind;
        public bool Withholds(Contract.ActorHeader header) => false;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw new NotSupportedException();

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            if (turn.StartSettings is not null && turn.Header.TypeData == "job")
            {
                turn.StartJob("gated", timeout: TimeSpan.FromSeconds(20));
                turn.State = "\"pending\"";
                return ValueTask.CompletedTask;
            }
            if (turn.StartSettings is null)
            {
                if (turn.Inbox is not [{ Kind: Contract.Kinds.JobFinished, Payload: { } payload }] ||
                    Json.Read<Contract.JobFinished>(payload) is not { Key: "gated", Error: null, Result: "\"success\"" })
                    throw new InvalidOperationException("The gated actor expected its recorded successful result.");
                ResultsApplied++;
            }
            turn.End(Contract.ActorStatus.Finished);
            return ValueTask.CompletedTask;
        }

        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token)
        {
            JobEntered.SetResult();
            // Model a synchronous callback that cannot observe cancellation until the provider returns.
            releaseJob.Wait();
            JobExited.SetResult(token.IsCancellationRequested);
            return ValueTask.FromResult<object?>("success");
        }
    }
}
