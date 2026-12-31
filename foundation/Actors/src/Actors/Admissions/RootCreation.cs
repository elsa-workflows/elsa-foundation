using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;
using static Elsa.Actors.Admissions.RootAdmissionWire;

namespace Elsa.Actors.Admissions;

/// <summary>A schedule's host-owned key, qualified by the tenant on every store access.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public readonly record struct ScheduleRootKey(string Definition, string Key)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Definition) || string.IsNullOrWhiteSpace(Key) ||
            !FoundationMetadataLimits.FitsLiveWaitName(Definition) || !FoundationMetadataLimits.FitsLiveWaitName(Key))
            throw new ArgumentException("Invalid schedule root identity.");
    }

    // Creator operations are local to each generated root. The inventory row owns deduplication by key.
    public string CreatorOperation => "schedule/" + FoundationRootCreator.OperationDigest(Key);

    /// <summary>The start of the actor name of every schedule root of the tenant.</summary>
    public static string NamePrefix(string tenant) => tenant + "_schedule_";
}

/// <summary>The immutable authority and delivery identity recorded by the host's accepted occurrence.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record RootScheduleOccurrence(ScheduleRootKey Schedule, string ScheduleReference, long ArmGeneration,
    string TimerDelivery, long Due)
{
    /// <summary>The partition group (<see cref="PartitionGroups"/>) of the workflow, which decides its address together with the occurrence.</summary>
    public int Group { get; init; }

    public void Validate()
    {
        Schedule.Validate();
        if (!FoundationRootCreator.IsGeneratedReference(ScheduleReference) || ArmGeneration <= 0 || Due <= 0 ||
            Group is < 0 or > PartitionGroups.Most || string.IsNullOrWhiteSpace(TimerDelivery) || !FoundationMetadataLimits.FitsLiveWaitName(TimerDelivery))
            throw new ArgumentException("Invalid schedule occurrence identity.");
    }

    internal string AddressDigest => FoundationRootCreator.OperationDigest(FormattableString.Invariant(
        $"schedule-occurrence:1:{ScheduleReference}:{ArmGeneration}:{TimerDelivery.Length}:{TimerDelivery}"));

    public string CreatorOperation => FormattableString.Invariant($"schedule-occurrence/{AddressDigest}/{Due}");
}

/// <summary>A generated root that has not been written yet: its reference and the inbox message that creates it.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class RootCreation
{
    private (string Header, string? Payload)? _encoded;

    private RootCreation(string reference, Message creator, string fingerprint) =>
        (Reference, Creator, Fingerprint) = (reference, creator, fingerprint);

    public string Reference { get; }
    public Message Creator { get; }
    public string Fingerprint { get; }

    /// <summary>The first message of the schedule actor for <paramref name="key"/>, under a new reference.</summary>
    public static RootCreation ForSchedule(string tenant, ScheduleRootKey key, StartSpec schedule, ActorIssuer issuer)
    {
        var name = ScheduleRootKey.NamePrefix(tenant) + Guid.NewGuid().ToString("N");
        return Create(tenant, name, group: 0, key.CreatorOperation, schedule, issuer);
    }

    /// <summary>The first message of the workflow an accepted occurrence starts. The same occurrence always gives the same reference.</summary>
    public static RootCreation ForOccurrence(string tenant, RootScheduleOccurrence occurrence, StartSpec workflow, ActorIssuer issuer) =>
        Create(tenant, tenant + "_occurrence_" + occurrence.AddressDigest, occurrence.Group, occurrence.CreatorOperation, workflow, issuer);

    /// <summary>The first message of a workflow that a caller or an Event starts, under a new reference in the given partition.</summary>
    internal static RootCreation ForStart(string tenant, InstanceRef actor, string operation, StartSpec workflow, ActorIssuer issuer,
        string? replyTo, long? due = null) => Create(tenant, actor, operation, workflow, issuer, replyTo, due);

    private static RootCreation Create(string tenant, string name, int group, string operation, StartSpec specification, ActorIssuer issuer)
    {
        var range = PartitionGroups.Range(group, issuer.PartitionCount);
        return Create(tenant, InstanceRef.In(range.Lo + InstanceRef.Spread(name, range.Count), name), operation, specification, issuer, replyTo: null, due: null);
    }

    private static RootCreation Create(string tenant, InstanceRef actor, string operation, StartSpec specification, ActorIssuer issuer,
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
