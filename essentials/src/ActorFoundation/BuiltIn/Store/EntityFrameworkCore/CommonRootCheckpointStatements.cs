using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using Response = Kernel.Foundation.Hosting.PreparedRootResponse;

namespace Kernel.EntityFramework;

/// <summary>
/// The root checkpoint statements PostgreSQL and SQLite share. PostgreSQL also checks the relations' physical schema at run time.
/// </summary>
internal abstract class CommonRootCheckpointStatements : RootCheckpointStatements
{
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

    internal override Task RequireTerminalOutputsAsync(KernelDb db, CancellationToken token) =>
        EfStore.RequirePostgresRootTerminalOutputSchemaAsync(db, token);

    internal override Task RequireRetainedResponsesAsync(KernelDb db, CancellationToken token) =>
        EfStore.RequirePostgresRetainedRootResponsesAsync(db, token);

    internal override async Task<Func<FormattableString, FormattableString>?> PinPublicationSourceAsync(KernelDb db, uint? marker,
        CancellationToken token) => await PostgresRootAdmission.PinAuthoredEventSourceAsync(db, marker, token);

    internal override Task LockPublicationKeysAsync(KernelDb db, string[] keys, CancellationToken token) =>
        RootAdmissionStatements.For(db).LockKeysAsync(db, keys, token);

    internal override Task<long> ReadPublicationClockAsync(KernelDb db, CancellationToken token) =>
        RootAdmissionStatements.For(db).ReadClockAsync(db, token);

    internal override bool CommitsInlineStartsAtomically => true;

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

    internal override Task<Func<FormattableString, FormattableString>?> PinPublicationSourceAsync(KernelDb db, uint? marker,
        CancellationToken token) => Task.FromResult<Func<FormattableString, FormattableString>?>(null);

    internal override Task LockPublicationKeysAsync(KernelDb db, string[] keys, CancellationToken token) => Task.CompletedTask;

    internal override Task<long> ReadPublicationClockAsync(KernelDb db, CancellationToken token) =>
        SqliteRootAdmission.ReadClockAsync(db, token);

    internal override Task<bool> BindFirstRootAsync(KernelDb db, EfStore.FirstRootCheckpoint first, CancellationToken token) =>
        EfStore.BindSqliteFirstRootAsync(db, first, token);

    internal override Task<bool> BindRootTurnAsync(KernelDb db, EfStore.RootTurnCheckpoint turn, CancellationToken token) =>
        EfStore.BindSqliteRootTurnAsync(db, turn, token);

    internal override bool CommitsInlineStartsAtomically => false;

    internal override async Task<EfStore.InlineRootSource> PinInlineSourceAsync(KernelDb db, CancellationToken token)
    {
        if (!db.UsesSqliteRootRuntime)
            throw new StoreFormatException("Inline promotion requires an installed SQLite owner context.");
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
}
