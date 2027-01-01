using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.Logging;

namespace Elsa.Connections.Management;

/// <summary>Translates provider failures at the connection boundary.</summary>
internal static class StoreFaults
{
    /// <summary>
    /// Decides by exclusion, so a store's own exception types (which Connections cannot name) are wrapped and never
    /// cross the connection boundary raw. Connection outcomes, authorization refusals, cancellation and
    /// programmer errors propagate without store retry advice.
    /// </summary>
    public static bool IsStoreFault(Exception exception) =>
        exception is not (ArgumentException or ConnectionConflictException or ConnectionUnavailableException
            or AuthenticationRequiredException or PermissionDeniedException
            or ConnectionStoreException or OperationCanceledException
            or NullReferenceException or InvalidCastException or NotImplementedException or NotSupportedException
            or ObjectDisposedException);

    public static ConnectionStoreException Failed(string? connectionName, Exception exception) =>
        new(connectionName, "The connection or secret store could not complete the operation.", exception);

    /// <summary>Logs the store's failure, which never reaches the response, and says whether a retry can help.</summary>
    /// <param name="operation"><c>create</c> or <c>update</c>.</param>
    public static ConnectionStoreException NotSaved(ILogger logger, string connectionName, string operation, Exception exception)
    {
        var retryable = exception is not SecretStoreConfigurationException;
        logger.LogError(exception,
            "Could not {Operation} connection '{ConnectionName}': a store failed before the change was confirmed saved. Retryable: {Retryable}.",
            operation, connectionName, retryable);
        return new ConnectionStoreException(
            connectionName,
            retryable
                ? $"Connection '{connectionName}' may not have been {operation}d: the connection or secret store failed before the change was confirmed saved. Retry; if the retry reports a credential secret name as taken, use a different connection name or bind an existing secret."
                : $"Connection '{connectionName}' was not {operation}d: the secret store cannot hold its credentials as configured. Retrying will not help; the secret store configuration must be fixed.",
            exception);
    }
}
