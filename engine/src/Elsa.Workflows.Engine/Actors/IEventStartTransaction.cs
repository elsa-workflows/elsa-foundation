using Elsa.Actors.Admissions;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// One open transaction on the starts that events asked for. The store adds a start when it delivers an event for whose key a workflow is
/// registered. It stays pending until its workflow is created.
/// </summary>
internal interface IEventStartTransaction : IStoreHeadTransaction
{
    /// <summary>The start with this id, or null. With <paramref name="exclusive"/> it stays as it is until the transaction ends.</summary>
    Task<StoredEventStart?> FindEventStartAsync(string tenant, string id, bool exclusive, CancellationToken token);

    /// <summary>The ordinal of the newest pending start, or 0.</summary>
    Task<long> ReadLastPendingEventStartAsync(string tenant, CancellationToken token);

    /// <summary>
    /// The first pending starts after the ordinal <paramref name="after"/> up to <paramref name="through"/>, in that order: at most
    /// <paramref name="limit"/>, and no more than <see cref="Elsa.Actors.Durable.FoundationMetadataLimits.MessageContentBytes"/> of content, but always the first.
    /// </summary>
    Task<IReadOnlyList<StoredEventStart>> ReadPendingEventStartsAsync(string tenant, long after, long through, int limit, CancellationToken token);

    /// <summary>
    /// Whether an event still has to start a workflow for this revision of the slot. That includes events whose starts are not pending yet, because
    /// their delivery goes on.
    /// </summary>
    Task<bool> HasOpenEventStartsAsync(string tenant, string slot, long revision, CancellationToken token);

    /// <summary>
    /// Records that a pending start created a workflow, and drops the content it no longer needs. It is kept until <paramref name="until"/>, or until
    /// the receipt of its event ends when that is later. False when it is not pending.
    /// </summary>
    Task<bool> TrySettleEventStartAsync(string tenant, string id, string reference, string birthFingerprint, string intent, long until,
        CancellationToken token);

    /// <summary>Removes a pending start, so that it never creates a workflow.</summary>
    Task DropEventStartAsync(string tenant, string id, CancellationToken token);

    /// <summary>Removes the first <paramref name="limit"/> settled starts that are kept until before <paramref name="now"/>. Returns how many.</summary>
    Task<int> ForgetSettledEventStartsAsync(string tenant, long now, int limit, CancellationToken token);
}

/// <summary>
/// One open transaction on what events start. A slot holds the published workflow under one name, and registers the event keys that start it.
/// </summary>
internal interface IEventRegistrationTransaction : IEventKeyTransaction
{
    /// <summary>Makes others wait until this transaction ends when they change what starts this slot.</summary>
    Task LockEventSlotAsync(string tenant, string slot, CancellationToken token);

    /// <summary>What the slot registered last, or null.</summary>
    Task<EventSlot?> FindEventSlotAsync(string tenant, string slot, CancellationToken token);

    /// <summary>The event keys that start the slot now, with their tenant.</summary>
    Task<IReadOnlyList<string>> ReadEventSlotKeysAsync(string tenant, string slot, CancellationToken token);

    /// <summary>Replaces what the slot registered. The work locked the slot, its old keys and its new ones.</summary>
    Task ReplaceEventSlotAsync(string tenant, string slot, EventSlot next, IReadOnlyList<EventSlotKey> keys, CancellationToken token);
}

/// <summary>What a slot registered last.</summary>
/// <param name="Fingerprint">The digest of its keys, to tell a repeat from a conflict.</param>
internal sealed record EventSlot(long Revision, string Fingerprint);

/// <summary>An event key that starts a slot.</summary>
/// <param name="Ordinal">Its place among the keys of the slot.</param>
/// <param name="Node">The node of the workflow that begins with the event.</param>
/// <param name="Key">The key with its tenant.</param>
/// <param name="Authority">The <see cref="EventStartRegistration"/> as text.</param>
internal sealed record EventSlotKey(int Ordinal, string Node, string Key, string Authority);

/// <summary>A start that an event asked for.</summary>
/// <param name="Ordinal">Its place in the order in which the starts were added.</param>
/// <param name="EventId">The event, as <see cref="EventStartRules.EventId"/> wrote it.</param>
/// <param name="Key">The event's key with its tenant.</param>
/// <param name="Authority">The <see cref="EventStartRegistration"/> as text, from when the event was accepted. Null once the start is settled.</param>
/// <param name="Payload">The event's content as a JSON string, or null when it has none or the start is settled.</param>
/// <param name="Settled">The workflow that it created, or null while it is pending.</param>
internal sealed record StoredEventStart(long Ordinal, string Id, string Slot, long Revision, string EventId, string Key, string? Authority,
    string? Payload, SettledEventStart? Settled);

/// <summary>What a start created.</summary>
/// <param name="Intent">The digest of what was asked for, to refuse a repeat that asks for something else.</param>
/// <param name="IsBorn">Whether the store still knows the birth of exactly this workflow. It never forgets that before the start.</param>
internal sealed record SettledEventStart(string Reference, string? Intent, bool IsBorn);
