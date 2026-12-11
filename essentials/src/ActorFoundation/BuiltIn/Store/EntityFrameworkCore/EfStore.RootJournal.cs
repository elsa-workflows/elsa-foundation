namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record RootJournalEntry(long Position, long Revision, string Entries);
    internal sealed record RootJournalHead(long Revision, long Position, long? CancellationRevision, long? CancellationAt);
    internal sealed record RootJournalPage(IReadOnlyList<RootJournalEntry> Rows, RootJournalHead? Head, long AsOf);
    internal sealed record JournalProjection(long AsOf, long? Position, long? Revision, string? Entries, long? HeadRevision, long? HeadPosition,
        long? CancellationRevision, long? CancellationAt,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec, string? DefinitionStamp);

    // The public reader will keep physical positions inside its continuation token.
    // The lower bound is inclusive so a reader can resume within one commit's entries.
    // The fenced partition position bounds all visible journal rows within the same snapshot.
    internal async Task<RootJournalPage> ReadRootJournalAsync(string tenant, string reference, long fromPosition, int limit,
        CancellationToken cancellationToken = default)
    {
        if (Engine is not null) throw new NotSupportedException("Qualified root journal reads require the local store.");
        ArgumentOutOfRangeException.ThrowIfNegative(fromPosition);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var db = create();
        if (!postgres && db.UsesSqliteRootRuntime)
            return await RootJournalStatements.For(db).ReadPageAsync(db, tenant, reference, fromPosition, limit, cancellationToken);
        if (!postgres) throw new NotSupportedException("Qualified root journal reads require PostgreSQL or a shipped SQLite root store.");
        var statements = RootJournalStatements.For(db);
        try
        {
            return await statements.ReadPageAsync(db, tenant, reference, fromPosition, limit, cancellationToken);
        }
        catch (Exception error) when (statements.IsUnreadableSchema(error))
        {
            throw new StoreFormatException("The root journal has an unreadable schema.", error);
        }
        catch (Exception error) when (statements.IsRejectedSchema(error))
        {
            await RequireStoreVersionsAsync(db, cancellationToken);
            throw;
        }
    }

    internal static RootJournalPage BuildRootJournalPage(IReadOnlyList<JournalProjection> sampled)
    {
        var first = sampled[0];
        // The indexed query already capped and selected the page. Order just those rows after the metadata joins.
        var rows = sampled.Where(row => row.Position.HasValue)
            .OrderBy(row => row.Position)
            .Select(row => new RootJournalEntry(row.Position!.Value, row.Revision!.Value, row.Entries!)).ToArray();
        var head = first.HeadRevision is { } revision
            ? new RootJournalHead(revision, first.HeadPosition ?? 0, first.CancellationRevision, first.CancellationAt)
            : null;
        return new(rows, head, first.AsOf);
    }
}
