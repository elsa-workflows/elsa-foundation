using System.Text.Json;

namespace Elsa.Workflows.Runtime.Api.Contracts;

/// <summary>
/// Resolves separately-authorized raw payload captured for activity-execution value evidence.
/// </summary>
public interface IActivityExecutionValuePayloadReader
{
    /// <summary>
    /// Resolves one evidence payload without disclosing whether hidden execution state exists, in the given format. With <see cref="Requests.ValueFormat.Plain"/> a diagnostic
    /// snapshot is returned as its plain value, or refused as <see cref="ActivityExecutionValuePayloadReadOutcome.Incomplete"/>
    /// when the snapshot is not complete (spec 1249, provisional).
    /// </summary>
    ValueTask<ActivityExecutionValuePayloadReadResult> ReadAsync(
        string workflowExecutionId,
        string activityExecutionId,
        string evidenceId,
        Requests.ValueFormat format,
        CancellationToken cancellationToken = default);
}

/// <summary>Represents the non-disclosing terminal result of an evidence-payload resolution attempt.</summary>
public sealed record ActivityExecutionValuePayloadReadResult(
    ActivityExecutionValuePayloadReadOutcome Outcome,
    ActivityExecutionValuePayloadView? Value)
{
    public static ActivityExecutionValuePayloadReadResult NotFound() => new(ActivityExecutionValuePayloadReadOutcome.NotFound, null);
    public static ActivityExecutionValuePayloadReadResult Denied() => new(ActivityExecutionValuePayloadReadOutcome.Denied, null);
    public static ActivityExecutionValuePayloadReadResult Unavailable() => new(ActivityExecutionValuePayloadReadOutcome.Unavailable, null);
    public static ActivityExecutionValuePayloadReadResult Incomplete() => new(ActivityExecutionValuePayloadReadOutcome.Incomplete, null);
    public static ActivityExecutionValuePayloadReadResult Resolved(ActivityExecutionValuePayloadView value) => new(ActivityExecutionValuePayloadReadOutcome.Resolved, value);
}

/// <summary>Identifies the terminal result of an evidence-payload resolution attempt.</summary>
public enum ActivityExecutionValuePayloadReadOutcome
{
    /// <summary>The captured payload was authorized, audited, and resolved.</summary>
    Resolved,

    /// <summary>The execution, inspection projection, or evidence was absent or hidden.</summary>
    NotFound,

    /// <summary>The caller lacks either resolution authorization or a stable attributable audit subject.</summary>
    Denied,

    /// <summary>The evidence exists, but Runtime did not capture a resolvable payload.</summary>
    Unavailable,

    /// <summary>The plain format was asked for, but the captured snapshot is truncated or redacted (spec 1249).</summary>
    Incomplete
}
