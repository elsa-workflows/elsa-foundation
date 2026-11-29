namespace Elsa.Workflows.Runtime.Api.Requests;

// Spec 1229 (S-6): the variable lifecycle inspection requests (contracts/inspection-api.md).

public sealed record ListInstanceVariables(string WorkflowExecutionId);

public sealed record ListVariableWrites(
    string WorkflowExecutionId,
    string? FrameId = null,
    string? ScopeId = null,
    string? VariableKey = null,
    string? Source = null,
    string? Outcome = null,
    bool? Overwrites = null,
    string? Cursor = null,
    int? Take = null);

public sealed record GetInstanceJournal(string WorkflowExecutionId, string? Cursor = null, int? Take = null);

public sealed record CompareWorkflowInstances(string WorkflowExecutionId, string OtherWorkflowExecutionId);

/// <summary>The variable-write payload read; <c>Format</c> is the optional <c>format</c> query value (spec 1249, provisional: <c>snapshot</c> or <c>plain</c>).</summary>
public sealed record GetVariableWritePayload(string WorkflowExecutionId, string EntryId, string? Value = null, string? Format = null);
