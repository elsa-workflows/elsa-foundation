using System.Diagnostics;
using Kernel.Runtime;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record DeferredWorkerOutcome(WorkerJobGrant Grant, JobFinished Outcome);
    private sealed record EnteredDeferredWorker(WorkerJobGrant Grant, string Model, JobContext Context);

    internal async Task<DeferredWorkerOutcome?> RunDeferredWorkerJobAsync(Worker owner, WorkerJobGrant grant, string worker,
        ActorAdapter adapter, Watchdog watchdog, Action<int> wake, CancellationToken token)
    {
        if (grant.Job.Creation != 1 || grant.Worker != worker || !adapter.OwnsQualifiedWorkerResults(RootSelfIssuer)) return null;
        EnteredDeferredWorker? entered = null;
        var reply = owner.QueueQualifiedWorkerResultAsync(grant.Job.Partition, RootSelfIssuer, (fence, ct) =>
            watchdog.RunAsync("qualified deferred worker entry", ct, async watched =>
            {
                var checkpoint = new DeferredEntryCheckpoint(grant, adapter);
                var commit = await CommitAsync(new CommitBatch(fence.Partition, fence.Epoch, fence.Position, owner.Lease,
                    false, [], [], []), checkpoint, Stopwatch.GetTimestamp(), watched);
                if (!commit.Landed) return new QualifiedWorkerResult(WorkerResultDisposition.Refused, FenceRefused: !checkpoint.Checked);
                entered = checkpoint.Entry;
                return new QualifiedWorkerResult(WorkerResultDisposition.Accepted, commit, PublishedInputs: checkpoint.Armed);
            }).AsTask(), token, out var queued);
        if (queued) wake(grant.Job.Partition);
        if (await reply != WorkerResultDisposition.Accepted || entered is null) return null;
        return new(entered.Grant, await InvokeQualifiedWorkerCallbackAsync(adapter, entered.Model, entered.Context, token));
    }

    private sealed record DeferredEntryCheckpoint(WorkerJobGrant Grant, ActorAdapter Adapter) : QualifiedRootCheckpoint(0)
    {
        internal bool Checked { get; private set; }
        internal bool Armed { get; private set; }
        internal EnteredDeferredWorker? Entry { get; private set; }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            Checked = true;
            if (!db.UsesDeferredWorkerBudget) return false;
            if (db.Database.IsNpgsql()) await RequirePostgresAssignmentSlotIndexAsync(db, token);
            var job = Grant.Job;
            var row = await LockWorkerJobAsync(db, job, token);
            if (!MatchesWorkerGrant(row, Grant) ||
                row is not { HasDeferredSource: true, EnteredAt: null, LeaseUntil: { } lease, ReceiptUntil: null }) return false;
            var binding = await ReadWorkerExecutionBindingAsync(db, job, token);
            if (binding is not { Header: { } storedHeader }) return false;
            var header = DurableKeyJson.Read<RootHeader>(storedHeader);
            if (!Adapter.AcceptsQualifiedWorkerCallback(header.Model)) return false;
            var storeKey = DurableKeyJson.Write(job.Key);
            var wire = await db.Database.SqlQuery<string?>($"""
                SELECT "DeferredSource" AS "Value" FROM "FoundationWorkerAssignments"
                WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                    AND "Generation" = {job.Generation} AND "JobKey" = {storeKey} AND "Attempt" = {Grant.Attempt}
                """).SingleOrDefaultAsync(token);
            var key = InboxKey.Ticket(job.Actor, job.Key, job.Creation, job.Generation);
            var source = (new Message(key.Id, new(job.Actor), Kinds.Job, wire, job.Actor,
                TargetCreation: job.Creation, SenderCreation: job.Creation) { JobGeneration = job.Generation }).WithInboxScope(key.Scope);
            if (RootJobTicket.ReadDeferred(source, job.Actor, header.Model) is not { DeferredBudget: { } budget } dormant) return false;

            if (row.Deadline == 0)
            {
                if ((await RootLiveJobStatements.For(db).ReadLiveAsync(db, job.Actor, job.Partition, job.Generation, token)).Length != 0)
                    return false;
            }
            else if (await LockOpenWorkerJobInputsAsync(db, job, row.Deadline, token) is not { } inputs ||
                RootJobTicket.Read(inputs.Ticket, job.Actor, header.Model, timed: true) is not { } old || old.Arguments != dormant.Arguments)
                return false;

            var now = await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
            if (now >= lease || row.Deadline != 0 && now >= row.Deadline) return false;
            var deadline = row.Deadline == 0 ? checked(now + budget) : row.Deadline;
            var until = Math.Min(lease, deadline);
            var ticket = dormant with { DeferredBudget = null, Deadline = deadline, Timer = DurableTurn.FoundationJobDeadlineId(job.Actor, job.Creation, job.Generation) };
            if (row.Deadline == 0 &&
                (!await InsertArmedWorkerInputAsync(db, job, RootJobTicket.Deadline(job.Actor, ticket), token) ||
                !await InsertArmedWorkerInputAsync(db, job, source with { Payload = Json.Write(ticket) }, token)))
                return false;

            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "FoundationWorkerAssignments" SET "EnteredAt" = {now}, "Deadline" = {deadline}, "LeaseUntil" = {until}
                WHERE "Tenant" = {job.Tenant} AND "Partition" = {job.Partition} AND "Actor" = {job.Actor} AND "Creation" = {job.Creation}
                    AND "Generation" = {job.Generation} AND "JobKey" = {storeKey} AND "Attempt" = {Grant.Attempt}
                    AND "EnteredAt" IS NULL AND COALESCE("Deadline", 0) = {row.Deadline}
                """, token) != 1) return false;
            Armed = row.Deadline == 0;
            var armed = Grant with { Deadline = deadline, LeaseUntil = until };
            Entry = new(armed, header.Model, BindWorkerJobContext(source.Target, ticket, armed, binding.Reference, header));
            return true;
        }
    }

    private static async Task<bool> InsertArmedWorkerInputAsync(KernelDb db, WorkerJobIdentity job, Message original, CancellationToken token)
    {
        var wire = EncodeRootTimedJob(original, job.Generation);
        var due = wire.Due ?? 0;
        var written = db.Database.IsNpgsql()
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Messages" ("Id", "InboxScope", "Partition", "Target", "Kind", "Payload", "Sender", "Due",
                    "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                VALUES ({wire.Id}, {RootTimedJobScope}, {job.Partition}, {job.Actor}, {wire.Kind}, {wire.Payload},
                    {job.Actor}, {due}, false, 0, 0, 0, {job.Generation})
                """, token)
            : await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Messages" ("Id", "InboxScope", "Partition", "Target", "Kind", "Payload", "Sender", "Due",
                    "Seq", "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                SELECT {wire.Id}, {RootTimedJobScope}, {job.Partition}, {job.Actor}, {wire.Kind}, {wire.Payload},
                    {job.Actor}, {due}, high + 1, 0, 0, 0, 0, {job.Generation}
                FROM (SELECT coalesce(MAX("Seq"), 0) AS high FROM "Messages")
                WHERE high < {long.MaxValue}
                """, token);
        return written == 1;
    }
}
