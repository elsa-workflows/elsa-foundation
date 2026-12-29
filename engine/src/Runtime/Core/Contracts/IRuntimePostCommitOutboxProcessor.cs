using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Delivers accepted trigger requests to the workflows they start.</summary>
public interface IRuntimePostCommitOutboxProcessor
{
    /// <summary>Claims and delivers at most <paramref name="limit"/> requests that are due.</summary>
    ValueTask<RuntimePostCommitOutboxProcessResult> ProcessAsync(int limit, CancellationToken cancellationToken = default);
}
