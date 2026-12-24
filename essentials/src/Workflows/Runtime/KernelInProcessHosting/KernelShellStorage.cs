using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.Core.Models;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.Core.Extensions;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Kernel.WorkflowActor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHosting;

internal abstract class KernelShellStorage
{
    /// <summary>A published start commits its executable protection and its birth in one transaction. Decided at start by
    /// <see cref="ResolveAtomicModeAsync"/>: on when the kernel shares the Runtime store's connection, unless set.</summary>
    internal bool AtomicAdmission { get; set; }
    /// <summary>An eligible published Balanced start runs its first turn on a local owner and commits it with its protection.</summary>
    internal bool AtomicFirstTurn { get; set; }
    /// <summary>How many independent owners this host runs for the atomic first turn.</summary>
    internal int AtomicFirstTurnOwners { get; set; } = 1;
    /// <summary>Whether the local owners share their first-turn commits under load (group commit).</summary>
    internal bool AtomicGroupCommit { get; set; } = true;
    internal int AtomicGroupCommitInFlight { get; set; } = InlineRootRequests.DefaultGroupCommitInFlight;
    /// <summary>The host's explicit settings; null leaves the choice to <see cref="ResolveAtomicModeAsync"/>.</summary>
    internal bool? AtomicAdmissionSetting { get; set; }
    internal bool? AtomicFirstTurnSetting { get; set; }
    internal int? AtomicFirstTurnOwnersSetting { get; set; }
    /// <summary>Whether this kernel store can write published starts and first turns on the Runtime store's transaction
    /// when the two share one database and connection string (#6350): PostgreSQL today.</summary>
    internal virtual bool SupportsAtomicAdmission => false;
    /// <summary>Whether the kernel uses the Runtime store's connection string, after <see cref="ResolveAtomicModeAsync"/>.</summary>
    internal bool SharesRuntimeConnection { get; private set; }
    private bool _resolved;
    /// <summary>Whether a start applies pending migrations or refuses them, as for every other EF module.</summary>
    internal EfMigrateOptions MigrateOptions { get; set; } = new();
    /// <summary>Applies or validates the kernel's migrations and writes a new store's starting rows. It can run again.</summary>
    internal virtual Task PrepareStoreAsync(CancellationToken token) => Task.CompletedTask;
    /// <summary>Binds a kernel configured without a connection string to the Runtime store's; false when it has its own.</summary>
    internal virtual bool BindRuntimeConnection(string connectionString) => false;
    /// <summary>The kernel's connection string when it can share a transaction with the Runtime store, otherwise null.</summary>
    internal virtual string? AtomicAdmissionConnectionString => null;
    /// <summary>How long durable admission keeps the receipt of a published start. Read after the store is installed.</summary>
    internal virtual TimeSpan PublishedStartDeduplicationWindow => TimeSpan.FromHours(1);
    internal virtual IProtectedRootStarts BindAtomicPublishedStarts(BoundScope scope, KernelExecutableProtection protection) =>
        throw new InvalidOperationException("Atomic admission requires a kernel store that supports it.");

    /// <summary>Whether this host transfers the Events that its workflows publish to standalone sources.</summary>
    internal bool ServesStandaloneSources { get; private init; }
    internal virtual bool CanSharePublicationState => false;
    public abstract ValueTask<KernelScheduleProvider> OpenSchedulesAsync(BoundScope scope, CancellationToken token);
    internal abstract IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope);
    internal abstract IEventStartAdmissions BindEventStarts(BoundScope scope);
    public abstract IProtectedRootStarts BindPublishedStarts(BoundScope scope);
    internal abstract IPreparedRootStartHandoff BindPreparedStartQualification(BoundScope scope);
    public abstract Task InstallAsync(ProtectRootStartAsync protectRootStart, CancellationToken token);
    public abstract Task<RootStartProof> ConfirmPreparedStartAsync(BoundScope scope, ActorRef actor, string issuance,
        CancellationToken token);
    public abstract Task<int> PrunePreparedStartsAsync(BoundScope scope, CancellationToken token);
    public abstract ValueTask<KernelShellFoundation> OpenAsync(CancellationToken token);
    public abstract Task<IIngress> OpenOperatorsAsync(Func<BoundScope, ActorRef, string, bool> authorize, CancellationToken token);
    public abstract ValueTask<long> ReadClockAsync(CancellationToken token);

    internal async ValueTask<bool> CanRetryDeliveryAsync(BoundScope scope, ActorRef actor, string selection, CancellationToken token)
    {
        var foundation = await OpenAsync(token);
        return foundation.Reads is IActorParkInboxReads reads &&
            await reads.CanRetryParkDeliveryAsync(scope, actor, selection, token);
    }

    public abstract ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(BoundScope scope, ActorRef actor, string issuance,
        CancellationToken token);
    public abstract (IHostedService Service, IAsyncDisposable Lifetime) CreateOwner(IActorType actor, ILoggerFactory logs,
        Func<ActorHeader, TimeSpan?> retentionWindow, IActorType? schedule = null,
        ProtectChildBirthsAsync? protectChildBirths = null, InlineRootRequests? inlineStarts = null);

    /// <summary>
    /// Decides the kernel's connection and atomic mode once, before the store is installed (#6350). A kernel without
    /// a connection string of its own binds the Runtime store's. When the two share one connection string, atomic admission
    /// and the atomic first turn are on and the host runs four owners; otherwise published starts take the
    /// two-step path. An explicit setting wins, and an explicit true that cannot hold is refused.
    /// </summary>
    internal async Task ResolveAtomicModeAsync(IServiceScopeFactory scopes, Elsa.Persistence.Core.Models.PersistenceScope scope,
        ILogger logger, CancellationToken token)
    {
        if (!SupportsAtomicAdmission || _resolved) return;
        await using var runtime = await scopes.CreateAsyncScopeAsync(scope);
        var pins = runtime.ServiceProvider.GetService<Elsa.Workflows.Runtime.Core.Contracts.IRuntimeKernelExecutablePinStore>()
            as Elsa.Workflows.Runtime.Core.Contracts.IAtomicPublishedExecutablePins;
        if (AtomicAdmissionConnectionString is null)
        {
            if (pins?.SharedConnectionString is not { Length: > 0 } runtimeConnection)
                throw new InvalidOperationException(
                    "Set PostgresConnectionString for the PostgreSQL kernel, or put the Runtime store on PostgreSQL so the kernel shares its connection.");
            BindRuntimeConnection(runtimeConnection);
        }
        SharesRuntimeConnection = pins is not null && pins.CanShareTransaction(AtomicAdmissionConnectionString!);
        if (AtomicAdmissionSetting == true && !SharesRuntimeConnection)
            throw new InvalidOperationException(SameConnectionRequired);
        AtomicAdmission = AtomicAdmissionSetting ?? SharesRuntimeConnection;
        if (AtomicFirstTurnSetting == true && !AtomicAdmission)
            throw new InvalidOperationException(SharesRuntimeConnection
                ? "The atomic first turn requires atomic admission."
                : "The atomic first turn requires atomic admission. " + SameConnectionRequired);
        AtomicFirstTurn = AtomicFirstTurnSetting ?? AtomicAdmission;
        if (AtomicFirstTurnOwnersSetting > 1 && !AtomicFirstTurn)
            throw new InvalidOperationException("More than one local owner requires the atomic first turn.");
        AtomicFirstTurnOwners = AtomicFirstTurnOwnersSetting ?? (AtomicFirstTurn ? DefaultOwners : 1);
        if (AtomicAdmission)
            logger.LogInformation("The kernel shares the Runtime store's connection: published starts commit atomically, " +
                "the first turn {FirstTurn} on {Owners} local owner(s).", AtomicFirstTurn ? "runs" : "does not run", AtomicFirstTurnOwners);
        else
            logger.LogInformation("The kernel {Reason}: published starts take the two-step path.",
                SharesRuntimeConnection ? "has atomic admission turned off" : "uses another connection string than the Runtime store");
        _resolved = true;
    }

    /// <summary>
    /// The owners a host runs for the atomic first turn by default: four, whatever the core count. Measured on two-core
    /// hosts (#6350), fewer owners lose tail latency under load, and four match the tuned configuration.
    /// </summary>
    internal const int DefaultOwners = 4;

    internal const string SameConnectionRequired =
        "Atomic admission requires the Runtime store and the Actor Foundation to use the same database and connection string.";

    /// <param name="publisherScope">The tenant whose published Events go to standalone sources, when this host serves them.</param>
    public static KernelShellStorage CreateBuiltIn(string provider, string? sqlitePath, string? postgresConnectionString,
        BoundScope? publisherScope = null)
    {
        var node = $"foundation-kernel-{Environment.ProcessId}-{Guid.NewGuid():N}";
        return provider?.Trim().ToLowerInvariant() switch
        {
            "sqlite" when !string.IsNullOrWhiteSpace(sqlitePath) && string.IsNullOrWhiteSpace(postgresConnectionString) =>
                new Sqlite(node, Path.GetFullPath(sqlitePath), publisherScope) { ServesStandaloneSources = publisherScope is not null },
            // Without a connection string of its own, the PostgreSQL kernel shares the Runtime store's (bound at start).
            "postgresql" when string.IsNullOrWhiteSpace(sqlitePath) =>
                new Postgres(node, string.IsNullOrWhiteSpace(postgresConnectionString) ? null : postgresConnectionString, publisherScope)
                    { ServesStandaloneSources = publisherScope is not null },
            "sqlite" => throw new InvalidOperationException("Set SqlitePath to a dedicated local database file and leave PostgresConnectionString empty."),
            "postgresql" => throw new InvalidOperationException("Leave SqlitePath empty for the PostgreSQL kernel."),
            _ => throw new InvalidOperationException("Use SQLite or PostgreSQL for WorkflowsRuntimeKernelHosting's Provider.")
        };
    }

    private static KernelScheduleProvider BindSchedules(BoundScope scope, IScheduleRootControls controls, IScheduleOccurrenceAdmissions occurrences)
    {
        return new(ApplyAsync,
            (occurrence, start, token) => occurrences.AdmitAsync(Select(occurrence), start, token),
            (occurrence, actor, token) =>
            {
                var start = KernelScheduleAuthority.ReadPinnedStart(occurrence.PinnedStart, scope.Tenant, occurrence.Executable,
                    occurrence.TriggerNode, occurrence.ScheduleKey) ?? throw new InvalidDataException("The accepted workflow start is invalid.");
                return occurrences.ConfirmRetiredAsync(Select(occurrence), start, actor, token);
            })
        {
            ApplyRecurringEventAsync = (key, revision, kind, header, token) =>
                controls.ApplyRecurringEventControlAsync(scope, key, revision, kind, header, token)
        };

        async ValueTask<Admission> ApplyAsync(RuntimeKernelScheduleControl control, ScheduleHeader? header, CancellationToken token)
        {
            var result = await controls.ApplyScheduleControlAsync(scope, control.DefinitionId, control.ScheduleKey, control.Revision,
                header is null ? ScheduleControlKind.Stop : ScheduleControlKind.Set,
                header is null ? null : JsonSerializer.Serialize(header), token);
            return result.Outcome switch
            {
                ScheduleControlOutcome.Applied => new(AdmissionOutcome.Accepted, result.Actor),
                ScheduleControlOutcome.Duplicate => new(AdmissionOutcome.Duplicate, result.Actor),
                ScheduleControlOutcome.Stale => new(AdmissionOutcome.Refused, result.Actor, RefusalReason.StaleSelection),
                ScheduleControlOutcome.Conflict => new(AdmissionOutcome.Refused, result.Actor, RefusalReason.Conflict),
                _ => throw new InvalidDataException("The provider returned an unknown schedule control outcome.")
            };
        }
    }

    private static AcceptedScheduleOccurrence Select(RuntimeKernelScheduleOccurrence occurrence) =>
        new(occurrence.Executable.DefinitionId, occurrence.ScheduleKey, new(occurrence.ScheduleReference),
            occurrence.ArmGeneration, occurrence.TimerDeliveryId, occurrence.Due.ToUnixTimeMilliseconds());

    private sealed class Sqlite(string node, string path, BoundScope? publisherScope) : KernelShellStorage
    {
        private SqliteEmbeddedFoundation? _foundation;

        private SqliteEmbeddedFoundation Foundation => _foundation ??
            throw new InvalidOperationException("Install the SQLite kernel store before opening it.");

        internal override IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope) =>
            Foundation.BindAuthoredStandaloneEvents(scope);
        internal override IEventStartAdmissions BindEventStarts(BoundScope scope) => Foundation.BindEventStarts(scope);
        public override IProtectedRootStarts BindPublishedStarts(BoundScope scope) => Foundation.BindProtectedRootStarts(scope);
        internal override IPreparedRootStartHandoff BindPreparedStartQualification(BoundScope scope) =>
            Foundation.BindPreparedRootStartQualification(scope);

        public override ValueTask<KernelScheduleProvider> OpenSchedulesAsync(BoundScope scope, CancellationToken token) =>
            ValueTask.FromResult(BindSchedules(scope, Foundation.BindScheduleControls(ScheduleActor.ActorType),
                Foundation.BindScheduleOccurrences(scope, ScheduleActor.ActorType)));
        public override async Task InstallAsync(ProtectRootStartAsync protectRootStart, CancellationToken token)
        {
            _foundation ??= SqliteEmbeddedFoundation.WithRootStartProtection(path, node, WorkflowActor.ActorType, protectRootStart, publisherScope);
            await Foundation.PrepareStoreAsync(MigrateAsync, token);
        }

        internal override Task PrepareStoreAsync(CancellationToken token) =>
            SqliteEmbeddedHosting.PrepareStoreAsync(path, WorkflowActor.ActorType, protectsStarts: true, publisherScope, MigrateAsync, token);

        private Task MigrateAsync(string connectionString, CancellationToken token) =>
            ActorFoundationMigrations.ApplySqliteAsync(connectionString, MigrateOptions, token);

        public override Task<RootStartProof> ConfirmPreparedStartAsync(BoundScope scope, ActorRef actor, string issuance,
            CancellationToken token) => Foundation.ConfirmPreparedStartAsync(scope, actor, issuance, token);

        public override Task<int> PrunePreparedStartsAsync(BoundScope scope, CancellationToken token) =>
            Foundation.PrunePreparedStartsAsync(scope, token);
        public override ValueTask<long> ReadClockAsync(CancellationToken token) => Foundation.ReadClockAsync(token);

        public override Task<IIngress> OpenOperatorsAsync(Func<BoundScope, ActorRef, string, bool> authorize, CancellationToken token) =>
            Foundation.OpenIngressWithOperatorsAsync(authorize, token);

        public override async ValueTask<KernelShellFoundation> OpenAsync(CancellationToken token) =>
            new(await Foundation.OpenIngressAsync(token), Foundation.CreateReads(), Foundation, Foundation.AdmitRetentionDeleteAsync);

        public override ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(BoundScope scope, ActorRef actor, string issuance,
            CancellationToken token) => Foundation.ConfirmChildBirthAsync(scope, actor, issuance, token);

        public override (IHostedService, IAsyncDisposable) CreateOwner(IActorType actor, ILoggerFactory logs,
            Func<ActorHeader, TimeSpan?> retentionWindow, IActorType? schedule = null, ProtectChildBirthsAsync? protectChildBirths = null,
            InlineRootRequests? inlineStarts = null)
        {
            var logger = logs.CreateLogger<SqliteEmbeddedHostedService>();
            if (inlineStarts is not null)
            {
                var inlineOwner = Foundation.CreateInlineQualification(actor, schedule, protectChildBirths!, inlineStarts,
                    Environment.FailFast, retentionWindow, logger);
                return (inlineOwner, inlineOwner);
            }
            if (protectChildBirths is not null)
            {
                var protectedOwner = Foundation.CreateHostedServiceWithChildBirthProtection(actor, protectChildBirths,
                    Environment.FailFast, retentionWindow, logger: logger, auxiliaryActor: schedule);
                return (protectedOwner, protectedOwner);
            }
            var owner = schedule is null
                ? Foundation.CreateHostedServiceWithRetention(actor, Environment.FailFast, retentionWindow, logger: logger)
                : Foundation.CreateHostedServiceWithAuxiliaryActor(actor, schedule, Environment.FailFast, retentionWindow, logger: logger);
            return (owner, owner);
        }
    }

    private sealed class Postgres : KernelShellStorage
    {
        private DbContextOptions<KernelDb> _options;
        private PostgresDirectRequests? _requests;
        private ProtectRootStartAsync? _protectRootStart;
        private readonly string _node;
        private readonly BoundScope? _publisherScope;
        private string? _connectionString;

        public Postgres(string node, string? connectionString, BoundScope? publisherScope)
        {
            _node = node;
            _publisherScope = publisherScope;
            // The same defaults every Elsa EF module applies, so a string shared with the Runtime store stays one string.
            _connectionString = connectionString is null ? null : EfPostgresConnectionDefaults.Apply(connectionString);
            _options = Options(_connectionString);
        }

        internal override bool CanSharePublicationState => true;
        internal override IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope) =>
            PostgresPreviewHosting.BindAuthoredStandaloneEvents(OpenDatabase, scope);
        internal override IEventStartAdmissions BindEventStarts(BoundScope scope) => PostgresPreviewHosting.BindEventStarts(OpenDatabase, scope, Requests);
        public override IProtectedRootStarts BindPublishedStarts(BoundScope scope) => Requests.BindProtectedRootStarts(scope);
        internal override string? AtomicAdmissionConnectionString => _connectionString;
        internal override bool SupportsAtomicAdmission => true;

        internal override async Task PrepareStoreAsync(CancellationToken token)
        {
            await ActorFoundationMigrations.ApplyPostgreSqlAsync(_connectionString!, MigrateOptions, token);
            await PostgresPreviewHosting.PrepareStoreAsync(_options, WorkflowActor.ActorType, protectsStarts: true, _publisherScope, token);
        }

        internal override bool BindRuntimeConnection(string connectionString)
        {
            if (_connectionString is not null) return false;
            // The Runtime store's string already carries the shared defaults; it is used as it is.
            _connectionString = connectionString;
            _options = Options(connectionString);
            return true;
        }

        // Before a shared connection is bound, contexts serve capability reads only and never connect.
        private static DbContextOptions<KernelDb> Options(string? connectionString) => connectionString is null
            ? new DbContextOptionsBuilder<KernelDb>().UseNpgsql().Options
            : new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connectionString).Options;
        internal override TimeSpan PublishedStartDeduplicationWindow => Requests.DeduplicationWindow;
        internal override IProtectedRootStarts BindAtomicPublishedStarts(BoundScope scope, KernelExecutableProtection protection) =>
            Requests.BindAtomicPublishedStarts(scope, protection.ProtectAndCommitAsync);
        internal override IPreparedRootStartHandoff BindPreparedStartQualification(BoundScope scope) =>
            PostgresPreviewHosting.BindPreparedRootStartQualification(OpenDatabase, Requests, scope);
        private PostgresDirectRequests Requests => _requests ??
            throw new InvalidOperationException("Install the PostgreSQL kernel store before opening it.");

        public override async Task InstallAsync(ProtectRootStartAsync protectRootStart, CancellationToken token)
        {
            await PrepareStoreAsync(token);
            _protectRootStart = protectRootStart;
            _requests ??= PostgresPreviewHosting.CreateRequestsWithRootStartProtection(OpenDatabase, _node, WorkflowActor.ActorType, protectRootStart);
        }

        public override Task<RootStartProof> ConfirmPreparedStartAsync(BoundScope scope, ActorRef actor, string issuance,
            CancellationToken token) => PostgresPreviewHosting.ConfirmPreparedStartAsync(OpenDatabase, scope, actor, issuance, token);

        public override Task<int> PrunePreparedStartsAsync(BoundScope scope, CancellationToken token) =>
            PostgresPreviewHosting.PrunePreparedStartsAsync(OpenDatabase, scope, token);

        public override async ValueTask<KernelScheduleProvider> OpenSchedulesAsync(BoundScope scope, CancellationToken token)
        {
            var occurrences = await PostgresPreviewHosting.OpenScheduleOccurrencesAsync(OpenDatabase, scope, WorkflowActor.ActorType,
                ScheduleActor.ActorType, Requests, token);
            return BindSchedules(scope, PostgresPreviewHosting.BindScheduleControls(OpenDatabase, ScheduleActor.ActorType), occurrences);
        }
        public override ValueTask<long> ReadClockAsync(CancellationToken token) => Requests.ReadClockAsync(token);

        public override async Task<IIngress> OpenOperatorsAsync(Func<BoundScope, ActorRef, string, bool> authorize, CancellationToken token) =>
            await PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(OpenDatabase, WorkflowActor.ActorType, authorize, Requests,
                cancellationToken: token);

        public override async ValueTask<KernelShellFoundation> OpenAsync(CancellationToken token)
        {
            var foundation = await PostgresPreviewHosting.OpenFoundationAsync(OpenDatabase, WorkflowActor.ActorType, Requests,
                cancellationToken: token);
            return new(foundation, foundation, foundation, foundation.AdmitRetentionDeleteAsync);
        }

        public override ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(BoundScope scope, ActorRef actor, string issuance,
            CancellationToken token) => PostgresPreviewHostedService.ConfirmChildBirthAsync(OpenDatabase, scope, actor, issuance, token);

        public override (IHostedService, IAsyncDisposable) CreateOwner(IActorType actor, ILoggerFactory logs,
            Func<ActorHeader, TimeSpan?> retentionWindow, IActorType? schedule = null, ProtectChildBirthsAsync? protectChildBirths = null,
            InlineRootRequests? inlineStarts = null)
        {
            var logger = logs.CreateLogger<PostgresPreviewHostedService>();
            if (inlineStarts is not null)
            {
                var first = CreateInline(_node, Requests);
                if (AtomicFirstTurnOwners == 1) return (first, first);
                // Each further owner is a node of its own: own name, own lease, own partitions, own request edge.
                var owners = new List<PostgresPreviewHostedService> { first };
                for (var index = 1; index < AtomicFirstTurnOwners; index++)
                {
                    var node = $"{_node}-local-{index}";
                    var requests = PostgresPreviewHosting.CreateRequestsWithRootStartProtection(OpenDatabase, node,
                        WorkflowActor.ActorType, _protectRootStart!);
                    owners.Add(CreateInline(node, requests));
                }
                var group = new ParallelLocalOwners(owners);
                return (group, group);

                PostgresPreviewHostedService CreateInline(string node, PostgresDirectRequests requests) =>
                    PostgresPreviewHostedService.CreateInlineQualification(OpenDatabase, node, actor, schedule,
                        requests, protectChildBirths!, inlineStarts, Environment.FailFast, retentionWindow, logger);
            }
            if (protectChildBirths is not null)
            {
                var protectedOwner = PostgresPreviewHostedService.CreateWithChildBirthProtection(OpenDatabase, _node, actor,
                    protectChildBirths, Environment.FailFast, retentionWindow, logger: logger, requests: Requests, auxiliaryActor: schedule);
                return (protectedOwner, protectedOwner);
            }
            var owner = schedule is null
                ? new PostgresPreviewHostedService(OpenDatabase, _node, actor, Environment.FailFast, logger: logger, requests: Requests)
                    { RetentionWindow = retentionWindow }
                : PostgresPreviewHostedService.CreateWithAuxiliaryActorAndRetention(OpenDatabase, _node, actor, schedule,
                    Environment.FailFast, retentionWindow, logger: logger, requests: Requests);
            return (owner, owner);
        }

        private sealed class ParallelLocalOwners(IReadOnlyList<PostgresPreviewHostedService> owners) : IHostedService, IAsyncDisposable
        {
            public async Task StartAsync(CancellationToken token)
            {
                var started = new List<PostgresPreviewHostedService>();
                try
                {
                    foreach (var owner in owners)
                    {
                        await owner.StartAsync(token);
                        started.Add(owner);
                    }
                }
                catch
                {
                    // Do not leave a part of the group owning partitions for a host that failed to start. The owner
                    // that failed may have started in part, so it is stopped too. A failing stop must not hide the
                    // start failure, and each stop is bounded.
                    foreach (var owner in owners.Take(started.Count + 1))
                    {
                        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        try { await owner.StopAsync(limit.Token); }
                        catch (Exception) { }
                    }
                    throw;
                }
            }

            public Task StopAsync(CancellationToken token) => Task.WhenAll(owners.Select(owner => owner.StopAsync(token)));

            public async ValueTask DisposeAsync()
            {
                foreach (var owner in owners.Reverse()) await owner.DisposeAsync();
            }
        }

        private KernelDb OpenDatabase() =>
            PostgresPreviewHosting.CreateShippedContext(_options, WorkflowActor.ActorType, protectsStarts: true, _publisherScope);
    }
}

internal sealed record KernelShellFoundation(IIngress Ingress, IActorReads Reads, IActorRetentionPolicies RetentionPolicies,
    Func<BoundScope, ActorRef, string, CancellationToken, ValueTask<Admission>> AdmitRetentionDelete)
{
    // The opened store commits job admissions for an attached worker that acquires execution slots separately.
    internal bool AssignmentBackedJobAdmission { get; init; }
}
