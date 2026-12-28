using Elsa.Workflows.Engine.Actors;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads and writes the rows of deliveries in the open transaction <paramref name="store"/>.</summary>
internal sealed partial class DeliveryTransaction(StoreTransaction store) : IDeliveryTransaction
{
    public Task<long> ReadClockAsync(CancellationToken token) => store.Dialect.ReadTimeAsync(store.Db, token);

    public Task<RootIssuer> ReadIssuerAsync(CancellationToken token) => Task.FromResult(store.Issuer);

    /// <summary>Puts a message in an inbox, together with what else changed in the transaction.</summary>
    private Task SendAsync(StoredMessage message, CancellationToken token) =>
        DeliveryStore.SendAsync(store.Db, store.Engine, [message], token);

    private Task DeliverAsync(IEnumerable<InboxRow> messages, CancellationToken token) =>
        DeliveryStore.SendAsync(store.Db, store.Engine, [.. messages.Select(ToMessage)], token);

    internal static StoredMessage ToMessage(InboxRow row) => new()
    {
        Id = row.Id, InboxScope = InboxKey.FoundationOccurrenceScope, Target = row.Target, Partition = row.Partition, Kind = row.Kind,
        Start = row.Header, Payload = row.Payload, Due = row.Due, KeepUntil = row.KeepUntil, ReplyTo = row.ReplyTo
    };
}
