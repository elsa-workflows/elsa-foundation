namespace Elsa.Workflows.Runtime.Persistence;

internal interface IRuntimeStoreInspection
{
    Task<bool> OverlapsKernelAsync(string? sqlitePath, string? postgresConnection, CancellationToken token);
}
