using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Runtime;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Postgres;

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
    private readonly PostgresRootAdmission admission;
    private readonly HeldRootRequests edge;
    private readonly EfStore _store;
    private readonly string? _startType;
    private readonly ProtectRootStartAsync? _protectRootStart;
    private readonly bool _supportsKeys;
    private PostgresReplyRelay? _liveReplies;
    private IWakeSignal? _startWake;

    internal PostgresDirectRequests(PostgresRootAdmission admission, EfStore store, string node, string? startType = null,
        ProtectRootStartAsync? protectRootStart = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(node);
        if (startType is not null) PostgresRootAdmission.RequireActorType(startType);
        this.admission = admission;
        _store = store;
        _startType = startType;
        _protectRootStart = protectRootStart;
        _supportsKeys = admission.SupportsKeyedStarts();
        Node = node;
        edge = new(new Admission(admission, store, protectRootStart, startType, _supportsKeys), node, startType);
    }

    /// <summary>The node whose callers these are: a reply addressed to another node is not this edge's.</summary>
    public string Node { get; }

    /// <summary>How long a start or input operation is deduplicated, for the Foundation opened with these requests.</summary>
    public TimeSpan DeduplicationWindow { get; internal init; } = TimeSpan.FromHours(1);

    /// <summary>The database time, in milliseconds, that a request's deadline is measured against.</summary>
    public ValueTask<long> ReadClockAsync(CancellationToken cancellationToken = default) => admission.ReadReplyTimeAsync(cancellationToken);

    /// <summary>Binds one-way protected starts to this PostgreSQL store and the host's selected tenant.</summary>
    public IProtectedRootStarts BindProtectedRootStarts(Contract.BoundScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (_protectRootStart is not { } protect)
            throw new InvalidOperationException("Configure PostgreSQL root start protection before binding one-way starts.");
        return BindProtectedRootStarts(scope, protect);
    }

    internal IProtectedRootStarts BindProtectedRootStarts(Contract.BoundScope scope, ProtectRootStartAsync protect)
    {
        if (_startType is not { } actorType)
            throw new InvalidOperationException("Configure PostgreSQL root start protection before binding one-way starts.");
        return new BoundProtectedRootStarts(actorType,
            (operation, spec, token, caller) => admission.AdmitProtectedRootStartAsync(scope.Tenant, operation, spec, protect, token, caller,
                WakeStartedActor),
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
            (operation, spec, token, caller) => admission.AdmitAtomicRootStartAsync(scope.Tenant, operation, spec, protect, token, caller,
                WakeStartedActor),
            (reference, token) => admission.ReadRootBirthFingerprintAsync(scope.Tenant, reference, token));
    }

    // A one-way start commits its creator message from this edge, outside the owner's own commits. The owner would
    // find that row at its next periodic poll. The hint tells the node that holds the partition to read now. It is
    // sent after the commit and is best effort: a lost hint costs the wait for the poll and nothing else.
    private void WakeStartedActor(InstanceRef actor) => Volatile.Read(ref _startWake)?.Send(actor);

    /// <summary>The wake signal of the node this edge belongs to. The first one attached stays until it is detached.</summary>
    internal void AttachStartWake(IWakeSignal wake) => Interlocked.CompareExchange(ref _startWake, wake, null);

    internal void DetachStartWake(IWakeSignal wake) => Interlocked.CompareExchange(ref _startWake, null, wake);

    internal Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(Contract.BoundScope scope, string operation, string sourceDigest,
        IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew, CancellationToken token) =>
        admission.DeliverPreparedWaitsAsync(scope, operation, sourceDigest, deliveries, allowNew, token);

    internal Requests Pending => edge.Pending;
    internal HeldRootRequests HeldEdge => edge;
    internal RootAdmissionPressure? Pressure => admission.Pressure;

    internal void RequireEventBinding(Func<KernelDb> create)
    {
        if (!admission.UsesDatabaseFactory(create))
            throw new ArgumentException("Event starts and held requests must use the same PostgreSQL store factory.");
    }

    internal bool ProtectsRootStarts => _protectRootStart is not null;

    internal void RequirePublicEventBinding(Func<KernelDb> create, string actorType)
    {
        using var selected = create();
        var supportsPublicEvents = admission.SupportsPublicEvents();
        if (selected.UsesRootPublicEventStarts != supportsPublicEvents ||
            supportsPublicEvents && (!admission.UsesDatabaseFactory(create) || _startType != actorType ||
                ProtectsRootStarts && !selected.UsesRootPublicEventHost))
            throw new ArgumentException("Public Event requests must share the PostgreSQL store factory and actor type.");
    }

    internal void RequireScheduleBinding(Func<KernelDb> create, string actorType)
    {
        if (!admission.UsesDatabaseFactory(create) || _startType != actorType)
            throw new ArgumentException("Schedule occurrences and held requests must use the same PostgreSQL store factory and primary actor type.");
    }

    internal void RequireOperatorBinding(Func<KernelDb> create, string actorType)
    {
        if (!admission.UsesDatabaseFactory(create) || _startType != actorType)
            throw new ArgumentException("Selected operators and held requests must use the same PostgreSQL store factory and actor type.");
    }

    internal void RequireRootStartProtectionBinding(Func<KernelDb> create, string actorType)
    {
        if (_protectRootStart is not null && (!admission.UsesDatabaseFactory(create) || _startType != actorType))
            throw new ArgumentException("Protected held starts must use the same PostgreSQL store factory and primary actor type.");
    }

    internal void RequireKeyBinding(Func<KernelDb> create, string actorType, bool supportsKeys)
    {
        if (supportsKeys != _supportsKeys || supportsKeys && (!admission.UsesDatabaseFactory(create) || _startType != actorType))
            throw new ArgumentException("Caller-key requests require the same PostgreSQL store factory, profile and actor type.");
    }

    internal ValueTask<bool> ReceiveAsync(string destination, Reply reply, CancellationToken stop) =>
        edge.ReceiveAsync(destination, reply, stop);

    void IReplyTransport.Send(string destination, Reply reply)
    {
        if (destination == Node) edge.Send(destination, reply);
        // Only a reset on the receiving node ends its wait. The durable route can follow a remote handoff.
        else if (reply is not { Key: "lost", Channel: null, Error: "lost" })
            Volatile.Read(ref _liveReplies)?.Send(destination, reply);
    }

    internal Task<PostgresReplyRelay> OpenLiveRepliesAsync(Func<KernelDb> create, Action<Exception> onFault, CancellationToken token) =>
        PostgresReplyRelay.OpenAsync(create, Node, reply => edge.Send(Node, reply), onFault, token);

    internal void AttachLiveReplies(PostgresReplyRelay relay)
    {
        if (Interlocked.CompareExchange(ref _liveReplies, relay, null) is not null)
            throw new InvalidOperationException("The PostgreSQL reply edge already has a listening owner.");
    }

    internal void DetachLiveReplies(PostgresReplyRelay relay) => Interlocked.CompareExchange(ref _liveReplies, null, relay);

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

    private sealed class Admission(PostgresRootAdmission admission, EfStore store, ProtectRootStartAsync? protectRootStart,
        string? startType, bool supportsKeys) : IHeldRootAdmission
    {
        public bool SupportsEvents { get; } = admission.SupportsLiveEventWaits();
        public bool SupportsPublicEvents { get; } = admission.SupportsPublicEvents();
        public bool SupportsKeys { get; } = supportsKeys;

        public Task<Contract.Admission?> AdmitKeyAsync(HeldRootRequest request, Contract.Target.Key key, string kind,
            string? payload, CancellationToken token)
        {
            if (key.Spec is not null && protectRootStart is not null)
                throw new NotSupportedException("Held caller-key starts do not support configured root-start protection.");
            return admission.AdmitKeyedRequestAsync(request, key, kind, payload, startType, token);
        }

        public Task<HeldRootAdmission> PublishAsync(HeldRootRequest request, string key, string? payload, CancellationToken token) =>
            admission.PublishRequestAsync(request, key, payload, token);

        public ValueTask<long> ReadClockAsync(CancellationToken token) => admission.ReadReplyTimeAsync(token);

        public async Task<string?> StartAsync(HeldRootRequest request, StartSpec spec, CancellationToken token) =>
            (await admission.AdmitRootRequestAsync(request.Tenant, request.Caller.Id, spec, request.Node, request.Caller,
                request.ReleaseBeforeCommit, token, request.KeepFor, protectRootStart))?.Reference;

        public async Task<HeldRootAdmission> SendAsync(HeldRootRequest request, string reference, string kind, string? payload,
            CancellationToken token) =>
            (await admission.AdmitDirectRequestAsync(request.Tenant, reference, kind, payload, request.Node, request.Caller,
                request.ReleaseBeforeCommit, token, request.KeepFor)) switch
            {
                PostgresRootAdmission.DirectResult.Accepted => HeldRootAdmission.Accepted,
                PostgresRootAdmission.DirectResult.Duplicate => HeldRootAdmission.Duplicate,
                PostgresRootAdmission.DirectResult.Expired => HeldRootAdmission.Expired,
                _ => HeldRootAdmission.Refused
            };

        public async ValueTask<Contract.ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token) =>
            (Contract.ActorStatus?)(await store.ReadFirstRootAsync(tenant, reference, token))?.Status;
    }
}
