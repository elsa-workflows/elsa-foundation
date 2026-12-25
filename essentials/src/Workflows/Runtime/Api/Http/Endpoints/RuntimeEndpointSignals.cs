namespace Elsa.Workflows.Runtime.Api.Endpoints;

// Internal control flow only: endpoints throw these for the non-success outcomes the hand-written
// mapper decided inline — a bare 404 or an activity-inspection problem document — and the owner's fault
// renderer turns each into the exact published response.
// They never cross the module boundary and carry no caller-visible details of their own.

/// <summary>A resource read resolved to nothing: the published response is a bare 404.</summary>
internal sealed class RuntimeResourceMissingSignal : Exception;

/// <summary>An activity-execution read resolved to nothing: the published response is the 404 problem document.</summary>
internal sealed class ActivityExecutionMissingSignal : Exception;

/// <summary>A safe, actionable failure of a manual run deletion request.</summary>
internal sealed class RuntimeRunDeletionRejectedSignal(int status, string detail) : Exception
{
    public int Status { get; } = status;
    public string Detail { get; } = detail;
}
