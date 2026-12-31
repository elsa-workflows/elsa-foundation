using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.Security;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;

namespace Elsa.Workflows.Runtime.Api.Runs;

/// <summary>Records that an operator changed the course of a run. The event names the run and the step, never the operator's reason, which is free text.</summary>
internal sealed class WorkflowRunOperationAudit(AuditEventPublisher audit, IActivityInspectionContextAsync caller)
{
    internal Task ActivityRetryAcceptedAsync(WorkflowExecutionState run, string activityExecutionId, string operationId) =>
        audit.PublishAsync(AuditEventCategory.WorkflowOperation, "workflow-run.retry-activity", AuditEventOutcome.Success,
            actor: string.IsNullOrWhiteSpace(caller.AuditSubject) ? "unidentified" : caller.AuditSubject,
            run.WorkflowExecutionId, run.TenantId, new Dictionary<string, string>
            {
                ["ActivityExecutionId"] = activityExecutionId,
                ["OperationId"] = operationId,
                ["RequestId"] = caller.RequestCorrelationId
            });
}
