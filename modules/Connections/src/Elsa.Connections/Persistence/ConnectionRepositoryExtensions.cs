using Elsa.Connections.Core;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Persistence;

internal static class ConnectionRepositoryExtensions
{
    /// <summary>Saves the document and moves it to the revision that save stored, so its metadata names that revision.</summary>
    public static async ValueTask SaveAndAdvanceAsync(this IConnectionRepository repository, ConnectionDocument document, CancellationToken cancellationToken)
    {
        // Providers may leave the caller's revision unchanged; the successful CAS always stores exactly +1.
        var savedVersion = checked(document.State.Version + 1);
        await repository.SaveAsync(document, cancellationToken);
        document.State.Version = savedVersion;
    }
}
