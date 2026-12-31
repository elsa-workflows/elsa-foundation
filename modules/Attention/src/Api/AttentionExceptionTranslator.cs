using Elsa.Attention.Core;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Attention.Api;

internal sealed class AttentionExceptionTranslator : IEndpointExceptionTranslator
{
    public EndpointProblem? Translate(Exception exception) => exception is AttentionQueryException
        ? EndpointProblem.General(StatusCodes.Status400BadRequest, exception.Message)
        : null;
}
