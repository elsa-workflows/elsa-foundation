using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Management;
using Elsa.Connections.OAuth;
using Elsa.Foundation.Identity.Core.Authorization;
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
        AuthenticationRequiredException => EndpointProblem.General(StatusCodes.Status401Unauthorized, "Authentication is required."),
        PermissionDeniedException => EndpointProblem.General(StatusCodes.Status403Forbidden, "The operation is forbidden."),
        ConnectionUnavailableException { Code: ConnectionFaultCodes.Forbidden } =>
            EndpointProblem.General(StatusCodes.Status403Forbidden, exception.Message),
        ConnectionNotFoundException => EndpointProblem.General(StatusCodes.Status404NotFound, exception.Message),
        ConnectionConflictException => EndpointProblem.General(StatusCodes.Status409Conflict, exception.Message),
        // The change is not confirmed saved, and the message says whether a retry can help. It names only the connection and
        // its fields: the operation logs the store's failure, which never reaches the response.
        ConnectionStoreException =>
            EndpointProblem.General(StatusCodes.Status500InternalServerError, exception.Message),
        _ => null
    };
}
