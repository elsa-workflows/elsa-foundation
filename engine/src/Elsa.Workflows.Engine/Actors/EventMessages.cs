using System.Text;
using Elsa.Actors.Core;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;
using Kinds = Elsa.Workflows.Engine.Durable.Kinds;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>A running workflow that waits for an event.</summary>
internal sealed record EventWait(string Actor, string Wait, int Partition, string Reference);

/// <summary>The messages that bring an event to the workflows that wait for it.</summary>
internal static class EventMessages
{
    /// <param name="wait">Who gets it.</param>
    /// <param name="key">The key with its tenant.</param>
    /// <param name="eventId">The id that the publisher gave the event.</param>
    /// <param name="occurrence">The id under which the store knows the event.</param>
    /// <param name="payload">The content as <see cref="EncodePayload"/> wrote it.</param>
    /// <param name="keepUntil">Until when a repeat is recognized.</param>
    /// <param name="replyTo">Where a caller waits for the workflow's answer.</param>
    internal static InboxRow Create(EventWait wait, string key, string eventId, string occurrence, (string? Text, bool Escaped) payload, long keepUntil,
        string? replyTo = null)
    {
        if (!FoundationMetadataLimits.FitsLiveWaitName(wait.Wait)) throw new StoreFormatException("A committed event wait has an invalid identity.");
        var (header, body, kind) = EncodeDirect(eventId, 1, Kinds.Event, payload, due: null, held: replyTo is not null, new(key, wait.Wait), eventOccurrence: occurrence);
        return new(PublicEventOccurrence(wait.Reference, occurrence, eventId, wait.Wait), wait.Partition, wait.Actor, kind, header, body, Due: 0, keepUntil, replyTo);
    }

    /// <summary>How many bytes a message takes of the budget of its transaction.</summary>
    internal static long ContentBytes(InboxRow message) => Encoding.UTF8.GetByteCount(message.Header) +
        (message.Payload is { } payload ? Encoding.UTF8.GetByteCount(payload) : 0L) + (message.ReplyTo is { } replyTo ? Encoding.UTF8.GetByteCount(replyTo) : 0);

    /// <summary>Refuses an event that one transaction cannot deliver to every workflow that waits for it.</summary>
    internal static void RequireFits(IReadOnlyCollection<InboxRow> messages)
    {
        var sizes = messages.Select(ContentBytes).ToArray();
        if (sizes.Any(size => size > FoundationMetadataLimits.RootContentBytes) || sizes.Sum() > FoundationMetadataLimits.MessageContentBytes) throw TooMany();
    }

    /// <summary>The refusal of an event that reaches more workflows than one transaction can serve.</summary>
    internal static RootAdmissionRefused TooMany() => new(RefusalReason.InboxFull, TimeSpan.FromSeconds(1));
}
