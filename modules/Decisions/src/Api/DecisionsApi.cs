using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Elsa.Decisions.Core;
using Elsa.Api.AspNetCore;
using Elsa.Decisions.Design;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using MinimalEndpoints;

namespace Elsa.Decisions.Api;

/// <summary>Maps Decisions operations through the host's normal endpoint catalog and authorization policies.</summary>
public static class DecisionsApi
{
    private static JsonSerializerOptions Json => DecisionsJsonContext.WireContext.Options;

    public static void MapDecisionsApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapEndpointGroup("Elsa.Decisions.Api", DecisionsJsonContext.WireContext, jsonContentType: "application/json");
        void Map(string method, string path, string name, string permission, Type? response, Func<HttpContext, IDecisionAdministration, DecisionCaller, Task<object?>> action)
        {
            api.MapUnboundOperation(method, "/decisions" + path, name, response, StatusCodes.Status200OK, null,
                context => HandleAsync(context, action), containFailures: false).RequirePermission(permission);
        }

        Map("GET", "", "DecisionsList", DecisionPermissions.Read, typeof(DecisionAssetsResponse),
            async (context, service, caller) => new DecisionAssetsResponse(await service.ListAsync(caller, context.RequestAborted)));
        Map("GET", "/recycle-bin", "DecisionsRecycleBin", DecisionPermissions.Read, typeof(DecisionAssetsResponse),
            async (context, service, caller) => new DecisionAssetsResponse(await service.RecycleBinAsync(caller, context.RequestAborted)));
        Map("POST", "", "DecisionsCreate", DecisionPermissions.Manage, typeof(DecisionAssetView),
            async (context, service, caller) => await service.SaveAsync(caller, null, await ReadBodyAsync<SaveDecisionRequest>(context), context.RequestAborted));
        Map("GET", "/{id}", "DecisionsGet", DecisionPermissions.Read, typeof(DecisionAssetView),
            async (context, service, caller) => await service.GetAsync(caller, Id(context), context.RequestAborted));
        Map("PUT", "/{id}", "DecisionsUpdate", DecisionPermissions.Manage, typeof(DecisionAssetView),
            async (context, service, caller) => await service.SaveAsync(caller, Id(context), await ReadBodyAsync<SaveDecisionRequest>(context), context.RequestAborted));
        Map("POST", "/{id}/validate", "DecisionsValidate", DecisionPermissions.Manage, typeof(DecisionValidation),
            async (context, service, caller) => await service.ValidateAsync(caller, Id(context), await ReadBodyAsync<ValidateDecisionRequest>(context), context.RequestAborted));
        Map("POST", "/{id}/publish", "DecisionsPublish", DecisionPermissions.Publish, typeof(DecisionVersionView),
            async (context, service, caller) => await service.PublishAsync(caller, Id(context), await ReadBodyAsync<PublishDecisionRequest>(context), context.RequestAborted));
        Map("POST", "/{id}/unpublish", "DecisionsUnpublish", DecisionPermissions.Publish, typeof(DecisionWriteConfirmation),
            async (context, service, caller) => await service.UnpublishAsync(caller, Id(context), await ReadBodyAsync<DecisionLifecycleRequest>(context), context.RequestAborted));
        Map("POST", "/{id}/recycle", "DecisionsRecycle", DecisionPermissions.Manage, typeof(DecisionWriteConfirmation),
            async (context, service, caller) => await service.RecycleAsync(caller, Id(context), await ReadBodyAsync<DecisionLifecycleRequest>(context), context.RequestAborted));
        Map("POST", "/{id}/restore", "DecisionsRestore", DecisionPermissions.Manage, typeof(DecisionWriteConfirmation),
            async (context, service, caller) => await service.RestoreAsync(caller, Id(context), await ReadBodyAsync<DecisionLifecycleRequest>(context), context.RequestAborted));
        Map("POST", "/{id}/purge", "DecisionsPurge", DecisionPermissions.Manage, typeof(DecisionWriteConfirmation),
            async (context, service, caller) => await service.PurgeAsync(caller, Id(context), await ReadBodyAsync<DecisionLifecycleRequest>(context), context.RequestAborted));
        Map("GET", "/{id}/versions", "DecisionVersions", DecisionPermissions.Read, typeof(DecisionVersionsResponse),
            async (context, service, caller) => new DecisionVersionsResponse(await service.VersionsAsync(caller, Id(context), context.RequestAborted)));
        Map("GET", "/{id}/versions/{versionId}", "DecisionVersion", DecisionPermissions.Read, typeof(DecisionVersionView),
            async (context, service, caller) => await service.GetVersionAsync(caller, new DecisionVersionReference(Id(context), Route(context, "versionId")), context.RequestAborted));
        Map("POST", "/{id}/clone-to-draft", "DecisionsClone", DecisionPermissions.Manage, typeof(DecisionAssetView),
            async (context, service, caller) => await service.CloneAsync(caller, Id(context), await ReadBodyAsync<CloneDecisionRequest>(context), context.RequestAborted));
        Map("POST", "/{id}/evaluate", "DecisionsEvaluate", DecisionPermissions.Evaluate, typeof(DecisionEvaluation),
            async (context, service, caller) => await service.EvaluateAsync(caller, Id(context), await ReadBodyAsync<EvaluateDecisionRequest>(context), context.RequestAborted));
        Map("GET", "/{id}/export", "DecisionsExport", DecisionPermissions.Source, null, async (context, service, caller) =>
        {
            var xml = await service.ExportAsync(caller, Id(context), context.Request.Query["versionId"].FirstOrDefault(), context.RequestAborted);
            context.Response.ContentType = "application/xml; charset=utf-8";
            context.Response.Headers.ContentDisposition = "attachment; filename=decision.dmn";
            await context.Response.WriteAsync(xml, context.RequestAborted);
            return null;
        });
        Map("GET", "/{id}/cases", "DecisionCases", DecisionPermissions.Test, typeof(DecisionCasesResponse),
            async (context, service, caller) => new DecisionCasesResponse(await service.CasesAsync(caller, Id(context), context.RequestAborted)));
        Map("POST", "/{id}/cases", "DecisionCaseCreate", DecisionPermissions.Test, typeof(DecisionCaseView),
            async (context, service, caller) => await service.SaveCaseAsync(caller, Id(context), null, await ReadBodyAsync<SaveDecisionCaseRequest>(context), context.RequestAborted));
        Map("PUT", "/{id}/cases/{caseId}", "DecisionCaseUpdate", DecisionPermissions.Test, typeof(DecisionCaseView),
            async (context, service, caller) => await service.SaveCaseAsync(caller, Id(context), Route(context, "caseId"), await ReadBodyAsync<SaveDecisionCaseRequest>(context), context.RequestAborted));
        Map("DELETE", "/{id}/cases/{caseId}", "DecisionCaseDelete", DecisionPermissions.Test, null, async (context, service, caller) =>
        {
            await service.DeleteCaseAsync(caller, Id(context), Route(context, "caseId"), Query(context, "operationId"), Query(context, "expectedRevision"), context.RequestAborted);
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return null;
        });
        Map("POST", "/{id}/test", "DecisionTest", DecisionPermissions.Test, typeof(DecisionTestReceipt),
            async (context, service, caller) => await service.TestAsync(caller, Id(context), await ReadBodyAsync<TestDecisionRequest>(context), context.RequestAborted));
        Map("GET", "/{id}/runs", "DecisionRuns", DecisionPermissions.History, typeof(DecisionRunsResponse),
            async (context, service, caller) => new DecisionRunsResponse(await service.RunsAsync(caller, Id(context), context.RequestAborted)));
        Map("GET", "/{id}/runs/{runId}", "DecisionRun", DecisionPermissions.History, typeof(DecisionTestReceipt),
            async (context, service, caller) => await service.GetRunAsync(caller, new DecisionTestRunReference(Id(context), Route(context, "runId")), context.RequestAborted));
        Map("DELETE", "/{id}/runs/{runId}", "DecisionRunDelete", DecisionPermissions.History, null, async (context, service, caller) =>
        {
            await service.DeleteRunAsync(caller, new DecisionTestRunReference(Id(context), Route(context, "runId")), Query(context, "operationId"), context.RequestAborted);
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return null;
        });
    }

    internal static DecisionCaller? Caller(ClaimsPrincipal principal, NormalizedPrincipalValidator validator)
    {
        if (!validator.TryGetNormalizedPrincipal(principal, out var normalized)) return null;
        var tenants = normalized.FindAll(IdentityClaimTypes.TenantId).ToArray();
        var users = normalized.FindAll(IdentityClaimTypes.UserId).ToArray();
        if (tenants.Length != 1 || users.Length != 1 || string.IsNullOrWhiteSpace(tenants[0].Value) ||
            string.IsNullOrWhiteSpace(users[0].Value) || tenants[0].Value.Length > 256 || users[0].Value.Length > 128) return null;
        return new(tenants[0].Value, users[0].Value);
    }

    private static async Task HandleAsync(HttpContext context, Func<HttpContext, IDecisionAdministration, DecisionCaller, Task<object?>> action)
    {
        try
        {
            var validator = context.RequestServices.GetRequiredService<NormalizedPrincipalValidator>();
            var caller = Caller(context.User, validator)
                ?? throw new DecisionDesignException(context.User.Identity?.IsAuthenticated == true ? "forbidden" : "unauthenticated",
                    "A trusted tenant identity is required.");
            var service = context.RequestServices.GetRequiredService<IDecisionAdministration>();
            var response = await action(context, service, caller);
            if (response is not null)
                await context.Response.WriteAsJsonAsync(response, response.GetType(), Json, "application/json", context.RequestAborted);
        }
        catch (PermissionDeniedException)
        {
            context.Response.StatusCode = 403;
            await context.Response.WriteAsJsonAsync(new DecisionProblem("forbidden", "The requested decision operation is not permitted."), Json, context.RequestAborted);
        }
        catch (AuthenticationRequiredException)
        {
            context.Response.StatusCode = 401;
            await context.Response.WriteAsJsonAsync(new DecisionProblem("unauthenticated", "A trusted tenant identity is required."), Json, context.RequestAborted);
        }
        catch (DecisionDesignException exception)
        {
            context.Response.StatusCode = exception.Code switch
            {
                "unauthenticated" => 401,
                "forbidden" => 403,
                "not-found" => 404,
                "conflict" => 409,
                "unavailable" or "corrupt" => 503,
                _ => 400
            };
            await context.Response.WriteAsJsonAsync(new DecisionProblem(exception.Code, exception.Message, exception.Diagnostics), Json, context.RequestAborted);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException or BadHttpRequestException)
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new DecisionProblem("invalid", "The decision request is malformed or unsupported."), Json, context.RequestAborted);
        }
    }

    private static async Task<T> ReadBodyAsync<T>(HttpContext context)
    {
        const int maximum = 2 * 1024 * 1024;
        if (context.Request.ContentLength > maximum)
            throw new DecisionDesignException("invalid", "The request exceeds its supported size.");
        using var stream = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) > 0)
        {
            if (stream.Length + count > maximum)
                throw new DecisionDesignException("invalid", "The request exceeds its supported size.");
            await stream.WriteAsync(buffer.AsMemory(0, count), context.RequestAborted);
        }
        stream.Position = 0;
        return await JsonSerializer.DeserializeAsync<T>(stream, Json, context.RequestAborted) ?? throw new DecisionDesignException("invalid", "A request body is required.");
    }

    private static string Id(HttpContext context) => Route(context, "id");
    private static string Route(HttpContext context, string key) => context.Request.RouteValues[key]?.ToString() ?? throw new DecisionDesignException("invalid", "A resource identity is required.");
    private static string Query(HttpContext context, string key) => context.Request.Query[key].FirstOrDefault() ?? throw new DecisionDesignException("invalid", "A revision or operation identity is required.");
}

public sealed record DecisionAssetsResponse(IReadOnlyList<DecisionAssetView> Items);
public sealed record DecisionVersionsResponse(IReadOnlyList<DecisionVersionView> Items);
public sealed record DecisionCasesResponse(IReadOnlyList<DecisionCaseView> Items);
public sealed record DecisionRunsResponse(IReadOnlyList<DecisionTestReceipt> Items);
public sealed record DecisionProblem(string Code, string Message, IReadOnlyList<DecisionDiagnostic>? Diagnostics = null);
