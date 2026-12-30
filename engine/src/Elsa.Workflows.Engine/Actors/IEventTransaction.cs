using Elsa.Actors.Admissions;
using Elsa.Actors.Addressing;
using Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// One open transaction on what is published for some event keys. A key is the name that a workflow waits for, after its tenant and a "_".
/// </summary>
internal interface IEventKeyTransaction : IStoreHeadTransaction
{
    /// <summary>
    /// Makes others wait until this transaction ends when they publish for one of these keys, begin or stop to wait for it, or change what it
    /// starts. The keys can come in any order and more than once.
    /// </summary>
    Task LockEventKeysAsync(IReadOnlyCollection<string> keys, CancellationToken token);
}

/// <summary>One open transaction that publishes events. The work locks the keys first.</summary>
internal interface IEventTransaction : IEventKeyTransaction
{
    /// <summary>
    /// The first <paramref name="limit"/> waits of running workflows for <paramref name="key"/>, without those that an operator resumed without the
    /// event <paramref name="eventId"/>. The workflows stay as they are until the transaction ends.
    /// </summary>
    Task<IReadOnlyList<EventWait>> HoldEventWaitsAsync(string tenant, string key, string eventId, int limit, CancellationToken token);

    /// <summary>The receipt of the event with this id, live or not, or null.</summary>
    Task<EventReceipt?> FindEventReceiptAsync(string tenant, string key, string eventId, CancellationToken token);

    /// <summary>Takes the receipt off the event with this id, so that a new event can use the id. The event itself stays as long as it is kept.</summary>
    Task EndEventReceiptAsync(string tenant, string key, string eventId, CancellationToken token);

    /// <summary>How many workflows <paramref name="key"/> starts, and how many bytes that takes. It stops counting above <paramref name="limit"/>.</summary>
    Task<(int Count, long Bytes)> MeasureEventStartsAsync(string tenant, string key, int limit, CancellationToken token);

    /// <summary>Adds an event that is kept, and a ticket with which the owner of <paramref name="publisher"/> delivers it afterwards.</summary>
    /// <param name="published">The event.</param>
    /// <param name="publisher">Who delivers it.</param>
    /// <param name="starts">Whether it also starts the workflows that its key starts now.</param>
    /// <param name="token">Stops the work.</param>
    Task KeepEventAsync(NewEvent published, InstanceRef publisher, bool starts, CancellationToken token);

    /// <summary>Adds an event that is not kept, only its receipt, and puts its <paramref name="deliveries"/> in the inboxes of the workflows.</summary>
    Task DeliverEventAsync(NewEvent published, IReadOnlyList<InboxRow> deliveries, CancellationToken token);

    /// <summary>What <paramref name="operation"/> delivered to prepared waits, or null.</summary>
    Task<DeliveredWaits?> FindDeliveredWaitsAsync(string tenant, string operation, CancellationToken token);

    /// <summary>Records what <paramref name="operation"/> delivers to prepared waits, and puts it in the inboxes of the workflows.</summary>
    Task DeliverWaitsAsync(string tenant, string operation, DeliveredWaits delivered, IReadOnlyList<InboxRow> deliveries, CancellationToken token);
}

/// <summary>An event that a caller outside the workflows publishes.</summary>
/// <param name="Incarnation">Tells this event from an earlier one with the same id.</param>
/// <param name="Occurrence">The id under which the store knows this event.</param>
/// <param name="KeepUntil">Until when workflows that begin to wait still get it, or null when it goes only to those that wait now.</param>
internal sealed record NewEvent(string Tenant, string Key, string Id, Guid Incarnation, string Occurrence, string? Payload, long PublishedAt,
    long ReceiptUntil, long? KeepUntil);

/// <summary>What says that an event was published.</summary>
/// <param name="Until">Until when its id cannot be used again.</param>
/// <param name="Status">How far its delivery came.</param>
internal sealed record EventReceipt(string EventId, Guid Incarnation, long Until, PublicationStatus Status);

/// <summary>What an operation delivered to prepared waits.</summary>
/// <param name="Request">The digest of what was asked, so that a repeat with other content is not taken for it.</param>
internal sealed record DeliveredWaits(string Request, PreparedWaitReceipt Receipt);
