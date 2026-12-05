using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The inline Park statements PostgreSQL and SQLite share. Each engine supplies its clock, its JSON row source, its sequence
/// columns and its private inbox relation.
/// </summary>
internal abstract class CommonInlineParkStatements : InlineParkStatements
{
    internal override Task<int> InsertParkInputsAsync(KernelDb db, string actor, int partition, long at, string inputs,
        Func<FormattableString, FormattableString>? bindSource, CancellationToken token)
    {
        FormattableString insert = $"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/), arrivals AS MATERIALIZED (/*inline-rows*/)
            INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Payload", "Sender",
                "Due", "Done", "Seen", "Attempts", "Trial", "JobGeneration", "FoundationKeptBy"/*seq-column*/)
            SELECT arrivals."Id", {RootSelfScope}, {actor}, {partition}, arrivals."Kind", arrivals."Payload", {actor},
                arrivals."Due", arrivals."Due" <= {at}, 0, 0, 0, 0, CASE WHEN arrivals."Due" <= {at} THEN {(short)ParkKeepReason.Arrived} END/*inline-seq*/
            FROM arrivals CROSS JOIN source WHERE "SourceReady" ORDER BY arrivals."Position"
            """;
        insert = FormattableStringFactory.Create(insert.Format
            .Replace("/*inline-rows*/", InlineRows.Replace("/*rows*/", "{" + insert.ArgumentCount + "}", StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("/*inline-seq*/", InlineSeq, StringComparison.Ordinal)
            .Replace("/*seq-column*/", SeqColumn, StringComparison.Ordinal),
            [.. insert.GetArguments(), inputs]);
        return db.Database.ExecuteSqlInterpolatedAsync(RootPreparedStarts.Bind(db, insert, bindSource), token);
    }

    internal override Task<MessageEntity[]> ReadParkInputsAsync(KernelDb db, string actor, int partition, long at, string[] ids,
        CancellationToken token)
    {
        FormattableString read = $"""
            SELECT * FROM /*inline-park-inputs*/ WHERE "Target" = {actor} AND "Partition" = {partition}
                AND "InboxScope" = {RootSelfScope} AND "EventMatch" IS NULL AND "Trial" = 0
                AND (("Due" <= {at} AND "Done" AND "FoundationKeptBy" = {(short)ParkKeepReason.Arrived}) OR
                    ("Due" > {at} AND NOT "Done" AND "FoundationKeptBy" IS NULL))
            """;
        return db.Messages.FromSqlInterpolated(FormattableStringFactory.Create(
            read.Format.Replace("/*inline-park-inputs*/", PrivateInbox, StringComparison.Ordinal), read.GetArguments()))
            .AsNoTracking().Where(message => ids.Contains(message.Id)).OrderBy(message => message.Seq).ToArrayAsync(token);
    }

    /// <summary>The derived table of the inputs' JSON array at <c>/*rows*/</c>.</summary>
    private protected abstract string InlineRows { get; }

    /// <summary>The <c>"Seq"</c> column, where the engine writes sequences itself.</summary>
    private protected abstract string SeqColumn { get; }

    /// <summary>The sequence of each input after the current maximum, where the engine writes sequences itself.</summary>
    private protected abstract string InlineSeq { get; }

    /// <summary>The relation that holds the root's private self rows.</summary>
    private protected abstract string PrivateInbox { get; }
}

/// <summary>
/// The PostgreSQL inline Park statements: the PostgreSQL clock, <c>jsonb_to_recordset</c>, generated sequences and the private
/// inbox view.
/// </summary>
internal sealed class PostgresInlineParkStatements : CommonInlineParkStatements
{
    internal static readonly PostgresInlineParkStatements Instance = new();

    private PostgresInlineParkStatements() { }

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => RootAdmissionStatements.For(db).ReadClockAsync(db, token);

    private protected override string InlineRows => """
        SELECT * FROM jsonb_to_recordset(/*rows*/::jsonb) AS x("Id" text, "Kind" text, "Payload" text, "Due" bigint, "Position" integer)
        """;

    private protected override string SeqColumn => "";

    private protected override string InlineSeq => "";

    private protected override string PrivateInbox => PostgresPrivateInboxView;
}

/// <summary>
/// The SQLite inline Park statements: the SQLite clock, <c>json_each</c>, explicit sequences and the <c>"Messages"</c> table.
/// </summary>
internal sealed class SqliteInlineParkStatements : CommonInlineParkStatements
{
    internal static readonly SqliteInlineParkStatements Instance = new();

    private SqliteInlineParkStatements() { }

    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => SqliteRootAdmission.ReadClockAsync(db, token);

    private protected override string InlineRows => """
        SELECT json_extract(value, '$.Id') AS "Id", json_extract(value, '$.Kind') AS "Kind",
            json_extract(value, '$.Payload') AS "Payload", json_extract(value, '$.Due') AS "Due", CAST(key AS integer) AS "Position"
        FROM json_each(/*rows*/)
        """;

    private protected override string SeqColumn => """, "Seq" """;

    private protected override string InlineSeq => """, (SELECT coalesce(max("Seq"), 0) + 1 FROM "Messages") + arrivals."Position" """;

    private protected override string PrivateInbox => "\"Messages\"";
}
