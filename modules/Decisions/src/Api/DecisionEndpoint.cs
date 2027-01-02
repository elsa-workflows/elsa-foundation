using Elsa.Decisions.Design;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;
using System.Text.Json;

namespace Elsa.Decisions.Api;

// Decisions binds a trusted caller before reading a bounded body and returns its existing DecisionProblem contract.
internal abstract class DecisionEndpoint : ApiEndpoint
{
    // Minimal Endpoints configures an uninitialized instance. Keep this metadata independent of constructor state.
    protected abstract string Operation { get; }
    protected virtual Type? ResponseType => null;
    protected virtual string? ContentType => null;

    protected static JsonSerializerOptions Json => DecisionsJsonContext.WireContext.Options;
    protected string DecisionId => Route("id");

    public sealed override void Configure(ApiEndpointOptions options)
    {
        options.Operation = Operation;
        options.ResponseType = ResponseType;
        options.SuccessStatus = ResponseType is null ? StatusCodes.Status204NoContent : StatusCodes.Status200OK;
        options.SuccessContentType = ContentType;
        options.ContainFailures = false;
    }

    public sealed override async Task HandleAsync(CancellationToken cancellationToken)
    {
        var context = HttpContext;
        try
        {
            var validator = context.RequestServices.GetRequiredService<NormalizedPrincipalValidator>();
            var caller = DecisionsApi.Caller(context.User, validator)
                ?? throw new DecisionDesignException(context.User.Identity?.IsAuthenticated == true ? "forbidden" : "unauthenticated",
                    "A trusted tenant identity is required.");
            var service = context.RequestServices.GetRequiredService<IDecisionAdministration>();
            await WriteResponseAsync(service, caller, cancellationToken);
            if (ResponseType is null)
                context.Response.StatusCode = StatusCodes.Status204NoContent;
        }
        catch (PermissionDeniedException)
        {
            await WriteProblemAsync(403, new("forbidden", "The requested decision operation is not permitted."),
                cancellationToken);
        }
        catch (AuthenticationRequiredException)
        {
            await WriteProblemAsync(401, new("unauthenticated", "A trusted tenant identity is required."),
                cancellationToken);
        }
        catch (DecisionDesignException exception)
        {
            var statusCode = exception.Code switch
            {
                "unauthenticated" => 401,
                "forbidden" => 403,
                "not-found" => 404,
                "conflict" => 409,
                "unavailable" or "corrupt" => 503,
                _ => 400
            };
            await WriteProblemAsync(statusCode, new(exception.Code, exception.Message, exception.Diagnostics), cancellationToken);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException or BadHttpRequestException)
        {
            await WriteProblemAsync(400, new("invalid", "The decision request is malformed or unsupported."),
                cancellationToken);
        }
    }

    private Task WriteProblemAsync(int statusCode, DecisionProblem problem, CancellationToken cancellationToken)
    {
        HttpContext.Response.StatusCode = statusCode;
        return HttpContext.Response.WriteAsJsonAsync(problem, Json, cancellationToken);
    }

    protected abstract Task WriteResponseAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken);

    protected string Route(string key) => HttpContext.Request.RouteValues[key]?.ToString()
        ?? throw new DecisionDesignException("invalid", "A resource identity is required.");

    protected string Query(string key) => HttpContext.Request.Query[key].FirstOrDefault()
        ?? throw new DecisionDesignException("invalid", "A revision or operation identity is required.");

    protected async Task<T> ReadBodyAsync<T>(CancellationToken cancellationToken)
    {
        const int maximum = 2 * 1024 * 1024;
        if (HttpContext.Request.ContentLength > maximum)
            throw new DecisionDesignException("invalid", "The request exceeds its supported size.");
        using var stream = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await HttpContext.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (stream.Length + count > maximum)
                throw new DecisionDesignException("invalid", "The request exceeds its supported size.");
            await stream.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }
        stream.Position = 0;
        return await JsonSerializer.DeserializeAsync<T>(stream, Json, cancellationToken)
            ?? throw new DecisionDesignException("invalid", "A request body is required.");
    }
}

internal abstract class DecisionJsonEndpoint<TResponse> : DecisionEndpoint
{
    protected sealed override Type ResponseType => typeof(TResponse);

    protected sealed override async Task WriteResponseAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var response = await ExecuteAsync(service, caller, cancellationToken);
        await HttpContext.Response.WriteAsJsonAsync(response, Json, "application/json", cancellationToken);
    }

    protected abstract Task<TResponse> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken);
}
