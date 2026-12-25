using System.Security.Cryptography;
using System.Text;
using Elsa.Http.Core;
using Elsa.Http.Core.Models;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Http.Contracts;
using Elsa.Workflows.Runtime.Http.Models;

namespace Elsa.Workflows.Runtime.Http.Services;

/// <summary>
/// Reads the routes that standalone HTTP triggers reserved in this shell's persistence scope. A scope holds at most
/// one reservation per route and method, so every reservation becomes one route.
/// </summary>
/// <remarks>
/// Routes stay relative to the endpoints' base path, which request intake strips before it consults the route table.
/// The shell may run without a store for standalone triggers; it then has no routes.
/// </remarks>
public sealed class HttpEndpointRoutesResolver(
    IRuntimeIngressReservationReader? reservations = null,
    IPersistenceAccessContextAccessor? access = null) : IHttpEndpointRoutesResolver
{
    public async ValueTask<HttpEndpointRouteSet> ResolveRouteSetAsync(CancellationToken cancellationToken = default)
    {
        var standalone = await ListReservationsAsync(cancellationToken);
        return new HttpEndpointRouteSet(standalone.Select(ToRoute).ToArray(), Fingerprint(standalone));
    }

    private async ValueTask<IReadOnlyList<RuntimeIngressReservation>> ListReservationsAsync(CancellationToken cancellationToken)
    {
        if (reservations?.SupportsReservations != true)
            return [];
        if (access?.Current.Scope is not { } scope || access.Current.AcrossScopes)
            throw new InvalidOperationException("Standalone HTTP route projection requires one trusted shell persistence scope.");

        var result = new List<RuntimeIngressReservation>();
        string? after = null;
        do
        {
            var page = await reservations.ListInScopeAsync(scope, new(HttpEndpointRouting.StimulusType, 100, after), cancellationToken);
            result.AddRange(page.Items.Where(item => item.OwnerKind == RuntimeIngressReservation.StandaloneTriggerOwner));
            if (page.Next is not null && page.Next == after)
                throw new InvalidOperationException("Ingress reservation paging did not advance.");
            after = page.Next;
        } while (after is not null);

        return result;
    }

    private static HttpRouteData ToRoute(RuntimeIngressReservation reservation)
    {
        var metadata = reservation.Metadata;
        // Same reading as request intake: anything but an explicit "false" needs an authenticated caller.
        var isPublic = bool.TryParse(metadata.GetValueOrDefault(HttpEndpointRouting.AuthorizeMetadataKey), out var authorize) && !authorize;

        return new HttpRouteData(metadata[HttpEndpointRouting.TemplateMetadataKey])
        {
            Methods = [metadata[HttpEndpointRouting.MethodMetadataKey].ToUpperInvariant()],
            Metadata =
            [
                isPublic
                    ? HttpRouteSecurityDispositionMetadata.Public("workflow-authored", "Workflow-authored HTTP endpoint does not require authorization.")
                    : HttpRouteSecurityDispositionMetadata.AuthenticatedPrincipal("Elsa.Http")
            ]
        };
    }

    // Covers the owner, revisions and metadata too, so a change of response mode or source access moves the
    // fingerprint even when the route stays the same.
    private static string Fingerprint(IEnumerable<RuntimeIngressReservation> standalone)
    {
        var identities = standalone
            .Select(reservation => Elsa.Serialization.Core.JsonHashInput.Hash(new
            {
                reservation.ReservationId,
                reservation.OwnerId,
                reservation.OwnerRevision,
                reservation.ConfigurationRevision,
                reservation.Scope,
                reservation.StimulusHash,
                Metadata = reservation.Metadata.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray()
            }))
            .Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', identities))));
    }
}
