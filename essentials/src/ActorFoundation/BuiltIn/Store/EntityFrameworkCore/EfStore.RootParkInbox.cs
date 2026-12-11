using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record ParkInboxRow(long Sequence, string Id, long Scope, string Kind, long? Due, int Attempts, ParkKeepReason Reason);
    internal sealed record ParkInboxSnapshot(IReadOnlyList<ParkInboxRow> Rows, long Revision, long AsOf);

    internal sealed record ParkInboxProjection(bool SourceReady, long? ParkCheckpoint, long AsOf, int? StoreSchema,
        int? MessageProtocol, int? JournalCodec, string? DefinitionStamp, long? Sequence, string? Id, long? Scope,
        string? Kind, long? Due, int? Attempts, short? Reason, string? Header, bool? HasReply);

    internal bool SupportsParkInbox()
    {
        using var db = create();
        return Engine is null && db.UsesRootParkRecovery && (postgres ? db.Database.IsNpgsql() : db.UsesSqliteRootRuntime);
    }

    internal async Task<ParkInboxSnapshot?> ReadRootParkInboxAsync(string tenant, string reference, FoundationParkMark mark,
        long afterRevision, ParkPageCursor after, int limit, CancellationToken token)
    {
        await using var db = create();
        if (Engine is not null || !db.UsesRootParkRecovery || (postgres ? !db.Database.IsNpgsql() : !db.UsesSqliteRootRuntime))
            throw new NotSupportedException("Park inbox inspection requires a composed root provider.");

        var statements = ParkInboxStatements.For(db);
        try
        {
            return await statements.ReadAsync(db, tenant, reference, mark, afterRevision, after, limit, Build, token);
        }
        catch (Exception error) when (statements.IsUnreadableSchema(error))
        {
            throw new StoreFormatException("The root Park inbox has an unreadable schema.", error);
        }

        ParkInboxSnapshot? Build(List<ParkInboxProjection> rows, long at) => rows[0].ParkCheckpoint is { } revision
            ? new(rows.Where(row => row.Sequence.HasValue).Select(Project).ToArray(), revision, at) : null;

        ParkInboxRow Project(ParkInboxProjection row)
        {
            if (row is not { Sequence: > 0, Id: { } id, Scope: { } scope, Kind: { } kind, Due: { } due,
                    Attempts: >= 0, Reason: { } reason, HasReply: { } hasReply })
                throw new StoreFormatException("The root Park inbox has invalid kept-delivery metadata.");
            var metadata = PostgresRootAdmission.IsStoredDirect(row.Header)
                ? PostgresRootAdmission.InspectDirectHeader(db, row.Header, reference, id, kind, due, hasReply)
                : PostgresRootAdmission.IsStoredOperator(row.Header)
                    ? PostgresRootAdmission.InspectOperatorHeader(db, row.Header!, reference, id, kind, due, hasReply)
                    : (Id: id, Kind: kind, Due: due == 0 ? null : (long?)due);
            var publicKind = (scope, metadata.Kind) switch
            {
                (RootSelfScope, RootSelfTimerWire) => "Timer",
                (RootSelfScope, RootSelfWire) => "Self message",
                (RootPublicEventTicket.Scope, Kinds.Publish) => "Event publication",
                _ => metadata.Kind
            };
            return new(row.Sequence.Value, id, scope, publicKind, metadata.Due, row.Attempts.Value, (ParkKeepReason)reason);
        }
    }
}
