using System.Collections.Concurrent;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Partitions;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.PostgreSql;

/// <summary>
/// The receiving edge of held requests on a PostgreSQL store with held replies (<c>ReplyProtocol</c>): it holds each caller
/// until the owner answers, or until the request's deadline by database time. A request starts a root
/// (<see cref="Contract.Target.Start"/>) or sends to an exact root reference (<see cref="Contract.Target.Ref"/>). It is
/// also the <see cref="IReplyTransport"/> its node's owner answers through when the owner runs in this process
/// (<see cref="PostgresPreviewHosting.StartAsync"/>, its <c>replies</c>).
/// </summary>
/// <remarks>
/// A repeat of an operation reaches what the first one admitted and attaches this caller to nothing: it ends at its own
/// deadline with a timeout and the root's status, as a repeated direct request does.
/// </remarks>
public sealed class PostgresDirectRequests : IReplyTransport
{
    private readonly RootAdmission admission;
    private readonly HeldRootRequests edge;
    private readonly EfStore _store;
    private readonly string? _startType;
    private readonly ProtectRootStartAsync? _protectRootStart;
    private ReplyRelay? _liveReplies;

    internal PostgresDirectRequests(RootAdmission admission, EfStore store, string node, string? startType = null,
        ProtectRootStartAsync? protectRootStart = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(node);
        if (startType is not null) RootAdmission.RequireActorType(startType);
        this.admission = admission;
        _store = store;
        _startType = startType;
        _protectRootStart = protectRootStart;
        Node = node;
        edge = new(new Admission(admission, store, protectRootStart), node, startType);
    }

    /// <summary>The node whose callers these are: a reply addressed to another node is not this edge's.</summary>
    public string Node { get; }

    /// <summary>The nodes that run in this process, by name.</summary>
    internal ConcurrentDictionary<string, NodeSignals> LocalNodes { get; init; } = [];

    /// <summary>How long a start or input operation is deduplicated, for the Foundation opened with these requests.</summary>
    public TimeSpan DeduplicationWindow { get; internal init; } = TimeSpan.FromHours(1);

    /// <summary>The database time, in milliseconds, that a request's deadline is measured against.</summary>
    public ValueTask<long> ReadClockAsync(CancellationToken cancellationToken = default) => admission.ReadTimeAsync(cancellationToken);

    internal async Task<Contract.ActorRef?> ClaimExclusiveKeyAsync(Contract.BoundScope scope, Contract.ActorRef actor, string exclusiveKey,
        CancellationToken token) =>
        await admission.ClaimExclusiveKeyAsync(scope.Tenant, actor.Id, exclusiveKey, token) is { } holder ? new(holder) : null;

    /// <summary>Binds one-way protected starts to this PostgreSQL store and the host's selected tenant.</summary>
    public IProtectedRootStarts BindProtectedRootStarts(Contract.BoundScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (_protectRootStart is not { } protect)
            throw new InvalidOperationException("Configure PostgreSQL root start protection before binding one-way starts.");
        return BindProtectedRootStarts(scope, protect);
    }

    /// <param name="triggered">Whether these starts are due for a trigger that the runtime stored earlier, so that they are never held back.</param>
    internal IProtectedRootStarts BindProtectedRootStarts(Contract.BoundScope scope, ProtectRootStartAsync protect, bool triggered = false)
    {
        if (_startType is not { } actorType)
            throw new InvalidOperationException("Configure PostgreSQL root start protection before binding one-way starts.");
        return new BoundProtectedRootStarts(actorType,
            (operation, spec, token, caller) => admission.StartProtectedAsync(new(scope.Tenant, operation, spec, Triggered: triggered), protect, token, caller),
            (reference, token) => admission.ReadRootBirthFingerprintAsync(scope.Tenant, reference, token));
    }

    /// <summary>
    /// Binds one-way starts whose protector owns the transaction: it protects the executable and calls back to write
    /// the receipt, the birth and the creator message on the same PostgreSQL transaction.
    /// </summary>
    public IProtectedRootStarts BindAtomicPublishedStarts(Contract.BoundScope scope, ProtectAndAdmitRootStartAsync protect)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(protect);
        if (_startType is not { } actorType || _protectRootStart is null)
            throw new InvalidOperationException("Atomic published starts require the protected PostgreSQL runtime.");
        return new BoundProtectedRootStarts(actorType,
            (operation, spec, token, caller) => admission.AdmitAtomicRootStartAsync(scope.Tenant, operation, spec, protect, token, caller),
            (reference, token) => admission.ReadRootBirthFingerprintAsync(scope.Tenant, reference, token));
    }

    internal Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(Contract.BoundScope scope, string operation, string sourceDigest,
        IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew, CancellationToken token) =>
        admission.DeliverPreparedWaitsAsync(scope, operation, sourceDigest, deliveries, allowNew, token);

    internal Requests Pending => edge.Pending;
    internal HeldRootRequests HeldEdge => edge;
    internal RootAdmissionPressure? Pressure => admission.Pressure;
    internal OwnerWake? Wake => admission.Wake;

    internal void RequireSharedStore(Func<EngineDb> create)
    {
        if (!admission.UsesDatabaseFactory(create))
            throw new ArgumentException("Held requests and the Foundation must use the same PostgreSQL store factory.");
    }

    internal void RequireSharedStore(Func<EngineDb> create, string actorType)
    {
        RequireSharedStore(create);
        if (_startType != actorType)
            throw new ArgumentException("Held requests and the Foundation must use the same primary actor type.");
    }

    internal bool ProtectsRootStarts => _protectRootStart is not null;

    internal ValueTask<bool> ReceiveAsync(string destination, Reply reply, CancellationToken stop) =>
        edge.ReceiveAsync(destination, reply, stop);

    void IReplyTransport.Send(string destination, Reply reply)
    {
        if (destination == Node) edge.Send(destination, reply);
        // Only a reset on the receiving node ends its wait. The durable route can follow a remote handoff.
        else if (reply is not { Key: "lost", Channel: null, Error: "lost" })
            Volatile.Read(ref _liveReplies)?.Send(destination, reply);
    }

    internal Task<ReplyRelay> OpenLiveRepliesAsync(Func<EngineDb> create, Action<Exception> onFault, CancellationToken token) =>
        ReplyRelay.OpenAsync(create, Node, LocalNodes, reply => edge.Send(Node, reply), () => Pending.HasOpen, onFault, token);

    internal void AttachLiveReplies(ReplyRelay relay)
    {
        if (Interlocked.CompareExchange(ref _liveReplies, relay, null) is not null)
            throw new InvalidOperationException("The reply edge already has a listening owner.");
    }

    internal void DetachLiveReplies(ReplyRelay relay) => Interlocked.CompareExchange(ref _liveReplies, null, relay);

    internal Func<CancellationToken, ValueTask<long>> ReplyClock
    {
        get => edge.ReplyClock;
        set => edge.ReplyClock = value;
    }

    internal ValueTask<Contract.Reply> RequestAsync(Contract.BoundScope scope, Contract.Target target,
        string id, string kind, string? payload, Contract.AddOptions? add, Contract.RequestOptions request, CancellationToken stop) =>
        edge.RequestAsync(scope, target, id, kind, payload, add, request, stop);

    internal ValueTask<Contract.Reply> RequestOperatorAsync(Contract.BoundScope scope, Contract.ActorRef actor,
        string id, Contract.AddOptions? add, Contract.RequestOptions request,
        Func<HeldRootRequest, CancellationToken, Task<Contract.Admission?>> admit, CancellationToken token) =>
        edge.RequestOperatorAsync(scope, id, request, add?.KeepFor, admit,
            async ct => (Contract.ActorStatus?)(await _store.ReadFirstRootAsync(scope.Tenant, actor.Id, ct))?.Status, token);

    private sealed class Admission(RootAdmission admission, EfStore store, ProtectRootStartAsync? protectRootStart) : IHeldRootAdmission
    {
        public Task<HeldRootAdmission> PublishAsync(HeldRootRequest request, string key, string? payload, CancellationToken token) =>
            admission.PublishRequestAsync(request, key, payload, token);

        public ValueTask<long> ReadClockAsync(CancellationToken token) => admission.ReadTimeAsync(token);

        public void RequireRoomForStart(string tenant) => admission.Pressure?.RequireRoomForStart(tenant);

        public async Task<string?> StartAsync(HeldRootRequest request, StartSpec spec, CancellationToken token)
        {
            var start = RootStart.FromRequest(request, spec);
            var admitted = protectRootStart is null
                ? await admission.StartAsync(start, token)
                : await admission.StartProtectedAsync(new(start.Tenant, start.Operation, spec, start.KeepFor, start.Reply), protectRootStart, token, token);
            return admitted?.Actor?.Id;
        }

        public async Task<HeldRootAdmission> SendAsync(HeldRootRequest request, string reference, string kind, string? payload,
            CancellationToken token) => DirectMessage.FromRequest(request, reference, kind, payload) is { } message
            ? (await admission.SendAsync(message, token)).ForCaller() : HeldRootAdmission.Refused;

        public async ValueTask<Contract.ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token) =>
            (Contract.ActorStatus?)(await store.ReadFirstRootAsync(tenant, reference, token))?.Status;
    }
}
