namespace Elsa.Workflows.Runtime.Core.Configuration;

/// <summary>Runtime-owned safety policy for physical executable artifact reclamation.</summary>
public sealed class WorkflowExecutableGarbageCollectionOptions
{
    /// <summary>
    /// Provider-backed lease duration granted to a writer while it establishes a durable source-reference or
    /// workflow-execution retention root. The lease is released immediately after the write; this duration is a
    /// conservative crash-recovery ceiling.
    /// </summary>
    public TimeSpan RootWriteLeaseDuration { get; set; } = TimeSpan.FromMinutes(1);
}
