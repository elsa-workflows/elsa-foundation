using Elsa.Secrets.Management.List;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.OpenApi;

namespace Elsa.Secrets;

/// <summary>What every Secrets operation shares at the HTTP edge: tenant gate, body binding and problem shapes.</summary>
internal static class SecretsHttp
{
    internal const string SecretsRoute = "/secrets";
    internal const string SecretRoute = "/secrets/{name}";
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    internal static async Task<T?> ReadBodyAsync<T>(HttpContext context) where T : class
    {
        try
        {
            var request = await JsonSerializer.DeserializeAsync<T>(context.Request.Body, JsonOptions, context.RequestAborted);
            if (request is not null)
                return request;
        }
        catch (JsonException exception)
        {
            await BindingProblem(context, exception).ExecuteAsync(context);
            return null;
        }

        await Results.BadRequest().ExecuteAsync(context);
        return null;
    }

    private static IResult BindingProblem(HttpContext context, JsonException exception)
    {
        var detail = exception.Path is null
            ? exception.Message
            : exception.Message.Replace($" Path: {exception.Path} |", "", StringComparison.Ordinal);
        var name = exception.Path?.TrimStart('$', '.').Split(['.', '['], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? "generalErrors";
        return Results.Problem(
            detail: detail,
            instance: context.Request.Path,
            statusCode: StatusCodes.Status400BadRequest,
            title: "Bad Request",
            type: "https://www.rfc-editor.org/rfc/rfc7231#section-6.5.1",
            extensions: new Dictionary<string, object?>
            {
                ["errors"] = new[] { new { name, reason = detail } },
                ["traceId"] = context.TraceIdentifier
            });
    }

    private static bool TryGetTenant(ClaimsPrincipal principal, out string tenantId)
    {
        tenantId = principal.FindFirst(IdentityClaimTypes.TenantId)?.Value ?? string.Empty;
        return !string.IsNullOrWhiteSpace(tenantId);
    }

    internal static async ValueTask<string?> RequireTenantAsync(HttpContext context)
    {
        if (TryGetTenant(context.User, out var tenantId))
            return tenantId;

        await Results.Forbid().ExecuteAsync(context);
        return null;
    }

    internal static string RouteName(HttpContext context) =>
        context.Request.RouteValues.TryGetValue("name", out var value) && value is string name ? name : string.Empty;

    internal static IResult Json(object value, int statusCode = StatusCodes.Status200OK, string contentType = "application/json") =>
        Results.Json(value, JsonOptions, contentType, statusCode);

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = Elsa.Serialization.Core.JsonBaseline.CreateCopy();
        Elsa.Serialization.Core.StrictDateTimeConverters.Configure(options, apiMode: true);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));

        // These options are shared by every request, so they are frozen up front. Left mutable,
        // Results.Json lazily assigns a resolver on first use, and that check-then-set races with
        // concurrent serialization and throws InvalidOperationException.
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver();
        options.MakeReadOnly();
        return options;
    }

    internal static async Task ConfigureLegacyOpenApiAsync(
        OpenApiOperation operation,
        Microsoft.AspNetCore.OpenApi.OpenApiOperationTransformerContext context,
        Type requestType,
        string[] contentTypes,
        CancellationToken cancellationToken)
    {
        // The consumed legacy document represents requests, including GET/DELETE, as bodies and omits
        // route/query parameters. Keep that non-standard shape until a separately approved contract change.
        operation.Parameters?.Clear();
        var schema = await context.GetOrCreateSchemaAsync(requestType, parameterDescription: null, cancellationToken);
        var document = context.Document ?? throw new InvalidOperationException("The OpenAPI document is unavailable.");
        var components = document.Components ??= new OpenApiComponents();
        var schemas = components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        if (requestType == typeof(SecretQuery) && schema.Properties is not null)
        {
            schema.Properties["status"] = new OpenApiSchema
            {
                OneOf =
                [
                    new OpenApiSchema { Type = JsonSchemaType.Null },
                    new OpenApiSchemaReference(nameof(SecretStatus), document)
                ]
            };
        }
        schemas[requestType.Name] = schema;
        var schemaReference = new OpenApiSchemaReference(requestType.Name, document);
        operation.RequestBody = new OpenApiRequestBody
        {
            Required = true,
            Content = contentTypes.ToDictionary(
                contentType => contentType,
                _ => new OpenApiMediaType { Schema = schemaReference },
                StringComparer.Ordinal)
        };
    }
}
