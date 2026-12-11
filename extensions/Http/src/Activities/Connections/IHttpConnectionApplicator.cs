using Elsa.Activities.Runtime.Core.Models;

namespace Elsa.Activities.Http.Connections;

/// <summary>
/// Applies a bound http connection to an outbound request. <c>KernelActivitiesHttp</c> registers an unbound
/// default so the activity composes without Connections; <c>AddConnectionsWorkflows()</c> and the kernel's
/// <c>ActorHttpConnections</c> feature replace it. An implementation that resolves connections refuses every one when its
/// scope's <see cref="Elsa.Workflows.Runtime.Core.Models.WorkflowConnectionAdmission"/> is closed, as a kernel host does for a run of another tenant (#6396).
/// </summary>
public interface IHttpConnectionApplicator
{
    ValueTask ApplyAsync(
        HttpRequestMessage request,
        ConnectionReference? connection,
        ActivityExecutionContext context,
        CancellationToken cancellationToken = default);
}
