using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private static readonly string PostgresRootTerminalOutputDefinition = FormattableString.Invariant($"""
        CREATE TABLE "FoundationWorkflowTerminalOutputs" (
            "Tenant" text COLLATE "C" NOT NULL, "Reference" text COLLATE "C" NOT NULL,
            "Revision" bigint NOT NULL CHECK ("Revision" > 0), "CapturedAt" bigint NOT NULL,
            "Names" text NOT NULL CHECK (octet_length("Names") <= {RootContentBytes}),
            "Output" bytea CHECK (octet_length("Output") <= {RootContentBytes}),
            PRIMARY KEY ("Tenant", "Reference"),
            FOREIGN KEY ("Tenant", "Reference") REFERENCES "FoundationWorkflowHistory" ("Tenant", "Reference") ON DELETE CASCADE)
        """);

    private static SqliteDefinition SqliteRootTerminalOutputDefinition() => Table("FoundationWorkflowTerminalOutputs", FormattableString.Invariant($"""
        "Tenant" TEXT NOT NULL, "Reference" TEXT NOT NULL,
        "Revision" INTEGER NOT NULL CHECK ("Revision" > 0), "CapturedAt" INTEGER NOT NULL,
        "Names" TEXT NOT NULL CHECK (length(CAST("Names" AS BLOB)) <= {RootContentBytes}),
        "Output" BLOB CHECK (length("Output") <= {RootContentBytes}),
        PRIMARY KEY ("Tenant", "Reference"),
        FOREIGN KEY ("Tenant", "Reference") REFERENCES "FoundationWorkflowHistory" ("Tenant", "Reference") ON DELETE CASCADE
        """));

    private const string LockTerminalOutputRelations = """
        LOCK TABLE "FoundationWorkflowHistory", "FoundationWorkflowTerminalOutputs" IN ACCESS SHARE MODE
        """;

    private const string CheckTerminalOutputRelations = """
        SELECT (SELECT count(*) = 2 FROM pg_catalog.pg_class source
            WHERE source.oid IN (to_regclass('"FoundationWorkflowHistory"'), to_regclass('"FoundationWorkflowTerminalOutputs"'))
                AND source.relkind = 'r' AND source.relnamespace =
                    (SELECT relnamespace FROM pg_catalog.pg_class WHERE oid = to_regclass('"Instances"')))
            AND EXISTS (SELECT 1 FROM pg_catalog.pg_constraint key
                WHERE key.contype = 'f' AND key.confdeltype = 'c' AND key.convalidated
                    AND key.conrelid = to_regclass('"FoundationWorkflowTerminalOutputs"')
                    AND key.confrelid = to_regclass('"FoundationWorkflowHistory"')
                    AND key.conkey = ARRAY[1, 2]::smallint[] AND key.confkey = ARRAY[1, 2]::smallint[]) AS "Value"
        """;

    // Only a qualified, real terminal snapshot can prove absence. The actor, history checkpoint and any output
    // projection become visible together. The probe never reads output names or values.
    private static readonly string PostgresTerminalOutputAbsent = $$"""
        CASE WHEN l."Status" = {{(int)InstanceStatus.Finished}} AND l."EndedAt" IS NOT NULL
                AND l."TerminalRevision" IS NOT NULL AND ({{CheckTerminalOutputRelations}})
            THEN NOT EXISTS (
                SELECT 1 FROM "FoundationWorkflowTerminalOutputs" output
                JOIN "FoundationWorkflowHistory" history USING ("Tenant", "Reference")
                WHERE output."Tenant" = l."Tenant" AND output."Reference" = l."Reference"
                    AND output."CapturedAt" = l."EndedAt"
                    AND history."Revision" = output."Revision" AND history."UpdatedAt" = output."CapturedAt")
            ELSE false END
        """;

    private const string ReadTerminalOutputSql = """
        SELECT output."CapturedAt", output."Names", output."Output" IS NULL AS "Omitted",
            CASE WHEN {0} THEN output."Output" END AS "Values"
        FROM "FoundationWorkflowTerminalOutputs" output
        JOIN "FoundationWorkflowHistory" history USING ("Tenant", "Reference")
        WHERE output."Tenant" = {1} AND output."Reference" = {2} AND output."CapturedAt" = {3}
            AND history."Revision" = output."Revision" AND history."UpdatedAt" = output."CapturedAt"
        """;

    private static readonly string PostgresReadTerminalOutputSql = $$"""
        WITH qualification AS MATERIALIZED ({{CheckTerminalOutputRelations}})
        SELECT qualification."Value", retained.* FROM qualification
        LEFT JOIN LATERAL (
            {{string.Format(CultureInfo.InvariantCulture, ReadTerminalOutputSql, "$1", "$2", "$3", "$4")}}
            AND qualification."Value"
        ) retained ON TRUE
        """;

    private const string MissingTerminalOutputSchema = "The workflow terminal output history is missing from the installed root schema.";
    private const string IncompleteTerminalOutputSchema = "The workflow terminal output history is incomplete in the installed root schema.";

    private static bool IsMissingTerminalOutputSchema(PostgresException error) =>
        error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.WrongObjectType;

    private static async Task RequirePostgresRootTerminalOutputSchemaAsync(KernelDb db, CancellationToken token)
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync(LockTerminalOutputRelations, token);
        }
        catch (PostgresException error) when (IsMissingTerminalOutputSchema(error))
        {
            throw new StoreFormatException(MissingTerminalOutputSchema, error);
        }
        if (!await db.Database.SqlQueryRaw<bool>(CheckTerminalOutputRelations).SingleAsync(token))
            throw new StoreFormatException(IncompleteTerminalOutputSchema);
    }

    private sealed record RootTerminalOutputCheckpoint(WorkerRoot Root, long Revision, TerminalOutput Output)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRootTerminalOutput) return false;
            if (db.Database.IsNpgsql()) await RequirePostgresRootTerminalOutputSchemaAsync(db, token);
            // The preceding checkpoint must have advanced this root's committed history in this fenced transaction.
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FoundationWorkflowTerminalOutputs" ("Tenant", "Reference", "Revision", "CapturedAt", "Names", "Output")
                SELECT history."Tenant", history."Reference", history."Revision", history."UpdatedAt", {Output.Names}, {Output.Value}
                FROM "FoundationWorkflowHistory" history
                JOIN "Instances" i ON i."FoundationTenant" = history."Tenant" AND i."FoundationReference" = history."Reference"
                WHERE history."Tenant" = {Root.Tenant} AND history."Reference" = {Root.Reference} AND history."Revision" = {Revision}
                    AND i."Id" = {Root.Actor} AND i."Partition" = {Root.Partition} AND i."Status" = {(int)InstanceStatus.Finished}
                    AND i."Revision" = {Revision} AND i."FoundationTerminalRevision" = {Revision} AND NOT i."Retired"
                    AND i."FoundationTerminalAt" = history."UpdatedAt"
                """, token) == 1;
        }
    }

    internal async Task<Contract.ActorTerminalOutput?> ReadRootTerminalOutputAsync(string tenant, string reference,
        long endedAt, bool includeValues, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootTerminalOutput) return null;
        if (!postgres)
            return await ReadSqliteRootSnapshotAsync(db, _ =>
                db.Database.SqlQuery<Contract.ActorTerminalOutput>(FormattableStringFactory.Create(ReadTerminalOutputSql,
                    includeValues, tenant, reference, endedAt)).SingleOrDefaultAsync(token), token);

        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        if (pinned?.GetDbTransaction() is not NpgsqlTransaction { Connection: { } connection } transaction)
            throw new StoreFormatException("PostgreSQL terminal output requires a pinned root transaction.");

        // Lock and qualify the physical relations before using their result in the same transaction.
        // Batching the statements keeps the original read ordering and removes the client waits between them.
        await using var batch = new NpgsqlBatch(connection, transaction);
        batch.BatchCommands.Add(new(LockTerminalOutputRelations));
        var read = new NpgsqlBatchCommand(PostgresReadTerminalOutputSql);
        read.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = includeValues });
        read.Parameters.Add(new NpgsqlParameter<string> { TypedValue = tenant });
        read.Parameters.Add(new NpgsqlParameter<string> { TypedValue = reference });
        read.Parameters.Add(new NpgsqlParameter<long> { TypedValue = endedAt });
        batch.BatchCommands.Add(read);
        try
        {
            await using var reader = await batch.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token) || !reader.GetBoolean(0))
                throw new StoreFormatException(IncompleteTerminalOutputSchema);
            if (reader.IsDBNull(1)) return null;
            var result = new Contract.ActorTerminalOutput(reader.GetInt64(1), reader.GetString(2), reader.GetBoolean(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<byte[]>(4));
            if (await reader.ReadAsync(token))
                throw new StoreFormatException("More than one terminal output matched the root checkpoint.");
            return result;
        }
        catch (PostgresException error) when (IsMissingTerminalOutputSchema(error))
        {
            throw new StoreFormatException(MissingTerminalOutputSchema, error);
        }
    }
}
