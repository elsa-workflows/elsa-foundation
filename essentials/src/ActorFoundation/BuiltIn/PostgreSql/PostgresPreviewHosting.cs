using Kernel.Foundation.Hosting;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Runtime;
using Kernel.Runtime.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Postgres;

/// <summary>Starts the Built-in Actor Foundation on an installed PostgreSQL Core Preview store.</summary>
public static partial class PostgresPreviewHosting
{
    /// <summary>Opens the PostgreSQL store that the EF migrations of the Actor Foundation create, for reads and requests.</summary>
    public static KernelDb CreateShippedContext(DbContextOptions<KernelDb> options) => KernelDb.ForRoots(options);

    /// <summary>Opens the store for the configured primary actor and root start protection.</summary>
    public static KernelDb CreateShippedContext(DbContextOptions<KernelDb> options, string actorType, bool protectsStarts) =>
        CreateShippedContext(options, actorType, protectsStarts, publisherScope: null);

    /// <summary>Opens the store and optionally binds its standalone Event publisher to one ordinary scope.</summary>
    public static KernelDb CreateShippedContext(DbContextOptions<KernelDb> options, string actorType, bool protectsStarts,
        Contract.BoundScope? publisherScope)
    {
        return KernelDb.ForRoots(options, CreateEventHost(actorType, protectsStarts, publisherScope));
    }

    private static RootPublicEventHost CreateEventHost(string actorType, bool protectsStarts, Contract.BoundScope? publisherScope)
    {
        if (publisherScope is { IsHostIsolated: true })
            throw new ArgumentException("An isolated scope cannot publish standalone Events.", nameof(publisherScope));
        RootPublicEventHost.RequireConfiguredActorType(actorType);
        return new(actorType, protectsStarts) { AuthoredStandaloneTenant = publisherScope?.Tenant };
    }

    /// <summary>Binds the trusted control transport to the host's chosen auxiliary schedule actor.</summary>
    public static Contract.IScheduleRootControls BindScheduleControls(Func<KernelDb> create, string scheduleActorType)
    {
        ArgumentNullException.ThrowIfNull(create);
        RootScheduleInventory.RequireActorType(scheduleActorType);
        return new ScheduleControls(new PostgresRootAdmission(create, TimeSpan.Zero, scheduleActorType: scheduleActorType));
    }

    private sealed class ScheduleControls(PostgresRootAdmission admission) : Contract.IScheduleRootControls
    {
        public ValueTask<Contract.ScheduleControlResult> ApplyScheduleControlAsync(Contract.BoundScope scope,
            string definition, string scheduleKey, long revision, Contract.ScheduleControlKind kind, string? setHeader,
            CancellationToken cancellationToken) => ApplyAsync(scope,
                ScheduleControlIntent.Managed(definition, scheduleKey, revision, kind, setHeader), cancellationToken);

        public ValueTask<Contract.ScheduleControlResult> ApplyRecurringEventControlAsync(Contract.BoundScope scope,
            string eventKey, long revision, Contract.ScheduleControlKind kind, string? setHeader,
            CancellationToken cancellationToken) => ApplyAsync(scope,
                ScheduleControlIntent.RecurringEvent(eventKey, revision, kind, setHeader), cancellationToken);

        private async ValueTask<Contract.ScheduleControlResult> ApplyAsync(Contract.BoundScope scope, ScheduleControlIntent intent,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(scope);
            return await admission.ApplyScheduleControlAsync(scope.Tenant, intent, cancellationToken);
        }
    }

    /// <summary>
    /// Writes the starting rows of a store whose tables the EF migrations of the Actor Foundation created, or checks that an
    /// existing store belongs to this host. Apply the migrations first. The tables may share a database with other modules.
    /// </summary>
    /// <param name="partitions">How many partitions a new store gets. An existing store keeps its own number.</param>
    public static async Task PrepareStoreAsync(DbContextOptions<KernelDb> options, string actorType, bool protectsStarts,
        Contract.BoundScope? publisherScope, CancellationToken cancellationToken, int partitions = Defaults.ServerPartitions)
    {
        ArgumentNullException.ThrowIfNull(options);
        await using var db = CreateShippedContext(options, actorType, protectsStarts, publisherScope);
        if (!db.Database.IsNpgsql()) throw new NotSupportedException("This Actor Foundation store format requires PostgreSQL.");
        await EfStore.PrepareMigratedStoreAsync(db, partitions, cancellationToken);
    }

    /// <summary>
    /// Opens the Foundation's ingress and reads on an installed PostgreSQL store that a workflow host can open, for the configured actor type.
    /// With <paramref name="requests"/> (<see cref="CreateRequests"/>),
    /// its requests start a root or send to one and hold the caller; the node that owns the roots answers those callers when
    /// it is given the same requests. The deduplication window is the requests' when they are given.
    /// </summary>
    public static Task<PostgresPreviewFoundation> OpenFoundationAsync(Func<KernelDb> create, string actorType,
        PostgresDirectRequests? requests = null, TimeSpan? deduplicationWindow = null, int pageSize = 64, CancellationToken cancellationToken = default) =>
        OpenFoundationCoreAsync(create, actorType, requests, deduplicationWindow, pageSize, cancellationToken, null);

    /// <summary>
    /// Opens ingress and reads with selected operator commands. The host authorizes each command against its bound scope
    /// and exact actor reference. Held commands require the matching reply edge and a store that supports operator replies.
    /// </summary>
    public static Task<PostgresPreviewFoundation> OpenFoundationWithOperatorsAsync(Func<KernelDb> create, string actorType,
        Func<Contract.BoundScope, Contract.ActorRef, string, bool> authorizeOperator, PostgresDirectRequests? requests = null,
        TimeSpan? deduplicationWindow = null, int pageSize = 64, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authorizeOperator);
        return OpenFoundationCoreAsync(create, actorType, requests, deduplicationWindow, pageSize, cancellationToken, authorizeOperator);
    }

    private static async Task<PostgresPreviewFoundation> OpenFoundationCoreAsync(Func<KernelDb> create, string actorType,
        PostgresDirectRequests? requests, TimeSpan? deduplicationWindow, int pageSize, CancellationToken cancellationToken,
        Func<Contract.BoundScope, Contract.ActorRef, string, bool>? authorizeOperator)
    {
        ArgumentNullException.ThrowIfNull(create);
        PostgresRootAdmission.RequireActorType(actorType);
        requests?.RequireSharedStore(create, actorType);
        if (requests is not null && deduplicationWindow is { } asked && asked != requests.DeduplicationWindow)
            throw new ArgumentException("Held requests carry their own deduplication window.", nameof(deduplicationWindow));
        var window = requests?.DeduplicationWindow ?? deduplicationWindow ?? TimeSpan.FromHours(1);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);
        await using (var db = create())
        {
            if (!db.Database.IsNpgsql())
                throw new NotSupportedException("The Foundation requires a PostgreSQL store that a workflow host can open.");
            await EfStore.RequireStoreVersionsAsync(db, cancellationToken);
            await PostgresRootAdmission.RequirePublicEventHostAsync(db,
                    new(actorType, requests?.ProtectsRootStarts ?? db.PublicEventHost?.ProtectsStarts ?? false),
                    cancellationToken);
            await EfStore.RequireWorkerIndexesAsync(db, cancellationToken);
        }
        var pressure = requests?.Pressure ?? await EfStore.OpenStandalonePostgresPressureAsync(create, cancellationToken);
        var admission = new PostgresRootAdmission(create, window, pressure: pressure, wake: requests?.Wake);
        var store = new EfStore(create, postgres: true);
        return new PostgresPreviewFoundation(admission, new(store, await admission.OpenJournalCursorAsync(cancellationToken), pageSize),
            actorType, directRequests: requests, authorizeExactOperator: authorizeOperator);
    }

    /// <summary>
    /// The held callers of a node on a store with held replies, created before the store is opened: the host gives them to
    /// the node (<see cref="StartAsync"/>, its <c>requests</c>) and to the Foundation its edge requests through
    /// (<see cref="OpenFoundationAsync"/>).
    /// </summary>
    public static PostgresDirectRequests CreateRequests(Func<KernelDb> create, string node, string actorType, TimeSpan? deduplicationWindow = null)
        => CreateRequests(create, node, actorType, deduplicationWindow, null);

    /// <summary>Creates held requests that protect each exact prepared root before admitting its creator.</summary>
    public static PostgresDirectRequests CreateRequestsWithRootStartProtection(Func<KernelDb> create, string node, string actorType,
        ProtectRootStartAsync protectRootStart, TimeSpan? deduplicationWindow = null)
    {
        ArgumentNullException.ThrowIfNull(protectRootStart);
        return CreateRequests(create, node, actorType, deduplicationWindow, null, protectRootStart);
    }

    internal static PostgresDirectRequests CreateRequests(Func<KernelDb> create, string node, string actorType,
        TimeSpan? deduplicationWindow, RootAdmissionPressure? pressure, ProtectRootStartAsync? protectRootStart = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        PostgresRootAdmission.RequireActorType(actorType);
        var window = deduplicationWindow ?? TimeSpan.FromHours(1);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);
        using var db = create();
        if (db.PublicEventHost is { } host && !host.MatchesEventAuthority(new(actorType, protectRootStart is not null)))
            throw new ArgumentException("Held requests must match the public Event host actor type and root start protection.");
        pressure ??= RootAdmissionPressure.CreateDefault();
        var admission = new PostgresRootAdmission(create, window, pressure: pressure, wake: new OwnerWake());
        return new PostgresDirectRequests(admission, new EfStore(create, postgres: true), node, actorType, protectRootStart) { DeduplicationWindow = window };
    }

    /// <summary>
    /// Starts one runtime node for a public actor type. Each node opens its own store and uses the installed
    /// partition count. Configure the same actor type and definitions on every node sharing the store.
    /// The caller stops the returned node before shutting down the host. The caller's endProcess policy
    /// must terminate the process if the watchdog cannot clear a stuck owner call.
    /// </summary>
    /// <param name="requests">
    /// The held callers this node answers, required on a store with held replies (<c>ReplyProtocol</c>) and refused on any
    /// other: <see cref="PostgresPreviewFoundation.Requests"/> of a Foundation opened with this node as its reply node.
    /// </param>
    internal static Task<RuntimeNode> StartAsync(Func<KernelDb> create, string node, Contract.IActorType actor,
        Action<string> endProcess, LoopOptions? options = null, CancellationToken cancellationToken = default,
        Action<Exception>? onFault = null, PostgresDirectRequests? requests = null)
    {
        if (requests is not null && requests.Node != node)
            throw new ArgumentException($"The held callers wait for node '{requests.Node}', and this node is '{node}'.", nameof(requests));
        return StartAsync(create, node, actor, endProcess, options, cancellationToken, onFault, (IReplyTransport?)requests);
    }

    // The node with the transport its owner answers held callers through (a check may observe it on the way).
    internal static async Task<RuntimeNode> StartAsync(Func<KernelDb> create, string node, Contract.IActorType actor,
        Action<string> endProcess, LoopOptions? options, CancellationToken cancellationToken,
        Action<Exception>? onFault, IReplyTransport? replies, bool? fenceInBatch = null,
        Func<Contract.ActorHeader, TimeSpan?>? retentionWindow = null, Contract.IActorType? auxiliaryActor = null,
        ProtectChildBirthsAsync? protectChildBirths = null, InlineRootRequests? inlineStarts = null, PostgresDirectRequests? localRequests = null,
        QualifiedWorkerResults? workerResults = null, JobWorkers? jobWorkers = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentException.ThrowIfNullOrWhiteSpace(node);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(endProcess);
        if (node.Contains('\0') || !FoundationMetadataLimits.FitsName(node))
            throw new ArgumentException("Invalid PostgreSQL node name.", nameof(node));
        PostgresRootAdmission.RequireActorType(actor.Type);
        var requestEdge = replies as PostgresDirectRequests ?? localRequests;
        requestEdge?.RequireSharedStore(create, actor.Type);
        if (requestEdge is not null && requestEdge.Node != node)
            throw new ArgumentException("The local reply registry must belong to the owner node.", nameof(replies));
        if (auxiliaryActor is not null) ActorAdapter.RequireAuxiliaryActor(actor, auxiliaryActor);

        options ??= new LoopOptions();
        var millisecond = TimeSpan.FromMilliseconds(1);
        if (options.BalanceEvery < millisecond || options.BalanceEvery > TimeSpan.FromMilliseconds(int.MaxValue) ||
            options.PollInterval < millisecond || options.Window < options.BalanceEvery * 2 ||
            RuntimeNode.Cadence(Defaults.Lease, options) < millisecond)
            throw new ArgumentException("Configure positive millisecond loop intervals and a membership window of at least two balance rounds.", nameof(options));

        int partitions;
        string? wakeConnection = null;
        await using (var db = create())
        {
            if (jobWorkers is not null) workerResults ??= new();
            if (!db.Database.IsNpgsql())
                throw new NotSupportedException("Hosting requires a PostgreSQL Core Preview format.");
            if (replies is null)
                throw new NotSupportedException("A node needs the reply transport that held callers wait on.");
            await EfStore.RequireStoreVersionsAsync(db, cancellationToken);
            await PostgresRootAdmission.RequirePublicEventHostAsync(db, new(actor.Type, requestEdge?.ProtectsRootStarts == true),
                cancellationToken);
            await EfStore.RequireWorkerIndexesAsync(db, cancellationToken);
            partitions = await PostgresRootAdmission.ReadInstalledPartitionCountAsync(db, cancellationToken);
            await PostgresRootAdmission.BindScheduleOwnerAsync(db, auxiliaryActor?.Type, cancellationToken);
            if (requestEdge?.ProtectsRootStarts == true) wakeConnection = db.Database.GetConnectionString();
        }

        var pressure = requestEdge?.Pressure;
        var store = new EfStore(create, postgres: true, fenceInBatch: fenceInBatch)
            { AdmissionPressure = pressure, ProtectChildBirths = protectChildBirths, SharesWorkerJobOrigin = jobWorkers?.CarriesWorkForItsStarter };
        await store.PrepareOwnerAsync(cancellationToken);
        if (inlineStarts is not null) await inlineStarts.PrepareAsync(store, cancellationToken);
        var scope = store.BindWorkerNode(ActorAdapter.RootWithholding(actor, auxiliaryActor));
        await store.PrimeAdmissionPressureAsync(cancellationToken);
        var watchdog = new Watchdog(Defaults.Lease, endProcess);
        var watched = watchdog.Watch(store);
        var adapter = new ActorAdapter(store.WorkerHeaders(scope), actor, store.RootSelfIssuer, rootJobHandle: store.RootJobHandle,
            rootTimedJobClock: store.ReadRootTimedJobPublicationTimeAsync,
            rootHeldReplies: true, retentionWindow: retentionWindow, rootTerminalOutputLimit: EfStore.RootContentBytes, auxiliaryActor: auxiliaryActor,
            local: requestEdge is not null ? (requestEdge.Pending, node) : null);
        // A store error a drain retried is reported as a loop error of the node made below: counted, and reported once per
        // distinct error per window, so a drain the deadline kills shows why it made no progress.
        RuntimeNode? reporter = null;
        var publicEvents = new PostgresRootAdmission(create, TimeSpan.Zero, wake: requestEdge?.Wake);
        var relay = requestEdge is null ? null : await requestEdge.OpenLiveRepliesAsync(create,
            RecordLoopError, cancellationToken);
        var workers = new WorkerOptions
        {
            Partitions = partitions, Backlog = pressure?.Backlog,
            WakeInboxes = partitions => requestEdge?.Wake?.Send(partitions),
            WakePublishedJob = partition => Volatile.Read(ref reporter)?.WakeLocalScope(partition),
            OnDrainStoreError = RecordLoopError,
            Transport = replies
        };
        var host = DurableHost.ForNode(node, watched, adapter, partitions, workers);
        var relayStop = relay is null ? null : new CancellationTokenSource();
        Task? relaying = null;
        var relayStopping = 0;
        var workersReady = jobWorkers is null ? null : new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Starts, events and commands are committed by the edge of whichever node receives them, and an owner's commit can
        // write to another owner's inbox. The node that commits tells the owner of the partition, on this node or
        // another, through PostgreSQL notifications.
        var wake = wakeConnection is null ? null : new PostgresWakeSignal(wakeConnection, partitions,
            RecordLoopError);
        var runtime = new RuntimeNode(node, watched, partitions, options, wake: wake, beside: RunBesideAsync,
            beforeRelease: host.DrainEnteredTurnsAsync, onFault: onFault)
        {
            InitialLocalOwners = inlineStarts?.CommitOwners ?? 1,
            AfterReleaseAsync = relay is null ? null : relay.FlushAsync
        };
        Volatile.Write(ref reporter, runtime);
        try
        {
            if (relay is not null)
            {
                requestEdge!.AttachLiveReplies(relay);
                relaying = Task.Run(() => relay.RunAsync(relayStop!.Token), CancellationToken.None);
                await relay.ReadyAsync(cancellationToken);
            }
            if (wake is not null) requestEdge!.Wake!.Attach(wake);
            await runtime.StartAsync(host, cancellationToken);
            inlineStarts?.Attach(store, host.NodeWorker ?? throw new InvalidOperationException("Inline starts need an owned Worker."),
                runtime.WakeLocal, requestEdge?.HeldEdge);
            if (workerResults is not null)
            {
                var owner = host.NodeWorker ?? throw new InvalidOperationException("Worker results require an owned Worker.");
                runtime.CloseQualifiedResults = owner.CloseQualifiedWorkerResults;
                workerResults.Attach(store, owner, watchdog, runtime.WakeQualifiedWorkerResult);
            }
            workersReady?.SetResult();
            return runtime;
        }
        catch
        {
            StopRelay();
            if (wake is not null) requestEdge!.Wake!.Detach(wake);
            await runtime.KillAsync();
            throw;
        }

        void RecordLoopError(Exception error) => Volatile.Read(ref reporter)?.RecordLoopError(error);

        async Task RunBesideAsync(CancellationToken stop)
        {
            // Hints are best effort and never own durable work. A wake that fails is reported at once, and the node goes
            // on with its periodic poll.
            var waking = wake is null ? Task.CompletedTask : RunWakeAsync(wake, stop);
            try
            {
                List<Task> loops =
                [
                    watchdog.RunAsync(stop),
                    ExpiredRowSweep.RunAsync(store, RecordLoopError, stop),
                    RootPublicEventStarts.RunMaintenanceAsync(publicEvents.MaintainPublicEventsAsync, RecordLoopError, stop)
                ];
                if (jobWorkers is not null) loops.Add(RunJobWorkersAsync(jobWorkers, stop));
                await Task.WhenAll(loops);
            }
            finally
            {
                if (wake is not null) requestEdge!.Wake!.Detach(wake);
                StopRelay();
                // A node that stops closes its wake sessions before the stop returns. A watchdog that ended on its own
                // is not held up by them.
                if (stop.IsCancellationRequested) await waking;
            }
        }

        async Task RunJobWorkersAsync(JobWorkers workers, CancellationToken stop)
        {
            await workersReady!.Task.WaitAsync(stop);
            await workers.RunAsync(store, adapter, workerResults!.AcceptStagedAsync, partitions,
                scope => reporter!.Runtime.Activation(scope) is not null, () => reporter!.IsStopping,
                RecordLoopError, options.PollInterval, stop);
        }

        async Task RunWakeAsync(PostgresWakeSignal signal, CancellationToken stop)
        {
            try { await signal.RunAsync(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) { RecordLoopError(error); }
        }

        void StopRelay()
        {
            if (relay is null || Interlocked.Exchange(ref relayStopping, 1) != 0) return;
            requestEdge!.DetachLiveReplies(relay);
            // The relay does not own durable work. Its connection cancellation must never hold up the watchdog.
            if (relaying is { } running) _ = StopRelayAsync(relayStop!, running);
            else relayStop!.Dispose();
        }

        async Task StopRelayAsync(CancellationTokenSource stop, Task relaying)
        {
            using (stop)
            {
                try { await Task.WhenAll(stop.CancelAsync(), relaying); }
                catch (Exception error) { RecordLoopError(error); }
            }
        }
    }
}
