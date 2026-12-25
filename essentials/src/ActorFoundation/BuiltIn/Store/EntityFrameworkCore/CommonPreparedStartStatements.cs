using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>The prepared-start statements PostgreSQL and SQLite both run (#6350).</summary>
internal sealed class CommonPreparedStartStatements : PreparedStartStatements
{
    internal static readonly CommonPreparedStartStatements Instance = new();

    private CommonPreparedStartStatements() { }

    /// <summary>
    /// Records the preparation with the <c>executable</c> label of the start it prepares (#6350), so that
    /// <see cref="HasLiveExecutableAsync"/> sees a start that selected the executable before its birth commits.
    /// </summary>
    internal override Task<bool> RecordAsync(KernelDb db, PreparedRootStart stage, string? executable, CancellationToken token) =>
        ChangeAsync(db, $"""
            INSERT INTO "FoundationPreparedRootStarts" ("Tenant", "Reference", "Actor", "Partition", "Operation", "Fingerprint", "Executable", "Deadline", "FirstRevision")
            SELECT {stage.Tenant}, {stage.Reference}, {stage.Actor}, {stage.Partition}, {stage.Operation}, {stage.Fingerprint}, {executable}, {stage.Deadline}, {stage.FirstRevision}
            """, token);

    /// <summary>Consumes the exact preparation in the transaction that admits its birth.</summary>
    internal override Task<bool> ConsumeAsync(KernelDb db, PreparedRootStart stage, CancellationToken token) =>
        ChangeAsync(db, $"""
            DELETE FROM "FoundationPreparedRootStarts"
            WHERE "Tenant" = {stage.Tenant} AND "Reference" = {stage.Reference} AND "Actor" = {stage.Actor}
                AND "Partition" = {stage.Partition} AND "Operation" = {stage.Operation}
                AND "Fingerprint" = {stage.Fingerprint} AND "Deadline" = {stage.Deadline}
                AND "FirstRevision" IS NOT DISTINCT FROM {stage.FirstRevision}
            """, token);

    internal override Task<long?> ReadInlineDeadlineAsync(KernelDb db, PreparedRootStart stage, CancellationToken token) =>
        db.Database.SqlQuery<long?>($"""
            SELECT "Deadline" AS "Value" FROM "FoundationPreparedRootStarts"
            WHERE "Tenant" = {stage.Tenant} AND "Reference" = {stage.Reference} AND "Actor" = {stage.Actor}
                AND "Partition" = {stage.Partition} AND "Operation" = {stage.Operation} AND "Fingerprint" = {stage.Fingerprint}
                AND "FirstRevision" IS NOT DISTINCT FROM {stage.FirstRevision}
            """).SingleOrDefaultAsync(token);

    internal override Task<bool> ClaimInlineReceiptAsync(KernelDb db, PreparedRootStart stage, long now, long until,
        CancellationToken token) =>
        ChangeAsync(db, $"""
            INSERT INTO "FoundationRootReceipts" ("Tenant", "Operation", "Reference", "Until")
            VALUES ({stage.Tenant}, {stage.Operation}, {stage.Reference}, {until})
            ON CONFLICT ("Tenant", "Operation") DO UPDATE SET "Reference" = excluded."Reference", "Until" = excluded."Until"
                WHERE "FoundationRootReceipts"."Until" < {now}
            """, token);

    internal override Task<bool> InsertInlineBirthAsync(KernelDb db, PreparedRootStart stage, string? executable, long now,
        CancellationToken token) =>
        ChangeAsync(db, $"""
            INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint", "Executable", "FirstRevision")
            SELECT {stage.Tenant}, {stage.Reference}, {stage.Actor}, {stage.Partition}, 1, {"root:" + stage.Actor}, {stage.Fingerprint}, {executable}, {stage.FirstRevision}
            WHERE NOT EXISTS (SELECT 1 FROM "FoundationRootReceipts"
                WHERE "Tenant" = {stage.Tenant} AND "Operation" = {stage.Operation} AND "Until" >= {now})
            """, token);

    internal override Task<int> PruneAsync(KernelDb db, string tenant, long now, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "FoundationPreparedRootStarts"
            WHERE "Reference" IN (
                SELECT "Reference" FROM "FoundationPreparedRootStarts"
                WHERE "Tenant" = {tenant} AND "Deadline" <= {now} ORDER BY "Deadline", "Reference" LIMIT 32)
            """, token);

    // A birth and its creator commit together. The birth provenance remains after creator consumption,
    // actor retirement and expiry of the ordinary operation receipt.
    internal override Task<bool> HasAcceptedBirthAsync(KernelDb db, PreparedRootStart stage, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM "FoundationRootBirths" b
                WHERE b."Tenant" = {stage.Tenant} AND b."Reference" = {stage.Reference} AND b."Actor" = {stage.Actor}
                    AND b."Partition" = {stage.Partition} AND b."Creation" = 1 AND b."Creator" = {"root:" + stage.Actor}
                    AND b."FirstRevision" = {stage.FirstRevision ?? 1}
                    AND b."Fingerprint" = {stage.Fingerprint}) AS "Value"
            """).SingleAsync(token);

    /// <summary>
    /// Whether a root of the tenant born with the executable label is not retired: its birth has no retired Instances row,
    /// which includes a birth whose creator has not yet turned. Reads the (Tenant, Executable) birth index.
    /// </summary>
    internal override Task<bool> HasLiveExecutableAsync(KernelDb db, string tenant, string executable, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM "FoundationRootBirths" b
                WHERE b."Tenant" = {tenant} AND b."Executable" = {executable}
                    AND NOT EXISTS (SELECT 1 FROM "Instances" i
                        WHERE i."Id" = b."Actor" AND i."Partition" = b."Partition" AND i."Retired"))
                OR EXISTS (SELECT 1 FROM "FoundationPreparedRootStarts" p
                    WHERE p."Tenant" = {tenant} AND p."Executable" = {executable}) AS "Value"
            """).SingleAsync(token);

    internal override async Task<RootStartProof> ReadProofAsync(KernelDb db, PreparedRootStart stage, CancellationToken token)
    {
        var creator = "root:" + stage.Actor;
        FormattableString query = $"""
            SELECT CASE
                WHEN EXISTS (
                    SELECT 1 FROM "FoundationRootBirths" b
                    JOIN "Instances" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                        AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
                    JOIN "Journal" j ON j."Instance" = i."Id" AND j."Partition" = i."Partition"
                        AND j."Revision" = -1 AND j."Entries" = '["delete"]'
                    WHERE b."Tenant" = {stage.Tenant} AND b."Reference" = {stage.Reference} AND b."Actor" = {stage.Actor}
                        AND b."Partition" = {stage.Partition} AND b."Creation" = 1 AND b."Creator" = {creator}
                        AND b."FirstRevision" = {stage.FirstRevision ?? 1}
                        AND b."Fingerprint" = {stage.Fingerprint} AND i."Retired" AND i."Status" <> {(int)InstanceStatus.Running}
                        AND i."FoundationTerminalRevision" > 0 AND i."FoundationTerminalAt" IS NOT NULL
                        AND i."FoundationWriteRevision" = i."Revision") THEN 1
                WHEN NOT EXISTS (SELECT 1 FROM "FoundationPreparedRootStarts" WHERE "Reference" = {stage.Reference})
                    AND NOT EXISTS (SELECT 1 FROM "FoundationRootBirths" WHERE "Reference" = {stage.Reference} OR "Actor" = {stage.Actor})
                    AND NOT EXISTS (SELECT 1 FROM "Instances" WHERE "Partition" = {stage.Partition} AND "Id" = {stage.Actor})
                    AND NOT EXISTS (SELECT 1 FROM "Messages" WHERE "InboxScope" = 0 AND "Id" = {creator}) THEN 2
                ELSE 0 END AS "Value"
            """;
        return (RootStartProof)await db.Database.SqlQuery<int>(query).SingleAsync(token);
    }

    private static async Task<bool> ChangeAsync(KernelDb db, FormattableString query, CancellationToken token) =>
        await db.Database.ExecuteSqlInterpolatedAsync(query, token) == 1;
}
