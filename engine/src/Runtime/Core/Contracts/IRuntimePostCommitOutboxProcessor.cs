using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Delivers accepted trigger requests to the workflows they start.</summary>
public interface IRuntimePostCommitOutboxProcessor
{
    /// <summary>Claims and delivers at most <paramref name="limit"/> requests that are due.</summary>
    ValueTask<RuntimePostCommitOutboxProcessResult> ProcessAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>Claims and delivers this request if it is due. A caller that waits for its outcome must not depend on the requests before it.</summary>
    ValueTask DeliverAsync(string outboxItemId, CancellationToken cancellationToken = default);
}
