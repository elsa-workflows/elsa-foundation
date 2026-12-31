using Elsa.Actors.Nodes;
using Elsa.Actors.Persistence.EntityFrameworkCore.Admissions;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Starts a fenced actor owner on an installed store.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class ActorOwners
{
    /// <summary>The name of an owner that serves only the partition group <paramref name="group"/>, counted from 1. Its name is what tells the other hosts.</summary>
    public static string NodeOfGroup(int group, string node) => PartitionGroups.NodeOf(group, node);

    public static string MySqlOwnerPool(string connectionString) => MySqlDialect.OwnPool(connectionString);

    public static void RequireActors(ActorCore.IActorType actor, ActorCore.IActorType? auxiliary, IReadOnlyList<ContributionMapping> mappings) =>
        ActorAdapter.RequireRootActors(actor, auxiliary, mappings.Select(m => m.Rule).ToArray());

    private static EfStore.OwnerBinding Bind(EfStore store, ActorCore.IActorType actor, ActorCore.IActorType? auxiliary, IReadOnlyList<ContributionMapping> mappings) =>
        store.BindOwner(ContributionMapping.Bind(actor, auxiliary, mappings));

    public static Task PrimeAdmissionPressureAsync(Func<ActorDb> create, RootAdmissionPressure pressure, CancellationToken token) =>
        new AdmissionPressureRefresh(create, pressure).PrimeAsync(token);

    public static Task<RootAdmissionPressure> OpenStandaloneServerPressureAsync(Func<ActorDb> create, CancellationToken token) =>
        AdmissionPressureRefresh.OpenStandaloneServerPressureAsync(create, token);

    public static ValueTask<FoundationChildBirthProof> ConfirmRootChildBirthAsync(Func<ActorDb> create, ActorCore.BoundScope scope,
        ActorCore.ActorRef child, string issuance, CancellationToken token) =>
        EfStore.ConfirmRootChildBirthAsync(create, scope, child, issuance, token);

    public static async Task<RuntimeNode> StartServerAsync(Func<ActorDb> create, string node, ActorCore.IActorType actor,
        ServerOwnerOptions settings, CancellationToken cancellationToken)
    {
        var ownerWake = settings.OwnerWake;
        var workerResults = settings.WorkerResults;
        var inlineStarts = settings.InlineStarts;
        var pressure = settings.Pressure;
        var requestEdge = settings.RequestEdge;
        var partitions = settings.Partitions;
        var groups = PartitionGroups.RoomBehind(partitions);
        var scopes = PartitionGroups.Total(partitions, groups);
        var group = PartitionGroups.ServedBy(node);
        if (group > groups) throw new NotSupportedException($"This store has no room for the partition group of node '{node}'.");
        if (settings.ProtectsRootStarts) ArgumentNullException.ThrowIfNull(ownerWake);
        var jobWorkers = settings.Jobs?.Workers;
        if (jobWorkers is not null) workerResults ??= new();
        var store = new EfStore(create, settings.Projection)
            { AdmissionPressure = pressure, ProtectChildBirths = settings.ProtectChildBirths, SharesWorkerJobOrigin = jobWorkers?.CarriesWorkForItsStarter };
        await store.PrepareOwnerAsync(cancellationToken);
        var localOwners = Math.Max(1, group == 0 ? inlineStarts?.CommitOwners ?? 1 : pressure?.OwnersOf(group) ?? 1);
        if (inlineStarts is not null) await inlineStarts.PrepareAsync(store, group, localOwners, cancellationToken);
        var scope = Bind(store, actor, settings.AuxiliaryActor, settings.Mappings);
        await store.PrimeAdmissionPressureAsync(cancellationToken);
        var watchdog = new Watchdog(Defaults.Lease, settings.EndProcess);
        var watched = watchdog.Watch(store);
        var adapter = new ActorAdapter(store.WorkerHeaders(scope), actor, store.RootSelfIssuer, rootJobHandle: store.RootJobHandle,
            rootHeldReplies: true, auxiliaryActor: settings.AuxiliaryActor,
            local: settings.Held is not null ? (settings.Held.Pending, node) : null,
            supported: settings.Mappings.Select(m => m.Rule).ToArray())
        {
            JobPoolOf = jobWorkers?.PoolsByGroup is not { Count: > 0 } pools ? null
                : partition => pools.GetValueOrDefault(PartitionGroups.Of(partition, partitions))
        };
        // A store error a drain retried is reported as a loop error of the node made below: counted, and reported once per
        // distinct error per window, so a drain the deadline kills shows why it made no progress.
        RuntimeNode? reporter = null;
        var relay = requestEdge is null ? null : await requestEdge.OpenLiveRepliesAsync(create,
            RecordLoopError, cancellationToken);
        var workers = new WorkerOptions
        {
            Partitions = partitions, Backlog = pressure?.Backlog,
            WakeInboxes = partitions => ownerWake?.Send(partitions),
            OnDrainStoreError = RecordLoopError,
            OnWorked = pressure is null ? null : (time, starts) => pressure.Brake.Worked(node, time, starts),
            WorkloadClassOf = pressure is not { Brake.NamesGroups: true } ? null
                : instance => pressure.Brake.NameOf(PartitionGroups.Of(new InstanceRef(instance).Partition, partitions)),
            Transport = settings.Replies
        };
        var host = DurableHost.ForNode(node, watched, adapter, partitions, workers);
        var relayStop = relay is null ? null : new CancellationTokenSource();
        Task? relaying = null;
        var relayStopping = 0;
        var workersReady = jobWorkers is null ? null : new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Starts, events and commands are committed by the edge of whichever node receives them, and an owner's commit can
        // write to another owner's inbox. The node that commits tells the owner of the partition, on this node or another.
        IWakeSignal? wake = !settings.ProtectsRootStarts ? null : relay as NodeSignals
            ?? (IWakeSignal)new PostgresWakeSignal(create, scopes, RecordLoopError);
        var runtime = new RuntimeNode(node, watched, partitions, settings.Loops, wake: wake, beside: RunBesideAsync,
            beforeRelease: host.DrainEnteredTurnsAsync, onFault: settings.OnFault, groups: groups)
        {
            InitialLocalOwners = localOwners,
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
            if (wake is not null) ownerWake!.Attach(wake);
            await runtime.StartAsync(host, cancellationToken);
            inlineStarts?.Attach(store, host.InlineStartOwner ?? throw new InvalidOperationException("Inline starts need an owned Worker."),
                runtime.WakeLocal, settings.Held);
            if (workerResults is not null)
            {
                var owner = host.WorkerResultOwner ?? throw new InvalidOperationException("Worker results require an owned Worker.");
                runtime.CloseQualifiedResults = owner.CloseQualifiedWorkerResults;
                workerResults.Attach(store, owner, watchdog, runtime.WakeQualifiedWorkerResult);
            }
            workersReady?.SetResult();
            return runtime;
        }
        catch
        {
            StopRelay();
            if (wake is not null) ownerWake!.Detach(wake);
            await runtime.KillAsync();
            throw;
        }

        void RecordLoopError(Exception error) => Volatile.Read(ref reporter)?.RecordLoopError(error);

        async Task RunBesideAsync(CancellationToken stop)
        {
            // Hints are best effort and never own durable work. A wake that fails is reported at once, and the node goes
            // on with its periodic poll.
            var waking = wake is PostgresWakeSignal signal ? RunWakeAsync(signal, stop) : Task.CompletedTask;
            try
            {
                List<Task> loops =
                [
                    watchdog.RunAsync(RecordLoopError, stop),
                    ExpiredRowSweep.RunAsync(store, RecordLoopError, stop),
                    settings.Maintain(RecordLoopError, stop)
                ];
                if (jobWorkers is not null) loops.Add(RunJobWorkersAsync(jobWorkers, stop));
                await Task.WhenAll(loops);
            }
            finally
            {
                if (wake is not null) ownerWake!.Detach(wake);
                StopRelay();
                // A node that stops closes its wake sessions before the stop returns. A loop that failed on its own
                // is not held up by them.
                if (stop.IsCancellationRequested) await waking;
            }
        }

        async Task RunJobWorkersAsync(JobWorkers workers, CancellationToken stop)
        {
            await workersReady!.Task.WaitAsync(stop);
            await workers.RunAsync(store.WorkerJobs, adapter, workerResults!.AcceptStagedAsync, scopes,
                scope => reporter!.Runtime.Activation(scope) is not null, () => reporter!.IsStopping,
                RecordLoopError, settings.Loops.PollInterval, stop, workerResults.HandInAsync);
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

    public static async Task<RuntimeNode> StartEmbeddedAsync(Func<ActorDb> create, string node, ActorCore.IActorType actor,
        Action<string> endProcess, LoopOptions options, CancellationToken cancellationToken, Action<Exception>? onFault,
        ActorCore.IActorType? auxiliaryActor,
        ProtectChildBirthsAsync? protectChildBirths, InlineRootRequests? inlineStarts,
        QualifiedWorkerResults? workerResults, ActorJobHost? jobs, int partitions, RootAdmissionPressure? pressure,
        HeldRootRequests? requests, Action release, Action<RuntimeNode>? attach, Action<RuntimeNode>? detach,
        Func<Action<Exception>, CancellationToken, Task> maintain, IReadOnlyList<ContributionMapping> mappings, JournalProjection projection)
    {
        var jobWorkers = jobs?.Workers;
        if (jobWorkers is not null) workerResults ??= new();
        var store = new EfStore(create, projection)
            { AdmissionPressure = pressure, ProtectChildBirths = protectChildBirths, SharesWorkerJobOrigin = jobWorkers?.CarriesWorkForItsStarter };
        await store.PrepareOwnerAsync(cancellationToken);
        if (inlineStarts is not null) await inlineStarts.PrepareAsync(store, group: 0, inlineStarts.CommitOwners, cancellationToken);
        var watchdog = new Watchdog(Defaults.Lease, endProcess);
        var watched = watchdog.Watch(store);
        RuntimeNode? reporter = null;
        var workers = new WorkerOptions
        {
            Partitions = partitions,
            OnDrainStoreError = RecordLoopError,
            OnWorked = pressure is null ? null : (time, starts) => pressure.Brake.Worked(node, time, starts),
            Transport = requests,
            Backlog = pressure?.Backlog
        };
        var adapter = new ActorAdapter(
            store.WorkerHeaders(Bind(store, actor, auxiliaryActor, mappings)), actor, store.RootSelfIssuer,
            rootJobHandle: store.RootJobHandle, rootHeldReplies: true, auxiliaryActor: auxiliaryActor,
            local: requests is null ? null : (requests.Pending, node),
            supported: mappings.Select(m => m.Rule).ToArray());
        var host = DurableHost.ForNode(node, watched, adapter, partitions, workers);
        await store.PrimeAdmissionPressureAsync(cancellationToken);
        var workersReady = jobWorkers is null ? null : new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new RuntimeNode(node, watched, partitions, options, beside: RunBesideAsync,
            beforeRelease: host.DrainEnteredTurnsAsync, onFault: onFault)
        {
            AfterCleanStop = release
        };
        Volatile.Write(ref reporter, runtime);
        attach?.Invoke(runtime);
        try
        {
            await runtime.StartAsync(host, cancellationToken);
            inlineStarts?.Attach(store, host.InlineStartOwner ?? throw new InvalidOperationException("Inline starts need an owned Worker."),
                runtime.WakeLocal, requests);
            if (workerResults is not null)
            {
                var owner = host.WorkerResultOwner ?? throw new InvalidOperationException("Worker results require an owned Worker.");
                runtime.CloseQualifiedResults = owner.CloseQualifiedWorkerResults;
                workerResults.Attach(store, owner, watchdog, runtime.WakeQualifiedWorkerResult);
            }
            workersReady?.SetResult();
            return runtime;
        }
        catch
        {
            detach?.Invoke(runtime);
            await runtime.KillAsync();
            throw;
        }

        void RecordLoopError(Exception error) => Volatile.Read(ref reporter)?.RecordLoopError(error);

        async Task RunBesideAsync(CancellationToken stop)
        {
            try
            {
                List<Task> loops = [watchdog.RunAsync(RecordLoopError, stop), ExpiredRowSweep.RunAsync(store, RecordLoopError, stop),
                    maintain(RecordLoopError, stop)];
                if (jobWorkers is not null) loops.Add(RunJobWorkersAsync(jobWorkers, stop));
                await Task.WhenAll(loops);
            }
            finally
            {
                if (Volatile.Read(ref reporter) is { } owner) detach?.Invoke(owner);
            }
        }

        async Task RunJobWorkersAsync(JobWorkers workers, CancellationToken stop)
        {
            await workersReady!.Task.WaitAsync(stop);
            await workers.RunAsync(store.WorkerJobs, adapter, workerResults!.AcceptStagedAsync, partitions,
                scope => reporter!.Runtime.Activation(scope) is not null, () => reporter!.IsStopping,
                RecordLoopError, options.PollInterval, stop, workerResults.HandInAsync);
        }
    }
}
