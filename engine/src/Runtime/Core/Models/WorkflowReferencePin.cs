namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>The exact published child selected for a workflow-reference input.</summary>
public sealed class WorkflowReferencePin(WorkflowExecutableIdentity executable, WorkflowExecutableSourceProvenance source)
{
    public const string MetadataPrefix = "Elsa.WorkflowReference.";

    public WorkflowExecutableIdentity Executable { get; } = executable;
    public WorkflowExecutableSourceProvenance Source { get; } = source;
}
