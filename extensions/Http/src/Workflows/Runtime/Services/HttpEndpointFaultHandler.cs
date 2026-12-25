using Elsa.Http.Core.Contracts;
using Elsa.Http.Core.Models;
using Microsoft.AspNetCore.Http;

namespace Elsa.Workflows.Runtime.Http.Services;

/// <summary>Answers a timed out or cancelled request with 408 and any other fault with 500.</summary>
public sealed class HttpEndpointFaultHandler : IHttpEndpointFaultHandler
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
