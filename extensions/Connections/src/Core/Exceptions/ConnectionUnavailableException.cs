using Elsa.Connections.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Connections.Core.Exceptions;

/// <summary>
/// Typed runtime fault when a referenced connection is missing, the wrong type, revoked, or in
/// <see cref="ConnectionStatuses.NeedsAuthorization"/>. Generic retry strategies must not retry it.
/// The activity fault recorder reads retryability and the failure code through
/// <see cref="IRuntimeFaultClassification"/>. A workflow connection applicator also throws it, with
/// <see cref="ConnectionFaultCodes.NotAdmitted"/>, for a run whose connection admission is closed (a run of another
/// tenant): the connection is fine, but that run is not allowed to use it (spec 1260).
/// </summary>
public sealed class ConnectionUnavailableException : Exception, IRuntimeFaultClassification
{
    public ConnectionUnavailableException(string connectionName, string code, string message)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionName);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ConnectionName = connectionName;
        Code = code;
    }

    public string ConnectionName { get; }

    public string Code { get; }

    public bool IsRetryable => false;

    string? IRuntimeFaultClassification.FailureCode => Code;
}
