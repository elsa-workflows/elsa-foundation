using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.Extensions.Logging;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.Sqlite;

/// <summary>Composes one shipped Embedded owner and its caller interface over a dedicated SQLite file.</summary>
/// <remarks>Prepare the file with <see cref="PrepareStoreAsync"/> on this instance before starting the owner or using the interfaces.</remarks>
public sealed partial class SqliteEmbeddedFoundation : Contract.IActorRetentionPolicies
{
    private readonly string path;
    private readonly string node;
    private readonly string actorType;
    private readonly RootPublicEventHost publicEventHost;
    private readonly Lazy<SqliteEmbeddedHosting.SqliteDirectRequests> requests;
    private readonly SemaphoreSlim installation = new(1, 1);
    private string? installedPath;

    /// <summary>Binds the database, owner identity and actor type for the shipped Embedded composition.</summary>
    public SqliteEmbeddedFoundation(string databasePath, string node, string actorType)
        : this(databasePath, node, actorType, protectRootStart: null, publisherScope: null, RootAdmissionPressure.DefaultTenantRequestsPerSecond) { }

    /// <summary>Binds protected root starts and optionally enables the shipped standalone Event publisher.</summary>
    /// <param name="tenantRequestsPerSecond">How many starts, and separately how many messages, one tenant may send per second.</param>
    public static SqliteEmbeddedFoundation WithRootStartProtection(string databasePath, string node, string actorType,
        ProtectRootStartAsync protectRootStart, int tenantRequestsPerSecond, Contract.BoundScope? publisherScope = null)
    {
        ArgumentNullException.ThrowIfNull(protectRootStart);
        if (publisherScope is { IsHostIsolated: true })
            throw new ArgumentException("An isolated scope cannot publish standalone Events.", nameof(publisherScope));
        return new(databasePath, node, actorType, protectRootStart, publisherScope, tenantRequestsPerSecond);
    }

    internal SqliteEmbeddedHosting.SqliteDirectRequests EventStarts => requests.Value;

    /// <summary>Binds a reader and acknowledgement edge to the installed ordinary publisher scope.</summary>
    public IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(Contract.BoundScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return requests.Value.BindAuthoredStandaloneEvents(scope);
    }

    private SqliteEmbeddedFoundation(string databasePath, string node, string actorType,
        ProtectRootStartAsync? protectRootStart, Contract.BoundScope? publisherScope, int tenantRequestsPerSecond)
    {
        path = Path.GetFullPath(databasePath);
        this.node = node;
        this.actorType = actorType;
        publicEventHost = new(actorType) { AuthoredStandaloneTenant = publisherScope?.Tenant };
        requests = new(() => SqliteEmbeddedHosting.CreateRequests(InstalledPath, node, actorType,
            pressure: RootAdmissionPressure.CreateDefault(tenantRequestsPerSecond), protectRootStart: protectRootStart, authoredStandaloneTenant: publisherScope?.Tenant),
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
            var verified = await SqliteEmbeddedHosting.InstallShippedFileAsync(installedPath ?? path, cancellationToken, publicEventHost, migrate);
            Volatile.Write(ref installedPath, verified);
        }
        finally { installation.Release(); }
    }

    private string InstalledPath => Volatile.Read(ref installedPath) ??
        throw new InvalidOperationException("Prepare the SQLite store before using it.");

    /// <summary>Creates the host service whose reply edge also serves <see cref="OpenIngressAsync"/>.</summary>
    /// <param name="auxiliaryActor">A second, distinct actor that the same node owns.</param>
    /// <param name="protectChildBirths">Protects every prepared child birth before its parent's checkpoint commits.</param>
    public SqliteEmbeddedHostedService CreateHostedService(ActorCore.IActorType actor, Action<string> endProcess,
        LoopOptions? options = null, ILogger<SqliteEmbeddedHostedService>? logger = null,
        ActorCore.IActorType? auxiliaryActor = null, ProtectChildBirthsAsync? protectChildBirths = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Type != actorType) throw new ArgumentException("The actor type must match the Embedded foundation.", nameof(actor));
        if (auxiliaryActor is not null) ActorAdapter.RequireAuxiliaryActor(actor, auxiliaryActor);
        return SqliteEmbeddedHostedService.ForShipped(node, actor, endProcess, options, logger,
            () => (InstalledPath, requests.Value), auxiliaryActor, protectChildBirths);
    }

    /// <summary>Confirms an exact protected child in this foundation's installed file.</summary>
    public ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(Contract.BoundScope scope, ActorCore.ActorRef child,
        string issuance, CancellationToken cancellationToken = default) =>
        SqliteEmbeddedHosting.ConfirmChildBirthAsync(InstalledPath, scope, child, issuance, cancellationToken);

    internal async Task<ActorCore.ActorRef?> ClaimExclusiveKeyAsync(Contract.BoundScope scope, ActorCore.ActorRef actor, string exclusiveKey,
        CancellationToken token) =>
        await requests.Value.ClaimExclusiveKeyAsync(scope.Tenant, actor.Id, exclusiveKey, token) is { } holder ? new(holder) : null;

    /// <summary>Opens durable ingress and held requests routed to this foundation's owner.</summary>
    public Task<Contract.IIngress> OpenIngressAsync(CancellationToken cancellationToken = default) =>
        SqliteEmbeddedHosting.OpenFoundationWithRequestsAsync(InstalledPath, actorType, requests.Value, cancellationToken);

    /// <summary>Binds one-way protected starts to this installed SQLite file and the host's selected tenant.</summary>
    public IProtectedRootStarts BindProtectedRootStarts(Contract.BoundScope scope) => requests.Value.BindProtectedRootStarts(scope);

    /// <summary>Binds the private source-owned handoff to the installed file and selected tenant.</summary>
    public IPreparedRootStartHandoff BindPreparedRootStartQualification(Contract.BoundScope scope)
    {
        _ = BindProtectedRootStarts(scope);
        var proofs = Proofs(scope);
        // What comes through this handoff was stored by the runtime before: a timer, a schedule, an event, or a request to a standalone trigger.
        return new BoundPreparedRootStartHandoff(protect => requests.Value.BindProtectedRootStarts(scope, protect, triggered: true),
            proofs.HasStartedAsync, proofs.ConfirmAsync, proofs.ReadResponseAsync,
            (operation, sourceDigest, deliveries, allowNew, token) => requests.Value.DeliverPreparedWaitsAsync(scope, operation, sourceDigest, deliveries, allowNew, token),
            proofs.HasLiveExecutableAsync);
    }

    /// <summary>Confirms an exact protected held start under the installed root source.</summary>
    public Task<RootStartProof> ConfirmPreparedStartAsync(Contract.BoundScope scope, ActorCore.ActorRef actor, string issuance,
        CancellationToken cancellationToken = default) => Proofs(scope).ConfirmAsync(actor, issuance, cancellationToken);

    /// <summary>Removes one bounded page of expired held-root preparations for this scope.</summary>
    public Task<int> PrunePreparedStartsAsync(Contract.BoundScope scope, CancellationToken cancellationToken = default) =>
        requests.Value.PrunePreparedStartsAsync(scope, cancellationToken);

    internal PreparedStartProofs Proofs(Contract.BoundScope scope) => requests.Value.Proofs(scope);

    /// <summary>Opens installed ingress with the host's authorization for each exact operator target.</summary>
    public Task<Contract.IIngress> OpenIngressWithOperatorsAsync(Func<Contract.BoundScope, ActorCore.ActorRef, string, bool> authorize,
        CancellationToken cancellationToken) =>
        SqliteEmbeddedHosting.OpenFoundationWithOperatorsAsync(InstalledPath, actorType, authorize, requests.Value, cancellationToken);


    /// <summary>Creates a paged reader of committed roots, inboxes and journals.</summary>
    ValueTask<Contract.ActorRetentionPolicy> Contract.IActorRetentionPolicies.ReadRetentionPolicyAsync(
        Contract.BoundScope scope, CancellationToken cancellationToken) =>
        SqliteEmbeddedHosting.RunRetentionPolicyAsync(InstalledPath,
            store => store.ReadRootRetentionPolicyAsync(scope, actorType, cancellationToken), cancellationToken);

    ValueTask<Contract.ActorRetentionPolicyChange> Contract.IActorRetentionPolicies.TryApplyRetentionPolicyAsync(
        Contract.BoundScope scope, long expectedRevision, Contract.ActorRetentionWindows proposed, long automaticNewlyEligibleLimit,
        string? confirmation, CancellationToken cancellationToken) =>
        SqliteEmbeddedHosting.RunRetentionPolicyAsync(InstalledPath,
            store => store.TryApplyRootRetentionPolicyAsync(scope, actorType, expectedRevision, proposed, automaticNewlyEligibleLimit, confirmation, cancellationToken),
            cancellationToken);

    ValueTask<Contract.ActorRetentionPage> Contract.IActorRetentionPolicies.DeleteExpiredAsync(Contract.BoundScope scope,
        ActorCore.IActorType actor, int limit, Contract.ActorRetentionCursor? from, CancellationToken cancellationToken) =>
        SqliteEmbeddedHosting.RunRetentionPolicyAsync(InstalledPath,
            store => store.DeleteExpiredRootsAsync(scope, actorType, actor, limit, from, cancellationToken), cancellationToken);

    public Contract.IActorReads CreateReads(int pageSize = 100) => SqliteEmbeddedHosting.CreateFoundationReads(InstalledPath, pageSize);

    /// <summary>Reads the store clock used to set held-request deadlines.</summary>
    public ValueTask<long> ReadClockAsync(CancellationToken cancellationToken = default) => requests.Value.ReadClockAsync(cancellationToken);
}
