using System.Text.Json;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.StandaloneTriggers;

/// <summary>Exact authored Event read by an installed host from its committed workflow engine source.</summary>
internal sealed record RuntimeAuthoredStandaloneEvent(TriggerScope Scope, WorkflowExecutionPartition Partition,
    string Occurrence, string PublisherActor, string EventName, JsonElement Payload, DateTimeOffset CommittedAt,
    WorkflowExecutionAuthoritySnapshot Authority)
{
    internal const string BroadcastFamily = "Elsa.Event.Broadcast";
}

/// <summary>Host-only ingress for committed actor Events. Completion means Runtime durably accepted the exact standalone cohort.</summary>
internal interface IRuntimeAuthoredStandaloneEventIngress
{
    /// <summary>Whether the scoped provider can physically accept and drain the cohort.</summary>
    bool SupportsAdmission => false;

    ValueTask AdmitAsync(RuntimeAuthoredStandaloneEvent source, CancellationToken cancellationToken = default);
}

/// <summary>Proof supplied by the installed workflow engine Event relay for its ordinary publisher scope.</summary>
internal interface IRuntimeAuthoredStandaloneEventAvailability
{
    bool Supports(PersistenceScope scope);
}
