using System.Diagnostics.Metrics;
using Elsa.Actors.Metrics;
using Elsa.Actors.Partitions;
using Microsoft.Extensions.Logging;
using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Durable;

/// <summary>
/// Keeps a host from accepting more starts than it can begin in time. A start that is accepted is stored, and waits there
/// for its owner. More starts for a host that is behind only make everything that already runs there wait longer.
/// <para>
/// The host counts the stored starts that wait for its owners: one more for each that it accepts (<see cref="Accepted"/>),
/// fewer for those that an owner begins (<see cref="Worked"/>), and the store's own count at each heartbeat, which also knows
/// the starts that other hosts accepted (<see cref="Counted"/>). An owner tells of a start when the commit that began it
/// lands, so that the store's next count, which no longer holds that start, is not lowered by it again. It also measures its pace: how many stored starts its
/// owners begin in a second of work. Only work that an owner tells of while starts wait for it counts, because without
/// them it shows how fast starts came, not how fast the owner is. The count and the pace together say how long a new start
/// would wait. The host is behind once that reaches <see cref="On"/>, and has caught up when it is down to
/// <see cref="Off"/>: two levels, so that the brake does not go on and off with every start.
/// </para>
/// <para>
/// An owner that is starved of processor time, or whose store does not answer, may tell nothing for many seconds. So a start
/// has also waited too long when an owner that starts wait for has not been heard of for as long as the upper level. That is
/// also all that makes a host behind before it has a pace: it has none until one of its owners has worked for a second with starts
/// waiting. A quiet host keeps the pace that it measured last. Few waiting starts never put the brake on: an estimate from
/// so few says nothing. Once it is on, only a short wait takes it off.
/// </para>
/// <para>
/// The owners of one host that serve the same partitions are judged together: those of the ordinary partitions, and those of each
/// group (<see cref="PartitionGroups"/>). A caller that is refused by one of them and tries again reaches another. A group that is
/// behind holds back no other starts. When an owner of the ordinary partitions has taken over a group that nobody serves, the
/// starts that wait there count for that owner, because it does work on them. Other hosts learn at each heartbeat how long a start would wait here
/// (<see cref="ToPublish"/>), and this host learns which partitions belong to hosts that are behind (<see cref="Elsewhere"/>).
/// </para>
/// <para>
/// A start is refused in one of three places: on arrival when no partition could take it (<see cref="RequireRoom"/>), once it
/// has its partition (<see cref="RequireRoomAt"/>), or before it runs in this host's memory (<see cref="RequireRoomHere"/>).
/// The caller decides which starts these apply to: only those that somebody outside the engine asks for.
/// </para>
/// </summary>
/// <param name="groups">The partition groups that the metrics and the log give a name.</param>
internal sealed class StartBrake(TimeProvider clock, IReadOnlyList<PartitionGroup>? groups = null)
{
    private sealed class Owner(string node)
    {
        internal string Node => node;
        internal int Group { get; } = PartitionGroups.ServedBy(node);
        internal int Waiting;                               // the stored starts that wait for it
        internal long Heard;                                // when it last told of its work, or when starts began to wait for it, if that is later
        internal double PerSecond;                          // its pace; 0 before it has measured one
        internal TimeSpan Worked;                           // the work that the next measurement of its pace covers,
        internal int Begun;                                 // and the starts that it began in it
        internal IReadOnlySet<int> Partitions = None;       // what the store said it holds, at its last heartbeat
        internal int Published = Unknown;                   // what the store holds for it
    }

    /// <summary>What the store said last about where a start can go.</summary>
    /// <param name="Elsewhere">The partitions of owners on other hosts that are behind.</param>
    /// <param name="Partitions">How many ordinary partitions the store has; 0 before the first heartbeat.</param>
    private sealed record Closed(IReadOnlySet<int> Elsewhere, int Partitions);

    private static readonly IReadOnlySet<int> None = new HashSet<int>();
    private static readonly TimeSpan On = TimeSpan.FromSeconds(5);          // a host is behind once a new start would wait this long,
    private static readonly TimeSpan Off = TimeSpan.FromSeconds(2);         // and has caught up when the wait is down to this
    private static readonly TimeSpan Measured = TimeSpan.FromSeconds(1);    // how much work one measurement of the pace covers
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(int.MaxValue);     // the longest wait that the store can hold
    private const int Fewest = 64;                                          // fewer waiting starts never put the brake on
    private const int Unknown = -1;                                         // the store may hold anything: before the first heartbeat, or after a write whose outcome nobody learned
    private static readonly Lazy<Gauge<long>> Wait = EngineMetrics.CreateGauge("elsa.engine.starts.wait", "ms",
        "How long a new start would wait on this host before it begins.");
    private static readonly Lazy<Gauge<long>> Waiting = EngineMetrics.CreateGauge("elsa.engine.starts.waiting", "{start}",
        "Number of stored starts that wait for this host.");
    private static readonly Lazy<Counter<long>> Refusals = EngineMetrics.CreateCounter("elsa.engine.starts.braked", "{start}",
        "Number of starts refused because they would have waited too long.");

    private readonly object _sync = new();
    private Owner[] _owners = [];
    private readonly int[] _behindMs = new int[PartitionGroups.Most + 1];   // per group, how long a start would wait on this host while it is behind; 0 while it keeps up
    private Closed _closed = new(None, 0);
    private bool[] _full = new bool[PartitionGroups.Most + 1];              // per group, whether every partition has an owner that is behind

    /// <summary>
    /// Called when this host falls behind with a group (true) or has caught up (false), with how long a start would wait. Group 0 is
    /// the ordinary partitions.
    /// </summary>
    internal Action<int, bool, TimeSpan>? Changed { get; set; }

    /// <summary>Tells an operator through <paramref name="logger"/> when this host falls behind and when it has caught up.</summary>
    internal void LogTo(ILogger logger) => Changed = (group, behind, wait) =>
    {
        if (group > 0 && behind)
            logger.LogWarning("A new workflow of class {WorkloadClass} would wait {Wait} on this host before it begins. Until the host has " +
                "caught up, new starts of that class are refused as NodeBusy. Other starts are not held back.", NameOf(group), wait);
        else if (group > 0) logger.LogInformation("This host has caught up with class {WorkloadClass}. It takes new starts of it again.", NameOf(group));
        else if (behind)
            logger.LogWarning("A new workflow would wait {Wait} on this host before it begins. Until the host has caught up, new starts for it " +
                "are refused as NodeBusy. Timers, schedules, events and running workflows are not held back.", wait);
        else logger.LogInformation("This host has caught up. It takes new workflow starts again.");
    };

    /// <summary>The owners on this host that the brake knows.</summary>
    internal IReadOnlyList<string> LocalNodes => [.. Volatile.Read(ref _owners).Select(owner => owner.Node)];

    /// <summary>Whether this host is behind with <paramref name="group"/>. Group 0 is the ordinary partitions.</summary>
    internal bool IsBehind(int group = 0) => Volatile.Read(ref _behindMs[group]) > 0;

    /// <summary>Whether the owner of <paramref name="partition"/> is behind, on this host or another.</summary>
    internal bool IsBehindAt(int partition) =>
        Volatile.Read(ref _closed).Elsewhere.Contains(partition) || Holder(partition) is { } owner && IsBehind(owner.Group);

    /// <summary>Whether every partition of <paramref name="group"/> has an owner that is behind, so that a new start has nowhere to go.</summary>
    internal bool IsBehindEverywhere(int group = 0) => Volatile.Read(ref _full)[group];

    /// <summary>Refuses a start on arrival when no partition of <paramref name="group"/> could take it.</summary>
    internal void RequireRoom(int group = 0)
    {
        if (IsBehindEverywhere(group)) throw Refused("arrival", group);
    }

    /// <summary>
    /// Refuses a start that goes to <paramref name="partition"/> when its owner is behind. It is not moved to another partition: the
    /// hosts that keep up would then get every start.
    /// </summary>
    internal void RequireRoomAt(int partition)
    {
        if (IsBehindAt(partition)) throw Refused("placement", PartitionGroups.Of(partition, Volatile.Read(ref _closed).Partitions));
    }

    /// <summary>Refuses a start that an owner of <paramref name="group"/> on this host would run in memory when those owners are behind.</summary>
    internal void RequireRoomHere(int group = 0)
    {
        if (IsBehind(group)) throw Refused("arrival", group);
    }

    /// <summary>Counts a start that this host stored in <paramref name="partition"/>, if one of its own owners holds that.</summary>
    internal void Accepted(int partition)
    {
        if (Holder(partition) is not { } owner) return;
        lock (_sync) SetWaiting(owner, owner.Waiting + 1);
        Judge(owner.Group);
    }

    /// <summary>
    /// Takes in what the owner <paramref name="node"/> on this host tells of its work, when a commit that began starts lands and
    /// when a pass ends: how long it worked since it last told, and how many stored starts it began in that time.
    /// </summary>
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
            owner.Heard = clock.GetTimestamp();
        }
        Judge(owner.Group);
    }

    /// <summary>
    /// What the store should hold for <paramref name="node"/> now, in milliseconds, or null when it holds that already. The
    /// caller writes the value and confirms it with <see cref="Published"/>. Until then the store may hold anything, so a
    /// write whose outcome nobody learned is made again at the next heartbeat.
    /// </summary>
    internal int? ToPublish(string node)
    {
        var owner = Local(node);
        var wait = Volatile.Read(ref _behindMs[owner.Group]);
        if (wait == Volatile.Read(ref owner.Published)) return null;
        Volatile.Write(ref owner.Published, Unknown);
        return wait;
    }

    /// <summary>Tells that the store holds <paramref name="waitMs"/> for <paramref name="node"/>.</summary>
    internal void Published(string node, int waitMs) => Volatile.Write(ref Local(node).Published, waitMs);

    /// <summary>Takes in what the store counted at the heartbeat of the owner <paramref name="node"/> on this host.</summary>
    /// <param name="node">That owner.</param>
    /// <param name="owned">The partitions that it holds.</param>
    /// <param name="waiting">The stored starts that wait in them, whichever host accepted them.</param>
    internal void Counted(string node, IReadOnlySet<int> owned, int waiting)
    {
        var owner = Local(node);
        lock (_sync)
        {
            Volatile.Write(ref owner.Partitions, owned);
            FindFullGroups();
            SetWaiting(owner, waiting);
            // An owner that holds nothing begins nothing. Its last pace must not count for the host.
            if (owned.Count == 0) (owner.PerSecond, owner.Worked, owner.Begun) = (0, TimeSpan.Zero, 0);
        }
        Judge(owner.Group);
    }

    /// <summary>Takes in what the store knew of the other hosts.</summary>
    /// <param name="behind">The partitions of owners on other hosts that are behind.</param>
    /// <param name="partitions">How many ordinary partitions the store has.</param>
    internal void Elsewhere(IReadOnlySet<int> behind, int partitions)
    {
        lock (_sync)
        {
            Volatile.Write(ref _closed, new(behind, partitions));
            FindFullGroups();
        }
    }

    /// <summary>Under _sync, after a change to which partitions have an owner that is behind.</summary>
    private void FindFullGroups()
    {
        var (elsewhere, partitions) = _closed;
        // What other hosts and this host's owners hold comes from reads at different times, so after a partition changed hands both may name it: it counts once.
        var closed = new HashSet<int>(elsewhere);
        foreach (var owner in _owners)
            if (_behindMs[owner.Group] > 0) closed.UnionWith(owner.Partitions);
        var full = new bool[_full.Length];
        if (partitions > 0)
            for (var group = 0; group < full.Length; group++)
            {
                var range = PartitionGroups.Range(group, partitions);
                full[group] = closed.Count(range.Contains) == range.Count;
            }
        Volatile.Write(ref _full, full);
    }

    /// <summary>The refusal of a start that would wait too long. Its caller may try again in a second.</summary>
    /// <param name="at">Where it was refused, for the metric: on arrival, or once it had a partition.</param>
    /// <param name="group">The group that it was for.</param>
    private RootAdmissionRefused Refused(string at, int group)
    {
        EngineMetrics.Add(Refusals, 1, [new("at", at), .. Of(group)]);
        return new(Contract.RefusalReason.NodeBusy, TimeSpan.FromSeconds(1));
    }

    /// <summary>What tells the metrics of a group apart. Those of the ordinary partitions have no such tag.</summary>
    private KeyValuePair<string, object?>[] Of(int group) => NameOf(group) is { } name ? [new(EngineMetrics.WorkloadClass, name)] : [];

    internal bool NamesGroups => groups is { Count: > 0 };

    /// <summary>The name of <paramref name="group"/>, or null for the ordinary partitions. A host that takes over a group which it doesn't know has only its number.</summary>
    internal string? NameOf(int group) => group == 0 ? null : NameOfGroup(group);

    // Apart, because the search allocates, also when nothing calls it, and a host without groups asks at every start.
    private string NameOfGroup(int group) =>
        groups?.FirstOrDefault(known => known.Number == group)?.Name ?? FormattableString.Invariant($"group-{group}");

    /// <summary>Says again whether the host is behind with <paramref name="group"/>, after a change to what waits for its owners or to their pace.</summary>
    private void Judge(int group)
    {
        var waiting = 0;
        bool was, behind;
        TimeSpan wait;
        lock (_sync)
        {
            var (perSecond, silence) = (0d, TimeSpan.Zero);
            foreach (var owner in _owners)
            {
                if (owner.Group != group) continue;
                waiting += owner.Waiting;
                perSecond += owner.PerSecond;
                if (owner.Waiting > 0 && clock.GetElapsedTime(owner.Heard) is var silent && silent > silence) silence = silent;
            }
            // A start waits for those before it at the host's pace, and at least for as long as an owner has been silent.
            var seconds = Math.Max(perSecond == 0 ? 0 : waiting / perSecond, silence.TotalSeconds);
            wait = seconds < Longest.TotalSeconds ? TimeSpan.FromSeconds(seconds) : Longest;
            was = _behindMs[group] > 0;
            // Few waiting starts are no backlog, however slow the host, so they never put the brake on. Once it is on, only a short wait
            // takes it off: with the number as a second lower level, a slow host would go on and off with every start.
            behind = waiting >= Fewest && wait >= On || was && wait > Off;
            Volatile.Write(ref _behindMs[group], behind ? (int)wait.TotalMilliseconds : 0);
            if (behind != was) FindFullGroups();
        }
        EngineMetrics.Record(Wait, (long)wait.TotalMilliseconds, Of(group));
        EngineMetrics.Record(Waiting, waiting, Of(group));
        if (behind != was) Changed?.Invoke(group, behind, wait);
    }

    /// <summary>Sets how many starts wait for <paramref name="owner"/>. Its silence counts from when the first of them began to wait.</summary>
    private void SetWaiting(Owner owner, int waiting)
    {
        if (owner.Waiting == 0) owner.Heard = clock.GetTimestamp();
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
