using System.Text.Json;
using System.Security.Cryptography;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Immutable, checkpoint-admitted description of the work owed for a logical activity attempt.</summary>
public sealed record BackgroundActivityWorkRequest
{
    public BackgroundActivityWorkRequest(
        string workId,
        string workflowExecutionId,
        string activityExecutionId,
        ActivityAttempt attempt,
        WorkflowExecutableIdentity executable,
        string executableNodeId,
        string contractFingerprint,
        ActivityInputSnapshot inputSnapshot,
        RuntimeSchedulerWorkItem coordinatorWorkItem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(activityExecutionId);
        ArgumentNullException.ThrowIfNull(attempt);
        ArgumentException.ThrowIfNullOrWhiteSpace(attempt.AttemptId);
        ArgumentException.ThrowIfNullOrWhiteSpace(attempt.InvocationId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempt.Ordinal);
        if (attempt.EndedAt is not null)
            throw new ArgumentException("A background work request must pin an active logical attempt.", nameof(attempt));
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentException.ThrowIfNullOrWhiteSpace(executableNodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(contractFingerprint);
        ArgumentNullException.ThrowIfNull(inputSnapshot);
        ArgumentNullException.ThrowIfNull(coordinatorWorkItem);

        if (!StringComparer.Ordinal.Equals(inputSnapshot.InvocationId, attempt.InvocationId))
            throw new ArgumentException("The pinned input snapshot must belong to the requested invocation.", nameof(inputSnapshot));
        if (!StringComparer.Ordinal.Equals(inputSnapshot.ContractFingerprint, contractFingerprint))
            throw new ArgumentException("The pinned input snapshot must carry the requested contract fingerprint.", nameof(inputSnapshot));
        if (!StringComparer.Ordinal.Equals(coordinatorWorkItem.WorkflowExecutionId, workflowExecutionId))
            throw new ArgumentException("The coordinator work item must belong to the requested workflow execution.", nameof(coordinatorWorkItem));

        WorkId = workId;
        WorkflowExecutionId = workflowExecutionId;
        ActivityExecutionId = activityExecutionId;
        Attempt = attempt;
        Executable = executable;
        ExecutableNodeId = executableNodeId;
        ContractFingerprint = contractFingerprint;
        InputSnapshot = inputSnapshot;
        CoordinatorWorkItem = coordinatorWorkItem;
    }

    public string WorkId { get; }
    public string WorkflowExecutionId { get; }
    public string ActivityExecutionId { get; }
    public string InvocationId => Attempt.InvocationId;
    public string AttemptId => Attempt.AttemptId;
    public int AttemptOrdinal => Attempt.Ordinal;
    public ActivityAttempt Attempt { get; }
    public WorkflowExecutableIdentity Executable { get; }
    public string ExecutableNodeId { get; }
    public string ContractFingerprint { get; }
    public ActivityInputSnapshot InputSnapshot { get; }
    public RuntimeSchedulerWorkItem CoordinatorWorkItem { get; }
    public string CoordinatorWorkItemId => CoordinatorWorkItem.WorkItemId;

    /// <summary>
    /// The occurrence's logical operation key, resolved at admission from the committed activity state, because the
    /// worker never reads that state. <see langword="null"/> on work admitted before the key existed; the worker then
    /// uses the invocation id.
    /// </summary>
    public string? OperationKey { get; init; }

    /// <summary>The occurrence's assigned target operation key, resolved at admission like <see cref="OperationKey"/>.</summary>
    public string? TargetOperationKey { get; init; }
}
