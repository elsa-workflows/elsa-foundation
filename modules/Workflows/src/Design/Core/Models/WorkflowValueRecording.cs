namespace Elsa.Workflows.Design.Core.Models;

/// <summary>
/// Asks the engine to record the inputs and outputs of every step, and every change of a workflow variable, in the runs of
/// the published workflow. Secrets and sensitive values are never recorded.
/// </summary>
public sealed class WorkflowValueRecording
{
    /// <summary>How many days the values are kept, or <see langword="null"/> for the host's period, which is also the longest one.</summary>
    public int? RetentionDays { get; set; }
}
