using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private sealed record ParkedJobCheckpoint(string Header, string Jobs, string Proof, string? Result);

    private sealed record ParkedTimedJobCheckpoint(WorkerRoot Root, ParkedRootJobCompletion Winner, IReadOnlyList<InboxKey> Inputs)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRootParkedTimedJobs || db.Database.CurrentTransaction is null) return false;
            var checkpoint = await ReadParkedCheckpointAsync(db, Root, Winner.Revision, token);
            if (checkpoint is null || ParkedRegistry(WithoutConsumedJob(checkpoint.Jobs, Root.Actor, checkpoint.Result)) is not { } jobs ||
                ReadParkedMembership(checkpoint.Proof, Root.Actor, jobs) is not { } members) return false;

            var completion = Winner.Completion;
            if (completion is not { Original.HasIssuedTicket: true, Result.HasIssuedTicket: true, PublishedAt: >= 0 } ||
                RootJobTicket.Read(completion.Original, Root.Actor, DurableKeyJson.Read<RootHeader>(checkpoint.Header).Model, timed: true) is not { } ticket ||
                completion.PublishedAt >= ticket.Deadline ||
                !FoundationMetadataLimits.FitsContent(completion.Result.Payload) ||
                !RootJobTicket.MatchesCompletion(completion.Original, completion.Result, ticket.Key)) return false;

            var generation = completion.Original.JobGeneration;
            if (!jobs.Contains(new(ticket.Key, generation)) ||
                members.Single(member => member.Generation == generation) is not { Ticket: { } ticketId, Deadline: { } deadlineId } live)
                return false;
            var deadline = RootJobTicket.Deadline(Root.Actor, ticket);
            if (Inputs.Count != 2 || !Inputs.Contains(deadline.InboxKey) || !Inputs.Contains(completion.Original.InboxKey)) return false;
            var statements = RootLiveJobStatements.For(db);
            var pair = await statements.ReadLiveAsync(db, Root.Actor, Root.Partition, generation, token);
            if (pair is not [var beforeDeadline, var beforeTicket] || beforeDeadline.Id != deadlineId || beforeTicket.Id != ticketId ||
                DecodeRootTimedRow(beforeDeadline) != deadline ||
                DecodeRootTimedRow(beforeTicket) != completion.Original.WithoutTicketAuthority() ||
                beforeDeadline.Seq >= beforeTicket.Seq)
                return false;
            var references = await statements.ReadLiveMetadataAsync(db, Root.Actor, Root.Partition, generation, token);
            if (DescribeLiveRootJob(references) is not { Ids: [var protectedTicket, var protectedDeadline] } ||
                protectedTicket != ticketId || protectedDeadline != deadlineId)
                return false;

            var outcome = RootJobTicket.RecordedResult(Root.Actor, ticket.Key, generation, completion.Result.Payload!);
            var result = EncodeRootTimedJob(outcome, generation);
            return await ExchangeProtectedParkedResultAsync(db, Root.Partition, Root.Actor, live, result, token);
        }
    }

    private static async Task<bool> ExchangeProtectedParkedResultAsync(KernelDb db, int partition, string actor,
        ParkedTimedJob member, Message result, CancellationToken token)
    {
        // The caller holds the run's row and has read this exact pair under it. The result takes over the protection of the
        // ticket and deadline: its message first, then its reference, then the old references, then their messages.
        if (result.Id != member.Result || member is not { Ticket: { } ticket, Deadline: { } deadline }) return false;
        if (await InsertRecordedTimedResultAsync(db, partition, actor, result, token) != 1 ||
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FoundationProtectedTimedJobs" ("Id", "InboxScope", "Actor")
                VALUES ({result.Id}, {RootTimedJobScope}, {actor}) ON CONFLICT ("Id", "InboxScope") DO NOTHING
                """, token) != 1 ||
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM "FoundationProtectedTimedJobs"
                WHERE "Actor" = {actor} AND "InboxScope" = {RootTimedJobScope} AND "Id" IN ({ticket}, {deadline})
                """, token) != 2 ||
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM "Messages" WHERE "Id" IN ({ticket}, {deadline}) AND "InboxScope" = {RootTimedJobScope}
                    AND "Target" = {actor} AND "Partition" = {partition} AND "JobGeneration" = {member.Generation}
                    AND NOT "Done" AND "FoundationKeptBy" IS NULL
                """, token) != 2) return false;
        var rows = await RootLiveJobStatements.For(db).ReadLiveMetadataAsync(db, actor, partition, member.Generation, token);
        return rows is [{ Kind: Kinds.JobFinished, Due: 0, Valid: true } recorded] && recorded.Id == result.Id;
    }

    private static async Task<ParkedJobCheckpoint?> ReadParkedCheckpointAsync(KernelDb db, WorkerRoot root, long revision,
        CancellationToken token)
    {
        FormattableString sql = $"""
            SELECT "FoundationHeader" AS "Header", "Jobs", "FoundationParkLiveJob" AS "Proof",
                "FoundationParkJobResult" AS "Result" FROM "Instances"
            WHERE "Id" = {root.Actor} AND "Partition" = {root.Partition} AND "Revision" = {revision}
                AND "FoundationReference" = {root.Reference} AND "FoundationTenant" = {root.Tenant}
                AND "Status" = {(int)InstanceStatus.Faulted} AND NOT "Retired" AND "FoundationParkAt" IS NOT NULL
                AND "FoundationParkLiveJob" IS NOT NULL AND "Jobs" IS NOT NULL AND "FoundationHeader" IS NOT NULL
                AND "FoundationParkClearing" IS NULL
                AND EXISTS (SELECT 1 FROM "FoundationRootBirths"
                    WHERE "Actor" = {root.Actor} AND "Partition" = {root.Partition}
                      AND "Tenant" = {root.Tenant} AND "Reference" = {root.Reference}
                      AND "Fingerprint" = {root.Fingerprint} AND "Creation" = 1)
            """;
        if (db.Database.IsNpgsql())
            sql = System.Runtime.CompilerServices.FormattableStringFactory.Create(sql.Format + " FOR UPDATE", sql.GetArguments());
        return (await db.Database.SqlQuery<ParkedJobCheckpoint>(sql).ToArrayAsync(token)).SingleOrDefault();
    }

    private static Task<int> InsertRecordedTimedResultAsync(KernelDb db, int partition, string actor, Message result, CancellationToken token) =>
        db.Database.IsNpgsql()
            ? db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Messages" ("Id", "InboxScope", "Partition", "Target", "Kind", "Payload", "Sender", "Due",
                    "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                VALUES ({result.Id}, {RootTimedJobScope}, {partition}, {actor}, {Kinds.JobFinished}, {result.Payload},
                    {actor}, 0, false, 0, 0, 0, {result.JobGeneration})
                """, token)
            : db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Messages" ("Id", "InboxScope", "Partition", "Target", "Kind", "Payload", "Sender", "Due",
                    "Seq", "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                SELECT {result.Id}, {RootTimedJobScope}, {partition}, {actor}, {Kinds.JobFinished}, {result.Payload},
                    {actor}, 0, high + 1, 0, 0, 0, 0, {result.JobGeneration}
                FROM (SELECT coalesce(MAX("Seq"), 0) AS high FROM "Messages")
                WHERE high < {long.MaxValue}
                """, token);
}
