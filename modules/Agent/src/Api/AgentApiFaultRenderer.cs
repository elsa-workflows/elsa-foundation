using Elsa.Api.AspNetCore;
using Elsa.Persistence.Core;
using Elsa.Primitives.Exceptions;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Agent.Api;

/// <summary>Known refusals become plain problems; an unavailable connection never explains which check failed.</summary>
internal sealed class AgentApiFaultRenderer : IEndpointFaultRenderer
{
    public async ValueTask<bool> TryWriteAsync(HttpContext context, Exception exception)
    {
        // The shared answer says that the database is away.
        if (DatabaseFailures.IsTemporary(exception))
            return false;

        if (exception is SchemaWriteRefusedException refusal)
        {
            // Preserve the framework's actionable schema/dormancy metadata and stable refusal code.
            await new ElsaFallbackEndpointProblemWriter().WriteAsync(context, SchemaWriteRefusalProblem.For(refusal));
            return true;
        }
        if (exception is SourceRevisionException source)
        {
            var refusedStatus = source.Code switch
            {
                "not-found" => StatusCodes.Status404NotFound,
                "storage-unavailable" or "outcome-unknown" => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status409Conflict
            };
            await Results.Problem(statusCode: refusedStatus, title: "The Agent source operation was refused.",
                extensions: new Dictionary<string, object?> { ["code"] = source.Code }).ExecuteAsync(context);
            return true;
        }
        var (status, title) = exception switch
        {
            ArgumentException => (StatusCodes.Status422UnprocessableEntity, "The Agent source is invalid."),
            AgentModelUnavailableException => (StatusCodes.Status422UnprocessableEntity, "The selected model connection is unavailable for agents."),
            _ => (StatusCodes.Status500InternalServerError, "The agent operation failed.")
        };
        await Results.Problem(statusCode: status, title: title).ExecuteAsync(context);
        return true;
    }
}
