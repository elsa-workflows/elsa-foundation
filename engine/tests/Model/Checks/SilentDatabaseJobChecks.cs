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
