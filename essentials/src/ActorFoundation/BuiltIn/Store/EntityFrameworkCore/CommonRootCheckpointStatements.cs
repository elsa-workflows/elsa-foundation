using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;
using Response = Kernel.Foundation.Hosting.PreparedRootResponse;

namespace Kernel.EntityFramework;

/// <summary>
/// The root checkpoint statements PostgreSQL and SQLite share.
/// </summary>
internal abstract class CommonRootCheckpointStatements : RootCheckpointStatements
{
    private protected static FormattableString ReplacePhysicalRootColumns(FormattableString query, string parkAt, string clock) =>
        FormattableStringFactory.Create(
            query.Format.Replace("/*root-wire*/", """i."StateWire" """, StringComparison.Ordinal)
                .Replace("/*root-park-at*/", parkAt, StringComparison.Ordinal)
                .Replace("/*root-read-clock*/", clock, StringComparison.Ordinal),
            query.GetArguments());

    internal override Task<int> InsertTerminalOutputAsync(KernelDb db, EfStore.WorkerRoot root, long revision, TerminalOutput output,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_workflow_output" ("Tenant", "Reference", "Revision", "CapturedAt", "Names", "Output")
            SELECT i."Tenant", i."Reference", i."Revision", i."TerminalAt", {output.Names}, {output.Value}
            FROM "elsa_engine_actor" i
            WHERE i."Id" = {root.Actor} AND i."Partition" = {root.Partition} AND i."Tenant" = {root.Tenant}
                AND i."Reference" = {root.Reference} AND i."Status" = {(int)InstanceStatus.Finished}
                AND i."Revision" = {revision} AND i."TerminalRevision" = {revision} AND NOT i."Retired"
            """, token);

    internal override Task<Contract.ActorTerminalOutput?> ReadTerminalOutputAsync(KernelDb db, string tenant, string reference,
        long endedAt, bool includeValues, CancellationToken token) =>
        db.Database.SqlQuery<Contract.ActorTerminalOutput>($"""
            SELECT output."CapturedAt", output."Names", output."Output" IS NULL AS "Omitted",
                CASE WHEN {includeValues} THEN output."Output" END AS "Values"
            FROM "elsa_engine_workflow_output" output
            WHERE output."Tenant" = {tenant} AND output."Reference" = {reference} AND output."CapturedAt" = {endedAt}
            """).SingleOrDefaultAsync(token);

    internal override Task<bool> HasCheckpointedBirthAsync(KernelDb db, EfStore.WorkerRoot root, long revision, bool retired,
        CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM "elsa_engine_actor" current
                JOIN "elsa_engine_root" birth ON birth."Reference" = current."Reference"
                WHERE birth."Tenant" = {root.Tenant} AND birth."Reference" = {root.Reference} AND
                    birth."Actor" = {root.Actor} AND birth."Partition" = {root.Partition} AND birth."Creation" = 1
                    AND current."Id" = birth."Actor" AND current."Partition" = birth."Partition"
                    AND current."Tenant" = birth."Tenant" AND current."Revision" = {revision} AND current."Retired" = {retired})
            AS "Value"
            """).SingleAsync(token);

    internal override Task<int> InsertRetainedResponseAsync(KernelDb db, string reference, RetainedRootResponse response,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_root_response" ("Reference", "ResponseKey", "CapturedAt", "Present", "Payload")
            VALUES ({reference}, {response.Key}, {response.CapturedAt}, {response.Present}, {response.Payload})
            ON CONFLICT ("Reference") DO NOTHING
            """, token);

    internal override Task<bool> HasRetainedResponseAsync(KernelDb db, string reference, string responseKey, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_root_response" WHERE "Reference" = {reference}
                AND "ResponseKey" = {responseKey}) AS "Value"
            """).SingleAsync(token);

    internal override Task<Response?> ReadRetainedResponseAsync(KernelDb db, string reference, string responseKey,
        CancellationToken token) =>
        db.Database.SqlQuery<Response>($"""
            SELECT "CapturedAt", "Present", "Payload" FROM "elsa_engine_root_response"
            WHERE "Reference" = {reference} AND "ResponseKey" = {responseKey}
            """).SingleOrDefaultAsync(token);
}

/// <summary>
/// PostgreSQL root checkpoint statements: the shared text. A publication page locks its event key and reads the
/// server clock.
/// </summary>
internal sealed partial class PostgresRootCheckpointStatements : CommonRootCheckpointStatements
{
    internal static readonly PostgresRootCheckpointStatements Instance = new();

    private PostgresRootCheckpointStatements() { }

    internal override Task<long> MeasureContentAsync(KernelDb db, int framing, string state, string header, string? jobs,
        CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT {framing}::bigint + octet_length({state}) + octet_length({header}) + coalesce(octet_length({jobs}::text), 0) AS "Value"
            """).SingleAsync(token);

    internal override Task LockPublicationKeysAsync(KernelDb db, string[] keys, CancellationToken token) =>
        RootAdmissionStatements.For(db).LockKeysAsync(db, keys, token);

    internal override Task<long> ReadPublicationClockAsync(KernelDb db, CancellationToken token) =>
        RootAdmissionStatements.For(db).ReadClockAsync(db, token);

    internal override Task<bool> SettleRootInputsAsync(KernelDb db, string reference, CreationAddress actor, IReadOnlyList<InboxKey> expected,
        Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, bool suspended, CancellationToken token, bool includePrivateInputs,
        bool parked) =>
        EfStore.SettlePostgresRootInputsAsync(db, reference, actor, expected, expectedEnvelopes, issue, suspended, token,
            includePrivateInputs, parked);

    internal override FormattableString WithPhysicalRootColumns(KernelDb db, FormattableString query) => ReplacePhysicalRootColumns(query,
        """i."ParkAt" """,
        "floor(extract(epoch from statement_timestamp()) * 1000)::bigint");
}

/// <summary>
/// SQLite root checkpoint statements: the shared text. A publication page runs without a key lock and reads the SQLite millisecond clock.
/// </summary>
internal sealed class SqliteRootCheckpointStatements : CommonRootCheckpointStatements
{
    internal static readonly SqliteRootCheckpointStatements Instance = new();

    private SqliteRootCheckpointStatements() { }

    internal override Task<long> MeasureContentAsync(KernelDb db, int framing, string state, string header, string? jobs,
        CancellationToken token) =>
        throw new NotSupportedException("Measuring root content in the database requires PostgreSQL.");

    internal override Task LockPublicationKeysAsync(KernelDb db, string[] keys, CancellationToken token) => Task.CompletedTask;

    internal override Task<long> ReadPublicationClockAsync(KernelDb db, CancellationToken token) =>
        SqliteRootAdmission.ReadClockAsync(db, token);

    internal override Task<bool> BindFirstRootAsync(KernelDb db, EfStore.FirstRootCheckpoint first, CancellationToken token) =>
        EfStore.BindSqliteFirstRootAsync(db, first, token);

    internal override Task<bool> BindRootTurnAsync(KernelDb db, EfStore.RootTurnCheckpoint turn, CancellationToken token) =>
        EfStore.BindSqliteRootTurnAsync(db, turn, token);

    internal override Task<bool> BindSharedInlineAsync(KernelDb db, EfStore.InlineRootCheckpoint[] cohort, CancellationToken token) =>
        throw new StoreFormatException("The first-turn checkpoint requires a shared PostgreSQL transaction.");
    internal override Task<bool> SettleRootInputsAsync(KernelDb db, string reference, CreationAddress actor, IReadOnlyList<InboxKey> expected,
        Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, bool suspended, CancellationToken token, bool includePrivateInputs,
        bool parked) =>
        EfStore.SettleSqliteRootInputsAsync(db, reference, actor, expected, expectedEnvelopes, suspended, token, parked,
            includePrivateInputs ? issue : null);

    internal override FormattableString WithPhysicalRootColumns(KernelDb db, FormattableString query) =>
        ReplacePhysicalRootColumns(query, """i."ParkAt" """, SqliteCommitDialect.MillisecondClock);
}
