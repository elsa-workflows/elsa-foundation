using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;
using Response = Kernel.Foundation.Hosting.PreparedRootResponse;

namespace Kernel.EntityFramework;

/// <summary>
/// The root checkpoint statements PostgreSQL and SQLite share. PostgreSQL also checks the relations' physical schema at run time.
/// </summary>
internal abstract class CommonRootCheckpointStatements : RootCheckpointStatements
{
    private protected static FormattableString ReplaceFirstRootKeys(FormattableString query, string actorAddress, string tenant,
        string reference) =>
        FormattableStringFactory.Create(query.Format
            .Replace("/*root-actor-address*/", actorAddress, StringComparison.Ordinal)
            .Replace("/*root-tenant*/", tenant, StringComparison.Ordinal)
            .Replace("/*root-reference*/", reference, StringComparison.Ordinal),
            query.GetArguments());

    private protected static FormattableString ReplacePhysicalRootColumns(KernelDb db, FormattableString query, string parkAt, string clock) =>
        FormattableStringFactory.Create(
            query.Format.Replace("/*root-wire*/", db.UsesRootStableBody ? """i."FoundationStateWire" """ : "NULL::bytea", StringComparison.Ordinal)
                .Replace("/*root-park-at*/", parkAt, StringComparison.Ordinal)
                .Replace("/*root-read-clock*/", clock, StringComparison.Ordinal),
            query.GetArguments());

    internal override Task<int> InsertTerminalOutputAsync(KernelDb db, EfStore.WorkerRoot root, long revision, TerminalOutput output,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationWorkflowTerminalOutputs" ("Tenant", "Reference", "Revision", "CapturedAt", "Names", "Output")
            SELECT history."Tenant", history."Reference", history."Revision", history."UpdatedAt", {output.Names}, {output.Value}
            FROM "FoundationWorkflowHistory" history
            JOIN "Instances" i ON i."FoundationTenant" = history."Tenant" AND i."FoundationReference" = history."Reference"
            WHERE history."Tenant" = {root.Tenant} AND history."Reference" = {root.Reference} AND history."Revision" = {revision}
                AND i."Id" = {root.Actor} AND i."Partition" = {root.Partition} AND i."Status" = {(int)InstanceStatus.Finished}
                AND i."Revision" = {revision} AND i."FoundationTerminalRevision" = {revision} AND NOT i."Retired"
                AND i."FoundationTerminalAt" = history."UpdatedAt"
            """, token);

    internal override Task<Contract.ActorTerminalOutput?> ReadTerminalOutputAsync(KernelDb db, string tenant, string reference,
        long endedAt, bool includeValues, CancellationToken token) =>
        db.Database.SqlQuery<Contract.ActorTerminalOutput>($"""
            SELECT output."CapturedAt", output."Names", output."Output" IS NULL AS "Omitted",
                CASE WHEN {includeValues} THEN output."Output" END AS "Values"
            FROM "FoundationWorkflowTerminalOutputs" output
            JOIN "FoundationWorkflowHistory" history USING ("Tenant", "Reference")
            WHERE output."Tenant" = {tenant} AND output."Reference" = {reference} AND output."CapturedAt" = {endedAt}
                AND history."Revision" = output."Revision" AND history."UpdatedAt" = output."CapturedAt"
            """).SingleOrDefaultAsync(token);

    internal override Task<bool> HasCheckpointedBirthAsync(KernelDb db, EfStore.WorkerRoot root, long revision, bool retired,
        CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM "Instances" current
                JOIN "FoundationRootBirths" birth ON birth."Reference" = current."FoundationReference"
                WHERE birth."Tenant" = {root.Tenant} AND birth."Reference" = {root.Reference} AND
                    birth."Actor" = {root.Actor} AND birth."Partition" = {root.Partition} AND birth."Creation" = 1
                    AND current."Id" = birth."Actor" AND current."Partition" = birth."Partition"
                    AND current."FoundationTenant" = birth."Tenant" AND current."Revision" = {revision} AND current."Retired" = {retired})
            AS "Value"
            """).SingleAsync(token);

    internal override Task<int> InsertRetainedResponseAsync(KernelDb db, string reference, RetainedRootResponse response,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationRootResponses" ("Reference", "ResponseKey", "CapturedAt", "Present", "Payload")
            VALUES ({reference}, {response.Key}, {response.CapturedAt}, {response.Present}, {response.Payload})
            ON CONFLICT ("Reference") DO NOTHING
            """, token);

    internal override Task<bool> HasRetainedResponseAsync(KernelDb db, string reference, string responseKey, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "FoundationRootResponses" WHERE "Reference" = {reference}
                AND "ResponseKey" = {responseKey}) AS "Value"
            """).SingleAsync(token);

    internal override Task<Response?> ReadRetainedResponseAsync(KernelDb db, string reference, string responseKey,
        CancellationToken token) =>
        db.Database.SqlQuery<Response>($"""
            SELECT "CapturedAt", "Present", "Payload" FROM "FoundationRootResponses"
            WHERE "Reference" = {reference} AND "ResponseKey" = {responseKey}
            """).SingleOrDefaultAsync(token);
}

/// <summary>
/// PostgreSQL root checkpoint statements: the shared text, with the run-time physical schema checks. A publication page pins the
/// authored event source, locks its event key and reads the server clock.
/// </summary>
internal sealed partial class PostgresRootCheckpointStatements : CommonRootCheckpointStatements
{
    internal static readonly PostgresRootCheckpointStatements Instance = new();

    private PostgresRootCheckpointStatements() { }

    internal override async Task RequireTerminalOutputsAsync(KernelDb db, CancellationToken token)
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                LOCK TABLE "FoundationWorkflowHistory", "FoundationWorkflowTerminalOutputs" IN ACCESS SHARE MODE
                """, token);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.WrongObjectType)
        {
            throw new StoreFormatException("The workflow terminal output history is missing from the installed root schema.", error);
        }
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT (SELECT count(*) = 2 FROM pg_catalog.pg_class source
                WHERE source.oid IN (to_regclass('"FoundationWorkflowHistory"'), to_regclass('"FoundationWorkflowTerminalOutputs"'))
                    AND source.relkind = 'r' AND source.relnamespace =
                        (SELECT relnamespace FROM pg_catalog.pg_class WHERE oid = to_regclass('"Instances"')))
                AND EXISTS (SELECT 1 FROM pg_catalog.pg_constraint key
                    WHERE key.contype = 'f' AND key.confdeltype = 'c' AND key.convalidated
                        AND key.conrelid = to_regclass('"FoundationWorkflowTerminalOutputs"')
                        AND key.confrelid = to_regclass('"FoundationWorkflowHistory"')
                        AND key.conkey = ARRAY[1, 2]::smallint[] AND key.confkey = ARRAY[1, 2]::smallint[]) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The workflow terminal output history is incomplete in the installed root schema.");
    }

    internal override Task RequireRetainedResponsesAsync(KernelDb db, CancellationToken token) =>
        EfStore.RequirePostgresRetainedRootResponsesAsync(db, token);

    internal override async Task RequireValuesAsync(KernelDb db, CancellationToken token)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('"FoundationRootValues"') IS NOT NULL AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The generated-root value table is missing.");
    }

    internal override Task<long> MeasureContentAsync(KernelDb db, int framing, string state, string header, string? jobs,
        CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT {framing}::bigint + octet_length({state}) + octet_length({header}) + coalesce(octet_length({jobs}::text), 0) AS "Value"
            """).SingleAsync(token);

    internal override async Task<Func<FormattableString, FormattableString>?> PinPublicationSourceAsync(KernelDb db, uint? marker,
        CancellationToken token) => await PostgresRootAdmission.PinAuthoredEventSourceAsync(db, marker, token);

    internal override Task LockPublicationKeysAsync(KernelDb db, string[] keys, CancellationToken token) =>
        RootAdmissionStatements.For(db).LockKeysAsync(db, keys, token);

    internal override Task<long> ReadPublicationClockAsync(KernelDb db, CancellationToken token) =>
        RootAdmissionStatements.For(db).ReadClockAsync(db, token);

    internal override async Task<EfStore.InlineRootSource> PinInlineSourceAsync(KernelDb db, CancellationToken token)
    {
        var (key, physical, bind) = await PostgresRootAdmissionStatements.PinInlineRootPreparationAsync(db, token);
        return new(key, physical, bind);
    }
    internal override Task<bool> SettleRootInputsAsync(KernelDb db, string reference, CreationAddress actor, IReadOnlyList<InboxKey> expected,
        Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, bool suspended, CancellationToken token, bool includePrivateInputs,
        bool parked, long? retentionMarker) =>
        EfStore.SettlePostgresRootInputsAsync(db, reference, actor, expected, expectedEnvelopes, issue, suspended, token,
            includePrivateInputs, parked, retentionMarker);

    // PostgreSQL can seek the birth by its logical key and the checkpoint by its primary key.
    // Keep the ordinal comparison as well, since the primary-key collation need not be ordinal.
    internal override FormattableString BindFirstRootImage(FormattableString query) => ReplaceFirstRootKeys(query,
        """i."Id" = b."Actor" COLLATE pg_catalog."default" AND i."Id" COLLATE pg_catalog."C" = b."Actor" """,
        """b."Tenant" """, """b."Reference" """);

    internal override FormattableString WithPhysicalRootColumns(KernelDb db, FormattableString query) => ReplacePhysicalRootColumns(db, query,
        db.UsesRootParkOpening && db.UsesRootTimedJobSettlement ? """i."FoundationParkAt" """ : "NULL::bigint",
        "floor(extract(epoch from statement_timestamp()) * 1000)::bigint");
}

/// <summary>
/// SQLite root checkpoint statements: the shared text. The SQLite store checks its schema when it opens. A publication page runs
/// without a source pin or key lock and reads the SQLite millisecond clock.
/// </summary>
internal sealed class SqliteRootCheckpointStatements : CommonRootCheckpointStatements
{
    internal static readonly SqliteRootCheckpointStatements Instance = new();

    private SqliteRootCheckpointStatements() { }

    internal override Task RequireTerminalOutputsAsync(KernelDb db, CancellationToken token) => Task.CompletedTask;

    internal override Task RequireRetainedResponsesAsync(KernelDb db, CancellationToken token) => Task.CompletedTask;

    internal override Task RequireValuesAsync(KernelDb db, CancellationToken token) =>
        throw new NotSupportedException("The generated-root value check requires PostgreSQL.");

    internal override Task<long> MeasureContentAsync(KernelDb db, int framing, string state, string header, string? jobs,
        CancellationToken token) =>
        throw new NotSupportedException("Measuring root content in the database requires PostgreSQL.");

    internal override Task<Func<FormattableString, FormattableString>?> PinPublicationSourceAsync(KernelDb db, uint? marker,
        CancellationToken token) => Task.FromResult<Func<FormattableString, FormattableString>?>(null);

    internal override Task LockPublicationKeysAsync(KernelDb db, string[] keys, CancellationToken token) => Task.CompletedTask;

    internal override Task<long> ReadPublicationClockAsync(KernelDb db, CancellationToken token) =>
        SqliteRootAdmission.ReadClockAsync(db, token);

    internal override Task<bool> BindFirstRootAsync(KernelDb db, EfStore.FirstRootCheckpoint first, CancellationToken token) =>
        EfStore.BindSqliteFirstRootAsync(db, first, token);

    internal override Task<bool> BindRootTurnAsync(KernelDb db, EfStore.RootTurnCheckpoint turn, CancellationToken token) =>
        EfStore.BindSqliteRootTurnAsync(db, turn, token);

    internal override async Task<EfStore.InlineRootSource> PinInlineSourceAsync(KernelDb db, CancellationToken token)
    {
        await EfStore.RequireSqliteOperationalFormatAsync(db, token);
        return new(await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token), null, null);
    }

    internal override Task<bool> BindSharedInlineAsync(KernelDb db, EfStore.InlineRootCheckpoint[] cohort, CancellationToken token) =>
        throw new StoreFormatException("The first-turn checkpoint requires a shared PostgreSQL transaction.");
    internal override Task<bool> SettleRootInputsAsync(KernelDb db, string reference, CreationAddress actor, IReadOnlyList<InboxKey> expected,
        Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, bool suspended, CancellationToken token, bool includePrivateInputs,
        bool parked, long? retentionMarker) =>
        EfStore.SettleSqliteRootInputsAsync(db, reference, actor, expected, expectedEnvelopes, suspended, token, parked,
            includePrivateInputs ? issue : null);

    internal override FormattableString BindFirstRootImage(FormattableString query) =>
        ReplaceFirstRootKeys(query, """b."Actor" = i."Id" """, """i."FoundationTenant" """, """i."FoundationReference" """);

    internal override FormattableString WithPhysicalRootColumns(KernelDb db, FormattableString query) =>
        ReplacePhysicalRootColumns(db, query, """i."FoundationParkAt" """, SqliteCommitDialect.MillisecondClock);
}
