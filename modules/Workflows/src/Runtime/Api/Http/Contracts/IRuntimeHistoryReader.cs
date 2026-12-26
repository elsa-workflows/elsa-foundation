using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;

namespace Elsa.Workflows.Runtime.Api.Handlers;

/// <summary>Serves run history from the shell's selected run store.</summary>
public interface IRuntimeHistoryReader
{
    /// <summary>Returns a page after authorizing the exact run, or null when the run is unavailable to this caller.</summary>
    Task<RuntimeHistoryPageView?> ReadAsync(GetRuntimeHistory request, CancellationToken cancellationToken = default);

    /// <summary>Returns one retained event after authorizing the exact run, or null when the run or the event is unavailable to this caller.</summary>
    Task<RuntimeHistoryEventDetailsView?> ReadEventAsync(string workflowExecutionId, string historyEventId, CancellationToken cancellationToken = default);
}
