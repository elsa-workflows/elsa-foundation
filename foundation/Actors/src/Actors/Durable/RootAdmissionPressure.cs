using Elsa.Actors.Addressing;
using Elsa.Actors.Partitions;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Durable;

/// <summary>What asks to be admitted.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public enum RootAdmissionKind
{
    /// <summary>A start that a caller outside the engine asks for.</summary>
    Start,
    /// <summary>
    /// A start that is due for something that was stored earlier: a timer, a schedule, an event, or a request to a standalone trigger.
    /// It counts as a start, and is never held back by <see cref="StartBrake"/>.
    /// </summary>
    TriggeredStart,
    Input,
    ShedLoad
}

/// <summary>
/// Says in which partition group (<see cref="PartitionGroup"/>) a start runs, with everything that it starts itself: 0 for the ordinary
/// partitions, or the number of a group that the host knows.
/// </summary>
/// <remarks>
/// It is asked before any work in the database, on the caller's thread, and sometimes more than once. So it answers quickly, from memory,
/// and the same for the same start. It is not asked for a child, which follows its parent, nor for an occurrence of a schedule and a run
/// that may never be saved, which stay in the ordinary partitions. It can't tell from <see cref="StartSpec.Ephemeral"/> whether the run is saved:
/// a first turn that runs in memory before it is saved carries that mark too.
/// </remarks>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public delegate int SelectStartGroup(string tenant, StartSpec start);

/// <summary>
/// What one host admits. The owners of a host share one instance, so a tenant gets the same rate however many owners run,
/// and every further host adds its own. The workers publish backlog separately from incoming requests.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class RootAdmissionPressure
{
    private sealed class Bucket(double tokens, long at)
    {
        internal double Tokens { get; set; } = tokens;
        internal long At { get; set; } = at;
        internal int Reserved { get; set; }
    }

    private readonly object _sync = new();
    private readonly Dictionary<(string Tenant, RootAdmissionKind Kind), Bucket> _buckets = [];
    private readonly SemaphoreSlim _ordinary;
    private readonly SemaphoreSlim _operators;
    private readonly TimeProvider _time;
    private readonly Rate _ordinaryRate;
    private readonly Rate _operatorRate;
    private readonly IReadOnlyList<PartitionGroup> _groups;
    private HashSet<int> _full = [];
    private Func<CancellationToken, Task>? _coldRead;
    private long _lastColdRead;
    private bool _coldReading;

    internal sealed record Rate(int PerSecond, int Burst);

    /// <summary>How many starts, and separately how many messages, one tenant may send a host per second.</summary>
    public const int DefaultTenantRequestsPerSecond = 1_000;

    /// <param name="tenantRequestsPerSecond">Also the burst: after a quiet second a tenant may send this many at once.</param>
    /// <param name="selectGroup">Without it every start goes to the ordinary partitions.</param>
    /// <param name="groups">The partition groups that this host knows. <paramref name="selectGroup"/> can only answer one of these.</param>
    public static RootAdmissionPressure CreateDefault(int tenantRequestsPerSecond = DefaultTenantRequestsPerSecond, TimeProvider? timeProvider = null,
        SelectStartGroup? selectGroup = null, IReadOnlyList<PartitionGroup>? groups = null) => new(
        new(10_000, 8_000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)),
        ordinaryCapacity: 256, operatorCapacity: 32, ordinaryRate: new(tenantRequestsPerSecond, tenantRequestsPerSecond), operatorRate: new(100, 100), timeProvider, groups)
    {
        SelectGroup = selectGroup
    };

    internal RootAdmissionPressure(BacklogOptions backlog, int ordinaryCapacity, int operatorCapacity,
        Rate ordinaryRate, Rate operatorRate, TimeProvider? timeProvider = null, IReadOnlyList<PartitionGroup>? groups = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ordinaryCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(operatorCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ordinaryRate.PerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ordinaryRate.Burst);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(operatorRate.PerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(operatorRate.Burst);
        ArgumentOutOfRangeException.ThrowIfNegative(backlog.LowWater);
        ArgumentOutOfRangeException.ThrowIfLessThan(backlog.HighWater, backlog.LowWater);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(backlog.SampleInterval, TimeSpan.Zero);
        Backlog = backlog;
        _ordinary = new(ordinaryCapacity, ordinaryCapacity);
        _operators = new(operatorCapacity, operatorCapacity);
        _time = timeProvider ?? TimeProvider.System;
        _groups = groups ?? [];
        Brake = new(_time, _groups);
        _ordinaryRate = ordinaryRate;
        _operatorRate = operatorRate;
    }

    internal BacklogOptions Backlog { get; }

    internal StartBrake Brake { get; }

    private SelectStartGroup? SelectGroup { get; init; }

    public void LogTo(Microsoft.Extensions.Logging.ILogger logger) => Brake.LogTo(logger);

    public void RefreshOnDemand(Func<CancellationToken, Task> read)
    {
        _coldRead = read;
        _lastColdRead = _time.GetTimestamp();
    }

    // A complete pressure-list refresh is also an opportunity to release idle tenant buckets.
    internal void Refresh(IReadOnlyDictionary<int, int> estimates)
    {
        lock (_sync)
        {
            var full = estimates.Where(p => p.Value > Backlog.HighWater || p.Value >= Backlog.LowWater && _full.Contains(p.Key))
                .Select(p => p.Key).ToHashSet();
            Volatile.Write(ref _full, full);
            var now = _time.GetTimestamp();
            foreach (var (key, bucket) in _buckets.ToArray())
            {
                var rate = Limits(key.Kind);
                if (bucket.Reserved == 0 && _time.GetElapsedTime(bucket.At, now).TotalSeconds >= (double)rate.Burst / rate.PerSecond)
                    _buckets.Remove(key);
            }
        }
    }

    public Attempt Begin(string tenant, RootAdmissionKind kind) => Begin(tenant, kind, 0);

    private Attempt Begin(string tenant, RootAdmissionKind kind, int group)
    {
        ScheduleColdRead();
        var lane = kind == RootAdmissionKind.ShedLoad ? _operators : _ordinary;
        // A busy attempt can still replay a receipt. The store presents the refusal only after checking the receipt.
        return new(this, tenant, kind, group, lane.Wait(0) ? lane : null);
    }

    /// <summary>Begins a start that a caller outside the engine asks for, once <see cref="RequireRoomForStart"/> lets it in.</summary>
    public Attempt BeginStart(string tenant, StartSpec start)
    {
        var group = GroupOf(tenant, start);
        RequireRoomForStart(tenant, group);
        return Begin(tenant, RootAdmissionKind.Start, group);
    }

    /// <summary>Begins a start that is due for something that was stored earlier.</summary>
    public Attempt BeginTriggeredStart(string tenant, StartSpec start) =>
        Begin(tenant, RootAdmissionKind.TriggeredStart, GroupOf(tenant, start));

    /// <summary>The partition group in which <paramref name="start"/> runs when it is admitted now.</summary>
    internal int GroupOf(string tenant, StartSpec start)
    {
        var group = SelectGroup?.Invoke(tenant, start) ?? 0;
        // Nothing would ever run a start in a group that the database doesn't have.
        return group == 0 || Find(group) is not null ? group
            : throw new InvalidOperationException($"The host places a start in partition group {group}, which is not one of its groups.");
    }

    /// <summary>How many owners this host runs for <paramref name="group"/>.</summary>
    internal int OwnersOf(int group) => Find(group)?.Owners ?? 0;

    private PartitionGroup? Find(int group) => _groups.FirstOrDefault(known => known.Number == group);

    /// <summary>
    /// Refuses a start that a caller outside the engine asks for, before any work in the database, when its tenant has used up its rate or
    /// when every owner of its partition group is on a host that is behind. That also refuses a caller that repeats a start which was
    /// accepted: it gets its first answer once there is room again.
    /// </summary>
    public void RequireRoomForStart(string tenant, StartSpec start) => RequireRoomForStart(tenant, GroupOf(tenant, start));

    private void RequireRoomForStart(string tenant, int group)
    {
        // A host that only receives requests learns of the owners through this read, so a refusal must not keep it from asking again.
        ScheduleColdRead();
        lock (_sync)
            if (_buckets.TryGetValue((tenant, RootAdmissionKind.Start), out var bucket)) RequireTenantRate(bucket, _ordinaryRate);
        Brake.RequireRoom(group);
    }

    internal Attempt BeginInlineStart(string tenant, int group) => new(this, tenant, RootAdmissionKind.Start, group, reserved: null);

    internal static int? PlaceInlineStart(string name, int[] eligible, RootAdmissionPressure? pressure)
    {
        if (eligible.Length == 0) return null;
        var full = pressure is null ? null : Volatile.Read(ref pressure._full);
        // A full partition can still execute a start that never needs a provider write.
        var healthy = full is { Count: > 0 } ? eligible.Where(partition => !full.Contains(partition)).ToArray() : eligible;
        var placement = healthy.Length > 0 ? healthy : eligible;
        return placement[InstanceRef.Spread(name, placement.Length)];
    }

    // A standalone receiving edge has no node heartbeat. Refresh at most once per interval and continue using
    // the existing sample while the read runs. An idle edge starts no background work.
    private void ScheduleColdRead()
    {
        if (_coldRead is not { } read) return;
        lock (_sync)
        {
            var now = _time.GetTimestamp();
            if (_coldReading || _time.GetElapsedTime(_lastColdRead, now) < Backlog.SampleInterval) return;
            _coldReading = true;
            _lastColdRead = now;
        }
        _ = Task.Run(RefreshAsync);

        async Task RefreshAsync()
        {
            using var stop = new CancellationTokenSource(Backlog.SampleInterval);
            try { await read(stop.Token); }
            catch (Exception) { } // A failed observational read leaves the previous pressure intact.
            finally { lock (_sync) _coldReading = false; }
        }
    }

    public static RootAdmissionKind Operator(string kind) => kind is
        ActorCore.Kinds.Suspend or ActorCore.Kinds.Terminate or ActorCore.Kinds.Delete or ActorCore.Kinds.Discard
            ? RootAdmissionKind.ShedLoad : RootAdmissionKind.Input;

    private Rate Limits(RootAdmissionKind kind) => kind == RootAdmissionKind.ShedLoad ? _operatorRate : _ordinaryRate;

    private void Refill(Bucket bucket, Rate limits, long now)
    {
        bucket.Tokens = Math.Min(limits.Burst, bucket.Tokens + _time.GetElapsedTime(bucket.At, now).TotalSeconds * limits.PerSecond);
        bucket.At = now;
    }

    private void RequireTenantRate(Bucket bucket, Rate limits)
    {
        Refill(bucket, limits, _time.GetTimestamp());
        var available = bucket.Tokens - bucket.Reserved;
        if (available < 1)
            throw new RootAdmissionRefused(ActorCore.RefusalReason.RateLimited, TimeSpan.FromSeconds((1 - available) / limits.PerSecond));
    }

    public sealed class Attempt : IDisposable
    {
        private readonly RootAdmissionPressure owner;
        private readonly string tenant;
        private readonly RootAdmissionKind kind;
        private readonly int group;
        internal Attempt(RootAdmissionPressure owner, string tenant, RootAdmissionKind kind, int group, SemaphoreSlim? reserved) =>
            (this.owner, this.tenant, this.kind, this.group, _slot) = (owner, tenant, kind, group, reserved);
        private SemaphoreSlim? _slot;
        private HashSet<int>? _placement;
        private int? _stored;       // the partition that a start goes to, for the brake
        private Bucket? _reservation;

        public bool IsBusy => _slot is null;

        /// <summary>The partition for the start <paramref name="name"/>: one of its group, and one with room if there is any.</summary>
        internal int Place(string name, int ordinary)
        {
            var full = _placement = Volatile.Read(ref owner._full);
            var range = PartitionGroups.Range(group, ordinary);
            var partition = range.Lo + InstanceRef.Spread(name, range.Count);
            var candidate = partition;
            while (full.Contains(candidate))
            {
                candidate = candidate == range.Hi - 1 ? range.Lo : candidate + 1;
                if (candidate == partition) break;
            }
            return candidate;
        }

        // The attempt remains reserved through the provider transaction. A successful write spends the token at
        // commit. Replays and rollbacks release only the reservation, so refill never credits them twice.
        public void Require(int partition) => Require(partition, null);

        public void Require(IReadOnlyCollection<int> partitions) => Require(null, partitions);

        private void Require(int? partition, IReadOnlyCollection<int>? partitions)
        {
            RequireCapacity();
            lock (owner._sync)
            {
                RequireBacklog(partition, partitions);
                if (kind == RootAdmissionKind.Start && partition is { } placed) owner.Brake.RequireRoomAt(placed);
                ReserveTenantRate();
                if (kind is RootAdmissionKind.Start or RootAdmissionKind.TriggeredStart) _stored = partition;
            }
        }

        /// <summary>Requires that this host, which would run the start in memory, keeps up, and takes the start's place in the tenant's rate.</summary>
        internal void RequireInlineStart()
        {
            owner.Brake.RequireRoomHere(group);
            lock (owner._sync) ReserveTenantRate();
        }

        internal void RequireInlinePromotion(int partition)
        {
            RequireCapacity();
            lock (owner._sync) RequireBacklog(partition, null);
        }

        private void RequireBacklog(int? partition, IReadOnlyCollection<int>? partitions)
        {
            var full = _placement ?? owner._full;
            if (kind != RootAdmissionKind.ShedLoad && (partition is { } one ? full.Contains(one) : partitions!.Any(full.Contains)))
                throw new RootAdmissionRefused(ActorCore.RefusalReason.InboxFull, owner.Backlog.SampleInterval);
        }

        private void ReserveTenantRate()
        {
            // A tenant's starts share one rate, whatever asks for them.
            var key = (tenant, kind == RootAdmissionKind.TriggeredStart ? RootAdmissionKind.Start : kind);
            var limits = owner.Limits(kind);
            if (!owner._buckets.TryGetValue(key, out var bucket))
                owner._buckets.Add(key, bucket = new(limits.Burst, owner._time.GetTimestamp()));
            owner.RequireTenantRate(bucket, limits);
            bucket.Reserved++;
            _reservation = bucket;
        }

        public void RequireCapacity()
        {
            if (IsBusy)
                throw new RootAdmissionRefused(ActorCore.RefusalReason.NodeBusy, TimeSpan.FromSeconds(1));
        }

        public void Committed()
        {
            if (Interlocked.Exchange(ref _reservation, null) is not { } bucket) return;
            lock (owner._sync)
            {
                owner.Refill(bucket, owner.Limits(kind), owner._time.GetTimestamp());
                bucket.Reserved--;
                bucket.Tokens--;
            }
            if (_stored is { } partition) owner.Brake.Accepted(partition);
        }

        public void RolledBack()
        {
            if (Interlocked.Exchange(ref _reservation, null) is not { } bucket) return;
            lock (owner._sync) bucket.Reserved--;
        }

        public void Dispose()
        {
            var slot = Interlocked.Exchange(ref _slot, null);
            RolledBack();
            slot?.Release();
        }
    }
}

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class RootAdmissionRefused(ActorCore.RefusalReason reason, TimeSpan? retryAfter, ActorCore.ActorRef? actor = null)
    : Exception(reason.ToString())
{
    public ActorCore.Admission Admission => new(ActorCore.AdmissionOutcome.Refused, actor, reason, retryAfter);
    public ActorCore.Reply Reply => new(null, null, Error: Message) { Actor = actor, RefusalReason = reason, RetryAfter = retryAfter };
}
