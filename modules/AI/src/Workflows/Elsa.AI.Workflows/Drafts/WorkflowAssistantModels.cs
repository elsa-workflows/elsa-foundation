namespace Elsa.AI.Workflows.Drafts;

internal sealed record WorkflowAssistantActivitySummary(
    string Id,
    string Type,
    string DisplayName);

internal sealed record WorkflowAssistantConnectionSummary(
    string Source,
    string Target,
    string? SourcePort,
    string? TargetPort);

/// <summary>
/// The live workflow graph the client (Studio) serialized into a <c>workflow.definition</c> attachment:
/// the existing activities, their connections, and the revision the edit is based on.
/// </summary>
internal sealed record WorkflowAssistantGraph(
    string? Revision,
    IReadOnlyCollection<WorkflowAssistantActivitySummary> Activities,
    IReadOnlyCollection<WorkflowAssistantConnectionSummary> Connections);
