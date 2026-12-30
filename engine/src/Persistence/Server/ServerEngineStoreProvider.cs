using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;
using System.Collections.Concurrent;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.Core.PostgreSql;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Persistence.Server;

/// <summary>Keeps the engine's state in a database server that several hosts can use: PostgreSQL, SQL Server or MySQL.</summary>
/// <param name="name">The database, by a name that every EF module accepts.</param>
/// <param name="migrate">Applies or checks the engine's migrations on a connection string.</param>
/// <param name="dataSources">The host's source of PostgreSQL connections, if it has one. Read when the store gets its connection string.</param>
public sealed class ServerEngineStoreProvider(string name, Func<string, CancellationToken, Task> migrate,
    Func<IPostgreSqlDataSources?>? dataSources = null) : IEngineStoreProvider
{
    public string Name => name;

    public IEngineStore Create(EngineStoreHost host) => new Store(name, migrate, dataSources, host);

    private sealed class Store : ITransactionSharingEngineStore
    {
        private readonly string _provider;
        private readonly Func<string, CancellationToken, Task> _migrate;
        private readonly Func<IPostgreSqlDataSources?>? _dataSources;
        private readonly EngineStoreHost _host;
        // The host's owners share its limits, so their number does not change what a tenant gets.
        private readonly RootAdmissionPressure _pressure;
        // The host's owners are nodes that reach each other without the database.
        private readonly LocalReplyNodes _localNodes = new();
        private DbContextOptions<EngineDb>? _options;
        private ServerDirectRequests? _requests;
        private ProtectRootStartAsync? _protectRootStart;

        public Store(string provider, Func<string, CancellationToken, Task> migrate, Func<IPostgreSqlDataSources?>? dataSources, EngineStoreHost host) =>
            (_provider, _migrate, _dataSources, _host, _pressure) =
                (provider, migrate, dataSources, host, RootAdmissionPressure.CreateDefault(host.TenantRequestsPerSecond, selectGroup: host.SelectGroup, groups: host.Groups));

        public bool TakesSeveralHosts => true;
        public string? ConnectionString { get; private set; }

        public void UseConnection(string connectionString)
        {
            if (ConnectionString is not null) throw new InvalidOperationException("The engine store has a connection string already.");
            ConnectionString = connectionString;
            var options = new DbContextOptionsBuilder<EngineDb>();
            // On MySQL the engine changes the idle limit of its sessions, so they can't come from the application's pool.
            var ownPool = EfRelationalProviderBinding.Normalize(_provider) == "mysql" ? ActorOwners.MySqlOwnerPool(connectionString) : connectionString;
            EfRelationalProviderBinding.Use(options, _provider, ownPool, EngineEfModule.HistoryTableName, dataSources: _dataSources?.Invoke());
            _options = options.Options;
        }

        private EngineDb OpenDatabase() => ServerHosting.CreateContext(
            _options ?? throw new InvalidOperationException("The engine store has no connection string."), _host.ActorType, _host.PublisherScope);

        private ServerDirectRequests Requests => _requests ??
            throw new InvalidOperationException("Install the engine store before opening it.");

        public async Task PrepareAsync(CancellationToken token)
        {
            await _migrate(ConnectionString ?? throw new InvalidOperationException("The engine store has no connection string."), token);
            await using var db = OpenDatabase();
            await db.PrepareMigratedStoreAsync(Defaults.ServerPartitions, token, _host.Groups.Select(group => group.Number).DefaultIfEmpty().Max());
        }

        public async Task InstallAsync(ProtectRootStartAsync protectRootStart, CancellationToken token)
        {
            await PrepareAsync(token);
            _protectRootStart = protectRootStart;
            _requests ??= CreateRequests(_host.Node, protectRootStart);
        }

        private ServerDirectRequests CreateRequests(string node, ProtectRootStartAsync protectRootStart) =>
            ServerHosting.CreateRequests(OpenDatabase, node, _host.ActorType, deduplicationWindow: null, _pressure, protectRootStart, _localNodes);

        public ValueTask<long> ReadClockAsync(CancellationToken token) => Requests.ReadClockAsync(token);

        public async ValueTask<EngineStoreAccess> OpenAsync(CancellationToken token)
        {
            var foundation = await ServerHosting.OpenFoundationAsync(OpenDatabase, _host.ActorType, Requests, cancellationToken: token);
            return new(foundation, foundation, foundation.RetentionPolicies);
        }

        public async Task<IIngress> OpenOperatorsAsync(Func<BoundScope, ActorRef, string, bool> authorize, CancellationToken token) =>
            await ServerHosting.OpenFoundationWithOperatorsAsync(OpenDatabase, _host.ActorType, authorize, Requests,
                cancellationToken: token);

        public IProtectedRootStarts BindPublishedStarts(BoundScope scope) => Requests.BindProtectedRootStarts(scope);

        public TimeSpan PublishedStartDeduplicationWindow => Requests.DeduplicationWindow;

        public IProtectedRootStarts BindAtomicPublishedStarts(BoundScope scope, ProtectAndAdmitRootStartAsync protect) =>
            Requests.BindAtomicPublishedStarts(scope, protect);

        public IPreparedRootStartHandoff BindPreparedStarts(BoundScope scope) =>
            ServerHosting.BindPreparedRootStartQualification(OpenDatabase, Requests, scope);

        public Task<RootStartProof> ConfirmPreparedStartAsync(BoundScope scope, ActorRef actor, string issuance, CancellationToken token) =>
            ServerHosting.ConfirmPreparedStartAsync(OpenDatabase, scope, actor, issuance, token);

        public Task<int> PrunePreparedStartsAsync(BoundScope scope, CancellationToken token) =>
            ServerHosting.PrunePreparedStartsAsync(OpenDatabase, scope, token);

        public ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(BoundScope scope, ActorRef actor, string issuance,
            CancellationToken token) => ServerHostedService.ConfirmChildBirthAsync(OpenDatabase, scope, actor, issuance, token);

        public Task<ActorRef?> ClaimExclusiveKeyAsync(BoundScope scope, ActorRef actor, string exclusiveKey, CancellationToken token) =>
            Requests.ClaimExclusiveKeyAsync(scope, actor, exclusiveKey, token);

        public IEventStartAdmissions BindEventStarts(BoundScope scope) => ServerHosting.BindEventStarts(OpenDatabase, scope, Requests);

        public IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope) =>
            ServerHosting.BindAuthoredStandaloneEvents(OpenDatabase, scope);

        public IScheduleRootControls BindScheduleControls() => ServerHosting.BindScheduleControls(OpenDatabase, _host.ScheduleActorType);

        public async ValueTask<IScheduleOccurrenceAdmissions> OpenScheduleOccurrencesAsync(BoundScope scope, CancellationToken token) =>
            await ServerHosting.OpenScheduleOccurrencesAsync(OpenDatabase, scope, _host.ActorType, _host.ScheduleActorType, Requests, token);

        private ValueTask<bool> MatchesScheduleAsync(JobSource job, ActorRef reference, JobSchedule schedule, CancellationToken token) =>
            new(new RootSchedules(new DeliveryStore(OpenDatabase), _host.ScheduleActorType)
                .OwnsJobAsync(job, reference.Id, schedule, token));

        public IEngineOwner CreateOwner(EngineOwnerSettings settings)
        {
            _host.RequireOwner(settings);
            var logger = settings.Logs.CreateLogger<ServerHostedService>();
            _pressure.LogTo(logger);
            var workers = WorkflowJobRouting.CreateWorkers(settings.Jobs, _host.ScheduleActorType, MatchesScheduleAsync);
            // Each further owner is a node of its own: own name, own lease, own partitions, own request edge.
            var owners = new List<IEngineNode> { Create(_host.Node, Requests) };
            for (var index = 1; index < settings.InlineStarts.CommitOwners; index++) Add($"{_host.Node}-local-{index}");
            foreach (var group in _host.Groups)
                for (var index = 1; index <= group.Owners; index++) Add(ActorOwners.NodeOfGroup(group.Number, $"{_host.Node}-local-{index}"));
            return new LocalOwners(owners, workers, settings);

            void Add(string node) => owners.Add(Create(node, CreateRequests(node, _protectRootStart!)));

            ServerHostedService Create(string node, ServerDirectRequests requests) =>
                new(OpenDatabase, node, settings.Actor, settings.EndProcess, logger: logger, requests: requests,
                    auxiliaryActor: settings.Schedule, protectChildBirths: settings.ProtectChildBirths, inlineStarts: settings.InlineStarts)
                {
                    JobWorkers = workers
                };
        }
    }
}
