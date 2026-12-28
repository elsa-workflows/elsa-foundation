namespace Elsa.Workflows.Engine.Actors;

/// <summary>One open transaction on events that are kept for the workflows that begin to wait for them.</summary>
internal interface IKeptEventTransaction : IEventKeyTransaction
{
    /// <summary>One wait that has yet to look at events that were there before it, or null when there is none.</summary>
    Task<WaitBehind?> FindWaitBehindAsync(CancellationToken token);

    /// <summary>
    /// What <paramref name="wait"/>, whose key is locked, has yet to look at. Null when it is gone or has seen everything. The workflow stays as it
    /// is until the transaction ends.
    /// </summary>
    Task<UnseenEvents?> HoldWaitBehindAsync(WaitBehind wait, CancellationToken token);

    /// <summary>The first of the <paramref name="unseen"/> events that is kept long enough for the wait.</summary>
    /// <returns>
    /// The event, and the last one that the wait has seen with it. A store looks at a limited number at once, so there can be more when it returns
    /// no event.
    /// </returns>
    Task<(KeptEvent? Event, long Seen)> FindUnseenEventAsync(UnseenEvents unseen, CancellationToken token);

    /// <summary>Whether an operator resumed the workflow without this event.</summary>
    Task<bool> IsSkippedAsync(EventWait wait, string key, string eventId, CancellationToken token);

    /// <summary>
    /// Records that <paramref name="wait"/> has seen the events up to <paramref name="seen"/>, and puts the <paramref name="delivery"/> of one of
    /// them, if given, in the inbox of the workflow, unless that event already reached that wait.
    /// </summary>
    Task AdvanceWaitAsync(WaitBehind wait, long seen, (string Occurrence, InboxRow Message)? delivery, CancellationToken token);

    /// <summary>Makes a wait look at no event that was there before it.</summary>
    Task ForgetUnseenEventsAsync(WaitBehind wait, CancellationToken token);

    /// <summary>
    /// The events whose time is over at <paramref name="now"/>, oldest first. Not an event that is still being delivered, one that a wait has yet to
    /// look at, or one that could not be delivered while its receipt says so.
    /// </summary>
    /// <param name="now">The store's clock.</param>
    /// <param name="among">The only ones to look at, by <see cref="ExpiredEvent.Ordinal"/>, or null for all.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="token">Stops the read.</param>
    Task<IReadOnlyList<ExpiredEvent>> ReadExpiredEventsAsync(long now, IReadOnlyCollection<long>? among, int limit, CancellationToken token);

    /// <summary>
    /// Records that events of the tenant which were kept until <paramref name="through"/> are gone. A workflow that begins to wait then counts on
    /// events that are kept longer only, also when the clock went back.
    /// </summary>
    Task RaiseEventHorizonAsync(string tenant, long through, CancellationToken token);

    /// <summary>Forgets to which waits these events were delivered, at most <paramref name="limit"/> at once. False when there can be more.</summary>
    Task<bool> ForgetDeliveriesAsync(IReadOnlyCollection<string> occurrences, int limit, CancellationToken token);

    /// <summary>Leaves only the receipts of these events.</summary>
    Task ReduceToReceiptsAsync(IReadOnlyCollection<ExpiredEvent> events, CancellationToken token);

    Task DeleteEventsAsync(IReadOnlyCollection<ExpiredEvent> events, CancellationToken token);
}

/// <summary>A wait that has yet to look at events that were there before it.</summary>
/// <param name="Registration">Tells this wait from a later one with the same name.</param>
internal sealed record WaitBehind(string Key, string Actor, string Wait, string Registration);

/// <summary>The events that a wait has yet to look at: those after <paramref name="After"/> up to <paramref name="Through"/>.</summary>
/// <param name="RetainFrom">Until when an event must be kept at least for this wait to get it.</param>
/// <param name="Receiver">The wait, or null when its workflow does not run anymore.</param>
internal sealed record UnseenEvents(string Tenant, string Key, long After, long Through, long RetainFrom, EventWait? Receiver);

/// <summary>An event with its content as <see cref="RootAdmissionWire.EncodePayload"/> wrote it.</summary>
internal sealed record KeptEvent(string Id, string Occurrence, (string? Text, bool Escaped) Payload, long KeepUntil);

/// <summary>An event whose time is over.</summary>
/// <param name="Ordinal">Its place among all events of the store.</param>
/// <param name="KeptUntil">Null when only its receipt was left.</param>
internal sealed record ExpiredEvent(long Ordinal, string Tenant, string Key, string Occurrence, long? ReceiptUntil, long? KeptUntil);
