using Elsa.PacedCalls.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.PacedCalls.Api;

internal static class PacedCallsApi
{
    public const string OwnerId = "Elsa.PacedCalls.Api";

    public static void MapPacedCallsApi(IEndpointRouteBuilder endpoints) =>
        endpoints.MapEndpointGroup(OwnerId, PacedCallsJsonContext.WireContext, jsonContentType: "application/json")
            .MapEndpointsFrom(typeof(PacedCallsApi).Assembly);
}

/// <summary>A request that can't be carried out, with the answer for the caller.</summary>
internal sealed class PacedCallsApiException(int status, string message) : Exception(message)
{
    public int Status => status;

    public static PacedCallsApiException NoSuchEndpoint(string name) => new(StatusCodes.Status404NotFound, $"The endpoint '{name}' never got a call.");
}

internal sealed class PacedCallsExceptionTranslator : IEndpointExceptionTranslator
{
    public EndpointProblem? Translate(Exception exception) =>
        exception is PacedCallsApiException error ? EndpointProblem.General(error.Status, error.Message) : null;
}
