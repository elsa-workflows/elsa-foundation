using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public sealed record ParkStamp(long Revision, long At);

public static class OperatorFixture
{
    public static DbContext OpenActorContext(this ActorDb db) => EngineDialect.For(db).Open(db);

    public static (string Id, string Header) Encode(string reference, string operation, string kind, ParkStamp? park,
        long? window, bool thenDelete, string? replyAddress) =>
        OperatorEnvelope.Encode(new("", reference, operation, kind, null)
        {
            ThenDelete = thenDelete, Reply = replyAddress is null ? null : new(replyAddress, 0)
        }, OperatorEnvelope.Digest(operation), creation: 1, terminal: null, park is null ? null : new(park.Revision, park.At), window, failedDelivery: null);
}
