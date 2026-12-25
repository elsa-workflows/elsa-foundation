using System.Collections;
using Elsa.Http.Core;
using Elsa.Http.Core.Contracts;
using Elsa.Http.Core.Models;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Http.Contracts;
using Elsa.Workflows.Runtime.Http.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Http.Tests;

/// <summary>A list of routes that counts its refreshes and can fail one.</summary>
internal sealed class FakeRouteTable : IRouteTable
{
    private List<HttpRouteData> _routes = [];

    public IReadOnlyList<string> RouteTemplates => _routes.Select(route => route.Route).ToArray();
    public int RefreshCount { get; private set; }
    public bool FailNextRefresh { get; set; }

    public ValueTask Refresh(IEnumerable<HttpRouteData> routes)
    {
        if (FailNextRefresh)
        {
            FailNextRefresh = false;
            throw new InvalidOperationException("Simulated route-table refresh failure.");
        }

        RefreshCount++;
        _routes = [.. routes];
        return ValueTask.CompletedTask;
    }

    public ValueTask Add(string route) => throw new NotSupportedException();
    public ValueTask Add(HttpRouteData httpRouteData) => throw new NotSupportedException();
    public ValueTask Remove(string route) => throw new NotSupportedException();
    public ValueTask AddRange(IEnumerable<string> routes) => throw new NotSupportedException();
    public ValueTask RemoveRange(IEnumerable<string> routes) => throw new NotSupportedException();
    public ValueTask Refresh(IEnumerable<string> routes) => throw new NotSupportedException();
    public IEnumerator<HttpRouteData> GetEnumerator() => _routes.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The durable reservations every node shares. Pages hold one row, so readers must follow the continuation.</summary>
internal sealed class ReservedRoutes : IRuntimeIngressReservationReader, IPersistenceAccessContextAccessor
{
    public static readonly PersistenceScope Scope = new("physical-partition");
    private readonly SortedDictionary<string, RuntimeIngressReservation> _rows = new(StringComparer.Ordinal);

    public bool SupportsReservations => true;
    public bool FailNextRead { get; set; }
    public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(Scope);

    public void Reserve(string template, string method = "GET", string sourceAccess = "False", long revision = 1,
        string ownerKind = RuntimeIngressReservation.StandaloneTriggerOwner)
    {
        var id = $"{template}:{method}";
        _rows[id] = new(id, new(Scope, "tenant"), HttpEndpointRouting.StimulusType, $"hash:{id}", ownerKind, "trigger", revision, revision,
            new Dictionary<string, string>
            {
                [HttpEndpointRouting.TemplateMetadataKey] = template,
                [HttpEndpointRouting.MethodMetadataKey] = method.ToLowerInvariant(),
                [HttpEndpointRouting.AuthorizeMetadataKey] = sourceAccess
            });
    }

    public void Release(string template, string method = "GET") => _rows.Remove($"{template}:{method}");

    public ValueTask<RuntimeIngressReservationPage> ListInScopeAsync(PersistenceScope scope, RuntimeIngressReservationQuery query,
        CancellationToken cancellationToken = default)
    {
        if (FailNextRead)
        {
            FailNextRead = false;
            throw new InvalidOperationException("Simulated reservation read failure.");
        }

        var rows = _rows.Values
            .Where(row => row.Scope.Persistence == scope && string.CompareOrdinal(row.ReservationId, query.After) > 0)
            .Take(2)
            .ToArray();
        return ValueTask.FromResult(new RuntimeIngressReservationPage(rows.Take(1).ToArray(), rows.Length > 1 ? rows[0].ReservationId : null));
    }

    public ValueTask<RuntimeIngressReservation?> FindAsync(TriggerScope scope, string stimulusType, string stimulusHash,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<RuntimeIngressReservationPage> ListAsync(TriggerScope scope, RuntimeIngressReservationQuery query,
        CancellationToken cancellationToken = default) => throw new NotSupportedException("Route projection has no tenant to ask for.");
}

internal static class Synchronizers
{
    public static HttpEndpointRouteTableSynchronizer Build(ReservedRoutes reserved, IRouteTable routeTable) =>
        Build(new HttpEndpointRoutesResolver(reserved, reserved), routeTable);

    public static HttpEndpointRouteTableSynchronizer Build(IHttpEndpointRoutesResolver resolver, IRouteTable routeTable)
    {
        var services = new ServiceCollection();
        services.AddSingleton(resolver);
        services.AddSingleton(routeTable);
        return new HttpEndpointRouteTableSynchronizer(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());
    }
}
