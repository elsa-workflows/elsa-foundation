using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.PostgreSql;

public static partial class PostgresPreviewHosting
{

    /// <summary>Binds trusted Event registration and relay to the selected database and tenant.</summary>
    public static IEventStartAdmissions BindEventStarts(Func<EngineDb> create, Contract.BoundScope scope, PostgresDirectRequests? requests = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(scope);
        requests?.RequireSharedStore(create);
        using var db = create();
        return new EventStarts(new RootAdmission(create, TimeSpan.Zero, pressure: requests?.Pressure, wake: requests?.Wake), scope.Tenant);
    }

    private sealed class EventStarts(RootAdmission admission, string tenant) : IOrderedEventStartAdmissions
    {
        public Task<EventRegistrationResult> ApplyAsync(string slot, long revision, IReadOnlyList<EventStartRegistration> registrations, CancellationToken cancellationToken) =>
            admission.ApplyEventStartsAsync(tenant, slot, revision, registrations, cancellationToken);

        public Task<IReadOnlyList<EventStartTarget>> ListAsync(string? after, CancellationToken cancellationToken) =>
            admission.ListEventStartsAsync(tenant, after, cancellationToken);

        public Task<long> ReadPendingTailAsync(CancellationToken cancellationToken) =>
            admission.ReadEventStartTailAsync(tenant, cancellationToken);

        public Task<IReadOnlyList<EventStartScanItem>> ReadPendingPageAsync(long after, long through, int limit, CancellationToken cancellationToken) =>
            admission.ReadEventStartPageAsync(tenant, after, through, limit, cancellationToken);

        public Task<Contract.Admission> AdmitAsync(string target, Func<EventStartTarget, Contract.StartSpec> start,
            ProtectRootStartAsync protect, CancellationToken cancellationToken) =>
            admission.AdmitEventStartAsync(tenant, target, start, protect, cancellationToken);

        public Task<int> PruneSettledAsync(CancellationToken cancellationToken) =>
            admission.PruneSettledEventStartsAsync(tenant, cancellationToken);

        public Task<bool> ConfirmDrainedAsync(string slot, long revision, CancellationToken cancellationToken) =>
            admission.ConfirmEventStartRegistrationDrainedAsync(tenant, slot, revision, cancellationToken);
    }
}
