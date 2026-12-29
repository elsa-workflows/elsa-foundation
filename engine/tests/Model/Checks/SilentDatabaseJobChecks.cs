using System.Reflection;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class WorkerStagedWakeChecks
{
    /// <summary>A job whose lease ends while the database is silent. Another host may run it by then, so its handler has to stop.</summary>
    private static async Task VerifyHandlerStopsWithoutDatabaseAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var store = new Store();
        store.ReleaseScan.TrySetResult();
        var silent = DispatchProxy.Create<IWorkerJobStore, SilentStore>();
        var database = (SilentStore)(object)silent;
        database.Inner = store;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actor = new Actor(async (_, token) =>
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { stopped.TrySetResult(); }
            return null;
        });
        var adapter = new ActorAdapter(new Headers(), actor, store.WorkerIssuer, key => key, rootTimedJobClock: store.ReadWorkerTimeAsync);
        var loop = CheckJobWorkers.For(Tenant, actor, (_, _) => ValueTask.FromResult(true), SilentStore.Lease).RunAsync(silent, adapter, store.AcceptAsync,
            TailScope + 1, _ => true, () => stop.IsCancellationRequested, _ => { }, TimeSpan.FromMinutes(1), stop.Token);
        try
        {
            await database.CancellationBlocked.Task.WaitAsync(budget.Token);
            await stopped.Task.WaitAsync(budget.Token);
            Check(!database.Answers.IsSet, "a handler stops when its lease ends, also when cancelling the renewal blocks on a silent database");
        }
        finally
        {
            database.Answers.Set();
            stop.Cancel();
            await loop;
        }
    }

    /// <summary>With 128 partitions or fewer, a sweep reads the hints in batches, and else all at once.</summary>
    private static async Task VerifySweepsWithoutDatabaseAsync(int partitions, int? onlyBrokenPartition = null)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var unreachable = DispatchProxy.Create<IWorkerJobStore, UnreachableStore>();
        var database = (UnreachableStore)(object)unreachable;
        database.OnlyBrokenPartition = onlyBrokenPartition;
        database.LastPartition = partitions - 1;
        var actor = new Actor((_, _) => throw new InvalidOperationException("No job can start."));
        var adapter = new ActorAdapter(new Headers(), actor, new Store().WorkerIssuer, key => key, rootTimedJobClock: _ => ValueTask.FromResult(0L));
        var loop = CheckJobWorkers.For(Tenant, actor, (_, _) => ValueTask.FromResult(true), TimeSpan.FromSeconds(1)).RunAsync(unreachable, adapter,
            (_, _, _) => throw new InvalidOperationException("No result was read."), partitions, _ => true, () => stop.IsCancellationRequested, _ => { },
            TimeSpan.FromMilliseconds(50), stop.Token);
        await (onlyBrokenPartition is null ? database.SweptAgain : database.SweptToTheEnd).Task.WaitAsync(budget.Token);
        stop.Cancel();
        await loop;
        if (onlyBrokenPartition is not null) Check(true, "one partition that can't be read, by hint or by page, doesn't keep the sweeps from the ones after it");
        else Check(database.Pages <= MostPagesOfAnEndedSweep * database.Hints,
            $"without a database, a sweep over {partitions} partitions ends at its first pages, and each of the three sweeps comes back: {database.Pages} pages and {database.Hints} hints");
    }

    // Results are accepted eight pages at a time, and the second page that fails ends the sweep.
    private const int MostPagesOfAnEndedSweep = 9;

    /// <summary>Refuses every call, as a driver does while its server can't be reached, or all hints and the pages of one partition.</summary>
    public class UnreachableStore : DispatchProxy
    {
        private readonly Dictionary<string, int> _pages = [];
        private readonly HashSet<string> _finished = [];
        private readonly Lock _gate = new();

        internal TaskCompletionSource SweptAgain { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SweptToTheEnd { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int? OnlyBrokenPartition { get; set; }
        internal int LastPartition { get; set; }
        internal int Hints { get; private set; }
        internal int Pages => _pages.Values.Sum();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            lock (_gate)
            {
                if (method!.Name is nameof(IWorkerJobStore.ReadSparseWorkerScopesAsync) or nameof(IWorkerJobStore.ReadWorkerScopesAsync)) Hints++;
                object? empty = method.Name switch
                {
                    nameof(IWorkerJobStore.ReadQueuedWorkerJobsAsync) => Task.FromResult(new QueuedWorkerJobPage([], null)),
                    nameof(IWorkerJobStore.ReadStagedWorkerCompletionsAsync) => Task.FromResult(new StagedWorkerCompletionPage([], null)),
                    nameof(IWorkerJobStore.ReadExpiredWorkerGrantsAsync) => Task.FromResult(new ExpiredWorkerGrantPage([], null)),
                    _ => null
                };
                if (empty is not null)
                {
                    _pages[method.Name] = _pages.GetValueOrDefault(method.Name) + 1;
                    if (_pages.Count == 3 && _pages.Values.All(pages => pages > MostPagesOfAnEndedSweep)) SweptAgain.TrySetResult();
                    if (OnlyBrokenPartition is { } broken && !Equals(args![1], broken))
                    {
                        if (Equals(args[1], LastPartition) && _finished.Add(method.Name) && _finished.Count == 3) SweptToTheEnd.TrySetResult();
                        return empty;
                    }
                }
            }
            throw new IOException("The database can't be reached.");
        }
    }

    /// <summary>Doesn't answer a renewal, and blocks whoever cancels it, as Npgsql does while the server is silent.</summary>
    public class SilentStore : DispatchProxy
    {
        internal static readonly TimeSpan Lease = TimeSpan.FromMilliseconds(300);

        internal IWorkerJobStore Inner { get; set; } = null!;
        internal ManualResetEventSlim Answers { get; } = new();
        internal TaskCompletionSource CancellationBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IWorkerJobStore.TryGrantDispatchedWorkerJobAsync) => GrantAsync((Task<WorkerJobGrant?>)method.Invoke(Inner, args)!),
            nameof(IWorkerJobStore.TryRenewWorkerGrantAsync) => RenewAsync((CancellationToken)args![^1]!),
            _ => method.Invoke(Inner, args)
        };

        private async Task<WorkerJobGrant?> GrantAsync(Task<WorkerJobGrant?> granting) => await granting is { } grant
            ? grant with { LeaseUntil = await Inner.ReadWorkerTimeAsync(CancellationToken.None) + (long)Lease.TotalMilliseconds }
            : null;

        private async Task<WorkerJobGrant?> RenewAsync(CancellationToken token)
        {
            using var cancelled = token.Register(() =>
            {
                CancellationBlocked.TrySetResult();
                Answers.Wait();
            });
            await Task.Run(Answers.Wait);
            return null;
        }
    }
}
