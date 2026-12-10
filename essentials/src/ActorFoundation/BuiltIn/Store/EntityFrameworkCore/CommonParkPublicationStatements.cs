using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The Park publication statements PostgreSQL and SQLite share. Each engine supplies its source pin and its next sequence.
/// </summary>
internal abstract class CommonParkPublicationStatements : ParkPublicationStatements
{
    internal override Task<int> KeepAsync(KernelDb db, WorkerRoot root, string id, long sequence, int attempts,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Messages" SET "Done" = true, "Trial" = 0, "FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
            WHERE "Id" = {id} AND "InboxScope" = {RootPublicEventTicket.Scope} AND "Kind" = {Kinds.Publish}
                AND "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "Seq" = {sequence} AND "Attempts" = {attempts}
                AND "EventMatch" IS NULL AND NOT "Done" AND "FoundationKeptBy" IS NULL
            """, token);

    internal override Task<List<KeptPublication>> ReadKeptAsync(KernelDb db, WorkerRoot root,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<KeptPublication>(RootPublicEventStarts.Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), kept AS MATERIALIZED (
                SELECT "Id", "Target", "Partition", "Seq", "Attempts", "Start", "Payload"
                FROM "Messages" WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" = {RootPublicEventTicket.Scope}
                    AND "Kind" = {Kinds.Publish} AND "Done" AND "FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
                    AND (SELECT "SourceReady" FROM source)
                LIMIT 2
            )
            SELECT source."SourceReady", kept.* FROM source LEFT JOIN kept ON true
            """, bind)).ToListAsync(token);

    internal override Task<int> RequeueAsync(KernelDb db, KeptPublication row, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        FormattableString command = $"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            UPDATE "Messages" SET "Seq" = /*next-sequence*/, "Done" = false, "Seen" = 0, "Trial" = 0, "Attempts" = 0,
                "FoundationKeptBy" = NULL
            WHERE "Id" = {row.Id} AND "InboxScope" = {RootPublicEventTicket.Scope} AND "Target" = {row.Target}
                AND "Partition" = {row.Partition} AND "Seq" = {row.Seq} AND "Kind" = {Kinds.Publish}
                AND "Done" AND "FoundationKeptBy" = {(short)ParkKeepReason.Consumed} AND (SELECT "SourceReady" FROM source)
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(RootPublicEventStarts.Bind(FormattableStringFactory.Create(
            command.Format.Replace("/*next-sequence*/", NextSequence, StringComparison.Ordinal), command.GetArguments()), bind), token);
    }

    /// <summary>The requeued ticket's new sequence.</summary>
    private protected abstract string NextSequence { get; }
}

/// <summary>The PostgreSQL Park publication statements: the pinned authored event source and a generated sequence.</summary>
internal sealed class PostgresParkPublicationStatements : CommonParkPublicationStatements
{
    internal static readonly PostgresParkPublicationStatements Instance = new();

    private PostgresParkPublicationStatements() { }

    internal override async Task<Func<FormattableString, FormattableString>?> PinSourceAsync(KernelDb db, CancellationToken token) =>
        await PostgresRootAdmission.PinAuthoredEventSourceAsync(db, db.RootCommitMarker, token);

    private protected override string NextSequence => "DEFAULT";
}

/// <summary>The SQLite Park publication statements: no source pin and the next sequence after the current maximum.</summary>
internal sealed class SqliteParkPublicationStatements : CommonParkPublicationStatements
{
    internal static readonly SqliteParkPublicationStatements Instance = new();

    private SqliteParkPublicationStatements() { }

    internal override Task<Func<FormattableString, FormattableString>?> PinSourceAsync(KernelDb db, CancellationToken token) =>
        Task.FromResult<Func<FormattableString, FormattableString>?>(null);

    private protected override string NextSequence => """(SELECT max("Seq") + 1 FROM "Messages")""";
}
