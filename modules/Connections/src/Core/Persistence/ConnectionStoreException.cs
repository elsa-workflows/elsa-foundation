using Elsa.Connections.Core.Management;

namespace Elsa.Connections.Core.Persistence;

/// <summary>
/// A connection or secret store could not complete an operation. The message is safe for the caller.
/// The original failure is available through <see cref="Exception.InnerException"/>.
/// A write may have committed before the failure. A lost race is a <see cref="ConnectionConflictException"/>.
/// The create and update operations explain in the message when retrying can help.
/// </summary>
public sealed class ConnectionStoreException : Exception
{
    public ConnectionStoreException(string? connectionName, string message, Exception innerException)
        : base(message, innerException)
    {
        if (connectionName is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionName);
        ConnectionName = connectionName;
    }

    /// <summary>The affected connection, or null for a query across connections.</summary>
    public string? ConnectionName { get; }
}
