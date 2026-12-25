using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootPublicEventStarts;

namespace Kernel.EntityFramework;

/// <summary>
/// The public Event dispatch statements PostgreSQL and SQLite share: both run the same text. Each engine supplies its clock, how it enqueues a ticket, and the sequence a ticket takes when it moves to the
/// back of the inbox.
/// </summary>
internal abstract class CommonEventDispatchStatements : EventDispatchStatements
{
    /// <summary>The sequence expression that moves a ticket behind every message in the inbox.</summary>
    private protected abstract string NextSequence { get; }

    internal override Task<int> DeadLetterDispatchAsync(KernelDb db, RootPublicEventTicket ticket, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_event_dispatch" SET "Status" = {(int)Contract.PublicationStatus.DeadLettered}
            WHERE "Occurrence" = {ticket.Occurrence} AND "Ticket" = {ticket.Id} AND "Target" = {ticket.Target.Id} AND "Partition" = {ticket.Target.Partition}
                AND "Status" = {(int)Contract.PublicationStatus.Pending}
            """, token);

    internal override Task<int> DeadLetterTicketAsync(KernelDb db, RootPublicEventTicket ticket, InstanceRef publisher, string header,
        long until, long sequence, int attempts, bool fromPark, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_message" SET "Target" = {publisher.Id}, "Start" = {header},
                "Done" = true, "Trial" = 0, "KeptBy" = NULL, "KeepUntil" = {until}
            WHERE "Id" = {ticket.Id} AND "InboxScope" = {RootPublicEventTicket.Scope} AND "Kind" = {Kinds.Publish} AND "Target" = {ticket.Target.Id}
                AND "Partition" = {ticket.Target.Partition} AND "Seq" = {sequence} AND "Attempts" = {attempts}
                AND "EventMatch" IS NULL AND "Done" = {fromPark}
                AND "KeptBy" IS NOT DISTINCT FROM CAST({(fromPark ? (short?)ParkKeepReason.Consumed : null)} AS SMALLINT)
            """, token);

    internal override Task<int> ChangeTicketAsync(KernelDb db, RootPublicEventTicket ticket, long sequence, int attempts, long? epoch,
        RootPublicEventTicket.Change mutation, string? header, long keepUntil,
        CancellationToken token)
    {
        const string observedEpoch = """(SELECT "Epoch" FROM requested)""";
        var nextSequence = NextSequence;
        var assignments = mutation switch
        {
            RootPublicEventTicket.Change.Reserve => $""" "Seen" = {observedEpoch}, "Trial" = {observedEpoch}""",
            RootPublicEventTicket.Change.RecordFailure => """ "Trial" = 0, "Attempts" = "Attempts" + 1""",
            RootPublicEventTicket.Change.Materialize => $""" "Seq" = {nextSequence}, "Seen" = 0, "Trial" = 0, "Attempts" = 0, "Payload" = NULL, "Start" = (SELECT "Header" FROM requested)""",
            RootPublicEventTicket.Change.Advance => $""" "Seq" = {nextSequence}, "Seen" = 0, "Trial" = 0, "Attempts" = 0""",
            RootPublicEventTicket.Change.Settle => """ "Done" = true, "Trial" = 0, "KeepUntil" = coalesce("KeepUntil", (SELECT "KeepUntil" FROM requested)), "Payload" = NULL, "Start" = NULL""",
            _ => throw new ArgumentOutOfRangeException(nameof(mutation))
        };
        var trial = mutation == RootPublicEventTicket.Change.Reserve ? $"""AND "Trial" <> {observedEpoch}""" :
            epoch is null && mutation == RootPublicEventTicket.Change.Settle ? "" : $"""AND "Trial" = {observedEpoch}""";
        FormattableString query = $"""
            WITH requested AS (SELECT CAST({epoch} AS BIGINT) AS "Epoch",
                CAST({header} AS TEXT) AS "Header",
                CAST({keepUntil} AS BIGINT) AS "KeepUntil")
            UPDATE "elsa_engine_message" SET /*assign*/
            WHERE "Id" = {ticket.Id} AND "InboxScope" = {RootPublicEventTicket.Scope} AND "Target" = {ticket.Target.Id}
                AND "Partition" = {ticket.Target.Partition} AND "Seq" = {sequence} AND "Attempts" = {attempts}
                AND "Kind" = {Kinds.Publish} AND NOT "Done" /*trial*/
            """;
        var format = query.Format.Replace("/*assign*/", assignments, StringComparison.Ordinal)
            .Replace("/*trial*/", trial, StringComparison.Ordinal);
        return db.Database.ExecuteSqlInterpolatedAsync(FormattableStringFactory.Create(format, query.GetArguments()), token);
    }

    internal override Task<int> InsertDispatchAsync(KernelDb db, string occurrence, string ticket, string target, int partition, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_dispatch" ("Occurrence", "Ticket", "Target", "Partition", "Status", "LiveComplete", "StartsComplete")
            VALUES ({occurrence}, {ticket}, {target}, {partition}, {(int)Contract.PublicationStatus.Pending}, false, false)
            """, token);

    internal override Task<WorkRow?> ReadDispatchAsync(KernelDb db, string occurrence, string ticket, string target, int partition, CancellationToken token) =>
        db.Database.SqlQuery<WorkRow>($"""
            SELECT p."Tenant", p."Key", p."EventId", p."Payload", p."PayloadEscaped", p."KeepUntil",
                d."LiveThroughActor", d."LiveThroughWait", d."LiveComplete", d."StartThrough", d."StartsComplete"
            FROM "elsa_engine_event_dispatch" d JOIN "elsa_engine_event_publication" p ON p."Occurrence" = d."Occurrence"
            WHERE d."Occurrence" = {occurrence} AND d."Ticket" = {ticket} AND d."Target" = {target}
                AND d."Partition" = {partition} AND d."Status" = {(int)Contract.PublicationStatus.Pending}
            """).SingleOrDefaultAsync(token);

    internal override Task<int> AdvanceDispatchAsync(KernelDb db, string occurrence, RootPublicEventDispatch.Cursor before,
        RootPublicEventDispatch.Cursor next, int status, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_event_dispatch"
            SET "LiveThroughActor" = CAST({next.LiveThrough?.Instance} AS TEXT), "LiveThroughWait" = CAST({next.LiveThrough?.Wait} AS TEXT),
                "LiveComplete" = {next.LiveComplete}, "StartThrough" = CAST({next.StartThrough} AS TEXT), "StartsComplete" = {next.StartsComplete},
                "Status" = {status}
            WHERE "Occurrence" = {occurrence} AND "Status" = {(int)Contract.PublicationStatus.Pending}
                AND "LiveThroughActor" IS NOT DISTINCT FROM CAST({before.LiveThrough?.Instance} AS TEXT)
                AND "LiveThroughWait" IS NOT DISTINCT FROM CAST({before.LiveThrough?.Wait} AS TEXT)
                AND "LiveComplete" = {before.LiveComplete} AND "StartThrough" IS NOT DISTINCT FROM CAST({before.StartThrough} AS TEXT)
                AND "StartsComplete" = {before.StartsComplete}
            """, token);

    internal override Task<int> InsertHostAsync(KernelDb db, RootPublicEventHost host, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_public_event_host" ("Singleton", "ActorType", "ProtectsStarts")
            VALUES (true, {host.ActorType}, {host.ProtectsStarts})
            """, token);

    internal override Task<RootPublicEventHost?> ReadHostAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQuery<RootPublicEventHost>($"""
            SELECT host."ActorType", host."ProtectsStarts"
            FROM "elsa_engine_public_event_host" host
            WHERE host."Singleton" = true
            """).SingleOrDefaultAsync(token);
}

/// <summary>
/// The PostgreSQL public Event dispatch statements: the shared text, the database clock, one insert per
/// ticket, and the identity default as the next sequence.
/// </summary>
internal sealed class PostgresEventDispatchStatements : CommonEventDispatchStatements
{
    internal static readonly PostgresEventDispatchStatements Instance = new();

    private PostgresEventDispatchStatements() { }

    private protected override string NextSequence => "DEFAULT";

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => RootAdmissionStatements.For(db).ReadClockAsync(db, token);

    internal override Task<int> EnqueueTicketAsync(KernelDb db, RootPublicEventTicket ticket, string header, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_message" ("Id", "InboxScope", "Target", "Partition", "Kind", "Start", "Payload", "Due",
                "Seen", "Attempts", "Trial", "Done", "KeepUntil", "JobGeneration")
            VALUES ({ticket.Id}, {RootPublicEventTicket.Scope}, {ticket.Target.Id}, {ticket.Target.Partition}, {Kinds.Publish}, {header}, CAST({ticket.Payload.Text} AS TEXT), 0,
                0, 0, 0, false, CAST({ticket.ReceiptUntil} AS BIGINT), 0)
            """, token);
}

/// <summary>
/// The SQLite public Event dispatch statements: the shared text, the clock of the write transaction, the SQLite admission
/// enqueue, and one past the inbox's highest sequence as the next sequence.
/// </summary>
internal sealed class SqliteEventDispatchStatements : CommonEventDispatchStatements
{
    internal static readonly SqliteEventDispatchStatements Instance = new();

    private SqliteEventDispatchStatements() { }

    // SQLite computes the next sequence while the current ticket is still present, even if it is the last row.
    private protected override string NextSequence => """(SELECT max("Seq") + 1 FROM "elsa_engine_message")""";

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => SqliteRootAdmission.ReadClockAsync(db, token);

    internal override async Task<int> EnqueueTicketAsync(KernelDb db, RootPublicEventTicket ticket, string header, CancellationToken token)
    {
        await SqliteRootAdmission.EnqueueAsync(db, ticket.Target.Id, ticket.Target.Partition, ticket.Id, RootPublicEventTicket.Scope,
            Kinds.Publish, header, ticket.Payload.Text, due: null, ticket.ReceiptUntil, replyTo: null, token);
        return 1;
    }
}
