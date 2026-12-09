using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // This reserve covers the escaped, name-limited direct and operator headers.
    internal const int MaxRootInboxHeaderBytes = 24 * 1024;

    internal sealed record RootInboxEntry(long Seq, string Occurrence, string Id, string Kind, long? Due, int Attempts, long Size, ParkKeepReason? KeptBy);
    internal sealed record RootInboxPage(IReadOnlyList<RootInboxEntry> Rows, long AsOf);
    internal sealed record InboxProjection(long AsOf, int? StoreSchema, int? MessageProtocol, int? JournalCodec, string? DefinitionStamp, bool SourceReady,
        long? Seq, string? Occurrence, string? Kind, string? Header, long? Due, int? Attempts, long? Size, bool? HasReply,
        bool? SupportedShape, short? KeptBy);

    internal async Task<RootInboxPage> ReadRootInboxAsync(string tenant, string reference, long afterSeq, string afterOccurrence,
        int limit, CancellationToken cancellationToken)
    {
        await using var db = create();
        if (!postgres && Engine is null && db.UsesSqliteRootRuntime)
            return await RootActorStatements.For(db).ReadInboxAsync(db, tenant, reference, afterSeq, afterOccurrence, limit, cancellationToken);
        if (!postgres || Engine is not null || !db.Database.IsNpgsql())
            throw new NotSupportedException("Inbox inspection requires a PostgreSQL direct-input root profile.");
        var statements = RootActorStatements.For(db);
        try
        {
            return await statements.ReadInboxAsync(db, tenant, reference, afterSeq, afterOccurrence, limit, cancellationToken);
        }
        catch (Exception error) when (statements.IsUnreadableSchema(error))
        {
            throw new StoreFormatException("The root inbox has an unreadable schema.", error);
        }
        catch (Exception error) when (statements.IsRejectedInboxSchema(error))
        {
            await RequireStoreVersionsAsync(db, cancellationToken);
            throw;
        }
    }
}
