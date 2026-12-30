using Elsa.Actors.Admissions;
using Elsa.Workflows.Engine.Actors;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads and writes the rows of deliveries in the open transaction <paramref name="store"/>.</summary>
internal sealed partial class DeliveryTransaction(StoreTransaction store) : IDeliveryTransaction
{
    public Task<long> ReadClockAsync(CancellationToken token) => store.ReadClockAsync(token);

    public Task<ActorIssuer> ReadIssuerAsync(CancellationToken token) => Task.FromResult(store.Issuer);

    /// <summary>Puts a message in an inbox, together with what else changed in the transaction.</summary>
    public Task EnqueueAsync(InboxRow row, CancellationToken token) => store.Db.DeliverAsync(store.Engine, [row], token);

    private Task DeliverAsync(IEnumerable<InboxRow> messages, CancellationToken token) =>
        store.Db.DeliverAsync(store.Engine, messages, token);
}
