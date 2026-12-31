using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Actors.Persistence.Conformance;
using ActorType = Elsa.Actors.Core.IActorType;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Creates real stores with the selected test faults and exposes observations of the owner transaction.</summary>
public static class StoreFixture
{
    public const string CommitMarker = OwnedCommand.Marker;

    public static IWorkerStore Create(Func<ActorDb> create, JournalProjection? projection = null, bool unfenced = false,
        bool definiteBeatsFence = false, bool fenceIgnoresCount = false, bool unorderedFenceLocks = false, bool holdsNodeRead = false) =>
        new EfStore(create, projection)
        {
            Unfenced = unfenced, DefiniteBeatsFence = definiteBeatsFence, FenceIgnoresCount = fenceIgnoresCount,
            UnorderedFenceLocks = unorderedFenceLocks, HoldsNodeRead = holdsNodeRead
        };

    public static int FenceViolations(IWorkerStore store) => ((EfStore)store).KeyViolationsAsFence;
    public static bool IsUnfenced(IWorkerStore store) => ((EfStore)store).Unfenced;

    public static async Task<JobOwner> OpenOwnerAsync(IWorkerStore workerStore, IReadOnlyList<ContributionMapping> mappings)
    {
        var store = (EfStore)workerStore;
        await store.PrepareOwnerAsync(default);
        return new JobOwner(store.WorkerAssignments, CreateOwner,
            (owner, grant, result, receiptRetention) => owner.QueueQualifiedWorkerResultAsync(grant.Job, store.RootSelfIssuer,
                (fence, token) => CommitAsync(grant, result, receiptRetention, fence, token), default, out _),
            (owner, grant, result) => owner.HandInResultAsync(grant, result, store.RootSelfIssuer,
                (fence, token) => CommitAsync(grant, result, TimeSpan.FromMinutes(5), fence, token, taken: true), out _));

        Task<QualifiedWorkerResult> CommitAsync(WorkerJobGrant grant, JobFinished? result, TimeSpan receiptRetention, PartitionFence fence, CancellationToken token,
            bool taken = false) =>
            store.CommitQualifiedWorkerJobResultAsync(grant, result, fence, TimeSpan.FromSeconds(30), receiptRetention, token, taken);

        Worker CreateOwner(ActorType workflow, ActorType schedule, IJobStarter? starter)
        {
            var scope = store.BindOwner(ContributionMapping.Bind(workflow, schedule, mappings));
            var adapter = new ActorAdapter(store.WorkerHeaders(scope), workflow, store.RootSelfIssuer, store.RootJobHandle,
                rootHeldReplies: true, schedule, supported: mappings.Select(m => m.Rule).ToArray()) { JobStarter = starter };
            // Nothing here renews the lease, so it must outlast a case on a slow machine.
            return new Worker("owner", 0, store, adapter, new WorkerOptions { Lease = TimeSpan.FromHours(1) });
        }
    }

    public static Task<Checkpoint?> ReadAsync(Func<ActorDb> create, string tenant, string reference) =>
        StoreTransaction.RunAsync<Checkpoint?>(create, async (store, token) =>
        {
            var transaction = new TargetTransaction(store);
            if (await transaction.FindRootAsync(tenant, reference, exclusive: false, token) is not { } address ||
                await transaction.LockTargetAsync(address, tenant, reference, token) is not { } row) return null;
            return new(row.Status, row.Suspended, row.Terminal is { } terminal ? new(terminal.Revision, terminal.At) : null,
                row.Park is { } park ? new(park.Revision, park.At) : null);
        }, default);

    public static Task WithLockedRootAsync(Func<ActorDb> create, string tenant, string reference, Func<CancellationToken, Task> work) =>
        StoreTransaction.RunAsync(create, async (store, token) =>
        {
            await new TargetTransaction(store).FindRootAsync(tenant, reference, exclusive: true, token);
            await work(token);
            return true;
        }, default);

    public sealed record Checkpoint(InstanceStatus Status, bool Suspended, Mark? Terminal, Mark? Park);
    public sealed record Mark(long Revision, long At);
}
