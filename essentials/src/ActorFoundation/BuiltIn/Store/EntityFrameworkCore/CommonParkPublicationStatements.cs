using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The Park publication statements PostgreSQL and SQLite share. Each engine supplies its next sequence.
/// </summary>
internal abstract class CommonParkPublicationStatements : ParkPublicationStatements
{
    internal override Task<List<KeptPublication>> ReadKeptAsync(KernelDb db, WorkerRoot root, CancellationToken token) =>
        db.Database.SqlQuery<KeptPublication>($"""
            SELECT "Id", "Target", "Partition", "Seq", "Attempts", "Start", "Payload"
            FROM "elsa_engine_message" WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" = {RootPublicEventTicket.Scope}
                AND "Kind" = {Kinds.Publish} AND "Done" AND "KeptBy" = {(short)ParkKeepReason.Consumed}
            LIMIT 2
            """).ToListAsync(token);

    internal override Task<int> RequeueAsync(KernelDb db, KeptPublication row,
        CancellationToken token)
    {
        FormattableString command = $"""
            UPDATE "elsa_engine_message" SET "Seq" = /*next-sequence*/, "Done" = false, "Seen" = 0, "Trial" = 0, "Attempts" = 0,
                "KeptBy" = NULL
            WHERE "Id" = {row.Id} AND "InboxScope" = {RootPublicEventTicket.Scope} AND "Target" = {row.Target}
                AND "Partition" = {row.Partition} AND "Seq" = {row.Seq} AND "Kind" = {Kinds.Publish}
                AND "Done" AND "KeptBy" = {(short)ParkKeepReason.Consumed}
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

    private protected override string NextSequence => """(SELECT max("Seq") + 1 FROM "elsa_engine_message")""";
}
