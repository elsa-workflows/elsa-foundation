using System.Collections.Concurrent;
using System.IO;
using Elsa.Actors.Jobs;
using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.Conformance.Jobs;

public static partial class WorkerStagedWakeChecks
{
    private const string Tenant = "staged-wake";
    private const string Model = "staged-wake-probe";
    private const long Deadline = 100_000;
    private const int TailScope = JobWorkers.ScopeBatchSize + 1;
    private static readonly WorkerCallbackBinding Binding = new("ref", Model, "route", [], null, null);
    private static readonly WorkerJobIdentity Local = Job(7, "local");
    private static readonly WorkerJobIdentity Missed = Job(8, "missed");
    private static readonly WorkerJobIdentity Remote = Job(TailScope, "remote");

    public static async Task<int> RunAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var store = new Store();
        var actor = new Actor();
        var errors = new ConcurrentQueue<Exception>();
        var adapter = new ActorAdapter(new Headers(), actor, store.WorkerIssuer, key => key);
        var pickup = CheckJobWorkers.For(Tenant, actor, (_, _) => ValueTask.FromResult(true));
        var loop = pickup.RunAsync(store, adapter, store.AcceptAsync, TailScope + 1, _ => true, () => stop.IsCancellationRequested,
            errors.Enqueue, TimeSpan.FromSeconds(3), stop.Token);
        try
        {
            // Make all three bodies durable after their scans took a snapshot. The remote
            // replay writes the same exact body twice without calling the local pump.
            await store.InitialScanHeld.Task.WaitAsync(budget.Token);
            await store.LocalResultsStaged.Task.WaitAsync(budget.Token);
            store.StageRemote();
            store.StageRemote();
            store.ReleaseScan.TrySetResult();

            await store.ResultsApplied.Task.WaitAsync(budget.Token);
        }
        finally
        {
            store.ReleaseScan.TrySetResult();
            stop.Cancel();
            await loop;
        }

        var applications = store.Applications.ToArray();
        Console.WriteLine("Applications by staged scope-search count: " +
            string.Join(", ", applications.Select(application => $"{application.Job.Key} after {application.Scans}")));
        // The two local results are on different partitions, so either one may come first.
        Check(applications is [(var first, 2), (var second, 2), (var remote, 4)] &&
              ((first, second) == (Local, Missed) || (first, second) == (Missed, Local)) && remote == Remote,
            "local results apply before another scope scan, also after a lost save reply; a remote result applies on the periodic scan");
        Check(store.Pages.ToArray() is [7, 8, TailScope] or [8, 7, TailScope] && actor.Entries == 2,
            "one exact page per result and no callback for remote or repeated delivery");
        Check(errors.ToArray() is [LostStageReply], "only the expected staging acknowledgement is lost");
        await CheckBacklogAsync(budget.Token);
        return 0;
    }

    // The periodic pass runs once here, so everything after the first page depends on reading on.
    private static async Task CheckBacklogAsync(CancellationToken budget)
    {
        const int results = 100, failing = 30;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget);
        var store = new Store(results);
        var errors = new ConcurrentQueue<Exception>();
        for (var i = 0; i < results; i++) store.Stage(Job(1, i.ToString("D3")));
        // Between the others, and together more than a page: reading the first page again would never get past them.
        for (var i = 0; i < failing; i++) store.Stage(Job(1, i.ToString("D3") + "-fails"));
        var actor = new Actor();
        var adapter = new ActorAdapter(new Headers(), actor, store.WorkerIssuer, key => key);
        var loop = CheckJobWorkers.For(Tenant, actor, (_, _) => ValueTask.FromResult(true)).RunAsync(store, adapter,
            (grant, retention, token) => grant.Job.Key.EndsWith("-fails", StringComparison.Ordinal) ? throw new IOException("no answer") : store.AcceptAsync(grant, retention, token), 2,
            _ => true, () => stop.IsCancellationRequested, errors.Enqueue, TimeSpan.FromHours(1), stop.Token);
        try { await store.ResultsApplied.Task.WaitAsync(budget); }
        finally
        {
            stop.Cancel();
            await loop;
        }
        Check(errors.Count == failing && errors.All(error => error is IOException),
            "the results behind a page of failing ones apply without another periodic pass");
    }

    private static WorkerJobIdentity Job(int scope, string key) => new(Tenant, scope, key, 1, key, 0);

    private static void Check(bool success, string witness)
    {
        if (!success) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
    }

    private sealed class LostStageReply : IOException;

    private sealed class Store(int results = 3) : IWorkerJobStore
    {
        public Task<WorkerJobCount> CountWorkerJobsAsync(JobQueue queue, int limit, int? jobsPerWorkflow, CancellationToken token) =>
            Task.FromResult(new WorkerJobCount(0, 0));

        private readonly ConcurrentDictionary<WorkerJobIdentity, byte> _queued = new(new Dictionary<WorkerJobIdentity, byte>
        {
            [Local] = 0,
            [Missed] = 0
        });
        private readonly ConcurrentDictionary<WorkerJobIdentity, WorkerJobGrant> _entered = new();
        private readonly ConcurrentDictionary<WorkerJobIdentity, WorkerJobGrant> _staged = new();
        private int _stagedLocal;
        private int _scans;
        internal TaskCompletionSource InitialScanHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseScan { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource LocalResultsStaged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ResultsApplied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ConcurrentQueue<int> Pages { get; } = new();
        internal ConcurrentQueue<(WorkerJobIdentity Job, int Scans)> Applications { get; } = new();
        public FoundationSelfIssuer WorkerIssuer { get; } = new(value => value);

        internal void StageRemote() => Stage(Remote);
        internal void Stage(WorkerJobIdentity job) => _staged.TryAdd(job, Grant(job, "remote-worker"));

        public async Task<int[]> ReadWorkerScopesAsync(string tenant, int[] scopes, WorkerScan scan, CancellationToken token)
        {
            if (scan == WorkerScan.Assigned) return [];
            if (scan.Kind == WorkerScan.Jobs.Queued) return scopes.Where(scope => _queued.Keys.Any(job => job.Partition == scope)).ToArray();
            var result = scopes.Where(scope => _staged.Keys.Any(job => job.Partition == scope)).ToArray();
            if (Interlocked.Increment(ref _scans) == 2)
            {
                InitialScanHeld.TrySetResult();
                await ReleaseScan.Task.WaitAsync(token);
            }
            return result;
        }

        public Task<QueuedWorkerJobPage> ReadQueuedWorkerJobsAsync(JobQueue queue, int partition, WorkerJobIdentity? after,
            int limit, CancellationToken token) => Task.FromResult(new QueuedWorkerJobPage(
                _queued.Keys.Where(job => job.Partition == partition).Select(job => new QueuedWorkerJob(job, 0)).ToArray(), null));

        public Task<QueuedWorkerDispatch?> ReadQueuedWorkerDispatchAsync(QueuedWorkerJob candidate, string? scheduleType, CancellationToken token) =>
            Task.FromResult<QueuedWorkerDispatch?>(new(candidate, Model, null, candidate.Job.Key, Binding, Deadline, null));

        public Task<WorkerJobGrant?> TryGrantDispatchedWorkerJobAsync(QueuedWorkerDispatch dispatch, string worker,
            int limit, TimeSpan lease, CancellationToken token) => Task.FromResult<WorkerJobGrant?>(
                _queued.TryRemove(dispatch.Queued.Job, out _) ? Grant(dispatch.Queued.Job, worker) : null);

        public Task<WorkerEntryResult> TryEnterAsync(WorkerJobGrant grant, WorkerCallbackBinding expected, string? expectedPayload,
            CancellationToken token)
        {
            var job = grant.Job;
            if (expectedPayload != job.Key || !_entered.TryAdd(job, grant)) throw Unexpected();
            return Task.FromResult(new WorkerEntryResult(new(Binding, InstanceRef.In(job.Partition, job.Actor),
                new JobTicket(Model, job.Key, null, Deadline), FailedAttempts: 0)));
        }

        public async Task<StageWorkerCompletion> StageWorkerCompletionAsync(WorkerJobGrant grant, JobFinished outcome, CancellationToken token)
        {
            await InitialScanHeld.Task.WaitAsync(token);
            if (outcome.Key != grant.Job.Key || _entered.GetValueOrDefault(grant.Job) != grant) throw Unexpected();
            if (!_staged.TryAdd(grant.Job, grant)) return StageWorkerCompletion.AlreadyStaged;
            if (Interlocked.Increment(ref _stagedLocal) == 2) LocalResultsStaged.TrySetResult();
            if (grant.Job == Missed) throw new LostStageReply();
            return StageWorkerCompletion.Staged;
        }

        public Task<StagedWorkerCompletionPage> ReadStagedWorkerCompletionsAsync(string tenant, int partition,
            WorkerJobIdentity? after, int limit, CancellationToken token)
        {
            Pages.Enqueue(partition);
            var grants = _staged.Values.Where(grant => grant.Job.Partition == partition &&
                    (after is null || string.CompareOrdinal(grant.Job.Key, after.Key) > 0)).OrderBy(grant => grant.Job.Key, StringComparer.Ordinal).ToArray();
            return Task.FromResult(new StagedWorkerCompletionPage(grants.Take(limit).ToArray(), grants.Length > limit ? grants[limit - 1].Job : null));
        }

        internal Task<WorkerResultDisposition> AcceptAsync(WorkerJobGrant grant, TimeSpan retention, CancellationToken token)
        {
            if (!_staged.TryRemove(new KeyValuePair<WorkerJobIdentity, WorkerJobGrant>(grant.Job, grant))) throw Unexpected();
            Applications.Enqueue((grant.Job, Volatile.Read(ref _scans)));
            if (Applications.Count == results) ResultsApplied.TrySetResult();
            return Task.FromResult(WorkerResultDisposition.Accepted);
        }

        public Task<int> SweepWorkerReceiptsAsync(string tenant, int limit, CancellationToken token) => Task.FromResult(0);
        public Task<StartedJob?> ReadStartedWorkerJobAsync(JobStart start, string? stateForActorType, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> TryReturnStartedWorkerJobAsync(JobStart start, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<long> ReadWorkerTimeAsync(CancellationToken token) => ValueTask.FromResult(10_000L);
        public Task<WorkerCallbackBinding?> ReadWorkerBindingAsync(WorkerJobGrant grant, CancellationToken token,
            WorkerCallbackBinding? deniedBinding = null, string? expectedPayload = null) => throw Unexpected();
        public Task<WorkerJobGrant?> TryRenewWorkerGrantAsync(WorkerJobGrant grant, TimeSpan lease, CancellationToken token) => throw Unexpected();
        public Task<ExpiredWorkerGrantPage> ReadExpiredWorkerGrantsAsync(string tenant, int partition,
            ActiveWorkerCursor? after, int limit, CancellationToken token) => Task.FromResult(new ExpiredWorkerGrantPage([], null));
        public Task<bool> TryExpireWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) => throw Unexpected();
        public Task<bool> TryReleaseWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) => throw Unexpected();
        public Task<QueuedWorkerDispatch?> ReadOfferedWorkerDispatchAsync(OfferedWorkerJob offer, string? scheduleType, CancellationToken token) => throw Unexpected();
        public Task<WorkerJobGrant?> TryTakeOfferedWorkerJobAsync(OfferedWorkerJob offer, string worker, TimeSpan lease, CancellationToken token) => throw Unexpected();
        public Task<bool> TryReturnOfferedWorkerJobAsync(OfferedWorkerJob offer, CancellationToken token) => throw Unexpected();
        public Task<RetryWorkerJob> TryRetryWorkerJobAsync(WorkerJobGrant grant, TimeSpan delay, CancellationToken token) => throw Unexpected();

        private static WorkerJobGrant Grant(WorkerJobIdentity job, string worker) =>
            new(job, new(job.Tenant, job.Partition, job.Actor, job.Creation), worker, "attempt-" + job.Key, 1, 1, Deadline, Deadline);
    }

    private sealed class Headers : IRootDispatchHeaders
    {
        public (string Tenant, string Reference) Creator(Message creator) => throw Unexpected();
        public FoundationDispatchHeader Checkpoint(InstanceRow row) => throw Unexpected();
    }

    private sealed class Actor(Func<Contract.IJob, CancellationToken, ValueTask<object?>>? execute = null) : Contract.IActorType
    {
        private int _entries;
        internal int Entries => Volatile.Read(ref _entries);
        public string Type => Model;
        public bool Withholds(Contract.ActorHeader header) => false;
        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token) => throw Unexpected();
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token)
        {
            Interlocked.Increment(ref _entries);
            return execute is null ? ValueTask.FromResult<object?>(job.Key) : execute(job, token);
        }
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw Unexpected();
        public long TerminalGrowth(Contract.ActorHeader header, string state) => throw Unexpected();
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => throw Unexpected();
    }

    private static InvalidOperationException Unexpected() => new("Unexpected staged wake interaction.");
}
