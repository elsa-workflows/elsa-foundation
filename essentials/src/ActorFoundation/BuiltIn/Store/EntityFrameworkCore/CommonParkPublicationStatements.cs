using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The Park publication statements PostgreSQL and SQLite share. Each engine supplies its next sequence.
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

    internal override Task<List<KeptPublication>> ReadKeptAsync(KernelDb db, WorkerRoot root, CancellationToken token) =>
        db.Database.SqlQuery<KeptPublication>($"""
            SELECT "Id", "Target", "Partition", "Seq", "Attempts", "Start", "Payload"
            FROM "Messages" WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" = {RootPublicEventTicket.Scope}
                AND "Kind" = {Kinds.Publish} AND "Done" AND "FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
            LIMIT 2
            """).ToListAsync(token);

    internal override Task<int> RequeueAsync(KernelDb db, KeptPublication row,
        CancellationToken token)
    {
        FormattableString command = $"""
            UPDATE "Messages" SET "Seq" = /*next-sequence*/, "Done" = false, "Seen" = 0, "Trial" = 0, "Attempts" = 0,
                "FoundationKeptBy" = NULL
            WHERE "Id" = {row.Id} AND "InboxScope" = {RootPublicEventTicket.Scope} AND "Target" = {row.Target}
                AND "Partition" = {row.Partition} AND "Seq" = {row.Seq} AND "Kind" = {Kinds.Publish}
                AND "Done" AND "FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(FormattableStringFactory.Create(
            command.Format.Replace("/*next-sequence*/", NextSequence, StringComparison.Ordinal), command.GetArguments()), token);
    }

    /// <summary>The requeued ticket's new sequence.</summary>
    private protected abstract string NextSequence { get; }
}

/// <summary>The PostgreSQL Park publication statements: a generated sequence.</summary>
internal sealed class PostgresParkPublicationStatements : CommonParkPublicationStatements
{
    internal static readonly PostgresParkPublicationStatements Instance = new();

    private PostgresParkPublicationStatements() { }

    private protected override string NextSequence => "DEFAULT";
}

/// <summary>The SQLite Park publication statements: the next sequence after the current maximum.</summary>
internal sealed class SqliteParkPublicationStatements : CommonParkPublicationStatements
{
    internal static readonly SqliteParkPublicationStatements Instance = new();

    private SqliteParkPublicationStatements() { }

    private protected override string NextSequence => """(SELECT max("Seq") + 1 FROM "Messages")""";
}
