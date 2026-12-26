using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    internal static byte[]? MatchBytes(string? match) => match is null ? null : Encoding.UTF8.GetBytes(match);

    /// <summary>
    /// Accepts an event match once. Matches with one wire ID differ in their scope, which is computed from the match itself.
    /// Two inserts of one match therefore claim the same primary key, whatever other rows the wire has at that moment.
    /// </summary>
    public async ValueTask<EventAcceptance> AddEventAsync(EventDelivery delivery, CancellationToken cancellationToken = default)
    {
        CreationProtocol.RejectUnsupported(delivery.Message);
        await using var db = create();
        await RequireSqliteOperationalFormatAsync(db, cancellationToken);
        var entity = ToEntity(delivery.At(Guid.CreateVersion7().ToString("N")), 0, 0);
        var match = entity.EventMatch!;
        for (var attempt = 0; ;)
        {
            entity.InboxScope = EventScope(match, attempt);
            if (await InsertUnlessPresentAsync(db, entity, cancellationToken)) return new(true, new(entity.Target));
            var stored = await db.Messages.AsNoTracking().Where(row => row.Id == entity.Id && row.InboxScope == entity.InboxScope)
                .Select(row => new { row.Target, row.EventMatch }).SingleOrDefaultAsync(cancellationToken);
            if (stored is null) continue;       // consumed between the two statements
            if (match.AsSpan().SequenceEqual(stored.EventMatch)) return new(false, new(stored.Target));
            attempt++;                          // another match with the same 62 bits of SHA-256: never the same event
        }
    }

    // At or below -1000: apart from the scopes with a meaning of their own.
    internal static long EventScope(byte[] match, int attempt)
    {
        var hash = SHA256.HashData(attempt == 0 ? match : [.. match, .. Encoding.UTF8.GetBytes("#" + attempt)]);
        return -1000 - (BinaryPrimitives.ReadInt64BigEndian(hash) & (long.MaxValue >> 1));
    }
}
