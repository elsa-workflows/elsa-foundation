using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Microsoft.AspNetCore.Http;

namespace Elsa.Activities.Http.Services;

/// <summary>Writes an upload refusal the way Elsa 3 did when the matching outcome was not exposed (spec 1247 D5).</summary>
internal static class HttpEndpointUploadRefusalWriter
{
    public static async Task WriteAsync(HttpContext context, HttpEndpointUploadRejection rejection)
    {
        context.Response.StatusCode = rejection.StatusCode;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(
            JsonSerializer.Serialize(new { message = rejection.Message }, Elsa.Serialization.Core.JsonBaseline.Options),
            context.RequestAborted);
    }
}
