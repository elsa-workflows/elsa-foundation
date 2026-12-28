using System.Collections.Concurrent;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Partitions;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.Data.Sqlite;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Persistence.Sqlite;

public static partial class SqliteEmbeddedHosting
{
    // Share this edge with ingress and the running owner, including admissions made before it starts.
    // A successor can recover durable work through a different edge. An earlier wait may then time out.
    internal static SqliteDirectRequests CreateRequests(string databasePath, string node, string actorType,
        TimeSpan? deduplicationWindow = null, RootAdmissionPressure? pressure = null,
        ProtectRootStartAsync? protectRootStart = null, string? authoredStandaloneTenant = null)
    {
        RootAdmission.RequireActorType(actorType);
        ArgumentException.ThrowIfNullOrWhiteSpace(node);
        if (node.Length > 256 || node.Contains('|') || node.Contains('\0') || DurableKeyJson.HasUnpairedSurrogate(node))
            throw new ArgumentException("Invalid SQLite reply node.", nameof(node));
        var window = deduplicationWindow ?? TimeSpan.FromHours(1);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);
        using var file = AcquireFile(databasePath);
        using var db = new EngineDb(file.Options);
        pressure ??= RootAdmissionPressure.CreateDefault();
        var publicEventHost = new RootPublicEventHost(actorType) { AuthoredStandaloneTenant = authoredStandaloneTenant };
        return new(file.Path, node, actorType, window, publicEventHost,
            pressure, protectRootStart);
    }

    internal sealed class SqliteDirectRequests : IReplyTransport
    {
        private readonly string path;
        private readonly string node;
        private readonly string actorType;
        private readonly Admission admission;
        private readonly HeldRootRequests edge;
        private readonly ProtectRootStartAsync? protectRootStart;
        private RuntimeNode? startWake;
        private readonly ConcurrentDictionary<Task, byte> abandonedWrites = new();

        internal SqliteDirectRequests(string path, string node, string actorType, TimeSpan window, RootPublicEventHost? publicEventHost, RootAdmissionPressure? pressure = null,
            ProtectRootStartAsync? protectRootStart = null)
        {
            (this.path, this.node, this.actorType, DeduplicationWindow) = (path, node, actorType, window);
            Pressure = pressure;
            PublicEventHost = publicEventHost;
            this.protectRootStart = protectRootStart;
            admission = new(this, path, window, protectRootStart);
            edge = new(admission, node, actorType);
        }

        internal TimeSpan DeduplicationWindow { get; }
        internal RootAdmissionPressure? Pressure { get; }
        internal RootPublicEventHost? PublicEventHost { get; }
        internal Requests Pending => edge.Pending;
        internal HeldRootRequests HeldEdge => edge;

        internal void AttachStartWake(RuntimeNode runtime) => Interlocked.CompareExchange(ref startWake, runtime, null);

        internal void DetachStartWake(RuntimeNode runtime) => Interlocked.CompareExchange(ref startWake, null, runtime);

        internal void RequireBinding(string databasePath, string configuredType, string? owner = null)
        {
            using var file = AcquireFile(path);
            if (file.Path != databasePath || actorType != configuredType || owner is not null && owner != node)
                throw new ArgumentException("SQLite held requests must share the owner node, database and actor type.");
        }

        internal ValueTask<long> ReadClockAsync(CancellationToken token = default) => admission.ReadClockAsync(token);

        internal IProtectedRootStarts BindProtectedRootStarts(ActorCore.BoundScope scope)
        {
            ArgumentNullException.ThrowIfNull(scope);
            if (protectRootStart is not { } protect)
                throw new InvalidOperationException("Configure SQLite root start protection before binding one-way starts.");
            return BindProtectedRootStarts(scope, protect);
        }

        /// <param name="triggered">Whether these starts are due for a trigger that the runtime stored earlier, so that they are never held back.</param>
        internal IProtectedRootStarts BindProtectedRootStarts(ActorCore.BoundScope scope, ProtectRootStartAsync protect, bool triggered = false) =>
            new BoundProtectedRootStarts(actorType,
                (operation, spec, token, caller) => admission.StartProtectedAsync(new(scope.Tenant, operation, spec, Triggered: triggered), protect, token, caller),
                (reference, token) => admission.ReadRootBirthFingerprintAsync(scope.Tenant, reference, token));

        internal Task<string?> ClaimExclusiveKeyAsync(string tenant, string reference, string exclusiveKey, CancellationToken token) =>
            admission.ClaimExclusiveKeyAsync(tenant, reference, exclusiveKey, token);

        internal Task<EventRegistrationResult> ApplyEventStartsAsync(ActorCore.BoundScope scope, string slot, long revision,
            IReadOnlyList<EventStartRegistration> registrations, CancellationToken token) =>
            admission.ApplyEventStartsAsync(scope.Tenant, slot, revision, registrations, token);

        internal IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(ActorCore.BoundScope scope) =>
            new BoundAuthoredStandaloneEventOutbox(
                (after, token) => admission.ReadAuthoredStandaloneEventsAsync(scope, after, token),
                (occurrence, fingerprint, token) => admission.AcknowledgeAuthoredStandaloneEventAsync(scope, occurrence, fingerprint, token));

        internal Task<IReadOnlyList<EventStartTarget>> ListEventStartsAsync(ActorCore.BoundScope scope, string? after, CancellationToken token) =>
            admission.ListEventStartsAsync(scope.Tenant, after, token);

        internal Task<long> ReadEventStartTailAsync(ActorCore.BoundScope scope, CancellationToken token) =>
            admission.ReadEventStartTailAsync(scope.Tenant, token);

        internal Task<IReadOnlyList<EventStartScanItem>> ReadEventStartPageAsync(ActorCore.BoundScope scope, long after, long through, int limit,
            CancellationToken token) => admission.ReadEventStartPageAsync(scope.Tenant, after, through, limit, token);

        internal Task<ActorCore.Admission> AdmitEventStartAsync(ActorCore.BoundScope scope, string target,
            Func<EventStartTarget, ActorCore.StartSpec> start, ProtectRootStartAsync protect, CancellationToken token) =>
            admission.AdmitEventStartAsync(scope.Tenant, target, start, protect, token);

        internal Task<int> PruneSettledEventStartsAsync(ActorCore.BoundScope scope, CancellationToken token) =>
            admission.PruneSettledEventStartsAsync(scope.Tenant, token);

        internal Task<bool> ConfirmEventStartRegistrationDrainedAsync(ActorCore.BoundScope scope, string slot, long revision,
            CancellationToken token) => admission.ConfirmEventStartRegistrationDrainedAsync(scope.Tenant, slot, revision, token);

        /// <summary>What this file can prove about the scope's prepared starts.</summary>
        internal PreparedStartProofs Proofs(ActorCore.BoundScope scope) => admission.Proofs(scope);

        internal Task<int> PrunePreparedStartsAsync(ActorCore.BoundScope scope, CancellationToken token) =>
            admission.PrunePreparedStartsAsync(scope, token);

        internal Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(ActorCore.BoundScope scope, string operation, string sourceDigest,
            IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew, CancellationToken token) =>
            admission.DeliverPreparedWaitsAsync(scope, operation, sourceDigest, deliveries, allowNew, token);

        void IReplyTransport.Send(string destination, Reply reply) => edge.Send(destination, reply);

        internal ValueTask<ActorCore.Reply> RequestAsync(ActorCore.BoundScope scope, ActorCore.Target target, string id, string kind, string? payload,
            ActorCore.AddOptions? add, ActorCore.RequestOptions request, CancellationToken token) =>
            DuringLocalOwnershipAsync(() => edge.RequestAsync(scope, target, id, kind, payload, add, request, token), token);

        internal ValueTask<ActorCore.Reply> RequestOperatorAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor, string id, string kind,
            ActorCore.OperatorCommand command, TimeSpan? keepFor, ActorCore.RequestOptions request, CancellationToken token) =>
            DuringLocalOwnershipAsync(() => edge.RequestOperatorAsync(scope, id, request, keepFor,
                (caller, ct) => admission.OperateAsync(actor, kind, command, caller, ct),
                ct => ReadOperatorStatusAsync(scope.Tenant, actor.Id, ct), token), token);

        internal ValueTask<ActorCore.ActorStatus?> ReadOperatorStatusAsync(string tenant, string reference, CancellationToken token) =>
            ObserveOperatorStatusAsync(ct => admission.ReadOperatorStatusAsync(tenant, reference, ct), token);

        internal static async ValueTask<ActorCore.ActorStatus?> ObserveOperatorStatusAsync(
            Func<CancellationToken, ValueTask<ActorCore.ActorStatus?>> read, CancellationToken token)
        {
            // The timeout is already settled. A SQLite command can wait synchronously despite its cancellation token.
            var allowance = TimeSpan.FromMilliseconds(100);
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(token);
            observation.CancelAfter(allowance);
            var readToken = observation.Token;
            var pending = Task.Run(async () => await read(readToken), readToken);
            try { return await pending.WaitAsync(allowance, token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
            catch (Exception error) when (error is TimeoutException or SqliteException or StoreException ||
                error is IOException and not SqliteHostLockException) { return null; }
            finally
            {
                if (!pending.IsCompletedSuccessfully) _ = ObserveAbandonedAsync(pending);
            }
        }

        internal IDisposable AcquireReplyLease(CancellationToken cancellationToken = default) =>
            AcquireFile(path, this, cancellationToken);

        private async ValueTask<ActorCore.Reply> DuringLocalOwnershipAsync(Func<ValueTask<ActorCore.Reply>> request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (AcquireReplyLease(token)) token.ThrowIfCancellationRequested();
            try { return await request(); }
            catch (SqliteHostLockException)
            {
                return new(null, null, Error: "lost");
            }
        }

        // An abandoned write keeps its reply lease, and so the file, until SQLite rolls back after its caller gave up.
        // Only abandoned writes are awaited: live callers on a shared edge must not hold up an owner's stop.
        internal async Task WhenAbandonedWritesSettledAsync(CancellationToken token)
        {
            if (abandonedWrites.IsEmpty) return;
            try { await Task.WhenAll(abandonedWrites.Keys).WaitAsync(token); }
            catch (Exception) when (!token.IsCancellationRequested) { } // Each write ends by rollback or its own fault.
        }

        private void TrackAbandoned(Task write)
        {
            abandonedWrites.TryAdd(write, 0);
            _ = write.ContinueWith(settled => abandonedWrites.TryRemove(settled, out _), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private static async Task ObserveAbandonedAsync(Task operation)
        {
            try { await operation; }
            catch (Exception) { } // The caller's wait has already settled.
        }

        private sealed class Admission(SqliteDirectRequests owner, string path, TimeSpan window, ProtectRootStartAsync? protectRootStart)
            : IHeldRootAdmission
        {
            public Task<HeldRootAdmission> PublishAsync(HeldRootRequest request, string key, string? payload, CancellationToken token) =>
                WriteAsync(request.Tenant, RootAdmissionKind.Input, (admission, attempt, ct) =>
                    admission.PublishRequestAsync(request, key, payload, ct, attempt), token);

            public async ValueTask<long> ReadClockAsync(CancellationToken token)
            {
                using var file = AcquireFile(path);
                return await ForFile(file).ReadTimeAsync(token);
            }

            public void RequireRoomForStart(string tenant) => owner.Pressure?.RequireRoomForStart(tenant);

            public async Task<string?> StartAsync(HeldRootRequest request, StartSpec spec, CancellationToken token)
            {
                var start = RootStart.FromRequest(request, spec);
                if (protectRootStart is null)
                    return (await WriteAsync(request.Tenant, RootAdmissionKind.Start, (admission, attempt, ct) =>
                        admission.StartAsync(start, ct, attempt), token))?.Actor?.Id;
                var guarded = new ProtectedStart(start.Tenant, start.Operation, spec, start.KeepFor, start.Reply);
                var result = await OnWriteWorkerAsync(
                    () => ProtectedStarts.AdmitAsync(guarded, protectRootStart, token, token, WakeStartedActor), token);
                return result?.Actor?.Id;
            }

            private ProtectedRootAdmission ProtectedStarts => new(new FileStore(this), window, owner.Pressure);

            private void WakeStartedActor(InstanceRef actor) =>
                Volatile.Read(ref owner.startWake)?.WakeLocalInbox(actor.Partition, actor.Id);

            // SQLite's bounded synchronous commands may keep running briefly after cancellation. Await
            // the worker so the linked token stays registered and a landed COMMIT can still be reported.
            internal Task<ActorCore.Admission?> StartProtectedAsync(ProtectedStart start, ProtectRootStartAsync protect,
                CancellationToken token, CancellationToken caller) =>
                Task.Run(() => ProtectedStarts.AdmitAsync(start, protect, token, caller, WakeStartedActor), token);

            internal Task<ActorCore.Admission> AdmitEventStartAsync(string tenant, string target,
                Func<EventStartTarget, ActorCore.StartSpec> start, ProtectRootStartAsync protect, CancellationToken token) =>
                Task.Run(() => ProtectedStarts.AdmitEventAsync(tenant, target, start, ct => ReadEventStartAsync(tenant, target, ct),
                    protect, token, WakeStartedActor), token);

            /// <summary>Deliveries to this file. Each transaction holds the file only while it runs.</summary>
            private sealed class FileStore(Admission admission) : IDeliveryStore
            {
                // The file's writer decides alone, so a commit that has begun ends without waiting for anyone. A read takes no turn behind the
                // writers, as on a server.
                public Task<T> RunAsync<T>(Func<IDeliveryTransaction, CancellationToken, Task<T>> work, CancellationToken token, bool readOnly = false,
                    CancellationToken? caller = null) =>
                    admission.WithFileAsync(file => readOnly ? null : file.ReplyWrites, () => { },
                        (file, ct) => ((IDeliveryStore)file.Store).RunAsync(work, ct, readOnly), token);

                public bool IsTemporary(Exception error) => DatabaseFailures.IsTemporary(error);
            }

            /// <summary>The same, for a caller that would rather have no answer than wait long for a busy file.</summary>
            private sealed class ImpatientFileStore(Admission admission) : IDeliveryStore
            {
                private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

                public async Task<T> RunAsync<T>(Func<IDeliveryTransaction, CancellationToken, Task<T>> work, CancellationToken token,
                    bool readOnly = false, CancellationToken? caller = null)
                {
                    using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
                    bounded.CancelAfter(Patience);
                    try
                    {
                        return await admission.OnWriteWorkerAsync(() => new FileStore(admission).RunAsync(work, bounded.Token, readOnly), bounded.Token);
                    }
                    catch (OperationCanceledException error) when (!token.IsCancellationRequested)
                    {
                        throw new TimeoutException("The SQLite file stayed busy.", error);
                    }
                }

                public bool IsTemporary(Exception error) => DatabaseFailures.IsTemporary(error);
            }

            internal PreparedStartProofs Proofs(ActorCore.BoundScope scope) => new(new ImpatientFileStore(this), scope);

            // Stopping the owner waits for the worker. The caller cancels first, so a removal that holds the file ends before its host does.
            internal Task<int> PrunePreparedStartsAsync(ActorCore.BoundScope scope, CancellationToken token) =>
                OnWriteWorkerAsync(() => new PreparedStartProofs(new FileStore(this), scope).PruneAsync(token), token);

            internal Task<string?> ClaimExclusiveKeyAsync(string tenant, string reference, string exclusiveKey, CancellationToken token) =>
                OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.ClaimExclusiveKeyAsync(tenant, reference, exclusiveKey, ct), token), token);

            internal Task<EventRegistrationResult> ApplyEventStartsAsync(string tenant, string slot, long revision,
                IReadOnlyList<EventStartRegistration> registrations, CancellationToken token) =>
                OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.ApplyEventStartsAsync(tenant, slot, revision, registrations, ct), token), token);

            internal Task<IReadOnlyList<AuthoredStandaloneEvent>> ReadAuthoredStandaloneEventsAsync(ActorCore.BoundScope scope,
                AuthoredStandaloneEventCursor? after, CancellationToken token) =>
                OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.BindAuthoredStandaloneEvents(scope).ReadAsync(after, ct).AsTask(), token), token);

            internal Task<bool> AcknowledgeAuthoredStandaloneEventAsync(ActorCore.BoundScope scope, string occurrence,
                string fingerprint, CancellationToken token) =>
                OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.BindAuthoredStandaloneEvents(scope).AcknowledgeAsync(occurrence, fingerprint, ct).AsTask(), token), token);

            internal Task<IReadOnlyList<EventStartTarget>> ListEventStartsAsync(string tenant, string? after, CancellationToken token) =>
                OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.ListEventStartsAsync(tenant, after, ct), token), token);

            internal Task<long> ReadEventStartTailAsync(string tenant, CancellationToken token) =>
                OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.ReadEventStartTailAsync(tenant, ct), token), token);

            internal Task<IReadOnlyList<EventStartScanItem>> ReadEventStartPageAsync(string tenant, long after, long through, int limit,
                CancellationToken token) => OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.ReadEventStartPageAsync(tenant, after, through, limit, ct), token), token);

            internal Task<(EventStartTarget? Pending, string? Settled)> ReadEventStartAsync(string tenant, string target, CancellationToken token) =>
                OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.ReadEventStartAsync(tenant, target, ct), token), token);

            internal Task<int> PruneSettledEventStartsAsync(string tenant, CancellationToken token) =>
                OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.PruneSettledEventStartsAsync(tenant, ct), token), token);

            internal Task<bool> ConfirmEventStartRegistrationDrainedAsync(string tenant, string slot, long revision, CancellationToken token) =>
                OnWriteWorkerAsync(() => WriteWithFileAsync(RootAdmissionKind.Start, null,
                    (admission, ct) => admission.ConfirmEventStartRegistrationDrainedAsync(tenant, slot, revision, ct), token), token);

            internal Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(ActorCore.BoundScope scope, string operation, string sourceDigest,
                IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew, CancellationToken token) =>
                WriteAsync(scope.Tenant, RootAdmissionKind.Input, (admission, attempt, ct) =>
                    admission.DeliverPreparedWaitsAsync(scope, operation, sourceDigest, deliveries, allowNew, ct, attempt), token);

            public async Task<HeldRootAdmission> SendAsync(HeldRootRequest request, string reference, string kind, string? payload,
                CancellationToken token)
            {
                if (DirectMessage.FromRequest(request, reference, kind, payload) is not { } message) return HeldRootAdmission.Refused;
                return (await WriteAsync(request.Tenant, RootAdmissionKind.Input, (admission, attempt, ct) =>
                    admission.SendAsync(message, ct, attempt), token)).ForCaller();
            }

            internal Task<ActorCore.Admission?> OperateAsync(ActorCore.ActorRef actor, string kind, ActorCore.OperatorCommand command,
                HeldRootRequest request, CancellationToken token) =>
                WriteAsync(request.Tenant, RootAdmissionPressure.Operator(kind), (admission, attempt, ct) =>
                    admission.OperateAsync(new(request.Tenant, actor.Id, request.Caller.Id, kind, command.Selection)
                    {
                        KeepFor = request.KeepFor, ThenDelete = command.ThenDelete, Reply = new(request.Address, request.Caller.Deadline)
                    }, ct, attempt), token);

            public async ValueTask<ActorCore.ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token)
            {
                using var file = AcquireFile(path);
                var store = new EfStore(() => new EngineDb(file.Options));
                return (ActorCore.ActorStatus?)(await store.ReadFirstRootAsync(tenant, reference, token))?.Status;
            }

            internal async ValueTask<ActorCore.ActorStatus?> ReadOperatorStatusAsync(string tenant, string reference, CancellationToken token)
            {
                using var file = AcquireFile(path);
                return await ForFile(file).ReadStatusAsync(tenant, reference, token);
            }

            internal async Task<string?> ReadRootBirthFingerprintAsync(string tenant, string reference, CancellationToken token)
            {
                using var file = AcquireFile(path);
                return await ForFile(file).ReadRootBirthFingerprintAsync(tenant, reference, token);
            }

            private RootAdmission ForFile(FileLease file) =>
                CreateAdmission(file, window, owner.Pressure, owner.PublicEventHost);

            private Task<T> WriteAsync<T>(string tenant, RootAdmissionKind kind,
                Func<RootAdmission, RootAdmissionPressure.Attempt?, CancellationToken, Task<T>> admit, CancellationToken token) =>
                OnWriteWorkerAsync(async () =>
                {
                    using var attempt = owner.Pressure?.Begin(tenant, kind);
                    return await WriteWithFileAsync(kind, attempt, (admission, ct) => admit(admission, attempt, ct), token);
                }, token);

            private Task<T> WriteWithFileAsync<T>(RootAdmissionKind kind, RootAdmissionPressure.Attempt? attempt,
                Func<RootAdmission, CancellationToken, Task<T>> admit, CancellationToken token) =>
                WithFileAsync(file => attempt switch
                {
                    { IsBusy: true } => null,
                    not null when kind == RootAdmissionKind.ShedLoad => file.ReplyOperatorWrites,
                    _ => file.ReplyWrites
                }, () => attempt?.RolledBack(), admit, token);

            /// <summary>Runs the work on the file, in turn behind the selected lane, until SQLite gives it the lock.</summary>
            private async Task<T> WithFileAsync<T>(Func<FileLease, SemaphoreSlim?> selectLane, Action onRetry,
                Func<RootAdmission, CancellationToken, Task<T>> admit, CancellationToken token)
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var file = AcquireFile(path, owner, token);
                        if (selectLane(file) is not { } lane) return await admit(ForFile(file), token);
                        await lane.WaitAsync(token);
                        try { return await admit(ForFile(file), token); }
                        finally { lane.Release(); }
                    }
                    catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
                    {
                        onRetry();
                        await Task.Delay(25, token); // SQLITE_BUSY or SQLITE_LOCKED, with the original deadline.
                    }
                }
            }

            private async Task<T> OnWriteWorkerAsync<T>(Func<Task<T>> work, CancellationToken token)
            {
                // SQLite waits synchronously for BEGIN IMMEDIATE. The worker keeps its leases until it rolls back.
                var write = Task.Run(work, token);
                try { return await write.WaitAsync(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    owner.TrackAbandoned(write);
                    _ = ObserveAbandonedAsync(write);
                    throw;
                }
            }

        }
    }
}
