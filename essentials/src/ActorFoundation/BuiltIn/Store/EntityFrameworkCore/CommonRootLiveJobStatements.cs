using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The live job statements PostgreSQL and SQLite share. Each engine supplies its row lock and its release of a list of ids.
/// </summary>
internal abstract class CommonRootLiveJobStatements : RootLiveJobStatements
{
    internal override Task<LiveRootJobRow[]> ReadLiveMetadataAsync(KernelDb db, string actor, int partition, long generation,
        CancellationToken token) =>
        db.Database.SqlQueryRaw<LiveRootJobRow>($"""
            SELECT m."Id", m."Kind", m."Seq", m."Due", ({ValidLiveRootJob("m.")} AND {ReferencesLiveJob("m", sameActor: true)}) IS TRUE AS "Valid"
            FROM "Messages" m WHERE m."Partition" = {"{0}"} AND m."Target" = {"{1}"} AND m."JobGeneration" = {"{2}"}
                AND {IsLiveRootJob("m.")}
            LIMIT 3
            /* bounded-live-job-metadata */
            """, partition, actor, generation).ToArrayAsync(token);

    internal override Task<MessageEntity[]> ReadLiveAsync(KernelDb db, string actor, int partition, long generation,
        CancellationToken token) =>
        db.Messages.FromSqlRaw($"""
            SELECT * FROM "Messages" WHERE "Partition" = {"{0}"} AND "Target" = {"{1}"} AND "JobGeneration" = {"{2}"}
                AND {IsLiveRootJob()}
            ORDER BY "Seq", "Id" LIMIT 3 {LockRows}
            """, partition, actor, generation).AsNoTracking().ToArrayAsync(token);

    internal override Task ProtectAsync(KernelDb db, string actor, int partition, string[] ids, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationProtectedTimedJobs" ("Id", "InboxScope", "Actor")
            SELECT "Id", "InboxScope", {actor} FROM "Messages"
            WHERE "Id" IN ({ids[0]}, {ids[^1]}) AND "InboxScope" = {RootTimedJobScope}
                AND "Target" = {actor} AND "Partition" = {partition}
            ON CONFLICT ("Id", "InboxScope") DO NOTHING
            """, token);

    // Verify the stored result identity and kept reason without opening the consumed body.
    internal override Task<string?> ReadConsumedAsync(KernelDb db, string id, string actor, int partition, long generation,
        CancellationToken token) =>
        db.Database.SqlQuery<string>($"""
            SELECT "Id" AS "Value" FROM "Messages"
            WHERE "Id" = {id} AND "Target" = {actor} AND "Partition" = {partition} AND "InboxScope" = {RootTimedJobScope}
                AND "Kind" = {Kinds.JobFinished} AND "JobGeneration" = {generation}
                AND "EventMatch" IS NULL AND "Done" AND "Due" = 0 AND "Start" IS NULL AND "Payload" IS NOT NULL
                AND "Sender" = "Target" AND "ReplyTo" IS NULL AND "KeepUntil" IS NULL
                AND "FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
            """).SingleOrDefaultAsync(token);

    internal override Task<int> ClearConsumedAsync(KernelDb db, string consumedId, string actor, int partition,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "Id" = {consumedId} AND "Target" = {actor} AND "Partition" = {partition}
                AND "InboxScope" = {RootTimedJobScope} AND "EventMatch" IS NULL AND "Done"
                AND "FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
            """, token);

    internal override FormattableString WithParkJobResult(FormattableString update, string consumedId) =>
        FormattableStringFactory.Create(
            update.Format.Replace("/*park-job-result*/", $$""", "FoundationParkJobResult" = {{{update.ArgumentCount}}}""", StringComparison.Ordinal),
            [.. update.GetArguments(), consumedId]);

    internal override FormattableString WithLiveParkJob(FormattableString update, string proof) =>
        FormattableStringFactory.Create(
            update.Format.Replace("/*park-live-job*/", $$""", "FoundationParkLiveJob" = {{{update.ArgumentCount}}}""", StringComparison.Ordinal),
            [.. update.GetArguments(), proof]);

    internal override FormattableString ClearParkJobPins(FormattableString update) =>
        FormattableStringFactory.Create(
            update.Format.Replace("/*park-job-result*/", """, "FoundationParkJobResult" = NULL, "FoundationParkLiveJob" = NULL""",
                StringComparison.Ordinal),
            update.GetArguments());

    internal override FormattableString SelectParkJobPins(FormattableString query, bool recorded) =>
        FormattableStringFactory.Create(query.Format.Replace("/*park-job-result*/",
                recorded ? """i."FoundationParkJobResult" """ : "CAST(NULL AS text)", StringComparison.Ordinal)
            .Replace("/*park-live-job*/", recorded ? """i."FoundationParkLiveJob" """ : "CAST(NULL AS text)",
                StringComparison.Ordinal), query.GetArguments());

    /// <summary>The suffix that holds the read rows until the transaction ends, where the engine locks rows.</summary>
    private protected abstract string LockRows { get; }
}

/// <summary>The PostgreSQL live job statements: the shared text, a row lock and an array release.</summary>
internal sealed class PostgresRootLiveJobStatements : CommonRootLiveJobStatements
{
    internal static readonly PostgresRootLiveJobStatements Instance = new();

    private PostgresRootLiveJobStatements() { }

    private protected override string LockRows => "FOR UPDATE";

    internal override async Task<byte[]> ReadIssuerKeyAsync(KernelDb db, CancellationToken token)
    {
        await RequireStoreVersionsAsync(db, token);
        return await PostgresRootAdmission.ReadRootIssuerKeyAsync(db, token);
    }

    internal override Task<long> ReadIssuanceClockAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<long>($"""SELECT {RootClockMilliseconds} AS "Value" """).SingleAsync(token);

    internal override Task ReleaseAsync(KernelDb db, string actor, string[] ids, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "FoundationProtectedTimedJobs" WHERE "Actor" = {actor} AND "InboxScope" = {RootTimedJobScope} AND "Id" = ANY({ids})
            """, token);
}

/// <summary>The SQLite live job statements: the shared text without a row lock, and a JSON list release.</summary>
internal sealed class SqliteRootLiveJobStatements : CommonRootLiveJobStatements
{
    internal static readonly SqliteRootLiveJobStatements Instance = new();

    private SqliteRootLiveJobStatements() { }

    private protected override string LockRows => "";

    internal override async Task<byte[]> ReadIssuerKeyAsync(KernelDb db, CancellationToken token)
    {
        await RequireSqliteOperationalFormatAsync(db, token);
        return await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token);
    }

    // Timed job issuance is a PostgreSQL qualification profile (StoreFormat.RootTimedJobIssuance); no SQLite profile carries it.
    internal override Task<long> ReadIssuanceClockAsync(KernelDb db, CancellationToken token) =>
        throw new NotSupportedException("Timed job issuance requires PostgreSQL.");

    internal override Task ReleaseAsync(KernelDb db, string actor, string[] ids, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "FoundationProtectedTimedJobs" WHERE "Actor" = {actor} AND "InboxScope" = {RootTimedJobScope}
                AND "Id" IN (SELECT value FROM json_each({Json.Write(ids)}))
            """, token);
}
