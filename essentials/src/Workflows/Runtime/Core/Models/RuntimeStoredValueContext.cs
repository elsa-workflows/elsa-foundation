namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// The value a storage driver is asked about: the run it belongs to, and its place in that run. Both are stable, so a
/// driver can file what it writes under them and find everything a deleted run left behind.
/// </summary>
public sealed record RuntimeStoredValueContext(string WorkflowExecutionId, string ValueKey);
