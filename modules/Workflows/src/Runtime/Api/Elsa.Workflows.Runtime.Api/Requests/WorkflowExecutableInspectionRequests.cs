using Elsa.Workflows.Runtime.Api.Models;

namespace Elsa.Workflows.Runtime.Api.Requests;

internal sealed record ListWorkflowExecutables(
    WorkflowExecutableListScope Scope = WorkflowExecutableListScope.Published,
    bool IncludeRetired = false);

internal sealed record GetWorkflowExecutable(string ArtifactId, string? Ref = null);

internal sealed record GetWorkflowExecutableInputSources(string ArtifactId, string SourceReferenceId);

internal sealed record GetWorkflowExecutableProvenance(string ArtifactId);
