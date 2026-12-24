using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore : IWorkerJobStore
{
    private sealed record WorkerExecutionBinding(string Reference, string? Header, string? Parent, string? Fault,
        string? Executable, string Fingerprint, string Creator);
    private sealed record WorkerParentBirth(string Reference, string Fingerprint, string? Children);

    Task<WorkerJobGrant?> IWorkerJobStore.TryGrantDispatchedWorkerJobAsync(QueuedWorkerDispatch dispatch, string worker, int limit, TimeSpan lease, CancellationToken token) =>
        TryGrantDispatchedWorkerJobAsync(dispatch, worker, limit, lease, token);

    ValueTask<long> IWorkerJobStore.ReadWorkerTimeAsync(CancellationToken token) =>
        ReadRootTimedJobPublicationTimeAsync(token);

    Task<WorkerJobGrant?> IWorkerJobStore.TryRenewWorkerGrantAsync(WorkerJobGrant grant, TimeSpan lease, CancellationToken token) =>
        TryRenewWorkerGrantAsync(grant, lease, token);

    Task<StageWorkerCompletion> IWorkerJobStore.StageWorkerCompletionAsync(WorkerJobGrant grant, JobFinished outcome, CancellationToken token) =>
        StageWorkerCompletionAsync(grant, outcome, token);

    Task<StagedWorkerCompletionPage> IWorkerJobStore.ReadStagedWorkerCompletionsAsync(string tenant, int partition, WorkerJobIdentity? after, int limit, CancellationToken token) =>
        ReadStagedWorkerCompletionsAsync(tenant, partition, after, limit, token);

    Task<bool> IWorkerJobStore.TryExpireWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) =>
        TryExpireWorkerGrantAsync(grant, token);
    Task<bool> IWorkerJobStore.TryReleaseWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) =>
        TryReleaseWorkerGrantAsync(grant, token);

    FoundationSelfIssuer? IWorkerJobStore.WorkerIssuer => RootSelfIssuer;

    async Task<WorkerCallbackBinding?> IWorkerJobStore.ReadWorkerBindingAsync(WorkerJobGrant grant, CancellationToken token,
        WorkerCallbackBinding? deniedBinding, string? expectedPayload)
    {
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        if (await ReadWorkerEntryAsync(db, grant, expectedPayload, deniedBinding?.Generated, token) is not { } entry) return null;
        if (deniedBinding is null) return entry.Binding;
        // A denied predicate cannot spend the grant. Return fresh facts only for the same live route.
        if (entry.Binding.Generated is not null || !entry.Binding.MatchesRoute(deniedBinding) || entry.Binding.Matches(deniedBinding)) return null;
        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        return now < entry.LeaseUntil && now < grant.Deadline ? entry.Binding : null;
    }

    async Task<WorkerEntryResult> IWorkerJobStore.TryEnterAsync(
        WorkerJobGrant grant, WorkerCallbackBinding expected, string? expectedPayload, CancellationToken token)
    {
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        if (await ReadWorkerEntryAsync(db, grant, expectedPayload, expected.Generated, token) is not { } entry) return default;
        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        if (now >= entry.LeaseUntil || now >= grant.Deadline) return default;
        if (!entry.Binding.Matches(expected))
            return entry.Binding.Generated is null && entry.Binding.MatchesRoute(expected)
                ? new(Changed: entry.Binding) : default;
        if (!await MarkWorkerEntryAsync(db, grant, now, token)) return default;
        await tx.CommitAsync(token);
        return new(Entered: new(entry.Binding, entry.Target, entry.Ticket));
    }

    private static async Task<(WorkerCallbackBinding Binding, InstanceRef Target, JobTicket Ticket, long LeaseUntil)?> ReadWorkerEntryAsync(
        KernelDb db, WorkerJobGrant grant, string? expectedPayload, WorkerGeneratedChild? generated, CancellationToken token)
    {
        var job = grant.Job;
        if (generated?.Parent is { } parent &&
            await ReadAttachedWorkerParentAsync(db, job, parent.Actor, locked: true, token) != parent)
            return null;
        var row = await LockWorkerJobAsync(db, job, token);
        if (!MatchesWorkerGrant(row, grant) || row is not { EnteredAt: null, LeaseUntil: { } lease, ReceiptUntil: null } ||
            await LockOpenWorkerJobInputsAsync(db, job, row.Deadline, token) is not { } inputs ||
            expectedPayload is not null && inputs.Ticket.Payload != expectedPayload)
            return null;

        var binding = await ReadWorkerExecutionBindingAsync(db, job, generated, token);
        if (binding is null || RootJobTicket.Read(inputs.Ticket, job.Actor, binding.Model, timed: true) is not { } ticket)
            return null;
        return (binding, inputs.Ticket.Target, ticket, lease);
    }

    private static async Task<WorkerCallbackBinding?> ReadWorkerExecutionBindingAsync(KernelDb db, WorkerJobIdentity job,
        WorkerGeneratedChild? generated, CancellationToken token)
    {
        // The exact birth and current checkpoint are joined by the worker lock. Read the bound public
        // reference here so grant/renewal/expiry do not materialize the header.
        var binding = await db.Database.SqlQuery<WorkerExecutionBinding>($"""
            SELECT b."Reference", i."FoundationHeader" AS "Header", i."Parent", i."Fault", b."Executable", b."Fingerprint", b."Creator"
            FROM "FoundationRootBirths" b
            JOIN "Instances" i ON i."Id" = {job.Actor} AND i."Partition" = b."Partition"
                AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
            WHERE b."Actor" = {job.Actor} AND b."Partition" = {job.Partition} AND b."Tenant" = {job.Tenant}
                AND b."Creation" = {job.Creation}
            """).SingleOrDefaultAsync(token);
        if (binding is not { Header: { } storedHeader } || binding.Parent != generated?.Parent?.Actor ||
            generated is not null && (binding.Executable is not null || binding.Creator != "root:" + job.Actor)) return null;
        var header = DurableKeyJson.Read<RootHeader>(storedHeader);
        return new(binding.Reference, header.Model, header.TypeData, header.Labels, binding.Parent, binding.Fault,
            generated is null ? null : new(binding.Fingerprint, generated.Parent));
    }

    private static async Task<WorkerAttachedParent?> ReadAttachedWorkerParentAsync(KernelDb db, WorkerJobIdentity job,
        string parent, bool locked, CancellationToken token)
    {
        if (job.Creation != 1 || parent == job.Actor || !new InstanceRef(job.Actor).ChildAddress ||
            !CreationProtocol.IsPhysicalAddress(job.Actor)) return null;
        FormattableString sql = $"""
            SELECT b."Reference", b."Fingerprint", p."Children"
            FROM "Instances" p JOIN "FoundationRootBirths" b ON b."Tenant" = p."FoundationTenant"
                AND b."Reference" = p."FoundationReference" AND b."Actor" = {parent} AND b."Partition" = p."Partition"
            WHERE p."Id" = {parent} AND p."Partition" = {job.Partition} AND b."Tenant" = {job.Tenant}
                AND b."Creation" = 1 AND NOT p."Retired" AND p."Status" = {(int)InstanceStatus.Running}
                AND p."FoundationParkAt" IS NULL AND p."Children" IS NOT NULL
            """;
        if (locked && db.Database.IsNpgsql())
            sql = System.Runtime.CompilerServices.FormattableStringFactory.Create(sql.Format + " FOR SHARE OF p, b", sql.GetArguments());
        var row = (await db.Database.SqlQuery<WorkerParentBirth>(sql).ToArrayAsync(token)).SingleOrDefault();
        return row is not null && ChildRegistry.Read(row.Children).Contains(new(job.Actor, job.Creation))
            ? new(parent, row.Reference, row.Fingerprint) : null;
    }
}
