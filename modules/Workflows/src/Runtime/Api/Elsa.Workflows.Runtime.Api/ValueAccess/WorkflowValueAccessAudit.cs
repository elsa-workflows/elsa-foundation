using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.Security;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;

namespace Elsa.Workflows.Runtime.Api.ValueAccess;

/// <summary>
/// Records that the caller was given what only a holder of the value permissions sees: values, correlation ids, instance
/// names and failure messages. The event names the run and the step, never what was shown.
/// </summary>
internal sealed class WorkflowValueAccessAudit(AuditEventPublisher audit, IActivityInspectionContextAsync caller)
{
    internal Task RunOpenedAsync(WorkflowExecutionState run, CancellationToken cancellationToken) =>
        PublishAsync("workflow-values.run", AuditEventOutcome.Success, run.WorkflowExecutionId, run.TenantId, [], cancellationToken);

    internal Task StepOpenedAsync(WorkflowExecutionState run, string activityExecutionId, CancellationToken cancellationToken) =>
        PublishAsync("workflow-values.step", AuditEventOutcome.Success, run.WorkflowExecutionId, run.TenantId,
            [new("ActivityExecutionId", activityExecutionId)], cancellationToken);

    internal Task RecordedValueReadAsync(WorkflowExecutionState run, string activityExecutionId, string evidenceId, bool allowed,
        CancellationToken cancellationToken) =>
        PublishAsync("workflow-values.payload", allowed ? AuditEventOutcome.Success : AuditEventOutcome.Denied, run.WorkflowExecutionId, run.TenantId,
            [new("ActivityExecutionId", activityExecutionId), new("EvidenceId", evidenceId)], cancellationToken);

    /// <summary>One event for a page of runs, because every opened or refreshed list would otherwise write one per row.</summary>
    internal Task RunsListedAsync(IReadOnlyCollection<string> runIds, string? tenantId, CancellationToken cancellationToken) =>
        PublishAsync("workflow-values.list", AuditEventOutcome.Success, "workflow-runs", tenantId,
            [new("WorkflowExecutionIds", string.Join(',', runIds))], cancellationToken);

    private Task PublishAsync(string action, AuditEventOutcome outcome, string target, string? tenantId,
        IEnumerable<KeyValuePair<string, string>> detail, CancellationToken cancellationToken) =>
        audit.PublishAsync(AuditEventCategory.DataAccess, action, outcome,
            actor: string.IsNullOrWhiteSpace(caller.AuditSubject) ? "unidentified" : caller.AuditSubject,
            target, tenantId, new Dictionary<string, string>(detail) { ["RequestId"] = caller.RequestCorrelationId }, cancellationToken);
}
