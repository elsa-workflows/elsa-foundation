using System.Text;
using System.Text.Json.Serialization;
using Elsa.Workflows.Engine.Durable;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>The host's exact immutable publication and material selection for one authored entry node.</summary>
public sealed record EventStartRegistration(string Node, string Key, string ActivationId, string SourceReferenceId, string ArtifactId,
    string ExecutableSelection, ActorCore.StartSpec Template)
{
    /// <summary>The authored durable mode. An absent value uses Balanced.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mode { get; init; }

    /// <summary>Checks the registration's storage bounds before its upstream publication becomes authoritative.</summary>
    public static void ValidatePublication(string slot, IReadOnlyList<EventStartRegistration> registrations) =>
        Encode(slot, registrations);

    /// <summary>Checks one publication's registrations and returns each with the exact text a provider stores for it, in node and key order.</summary>
    internal static List<(EventStartRegistration Registration, string Authority)> Encode(string slot, IReadOnlyList<EventStartRegistration> registrations)
    {
        RequireName(slot);
        if (registrations.Count > FoundationMetadataLimits.MaxTurnSends) throw new ArgumentException("Too many event starts for one publication.");
        var encoded = new List<(EventStartRegistration, string)>(registrations.Count);
        var starts = new HashSet<(string Node, string Key)>();
        long bytes = 0;
        foreach (var registration in registrations.OrderBy(item => item.Node, StringComparer.Ordinal).ThenBy(item => item.Key, StringComparer.Ordinal))
        {
            registration.Validate();
            if (!starts.Add((registration.Node, registration.Key))) throw new ArgumentException("A publication starts the same node twice on one event key.");
            var authority = DurableKeyJson.Write(registration);
            bytes += Encoding.UTF8.GetByteCount(authority);
            if (bytes > FoundationMetadataLimits.MessageContentBytes)
                throw new ArgumentException("The publication event registrations exceed their storage budget.");
            encoded.Add((registration, authority));
        }
        return encoded;
    }

    internal void Validate()
    {
        RequireName(Node);
        RequireName(ActivationId);
        RequireName(SourceReferenceId);
        RequireName(ArtifactId);
        var separator = Key.IndexOf(':');
        if (separator <= 0 || separator == Key.Length - 1 ||
            !FoundationMetadataLimits.FitsLiveWaitName(Key) ||
            Key[..separator].Any(char.IsWhiteSpace) ||
            !FoundationMetadataLimits.FitsContent(ExecutableSelection, FoundationMetadataLimits.TypeDataBytes) ||
            string.IsNullOrEmpty(ExecutableSelection) || Mode is not (null or "Durable") ||
            Template is not { Input: null, Ephemeral: false } template || !Enum.IsDefined(template.History) ||
            !FoundationMetadataLimits.FitsName(template.Type) ||
            !FoundationMetadataLimits.FitsContent(template.TypeData, FoundationMetadataLimits.TypeDataBytes))
            throw new ArgumentException("The event start registration does not carry a bounded authored authority.");
    }

    private static void RequireName(string value)
    {
        if (!FoundationMetadataLimits.FitsLiveWaitName(value)) throw new ArgumentException("The event start identity is invalid.");
    }
}

public enum EventRegistrationResult { Applied, Duplicate, Stale, Conflict }

public sealed record EventStartTarget(string Tenant, string Id, string Slot, long Revision, string EventId, string Key,
    string? Payload, EventStartRegistration Registration);

/// <summary>A pending target and its position in the physical insertion order.</summary>
public sealed record EventStartScanItem(long Ordinal, EventStartTarget Target);

/// <summary>Trusted Event registration and selected-target relay bound to one physical store and tenant.</summary>
public interface IEventStartAdmissions
{
    Task<EventRegistrationResult> ApplyAsync(string slot, long revision, IReadOnlyList<EventStartRegistration> registrations, CancellationToken cancellationToken);
    Task<IReadOnlyList<EventStartTarget>> ListAsync(string? after, CancellationToken cancellationToken);
    Task<Contract.Admission> AdmitAsync(string target, Func<EventStartTarget, ActorCore.StartSpec> start, ProtectRootStartAsync protect,
        CancellationToken cancellationToken);
    Task<bool> ConfirmDrainedAsync(string slot, long revision, CancellationToken cancellationToken);

    /// <summary>Prunes one bounded page of settled receipts past the supported replay window.</summary>
    Task<int> PruneSettledAsync(CancellationToken cancellationToken) => Task.FromResult(0);
}

/// <summary>Bounded sweeps of accepted targets under a fixed provider insertion ceiling.</summary>
public interface IOrderedEventStartAdmissions : IEventStartAdmissions
{
    Task<long> ReadPendingTailAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<EventStartScanItem>> ReadPendingPageAsync(long after, long through, int limit, CancellationToken cancellationToken);
}
