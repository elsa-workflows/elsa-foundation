using Elsa.Connections.Core;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management;

internal static class ConnectionStoreExtensions
{
    /// <summary>Updates the document version after the store confirms the save.</summary>
    public static async ValueTask SaveAndAdvanceAsync(this IConnectionStore store, ConnectionDocument document, CancellationToken cancellationToken)
    {
        // Some providers update the document in place. Compute the next version before calling the store.
        var savedVersion = checked(document.State.Version + 1);
        await store.SaveAsync(document, cancellationToken);
        document.State.Version = savedVersion;
    }
}
