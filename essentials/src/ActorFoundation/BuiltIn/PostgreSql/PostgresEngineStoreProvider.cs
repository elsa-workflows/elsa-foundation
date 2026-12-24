using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Kernel.Foundation.Postgres;

/// <summary>Keeps the engine's state in a PostgreSQL database that several hosts can use.</summary>
/// <param name="connectionString">The engine's database, or null to use the Runtime store's connection.</param>
/// <param name="migrate">Applies or checks the engine's migrations on a connection string.</param>
public sealed class PostgresEngineStoreProvider(string? connectionString, Func<string, CancellationToken, Task> migrate) : IEngineStoreProvider
{
    /// <summary>The name that selects PostgreSQL.</summary>
    public const string ProviderName = "PostgreSQL";

    public string Name => ProviderName;

    public IEngineStore Create(EngineStoreHost host) => new Store(connectionString, migrate, host);

    private sealed class Store : ITransactionSharingEngineStore
    {
        private readonly Func<string, CancellationToken, Task> _migrate;
        private readonly EngineStoreHost _host;
        private DbContextOptions<KernelDb> _options;
        private PostgresDirectRequests? _requests;
        private ProtectRootStartAsync? _protectRootStart;

        public Store(string? connectionString, Func<string, CancellationToken, Task> migrate, EngineStoreHost host)
        {
            (ConnectionString, _migrate, _host) = (connectionString, migrate, host);
            _options = Options(connectionString);
        }

        public bool TakesSeveralHosts => true;
        public string? ConnectionString { get; private set; }

        public void UseConnection(string connectionString)
        {
            if (ConnectionString is not null) throw new InvalidOperationException("The PostgreSQL kernel store has a connection string already.");
            ConnectionString = connectionString;
            _options = Options(connectionString);
        }

        // Before a shared connection is bound, contexts serve capability reads only and never connect.
        private static DbContextOptions<KernelDb> Options(string? connectionString) => connectionString is null
            ? new DbContextOptionsBuilder<KernelDb>().UseNpgsql().Options
            : new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connectionString).Options;

        private KernelDb OpenDatabase() =>
            PostgresPreviewHosting.CreateShippedContext(_options, _host.ActorType, protectsStarts: true, _host.PublisherScope);

        private PostgresDirectRequests Requests => _requests ??
            throw new InvalidOperationException("Install the PostgreSQL kernel store before opening it.");

        public async Task PrepareAsync(CancellationToken token)
        {
            await _migrate(ConnectionString ?? throw new InvalidOperationException("The PostgreSQL kernel store has no connection string."), token);
            await using var db = OpenDatabase();
            await EfStore.PrepareMigratedStoreAsync(db, Kernel.Runtime.Defaults.ServerPartitions, token);
        }

        public async Task InstallAsync(ProtectRootStartAsync protectRootStart, CancellationToken token)
        {
            await PrepareAsync(token);
            _protectRootStart = protectRootStart;
            _requests ??= CreateRequests(_host.Node, protectRootStart);
        }

        private PostgresDirectRequests CreateRequests(string node, ProtectRootStartAsync protectRootStart) =>
            PostgresPreviewHosting.CreateRequestsWithRootStartProtection(OpenDatabase, node, _host.ActorType, protectRootStart);

        public ValueTask<long> ReadClockAsync(CancellationToken token) => Requests.ReadClockAsync(token);

        public async ValueTask<EngineStoreAccess> OpenAsync(CancellationToken token)
        {
            var foundation = await PostgresPreviewHosting.OpenFoundationAsync(OpenDatabase, _host.ActorType, Requests, cancellationToken: token);
            return new(foundation, foundation, foundation, foundation.AdmitRetentionDeleteAsync);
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

        public IEventStartAdmissions BindEventStarts(BoundScope scope) => PostgresPreviewHosting.BindEventStarts(OpenDatabase, scope, Requests);

        public IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope) =>
            PostgresPreviewHosting.BindAuthoredStandaloneEvents(OpenDatabase, scope);

        public IScheduleRootControls BindScheduleControls() => PostgresPreviewHosting.BindScheduleControls(OpenDatabase, _host.ScheduleActorType);

        public async ValueTask<IScheduleOccurrenceAdmissions> OpenScheduleOccurrencesAsync(BoundScope scope, CancellationToken token) =>
            await PostgresPreviewHosting.OpenScheduleOccurrencesAsync(OpenDatabase, scope, _host.ActorType, _host.ScheduleActorType, Requests, token);

        private async ValueTask<bool> MatchesScheduleAsync(WorkerJobIdentity job, ActorRef reference,
            JobSchedule schedule, CancellationToken token)
        {
            await using var db = OpenDatabase();
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
            var statements = RootAdmissionStatements.For(db);
            var pin = await statements.PinScheduleSourceAsync(db, writing: false, token);
            return await RootScheduleInventory.MatchesAsync(db, job.Tenant, new(schedule.Definition, schedule.Key),
                _host.ScheduleActorType, reference.Id, job.Actor, job.Partition, token,
                sql => statements.BindScheduleRootSource(sql, pin));
        }

        public IEngineOwner CreateOwner(EngineOwnerSettings settings)
        {
            var logger = settings.Logs.CreateLogger<PostgresPreviewHostedService>();
            var workers = JobWorkers.Create(settings.Jobs, _host.ScheduleActorType, MatchesScheduleAsync);
            // Each further owner is a node of its own: own name, own lease, own partitions, own request edge.
            var owners = new List<IEngineOwner> { Create(_host.Node, Requests) };
            for (var index = 1; index < settings.InlineStarts.CommitOwners; index++)
            {
                var node = $"{_host.Node}-local-{index}";
                owners.Add(Create(node, CreateRequests(node, _protectRootStart!)));
            }
            return new LocalOwners(owners, workers);

            PostgresPreviewHostedService Create(string node, PostgresDirectRequests requests)
            {
                var owner = PostgresPreviewHostedService.CreateInlineQualification(OpenDatabase, node, settings.Actor, settings.Schedule,
                    requests, settings.ProtectChildBirths, settings.InlineStarts, settings.EndProcess, settings.RetentionWindow, logger);
                owner.JobWorkers = workers;
                return owner;
            }
        }
    }
}
