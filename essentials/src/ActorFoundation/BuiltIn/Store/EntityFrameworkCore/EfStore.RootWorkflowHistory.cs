using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal static int WorkflowHistoryVersion() => 2;

    internal sealed record RootWorkflowHistoryItem(string Reference, InstanceStatus Status, string? Definition, long UpdatedAt);
    internal sealed record RootWorkflowHistoryPage(IReadOnlyList<RootWorkflowHistoryItem> Items, long AsOf);
    internal sealed record RootWorkflowHistoryRow(string? Reference, int? Status, string? Header, long? UpdatedAt,
        int? Version, int? StoreSchema, int? MessageProtocol, int? JournalCodec, long AsOf);

    internal async Task<RootWorkflowHistoryPage> ReadRootWorkflowHistoryAsync(string tenant, string type, string? definition,
        int? status, long? from, long? to, long? afterTime, string? afterRef, int limit, CancellationToken token)
    {
        if (Engine is not null) throw new NotSupportedException("Qualified workflow history requires the local store.");
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        await using var db = create();
        if (!postgres && db.Database.IsSqlite())
            return await WorkflowHistoryStatements.For(db).ReadPageAsync(db, tenant, type, definition, status, from, to, afterTime,
                afterRef, limit, token);
        if (!postgres) throw new NotSupportedException("Qualified workflow history requires PostgreSQL or a shipped SQLite root store.");
        var statements = WorkflowHistoryStatements.For(db);
        try
        {
            return await statements.ReadPageAsync(db, tenant, type, definition, status, from, to, afterTime, afterRef, limit, token);
        }
        catch (Exception error) when (statements.IsMissingProjection(error))
        {
            throw new StoreFormatException("The qualified workflow history projection is missing.", error);
        }
    }

    internal static void RequireHistoryVersion(int? version, int expected)
    {
        if (version != expected)
            throw new StoreFormatException($"Unsupported workflow history projection version. Stored {version?.ToString() ?? "missing"}. This build reads {expected}.");
    }
}
