using Elsa.Connections.Core.Management.Update;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Connections.Management.Update;

/// <summary>Answers 500 for credentials that failed after the update was saved, and says which, also when the database was away.</summary>
/// <remarks>
/// The shared answer to an outage invites the caller to repeat the update. A repeat succeeds and hides that a replaced secret is still
/// active, so this answer has to come first, which a translator can't do.
/// </remarks>
internal sealed class ConnectionCredentialWriteFaultRenderer(IEndpointProblemWriter problems) : IEndpointFaultRenderer
{
    public async ValueTask<bool> TryWriteAsync(HttpContext context, Exception exception)
    {
        if (exception is not ConnectionCredentialWriteException failure) return false;
        await problems.WriteAsync(context, EndpointProblem.General(StatusCodes.Status500InternalServerError, failure.Message));
        return true;
    }
}
