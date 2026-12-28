using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Workflows.Runtime.Core.Models;

internal sealed record ActivityExecutionIncidentSummary(
    string IncidentId,
    IncidentSeverity Severity,
    IncidentStatus Status,
    IncidentResolutionOutcome? ResolutionOutcome,
    string FailureType,
    string Message,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    bool IsBlocking,
    IReadOnlyDictionary<string, string> Metadata,
    ActivityExecutionIncidentCausation? Causation = null)
{
    public static ActivityExecutionIncidentSummary From(IncidentState incident) =>
        new(
            IncidentId: incident.IncidentId,
            Severity: incident.Severity,
            Status: incident.Status,
            ResolutionOutcome: incident.ResolutionOutcome,
            FailureType: incident.FailureType,
            Message: incident.Message,
            CreatedAt: incident.CreatedAt,
            ResolvedAt: incident.ResolvedAt,
            IsBlocking: incident.IsBlocking,
            Metadata: incident.Metadata,
            Causation: ActivityExecutionIncidentCausation.From(incident.Metadata));
}

internal sealed record ActivityExecutionIncidentCausation(
    string IncidentId,
    string ActivityExecutionId,
    string? ExecutableNodeId,
    string Kind)
{
    public static ActivityExecutionIncidentCausation? From(IReadOnlyDictionary<string, string> metadata)
    {
        if (!metadata.TryGetValue(RuntimeMetadataKeys.CausalIncidentId, out var incidentId) ||
            !metadata.TryGetValue(RuntimeMetadataKeys.CausalActivityExecutionId, out var activityExecutionId) ||
            !metadata.TryGetValue(RuntimeMetadataKeys.CausationKind, out var kind) ||
            string.IsNullOrWhiteSpace(incidentId) ||
            string.IsNullOrWhiteSpace(activityExecutionId) ||
            string.IsNullOrWhiteSpace(kind))
            return null;
        metadata.TryGetValue(RuntimeMetadataKeys.CausalExecutableNodeId, out var executableNodeId);
        return new(incidentId, activityExecutionId, executableNodeId, kind);
    }
}
