using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.Sqlite;

public sealed partial class SqliteEmbeddedFoundation
{

    /// <summary>Binds trusted Event registration and relay to the selected file and tenant.</summary>
    public IEventStartAdmissions BindEventStarts(Contract.BoundScope scope) => new BoundEventStarts(EventStarts, scope);

    private sealed class BoundEventStarts(SqliteEmbeddedHosting.SqliteDirectRequests requests, Contract.BoundScope scope) : IOrderedEventStartAdmissions
    {
        public Task<EventRegistrationResult> ApplyAsync(string slot, long revision, IReadOnlyList<EventStartRegistration> registrations, CancellationToken cancellationToken) =>
            requests.ApplyEventStartsAsync(scope, slot, revision, registrations, cancellationToken);

        public Task<IReadOnlyList<EventStartTarget>> ListAsync(string? after, CancellationToken cancellationToken) =>
            requests.ListEventStartsAsync(scope, after, cancellationToken);

        public Task<long> ReadPendingTailAsync(CancellationToken cancellationToken) =>
            requests.ReadEventStartTailAsync(scope, cancellationToken);

        public Task<IReadOnlyList<EventStartScanItem>> ReadPendingPageAsync(long after, long through, int limit, CancellationToken cancellationToken) =>
            requests.ReadEventStartPageAsync(scope, after, through, limit, cancellationToken);

        public Task<Contract.Admission> AdmitAsync(string target, Func<EventStartTarget, ActorCore.StartSpec> start,
            ProtectRootStartAsync protect, CancellationToken cancellationToken) =>
            requests.AdmitEventStartAsync(scope, target, start, protect, cancellationToken);

        public Task<int> PruneSettledAsync(CancellationToken cancellationToken) =>
            requests.PruneSettledEventStartsAsync(scope, cancellationToken);

        public Task<bool> ConfirmDrainedAsync(string slot, long revision, CancellationToken cancellationToken) =>
            requests.ConfirmEventStartRegistrationDrainedAsync(scope, slot, revision, cancellationToken);
    }
}
