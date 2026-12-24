using Kernel.Durable;
using Kernel.Foundation.Hosting;
using Kernel.EntityFramework;
using Kernel.Runtime.Hosting;
using Microsoft.Extensions.Logging;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Sqlite;

/// <summary>Composes one shipped Embedded owner and its caller interface over a dedicated SQLite file.</summary>
/// <remarks>Prepare the file with <see cref="PrepareStoreAsync"/> on this instance before starting the owner or using the interfaces.</remarks>
public sealed partial class SqliteEmbeddedFoundation : Contract.IActorRetentionPolicies
{
    private string? pickupScheduleType;
    private Contract.BoundScope? pickupPublisher;
    internal bool AssignmentPickupSelected => pickupScheduleType is not null;

    internal static SqliteEmbeddedFoundation ForHostedPickup(string path, string node, string actorType,
        string scheduleActorType, ProtectRootStartAsync protect, Contract.BoundScope? publisher)
    {
        RootScheduleInventory.RequireActorType(scheduleActorType);
        if (scheduleActorType == actorType)
            throw new ArgumentException("The schedule actor must be distinct from the primary actor.", nameof(scheduleActorType));
        return new SqliteEmbeddedFoundation(path, node, actorType, qualificationFormat: null, protect, publisher)
        {
            pickupScheduleType = scheduleActorType,
            pickupPublisher = publisher
        };
    }

    internal SqliteEmbeddedHostedService CreatePickupOwner(Contract.BoundScope scope, Contract.IActorType actor,
        Contract.IActorType? auxiliary, LocalPickupPreflights preflights, ProtectChildBirthsAsync? protectChildren,
        InlineRootRequests? inlineStarts, Action<string> endProcess, Func<Contract.ActorHeader, TimeSpan?> retentionWindow,
        ILogger<SqliteEmbeddedHostedService> logger)
    {
        ArgumentNullException.ThrowIfNull(preflights);
        if (pickupScheduleType is not { } scheduleModel)
            throw new InvalidOperationException("The dedicated SQLite pickup format has not been selected.");
        if (inlineStarts is not null) ArgumentNullException.ThrowIfNull(protectChildren);
        var runner = preflights.BindOwner(scope, actor, auxiliary, actorType, scheduleModel, pickupPublisher,
            (job, reference, schedule, token) => SqliteEmbeddedHosting.MatchesSchedulePickupAsync(
                InstalledPath, actorType, requests.Value, job.Tenant, schedule.Definition, schedule.ScheduleKey,
                reference.Id, job.Actor, job.Partition, scheduleModel, token));
        return CreateHostedServiceCore(actor, endProcess, retentionWindow, null, true, logger, auxiliary,
            protectChildren, inlineStarts, runner);
    }

    private readonly string path;
    private readonly string node;
    private readonly string actorType;
    private readonly StoreFormat? qualificationFormat;
    private readonly RootPublicEventHost publicEventHost;
    private readonly Lazy<SqliteEmbeddedHosting.SqliteDirectRequests> requests;
    private readonly SemaphoreSlim installation = new(1, 1);
    private string? installedPath;

    /// <summary>Binds the database, owner identity and actor type for the shipped Embedded composition.</summary>
    public SqliteEmbeddedFoundation(string databasePath, string node, string actorType)
        : this(databasePath, node, actorType, qualificationFormat: null) { }

    /// <summary>Binds the shipped Embedded composition with trusted protection for held root starts.</summary>
    public static SqliteEmbeddedFoundation WithRootStartProtection(string databasePath, string node, string actorType,
        ProtectRootStartAsync protectRootStart) =>
        WithRootStartProtection(databasePath, node, actorType, protectRootStart, publisherScope: null);

    /// <summary>Binds protected root starts and optionally enables the shipped standalone Event publisher.</summary>
    public static SqliteEmbeddedFoundation WithRootStartProtection(string databasePath, string node, string actorType,
        ProtectRootStartAsync protectRootStart, Contract.BoundScope? publisherScope)
    {
        ArgumentNullException.ThrowIfNull(protectRootStart);
        if (publisherScope is { IsHostIsolated: true })
            throw new ArgumentException("An isolated scope cannot publish standalone Events.", nameof(publisherScope));
        return new(databasePath, node, actorType, qualificationFormat: null, protectRootStart, publisherScope);
    }

    internal static SqliteEmbeddedFoundation ForParkedTimedJobsQualification(string databasePath, string node, string actorType,
        ProtectRootStartAsync protectRootStart) =>
        new(databasePath, node, actorType, StoreFormat.RootParkedTimedJobsQualification, protectRootStart);

    internal SqliteEmbeddedHosting.SqliteDirectRequests EventStarts => requests.Value;

    /// <summary>Binds a reader and acknowledgement edge to the installed ordinary publisher scope.</summary>
    public IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(Contract.BoundScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return requests.Value.BindAuthoredStandaloneEvents(scope);
    }

    private SqliteEmbeddedFoundation(string databasePath, string node, string actorType, StoreFormat? qualificationFormat,
        ProtectRootStartAsync? protectRootStart = null, Contract.BoundScope? publisherScope = null)
    {
        path = Path.GetFullPath(databasePath);
        this.node = node;
        this.actorType = actorType;
        this.qualificationFormat = qualificationFormat;
        publicEventHost = new(actorType, protectRootStart is not null) { AuthoredStandaloneTenant = publisherScope?.Tenant };
        requests = new(() => SqliteEmbeddedHosting.CreateRequests(InstalledPath, node, actorType,
            qualificationFormat: qualificationFormat, protectRootStart: protectRootStart, authoredStandaloneTenant: publisherScope?.Tenant),
            LazyThreadSafetyMode.PublicationOnly);
    }

    /// <summary>
    /// Runs <paramref name="migrate"/> on the file's connection string while this process holds the file, writes the starting rows of a
    /// new store or checks that an existing one belongs to this host, and binds future operations to the resolved path.
    /// </summary>
    public async Task PrepareStoreAsync(Func<string, CancellationToken, Task> migrate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(migrate);
        await installation.WaitAsync(cancellationToken);
        try
        {
            var verified = await SqliteEmbeddedHosting.InstallShippedFileAsync(installedPath ?? path, cancellationToken, qualificationFormat, publicEventHost, migrate);
            Volatile.Write(ref installedPath, verified);
        }
        finally { installation.Release(); }
    }

    private string InstalledPath => Volatile.Read(ref installedPath) ??
        throw new InvalidOperationException("Prepare the SQLite store before using it.");

    /// <summary>Creates the host service whose reply edge also serves <see cref="OpenIngressAsync"/>.</summary>
    public SqliteEmbeddedHostedService CreateHostedService(Contract.IActorType actor, Action<string> endProcess,
        LoopOptions? options = null, bool fenceInBatch = true, ILogger<SqliteEmbeddedHostedService>? logger = null) =>
        CreateHostedServiceWithRetention(actor, endProcess, null, options, fenceInBatch, logger);

    /// <summary>Creates a hosted owner that rechecks retention eligibility under the supplied host policy.</summary>
    public SqliteEmbeddedHostedService CreateHostedServiceWithRetention(Contract.IActorType actor, Action<string> endProcess,
        Func<Contract.ActorHeader, TimeSpan?>? retentionWindow, LoopOptions? options = null, bool fenceInBatch = true,
        ILogger<SqliteEmbeddedHostedService>? logger = null) =>
        CreateHostedServiceCore(actor, endProcess, retentionWindow, options, fenceInBatch, logger, auxiliaryActor: null);

    /// <summary>Creates one owner for the primary actor and a distinct auxiliary actor on a qualified store.</summary>
    public SqliteEmbeddedHostedService CreateHostedServiceWithAuxiliaryActor(Contract.IActorType actor, Contract.IActorType auxiliaryActor,
        Action<string> endProcess, Func<Contract.ActorHeader, TimeSpan?>? retentionWindow = null, LoopOptions? options = null,
        bool fenceInBatch = true, ILogger<SqliteEmbeddedHostedService>? logger = null)
    {
        Kernel.Durable.ActorAdapter.RequireAuxiliaryActor(actor, auxiliaryActor);
        return CreateHostedServiceCore(actor, endProcess, retentionWindow, options, fenceInBatch, logger, auxiliaryActor);
    }

    /// <summary>Creates an owner that protects every prepared child birth before committing its parent checkpoint.</summary>
    public SqliteEmbeddedHostedService CreateHostedServiceWithChildBirthProtection(Contract.IActorType actor,
        ProtectChildBirthsAsync protectChildBirths, Action<string> endProcess,
        Func<Contract.ActorHeader, TimeSpan?>? retentionWindow = null, LoopOptions? options = null,
        bool fenceInBatch = true, ILogger<SqliteEmbeddedHostedService>? logger = null, Contract.IActorType? auxiliaryActor = null)
    {
        ArgumentNullException.ThrowIfNull(protectChildBirths);
        if (auxiliaryActor is not null) Kernel.Durable.ActorAdapter.RequireAuxiliaryActor(actor, auxiliaryActor);
        return CreateHostedServiceCore(actor, endProcess, retentionWindow, options, fenceInBatch, logger, auxiliaryActor, protectChildBirths);
    }

    /// <summary>Creates the SQLite owner with inline start promotion.</summary>
    public SqliteEmbeddedHostedService CreateInlineQualification(Contract.IActorType actor, Contract.IActorType? auxiliaryActor,
        ProtectChildBirthsAsync protectChildren, InlineRootRequests inlineStarts, Action<string> endProcess,
        Func<Contract.ActorHeader, TimeSpan?> retentionWindow, ILogger<SqliteEmbeddedHostedService> logger)
    {
        ArgumentNullException.ThrowIfNull(protectChildren);
        ArgumentNullException.ThrowIfNull(inlineStarts);
        if (auxiliaryActor is not null) Kernel.Durable.ActorAdapter.RequireAuxiliaryActor(actor, auxiliaryActor);
        return CreateHostedServiceCore(actor, endProcess, retentionWindow, null, true, logger, auxiliaryActor, protectChildren, inlineStarts);
    }

    private SqliteEmbeddedHostedService CreateHostedServiceCore(Contract.IActorType actor, Action<string> endProcess,
        Func<Contract.ActorHeader, TimeSpan?>? retentionWindow, LoopOptions? options, bool fenceInBatch,
        ILogger<SqliteEmbeddedHostedService>? logger, Contract.IActorType? auxiliaryActor, ProtectChildBirthsAsync? protectChildBirths = null,
        InlineRootRequests? inlineStarts = null, QualifiedWorkerPickup? workerPickup = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Type != actorType) throw new ArgumentException("The actor type must match the Embedded foundation.", nameof(actor));
        if (AssignmentPickupSelected && workerPickup is null)
            throw new InvalidOperationException("The dedicated SQLite format requires its bound pickup owner.");
        return SqliteEmbeddedHostedService.ForShipped(node, actor, endProcess, options, fenceInBatch, logger,
            () => (InstalledPath, requests.Value), retentionWindow, auxiliaryActor, protectChildBirths, inlineStarts, workerPickup: workerPickup);
    }

    /// <summary>Confirms an exact protected child in this foundation's installed file.</summary>
    public ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(Contract.BoundScope scope, Contract.ActorRef child,
        string issuance, CancellationToken cancellationToken = default) =>
        SqliteEmbeddedHosting.ConfirmChildBirthAsync(InstalledPath, qualificationFormat, scope, child, issuance, cancellationToken);

    /// <summary>Opens durable ingress and held requests routed to this foundation's owner.</summary>
    public Task<Contract.IIngress> OpenIngressAsync(CancellationToken cancellationToken = default) =>
        SqliteEmbeddedHosting.OpenFoundationWithRequestsAsync(InstalledPath, actorType, requests.Value, cancellationToken);

    /// <summary>Binds one-way protected starts to this installed SQLite file and the host's selected tenant.</summary>
    public IProtectedRootStarts BindProtectedRootStarts(Contract.BoundScope scope) => requests.Value.BindProtectedRootStarts(scope);

    /// <summary>Binds the private source-owned handoff to the installed file and selected tenant.</summary>
    public IPreparedRootStartHandoff BindPreparedRootStartQualification(Contract.BoundScope scope)
    {
        _ = BindProtectedRootStarts(scope);
        return new BoundPreparedRootStartHandoff(protect => requests.Value.BindProtectedRootStarts(scope, protect),
            (actor, issuance, token) => HasAcceptedPreparedStartAsync(scope, actor, issuance, token),
            (actor, issuance, token) => ConfirmPreparedStartAsync(scope, actor, issuance, token),
            (actor, issuance, key, token) => requests.Value.ReadRetainedRootResponseAsync(scope, actor, issuance, key, token),
            (operation, sourceDigest, deliveries, allowNew, token) => requests.Value.DeliverPreparedWaitsAsync(scope, operation, sourceDigest, deliveries, allowNew, token),
            (executable, token) => HasLiveExecutableAsync(scope, executable, token));
    }

    /// <summary>Whether a non-retired root of the scope, or a birth not yet turned, carries the executable label.
    /// A busy file or a timeout yields null: the answer is uncertain.</summary>
    internal async Task<bool?> HasLiveExecutableAsync(Contract.BoundScope scope, string executable,
        CancellationToken cancellationToken = default)
    {
        try { return await requests.Value.HasLiveExecutableAsync(scope, executable, cancellationToken); }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is TimeoutException or Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 })
        {
            return null;
        }
    }

    /// <summary>Confirms an exact protected held start under the installed root source.</summary>
    public Task<RootStartProof> ConfirmPreparedStartAsync(Contract.BoundScope scope, Contract.ActorRef actor, string issuance,
        CancellationToken cancellationToken = default) =>
        requests.Value.ConfirmHeldStartAsync(scope, actor, issuance, cancellationToken);

    // Separately proves admission without changing the lifetime proof used for releasing executable pins.
    internal Task<bool> HasAcceptedPreparedStartAsync(Contract.BoundScope scope, Contract.ActorRef actor, string issuance,
        CancellationToken cancellationToken = default) =>
        requests.Value.HasAcceptedPreparedStartAsync(scope, actor, issuance, cancellationToken);

    /// <summary>Removes one bounded page of expired held-root preparations for this scope.</summary>
    public Task<int> PrunePreparedStartsAsync(Contract.BoundScope scope, CancellationToken cancellationToken = default) =>
        requests.Value.PruneHeldStartsAsync(scope, cancellationToken);

    /// <summary>Opens installed ingress with the host's authorization for each exact operator target.</summary>
    public Task<Contract.IIngress> OpenIngressWithOperatorsAsync(Func<Contract.BoundScope, Contract.ActorRef, string, bool> authorize,
        CancellationToken cancellationToken) =>
        SqliteEmbeddedHosting.OpenFoundationWithOperatorsAsync(InstalledPath, actorType, authorize, requests.Value, cancellationToken);

    /// <summary>Binds the trusted control transport to the host's chosen auxiliary schedule actor.</summary>
    public Contract.IScheduleRootControls BindScheduleControls(string scheduleActorType)
    {
        RootScheduleInventory.RequireActorType(scheduleActorType);
        if (scheduleActorType == actorType)
            throw new ArgumentException("The schedule actor must be distinct from the primary actor.", nameof(scheduleActorType));
        RequireRegisteredPickupSchedule(scheduleActorType);
        return new ScheduleControls(this, scheduleActorType);
    }

    private sealed class ScheduleControls(SqliteEmbeddedFoundation foundation, string scheduleActorType) : Contract.IScheduleRootControls
    {
        public ValueTask<Contract.ScheduleControlResult> ApplyScheduleControlAsync(Contract.BoundScope scope,
            string definition, string scheduleKey, long revision, Contract.ScheduleControlKind kind, string? setHeader,
            CancellationToken cancellationToken) => ApplyAsync(scope,
                ScheduleControlIntent.Managed(definition, scheduleKey, revision, kind, setHeader), cancellationToken);

        public ValueTask<Contract.ScheduleControlResult> ApplyRecurringEventControlAsync(Contract.BoundScope scope,
            string eventKey, long revision, Contract.ScheduleControlKind kind, string? setHeader,
            CancellationToken cancellationToken) => ApplyAsync(scope,
                ScheduleControlIntent.RecurringEvent(eventKey, revision, kind, setHeader), cancellationToken);

        private ValueTask<Contract.ScheduleControlResult> ApplyAsync(Contract.BoundScope scope, ScheduleControlIntent intent,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(scope);
            return SqliteEmbeddedHosting.ApplyScheduleControlAsync(foundation.InstalledPath, foundation.qualificationFormat,
                scope.Tenant, scheduleActorType, intent, cancellationToken);
        }
    }

    /// <summary>Submits a projected terminal selection from the trusted host retention worker.</summary>
    public ValueTask<Contract.Admission> AdmitRetentionDeleteAsync(Contract.BoundScope scope, Contract.ActorRef actor,
        string selection, CancellationToken cancellationToken = default) =>
        SqliteEmbeddedHosting.AdmitRetentionDeleteAsync(InstalledPath, scope, actor, selection, requests.Value.DeduplicationWindow,
            cancellationToken, qualificationFormat);

    /// <summary>Creates a paged reader of committed roots, inboxes and journals.</summary>
    ValueTask<Contract.ActorRetentionPolicy> Contract.IActorRetentionPolicies.ReadRetentionPolicyAsync(
        Contract.BoundScope scope, CancellationToken cancellationToken) =>
        SqliteEmbeddedHosting.RunRetentionPolicyAsync(InstalledPath, qualificationFormat,
            store => store.ReadRootRetentionPolicyAsync(scope, actorType, cancellationToken), cancellationToken);

    ValueTask<Contract.ActorRetentionPolicyChange> Contract.IActorRetentionPolicies.TryApplyRetentionPolicyAsync(
        Contract.BoundScope scope, long expectedRevision, Contract.ActorRetentionWindows proposed, long automaticNewlyEligibleLimit,
        string? confirmation, CancellationToken cancellationToken) =>
        SqliteEmbeddedHosting.RunRetentionPolicyAsync(InstalledPath, qualificationFormat,
            store => store.TryApplyRootRetentionPolicyAsync(scope, actorType, expectedRevision, proposed, automaticNewlyEligibleLimit, confirmation, cancellationToken),
            cancellationToken);

    public Contract.IActorReads CreateReads(int pageSize = 100) => SqliteEmbeddedHosting.CreateFoundationReads(InstalledPath, pageSize, qualificationFormat);

    /// <summary>Reads the store clock used to set held-request deadlines.</summary>
    public ValueTask<long> ReadClockAsync(CancellationToken cancellationToken = default) => requests.Value.ReadClockAsync(cancellationToken);
}
