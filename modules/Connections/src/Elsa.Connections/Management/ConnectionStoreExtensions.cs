using Elsa.Connections.Core;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management;

internal static class ConnectionStoreExtensions
{
    public static async Task<ConnectionDocument?> FindByNameAsync(
        this IConnectionStore store, string tenantId, string name, CancellationToken cancellationToken)
    {
        try
        {
            return await store.FindAsync(tenantId, name, cancellationToken);
        }
        catch (Exception exception) when (StoreFaults.IsStoreFault(exception))
        {
            throw StoreFaults.Failed(name, exception);
        }
    }

    // Create and update have their own compensation and retry guidance.
    public static async Task SaveStateAsync(this IConnectionStore store, ConnectionDocument document, CancellationToken cancellationToken)
    {
        try
        {
            await store.SaveAndAdvanceAsync(document, cancellationToken);
        }
        catch (Exception exception) when (StoreFaults.IsStoreFault(exception))
        {
            throw StoreFaults.Failed(document.Definition.Name, exception);
        }
    }

    /// <summary>Updates the document version after the store confirms the save.</summary>
    public static async Task SaveAndAdvanceAsync(this IConnectionStore store, ConnectionDocument document, CancellationToken cancellationToken)
    {
        // Some providers update the document in place. Compute the next version before calling the store.
        var savedVersion = checked(document.State.Version + 1);
        await store.SaveAsync(document, cancellationToken);
        document.State.Version = savedVersion;
    }
}
