using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Durable;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>A schedule's host-owned key, qualified by the tenant on every store access.</summary>
internal readonly record struct ScheduleRootKey(string Definition, string Key)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Definition) || string.IsNullOrWhiteSpace(Key) ||
            !FoundationMetadataLimits.FitsLiveWaitName(Definition) || !FoundationMetadataLimits.FitsLiveWaitName(Key))
            throw new ArgumentException("Invalid schedule root identity.");
    }

    // Creator operations are local to each generated root. The inventory row owns deduplication by key.
    internal string CreatorOperation => "schedule/" + FoundationRootCreator.OperationDigest(Key);

    /// <summary>The start of the actor name of every schedule root of the tenant.</summary>
    internal static string NamePrefix(string tenant) => tenant + "_schedule_";
}

/// <summary>The immutable authority and delivery identity recorded by the host's accepted occurrence.</summary>
internal sealed record RootScheduleOccurrence(ScheduleRootKey Schedule, string ScheduleReference, long ArmGeneration,
    string TimerDelivery, long Due)
{
    internal void Validate()
    {
        Schedule.Validate();
        if (!FoundationRootCreator.IsGeneratedReference(ScheduleReference) || ArmGeneration <= 0 || Due <= 0 ||
            string.IsNullOrWhiteSpace(TimerDelivery) || !FoundationMetadataLimits.FitsLiveWaitName(TimerDelivery))
            throw new ArgumentException("Invalid schedule occurrence identity.");
    }

    internal string AddressDigest => FoundationRootCreator.OperationDigest(FormattableString.Invariant(
        $"schedule-occurrence:1:{ScheduleReference}:{ArmGeneration}:{TimerDelivery.Length}:{TimerDelivery}"));

    internal string CreatorOperation => FormattableString.Invariant($"schedule-occurrence/{AddressDigest}/{Due}");
}

/// <summary>A generated root that has not been written yet: its reference and the inbox message that creates it.</summary>
internal sealed class RootCreation
{
    private (string Header, string? Payload)? _encoded;

    private RootCreation(string reference, Message creator, string fingerprint) =>
        (Reference, Creator, Fingerprint) = (reference, creator, fingerprint);

    internal string Reference { get; }
    internal Message Creator { get; }
    internal string Fingerprint { get; }

    /// <summary>The first message of the schedule actor for <paramref name="key"/>, under a new reference.</summary>
    internal static RootCreation ForSchedule(string tenant, ScheduleRootKey key, StartSpec schedule, RootIssuer issuer)
    {
        var name = ScheduleRootKey.NamePrefix(tenant) + Guid.NewGuid().ToString("N");
        return Create(tenant, name, key.CreatorOperation, schedule, issuer);
    }

    /// <summary>The first message of the workflow an accepted occurrence starts. The same occurrence always gives the same reference.</summary>
    internal static RootCreation ForOccurrence(string tenant, RootScheduleOccurrence occurrence, StartSpec workflow, RootIssuer issuer) =>
        Create(tenant, tenant + "_occurrence_" + occurrence.AddressDigest, occurrence.CreatorOperation, workflow, issuer);

    /// <summary>The first message of a workflow that a caller or an Event starts, under a new reference in the given partition.</summary>
    internal static RootCreation ForStart(string tenant, InstanceRef actor, string operation, StartSpec workflow, RootIssuer issuer,
        string? replyTo, long? due = null) => Create(tenant, actor, operation, workflow, issuer, replyTo, due);

    private static RootCreation Create(string tenant, string name, string operation, StartSpec specification, RootIssuer issuer) =>
        Create(tenant, InstanceRef.In(InstanceRef.Spread(name, issuer.PartitionCount), name), operation, specification, issuer, replyTo: null, due: null);

    private static RootCreation Create(string tenant, InstanceRef actor, string operation, StartSpec specification, RootIssuer issuer,
        string? replyTo, long? due)
    {
        var reference = FoundationRootCreator.ReferenceFor(issuer.Key, tenant, new(actor.Id, 1));
        var creator = FoundationRootCreator.Create(actor, operation, FoundationRootCreator.OperationDigest(operation), specification, due, replyTo);
        return new(reference, creator, CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!);
    }

    /// <summary>The inbox row's header and payload. Throws when they do not fit.</summary>
    internal (string Header, string? Payload) Encode()
    {
        if (_encoded is { } known) return known;
        var encoded = EncodeCreator(Creator);
        if (!FitsEnvelope(encoded.Header, encoded.Payload, Creator.ReplyTo))
            throw new MetadataLimitExceeded(nameof(Creator), FoundationMetadataLimits.RootContentBytes);
        _encoded = encoded;
        return encoded;
    }
}
