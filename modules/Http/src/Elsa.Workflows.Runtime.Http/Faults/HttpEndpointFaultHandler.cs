using Elsa.Http.Core.Faults;
using Microsoft.AspNetCore.Http;

namespace Elsa.Workflows.Runtime.Http.Faults;

/// <summary>Answers a timed out or cancelled request with 408 and any other fault with 500.</summary>
internal sealed class HttpEndpointFaultHandler : IHttpEndpointFaultHandler
{
    /// <inheritdoc />
    public ValueTask HandleAsync(HttpEndpointFaultContext context)
    {
        context.HttpContext.Response.StatusCode = context.Exception is TimeoutException or OperationCanceledException
            ? StatusCodes.Status408RequestTimeout
            : StatusCodes.Status500InternalServerError;
        return ValueTask.CompletedTask;
    }
}
