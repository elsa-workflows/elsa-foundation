using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;
using System.Security.Claims;

namespace Elsa.Decisions.Api;

/// <summary>Maps Decisions operations through the host's normal endpoint catalog and authorization policies.</summary>
public static class DecisionsApi
{
    public static void MapDecisionsApi(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapEndpointGroup("Elsa.Decisions.Api", DecisionsJsonContext.WireContext, jsonContentType: "application/json")
            .MapEndpointsFrom(typeof(DecisionsApi).Assembly);

    internal static DecisionCaller? Caller(ClaimsPrincipal principal, NormalizedPrincipalValidator validator)
    {
        if (!validator.TryGetNormalizedPrincipal(principal, out var normalized)) return null;
        var tenants = normalized.FindAll(IdentityClaimTypes.TenantId).ToArray();
        var users = normalized.FindAll(IdentityClaimTypes.UserId).ToArray();
        if (tenants.Length != 1 || users.Length != 1 || string.IsNullOrWhiteSpace(tenants[0].Value) ||
            string.IsNullOrWhiteSpace(users[0].Value) || tenants[0].Value.Length > 256 || users[0].Value.Length > 128) return null;
        return new(tenants[0].Value, users[0].Value);
    }
}

public sealed record DecisionAssetsResponse(IReadOnlyList<DecisionAssetView> Items);
public sealed record DecisionVersionsResponse(IReadOnlyList<DecisionVersionView> Items);
public sealed record DecisionCasesResponse(IReadOnlyList<DecisionCaseView> Items);
public sealed record DecisionRunsResponse(IReadOnlyList<DecisionTestReceipt> Items);
public sealed record DecisionProblem(string Code, string Message, IReadOnlyList<DecisionDiagnostic>? Diagnostics = null);
