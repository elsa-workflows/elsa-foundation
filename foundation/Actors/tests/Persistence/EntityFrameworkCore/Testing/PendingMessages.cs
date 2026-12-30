using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public static class PendingMessages
{
    public static Task<CreationAddress?> ResolveAsync(DbContext engine, string tenant, string reference, CancellationToken token) =>
        engine.Set<RootBirthEntity>().Where(birth => birth.Tenant == tenant && birth.Reference == reference)
            .Select(birth => new CreationAddress(birth.Actor, birth.Creation)).SingleOrDefaultAsync(token);

    public static Task<Message?> CreatorAsync(DbContext engine, string tenant, string reference, CancellationToken token) =>
        CreatorRows.ReadPendingAsync(engine, tenant, reference, token);

    public static async Task<IReadOnlyList<Message>> DirectAsync(ActorDb db, DbContext engine, string tenant, string reference, CancellationToken token) =>
        [.. (await ReadAsync(engine, tenant, reference, token)).Where(row => !IsOperator(row))
            .Select(row => DirectRows.Decode(db, row, reference))];

    public static async Task<Message?> DueOperatorAsync(DbContext engine, string tenant, string reference, long now, CancellationToken token)
    {
        var row = (await ReadAsync(engine, tenant, reference, token)).FirstOrDefault(row => IsOperator(row) && row.Due <= now);
        return row is null ? null : OperatorRows.Decode(row, reference);
    }

    private static bool IsOperator(Commits.MessageEntity row) => row.Id.StartsWith("operator/", StringComparison.Ordinal);

    private static async Task<IEnumerable<Commits.MessageEntity>> ReadAsync(DbContext engine, string tenant, string reference, CancellationToken token) =>
        (await (
            from birth in engine.Set<RootBirthEntity>()
            join message in engine.Set<StoredMessage>() on birth.Actor equals message.Target
            where birth.Tenant == tenant && birth.Reference == reference && message.InboxScope == InboxKey.OccurrenceScope &&
                message.EventMatch == null && !message.Done
            orderby message.Seq
            select message).AsNoTracking().ToListAsync(token)).Select(WorkflowInbox.ToEngine);
}
