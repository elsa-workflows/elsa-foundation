using Microsoft.EntityFrameworkCore;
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

    internal sealed record RootTerminalOutputCheckpoint(WorkerRoot Root, long Revision, TerminalOutput Output)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRootTerminalOutput) return false;
            await RequireTerminalOutputHistoryAsync(db, token);
            // The preceding checkpoint must have advanced this root's committed history in this fenced transaction.
            return await RootCheckpointStatements.For(db).InsertTerminalOutputAsync(db, Root, Revision, Output, token) == 1;
        }
    }

    internal async Task<Contract.ActorTerminalOutput?> ReadRootTerminalOutputAsync(string tenant, string reference,
        long endedAt, bool includeValues, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootTerminalOutput) return null;
        if (!postgres)
            return await ReadSqliteRootSnapshotAsync(db, _ => ReadAsync(), token);

        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        await RequireTerminalOutputHistoryAsync(db, token);
        return await ReadAsync();

        Task<Contract.ActorTerminalOutput?> ReadAsync() =>
            RootCheckpointStatements.For(db).ReadTerminalOutputAsync(db, tenant, reference, endedAt, includeValues, token);
    }

    // Checks the terminal output relations of the installed root schema, on engines that check it at run time.
    private static async Task RequireTerminalOutputHistoryAsync(KernelDb db, CancellationToken token)
    {
        if (db.UsesMigrations) return;
        var statements = RootCheckpointStatements.For(db);
        try
        {
            await statements.RequireTerminalOutputsAsync(db, token);
        }
        catch (Exception error) when (statements.IsMissingRelation(error))
        {
            throw new StoreFormatException("The workflow terminal output history is missing from the installed root schema.", error);
        }
    }
}
