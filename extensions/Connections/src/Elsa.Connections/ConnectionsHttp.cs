using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Management.Update;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;

namespace Elsa.Connections;

/// <summary>What every Connections operation shares at the HTTP edge: tenant gate, body binding and error bodies.</summary>
internal static class ConnectionsHttp
{
    internal const string ConnectionsRoute = "/connections";
    internal const string ConnectionRoute = "/connections/{name}";

    // Listing connections is implied by Workflow Design's read permission, which that domain owns and contributes, or by
    // connections:manage, since whoever manages connections must see them. Connections does not reference the Workflow
    // Design API, so it names that permission here; an architecture test (EndpointSecurityTests) compares this with the
    // owner's declaration.
    internal const string WorkflowDesignRead = "workflows/design:read";

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    internal static async Task<T?> ReadBodyAsync<T>(HttpContext context) where T : class
    {
        try
        {
            var request = await JsonSerializer.DeserializeAsync<T>(context.Request.Body, JsonOptions, context.RequestAborted);
            if (request is not null)
                return request;
        }
        catch (JsonException)
        {
            await Results.BadRequest().ExecuteAsync(context);
            return null;
        }

        await Results.BadRequest().ExecuteAsync(context);
        return null;
    }

    internal static async ValueTask<string?> RequireTenantAsync(HttpContext context)
    {
        var tenantId = context.User.FindFirst(IdentityClaimTypes.TenantId)?.Value ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(tenantId))
            return tenantId;

        await Results.Forbid().ExecuteAsync(context);
        return null;
    }

    internal static string RouteName(HttpContext context) =>
        context.Request.RouteValues.TryGetValue("name", out var value) && value is string name ? name : string.Empty;

    internal static string? Value(IQueryCollection query, string key) =>
        query.TryGetValue(key, out var values) ? values.ToString() : null;

    internal static IResult Json(object value, int statusCode = StatusCodes.Status200OK) =>
        Results.Json(value, JsonOptions, contentType: "application/json", statusCode: statusCode);

    internal static IResult Error(string message, int statusCode) => Json(new { error = message }, statusCode);

    internal static async Task<bool> WriteMappedErrorAsync(HttpContext context, Exception exception)
    {
        switch (exception)
        {
            case ArgumentException argument:
                await Json(
                    new
                    {
                        error = argument.Message,
                        errors = argument.ParamName == "name"
                            ? new Dictionary<string, string[]> { ["name"] = [argument.Message] }
                            : null
                    },
                    StatusCodes.Status400BadRequest).ExecuteAsync(context);
                return true;
            case ConnectionConflictException conflict:
                await Error(conflict.Message, StatusCodes.Status409Conflict).ExecuteAsync(context);
                return true;
            case ConnectionCredentialWriteException or ConnectionStoreException:
                // 500, not 503: the cause may be a fault rather than an outage. A credential write failed after the update
                // committed, so the caller should not blindly retry it; a store failure means the change is not confirmed
                // saved, and its message says whether a retry can help. Either message names only the connection and its fields: the
                // operation logs the store's failure, which never reaches the response.
                await Error(exception.Message, StatusCodes.Status500InternalServerError).ExecuteAsync(context);
                return true;
            case ConnectionUnavailableException unavailable when string.Equals(unavailable.Code, ConnectionFaultCodes.Forbidden, StringComparison.Ordinal):
                await Error(unavailable.Message, StatusCodes.Status403Forbidden).ExecuteAsync(context);
                return true;
            default:
                return false;
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = Elsa.Serialization.Core.JsonBaseline.CreateCopy();
        Elsa.Serialization.Core.StrictDateTimeConverters.Configure(options, apiMode: true);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver();
        options.MakeReadOnly();
        return options;
    }
}
