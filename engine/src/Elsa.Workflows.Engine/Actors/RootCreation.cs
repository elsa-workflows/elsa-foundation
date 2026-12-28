using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>The immutable authority and delivery identity recorded by the host's accepted occurrence.</summary>
internal sealed record RootScheduleOccurrence(ScheduleRootKey Schedule, string ScheduleReference, long ArmGeneration,
    string TimerDelivery, long Due)
{
    internal static RootScheduleOccurrence FromContract(Contract.AcceptedScheduleOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        return new(new(occurrence.DefinitionId, occurrence.ScheduleKey), occurrence.Schedule.Id, occurrence.ArmGeneration,
            occurrence.TimerDeliveryId, occurrence.DueAtUnixMilliseconds);
    }

    internal static StartSpec WorkflowStart(ActorCore.StartSpec workflow, string workflowType)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        if (workflow.Type != workflowType || workflow.Ephemeral || !Enum.IsDefined(workflow.History))
            throw new ArgumentException("An occurrence must start the configured durable workflow actor type.", nameof(workflow));
        return StartSpec.ForRoot(workflow, StartLabels.Encode(workflow.Labels));
    }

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
