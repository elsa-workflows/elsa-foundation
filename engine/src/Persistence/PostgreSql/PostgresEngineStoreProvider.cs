using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Persistence.PostgreSql;

/// <summary>Keeps the engine's state in a PostgreSQL database that several hosts can use.</summary>
/// <param name="migrate">Applies or checks the engine's migrations on a connection string.</param>
public sealed class PostgresEngineStoreProvider(Func<string, CancellationToken, Task> migrate) : IEngineStoreProvider
{
    /// <summary>The name that selects PostgreSQL.</summary>
    public const string ProviderName = "PostgreSQL";

    public string Name => ProviderName;

    public IEngineStore Create(EngineStoreHost host) => new Store(migrate, host);

    private sealed class Store : ITransactionSharingEngineStore
    {
        private readonly Func<string, CancellationToken, Task> _migrate;
        private readonly EngineStoreHost _host;
        // The host's owners share its limits, so their number does not change what a tenant gets.
        private readonly RootAdmissionPressure _pressure;
        // Until a connection is bound, contexts serve capability reads only and never connect.
        private DbContextOptions<EngineDb> _options = new DbContextOptionsBuilder<EngineDb>().UseNpgsql().Options;
        private PostgresDirectRequests? _requests;
        private ProtectRootStartAsync? _protectRootStart;

        public Store(Func<string, CancellationToken, Task> migrate, EngineStoreHost host) =>
            (_migrate, _host, _pressure) = (migrate, host, RootAdmissionPressure.CreateDefault(host.TenantRequestsPerSecond));

        public bool TakesSeveralHosts => true;
        public string? ConnectionString { get; private set; }

        public void UseConnection(string connectionString)
        {
            if (ConnectionString is not null) throw new InvalidOperationException("The PostgreSQL engine store has a connection string already.");
            ConnectionString = connectionString;
            _options = new DbContextOptionsBuilder<EngineDb>().UseNpgsql(connectionString).Options;
        }

        private EngineDb OpenDatabase() =>
            PostgresPreviewHosting.CreateShippedContext(_options, _host.ActorType, _host.PublisherScope);

        private PostgresDirectRequests Requests => _requests ??
            throw new InvalidOperationException("Install the PostgreSQL engine store before opening it.");

        public async Task PrepareAsync(CancellationToken token)
        {
            await _migrate(ConnectionString ?? throw new InvalidOperationException("The PostgreSQL engine store has no connection string."), token);
            await using var db = OpenDatabase();
            await EfStore.PrepareMigratedStoreAsync(db, Elsa.Workflows.Engine.Partitions.Defaults.ServerPartitions, token);
        }

        public async Task InstallAsync(ProtectRootStartAsync protectRootStart, CancellationToken token)
        {
            await PrepareAsync(token);
            _protectRootStart = protectRootStart;
            _requests ??= CreateRequests(_host.Node, protectRootStart);
        }

        private PostgresDirectRequests CreateRequests(string node, ProtectRootStartAsync protectRootStart) =>
            PostgresPreviewHosting.CreateRequests(OpenDatabase, node, _host.ActorType, deduplicationWindow: null, _pressure, protectRootStart);

        public ValueTask<long> ReadClockAsync(CancellationToken token) => Requests.ReadClockAsync(token);

        public async ValueTask<EngineStoreAccess> OpenAsync(CancellationToken token)
        {
            var foundation = await PostgresPreviewHosting.OpenFoundationAsync(OpenDatabase, _host.ActorType, Requests, cancellationToken: token);
            return new(foundation, foundation, foundation);
        }

        public async Task<IIngress> OpenOperatorsAsync(Func<BoundScope, ActorRef, string, bool> authorize, CancellationToken token) =>
            await PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(OpenDatabase, _host.ActorType, authorize, Requests,
                cancellationToken: token);

        public IProtectedRootStarts BindPublishedStarts(BoundScope scope) => Requests.BindProtectedRootStarts(scope);

        public TimeSpan PublishedStartDeduplicationWindow => Requests.DeduplicationWindow;

        public IProtectedRootStarts BindAtomicPublishedStarts(BoundScope scope, ProtectAndAdmitRootStartAsync protect) =>
            Requests.BindAtomicPublishedStarts(scope, protect);

        public IPreparedRootStartHandoff BindPreparedStarts(BoundScope scope) =>
            PostgresPreviewHosting.BindPreparedRootStartQualification(OpenDatabase, Requests, scope);

        public Task<RootStartProof> ConfirmPreparedStartAsync(BoundScope scope, ActorRef actor, string issuance, CancellationToken token) =>
            PostgresPreviewHosting.ConfirmPreparedStartAsync(OpenDatabase, scope, actor, issuance, token);

        public Task<int> PrunePreparedStartsAsync(BoundScope scope, CancellationToken token) =>
            PostgresPreviewHosting.PrunePreparedStartsAsync(OpenDatabase, scope, token);

        public ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(BoundScope scope, ActorRef actor, string issuance,
            CancellationToken token) => PostgresPreviewHostedService.ConfirmChildBirthAsync(OpenDatabase, scope, actor, issuance, token);

        public Task<ActorRef?> ClaimExclusiveKeyAsync(BoundScope scope, ActorRef actor, string exclusiveKey, CancellationToken token) =>
            Requests.ClaimExclusiveKeyAsync(scope, actor, exclusiveKey, token);

        public IEventStartAdmissions BindEventStarts(BoundScope scope) => PostgresPreviewHosting.BindEventStarts(OpenDatabase, scope, Requests);

        public IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope) =>
            PostgresPreviewHosting.BindAuthoredStandaloneEvents(OpenDatabase, scope);

        public IScheduleRootControls BindScheduleControls() => PostgresPreviewHosting.BindScheduleControls(OpenDatabase, _host.ScheduleActorType);

        public async ValueTask<IScheduleOccurrenceAdmissions> OpenScheduleOccurrencesAsync(BoundScope scope, CancellationToken token) =>
            await PostgresPreviewHosting.OpenScheduleOccurrencesAsync(OpenDatabase, scope, _host.ActorType, _host.ScheduleActorType, Requests, token);

        private ValueTask<bool> MatchesScheduleAsync(WorkerJobIdentity job, ActorRef reference, JobSchedule schedule, CancellationToken token) =>
            new(new RootSchedules(new AdmissionStore(OpenDatabase), _host.ScheduleActorType)
                .OwnsJobAsync(job, reference.Id, schedule, token));

        public IEngineOwner CreateOwner(EngineOwnerSettings settings)
        {
            var logger = settings.Logs.CreateLogger<PostgresPreviewHostedService>();
            _pressure.Brake.Changed = (behind, wait) =>
            {
                if (behind)
                    logger.LogWarning("A new workflow would wait {Wait} on this host before it begins. Until the host has caught up, new starts for it " +
                        "are refused as NodeBusy. Timers, schedules, events and running workflows are not held back.", wait);
                else logger.LogInformation("This host has caught up. It takes new workflow starts again.");
            };
            var workers = JobWorkers.Create(settings.Jobs, _host.ScheduleActorType, MatchesScheduleAsync);
            // Each further owner is a node of its own: own name, own lease, own partitions, own request edge.
            var owners = new List<IEngineNode> { Create(_host.Node, Requests) };
            for (var index = 1; index < settings.InlineStarts.CommitOwners; index++)
            {
                var node = $"{_host.Node}-local-{index}";
                owners.Add(Create(node, CreateRequests(node, _protectRootStart!)));
            }
            return new LocalOwners(owners, workers);

            PostgresPreviewHostedService Create(string node, PostgresDirectRequests requests) =>
                new(OpenDatabase, node, settings.Actor, settings.EndProcess, logger: logger, requests: requests,
                    auxiliaryActor: settings.Schedule, protectChildBirths: settings.ProtectChildBirths, inlineStarts: settings.InlineStarts)
                {
                    JobWorkers = workers
                };
        }
    }
}
