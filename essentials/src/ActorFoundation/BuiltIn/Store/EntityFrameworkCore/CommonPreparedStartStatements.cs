using System.Runtime.CompilerServices;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The prepared-start statements PostgreSQL and SQLite both run (#6350). Their text differs only where
/// <see cref="RootPreparedStarts.Bind"/> fills it in: each engine's <see cref="PreparedStartStatements.PreparedOnly"/> and its
/// source check, which the caller's binder adds.
/// </summary>
internal abstract class CommonPreparedStartStatements : PreparedStartStatements
{
    /// <summary>
    /// Records the preparation with the <c>executable</c> label of the start it prepares (#6350), so that
    /// <see cref="HasLiveExecutableAsync"/> sees a start that selected the executable before its birth commits.
    /// </summary>
    internal override Task<bool> RecordAsync(KernelDb db, PreparedRootStart stage, string? executable, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null) =>
        ChangeAsync(db, WithFirstRevision(db, stage, $$"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            INSERT INTO "FoundationPreparedRootStarts" ("Tenant", "Reference", "Actor", "Partition", "Operation", "Fingerprint", "Executable", "Deadline"/*first-column*/)
            SELECT {{stage.Tenant}}, {{stage.Reference}}, {{stage.Actor}}, {{stage.Partition}}, {{stage.Operation}}, {{stage.Fingerprint}}, {{executable}}, {{stage.Deadline}}/*first-value*/
            WHERE (SELECT "SourceReady" FROM source)
            """), token, bindSource);

    /// <summary>Consumes the exact preparation in the transaction that admits its birth.</summary>
    internal override Task<bool> ConsumeAsync(KernelDb db, PreparedRootStart stage, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null) =>
        ChangeAsync(db, WithFirstRevision(db, stage, $$"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            DELETE FROM /*prepared-only*/"FoundationPreparedRootStarts"
            WHERE "Tenant" = {{stage.Tenant}} AND "Reference" = {{stage.Reference}} AND "Actor" = {{stage.Actor}}
                AND "Partition" = {{stage.Partition}} AND "Operation" = {{stage.Operation}}
                AND "Fingerprint" = {{stage.Fingerprint}} AND "Deadline" = {{stage.Deadline}}
                /*first-match*/
                AND (SELECT "SourceReady" FROM source)
            """), token, bindSource);

    internal override Task<long?> ReadInlineDeadlineAsync(KernelDb db, PreparedRootStart stage, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource) =>
        db.Database.SqlQuery<long?>(RootPreparedStarts.Bind(db, WithFirstRevision(db, stage, $"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            SELECT "Deadline" AS "Value" FROM /*prepared-only*/"FoundationPreparedRootStarts", source
            WHERE "SourceReady" AND "Tenant" = {stage.Tenant} AND "Reference" = {stage.Reference} AND "Actor" = {stage.Actor}
                AND "Partition" = {stage.Partition} AND "Operation" = {stage.Operation} AND "Fingerprint" = {stage.Fingerprint}
                /*first-match*/
            """), bindSource)).SingleOrDefaultAsync(token);

    internal override Task<bool> ClaimInlineReceiptAsync(KernelDb db, PreparedRootStart stage, long now, long until,
        CancellationToken token, Func<FormattableString, FormattableString>? bindSource) =>
        ChangeAsync(db, $"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            INSERT INTO "FoundationRootReceipts" ("Tenant", "Operation", "Reference", "Until")
            SELECT {stage.Tenant}, {stage.Operation}, {stage.Reference}, {until} FROM source WHERE "SourceReady"
            ON CONFLICT ("Tenant", "Operation") DO UPDATE SET "Reference" = excluded."Reference", "Until" = excluded."Until"
                WHERE "FoundationRootReceipts"."Until" < {now}
            """, token, bindSource);

    internal override Task<bool> InsertInlineBirthAsync(KernelDb db, PreparedRootStart stage, string? executable, long now,
        CancellationToken token, Func<FormattableString, FormattableString>? bindSource) =>
        ChangeAsync(db, WithFirstRevision(db, stage, $"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint", "Executable"/*first-column*/)
            SELECT {stage.Tenant}, {stage.Reference}, {stage.Actor}, {stage.Partition}, 1, {"root:" + stage.Actor}, {stage.Fingerprint}, {executable}/*first-value*/
            FROM source WHERE "SourceReady" AND NOT EXISTS (SELECT 1 FROM "FoundationRootReceipts"
                WHERE "Tenant" = {stage.Tenant} AND "Operation" = {stage.Operation} AND "Until" >= {now})
            """), token, bindSource);

    private static FormattableString WithFirstRevision(KernelDb db, PreparedRootStart stage, FormattableString sql)
    {
        if (!db.UsesRootInlinePromotion && stage.FirstRevision is not null)
            throw new StoreFormatException("The selected store cannot bind an inline first revision.");
        var enabled = db.UsesRootInlinePromotion;
        var parameter = FormattableString.Invariant($"{{{sql.ArgumentCount}}}");
        var format = sql.Format.Replace("/*first-column*/", enabled ? """, "FirstRevision" """ : "", StringComparison.Ordinal)
            .Replace("/*first-value*/", enabled ? ", " + parameter : "", StringComparison.Ordinal)
            .Replace("/*first-match*/", enabled ? """AND "FirstRevision" IS NOT DISTINCT FROM """ + " " + parameter : "", StringComparison.Ordinal)
            .Replace("/*first-birth-match*/", enabled ? """AND b."FirstRevision" = coalesce(""" + parameter + ", 1)" : "", StringComparison.Ordinal);
        return FormattableStringFactory.Create(format, enabled ? [.. sql.GetArguments(), stage.FirstRevision!] : sql.GetArguments());
    }

    internal override Task<int> PruneAsync(KernelDb db, string tenant, long now, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null) =>
        db.Database.ExecuteSqlInterpolatedAsync(RootPreparedStarts.Bind(db, $"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            DELETE FROM /*prepared-only*/"FoundationPreparedRootStarts"
            WHERE "Reference" IN (
                SELECT "Reference" FROM /*prepared-only*/"FoundationPreparedRootStarts"
                WHERE "Tenant" = {tenant} AND "Deadline" <= {now} ORDER BY "Deadline", "Reference" LIMIT 32)
                AND (SELECT "SourceReady" FROM source)
            """, bindSource), token);

    // A birth and its creator commit together. The birth provenance remains after creator consumption,
    // actor retirement and expiry of the ordinary operation receipt.
    internal override Task<bool> HasAcceptedBirthAsync(KernelDb db, PreparedRootStart stage, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null) =>
        db.Database.SqlQuery<bool>(RootPreparedStarts.Bind(db, WithFirstRevision(db, stage, $"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            SELECT source."SourceReady" AND EXISTS (
                SELECT 1 FROM /*prepared-only*/"FoundationRootBirths" b
                WHERE b."Tenant" = {stage.Tenant} AND b."Reference" = {stage.Reference} AND b."Actor" = {stage.Actor}
                    AND b."Partition" = {stage.Partition} AND b."Creation" = 1 AND b."Creator" = {"root:" + stage.Actor}
                    /*first-birth-match*/
                    AND b."Fingerprint" = {stage.Fingerprint}) AS "Value"
            FROM source
            """), bindSource)).SingleAsync(token);

    /// <summary>
    /// Whether a root of the tenant born with the executable label is not retired: its birth has no retired Instances row,
    /// which includes a birth whose creator has not yet turned. Reads the (Tenant, Executable) birth index. Null when the
    /// pinned root source is not the installed one.
    /// </summary>
    internal override Task<bool?> HasLiveExecutableAsync(KernelDb db, string tenant, string executable, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null) =>
        db.Database.SqlQuery<bool?>(RootPreparedStarts.Bind(db, $"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            SELECT CASE WHEN source."SourceReady" THEN EXISTS (
                SELECT 1 FROM /*prepared-only*/"FoundationRootBirths" b
                WHERE b."Tenant" = {tenant} AND b."Executable" = {executable}
                    AND NOT EXISTS (SELECT 1 FROM /*prepared-only*/"Instances" i
                        WHERE i."Id" = b."Actor" AND i."Partition" = b."Partition" AND i."Retired"))
                OR EXISTS (SELECT 1 FROM /*prepared-only*/"FoundationPreparedRootStarts" p
                    WHERE p."Tenant" = {tenant} AND p."Executable" = {executable}) END AS "Value"
            FROM source
            """, bindSource)).SingleAsync(token);

    internal override async Task<RootStartProof> ReadProofAsync(KernelDb db, PreparedRootStart stage, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource = null)
    {
        var creator = "root:" + stage.Actor;
        var query = RootPreparedStarts.Bind(db, WithFirstRevision(db, stage, $"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            SELECT CASE
                WHEN NOT source."SourceReady" THEN 0
                WHEN EXISTS (
                    SELECT 1 FROM /*prepared-only*/"FoundationRootBirths" b
                    JOIN /*prepared-only*/"Instances" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                        AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
                    JOIN /*prepared-only*/"Journal" j ON j."Instance" = i."Id" AND j."Partition" = i."Partition"
                        AND j."Revision" = -1 AND j."Entries" = '["delete"]'
                    WHERE b."Tenant" = {stage.Tenant} AND b."Reference" = {stage.Reference} AND b."Actor" = {stage.Actor}
                        AND b."Partition" = {stage.Partition} AND b."Creation" = 1 AND b."Creator" = {creator}
                        /*first-birth-match*/
                        AND b."Fingerprint" = {stage.Fingerprint} AND i."Retired" AND i."Status" <> {(int)InstanceStatus.Running}
                        AND i."FoundationTerminalRevision" > 0 AND i."FoundationTerminalAt" IS NOT NULL
                        AND i."FoundationWriteRevision" = i."Revision") THEN 1
                WHEN NOT EXISTS (SELECT 1 FROM /*prepared-only*/"FoundationPreparedRootStarts" WHERE "Reference" = {stage.Reference})
                    AND NOT EXISTS (SELECT 1 FROM /*prepared-only*/"FoundationRootBirths" WHERE "Reference" = {stage.Reference} OR "Actor" = {stage.Actor})
                    AND NOT EXISTS (SELECT 1 FROM /*prepared-only*/"Instances" WHERE "Partition" = {stage.Partition} AND "Id" = {stage.Actor})
                    AND NOT EXISTS (SELECT 1 FROM /*prepared-only*/"Messages" WHERE "InboxScope" = 0 AND "Id" = {creator}) THEN 2
                ELSE 0 END AS "Value" FROM source
            """), bindSource);
        return (RootStartProof)await db.Database.SqlQuery<int>(query).SingleAsync(token);
    }

    private static async Task<bool> ChangeAsync(KernelDb db, FormattableString query, CancellationToken token,
        Func<FormattableString, FormattableString>? bindSource) =>
        await db.Database.ExecuteSqlInterpolatedAsync(RootPreparedStarts.Bind(db, query, bindSource), token) == 1;
}

/// <summary>The PostgreSQL prepared-start statements: the shared text, read with the inheritance-free <c>ONLY</c>.</summary>
internal sealed class PostgresPreparedStartStatements : CommonPreparedStartStatements
{
    internal static readonly PostgresPreparedStartStatements Instance = new();

    private PostgresPreparedStartStatements() { }

    internal override string PreparedOnly => "ONLY ";
}

/// <summary>The SQLite prepared-start statements: the shared text, which SQLite reads without table inheritance.</summary>
internal sealed class SqlitePreparedStartStatements : CommonPreparedStartStatements
{
    internal static readonly SqlitePreparedStartStatements Instance = new();

    private SqlitePreparedStartStatements() { }

    internal override string PreparedOnly => "";
}
