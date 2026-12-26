using System.Diagnostics.Metrics;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>A host is behind once a new start would wait <paramref name="On"/> before it begins, and it has caught up when that wait is down to <paramref name="Off"/>.</summary>
internal sealed record StartBrakeOptions(TimeSpan On, TimeSpan Off)
{
    internal static StartBrakeOptions Default { get; } = new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2));
}

/// <summary>
/// Keeps a host from accepting more starts than it can begin in time. A start that is accepted is stored, and waits there
/// for its owner. More starts for a host that is behind only make everything that already runs there wait longer.
/// <para>
/// The host counts the stored starts that wait for its owners: one more for each that it accepts (<see cref="Accepted"/>),
/// fewer for those that an owner begins (<see cref="Worked"/>), and the store's own count at each heartbeat, which also knows
/// the starts that other hosts accepted (<see cref="Refresh(string, IReadOnlySet{int}, int)"/>). It also measures its pace:
/// how many stored starts its owners begin in a second of work. Only work that an owner does while starts wait for it
/// counts, because without them it shows how fast starts came, not how fast the owner is. The count and the pace together
/// say how long a new start would wait. The two levels of <see cref="StartBrakeOptions"/> keep the brake from going on and
/// off with every start.
/// </para>
/// <para>
/// An owner tells of its work when a pass ends, and under a heavy load one pass can take many seconds. So a start has also
/// waited too long when an owner that starts wait for has not ended a pass for as long as the upper level. That is also all
/// that makes a host behind before it has a pace: it has none until one of its owners has worked for a second with starts
/// waiting. A quiet host keeps the pace that it measured last. Few waiting starts never make a host behind: an estimate from
/// so few says nothing.
/// </para>
/// <para>
/// The owners of one host are judged together. They share its processor and its connections, and a caller that is refused
/// by one of them and tries again reaches another. Other hosts learn at each heartbeat how long a start would wait here
/// (<see cref="ToPublish"/>), and this host learns which partitions belong to hosts that are behind.
/// </para>
/// </summary>
internal sealed class StartBrake
{
    private sealed class Owner(string node)
    {
        internal string Node => node;
        internal int Waiting;                               // the stored starts that wait for it
        internal long Heard;                                // when it last ended a pass, or when starts began to wait for it, if that is later
        internal double PerSecond;                          // its pace; 0 before it has measured one
        internal TimeSpan Worked;                           // the work that the next measurement of its pace covers,
        internal int Begun;                                 // and the starts that it began in it
        internal IReadOnlySet<int> Partitions = None;       // what the store said it holds, at its last heartbeat
        internal int Published = -1;                        // what the store holds for it; unknown before the first heartbeat
    }

    private static readonly IReadOnlySet<int> None = new HashSet<int>();
    private static readonly TimeSpan Measured = TimeSpan.FromSeconds(1);    // how much work one measurement of the pace covers
    private const int Fewest = 64;                                          // fewer waiting starts never make a host behind
    private static readonly Gauge<long> Wait = EngineMetrics.Meter.CreateGauge<long>("elsa.engine.starts.wait", "ms",
        "How long a new start would wait on this host before it begins.");
    private static readonly Lazy<Counter<long>> Refusals = EngineMetrics.CreateCounter("elsa.engine.starts.braked", "{start}",
        "Number of starts refused because they would have waited too long.");

    private readonly StartBrakeOptions _options;
    private readonly TimeProvider _time;
    private readonly object _sync = new();
    private Owner[] _owners = [];
    private long _behindMs;         // how long a start would wait on this host while it is behind; 0 while it keeps up
    private IReadOnlySet<int> _elsewhere = None;    // the partitions of owners on other hosts that are behind
    private int _partitions;                        // how many partitions the store has; 0 before the first heartbeat

    internal StartBrake(StartBrakeOptions options, TimeProvider time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Off, TimeSpan.FromMilliseconds(1));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.On, options.Off);
        _options = options;
        _time = time;
    }

    /// <summary>Called when this host falls behind (true) or has caught up (false), with how long a start would wait on it.</summary>
    internal Action<bool, TimeSpan>? Changed { get; set; }

    /// <summary>The owners on this host that the brake knows.</summary>
    internal IReadOnlyList<string> LocalNodes => [.. Volatile.Read(ref _owners).Select(owner => owner.Node)];

    /// <summary>Whether this host is behind.</summary>
    internal bool IsBehind => Volatile.Read(ref _behindMs) > 0;

    /// <summary>Whether the owner of <paramref name="partition"/> is on a host that is behind.</summary>
    internal bool IsBehindAt(int partition) =>
        Volatile.Read(ref _elsewhere).Contains(partition) || IsBehind && Holder(partition) is not null;

    /// <summary>Whether every partition has an owner on a host that is behind, so that a new start has nowhere to go.</summary>
    internal bool IsBehindEverywhere
    {
        get
        {
            var behind = Volatile.Read(ref _elsewhere).Count;
            if (IsBehind)
                foreach (var owner in Volatile.Read(ref _owners)) behind += Volatile.Read(ref owner.Partitions).Count;
            return behind > 0 && behind >= Volatile.Read(ref _partitions);
        }
    }

    /// <summary>Counts a start that this host stored in <paramref name="partition"/>, if one of its own owners holds that.</summary>
    internal void Accepted(int partition)
    {
        if (Holder(partition) is not { } owner) return;
        lock (_sync) SetWaiting(owner, owner.Waiting + 1);
        Judge();
    }

    /// <summary>Takes in a pass of the owner <paramref name="node"/> on this host: how long it worked, and how many stored starts it began.</summary>
    internal void Worked(string node, TimeSpan time, int starts)
    {
        var owner = Local(node);
        lock (_sync)
        {
            if (owner.Waiting > 0)
            {
                owner.Worked += time;
                owner.Begun += starts;
                if (owner.Worked >= Measured)
                {
                    // A faster pace is believed at once, a slower one by half: an owner that warms up, or one that had a slow
                    // second, must not refuse what it can do.
                    var pace = owner.Begun / owner.Worked.TotalSeconds;
                    owner.PerSecond = Math.Max(pace, (owner.PerSecond + pace) / 2);
                    (owner.Worked, owner.Begun) = (TimeSpan.Zero, 0);
                }
            }
            owner.Waiting = Math.Max(0, owner.Waiting - starts);
            owner.Heard = _time.GetTimestamp();
        }
        Judge();
    }

    /// <summary>What the store should hold for <paramref name="node"/> now, in milliseconds, or null when it holds that already.</summary>
    internal int? ToPublish(string node)
    {
        var wait = (int)Math.Min(int.MaxValue, Volatile.Read(ref _behindMs));
        return wait == Volatile.Read(ref Local(node).Published) ? null : wait;
    }

    /// <summary>Tells that the store holds <paramref name="waitMs"/> for <paramref name="node"/>.</summary>
    internal void Published(string node, int waitMs) => Volatile.Write(ref Local(node).Published, waitMs);

    /// <summary>Takes in what the store knew at the heartbeat of the owner <paramref name="node"/> on this host.</summary>
    /// <param name="node">That owner.</param>
    /// <param name="owned">The partitions that it holds.</param>
    /// <param name="waiting">The stored starts that wait in them, whichever host accepted them.</param>
    internal void Refresh(string node, IReadOnlySet<int> owned, int waiting)
    {
        var owner = Local(node);
        Volatile.Write(ref owner.Partitions, owned);
        lock (_sync) SetWaiting(owner, waiting);
        Judge();
    }

    /// <summary>Takes in what the store knew of the other hosts.</summary>
    /// <param name="behindElsewhere">The partitions of owners on other hosts that are behind.</param>
    /// <param name="partitions">How many partitions the store has.</param>
    internal void Refresh(IReadOnlySet<int> behindElsewhere, int partitions)
    {
        Volatile.Write(ref _elsewhere, behindElsewhere);
        Volatile.Write(ref _partitions, partitions);
    }

    /// <summary>The refusal of a start that would wait too long. Its caller may try again in a second.</summary>
    /// <param name="at">Where it was refused, for the metric: on arrival, or once it had a partition.</param>
    internal static RootAdmissionRefused Refuse(string at)
    {
        EngineMetrics.Add(Refusals, 1, new("at", at));
        return new(Elsa.Workflows.Engine.Contracts.RefusalReason.NodeBusy, TimeSpan.FromSeconds(1));
    }

    /// <summary>Says again whether the host is behind, after a change to what waits or to its pace.</summary>
    private void Judge()
    {
        bool was, behind;
        TimeSpan wait;
        lock (_sync)
        {
            var (waiting, perSecond) = (_owners.Sum(owner => owner.Waiting), _owners.Sum(owner => owner.PerSecond));
            var silent = _owners.Where(owner => owner.Waiting > 0).Select(owner => _time.GetElapsedTime(owner.Heard)).DefaultIfEmpty().Max();
            var estimate = perSecond == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(waiting / perSecond);
            wait = waiting < Fewest ? TimeSpan.Zero : silent > estimate ? silent : estimate;
            was = _behindMs > 0;
            behind = wait >= _options.On || was && wait > _options.Off;
            Volatile.Write(ref _behindMs, behind ? (long)wait.TotalMilliseconds : 0);
        }
        Wait.Record((long)wait.TotalMilliseconds);
        if (behind != was) Changed?.Invoke(behind, wait);
    }

    /// <summary>Sets how many starts wait for <paramref name="owner"/>. Its silence counts from when the first of them began to wait.</summary>
    private void SetWaiting(Owner owner, int waiting)
    {
        if (owner.Waiting == 0) owner.Heard = _time.GetTimestamp();
        owner.Waiting = waiting;
    }

    private Owner? Holder(int partition)
    {
        foreach (var owner in Volatile.Read(ref _owners))
            if (Volatile.Read(ref owner.Partitions).Contains(partition)) return owner;
        return null;
    }

    private Owner Local(string node)
    {
        foreach (var owner in Volatile.Read(ref _owners))
            if (owner.Node == node) return owner;
        lock (_sync)
        {
            if (_owners.FirstOrDefault(owner => owner.Node == node) is { } known) return known;
            var added = new Owner(node);
            Volatile.Write(ref _owners, [.. _owners, added]);
            return added;
        }
    }
}
