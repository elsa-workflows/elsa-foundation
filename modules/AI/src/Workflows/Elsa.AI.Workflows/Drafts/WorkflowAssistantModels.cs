namespace Elsa.AI.Workflows.Drafts;

public sealed record WorkflowAssistantActivitySummary(
    string Id,
    string Type,
    string DisplayName);

public sealed record WorkflowAssistantConnectionSummary(
    string Source,
    string Target,
    string? SourcePort,
    string? TargetPort);

/// <summary>
/// The live workflow graph the client (Studio) serialized into a <c>workflow.definition</c> attachment:
/// the existing activities, their connections, and the revision the edit is based on.
/// </summary>
public sealed record WorkflowAssistantGraph(
    string? Revision,
    IReadOnlyCollection<WorkflowAssistantActivitySummary> Activities,
    IReadOnlyCollection<WorkflowAssistantConnectionSummary> Connections);
