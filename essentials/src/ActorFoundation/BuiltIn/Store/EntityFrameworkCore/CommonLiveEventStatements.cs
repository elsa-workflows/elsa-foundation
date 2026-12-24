using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The live event statements PostgreSQL and SQLite share: both run the same text.
/// Each engine supplies how it holds the selected waits, its publish clock and its enqueue.
/// </summary>
internal abstract class CommonLiveEventStatements : LiveEventStatements
{
    /// <summary>The locking clause that holds the selected waits, instances and subscriptions until the transaction ends.</summary>
    private protected abstract string ShareWaits { get; }

    internal override Task<List<WaitTarget>> ReadWaitsAsync(KernelDb db, string tenant, string qualified, CancellationToken token, string? eventId = null)
    {
        // One snapshot selects the committed wait, state and exact generated actor address. The admission transaction
        // retains that selection until it has reserved the operation and enqueued every matching delivery.
        FormattableString query = $"""
            SELECT i."Id" AS "Actor", b."Reference", i."Partition", s."Wait"
            FROM "Subscriptions" s
            JOIN "Instances" i ON i."Id" = s."Instance" AND i."Partition" = s."Partition"
            JOIN "FoundationRootBirths" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference" AND b."Creation" = 1
            WHERE s."Key" = {qualified} AND s."Start" IS NULL AND i."FoundationTenant" = {tenant}
                AND i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired" AND i."FoundationParkAt" IS NULL
                /*exclude-skipped*/
            ORDER BY i."Partition", i."Id", s."Wait" LIMIT {FoundationMetadataLimits.MaxTurnSends + 1}
            /*share-waits*/
            """;
        // Filter while selecting the bounded cohort. Checking a truncated page afterwards could miss another live recipient.
        var format = query.Format.Replace("/*share-waits*/", ShareWaits, StringComparison.Ordinal);
        var arguments = query.GetArguments();
        if (eventId is not null)
        {
            format = format.Replace("/*exclude-skipped*/", """
                AND NOT EXISTS (
                    SELECT 1 FROM "FoundationParkSkippedEvents" skipped
                    WHERE skipped."Reference" = b."Reference" AND skipped."Key" = s."Key"
                        AND skipped."Wait" = s."Wait" AND skipped."Event" = {4})
                """, StringComparison.Ordinal);
            arguments = [.. arguments, FoundationRootCreator.OperationDigest(eventId)];
        }
        query = FormattableStringFactory.Create(format, arguments);
        return db.Database.SqlQuery<WaitTarget>(query).ToListAsync(token);
    }

    internal override Task<List<LiveMatch>> ReadLiveMatchPageAsync(KernelDb db, string tenant, string key, SubscriptionPosition? after, CancellationToken token)
    {
        // The subscription primary key is (Key, Instance, Wait). Use the same key order for the seek and the cursor.
        // PostgreSQL takes the same instance and subscription locks as its atomic live Event admission.
        FormattableString query = $"""
            SELECT s."Instance", s."Wait", b."Reference", s."Partition"
            FROM "Subscriptions" s
            JOIN "Instances" i ON i."Id" = s."Instance" AND i."Partition" = s."Partition"
            JOIN "FoundationRootBirths" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference" AND b."Creation" = 1
            WHERE s."Key" = {key} AND s."Start" IS NULL AND i."FoundationTenant" = {tenant}
                AND i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired" AND i."FoundationParkAt" IS NULL /*event-cursor*/
            ORDER BY s."Instance", s."Wait" LIMIT {InMemoryStore.ParkPageLimit}
            /*lock-waits*/
            """;
        var format = query.Format.Replace("/*lock-waits*/", ShareWaits, StringComparison.Ordinal);
        if (after is { } cursor)
        {
            format = format.Replace("/*event-cursor*/", """AND (s."Instance", s."Wait") > ({4}, {5})""", StringComparison.Ordinal);
            query = FormattableStringFactory.Create(format, [.. query.GetArguments(), cursor.Instance, cursor.Wait]);
        }
        else query = FormattableStringFactory.Create(format, query.GetArguments());
        return db.Database.SqlQuery<LiveMatch>(query).ToListAsync(token);
    }

    internal override Task<SavedWaitReceipt?> ReadWaitReceiptAsync(KernelDb db, string tenant, string operation, CancellationToken token) =>
        db.Database.SqlQuery<SavedWaitReceipt>($"""
            SELECT receipt."Request", receipt."Cohort", receipt."Count"
            FROM "FoundationPreparedWaitReceipts" receipt
            WHERE receipt."Tenant" = {tenant} AND receipt."Operation" = {operation}
            """).SingleOrDefaultAsync(token);

    internal override Task<int> InsertWaitReceiptAsync(KernelDb db, string tenant, string operation, string request, string cohort,
        int count, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationPreparedWaitReceipts" ("Tenant", "Operation", "Request", "Cohort", "Count")
            VALUES ({tenant}, {operation}, {request}, {cohort}, {count})
            """, token);
}

/// <summary>
/// The PostgreSQL live event statements: the shared text, waits held with FOR SHARE, the database clock reread before the
/// receipt, and one enqueue statement for every delivery.
/// </summary>
internal sealed class PostgresLiveEventStatements : CommonLiveEventStatements
{
    internal static readonly PostgresLiveEventStatements Instance = new();

    private PostgresLiveEventStatements() { }

    private protected override string ShareWaits => "FOR SHARE OF i, s";

    private protected override async Task InsertAsync(KernelDb db, List<MessageEntity> messages, long until, CancellationToken token)
    {
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Start", "Payload", "Due", "Seen",
                "Attempts", "Trial", "Done", "KeepUntil", "ReplyTo", "JobGeneration")
            SELECT item.id, {InboxKey.FoundationOccurrenceScope}, item.actor, item.home, {Kinds.Event}, item.header,
                {messages[0].Payload}::text, 0, 0, 0, 0, false, {until}, item.reply, 0
            FROM unnest({messages.Select(m => m.Id).ToArray()}::text[], {messages.Select(m => m.Target).ToArray()}::text[],
                {messages.Select(m => m.Partition).ToArray()}::integer[], {messages.Select(m => m.Start!).ToArray()}::text[],
                {messages.Select(m => m.ReplyTo).ToArray()}::text[])
                WITH ORDINALITY AS item(id, actor, home, header, reply, position) ORDER BY item.position
            """, token);
        if (inserted != messages.Count) throw new StoreFormatException("The live event deliveries did not all reach the inbox.");
    }
}

/// <summary>
/// The SQLite live event statements: the shared text, waits held by the write transaction, the clock its write transaction
/// read, and the SQLite admission enqueue for each delivery.
/// </summary>
internal sealed class SqliteLiveEventStatements : CommonLiveEventStatements
{
    internal static readonly SqliteLiveEventStatements Instance = new();

    private SqliteLiveEventStatements() { }

    private protected override string ShareWaits => "";

    private protected override async Task InsertAsync(KernelDb db, List<MessageEntity> messages, long until, CancellationToken token)
    {
        foreach (var message in messages)
            await SqliteRootAdmission.EnqueueAsync(db, message.Target, message.Partition, message.Id, message.InboxScope,
                message.Kind, message.Start!, message.Payload, null, until, message.ReplyTo, token);
    }
}
