using Elsa.Workflows.Engine.Actors;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads the inbox rows back of messages that arrive from outside a workflow, except its first message and operator commands.</summary>
internal static class DirectRows
{
    internal static bool IsDirect(string? value) => value?.StartsWith(DirectPrefix, StringComparison.Ordinal) == true ||
        IsHeld(value) || IsAuthoredEvent(value) || IsPublicEvent(value);

    private static bool IsAuthoredEvent(string? value) => value?.StartsWith(AuthoredEventDirectPrefix, StringComparison.Ordinal) == true;
    private static bool IsHeldPublicEvent(string? value) => value?.StartsWith(HeldPublicEventDirectPrefix, StringComparison.Ordinal) == true;
    private static bool IsPublicEvent(string? value) => value?.StartsWith(PublicEventDirectPrefix, StringComparison.Ordinal) == true ||
        IsHeldPublicEvent(value);
    internal static bool IsHeld(string? value) => value?.StartsWith(HeldDirectPrefix, StringComparison.Ordinal) == true ||
        IsHeldPublicEvent(value);

    internal static Message Decode(MessageEntity row, string reference, bool replies = false, bool liveEventWaits = false,
        bool scheduleControls = false, bool authoredEvents = false, bool publicEvents = false)
    {
        var held = IsHeld(row.Start);
        var authoredEvent = IsAuthoredEvent(row.Start);
        var publicEvent = IsPublicEvent(row.Start);
        if (authoredEvent && !authoredEvents)
            throw new StoreException(Failure.Definite, "Unsupported authored root event delivery.");
        if (publicEvent && !publicEvents)
            throw new StoreException(Failure.Definite, "Unsupported public root event delivery.");
        if (held != (row.ReplyTo is not null) || held &&
            (!replies || ReplyTo.Parse(row.ReplyTo!) is not { Node.Length: > 0, Request.Length: > 0, Deadline: > 0 }))
            throw new StoreException(Failure.Definite, "Unsupported public reply route.");
        if (row.JobGeneration != 0)
            throw new StoreException(Failure.Definite, "Unsupported public input envelope.");
        var header = ReadHeader(row.Start, reference, row.Id, authoredEvent, publicEvent);
        var payload = header.EscapedPayload ? DurableKeyJson.Read<string>(row.Payload!) : row.Payload;
        var kind = header.EscapedKind ?? row.Kind;
        if (header.ScheduleControl is { } control)
        {
            if (!scheduleControls || held || header.EventWait is not null || header.ExplicitZeroDue ||
                row is not { Due: 0, KeepUntil: not null, Sender: null, InboxScope: InboxKey.FoundationOccurrenceScope, EventMatch: null })
                throw new StoreException(Failure.Definite, "Unsupported trusted schedule control envelope.");
            ScheduleControlIntent.RequireStored(control, header.Operation, kind, payload);
        }
        EventMatch? match = null;
        if (kind == Kinds.Event || header.EventWait is not null || authoredEvent || publicEvent)
        {
            var separator = header.EventWait?.Key?.IndexOf('_') ?? -1;
            if (!liveEventWaits || !held && !authoredEvent && !publicEvent || kind != Kinds.Event || row.Sender is not null || row.Due != 0 ||
                header.ExplicitZeroDue || row.KeepUntil is null || header.EventWait is not { Key: { } key, Wait: { } wait } ||
                header.ScheduleControl is not null || row.InboxScope != InboxKey.FoundationOccurrenceScope || row.EventMatch is not null ||
                separator is not (> 0 and <= 64) ||
                !FoundationMetadataLimits.FitsLiveWaitName(key[(separator + 1)..]) || !FoundationMetadataLimits.FitsLiveWaitName(wait))
                throw new StoreException(Failure.Definite, "Invalid root event delivery.");
            match = new(key, header.Operation, row.Target, wait, header.Creation);
        }
        return new Message(header.Operation, new(row.Target), kind, payload,
            Due: row.Due != 0 || header.ExplicitZeroDue ? row.Due : null, KeepUntil: row.KeepUntil, ReplyTo: row.ReplyTo, TargetCreation: header.Creation)
            {
                StorageId = row.Id, ProjectedEvent = match,
                FoundationScheduleControl = header.ScheduleControl is { } trusted ? (trusted.Tenant, trusted.ActorType) : null
            }.WithInboxScope(row.InboxScope);
    }

    private static StoredDirect ReadHeader(string? wire, string reference, string occurrence, bool authoredEvent, bool publicEvent)
    {
        if (!IsDirect(wire))
            throw new StoreException(Failure.Definite, "Unsupported public input envelope.");
        var prefix = publicEvent ? IsHeldPublicEvent(wire) ? HeldPublicEventDirectPrefix : PublicEventDirectPrefix :
            authoredEvent ? AuthoredEventDirectPrefix : IsHeld(wire) ? HeldDirectPrefix : DirectPrefix;
        var header = DurableKeyJson.Read<StoredDirect>(wire![prefix.Length..]);
        if (header is not { Creation: 1 })
            throw new StoreException(Failure.Definite, "Public input occurrence differs from its admitted identity.");
        var matchesOccurrence = publicEvent
            ? FoundationRootCreator.IsGeneratedReference(header.EventOccurrence) && header.EventWait?.Wait is { } publicWait &&
                header.Operation is { } eventId && occurrence == PublicEventOccurrence(reference, header.EventOccurrence!, eventId, publicWait)
            : header.EventOccurrence is null && (authoredEvent
                ? header.Operation is { } id && FoundationSelfSend.IsHandle(id) &&
                    header.EventWait?.Wait is { } wait && occurrence == AuthoredEventOccurrence(reference, id, wait)
                : RootAdmissionWire.MatchesOccurrence(reference, header.Operation, occurrence));
        if (!matchesOccurrence)
            throw new StoreException(Failure.Definite, "Public input occurrence differs from its admitted identity.");
        return header;
    }

    internal static (string Id, string Kind, long? Due) Inspect(string? wire, string reference,
        string occurrence, string kind, long due, bool hasReply)
    {
        var held = IsHeld(wire);
        if (held != hasReply)
            throw new StoreException(Failure.Definite, "Unsupported public reply route.");
        var authoredEvent = IsAuthoredEvent(wire);
        var publicEvent = IsPublicEvent(wire);
        var header = ReadHeader(wire, reference, occurrence, authoredEvent, publicEvent);
        return (header.Operation, header.EscapedKind ?? kind, due != 0 || header.ExplicitZeroDue ? due : null);
    }

    internal static StoredDirect InspectReplayable(string wire, string reference,
        string occurrence, string kind, long due)
    {
        Inspect(wire, reference, occurrence, kind, due, hasReply: false);
        var authored = IsAuthoredEvent(wire);
        var published = IsPublicEvent(wire);
        return ReadHeader(wire, reference, occurrence, authored, published);
    }
}
