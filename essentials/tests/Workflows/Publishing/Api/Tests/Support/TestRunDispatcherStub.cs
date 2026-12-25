using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Api.Tests.Support;

/// <summary>Leaves only the start to a test; the run stays prepared and never gets an actor.</summary>
internal abstract class TestRunDispatcherStub : IWorkflowDirectTestRunDispatcher
{
    public abstract ValueTask<WorkflowExecutionStartDispatchResult> DispatchAsync(
        WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutableReferenceScope requiredScope = WorkflowExecutableReferenceScope.Published,
        WorkflowExecutionCommandDispatchOptions? dispatchOptions = null,
        CancellationToken cancellationToken = default);

    public virtual bool SupportsTrigger(string driverId) => true;

    public virtual ValueTask<WorkflowDirectTestRunObservation?> ObserveAsync(WorkflowTestScopeRecord scope,
        WorkflowExecutableSourceReference source, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<WorkflowDirectTestRunObservation?>(WorkflowDirectTestRunObservation.Prepared);

    public ValueTask RequestStopAsync(WorkflowTestScope scope, string workflowExecutionId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public ValueTask<bool> IsStoppedAsync(WorkflowTestScope scope, string workflowExecutionId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
