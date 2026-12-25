using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Provider-neutral request to atomically redrive one eligible detached dispatch.</summary>
public sealed record WorkflowDispatchRedriveRequest
{
    public const int MaximumRequestIdLength = 128;

    public WorkflowDispatchRedriveRequest(string dispatchId, string requestId, DateTimeOffset requestedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dispatchId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        if (requestId.Length > MaximumRequestIdLength || requestId.Any(char.IsControl))
            throw new ArgumentException($"A workflow dispatch redrive request ID must be at most {MaximumRequestIdLength} non-control characters.", nameof(requestId));
        if (requestedAt == default)
            throw new ArgumentOutOfRangeException(nameof(requestedAt), "A workflow dispatch redrive requires a recorded request time.");

        DispatchId = dispatchId;
        RequestId = requestId;
        RequestedAt = requestedAt;
    }

    public string DispatchId { get; }
    public string RequestId { get; }
    public DateTimeOffset RequestedAt { get; }
}

/// <summary>Safe result of an atomic workflow-dispatch redrive decision.</summary>
public sealed record WorkflowDispatchRedriveResult
{
    public WorkflowDispatchRedriveResult(
        string dispatchId,
        WorkflowDispatchRedriveDisposition disposition,
        WorkflowDispatchStatus? status,
        int generation,
        string? incidentId = null,
        string? deadLetterId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dispatchId);
        if (!Enum.IsDefined(disposition))
            throw new ArgumentOutOfRangeException(nameof(disposition));
        if (status is not null && !Enum.IsDefined(status.Value))
            throw new ArgumentOutOfRangeException(nameof(status));
        if (generation < 0)
            throw new ArgumentOutOfRangeException(nameof(generation), "A workflow dispatch delivery generation cannot be negative.");
        ValidateOptional(incidentId, nameof(incidentId));
        ValidateOptional(deadLetterId, nameof(deadLetterId));
        if (disposition == WorkflowDispatchRedriveDisposition.NotFound &&
            (status is not null || generation != 0 || incidentId is not null || deadLetterId is not null))
        {
            throw new ArgumentException("A not-found redrive result cannot expose dispatch lifecycle or delivery evidence.", nameof(disposition));
        }
        if (disposition != WorkflowDispatchRedriveDisposition.NotFound && status is null)
            throw new ArgumentException("A redrive result for a visible dispatch requires its current lifecycle status.", nameof(status));

        DispatchId = dispatchId;
        Disposition = disposition;
        Status = status;
        Generation = generation;
        IncidentId = incidentId;
        DeadLetterId = deadLetterId;
    }

    public string DispatchId { get; }
    public WorkflowDispatchRedriveDisposition Disposition { get; }
    public WorkflowDispatchStatus? Status { get; }
    public int Generation { get; }
    public string? IncidentId { get; }
    public string? DeadLetterId { get; }

    private static void ValidateOptional(string? value, string parameterName)
    {
        if (value is not null && string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Optional workflow dispatch redrive identifiers cannot be blank.", parameterName);
    }
}

public enum WorkflowDispatchRedriveDisposition
{
    Accepted = 0,
    AlreadyApplied = 1,
    ActiveConflict = 2,
    NotFound = 3,
    NotEligible = 4
}
