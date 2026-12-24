using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private sealed record WorkerExecutionBinding(string Reference, string? Header);

    // The calling worker already holds a grant. Only its first committed entry can invoke the callback.
    // Staging and workflow acceptance are separate operations.
    internal async Task<JobFinished?> TryExecuteQualifiedWorkerJobAsync(
        WorkerJobGrant grant, string worker, ActorAdapter adapter, CancellationToken token)
    {
        var job = grant.Job;
        if (job.Creation != 1 || worker != grant.Worker || !adapter.OwnsQualifiedWorkerResults(RootSelfIssuer)) return null;
        if (await EnterQualifiedWorkerJobAsync(grant, adapter, token) is not { } entry) return null;
        return await InvokeQualifiedWorkerCallbackAsync(adapter, entry.Model, entry.Context, token);
    }

    private static async Task<JobFinished> InvokeQualifiedWorkerCallbackAsync(
        ActorAdapter adapter, string model, JobContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? value = null, error = null;
        try { value = JobResultEncoding.Value(await adapter.ExecuteJobAsync(model, context, token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (JobResultEncoding.LimitExceeded) { error = JobResultEncoding.Error; }
        catch (Exception failure) { error = failure.Message; }
        token.ThrowIfCancellationRequested();
        return new(context.Key, value, error);
    }

    private async Task<(string Model, JobContext Context)?> EnterQualifiedWorkerJobAsync(
        WorkerJobGrant grant, ActorAdapter adapter, CancellationToken token)
    {
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        var job = grant.Job;
        var row = await LockWorkerJobAsync(db, job, token);
        if (!MatchesWorkerGrant(row, grant) || row is not { HasDeferredSource: false, EnteredAt: null, LeaseUntil: { } lease, ReceiptUntil: null } ||
            await LockOpenWorkerJobInputsAsync(db, job, row.Deadline, token) is not { } inputs)
            return null;

        var binding = await ReadWorkerExecutionBindingAsync(db, job, token);
        if (binding is not { Header: { } storedHeader }) return null;
        var header = DurableKeyJson.Read<RootHeader>(storedHeader);
        if (!adapter.AcceptsQualifiedWorkerCallback(header.Model) ||
            RootJobTicket.Read(inputs.Ticket, job.Actor, header.Model, timed: true) is not { } ticket)
            return null;

        var context = BindWorkerJobContext(inputs.Ticket.Target, ticket, grant, binding.Reference, header);
        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        if (now >= lease || now >= row.Deadline || !await MarkWorkerEntryAsync(db, grant, now, token)) return null;
        await tx.CommitAsync(token);
        return (header.Model, context);
    }

    // The exact birth and current checkpoint are joined by the caller's lock.
    private static Task<WorkerExecutionBinding?> ReadWorkerExecutionBindingAsync(KernelDb db, WorkerJobIdentity job, CancellationToken token) =>
        db.Database.SqlQuery<WorkerExecutionBinding>($"""
            SELECT b."Reference", i."FoundationHeader" AS "Header" FROM "FoundationRootBirths" b
            JOIN "Instances" i ON i."Id" = {job.Actor} AND i."Partition" = b."Partition"
                AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
            WHERE b."Actor" = {job.Actor} AND b."Partition" = {job.Partition} AND b."Tenant" = {job.Tenant}
                AND b."Creation" = {job.Creation}
            """).SingleOrDefaultAsync(token);

    private static JobContext BindWorkerJobContext(InstanceRef actor, JobTicket ticket, WorkerJobGrant grant, string reference, RootHeader header) =>
        new(actor, ticket.Key, ticket.Arguments, grant.Job.Creation, grant.AttemptNumber, ticket.Deadline)
        {
            FoundationRoot = new(grant.Job.Tenant, reference, new(header.TypeData, header.Labels.ToDictionary(StringComparer.Ordinal))),
            QualifiedAttemptId = grant.Attempt
        };
}
