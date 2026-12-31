using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>One open transaction on the events that the host hands on to another system. A workflow's commit adds them.</summary>
internal interface IEventOutboxTransaction : IStoreHeadTransaction
{
    /// <summary>The tenant whose events are handed on, or null when none are. It stays so until the transaction ends.</summary>
    Task<string?> ReadOutboxTenantAsync(CancellationToken token);

    /// <summary>
    /// The first events after <paramref name="after"/>, or the first of all when that is null, in the order of their commits: at most
    /// <paramref name="limit"/>, and no more than <see cref="FoundationMetadataLimits.MessageContentBytes"/> of content, but always the first.
    /// </summary>
    Task<IReadOnlyList<OutgoingEvent>> ReadOutgoingEventsAsync(AuthoredStandaloneEventCursor? after, int limit, CancellationToken token);

    /// <summary>Removes exactly this event. False when it is gone.</summary>
    Task<bool> TryRemoveOutgoingEventAsync(string occurrence, string fingerprint, CancellationToken token);
}

/// <summary>An event that a workflow published and that the host hands on.</summary>
/// <param name="Occurrence">The id under which the store knows the event.</param>
/// <param name="Publisher">The workflow.</param>
/// <param name="Partition">The partition of the workflow.</param>
/// <param name="Name">The event's key, without its tenant.</param>
/// <param name="Payload">The content as <see cref="RootAdmissionWire.EncodePayload"/> wrote it.</param>
/// <param name="Fingerprint">What <see cref="FingerprintFor"/> returned when the event was added.</param>
internal sealed record OutgoingEvent(string Occurrence, string Publisher, int Partition, string Name, (string? Text, bool Escaped) Payload, long CommittedAt,
    string Fingerprint)
{
    /// <summary>The digest of the event, with which its receiver confirms exactly this one.</summary>
    internal static string FingerprintFor(string tenant, string occurrence, string publisher, int partition, string name, (string? Text, bool Escaped) content,
        long committedAt)
    {
        var (payload, escaped) = content;
        return FoundationRootCreator.OperationDigest(DurableKeyJson.Write(
            new { Kind = "standalone-event-transfer/1", tenant, occurrence, publisher, partition, name, payload, escaped, committedAt }));
    }

    /// <summary>What the host gets, unless the row changed since it was added.</summary>
    internal AuthoredStandaloneEvent Read(string tenant) =>
        Fingerprint == FingerprintFor(tenant, Occurrence, Publisher, Partition, Name, Payload, CommittedAt)
            ? new(Occurrence, new(Publisher), Name, RootAdmissionWire.DecodePayload(Payload.Text, Payload.Escaped), CommittedAt, Fingerprint)
            : throw new InvalidDataException("The pending standalone Event does not match its captured publication.");
}
