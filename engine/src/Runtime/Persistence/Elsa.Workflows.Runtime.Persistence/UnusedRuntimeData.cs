namespace Elsa.Workflows.Runtime.Persistence;

/// <summary>Deletes what nothing needs any more from the current scope. Any number of hosts may do so at once.</summary>
internal interface IUnusedRuntimeData
{
    /// <summary>Looks at one page of unused workflow executables after <paramref name="after"/>. <c>Next</c> is null at the end.</summary>
    Task<(int Deleted, string? Next)> DeleteExecutablesAsync(string? after, int limit, CancellationToken token);

    /// <summary>Deletes one page of settled trigger deliveries, and as many event receipts, that are older than a week. False at the end.</summary>
    Task<bool> DeleteDeliveriesAsync(int limit, CancellationToken token);
}
