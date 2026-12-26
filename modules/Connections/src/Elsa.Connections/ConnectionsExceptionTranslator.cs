using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Management;
using Elsa.Connections.Management.Update;
using Elsa.Connections.OAuth;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Connections;

internal sealed class ConnectionsExceptionTranslator : IEndpointExceptionTranslator
{
    public EndpointProblem? Translate(Exception exception) => exception switch
    {
        ArgumentException { ParamName: "name" } => new EndpointProblem(
            StatusCodes.Status400BadRequest,
            new Dictionary<string, string[]> { ["name"] = [exception.Message] }),
        ArgumentException or OAuthAuthorizationException => EndpointProblem.General(StatusCodes.Status400BadRequest, exception.Message),
        ConnectionUnavailableException { Code: ConnectionFaultCodes.Forbidden } =>
            EndpointProblem.General(StatusCodes.Status403Forbidden, exception.Message),
        ConnectionNotFoundException => EndpointProblem.General(StatusCodes.Status404NotFound, exception.Message),
        ConnectionConflictException => EndpointProblem.General(StatusCodes.Status409Conflict, exception.Message),
        // 500, not 503: the cause may be a fault rather than an outage. A credential write failed after the update
        // committed, so the caller should not blindly retry it; a store failure means the change is not confirmed saved,
        // and its message says whether a retry can help. Either message names only the connection and its fields: the
        // operation logs the store's failure, which never reaches the response.
        ConnectionCredentialWriteException or ConnectionStoreException =>
            EndpointProblem.General(StatusCodes.Status500InternalServerError, exception.Message),
        _ => null
    };
}
