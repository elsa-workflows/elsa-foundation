using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Services.Dispatch;

/// <summary>What an open test scope is. Every store applies this rule in its own transaction, to the record it read there.</summary>
internal static class WorkflowTestScopeAdmission
{
    /// <summary>
    /// Ensures the persisted scope is the same scope, still open, and unexpired at <paramref name="observedAt"/>. The message
    /// deliberately names no scope, tenant, or owner.
    /// </summary>
    public static void EnsureOpen(WorkflowTestScopeRecord? persisted, WorkflowTestScope expected, DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (persisted is null ||
            persisted.State != WorkflowTestScopeState.Open ||
            persisted.Scope.IsExpired(observedAt) ||
            !WorkflowTestScope.ContextEquals(persisted.Scope, expected))
        {
            throw new TestScopeAdmissionException("The workflow test scope is not open in the current persistence context.");
        }
    }
}
