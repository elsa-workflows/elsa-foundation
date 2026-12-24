using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootPublicEventStarts;

namespace Kernel.EntityFramework;

/// <summary>
/// The public Event dispatch statements PostgreSQL and SQLite share: both run the same text, bound to their own source by
/// the caller. Each engine supplies its clock, how it enqueues a ticket, and the sequence a ticket takes when it moves to the
/// back of the inbox.
/// </summary>
internal abstract class CommonEventDispatchStatements : EventDispatchStatements
{
    /// <summary>The sequence expression that moves a ticket behind every message in the inbox.</summary>
    private protected abstract string NextSequence { get; }

    internal override Task<int> DeadLetterDispatchAsync(KernelDb db, RootPublicEventTicket ticket,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            UPDATE "FoundationPublicEventDispatch" SET "Status" = {(int)Contract.PublicationStatus.DeadLettered}
            WHERE "Occurrence" = {ticket.Occurrence} AND "Ticket" = {ticket.Id} AND "Target" = {ticket.Target.Id} AND "Partition" = {ticket.Target.Partition}
                AND "Status" = {(int)Contract.PublicationStatus.Pending} AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<int> DeadLetterTicketAsync(KernelDb db, RootPublicEventTicket ticket, InstanceRef publisher, string header,
        long until, long sequence, int attempts, bool fromPark, Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            UPDATE "Messages" SET "Target" = {publisher.Id}, "Start" = {header},
                "Done" = true, "Trial" = 0, "FoundationKeptBy" = NULL, "KeepUntil" = {until}
            WHERE "Id" = {ticket.Id} AND "InboxScope" = {RootPublicEventTicket.Scope} AND "Kind" = {Kinds.Publish} AND "Target" = {ticket.Target.Id}
                AND "Partition" = {ticket.Target.Partition} AND "Seq" = {sequence} AND "Attempts" = {attempts}
                AND "EventMatch" IS NULL AND "Done" = {fromPark} AND (SELECT "SourceReady" FROM source)
                AND "FoundationKeptBy" IS NOT DISTINCT FROM CAST({(fromPark ? (short?)ParkKeepReason.Consumed : null)} AS SMALLINT)
            """, bind), token);

    internal override Task<int> ChangeTicketAsync(KernelDb db, RootPublicEventTicket ticket, long sequence, int attempts, long? epoch,
        RootPublicEventTicket.Change mutation, string? header, long keepUntil, Func<FormattableString, FormattableString>? bind,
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
            WITH source AS MATERIALIZED (/*public-event-start-source*/), requested AS (SELECT CAST({epoch} AS BIGINT) AS "Epoch",
                CAST({header} AS TEXT) AS "Header",
                CAST({keepUntil} AS BIGINT) AS "KeepUntil")
            UPDATE "Messages" SET /*assign*/
            WHERE "Id" = {ticket.Id} AND "InboxScope" = {RootPublicEventTicket.Scope} AND "Target" = {ticket.Target.Id}
                AND "Partition" = {ticket.Target.Partition} AND "Seq" = {sequence} AND "Attempts" = {attempts}
                AND "Kind" = {Kinds.Publish} AND NOT "Done" /*trial*/ AND (SELECT "SourceReady" FROM source)
            """;
        var format = query.Format.Replace("/*assign*/", assignments, StringComparison.Ordinal)
            .Replace("/*trial*/", trial, StringComparison.Ordinal);
        return db.Database.ExecuteSqlInterpolatedAsync(Bind(FormattableStringFactory.Create(format, query.GetArguments()), bind), token);
    }

    internal override Task<int> InsertDispatchAsync(KernelDb db, string occurrence, string ticket, string target, int partition,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventDispatch" ("Occurrence", "Ticket", "Target", "Partition", "Status", "LiveComplete", "StartsComplete")
            SELECT {occurrence}, {ticket}, {target}, {partition}, {(int)Contract.PublicationStatus.Pending}, false, false
            FROM source WHERE "SourceReady"
            """, bind), token);

    internal override Task<WorkRow> ReadDispatchAsync(KernelDb db, string occurrence, string ticket, string target, int partition,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<WorkRow>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), pending AS MATERIALIZED (
                SELECT p."Tenant", p."Key", p."EventId", p."Payload", p."PayloadEscaped", p."KeepUntil",
                    d."LiveThroughInstance", d."LiveThroughWait", d."LiveComplete", d."StartThrough", d."StartsComplete"
                FROM "FoundationPublicEventDispatch" d JOIN "FoundationPublicEventPublications" p ON p."Occurrence" = d."Occurrence"
                WHERE d."Occurrence" = {occurrence} AND d."Ticket" = {ticket} AND d."Target" = {target}
                    AND d."Partition" = {partition} AND d."Status" = {(int)Contract.PublicationStatus.Pending}
                    AND (SELECT "SourceReady" FROM source)
            )
            SELECT source."SourceReady", pending.* FROM source LEFT JOIN pending ON true
            """, bind)).SingleAsync(token);

    internal override Task<int> AdvanceDispatchAsync(KernelDb db, string occurrence, RootPublicEventDispatch.Cursor before,
        RootPublicEventDispatch.Cursor next, int status, Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            UPDATE "FoundationPublicEventDispatch"
            SET "LiveThroughInstance" = CAST({next.LiveThrough?.Instance} AS TEXT), "LiveThroughWait" = CAST({next.LiveThrough?.Wait} AS TEXT),
                "LiveComplete" = {next.LiveComplete}, "StartThrough" = CAST({next.StartThrough} AS TEXT), "StartsComplete" = {next.StartsComplete},
                "Status" = {status}
            WHERE "Occurrence" = {occurrence} AND "Status" = {(int)Contract.PublicationStatus.Pending}
                AND "LiveThroughInstance" IS NOT DISTINCT FROM CAST({before.LiveThrough?.Instance} AS TEXT)
                AND "LiveThroughWait" IS NOT DISTINCT FROM CAST({before.LiveThrough?.Wait} AS TEXT)
                AND "LiveComplete" = {before.LiveComplete} AND "StartThrough" IS NOT DISTINCT FROM CAST({before.StartThrough} AS TEXT)
                AND "StartsComplete" = {before.StartsComplete}
                AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<int> InsertHostAsync(KernelDb db, RootPublicEventHost host, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationPublicEventHost" ("Singleton", "ActorType", "ProtectsStarts")
            VALUES (true, {host.ActorType}, {host.ProtectsStarts})
            """, token);

    internal override Task<BoundHost> ReadHostAsync(KernelDb db, Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<BoundHost>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            SELECT source."SourceReady", host."ActorType", host."ProtectsStarts"
            FROM source LEFT JOIN "FoundationPublicEventHost" host ON source."SourceReady" AND host."Singleton" = true
            """, bind)).SingleAsync(token);
}

/// <summary>
/// The PostgreSQL public Event dispatch statements: the shared text, the database clock, one source-checked insert per
/// ticket, and the identity default as the next sequence.
/// </summary>
internal sealed class PostgresEventDispatchStatements : CommonEventDispatchStatements
{
    internal static readonly PostgresEventDispatchStatements Instance = new();

    private PostgresEventDispatchStatements() { }

    private protected override string NextSequence => "DEFAULT";

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => RootAdmissionStatements.For(db).ReadClockAsync(db, token);

    internal override Task<int> EnqueueTicketAsync(KernelDb db, RootPublicEventTicket ticket, string header,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Start", "Payload", "Due",
                "Seen", "Attempts", "Trial", "Done", "KeepUntil", "JobGeneration")
            SELECT {ticket.Id}, {RootPublicEventTicket.Scope}, {ticket.Target.Id}, {ticket.Target.Partition}, {Kinds.Publish}, {header}, CAST({ticket.Payload.Text} AS TEXT), 0,
                0, 0, 0, false, CAST({ticket.ReceiptUntil} AS BIGINT), 0
            FROM source WHERE "SourceReady"
            """, bind), token);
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
    private protected override string NextSequence => """(SELECT max("Seq") + 1 FROM "Messages")""";

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => SqliteRootAdmission.ReadClockAsync(db, token);

    internal override async Task<int> EnqueueTicketAsync(KernelDb db, RootPublicEventTicket ticket, string header,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        await SqliteRootAdmission.EnqueueAsync(db, ticket.Target.Id, ticket.Target.Partition, ticket.Id, RootPublicEventTicket.Scope,
            Kinds.Publish, header, ticket.Payload.Text, due: null, ticket.ReceiptUntil, replyTo: null, token);
        return 1;
    }
}
