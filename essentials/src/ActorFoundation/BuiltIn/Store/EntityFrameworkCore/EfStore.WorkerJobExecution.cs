using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private sealed record WorkerExecutionBinding(string Reference, string? Header, string? Parent, string? Fault);

    // The calling worker already holds a grant. Only its first committed entry can invoke the callback.
    // Staging and workflow acceptance are separate operations.
    internal async Task<JobFinished?> TryExecuteQualifiedWorkerJobAsync(
        WorkerJobGrant grant, string worker, ActorAdapter adapter, CancellationToken token, string? expectedPayload = null)
    {
        var job = grant.Job;
        if (job.Creation != 1 || worker != grant.Worker || !adapter.OwnsQualifiedWorkerResults(RootSelfIssuer)) return null;
        if (await EnterQualifiedWorkerJobAsync(grant, adapter, expectedPayload, token) is not { } entry) return null;

        token.ThrowIfCancellationRequested();
        string? value = null, error = null;
        try { value = JobResultEncoding.Value(await adapter.ExecuteJobAsync(entry.Model, entry.Context, token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (JobResultEncoding.LimitExceeded) { error = JobResultEncoding.Error; }
        catch (Exception failure) { error = JobResultEncoding.HandlerFailure(failure); }
        token.ThrowIfCancellationRequested();
        return new(job.Key, value, error);
    }

    private async Task<(string Model, JobContext Context)?> EnterQualifiedWorkerJobAsync(
        WorkerJobGrant grant, ActorAdapter adapter, string? expectedPayload, CancellationToken token)
    {
        await using var db = create();
        await using var tx = await OpenWorkerAssignmentTransactionAsync(db, token);
        var job = grant.Job;
        var row = await LockWorkerJobAsync(db, job, token);
        if (!MatchesWorkerGrant(row, grant) || row is not { EnteredAt: null, LeaseUntil: { } lease, ReceiptUntil: null } ||
            await LockOpenWorkerJobInputsAsync(db, job, row.Deadline, token) is not { } inputs ||
            expectedPayload is not null && inputs.Ticket.Payload != expectedPayload)
            return null;

        // The exact birth and current checkpoint are joined by the lock above. Read the bound public
        // reference here so grant/renewal/expiry do not materialize the header.
        var binding = await db.Database.SqlQuery<WorkerExecutionBinding>($"""
            SELECT b."Reference", i."FoundationHeader" AS "Header", i."Parent", i."Fault" FROM "FoundationRootBirths" b
            JOIN "Instances" i ON i."Id" = {job.Actor} AND i."Partition" = b."Partition"
                AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
            WHERE b."Actor" = {job.Actor} AND b."Partition" = {job.Partition} AND b."Tenant" = {job.Tenant}
                AND b."Creation" = {job.Creation}
            """).SingleOrDefaultAsync(token);
        if (binding is not { Header: { } storedHeader }) return null;
        var header = DurableKeyJson.Read<RootHeader>(storedHeader);
        if (RootJobTicket.Read(inputs.Ticket, job.Actor, header.Model, timed: true) is not { } ticket)
            return null;
        var labels = header.Labels.ToDictionary(StringComparer.Ordinal);
        var callbackHeader = new Contract.ActorHeader(new(binding.Reference), header.Model, job.Tenant,
            Contract.ActorStatus.Running, binding.Fault, null, null, header.TypeData, labels);
        if (!adapter.AcceptsQualifiedWorkerCallback(callbackHeader, binding.Parent))
            return null;

        var context = new JobContext(inputs.Ticket.Target, ticket.Key, ticket.Arguments, job.Creation, grant.AttemptNumber, ticket.Deadline)
        {
            FoundationRoot = new(job.Tenant, binding.Reference, new(header.TypeData, labels)),
            QualifiedAttemptId = grant.Attempt
        };
        var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
        if (now >= lease || now >= row.Deadline || !await MarkWorkerEntryAsync(db, grant, now, token)) return null;
        await tx.CommitAsync(token);
        return (header.Model, context);
    }
}
