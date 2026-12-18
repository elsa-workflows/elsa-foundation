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
    /// <summary>Installs the kernel store into a database the Runtime store shares, before the EF modules migrate into it:
    /// the Actor Foundation installs only into an empty database or its own store.</summary>
    internal virtual Task InstallBeforeMigrationsAsync(CancellationToken token) => Task.CompletedTask;
    /// <summary>Binds a kernel configured without a connection string to the Runtime store's; false when it has its own.</summary>
    internal virtual bool BindRuntimeConnection(string connectionString) => false;
    /// <summary>The kernel's connection string when it can share a transaction with the Runtime store, otherwise null.</summary>
    internal virtual string? AtomicAdmissionConnectionString => null;
    /// <summary>How long durable admission keeps the receipt of a published start. Read after the store is installed.</summary>
    internal virtual TimeSpan PublishedStartDeduplicationWindow => TimeSpan.FromHours(1);
    internal virtual IProtectedRootStarts BindAtomicPublishedStarts(BoundScope scope, KernelExecutableProtection protection) =>
        throw new InvalidOperationException("Atomic admission requires a kernel store that supports it.");
    private enum Profile { Shipped, ManagedSchedules, PreparedStarts, InlineStarts, EventStarts, EventStartReceipts, EventStartScan, SharedActivation, DirectTestRuns, EphemeralTestRuns, PublicEventHost, AttachedTestRuns, HeldEphemeralHttp, RetainedHttpResponse, PreparedHttpWaits }

    public abstract bool TakesSelfSends { get; }
    public abstract bool TakesTimers { get; }
    public abstract bool TakesChildren { get; }
    public abstract bool TakesHttpWaits { get; }
    public abstract bool TakesManagedSchedules { get; }
    internal virtual bool CanSharePublicationState => false;
    public abstract ValueTask<KernelScheduleProvider> OpenSchedulesAsync(BoundScope scope, CancellationToken token);
    public abstract bool TakesPreparedStarts { get; }
    internal abstract bool TakesDirectTestRuns { get; }
    internal abstract bool TakesEphemeralTestRuns { get; }
    internal abstract bool TakesAttachedTestRuns { get; }
    internal abstract bool TakesHeldEphemeralHttp { get; }
    internal abstract bool TakesRetainedHttpResponse { get; }
    internal abstract bool TakesAuthoredStandaloneEvents { get; }
    internal virtual bool TakesUserTaskWaits => false;
    internal virtual bool TakesAssignmentCapture => false;
    internal abstract IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope);
    internal abstract bool TakesPreparedHttpWaits { get; }
    internal virtual bool TakesEventStarts => false;
    internal virtual bool RetainsEventStartReceipts => false;
    internal virtual bool TakesOrderedEventScan => false;
    internal virtual IEventStartAdmissions BindEventStarts(BoundScope scope) =>
        throw new InvalidOperationException("The store does not take Event starts.");
    public abstract bool TakesInlineStarts { get; }
    public abstract IProtectedRootStarts BindPublishedStarts(BoundScope scope);
    internal abstract IPreparedRootStartHandoff BindPreparedStartQualification(BoundScope scope);
    public abstract Task InstallAsync(CancellationToken token, ProtectRootStartAsync? protectRootStart = null);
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
        var shared = TakesPreparedStarts && SharesRuntimeConnection;
        if (AtomicAdmissionSetting == true && !shared)
            throw new InvalidOperationException(SameConnectionRequired);
        AtomicAdmission = AtomicAdmissionSetting ?? shared;
        if (AtomicFirstTurnSetting == true && !AtomicAdmission)
            throw new InvalidOperationException(shared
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
                shared ? "has atomic admission turned off" : SharesRuntimeConnection
                    ? "shares the Runtime store's connection without protected published starts"
                    : "uses another connection string than the Runtime store");
        _resolved = true;
    }

    /// <summary>
    /// The owners a host runs for the atomic first turn by default: four, whatever the core count. Measured on two-core
    /// hosts (#6350), fewer owners lose tail latency under load, and four match the tuned configuration.
    /// </summary>
    internal const int DefaultOwners = 4;

    internal const string SameConnectionRequired =
        "Atomic admission requires the Runtime store and the Actor Foundation to use the same database and connection string.";

    public static KernelShellStorage CreateBuiltIn(string provider, string? sqlitePath, string? postgresConnectionString,
        BoundScope? publisherScope = null, bool actorUserTaskWaits = false, bool upgradeActorStoreFormat = false) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.Shipped, publisherScope, actorUserTaskWaits, upgradeActorStoreFormat);

    internal static KernelShellStorage CreateManagedSchedulesQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.ManagedSchedules);

    internal static KernelShellStorage CreatePreparedStartsQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.PreparedStarts);

    internal static KernelShellStorage CreateEventStartsQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.EventStarts);

    internal static KernelShellStorage CreateEventStartReceiptsQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.EventStartReceipts);

    internal static KernelShellStorage CreateEventStartScanQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.EventStartScan);

    internal static KernelShellStorage CreateInlineStartsQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.InlineStarts);

    internal static KernelShellStorage CreateSharedActivationQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.SharedActivation);

    internal static KernelShellStorage CreatePublicEventHostQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.PublicEventHost);

    internal static KernelShellStorage CreateDirectTestRunQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.DirectTestRuns);

    internal static KernelShellStorage CreateEphemeralTestRunQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.EphemeralTestRuns);

    internal static KernelShellStorage CreateAttachedTestRunQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.AttachedTestRuns);

    internal static KernelShellStorage CreateHeldEphemeralHttpQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.HeldEphemeralHttp);

    internal static KernelShellStorage CreateRetainedHttpResponseQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.RetainedHttpResponse);

    internal static KernelShellStorage CreatePreparedHttpWaitQualification(string provider, string? sqlitePath, string? postgresConnectionString) =>
        Create(provider, sqlitePath, postgresConnectionString, Profile.PreparedHttpWaits);

    private static KernelShellStorage Create(string provider, string? sqlitePath, string? postgresConnectionString, Profile profile,
        BoundScope? publisherScope = null, bool actorUserTaskWaits = false, bool upgradeActorStoreFormat = false)
    {
        // Actor user task waits read the committed checkpoint of an ordinary root, which only the shipped format holds.
        if (actorUserTaskWaits && profile != Profile.Shipped)
            throw new InvalidOperationException("This store does not support Actor user task waits.");
        var node = $"foundation-kernel-{Environment.ProcessId}-{Guid.NewGuid():N}";
        return provider?.Trim().ToLowerInvariant() switch
        {
            "sqlite" when !string.IsNullOrWhiteSpace(sqlitePath) && string.IsNullOrWhiteSpace(postgresConnectionString) =>
                new Sqlite(node, Path.GetFullPath(sqlitePath), profile, publisherScope, actorUserTaskWaits, upgradeActorStoreFormat),
            // Without a connection string of its own, the PostgreSQL kernel shares the Runtime store's (bound at start).
            "postgresql" when string.IsNullOrWhiteSpace(sqlitePath) =>
                new Postgres(node, string.IsNullOrWhiteSpace(postgresConnectionString) ? null : postgresConnectionString, profile,
                    publisherScope, actorUserTaskWaits, upgradeActorStoreFormat),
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
            });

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

    private sealed class Sqlite(string node, string path, Profile profile, BoundScope? publisherScope, bool actorUserTaskWaits, bool upgradeActorStoreFormat) : KernelShellStorage
    {
        private SqliteEmbeddedFoundation? _foundation = profile switch
        {
            Profile.ManagedSchedules => SqliteEmbeddedFoundation.ForManagedSchedulesQualification(path, node, WorkflowActor.ActorType),
            Profile.PreparedStarts or Profile.InlineStarts or Profile.EventStarts or Profile.EventStartReceipts or Profile.EventStartScan or
                Profile.SharedActivation or Profile.DirectTestRuns or Profile.EphemeralTestRuns or Profile.PublicEventHost or Profile.AttachedTestRuns or
                Profile.HeldEphemeralHttp or Profile.RetainedHttpResponse or Profile.PreparedHttpWaits => null,
            Profile.Shipped when SqliteEmbeddedHosting.TakesPreparedStarts => null,
            _ => new(path, node, WorkflowActor.ActorType)
        };

        private SqliteEmbeddedFoundation Foundation => _foundation ??
            throw new InvalidOperationException("Install the SQLite prepared-start store before opening it.");

        public override bool TakesSelfSends => SqliteEmbeddedHosting.TakesSelfSends;
        public override bool TakesTimers => SqliteEmbeddedHosting.TakesTimers;
        public override bool TakesChildren => SqliteEmbeddedHosting.TakesChildren;
        public override bool TakesHttpWaits => SqliteEmbeddedHosting.TakesHttpWaits;
        public override bool TakesManagedSchedules => TakesPreparedStarts || Foundation.TakesManagedSchedules;
        public override bool TakesPreparedStarts => profile is Profile.PreparedStarts or Profile.InlineStarts or Profile.DirectTestRuns || TakesEventStarts ||
            (profile is Profile.Shipped or Profile.RetainedHttpResponse or Profile.PreparedHttpWaits) && SqliteEmbeddedHosting.TakesPreparedStarts;
        internal override bool TakesDirectTestRuns => profile == Profile.DirectTestRuns || TakesEphemeralTestRuns;
        internal override bool TakesEphemeralTestRuns => profile == Profile.EphemeralTestRuns || TakesAttachedTestRuns;
        internal override bool TakesAttachedTestRuns => profile == Profile.AttachedTestRuns || TakesHeldEphemeralHttp;
        private bool UsesShippedStandaloneSources => profile == Profile.Shipped && publisherScope is not null;
        internal override bool TakesRetainedHttpResponse => UsesShippedStandaloneSources ||
            profile is Profile.RetainedHttpResponse or Profile.PreparedHttpWaits;
        internal override bool TakesPreparedHttpWaits => UsesShippedStandaloneSources ||
            profile == Profile.PreparedHttpWaits;
        internal override bool TakesAuthoredStandaloneEvents => UsesShippedStandaloneSources;
        internal override bool TakesUserTaskWaits => actorUserTaskWaits;
        internal override bool TakesAssignmentCapture => profile == Profile.Shipped;

        internal override IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope) =>
            Foundation.BindAuthoredStandaloneEvents(scope);
        internal override bool TakesHeldEphemeralHttp => profile is Profile.Shipped or Profile.RetainedHttpResponse or Profile.PreparedHttpWaits
            ? SqliteEmbeddedHosting.TakesHeldEphemeralHttpTestRuns
            : profile == Profile.HeldEphemeralHttp;
        internal override bool TakesEventStarts => profile is Profile.Shipped or Profile.RetainedHttpResponse or Profile.PreparedHttpWaits
            ? SqliteEmbeddedHosting.TakesEventStarts
            : profile == Profile.EventStarts || RetainsEventStartReceipts;
        internal override bool RetainsEventStartReceipts => profile is Profile.Shipped or Profile.RetainedHttpResponse or Profile.PreparedHttpWaits
            ? SqliteEmbeddedHosting.RetainsEventStartReceipts
            : profile == Profile.EventStartReceipts || TakesOrderedEventScan;
        internal override bool TakesOrderedEventScan => profile is Profile.Shipped or Profile.RetainedHttpResponse or Profile.PreparedHttpWaits
            ? SqliteEmbeddedHosting.TakesOrderedEventScan
            : profile is Profile.EventStartScan or Profile.SharedActivation or Profile.PublicEventHost || TakesEphemeralTestRuns;
        internal override IEventStartAdmissions BindEventStarts(BoundScope scope) => Foundation.BindEventStarts(scope);
        public override bool TakesInlineStarts => profile is Profile.Shipped or Profile.RetainedHttpResponse or Profile.PreparedHttpWaits
            ? SqliteEmbeddedHosting.TakesInlineStarts
            : profile is Profile.InlineStarts or Profile.SharedActivation or Profile.PublicEventHost || TakesEphemeralTestRuns;
        public override IProtectedRootStarts BindPublishedStarts(BoundScope scope) => Foundation.BindProtectedRootStarts(scope);
        internal override IPreparedRootStartHandoff BindPreparedStartQualification(BoundScope scope) =>
            Foundation.BindPreparedRootStartQualification(scope);

        public override ValueTask<KernelScheduleProvider> OpenSchedulesAsync(BoundScope scope, CancellationToken token) =>
            ValueTask.FromResult(BindSchedules(scope, Foundation.BindScheduleControls(ScheduleActor.ActorType),
                Foundation.BindScheduleOccurrences(scope, ScheduleActor.ActorType)));
        public override async Task InstallAsync(CancellationToken token, ProtectRootStartAsync? protectRootStart = null)
        {
            if (TakesPreparedStarts)
            {
                ArgumentNullException.ThrowIfNull(protectRootStart);
                _foundation ??= profile switch
                {
                    Profile.EventStarts => SqliteEmbeddedFoundation.ForEventStartsQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.EventStartReceipts => SqliteEmbeddedFoundation.ForEventStartReceiptsQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.EventStartScan => SqliteEmbeddedFoundation.ForEventStartScanQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.SharedActivation => SqliteEmbeddedFoundation.ForSharedActivationQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.PublicEventHost => SqliteEmbeddedFoundation.ForPublicEventHostQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.InlineStarts => SqliteEmbeddedFoundation.ForInlineStartsQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.PreparedStarts => SqliteEmbeddedFoundation.ForPreparedStartsQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.DirectTestRuns => SqliteEmbeddedFoundation.ForDirectTestRunQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.EphemeralTestRuns => SqliteEmbeddedFoundation.ForEphemeralTestRunQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.AttachedTestRuns => SqliteEmbeddedFoundation.ForAttachedTestRunQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.PreparedHttpWaits => SqliteEmbeddedFoundation.ForPreparedWaitQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.RetainedHttpResponse => SqliteEmbeddedFoundation.ForRetainedResponseQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.HeldEphemeralHttp => SqliteEmbeddedFoundation.ForHeldEphemeralHttpQualification(path, node, WorkflowActor.ActorType, protectRootStart),
                    Profile.Shipped when !upgradeActorStoreFormat => SqliteEmbeddedFoundation.WithFailedDeliveryRecovery(path, node,
                        WorkflowActor.ActorType, protectRootStart, publisherScope),
                    _ => SqliteEmbeddedFoundation.WithRootStartProtection(path, node, WorkflowActor.ActorType, protectRootStart, publisherScope)
                };
            }
            if (upgradeActorStoreFormat) await Foundation.UpgradeShippedFormatAsync(token);
            await Foundation.InstallShippedAsync(token);
        }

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
        private readonly Profile _profile;
        private readonly BoundScope? _publisherScope;
        private readonly bool _actorUserTaskWaits, _upgradeActorStoreFormat;
        private string? _connectionString;

        public Postgres(string node, string? connectionString, Profile profile, BoundScope? publisherScope, bool actorUserTaskWaits, bool upgradeActorStoreFormat)
        {
            _node = node;
            _profile = profile;
            _publisherScope = publisherScope;
            _actorUserTaskWaits = actorUserTaskWaits;
            _upgradeActorStoreFormat = upgradeActorStoreFormat;
            // The same defaults every Elsa EF module applies, so a string shared with the Runtime store stays one string.
            _connectionString = connectionString is null ? null : EfPostgresConnectionDefaults.Apply(connectionString);
            _options = Options(_connectionString);
            if (!TakesPreparedStarts) _requests = PostgresPreviewHosting.CreateRequests(OpenDatabase, node, WorkflowActor.ActorType);
        }

        public override bool TakesSelfSends => PostgresPreviewHosting.TakesSelfSends(OpenDatabase);
        public override bool TakesTimers => PostgresPreviewHosting.TakesTimers(OpenDatabase);
        public override bool TakesChildren => PostgresPreviewHosting.TakesChildren(OpenDatabase);
        public override bool TakesHttpWaits => PostgresPreviewHosting.TakesHttpWaits(OpenDatabase);
        public override bool TakesManagedSchedules => PostgresPreviewHosting.TakesManagedSchedules(OpenDatabase);
        internal override bool CanSharePublicationState => true;
        public override bool TakesPreparedStarts => PostgresPreviewHosting.TakesPreparedStarts(OpenDatabase);
        internal override bool TakesDirectTestRuns => _profile == Profile.DirectTestRuns || TakesEphemeralTestRuns;
        internal override bool TakesEphemeralTestRuns => _profile == Profile.EphemeralTestRuns || TakesAttachedTestRuns;
        internal override bool TakesAttachedTestRuns => _profile == Profile.AttachedTestRuns || TakesHeldEphemeralHttp;
        private bool UsesShippedStandaloneSources => _profile == Profile.Shipped && _publisherScope is not null;
        internal override bool TakesRetainedHttpResponse => UsesShippedStandaloneSources ||
            _profile is Profile.RetainedHttpResponse or Profile.PreparedHttpWaits;
        internal override bool TakesPreparedHttpWaits => UsesShippedStandaloneSources ||
            _profile == Profile.PreparedHttpWaits;
        internal override bool TakesAuthoredStandaloneEvents => UsesShippedStandaloneSources;
        internal override bool TakesUserTaskWaits => _actorUserTaskWaits;
        internal override bool TakesAssignmentCapture => _profile == Profile.Shipped;

        internal override IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(BoundScope scope) =>
            PostgresPreviewHosting.BindAuthoredStandaloneEvents(OpenDatabase, scope);
        internal override bool TakesHeldEphemeralHttp => PostgresPreviewHosting.TakesHeldEphemeralHttpTestRuns(OpenDatabase);
        internal override bool TakesEventStarts => PostgresPreviewHosting.TakesEventStarts(OpenDatabase);
        internal override bool RetainsEventStartReceipts => PostgresPreviewHosting.RetainsEventStartReceipts(OpenDatabase);
        internal override bool TakesOrderedEventScan => PostgresPreviewHosting.TakesOrderedEventScan(OpenDatabase);
        internal override IEventStartAdmissions BindEventStarts(BoundScope scope) => PostgresPreviewHosting.BindEventStarts(OpenDatabase, scope, Requests);
        public override bool TakesInlineStarts => PostgresPreviewHosting.TakesInlineStarts(OpenDatabase);
        public override IProtectedRootStarts BindPublishedStarts(BoundScope scope) => Requests.BindProtectedRootStarts(scope);
        internal override string? AtomicAdmissionConnectionString => _connectionString;
        internal override bool SupportsAtomicAdmission => true;

        internal override Task InstallBeforeMigrationsAsync(CancellationToken token) => _profile == Profile.Shipped && !_upgradeActorStoreFormat
            ? PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(_options, WorkflowActor.ActorType, protectsStarts: true, _publisherScope,
                sharedDatabase: true, token)
            : Task.CompletedTask;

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
            throw new InvalidOperationException("Install the PostgreSQL prepared-start store before opening it.");

        public override async Task InstallAsync(CancellationToken token, ProtectRootStartAsync? protectRootStart = null)
        {
            switch (_profile)
            {
                case Profile.EventStarts:
                    await PostgresPreviewHosting.InstallEventStartsQualificationAsync(_options, token);
                    break;
                case Profile.EventStartReceipts:
                    await PostgresPreviewHosting.InstallEventStartReceiptsQualificationAsync(_options, token);
                    break;
                case Profile.EventStartScan:
                    await PostgresPreviewHosting.InstallEventStartScanQualificationAsync(_options, token);
                    break;
                case Profile.SharedActivation:
                    await PostgresPreviewHosting.InstallSharedActivationQualificationAsync(_options, token);
                    break;
                case Profile.PublicEventHost:
                    await PostgresPreviewHosting.InstallPublicEventHostQualificationAsync(_options, WorkflowActor.ActorType, protectsStarts: true, token);
                    break;
                case Profile.InlineStarts:
                    await PostgresPreviewHosting.InstallInlineStartsQualificationAsync(_options, token);
                    break;
                case Profile.DirectTestRuns:
                    await PostgresPreviewHosting.InstallDirectTestRunQualificationAsync(_options, token);
                    break;
                case Profile.EphemeralTestRuns:
                    await PostgresPreviewHosting.InstallEphemeralTestRunQualificationAsync(_options, token);
                    break;
                case Profile.AttachedTestRuns:
                    await PostgresPreviewHosting.InstallAttachedTestRunQualificationAsync(_options, token);
                    break;
                case Profile.PreparedHttpWaits:
                    await PostgresPreviewHosting.InstallPreparedWaitQualificationAsync(_options, WorkflowActor.ActorType, token);
                    break;
                case Profile.RetainedHttpResponse:
                    await PostgresPreviewHosting.InstallRetainedResponseQualificationAsync(_options, WorkflowActor.ActorType, token);
                    break;
                case Profile.HeldEphemeralHttp:
                    await PostgresPreviewHosting.InstallHeldEphemeralHttpQualificationAsync(_options, token);
                    break;
                case Profile.PreparedStarts:
                    await PostgresPreviewHosting.InstallPreparedStartsQualificationAsync(_options, token);
                    break;
                case Profile.ManagedSchedules:
                    await PostgresPreviewHosting.InstallManagedSchedulesQualificationAsync(_options, token);
                    break;
                default:
                    if (_upgradeActorStoreFormat)
                        await PostgresPreviewHosting.UpgradeShippedFormatAsync(_options, WorkflowActor.ActorType, protectsStarts: true, _publisherScope, token);
                    else
                        // A store that shares the Runtime database installs beside the tables other modules (or host-owned
                        // migrations such as OpenIddict's) created before the shell started (#6350).
                        await PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(_options, WorkflowActor.ActorType, protectsStarts: true, _publisherScope,
                            sharedDatabase: SharesRuntimeConnection, token);
                    break;
            }
            if (TakesPreparedStarts)
            {
                ArgumentNullException.ThrowIfNull(protectRootStart);
                _protectRootStart = protectRootStart;
                _requests ??= PostgresPreviewHosting.CreateRequestsWithRootStartProtection(OpenDatabase, _node,
                    WorkflowActor.ActorType, protectRootStart);
            }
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

        private KernelDb OpenDatabase() => _profile switch
        {
            Profile.ManagedSchedules => PostgresPreviewHosting.CreateManagedSchedulesQualificationContext(_options),
            Profile.PreparedStarts => PostgresPreviewHosting.CreatePreparedStartsQualificationContext(_options),
            Profile.EventStarts => PostgresPreviewHosting.CreateEventStartsQualificationContext(_options),
            Profile.EventStartReceipts => PostgresPreviewHosting.CreateEventStartReceiptsQualificationContext(_options),
            Profile.EventStartScan => PostgresPreviewHosting.CreateEventStartScanQualificationContext(_options),
            Profile.SharedActivation => PostgresPreviewHosting.CreateSharedActivationQualificationContext(_options),
            Profile.PublicEventHost => PostgresPreviewHosting.CreatePublicEventHostQualificationContext(_options, WorkflowActor.ActorType, protectsStarts: true),
            Profile.InlineStarts => PostgresPreviewHosting.CreateInlineStartsQualificationContext(_options),
            Profile.DirectTestRuns => PostgresPreviewHosting.CreateDirectTestRunQualificationContext(_options),
            Profile.EphemeralTestRuns => PostgresPreviewHosting.CreateEphemeralTestRunQualificationContext(_options),
            Profile.AttachedTestRuns => PostgresPreviewHosting.CreateAttachedTestRunQualificationContext(_options),
            Profile.PreparedHttpWaits => PostgresPreviewHosting.CreatePreparedWaitQualificationContext(_options, WorkflowActor.ActorType),
            Profile.RetainedHttpResponse => PostgresPreviewHosting.CreateRetainedResponseQualificationContext(_options, WorkflowActor.ActorType),
            Profile.HeldEphemeralHttp => PostgresPreviewHosting.CreateHeldEphemeralHttpQualificationContext(_options),
            Profile.Shipped when !_upgradeActorStoreFormat => PostgresPreviewHosting.CreateFailedDeliveryRecoveryContext(_options,
                WorkflowActor.ActorType, protectsStarts: true, _publisherScope),
            _ => PostgresPreviewHosting.CreateShippedContext(_options, WorkflowActor.ActorType, protectsStarts: true, _publisherScope)
        };
    }
}

internal sealed record KernelShellFoundation(IIngress Ingress, IActorReads Reads, IActorRetentionPolicies RetentionPolicies,
    Func<BoundScope, ActorRef, string, CancellationToken, ValueTask<Admission>> AdmitRetentionDelete);
