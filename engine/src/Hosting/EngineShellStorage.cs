using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.PostgreSql;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Hosting.WorkloadClasses;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>The engine store this shell selected, with the shell's choices about how starts commit.</summary>
/// <param name="publisherScope">The tenant whose published Events go to standalone sources, when this host serves them.</param>
/// <param name="tenantRequestsPerSecond">The host's limit on what one tenant starts and sends.</param>
/// <param name="workloads">Where the starts of each workload class go, on a host that has classes.</param>
internal sealed class EngineShellStorage(BoundScope? publisherScope, int tenantRequestsPerSecond, WorkloadPlacement? workloads)
{
    private static readonly Dictionary<string, string> BuiltInNames = new()
    {
        ["sqlite"] = SqliteEngineStoreProvider.ProviderName,
        ["postgresql"] = "PostgreSQL",
        ["sqlserver"] = "SqlServer",
        ["mysql"] = "MySQL"
    };

    private IEngineStore? _store;
    private string? _database;
    private string? _connectionString;
    private string? _schema;
    private IPostgreSqlDataSources? _dataSources;
    private IEngineStore Store => _store ?? throw new InvalidOperationException("The shell has not selected an engine store yet.");
    private ITransactionSharingEngineStore SharingStore => Store as ITransactionSharingEngineStore ??
        throw new InvalidOperationException("Atomic admission requires an engine store that supports it.");

    /// <summary>Whether <see cref="Select"/> has run.</summary>
    internal bool IsSelected => _store is not null;

    /// <summary>
    /// The storage of a shell. A built-in <paramref name="provider"/> is selected at once. Any other name is selected once every
    /// feature has registered its <see cref="IEngineStoreProvider"/> (<see cref="SelectRegistered"/>).
    /// </summary>
    internal static EngineShellStorage Create(string? provider, string? sqlitePath, string? connectionString,
        int tenantRequestsPerSecond, BoundScope? publisherScope = null, WorkloadPlacement? workloads = null)
    {
        var storage = new EngineShellStorage(publisherScope, tenantRequestsPerSecond, workloads);
        if (BuiltIn(provider) is not { } database) return storage;
        if (database == SqliteEngineStoreProvider.ProviderName)
        {
            if (string.IsNullOrWhiteSpace(sqlitePath) || !string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException("Set SqlitePath to a dedicated local database file and leave ConnectionString empty.");
            storage.Select(new SqliteEngineStoreProvider(sqlitePath, Migrate));
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(sqlitePath))
                throw new InvalidOperationException($"Leave SqlitePath empty for the {database} engine.");
            (storage._database, storage._connectionString) = (database, connectionString);
            storage.Select(new ServerEngineStoreProvider(database, Migrate, () => storage._dataSources));
        }
        return storage;

        Task Migrate(string connection, CancellationToken token) =>
            EngineMigrations.ApplyAsync(database, connection, storage.MigrateOptions, storage._schema, storage._dataSources, token);
    }

    /// <summary>The name of the built-in store that <paramref name="provider"/> selects, by a name that every EF module accepts, or null.</summary>
    private static string? BuiltIn(string? provider) =>
        string.IsNullOrWhiteSpace(provider) ? null : BuiltInNames.GetValueOrDefault(EfRelationalProviderBinding.Normalize(provider));

    /// <summary>
    /// Selects the store provider that another feature registered under <paramref name="provider"/>, unless a built-in one is
    /// selected already. A registration that this shell could never use as it was meant is refused in both cases.
    /// </summary>
    internal void SelectRegistered(string? provider, IServiceCollection services)
    {
        var registered = services.Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IEngineStoreProvider))
            .Select(descriptor => descriptor.ImplementationInstance as IEngineStoreProvider ??
                throw new InvalidOperationException("Register an engine store provider as an instance, so that the shell can select it."))
            .ToArray();
        if (registered.FirstOrDefault(candidate => BuiltIn(candidate.Name) is not null) is { } reserved)
            throw new InvalidOperationException($"The engine store provider name '{reserved.Name}' is built in. Register yours under another name.");
        if (registered.GroupBy(candidate => candidate.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(named => named.Count() > 1) is { } shared)
            throw new InvalidOperationException($"More than one engine store provider is named '{shared.Key}'.");
        if (IsSelected) return;
        Select(registered.SingleOrDefault(candidate => Names(provider, candidate.Name)) ?? throw new InvalidOperationException(
            $"No engine store provider is named '{provider}'. Use one of: " +
                string.Join(", ", [.. BuiltInNames.Values, .. registered.Select(candidate => candidate.Name)]) + "."));
    }

    private static bool Names(string? setting, string provider) => string.Equals(setting?.Trim(), provider.Trim(), StringComparison.OrdinalIgnoreCase);

    private void Select(IEngineStoreProvider provider)
    {
        _store = provider.Create(new($"foundation-engine-{Environment.ProcessId}-{Guid.NewGuid():N}",
            WorkflowActor.ActorType, ScheduleActor.ActorType, publisherScope, tenantRequestsPerSecond)
        {
            Groups = workloads?.Groups ?? [],
            SelectGroup = workloads is null ? null : workloads.GroupOf
        });
        if (workloads is not null && !_store.TakesSeveralHosts)
            throw new InvalidOperationException($"The engine store {provider.Name} has no workload classes. Use a database server, or leave WorkloadClasses out.");
    }

    internal WorkloadPlacement? Workloads => workloads;

    /// <summary>A published start commits its executable protection and its birth in one transaction. Decided at start by
    /// <see cref="ResolveAtomicModeAsync"/>: on when the engine shares the Runtime store's connection, unless set.</summary>
    internal bool AtomicAdmission { get; private set; }
    /// <summary>An eligible published Balanced start runs its first turn on a local owner and commits it with its protection.</summary>
    internal bool AtomicFirstTurn { get; private set; }
    /// <summary>How many independent owners this host runs for the atomic first turn.</summary>
    internal int AtomicFirstTurnOwners { get; private set; } = 1;
    /// <summary>Whether the local owners share their first-turn commits under load (group commit).</summary>
    internal bool AtomicGroupCommit { get; set; } = true;
    internal int AtomicGroupCommitInFlight { get; set; } = InlineRootRequests.DefaultGroupCommitInFlight;
    /// <summary>The host's explicit settings; null leaves the choice to <see cref="ResolveAtomicModeAsync"/>.</summary>
    internal bool? AtomicAdmissionSetting { get; set; }
    internal bool? AtomicFirstTurnSetting { get; set; }
    internal int? AtomicFirstTurnOwnersSetting { get; set; }
    /// <summary>Whether this engine store can write published starts and first turns on the Runtime store's transaction
    /// when the two share one database and connection string (#6350).</summary>
    internal bool SupportsAtomicAdmission => Store is ITransactionSharingEngineStore;
    /// <summary>Whether the engine uses the Runtime store's connection string, after <see cref="ResolveAtomicModeAsync"/>.</summary>
    internal bool SharesRuntimeConnection { get; private set; }
    private bool _resolved;
    /// <summary>Whether a start applies pending migrations or refuses them, as for every other EF module.</summary>
    internal EfMigrateOptions MigrateOptions { get; set; } = new();
    /// <summary>The engine's connection string when it can share a transaction with the Runtime store, otherwise null.</summary>
    internal string? AtomicAdmissionConnectionString => (Store as ITransactionSharingEngineStore)?.ConnectionString;
    /// <summary>How long durable admission keeps the receipt of a published start. Read after the store is installed.</summary>
    internal TimeSpan PublishedStartDeduplicationWindow => SharingStore.PublishedStartDeduplicationWindow;
    internal IProtectedRootStarts BindAtomicPublishedStarts(BoundScope scope, EngineExecutableProtection protection) =>
        SharingStore.BindAtomicPublishedStarts(scope, protection.ProtectAndCommitAsync);

    /// <summary>Whether this host transfers the Events that its workflows publish to standalone sources.</summary>
    internal bool ServesStandaloneSources => publisherScope is not null;
    /// <summary>Whether other hosts can serve the same publications from this store.</summary>
    internal bool CanSharePublicationState => Store.TakesSeveralHosts;

    internal Task PrepareStoreAsync(CancellationToken token) => Store.PrepareAsync(token);
    internal Task InstallAsync(ProtectRootStartAsync protectRootStart, CancellationToken token) => Store.InstallAsync(protectRootStart, token);
    internal ValueTask<EngineStoreAccess> OpenAsync(CancellationToken token) => Store.OpenAsync(token);
    internal Task<IIngress> OpenOperatorsAsync(Func<BoundScope, ActorRef, string, bool> authorize, CancellationToken token) =>
        Store.OpenOperatorsAsync(authorize, token);
    internal ValueTask<long> ReadClockAsync(CancellationToken token) => Store.ReadClockAsync(token);
    internal IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope) => Store.BindAuthoredStandaloneEvents(scope);
    internal Task<ActorRef?> ClaimExclusiveKeyAsync(BoundScope scope, ActorRef actor, string exclusiveKey, CancellationToken token) =>
        Store.ClaimExclusiveKeyAsync(scope, actor, exclusiveKey, token);
    internal IEventStartAdmissions BindEventStarts(BoundScope scope) => Store.BindEventStarts(scope);
    internal IProtectedRootStarts BindPublishedStarts(BoundScope scope) => Store.BindPublishedStarts(scope);
    internal IPreparedRootStartHandoff BindPreparedStartQualification(BoundScope scope) => Store.BindPreparedStarts(scope);
    internal Task<RootStartProof> ConfirmPreparedStartAsync(BoundScope scope, ActorRef actor, string issuance, CancellationToken token) =>
        Store.ConfirmPreparedStartAsync(scope, actor, issuance, token);
    internal Task<int> PrunePreparedStartsAsync(BoundScope scope, CancellationToken token) => Store.PrunePreparedStartsAsync(scope, token);
    internal ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(BoundScope scope, ActorRef actor, string issuance,
        CancellationToken token) => Store.ConfirmChildBirthAsync(scope, actor, issuance, token);
    internal IEngineOwner CreateOwner(EngineOwnerSettings settings) => Store.CreateOwner(settings);

    internal async ValueTask<EngineScheduleProvider> OpenSchedulesAsync(BoundScope scope, CancellationToken token) =>
        BindSchedules(scope, Store.BindScheduleControls(), await Store.OpenScheduleOccurrencesAsync(scope, token));

    internal async ValueTask<bool> CanRecoverAsync(BoundScope scope, ActorRef actor, string selection, RecoverMode mode, CancellationToken token)
    {
        var foundation = await OpenAsync(token);
        return foundation.Reads is IActorParkInboxReads reads &&
            await reads.CanRecoverAsync(scope, actor, selection, mode, token);
    }

    /// <summary>
    /// Decides the engine's connection and atomic mode once, before the store is installed (#6350). An engine without
    /// a connection string of its own binds the Runtime store's. When the two share one connection string, atomic admission
    /// and the atomic first turn are on and the host runs four owners; otherwise published starts take the
    /// two-step path. An explicit setting wins, and an explicit true that cannot hold is refused.
    /// </summary>
    internal async Task ResolveAtomicModeAsync(IServiceScopeFactory scopes, Elsa.Persistence.Core.Models.PersistenceScope scope,
        ILogger logger, CancellationToken token)
    {
        if (Store is not ITransactionSharingEngineStore store || _resolved) return;
        await using var runtime = await scopes.CreateAsyncScopeAsync(scope);
        var pins = runtime.ServiceProvider.GetService<Elsa.Workflows.Runtime.Core.Contracts.IRuntimeExecutablePinStore>()
            as Elsa.Workflows.Runtime.Core.Contracts.IAtomicPublishedExecutablePins;
        if (store.ConnectionString is null)
        {
            _schema = EfSchema.Resolve(runtime.ServiceProvider, EngineEfModule.ModuleName, _database!, schema: null);
            _dataSources = runtime.ServiceProvider.GetService<IPostgreSqlDataSources>();
            store.UseConnection(OwnConnectionString(runtime.ServiceProvider) ?? pins?.SharedConnectionString(_database!) ??
                throw new InvalidOperationException($"Set ConnectionString for the {_database} engine, or put the Runtime store on {_database} " +
                    "so the engine shares its connection."));
        }
        SharesRuntimeConnection = pins is not null && pins.CanShareTransaction(store.ConnectionString!);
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
            logger.LogInformation("The engine shares the Runtime store's connection: published starts commit atomically, " +
                "the first turn {FirstTurn} on {Owners} local owner(s).", AtomicFirstTurn ? "runs" : "does not run", AtomicFirstTurnOwners);
        else
            logger.LogInformation("The engine {Reason}: published starts take the two-step path.",
                SharesRuntimeConnection ? "has atomic admission turned off" : "uses another connection string than the Runtime store");
        _resolved = true;
    }

    // Resolved as every EF module resolves its own, so a string that the Runtime store names too stays one string.
    private string? OwnConnectionString(IServiceProvider services) => string.IsNullOrWhiteSpace(_connectionString) ? null
        : EfConnectionDefaults.ResolveConnectionString(services, EngineEfModule.ModuleName, _database!,
            _connectionString, connectionName: null);

    /// <summary>
    /// The owners a host runs for the atomic first turn by default: four, whatever the core count. Measured on two-core
    /// hosts (#6350), fewer owners lose tail latency under load, and four match the tuned configuration.
    /// </summary>
    internal const int DefaultOwners = 4;

    internal const string SameConnectionRequired =
        "Atomic admission requires the Runtime store and the workflow engine to use the same database and connection string.";

    private static EngineScheduleProvider BindSchedules(BoundScope scope, IScheduleRootControls controls, IScheduleOccurrenceAdmissions occurrences)
    {
        return new(ApplyAsync,
            (occurrence, start, token) => occurrences.AdmitAsync(Select(occurrence), start, token),
            (occurrence, actor, token) =>
            {
                var start = EngineScheduleAuthority.ReadPinnedStart(occurrence.PinnedStart, scope.Tenant, occurrence.Executable,
                    occurrence.TriggerNode, occurrence.ScheduleKey)?.Start ?? throw new InvalidDataException("The accepted workflow start is invalid.");
                return occurrences.ConfirmRetiredAsync(Select(occurrence), start, actor, token);
            })
        {
            SelectGroup = occurrences.SelectGroup,
            ApplyRecurringEventAsync = (key, revision, kind, header, token) =>
                controls.ApplyRecurringEventControlAsync(scope, key, revision, kind, header, token)
        };

        async ValueTask<Admission> ApplyAsync(RuntimeScheduleControl control, ScheduleHeader? header, CancellationToken token)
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

    private static AcceptedScheduleOccurrence Select(RuntimeScheduleOccurrence occurrence) =>
        new(occurrence.Executable.DefinitionId, occurrence.ScheduleKey, new(occurrence.ScheduleReference),
            occurrence.ArmGeneration, occurrence.TimerDeliveryId, occurrence.Due.ToUnixTimeMilliseconds()) { Group = occurrence.Group };
}
