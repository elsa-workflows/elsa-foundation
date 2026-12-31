using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.List;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Secrets;

/// <summary>Answers what the caller can act on. Anything else stays a 500 that says nothing about the secret.</summary>
internal sealed class SecretsExceptionTranslator : IEndpointExceptionTranslator
{
    public EndpointProblem? Translate(Exception exception) => exception switch
    {
        AuthenticationRequiredException => EndpointProblem.General(StatusCodes.Status401Unauthorized, "Authentication is required."),
        PermissionDeniedException => EndpointProblem.General(StatusCodes.Status403Forbidden, "The operation is forbidden."),
        SecretInventoryUnavailableException => EndpointProblem.General(StatusCodes.Status403Forbidden, "Secrets browsing is not available."),
        InvalidSecretException => EndpointProblem.General(StatusCodes.Status400BadRequest, exception.Message),
        SecretNotFoundException => EndpointProblem.General(StatusCodes.Status404NotFound, exception.Message),
        SecretNameInUseException or SecretChangedException or SecretVersionConflictException =>
            EndpointProblem.General(StatusCodes.Status409Conflict, exception.Message),
        _ => null
    };
}
