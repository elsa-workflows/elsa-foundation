using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Services.Incidents;

/// <summary>Built-in strategy that holds the faulted activity until an operator retries it.</summary>
[IncidentStrategy("WaitForRetry", "1", DisplayName = "Wait for retry")]
internal sealed class WaitForRetryIncidentStrategy : IIncidentStrategy
{
    public ValueTask<IIncidentResolutionAction> ResolveAsync(IncidentStrategyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(IncidentResolutionActions.WaitForIntervention());
    }
}
