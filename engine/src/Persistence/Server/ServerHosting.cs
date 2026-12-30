using System.Collections.Concurrent;
using Elsa.Actors.Ownership;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Actors.Partitions;
using Elsa.Actors.Nodes;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Persistence.Server;

/// <summary>Starts the workflow engine on an installed store.</summary>
public static partial class ServerHosting
{
    /// <summary>Opens the store that the EF migrations of the workflow engine create, for reads and requests.</summary>
    public static EngineDb CreateContext(DbContextOptions<EngineDb> options) => new EngineDb(options);

    /// <summary>
    /// Opens the store for the configured primary actor. Workflows of <paramref name="publisherScope"/> can also publish events on their own.
    /// </summary>
    public static EngineDb CreateContext(DbContextOptions<EngineDb> options, string actorType, ActorCore.BoundScope? publisherScope = null) =>
        new EngineDb(options, CreateEventHost(actorType, publisherScope));

    private static RootPublicEventHost CreateEventHost(string actorType, ActorCore.BoundScope? publisherScope)
    {
        if (publisherScope is { IsHostIsolated: true })
            throw new ArgumentException("An isolated scope cannot publish standalone Events.", nameof(publisherScope));
        RootPublicEventHost.RequireConfiguredActorType(actorType);
        return new(actorType) { AuthoredStandaloneTenant = publisherScope?.Tenant };
    }

    /// <summary>Binds the trusted control transport to the host's chosen auxiliary schedule actor.</summary>
    public static Contract.IScheduleRootControls BindScheduleControls(Func<EngineDb> create, string scheduleActorType)
    {
        ArgumentNullException.ThrowIfNull(create);
        return new RootSchedules(new DeliveryStore(create), scheduleActorType);
    }

    /// <summary>
    /// Writes the starting rows of a store whose tables the EF migrations of the workflow engine created, or checks that an
    /// existing store belongs to this host. Apply the migrations first. The tables may share a database with other modules.
    /// </summary>
    /// <param name="partitions">How many partitions a new store gets: at most 4,096, because a reference names its partition in three
    /// hexadecimal digits. An existing store keeps its own number.</param>
    public static async Task PrepareStoreAsync(DbContextOptions<EngineDb> options, string actorType,
        ActorCore.BoundScope? publisherScope, CancellationToken cancellationToken, int partitions = Defaults.ServerPartitions)
    {
        ArgumentNullException.ThrowIfNull(options);
        await using var db = CreateContext(options, actorType, publisherScope);
        await db.PrepareMigratedStoreAsync(partitions, cancellationToken);
    }

    /// <summary>
    /// Opens the Foundation's ingress and reads on an installed store that a workflow host can open, for the configured actor type.
    /// With <paramref name="requests"/> (<see cref="CreateRequests"/>),
    /// its requests start a root or send to one and hold the caller; the node that owns the roots answers those callers when
    /// it is given the same requests. The deduplication window is the requests' when they are given.
    /// </summary>
    public static Task<ServerFoundation> OpenFoundationAsync(Func<EngineDb> create, string actorType,
        ServerDirectRequests? requests = null, TimeSpan? deduplicationWindow = null, int pageSize = 64, CancellationToken cancellationToken = default) =>
        OpenFoundationCoreAsync(create, actorType, requests, deduplicationWindow, pageSize, cancellationToken, null);

    /// <summary>
    /// Opens ingress and reads with selected operator commands. The host authorizes each command against its bound scope
    /// and exact actor reference. Held commands require the matching reply edge and a store that supports operator replies.
    /// </summary>
    public static Task<ServerFoundation> OpenFoundationWithOperatorsAsync(Func<EngineDb> create, string actorType,
        Func<ActorCore.BoundScope, ActorCore.ActorRef, string, bool> authorizeOperator, ServerDirectRequests? requests = null,
        TimeSpan? deduplicationWindow = null, int pageSize = 64, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authorizeOperator);
        return OpenFoundationCoreAsync(create, actorType, requests, deduplicationWindow, pageSize, cancellationToken, authorizeOperator);
    }

    private static async Task<ServerFoundation> OpenFoundationCoreAsync(Func<EngineDb> create, string actorType,
        ServerDirectRequests? requests, TimeSpan? deduplicationWindow, int pageSize, CancellationToken cancellationToken,
        Func<ActorCore.BoundScope, ActorCore.ActorRef, string, bool>? authorizeOperator)
    {
        ArgumentNullException.ThrowIfNull(create);
        RootAdmission.RequireActorType(actorType);
        requests?.RequireSharedStore(create, actorType);
        if (requests is not null && deduplicationWindow is { } asked && asked != requests.DeduplicationWindow)
            throw new ArgumentException("Held requests carry their own deduplication window.", nameof(deduplicationWindow));
        var window = requests?.DeduplicationWindow ?? deduplicationWindow ?? TimeSpan.FromHours(1);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);
        await new RootAdmission(create, window).VerifyAsync(cancellationToken, new(actorType));
        var pressure = requests?.Pressure ?? await ActorOwners.OpenStandaloneServerPressureAsync(create, cancellationToken);
        var admission = new RootAdmission(create, window, pressure: pressure, wake: requests?.Wake);
        return new ServerFoundation(admission, new RootReads(admission.Reads, new DeliveryStore(create), await admission.OpenJournalCursorAsync(cancellationToken), pageSize),
            actorType, directRequests: requests, authorizeExactOperator: authorizeOperator);
    }

    /// <summary>
    /// The held callers of a node on a store with held replies, created before the store is opened: the host gives them to
    /// the node (<see cref="StartAsync"/>, its <c>requests</c>) and to the Foundation its edge requests through
    /// (<see cref="OpenFoundationAsync"/>).
    /// </summary>
    /// <param name="protectRootStart">Protects each exact prepared root before its creator is admitted.</param>
    public static ServerDirectRequests CreateRequests(Func<EngineDb> create, string node, string actorType,
        TimeSpan? deduplicationWindow = null, ProtectRootStartAsync? protectRootStart = null) =>
        CreateRequests(create, node, actorType, deduplicationWindow, RootAdmissionPressure.CreateDefault(), protectRootStart);

    internal static ServerDirectRequests CreateRequests(Func<EngineDb> create, string node, string actorType,
        TimeSpan? deduplicationWindow, RootAdmissionPressure pressure, ProtectRootStartAsync? protectRootStart = null,
        LocalReplyNodes? localNodes = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        RootAdmission.RequireActorType(actorType);
        var window = deduplicationWindow ?? TimeSpan.FromHours(1);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);
        using var db = create();
        if (db.PublicEventHost is { } host && !host.MatchesEventAuthority(new(actorType)))
            throw new ArgumentException("Held requests must match the public Event host actor type.");
        var admission = new RootAdmission(create, window, pressure: pressure, wake: new OwnerWake());
        return new ServerDirectRequests(admission, node, actorType, protectRootStart, localNodes)
        {
            DeduplicationWindow = window
        };
    }

    /// <summary>
    /// Starts one runtime node for a public actor type. Each node opens its own store and uses the installed
    /// partition count. Configure the same actor type and definitions on every node sharing the store.
    /// The caller stops the returned node before shutting down the host. The caller's endProcess policy
    /// must terminate the process: the watchdog calls it when a store call blocks the thread of the owner for good.
    /// </summary>
    /// <param name="requests">
    /// The held callers this node answers, required on a store with held replies (<c>ReplyProtocol</c>) and refused on any
    /// other: <see cref="ServerFoundation.Requests"/> of a Foundation opened with this node as its reply node.
    /// </param>
    internal static Task<RuntimeNode> StartAsync(Func<EngineDb> create, string node, ActorCore.IActorType actor,
        Action<string> endProcess, LoopOptions? options = null, CancellationToken cancellationToken = default,
        Action<Exception>? onFault = null, ServerDirectRequests? requests = null)
    {
        if (requests is not null && requests.Node != node)
            throw new ArgumentException($"The held callers wait for node '{requests.Node}', and this node is '{node}'.", nameof(requests));
        return StartAsync(create, node, actor, endProcess, options, cancellationToken, onFault, (IReplyTransport?)requests);
    }

    // The node with the transport its owner answers held callers through (a check may observe it on the way).
    internal static async Task<RuntimeNode> StartAsync(Func<EngineDb> create, string node, ActorCore.IActorType actor,
        Action<string> endProcess, LoopOptions? options, CancellationToken cancellationToken,
        Action<Exception>? onFault, IReplyTransport? replies,
        ActorCore.IActorType? auxiliaryActor = null,
        ProtectChildBirthsAsync? protectChildBirths = null, InlineRootRequests? inlineStarts = null, ServerDirectRequests? localRequests = null,
        QualifiedWorkerResults? workerResults = null, ActorJobHost? jobWorkers = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentException.ThrowIfNullOrWhiteSpace(node);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(endProcess);
        if (node.Contains('\0') || !FoundationMetadataLimits.FitsName(node))
            throw new ArgumentException("Invalid node name.", nameof(node));
        RootAdmission.RequireActorType(actor.Type);
        var requestEdge = replies as ServerDirectRequests ?? localRequests;
        requestEdge?.RequireSharedStore(create, actor.Type);
        if (requestEdge is not null && requestEdge.Node != node)
            throw new ArgumentException("The local reply registry must belong to the owner node.", nameof(replies));
        ActorOwners.RequireActors(actor, auxiliaryActor, WorkflowContributionMappings.Mappings);

        options ??= new LoopOptions();
        var millisecond = TimeSpan.FromMilliseconds(1);
        if (options.BalanceEvery < millisecond || options.BalanceEvery > TimeSpan.FromMilliseconds(int.MaxValue) ||
            options.PollInterval < millisecond || options.Window < options.BalanceEvery * 2 ||
            RuntimeNode.Cadence(Defaults.Lease, options) < millisecond)
            throw new ArgumentException("Configure positive millisecond loop intervals and a membership window of at least two balance rounds.", nameof(options));

        var publicEvents = new RootAdmission(create, TimeSpan.Zero, wake: requestEdge?.Wake);
        int partitions;
        string? wakeConnection = null;
        await using (var db = create())
        {
            if (replies is null)
                throw new NotSupportedException("A node needs the reply transport that held callers wait on.");
            partitions = await publicEvents.VerifyOwnerAsync(auxiliaryActor?.Type, cancellationToken, new(actor.Type));
            if (requestEdge?.ProtectsRootStarts == true) wakeConnection = db.Database.GetConnectionString();
        }

        return await ActorOwners.StartServerAsync(create, node, actor, new ServerOwnerOptions
        {
            Loops = options,
            Partitions = partitions,
            EndProcess = endProcess,
            OnFault = onFault,
            AuxiliaryActor = auxiliaryActor,
            ProtectChildBirths = protectChildBirths,
            InlineStarts = inlineStarts,
            WorkerResults = workerResults,
            Jobs = jobWorkers,
            Pressure = requestEdge?.Pressure,
            Replies = replies,
            Held = requestEdge?.HeldEdge,
            RequestEdge = requestEdge?.Replies,
            OwnerWake = requestEdge?.Wake,
            ProtectsRootStarts = requestEdge?.ProtectsRootStarts == true,
            WakeConnection = wakeConnection,
            Maintain = publicEvents.KeptEvents.RunAsync,
            Mappings = WorkflowContributionMappings.Mappings,
            Projection = WorkflowJournalMapping.Projection
        }, cancellationToken);
    }
}
