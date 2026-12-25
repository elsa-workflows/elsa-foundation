using Elsa.Http.Core.Routing;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Http.Contracts;

namespace Elsa.Workflows.Runtime.Http.Services;

/// <summary>
/// Reads the routes that standalone HTTP triggers reserved in this shell's persistence scope. A scope holds at most
/// one reservation per route and method, so every reservation becomes one route.
/// </summary>
/// <remarks>
/// The shell may run without a store for standalone triggers; it then has no routes. Request intake reads the
/// reservation again, so a change of response mode or source access needs no new route.
/// </remarks>
public sealed class HttpEndpointRoutesResolver(
    IRuntimeIngressReservationReader? reservations = null,
    IPersistenceAccessContextAccessor? access = null) : IHttpEndpointRoutesResolver
{
    public async ValueTask<IReadOnlyList<HttpRoute>> ResolveAsync(CancellationToken cancellationToken = default)
    {
        if (reservations?.SupportsReservations != true)
            return [];
        if (access?.Current.Scope is not { } scope || access.Current.AcrossScopes)
            throw new InvalidOperationException("Standalone HTTP route projection requires one trusted shell persistence scope.");

        var routes = new List<HttpRoute>();
        string? after = null;
        do
        {
            var page = await reservations.ListInScopeAsync(scope, new(HttpEndpointRouting.StimulusType, 100, after), cancellationToken);
            routes.AddRange(page.Items
                .Where(item => item.OwnerKind == RuntimeIngressReservation.StandaloneTriggerOwner)
                .Select(ToRoute));
            if (page.Next is not null && page.Next == after)
                throw new InvalidOperationException("Ingress reservation paging did not advance.");
            after = page.Next;
        } while (after is not null);

        return routes;
    }

    private static HttpRoute ToRoute(RuntimeIngressReservation reservation) => new(
        reservation.Metadata[HttpEndpointRouting.TemplateMetadataKey],
        reservation.Metadata[HttpEndpointRouting.MethodMetadataKey].ToUpperInvariant(),
        $"standalone trigger '{reservation.OwnerId}'");
}
