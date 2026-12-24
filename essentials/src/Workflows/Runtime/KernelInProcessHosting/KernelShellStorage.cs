using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.Core.Extensions;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Kernel.WorkflowActor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>The engine store this shell selected, with the shell's choices about how starts commit.</summary>
/// <param name="publisherScope">The tenant whose published Events go to standalone sources, when this host serves them.</param>
internal sealed class KernelShellStorage(BoundScope? publisherScope)
{
    internal sealed class PickupSettings
    {
        internal PickupSettings(int hostCapacity = 2, int workflowCapacity = 2)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hostCapacity);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workflowCapacity);
            HostCapacity = hostCapacity;
            WorkflowCapacity = workflowCapacity;
        }

        internal int HostCapacity { get; }
        internal int WorkflowCapacity { get; }
    }

    internal PickupSettings? Pickup { get; private init; }
    private BoundScope? WorkerScope { get; init; }
    private string? SqliteFile { get; set; }
    private IEngineStore? _store;
    private IEngineStore Store => _store ?? throw new InvalidOperationException("The shell has not selected a kernel store yet.");
    private ITransactionSharingEngineStore SharingStore => Store as ITransactionSharingEngineStore ??
        throw new InvalidOperationException("Atomic admission requires a kernel store that supports it.");

    /// <summary>Whether <see cref="Select"/> has run.</summary>
    internal bool IsSelected => _store is not null;

    /// <summary>
    /// The storage of a shell. A built-in <paramref name="provider"/> is selected at once. Any other name is selected once every
    /// feature has registered its <see cref="IEngineStoreProvider"/> (<see cref="SelectRegistered"/>).
    /// </summary>
    internal static KernelShellStorage Create(string? provider, string? sqlitePath, string? postgresConnectionString,
        BoundScope? publisherScope = null, PickupSettings? pickup = null, BoundScope? workerScope = null)
    {
        if ((pickup is null) != (workerScope is null))
            throw new InvalidOperationException("The local worker requires a tenant and capacity settings together.");
        var storage = new KernelShellStorage(publisherScope) { Pickup = pickup, WorkerScope = workerScope };
        if (Names(provider, SqliteEngineStoreProvider.ProviderName))
        {
            if (string.IsNullOrWhiteSpace(sqlitePath) || !string.IsNullOrWhiteSpace(postgresConnectionString))
                throw new InvalidOperationException("Set SqlitePath to a dedicated local database file and leave PostgresConnectionString empty.");
            storage.SqliteFile = Path.GetFullPath(sqlitePath);
            storage.Select(new SqliteEngineStoreProvider(sqlitePath,
                (connection, token) => ActorFoundationMigrations.ApplySqliteAsync(connection, storage.MigrateOptions, token)));
        }
        else if (Names(provider, PostgresEngineStoreProvider.ProviderName))
        {
            if (!string.IsNullOrWhiteSpace(sqlitePath))
                throw new InvalidOperationException("Leave SqlitePath empty for the PostgreSQL kernel.");
            // Without a connection string of its own, the kernel shares the Runtime store's (bound at start). A string of its own
            // gets the defaults every Elsa EF module applies, so a string shared with the Runtime store stays one string.
            storage.Select(new PostgresEngineStoreProvider(
                string.IsNullOrWhiteSpace(postgresConnectionString) ? null : EfPostgresConnectionDefaults.Apply(postgresConnectionString),
                (connection, token) => ActorFoundationMigrations.ApplyPostgreSqlAsync(connection, storage.MigrateOptions, token)));
        }
        else if (pickup is not null)
            throw new InvalidOperationException("Only a built-in engine store can run the local worker.");
        return storage;
    }

    /// <summary>
    /// Selects the store provider that another feature registered under <paramref name="provider"/>, unless a built-in one is
    /// selected already. A registration that this shell could never use as it was meant is refused in both cases.
    /// </summary>
    internal void SelectRegistered(string? provider, IServiceCollection services)
    {
        var registered = services.Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IEngineStoreProvider))
            .Select(descriptor => descriptor.ImplementationInstance as IEngineStoreProvider ??
                throw new InvalidOperationException("Register a kernel store provider as an instance, so that the shell can select it."))
            .ToArray();
        if (registered.FirstOrDefault(candidate => Names(candidate.Name, SqliteEngineStoreProvider.ProviderName) ||
                Names(candidate.Name, PostgresEngineStoreProvider.ProviderName)) is { } reserved)
            throw new InvalidOperationException($"The kernel store provider name '{reserved.Name}' is built in. Register yours under another name.");
        if (IsSelected) return;
        var matches = registered.Where(candidate => Names(provider, candidate.Name)).ToArray();
        if (matches.Length > 1) throw new InvalidOperationException($"More than one kernel store provider is named '{matches[0].Name}'.");
        Select(matches.SingleOrDefault() ?? throw new InvalidOperationException(
            $"No kernel store provider is named '{provider}'. Use one of: " + string.Join(", ",
                registered.Select(candidate => candidate.Name).Prepend(PostgresEngineStoreProvider.ProviderName)
                    .Prepend(SqliteEngineStoreProvider.ProviderName)) + "."));
    }

    private static bool Names(string? setting, string provider) => string.Equals(setting?.Trim(), provider, StringComparison.OrdinalIgnoreCase);

    private void Select(IEngineStoreProvider provider) => _store = provider.Create(new($"foundation-kernel-{Environment.ProcessId}-{Guid.NewGuid():N}",
        WorkflowActor.ActorType, ScheduleActor.ActorType, publisherScope) { WorkerScope = WorkerScope });

    /// <summary>A published start commits its executable protection and its birth in one transaction. Decided at start by
    /// <see cref="ResolveAtomicModeAsync"/>: on when the kernel shares the Runtime store's connection, unless set.</summary>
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
    /// <summary>Whether this kernel store can write published starts and first turns on the Runtime store's transaction
    /// when the two share one database and connection string (#6350): PostgreSQL today.</summary>
    internal bool SupportsAtomicAdmission => Store is ITransactionSharingEngineStore;
    /// <summary>Whether the kernel uses the Runtime store's connection string, after <see cref="ResolveAtomicModeAsync"/>.</summary>
    internal bool SharesRuntimeConnection { get; private set; }
    private bool _resolved;
    /// <summary>Whether a start applies pending migrations or refuses them, as for every other EF module.</summary>
    internal EfMigrateOptions MigrateOptions { get; set; } = new();
    /// <summary>The kernel's connection string when it can share a transaction with the Runtime store, otherwise null.</summary>
    internal string? AtomicAdmissionConnectionString => (Store as ITransactionSharingEngineStore)?.ConnectionString;
    /// <summary>How long durable admission keeps the receipt of a published start. Read after the store is installed.</summary>
    internal TimeSpan PublishedStartDeduplicationWindow => SharingStore.PublishedStartDeduplicationWindow;
    internal IProtectedRootStarts BindAtomicPublishedStarts(BoundScope scope, KernelExecutableProtection protection) =>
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
    internal IEventStartAdmissions BindEventStarts(BoundScope scope) => Store.BindEventStarts(scope);
    internal IProtectedRootStarts BindPublishedStarts(BoundScope scope) => Store.BindPublishedStarts(scope);
    internal IPreparedRootStartHandoff BindPreparedStartQualification(BoundScope scope) => Store.BindPreparedStarts(scope);
    internal Task<RootStartProof> ConfirmPreparedStartAsync(BoundScope scope, ActorRef actor, string issuance, CancellationToken token) =>
        Store.ConfirmPreparedStartAsync(scope, actor, issuance, token);
    internal Task<int> PrunePreparedStartsAsync(BoundScope scope, CancellationToken token) => Store.PrunePreparedStartsAsync(scope, token);
    internal ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(BoundScope scope, ActorRef actor, string issuance,
        CancellationToken token) => Store.ConfirmChildBirthAsync(scope, actor, issuance, token);
    internal IEngineOwner CreateOwner(EngineOwnerSettings settings) => Store.CreateOwner(settings);

    internal async ValueTask<KernelScheduleProvider> OpenSchedulesAsync(BoundScope scope, CancellationToken token) =>
        BindSchedules(scope, Store.BindScheduleControls(), await Store.OpenScheduleOccurrencesAsync(scope, token));

    internal async ValueTask<bool> CanRetryDeliveryAsync(BoundScope scope, ActorRef actor, string selection, CancellationToken token)
    {
        var foundation = await OpenAsync(token);
        return foundation.Reads is IActorParkInboxReads reads &&
            await reads.CanRetryParkDeliveryAsync(scope, actor, selection, token);
    }

    /// <summary>
    /// Decides the kernel's connection and atomic mode once, before the store is installed (#6350). A kernel without
    /// a connection string of its own binds the Runtime store's. When the two share one connection string, atomic admission
    /// and the atomic first turn are on and the host runs four owners; otherwise published starts take the
    /// two-step path. An explicit setting wins, and an explicit true that cannot hold is refused.
    /// </summary>
    internal async Task ResolveAtomicModeAsync(IServiceScopeFactory scopes, Elsa.Persistence.Core.Models.PersistenceScope scope,
        ILogger logger, CancellationToken token)
    {
        if (_resolved) return;
        var store = Store as ITransactionSharingEngineStore;
        if (store is null && Pickup is null) return;
        await using var runtime = await scopes.CreateAsyncScopeAsync(scope);
        var pins = runtime.ServiceProvider.GetService<Elsa.Workflows.Runtime.Core.Contracts.IRuntimeKernelExecutablePinStore>()
            as Elsa.Workflows.Runtime.Core.Contracts.IAtomicPublishedExecutablePins;
        if (store is { ConnectionString: null })
        {
            if (pins?.SharedConnectionString is not { Length: > 0 } runtimeConnection)
                throw new InvalidOperationException(
                    "Set PostgresConnectionString for the PostgreSQL kernel, or put the Runtime store on PostgreSQL so the kernel shares its connection.");
            store.UseConnection(runtimeConnection);
        }
        SharesRuntimeConnection = store is not null && pins is not null && pins.CanShareTransaction(store.ConnectionString!);
        if (Pickup is not null)
        {
            if (WorkerScope?.Tenant != scope.Value)
                throw new InvalidOperationException("The local worker must serve the Runtime tenant.");
            var inspection = runtime.ServiceProvider.GetService<Elsa.Workflows.Runtime.Persistence.IRuntimeStoreInspection>();
            if (inspection is null || (!SharesRuntimeConnection &&
                await inspection.OverlapsKernelAsync(SqliteFile, store?.ConnectionString, token)))
                throw new InvalidOperationException("Worker pickup requires a dedicated kernel store or verified shared PostgreSQL admission.");
            if (store is null)
            {
                _resolved = true;
                return;
            }
        }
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
}
