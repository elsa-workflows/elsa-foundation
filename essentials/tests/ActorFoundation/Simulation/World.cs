using Kernel.Native;

namespace Kernel.Sim;

// Native and NativeFlaws: native workflow instances in the mix (sim/NativeSim.cs), and the model broken on purpose.
// Count is the store's virtual partitions, a fence row and a journal each (0: Partitions); the world places
// and addresses the first Partitions of them. Set: each node runs one worker for its owned set (DurableHost.ForNode);
// otherwise a worker per partition, as on a store without owned sets.
public sealed record Config(int Nodes, int Partitions, Flaw Flaws, int Attempts = 3, int Group = 1, bool Upgrade = false, bool Native = false, NativeFlaw NativeFlaws = NativeFlaw.None, int Count = 0, bool Set = false)
{
    public int Rows => Count > 0 ? Count : Partitions;
}

/// <summary>One thing that happens. Concrete, so that a list of them replays without the random generator.</summary>
public sealed record Act(string Kind, int A = 0, int B = 0, string S = "", Message? M = null, bool Flag = false)
{
    public override string ToString() => Kind switch
    {
        "add" => $"outside adds {M!.Id} ({M.Kind} to {M.Target}{(S == "" ? "" : ", " + S)})",
        "post" => $"actor {A} is handed {M!.Id} in memory (start of {M.Target})",
        "publish" => $"outside publishes event e{B} for key {S}",
        "turn" => $"actor {A} runs a turn of {S}",
        "exec" => $"the database executes call {B} of actor {A}",
        "lose" => $"call {B} of actor {A} never reaches the database ({(Flag ? "deadlock victim" : "connection lost")})",
        "answer" => $"actor {A} gets the answer to call {B}{(Flag ? " as 'connection lost'" : "")}",
        "finish" => $"job {S} completes on actor {A}",
        "tick" => $"{A} ms pass",
        "skew" => $"the wall clock of node {A} jumps {B} ms",
        "crash" => $"node {A} crashes and restarts{(Flag ? "; the old process lives on" : "")}",
        "take" when S != "" => $"actor {A} takes {S}",
        "release" when S != "" => $"actor {A} gives {S} up",
        "release" => $"actor {A} releases its partition",
        "balance" => $"node {A} balances: heartbeat, release the surplus, take up to its share",
        "heartbeat" => $"actor {A}'s process sends its node heartbeat, if its Workers' passes allow",
        "pass" => $"actor {A} runs a pass",
        "pause" => $"node {A} pauses",
        "resume" => $"node {A} resumes",
        "project" when S != "" => $"the projector of {S} on actor {A} runs a round",
        "project" => $"the projector of actor {A} runs a round",
        "sweep" => "the sweep runs",
        "register" => $"an outsider registers start subscription {S} for key {M!.Kind}",
        "catch-up" => $"the registrar of {S} reads the events of its key",
        "request" => $"a request on actor {A} starts {M!.Target} ({S}) and waits for its response",
        "resume-request" => $"a request on node {A} sends {M!.Id} (resume to {M.Target}) with a reply address and waits",
        "disconnect" => $"the caller of request {S} goes away{(Flag ? " and asks for a cancel" : "")}",
        "deliver" => $"the transport delivers reply {B}{(Flag ? " and keeps a copy to deliver again" : "")}",
        "drop" => $"the transport drops reply {B}",
        _ => $"actor {A}: {Kind}",
    };
}

/// <summary>A store call on the wire: the request executes at one moment, its answer arrives at another, or never.</summary>
public sealed class Call(string kind, string text, Func<object?> run, Action<object?> ok, Action<Exception> fail)
{
    public string Kind => kind;
    public string Text { get; private set; } = text;
    public bool Executed, Answered;
    private object? _result;
    private Exception? _error;

    public string Execute(Func<object?, string> describe)
    {
        Executed = true;
        try { _result = run(); }
        catch (Exception e) { _error = e; }
        return Text += " -> " + (_error?.Message ?? describe(_result));
    }

    public void Lose(bool transient)
    {
        Executed = true;
        _error = new StoreException(transient ? Failure.Transient : Failure.Unknown, transient ? "deadlock victim" : "connection lost");
    }

    public void Answer(bool lie)
    {
        Answered = true;
        if (lie) fail(new StoreException(Failure.Unknown, "connection lost"));
        else if (_error is not null) fail(_error);
        else ok(_result);
    }
}

public sealed class Actor(int id, int node, int partition)
{
    public int Id => id;
    public int Node => node;
    /// <summary>The worker's one partition; -1 for a node's one worker in a set world, which owns a set.</summary>
    public int Partition => partition;
    public bool Set => partition < 0;
    public Worker Worker = null!;
    public IKernelStore Wire = null!;      // the worker's store: the shared store behind this actor's wire
    public bool Passing;                    // A whole pass is in flight
    public CancellationTokenSource? PassCancel;     // cancelled when the process dies: no turn after that, and no flush
    public DurableHost? Host;           // a set world's node host (ForNode), whose worker this is
    public SerialHost? Serial;          // a set world: that host as its layer 1 sees it, one operation at a time
    public DurableHost NodeHost = null!;    // Its incarnation's host, which keeps the node's heartbeat
    public GiveUps GiveUps = null!;     // What its runtime gave up, so a partition is adopted only when the runtime did not
    public Projector Projector = null!;
    public Projector[] Projectors = [];     // a set world: a projector per partition of the world, on every node
    public Projector ProjectorOf(int partition) => Set ? Projectors[partition] : Projector;
    public TrialGate Gate = null!;
    public PartitionRuntime Runtime = null!;    // layer 1 of this actor's process: its takes and releases go through it
    public bool Dead, Zombie;
    public int Version;
    public readonly List<Call> Calls = [];
    public readonly Dictionary<string, TaskCompletionSource<object?>> Jobs = new(StringComparer.Ordinal);
    public readonly Dictionary<string, bool> ObservedHistory = new(StringComparer.Ordinal);
    public readonly Dictionary<string, bool> TurnHistoryHint = new(StringComparer.Ordinal);
    /// <summary>The outbound effects this actor's turns sent since its last commit call; they ride on the next one.</summary>
    public readonly List<(string Instance, string Key)> PendingSendings = [];
    /// <summary>Bumped by every take of a partition: a commit call from before it belongs to memory the take discarded there, and gives nothing of that partition back to the pending list.</summary>
    public readonly Dictionary<int, int> TakeGenerations = [];
    public void Took(int partition) => TakeGenerations[partition] = TakeGenerations.GetValueOrDefault(partition) + 1;
}

/// <summary>What a worker sees as its store: the shared in-memory store behind a wire the simulation controls.</summary>
public sealed class Wire(World world, Actor actor) : IKernelStore
{
    public Func<long>? FoundationClock => world.Store.FoundationClock;
    public bool SupportsCommitWindow => world.Store.SupportsCommitWindow;
    public bool SupportsJobTrialClear => world.Store.SupportsJobTrialClear;
    public bool CreationIdentityAvailable => world.Store.CreationIdentityAvailable;
    public bool PhysicalRetirementAvailable => world.Store.PhysicalRetirementAvailable;
    public bool CommitClockAvailable => world.Store.CommitClockAvailable;
    public bool OwnedSetsAvailable => world.Store.OwnedSetsAvailable;     // the set operations go through this wire's own calls
    public ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default) => world.Store.PartitionCountAsync(cancellationToken);
    private ValueTask<T> Send<T>(string kind, string text, Func<ValueTask<T>> op)
    {
        // A dead or dying process sends nothing more: work queued behind its last pass (a give-up waiting for the host's
        // turn) stops here. A call it sent before it died may still land.
        if (Gone) return new ValueTask<T>(new TaskCompletionSource<T>().Task);
        if (world.Auto)
        {
            try
            {
                var done = op();
                world.Log?.Invoke($"        actor {actor.Id}: {text} -> {(done.IsCompletedSuccessfully ? Wire.Describe(done.Result) : "failed")}");
                return done;
            }
            catch (Exception e)
            {
                world.Log?.Invoke($"        actor {actor.Id}: {text} -> {e.Message}");
                return ValueTask.FromException<T>(e);
            }
        }
        var answer = new TaskCompletionSource<T>();     // continuations run inline when the simulation delivers the answer
        actor.Calls.Add(new Call(kind, text, () => op().Result, r => answer.SetResult((T)r!), answer.SetException));
        return new ValueTask<T>(answer.Task);
    }

    public ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        // A take starts the partition from its rows: whatever this worker had in memory for it, sendings included, is gone.
        actor.PendingSendings.RemoveAll(s => new InstanceRef(s.Instance).Partition == partition);
        actor.Took(partition);
        return Send("take", $"take p{partition}", () => world.Take(partition, node, lease));
    }

    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        actor.PendingSendings.RemoveAll(s => new InstanceRef(s.Instance).Partition == partition);
        actor.Took(partition);
        return Send("take", $"retake p{partition} e{epoch}", () => world.Store.RetakeAsync(partition, node, epoch, lease));
    }

    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, bool countDeaths, CancellationToken cancellationToken = default)
    {
        if (!countDeaths) return RetakeAsync(partition, node, epoch, lease, cancellationToken);
        actor.PendingSendings.RemoveAll(s => new InstanceRef(s.Instance).Partition == partition);
        actor.Took(partition);
        return Send("take", $"retake p{partition} e{epoch}, counting deaths", () => world.RetakeCounting(partition, node, epoch, lease));
    }

    public ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken cancellationToken = default) =>
        Send("beat", $"heartbeat of {node}", () => world.Store.NodeHeartbeatAsync(node, lease, window));

    // CR-1: a dead or dying process sends no release either, as Send stops its other calls. A release stays immediate, as before.
    public ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default) =>
        Gone ? Never : Immediate($"release p{partition} e{epoch}", world.Store.ReleaseAsync(partition, epoch));
    public ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default) =>
        Gone ? Never : Immediate($"release {string.Join(" ", owned.Select(f => $"p{f.Partition} e{f.Epoch}"))}", world.Store.ReleaseAsync(owned));
    private bool Gone => actor.Dead || world.IsDying(actor);
    private static ValueTask Never => new(new TaskCompletionSource().Task);
    public ValueTask<Cluster> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default) =>
        Immediate($"membership heartbeat of {node}", world.Store.HeartbeatAsync(node, window));

    // A call the simulation answers at once, with no moment between its request and its answer for a fault to fall in.
    // It is logged like the others, so that a run's digest and a replay's trace have every call.
    private ValueTask<T> Immediate<T>(string text, ValueTask<T> done)
    {
        world.Log?.Invoke($"        actor {actor.Id}: {text} -> {(done.IsCompletedSuccessfully ? Describe(done.Result) : "failed")}");
        return done;
    }

    private ValueTask Immediate(string text, ValueTask done)
    {
        world.Log?.Invoke($"        actor {actor.Id}: {text}{(done.IsCompletedSuccessfully ? "" : " -> failed")}");
        return done;
    }

    public async ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default)
    {
        // The outbound effects of the turns this batch writes ride on it (a turn kept in memory folds into
        // the commit that writes its instance later; an instance that ends without a write never lands here). The store
        // records them the moment the commit lands (Commit below), whatever becomes of the answer: their turns are committed
        // truth, and a key that leaves in two such turns is two activations, not a redelivery. A refused fence resets the
        // worker, and the take that follows drops everything pending with it (the take is the one place that discards this
        // memory: a refusal's answer may be stale, from a call that outlived a take, and must touch nothing). A failed call
        // leaves the sendings pending for the retried batch, unless the store already landed them (an answer lost on the wire
        // after the commit executed) or a take has happened since (the worker ignores a completion from before its take).
        var written = batch.Turns.Select(t => t.Instance).ToHashSet(StringComparer.Ordinal);
        var sendings = actor.PendingSendings.Where(s => written.Contains(s.Instance)).ToArray();
        actor.PendingSendings.RemoveAll(s => written.Contains(s.Instance));
        int Partition((string Instance, string Key) s) => new InstanceRef(s.Instance).Partition;
        var generations = sendings.Select(Partition).Distinct().ToDictionary(p => p, p => actor.TakeGenerations.GetValueOrDefault(p));
        var recorded = new System.Runtime.CompilerServices.StrongBox<bool>(false);
        Committed committed;
        try
        {
            committed = await Send("commit", $"commit {string.Join(" ", batch.Fenced.Select(f => $"p{f.Partition} e{f.Epoch} @{f.Position}"))} [{string.Join(", ", batch.Turns.Select(Describe))}]"
                + (batch.Seen.Count > 0 ? $" seen [{string.Join(", ", batch.Seen)}]" : "") + (batch.Trial.Count > 0 ? $" on trial [{string.Join(", ", batch.Trial)}]" : ""),
                () => Commit(batch, sendings, recorded));
        }
        catch
        {
            if (!recorded.Value) actor.PendingSendings.AddRange(sendings.Where(s => generations[Partition(s)] == actor.TakeGenerations.GetValueOrDefault(Partition(s))));
            throw;
        }
        return committed;
    }

    private ValueTask<Committed> Commit(CommitBatch batch, (string Instance, string Key)[] sendings, System.Runtime.CompilerServices.StrongBox<bool> recorded)
    {
        var current = batch.Fenced.Count(f => world.Store.Partitions[f.Partition] is var row && row.Epoch == f.Epoch && row.Position == f.Position);
        var fenced = current == batch.Fenced.Count;
        if (batch.Fenced.Count > 1)
            World.Count(fenced ? "commit over several partitions, fenced" : current > 0 ? "commit over several partitions, part of its fences stale" : "commit over several partitions, every fence stale");
        var before = batch.Fenced.Select(f => world.Store.Partitions[f.Partition].Position).ToList();
        var landed = world.Store.CommitAsync(batch);
        // W1 (the decisive witness in the random sim): a flush with one stale fence of its set does not land. This
        // checks the landed flag and the fenced partitions' positions only. The store conformance case "the K1 witness" is
        // the full witness: rows, journal rows, positions, marks, the retake, the read-back and the continuation.
        if (!fenced && current > 0 && (landed.Result.Landed || batch.Fenced.Where((f, i) => world.Store.Partitions[f.Partition].Position != before[i]).Any()))
            world.Faults.Add($"W1 a flush over {string.Join(", ", batch.Fenced.Select(f => $"p{f.Partition} e{f.Epoch}"))} landed in part, with {batch.Fenced.Count - current} of its fences stale");
        if (landed.Result.Landed && fenced) world.ChildIssued(batch);
        if (landed.Result.Landed)
        {
            world.Landed(sendings);     // the store's truth, before the answer can be lost on the wire
            recorded.Value = true;
            if (fenced)
            {
                world.ObserveAmbientCommit(batch);
                world.ReadLifecycleChanges();
            }
            if (batch.Trial.Count > 0) World.Count("put on trial", batch.Trial.Count);
        }
        return landed;
    }

    public ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        Send("poll", $"poll p{partition} e{epoch}", () => world.Store.PollAsync(partition, epoch, horizon, limit));
    public ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        Send("poll", $"poll {string.Join(" ", owned.Select(f => $"p{f.Partition} e{f.Epoch}"))}", () => world.Store.PollAsync(owned, horizon, limit));

    public ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default) =>
        Send("load", $"load [{string.Join(", ", ids)}]", () => world.Store.LoadAsync(ids));
    public bool HasActorAliases => ((IKernelStore)world.Store).HasActorAliases;
    public ValueTask<IReadOnlyList<ActorLookup>> LoadActorsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default) =>
        Send("load", $"load [{string.Join(", ", ids)}]", () => ((IKernelStore)world.Store).LoadActorsAsync(ids));

    public ValueTask<IReadOnlyList<EventRow>> FindEventsAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default) =>
        Send("events", $"events for [{string.Join(", ", keys)}]", () => world.Store.FindEventsAsync(keys));

    public ValueTask<IReadOnlyList<EventRoute>> PublishedMatchesAsync(EventRow published, CancellationToken cancellationToken = default) =>
        Immediate($"matches of event {published.Id} for key {published.Key}", world.Store.PublishedMatchesAsync(published));
    public ValueTask<IReadOnlyList<EventRoute>> KeptMatchesAsync(IReadOnlyList<SubscriptionRow> waits, CancellationToken cancellationToken = default) =>
        Send("events", $"events for {waits.Count} waits", () => world.Store.KeptMatchesAsync(waits));

    public ValueTask<bool> AddAsync(Message message, CancellationToken cancellationToken = default) =>
        Immediate($"add {message.Id} ({message.Kind} to {message.Target})", world.Store.AddAsync(message));
    public ValueTask<EventAcceptance> AddEventAsync(EventDelivery delivery, CancellationToken cancellationToken = default) =>
        Immediate($"add event delivery {delivery.Message.Id} to {delivery.Message.Target}", world.Store.AddEventAsync(delivery));
    public ValueTask PublishAsync(EventRow @event, CancellationToken cancellationToken = default) =>
        Immediate($"publish event {@event.Id} for key {@event.Key}", world.Store.PublishAsync(@event));
    public ValueTask<IReadOnlyList<SubscriptionRow>> FindSubscriptionsAsync(string key, CancellationToken cancellationToken = default) =>
        Immediate($"subscriptions for key {key}", world.Store.FindSubscriptionsAsync(key));
    public ValueTask SubscribeAsync(SubscriptionRow subscription, CancellationToken cancellationToken = default) =>
        Immediate($"subscribe {Describe(subscription)}", world.Store.SubscribeAsync(subscription));
    public ValueTask<IReadOnlyList<JournalRow>> ReadJournalAsync(int partition, long after, int take, CancellationToken cancellationToken = default) =>
        Send("journal", $"journal p{partition} after {after}", () => world.Store.ReadJournalAsync(partition, after, take));
    public ValueTask<IReadOnlyList<JournalRow>> ReadJournalOfAsync(int partition, string instance, long after, CancellationToken cancellationToken = default) =>
        Send("journal", $"journal of {instance} after {after}", () => world.Store.ReadJournalOfAsync(partition, instance, after, cancellationToken));
    public ValueTask<Projection> ProjectedAsync(int partition, CancellationToken cancellationToken = default) =>
        Send("projected", $"projection p{partition}", () => world.Store.ProjectedAsync(partition));
    public ValueTask<bool> ProjectAsync(int partition, long from, long to, IReadOnlyList<JournalRow> rows, CancellationToken cancellationToken = default) =>
        Send("project", $"project p{partition} from {from} to {to}", () => world.Store.ProjectAsync(partition, from, to, rows));
    public ValueTask<int> SweepAsync(CancellationToken cancellationToken = default) => Immediate("sweep", world.Store.SweepAsync());
    public ValueTask<IReadOnlyList<ViewRow>> ReadViewsAsync(IReadOnlyCollection<string> instances, CancellationToken cancellationToken = default) =>
        Immediate($"views of [{string.Join(", ", instances)}]", world.Store.ReadViewsAsync(instances));

    private static string Describe(TurnCommit turn) =>
        (turn.Row is { } row ? $"{row.Id} r{row.Revision} {row.Status}" : turn.Instance == "" ? "tickets" : $"{turn.Instance} (no row)")
        + string.Concat(turn.Consumed.Concat(turn.Done).Select(id => " -" + id)) + (turn.Sent.Count > 0 ? $" +{string.Join(" +", turn.Sent.Select(m => m.Id))}" : "");

    public static string Describe(object? result) => result switch
    {
        null => "refused",
        Lease lease => $"epoch {lease.Epoch}, position {lease.Position}",
        Committed committed => committed.Landed ? "landed" : "the fence matched nothing",
        Polled polled => $"[{string.Join(", ", polled.Messages.Select(m => m.Message.Id))}]",
        IReadOnlyList<InstanceRow> rows => $"[{string.Join(", ", rows.Select(r => $"{r.Id} r{r.Revision}"))}]",
        IReadOnlyList<EventRow> events => $"[{string.Join(", ", events.Select(e => e.Id))}]",
        IReadOnlyList<JournalRow> rows => $"[{string.Join(", ", rows.Select(j => j.Position))}]",
        IReadOnlyList<ActorLookup> lookups => $"[{string.Join(", ", lookups.Select(l => $"{l.Requested} = {(l.Row is { } row ? $"{l.Canonical} r{row.Revision}" : "none")}"))}]",
        IReadOnlyList<EventRoute> routes => $"[{string.Join(", ", routes.Select(r => $"{r.Event.Id} to {Describe(r.Wait)}"))}]",
        IReadOnlyList<SubscriptionRow> waits => $"[{string.Join(", ", waits.Select(Describe))}]",
        IReadOnlyList<ViewRow> views => $"[{string.Join(", ", views)}]",
        NodeBeat beat => $"owns [{string.Join(", ", beat.Owned.Select(o => $"p{o.Partition} e{o.Epoch}"))}], {Describe(beat.Cluster)}",
        Cluster cluster => $"{cluster.Nodes} nodes, rank {cluster.Rank}, free [{Ranges(cluster.Free)}]",
        EventAcceptance accepted => $"{(accepted.Added ? "added" : "not added")} to {accepted.Target}",
        _ => result.ToString()!,
    };

    private static string Describe(SubscriptionRow wait) => $"wait {wait.Wait} of {wait.Instance} for key {wait.Key}";

    // Most of a store's virtual partitions are free in every answer: "4-1023" instead of a thousand numbers.
    private static string Ranges(IReadOnlyList<int> ascending)
    {
        var ranges = new List<string>();
        for (var start = 0; start < ascending.Count;)
        {
            var end = start;
            while (end + 1 < ascending.Count && ascending[end + 1] == ascending[end] + 1) end++;
            ranges.Add(end == start ? $"{ascending[start]}" : $"{ascending[start]}-{ascending[end]}");
            start = end + 1;
        }
        return string.Join(", ", ranges);
    }
}

/// <summary>Several nodes against one store, a clock, and an oracle of what was sent.</summary>
public sealed partial class World
{
    public readonly Config Config;
    public readonly InMemoryStore Store;
    public readonly List<Actor> Actors = [];
    public readonly int[,] Current;
    public readonly long[] Skew;
    public readonly int[] Incarnation;
    public readonly int[] Versions;     // the counter model's version on each node: a rolling upgrade moves it from 1 to 2 at a restart
    public readonly PartitionRuntime[] Runtimes;    // layer 1, one per process: the built-in runtime the simulation drives
    public readonly Dictionary<string, Requests> Processes = new(StringComparer.Ordinal);   // by process name: the requests open there
    public readonly List<(string Process, Request Request, string Instance)> Asked = [];
    private readonly Dictionary<Request, long> _requestedCreations = [];
    private sealed record Emission(Request Recipient, long Revision, ReplyRelease Release);
    private System.Runtime.CompilerServices.ConditionalWeakTable<Reply, Emission>? _emissions;
    private sealed record CallerCheckpoint(Message Input, Task<InMemoryStore.DeletedCheckpoint> Deletion);
    private Dictionary<Request, CallerCheckpoint>? _callerCheckpoints;

    private void ObserveEmission(string node, Reply reply, long revision, ReplyRelease release)
    {
        if (reply.Channel != Request.Response || reply.Item is not string) return;
        var caller = Asked.FindLast(c => c.Process == node && c.Request.Registration == reply.Request);
        if (caller.Request is null) return;
        var generation = _requestedCreations.GetValueOrDefault(caller.Request);
        var split = reply.Key.LastIndexOf('#');
        if (split < 0 || reply.Key[..split] != CreationProtocol.Origin(caller.Instance, generation)) return;
        if (release == ReplyRelease.WriteFree) return;
        if (release == ReplyRelease.EphemeralWriteFree && (generation != 0 || Store.Instances.ContainsKey(caller.Instance))) return;
        // Reference identity follows this carrier through local delivery, a delayed hop and replay.
        // A value-equal injection, even for a future genuine send, has no such issuance.
        (_emissions ??= new()).Add(reply, new(caller.Request, revision, release));
    }

    private bool AdmitCaller(string process, Request caller, Func<bool> admit)
    {
        try { if (admit()) return true; }
        catch { Processes[process].Disconnect(caller); throw; }
        Processes[process].Disconnect(caller);
        return false;
    }

    private Message AddDistinct(Message stimulus)
    {
        for (long suffix = 0; ; suffix = checked(suffix + 1))
        {
            var proposed = suffix == 0 ? stimulus : stimulus with { Id = stimulus.Id + "." + suffix };
            if (Store.AddAsync(proposed).Result) return proposed;
        }
    }

    private (string Process, Request Request, string Instance)? OpenCaller(string name)
    {
        (string Process, Request Request, string Instance)? byName = null;
        var ambiguous = false;
        foreach (var caller in Asked)
        {
            if (caller.Request.Done || !Running(caller.Process) || !Processes[caller.Process].IsOpen(caller.Request)) continue;
            if (caller.Request.Registration == name) return caller;
            if (caller.Request.Id != name) continue;
            ambiguous |= byName is not null;
            byName = caller;
        }
        return ambiguous ? null : byName;
    }

    /// <summary>
    /// A request's deadline, which its reply address carries (decision 6): the route's timeout, 30 s; one request in four
    /// has 250 ms, shorter than the models' 300 ms timers, so callers expire while their instances go on.
    /// </summary>
    private long Deadline(string request) => Time + (long.Parse(request[1..]) % 4 == 0 ? 250 : 30_000);
    public readonly List<(string Node, Reply Reply)> Deliveries = [];                   // on the transport between nodes
    public readonly List<SubscriptionRow> CatchingUp = [];                              // start subscriptions inserted, their read still owed
    private readonly TrialGate[] _gates;
    public readonly bool[] Paused;
    public readonly List<string> Faults = [];
    private readonly List<Task> _watched = [];
    public long Time = 1_000_000;
    public bool Auto, Deployed;
    private readonly List<Actor> _dying = [];
    private CancellationTokenSource? _pass;     // the settling pass under way: a process that dies stops it at a turn boundary

    public int? Dying
    {
        get => _dying.Count == 0 ? null : _dying[0].Node;
        set { if (value is { } node) MarkDying(Of(node, 0)); else _dying.Clear(); }
    }

    /// <summary>The actor's process is dying: killed by its own turn or job, and not yet replaced.</summary>
    public bool IsDying(Actor actor) => _dying.Exists(prior => prior.Runtime == actor.Runtime);

    private void MarkDying(Actor actor)
    {
        if (actor.Dead || _dying.Exists(prior => prior.Runtime == actor.Runtime)) return;
        _dying.Add(actor);
        _pass?.Cancel();
        foreach (var sibling in Actors.Where(a => a.Runtime == actor.Runtime)) sibling.PassCancel?.Cancel();     // a whole pass of the process stops too
    }

    private void FinishDeaths()
    {
        foreach (var actor in _dying)
        {
            if (actor.Dead) continue;
            if (Runtimes[actor.Node] == actor.Runtime) Crash(actor.Node, zombie: false);
            else foreach (var sibling in Actors.Where(a => a.Runtime == actor.Runtime)) sibling.Dead = true;
        }
        _dying.Clear();
    }
    public Action<string>? Log;

    private readonly Func<int, IExecutionModel>? _extraModel;
    public World(Config config, Func<int, IExecutionModel>? extraModel = null)
    {
        _extraModel = extraModel;
        Config = config;
        if (config.Partitions > config.Rows) throw new ArgumentOutOfRangeException(nameof(config), "A world places at most the store's partitions.");
        Native = new NativeOracle(config.Partitions);
        Store = new InMemoryStore(config.Rows, () => Time, config.Flaws) { ObserveLifecycles = true, Refuses = row => row.State.Contains(Fragile.Sour) };
        Store.Lifecycle!.AppliedCancellation = (state, consumed) => state is HttpState { AppliedCancellations: { } applied }
            ? applied.Find(cancel => _httpCancelInputs?.TryGetValue(cancel, out _) == true && consumed.Any(d => ReferenceEquals(d.Message, cancel))) : null;
        Current = new int[config.Nodes, config.Partitions];
        Skew = new long[config.Nodes];
        Paused = new bool[config.Nodes];
        Incarnation = new int[config.Nodes];
        Versions = Enumerable.Range(0, config.Nodes).Select(node => config.Upgrade && node % 2 == 0 ? 1 : 2).ToArray();     // a deploy in progress
        Runtimes = new PartitionRuntime[config.Nodes];
        _gates = Enumerable.Range(0, config.Nodes).Select(_ => new TrialGate()).ToArray();
        for (var node = 0; node < config.Nodes; node++)
        {
            if (config.Set) Spawn(node, -1);
            else
                for (var partition = 0; partition < config.Partitions; partition++)
                    Spawn(node, partition);
            Balance(node);
        }
    }

    // One balancer per process: the workers of the node's current incarnation. Its heartbeat window spans two rounds of the settling loop.
    private void Balance(int node)
    {
        var first = Of(node, 0);
        Processes[first.Worker.Node] = new Requests($"node{node}.{Incarnation[node]}", Config.Flaws);
        IMembership membership = Config.Rows > Config.Partitions ? new Placed(Store, Config.Partitions) : Store;
        var runtime = Runtimes[node] = new PartitionRuntime(first.Worker.Node, membership, Config.Partitions, TimeSpan.FromSeconds(25), flaws: Config.Flaws);
        // The host keeps the node's heartbeat and pass gate over the Workers of this incarnation, on its first actor's
        // wire. CR-2: one per incarnation, so a zombie that lives on keeps renewing its own record.
        var durable = first.Set ? first.Host! : new DurableHost(Enumerable.Range(0, Config.Partitions).Select(p => Of(node, p).Worker));
        IScopeHost inner = first.Set ? first.Serial = new SerialHost(durable) : durable;
        var host = new GiveUps(inner);
        runtime.StartAsync(host).AsTask().Wait();
        for (var partition = 0; partition < Config.Partitions; partition++)
            (Of(node, partition).Runtime, Of(node, partition).GiveUps, Of(node, partition).NodeHost) = (runtime, host, durable);
    }

    /// <summary>The runtimes of the processes still running, one per incarnation, zombies included; each sends its node's heartbeat.</summary>
    public IEnumerable<PartitionRuntime> LiveRuntimes => Actors.Where(a => !a.Dead).Select(a => a.Runtime).Distinct();

    /// <summary>A process is alive while any of its workers is.</summary>
    public bool Running(string process) => Actors.Exists(a => !a.Dead && a.Worker.Node == process);

    /// <summary>The runtime's transport: a call inside one process; between nodes it may drop, delay or repeat.</summary>
    private sealed class Transport(World world, string self) : IReplyTransport
    {
        public void Send(string node, Reply reply)
        {
            world.Log?.Invoke($"        {self} replies to {node}: {reply}");
            world.ObserveHostEnd(node, reply);
            if (node == self) world.DeliverTo(world.Processes[node], reply);
            else world.Deliveries.Add((node, reply));
        }
    }

    public Actor Of(int node, int partition) => Actors[Current[node, partition]];

    /// <summary>A partition of an actor's: its one, or in a set world one it holds (any of the world's when it holds none).</summary>
    public int Place(Actor actor, Random r)
    {
        if (!actor.Set) return actor.Partition;
        var held = actor.Worker.Fences;
        return held.Count > 0 ? held[r.Next(held.Count)].Partition : r.Next(Config.Partitions);
    }
    public IEnumerable<Actor> Alive => Actors.Where(a => !a.Dead);
    private Actor? Live(int id) => id >= 0 && id < Actors.Count && Actors[id] is { Dead: false } actor && !Paused[actor.Node] ? actor : null;

    // A worker of one partition, or (partition -1, a set world) the node's one worker, through the node's host.
    private void Spawn(int node, int partition)
    {
        var actor = new Actor(Actors.Count, node, partition);
        var wire = new Wire(this, actor);
        actor.Wire = wire;
        actor.Version = Versions[node];
        // A projector runs on every node, whoever owns the partition.
        if (actor.Set) actor.Projectors = [.. Enumerable.Range(0, Config.Partitions).Select(p => new Projector(wire, p, take: 5, Config.Flaws))];
        else actor.Projector = new Projector(wire, partition, take: 5, Config.Flaws);
        IExecutionModel[] models =
        [
            new Counter(Versions[node]), new Parent(Config.Flaws.HasFlag(Flaw.CancelKnownChildren)), new Child(), new Waiter(), new Sequence(), new Correlation(Config.Flaws.HasFlag(Flaw.CorrelationForgets)), new CWaiter(Config.Partitions),
            new Runner((job, cancel) => Work(actor, job, cancel)), new Fragile(() => MarkDying(actor)), new Http(actor.Id, (job, cancel) => Work(actor, job, cancel)) { ObserveAmbient = (turn, state) => ObserveHttpTurn(actor, turn, state) },
            new Tree((job, cancel) => Work(actor, job, cancel)), new OnEvent(), NativeModelFor(actor),
            .. _extraModel is null ? Array.Empty<IExecutionModel>() : new[] { _extraModel(node) },
        ];
        // A node's name is unique per process start: a restarted process is not its predecessor (finding F9).
        var name = Config.Flaws.HasFlag(Flaw.StableNodeName) ? "node" + node : $"node{node}.{Incarnation[node]}";
        var options = new WorkerOptions
        {
            Lease = TimeSpan.FromSeconds(10), Horizon = TimeSpan.FromSeconds(2), PollLimit = 3, MaxBatch = 4, MaxAttempts = Config.Attempts, TrialGroup = Config.Group, Gate = _gates[node],
            Monotonic = () => Time + node * 7919,       // every node counts at the database's rate from its own zero
            WallClock = () => Time + Skew[node],
            Flaws = Config.Flaws, Partitions = Config.Partitions, MaxInstances = 2,
            Transport = new Transport(this, Config.Flaws.HasFlag(Flaw.StableNodeName) ? "node" + node : $"node{node}.{Incarnation[node]}"),
            OnEmittedReply = ObserveEmission,
            OnPreparedCheckpoint = PrepareCheckpoint,
            OnCreationRefused = ObserveCreationRefusal,
            Lifecycle = Store.Lifecycle,
            OnKeptInMemory = (instance, revision) => Oracle.InMemory[instance] = revision,
            OnLeftMemory = (instance, status) => { if (status is InstanceStatus.Running or null) Faults.Add($"I9 {instance} left memory without a row while it was {status?.ToString() ?? "missing"}"); },
            OnObservedDelivery = row => actor.ObservedHistory[row.Message.Id] = row.Seen > 0 || row.Trial > 0,
            OnTurn = (instance, inbox, _) =>
            {
                actor.TurnHistoryHint[instance.Id] = inbox.Any(m => actor.ObservedHistory.GetValueOrDefault(m.Id));
                Log?.Invoke($"        actor {actor.Id} turns {instance} with [{string.Join(", ", inbox.Select(m => m.Kind + " " + m.Id))}]");
                Alone(actor, instance.Id, "a turn of " + instance);
                // I16: while its committed row says suspended, the current owner gives an instance nothing.
                if (actor.Worker.EpochOf(instance.Partition) == Store.Partitions[instance.Partition].Epoch && Store.Instances.GetValueOrDefault(instance.Id) is { Suspended: true })
                    Faults.Add($"I16 actor {actor.Id} ran a turn of {instance} while it was suspended: [{string.Join(", ", inbox.Select(m => m.Id))}]");
                foreach (var message in inbox)
                    if (message.Due > Time) Faults.Add($"I5 {message.Id} was delivered to {instance} {message.Due - Time} ms before it was due");
            },
        };
        if (actor.Set)
        {
            actor.Host = DurableHost.ForNode(name, wire, new WorkflowInstance(models), Config.Partitions, options, placesPart: Config.Rows > Config.Partitions);
            actor.Worker = actor.Host.NodeWorker ?? throw new InvalidOperationException("A set world needs a store with owned sets.");
        }
        else actor.Worker = new Worker(name, partition, wire, new WorkflowInstance(models), options);
        Actors.Add(actor);
        for (var p = 0; p < Config.Partitions; p++)
            if (actor.Set || p == partition) Current[node, p] = actor.Id;
    }

    /// <summary>
    /// C2 (K1 slice 2b's rule): a child's address names the (partition, epoch) its parent's commit is fenced at: the parent's
    /// own partition, at the epoch the batch fences it. Only that take's issuer ever publishes ids under it, so two owners
    /// can never mint one id.
    /// </summary>
    public void ChildIssued(CommitBatch batch)
    {
        var fences = batch.Fenced.ToDictionary(f => f.Partition, f => f.Epoch);
        foreach (var turn in batch.Turns)
            foreach (var sent in turn.Sent)
            {
                var at = sent.Target.Id.IndexOf("/child/", StringComparison.Ordinal);
                if (sent.Kind != Kinds.Start || sent.Sender != turn.Instance || !sent.Target.ChildAddress || at < 0) continue;
                var issued = sent.Target.Id[(at + 7)..].Split('.');
                var (partition, epoch) = (batch.PartitionOf(turn), fences.GetValueOrDefault(batch.PartitionOf(turn)));
                if (issued.Length != 3 || issued[0] != partition.ToString(System.Globalization.CultureInfo.InvariantCulture) || issued[1] != epoch.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    Faults.Add($"C2 {turn.Instance} started child {sent.Target}, and its commit is fenced at partition {partition}, epoch {epoch}");
            }
    }

    /// <summary>
    /// A pass, then the runtime's node pass, as the built-in runtime's pass loop runs it after its scopes' passes: the
    /// passes no active scope gives, and the adoption of what the Workers took back by themselves (a pending retake).
    /// </summary>
    public async Task Adopting(Actor actor, Task pass)
    {
        await pass;
        if (!actor.Dead) await actor.Runtime.NodePassAsync();
    }

    // A set world's pass runs under its host's turn, queued as the host's own passes, gains and losses are: a contended
    // turn would resume off the simulation's thread.
    private static async Task Pass(Actor actor)
    {
        using var cancel = actor.PassCancel = new CancellationTokenSource();
        try { await (actor.Serial is { } host ? host.RunNodeAsync(cancel.Token) : actor.Worker.RunAsync(cancel.Token).AsTask()); }
        finally { (actor.Passing, actor.PassCancel) = (false, null); }
    }

    /// <summary>
    /// The retake of a partition the guard stood down (pending), watched as a take is: it counts a death for the rows on
    /// trial at the epoch it was held, as a take from an expired owner does.
    /// </summary>
    public ValueTask<Lease?> RetakeCounting(int partition, string node, long epoch, TimeSpan lease)
    {
        var taken = Store.RetakeAsync(partition, node, epoch, lease, countDeaths: true);
        if (taken.Result is not null) Count("pending retaken");
        foreach (var row in Store.Messages.Values)
        {
            var onTrial = taken.Result is not null && !row.Done && row.Trial == epoch && row.Message.Target.Partition == partition;
            if (onTrial) Count("attempts charged");
            var expected = _attempts.GetValueOrDefault(row.Message.Id) + (onTrial ? 1 : 0);
            if (row.Attempts != expected) Faults.Add($"I14 the counting retake of partition {partition} by {node} left {row.Message.Id} at {row.Attempts} attempts; it should be {expected}");
            _attempts[row.Message.Id] = row.Attempts;
        }
        return taken;
    }

    /// <summary>The take, watched: taking from another owner means that owner was lost, the only thing that may raise attempts.</summary>
    public ValueTask<Lease?> Take(int partition, string node, TimeSpan lease)
    {
        var (owner, epoch) = (Store.Partitions[partition].Owner, Store.Partitions[partition].Epoch);
        var taken = Store.TakeAsync(partition, node, lease);
        var lost = taken.Result is not null && owner is not null && owner != node;
        if (lost) Count("owners lost");
        foreach (var row in Store.Messages.Values)
        {
            // I14, the counting half: one more attempt for exactly the rows that were on trial under the owner that was lost.
            var onTrial = lost && !row.Done && row.Trial == epoch && row.Message.Target.Partition == partition;
            if (onTrial) Count("attempts charged");
            var expected = _attempts.GetValueOrDefault(row.Message.Id) + (onTrial ? 1 : 0);
            if (row.Attempts != expected) Faults.Add($"I14 the take of partition {partition} by {node} left {row.Message.Id} at {row.Attempts} attempts; it should be {expected}");
            _attempts[row.Message.Id] = row.Attempts;
        }
        return taken;
    }

    // Invariant 14, the "alone" half: while rows are on trial at the current epoch of a partition this process owns, the
    // process starts nothing but them. A death kills every worker of the process, and every partition of a worker's set,
    // so alone means alone in the process; a trial group of a set may span its partitions.
    private void Alone(Actor actor, string instance, string what)
    {
        var trial = new List<InMemoryStore.MessageRow>();
        foreach (var sibling in Actors.Where(a => !a.Dead && a.Worker.Node == actor.Worker.Node))
            foreach (var fence in sibling.Worker.Fences)
                if (fence.Epoch == Store.Partitions[fence.Partition].Epoch)
                    trial.AddRange(Store.Messages.Values.Where(m => !m.Done && m.Trial == fence.Epoch && m.Message.Target.Partition == fence.Partition));
        if (trial.Count > 0 && !trial.Exists(m => m.Message.Target.Id == instance))
            Faults.Add($"I14 {what} started on actor {actor.Id} while {trial[0].Message.Id} was on trial in partition {trial[0].Message.Target.Partition} of the same process");
    }

    private ValueTask<object?> Work(Actor actor, IJob job, CancellationToken cancel)
    {
        Alone(actor, job.Instance.Id, $"job {job.Key} of {job.Instance}");
        var done = new TaskCompletionSource<object?>();
        actor.Jobs[Worker.TicketId(job.Instance.Id, job.Key, job.Creation)] = done;
        cancel.Register(() => done.TrySetCanceled());
        return new ValueTask<object?>(done.Task);
    }

    private void Crash(int node, bool zombie)
    {
        Paused[node] = false;
        Incarnation[node]++;
        Versions[node] = Config.Upgrade && !Deployed && (Incarnation[node] + node) % 2 == 0 ? 1 : 2;     // a rolling deploy, with rollbacks
        _gates[node] = new TrialGate();     // a new process; a zombie keeps the old one
        foreach (var actor in Actors.Where(a => a.Node == node && !a.Dead).ToList())
        {
            // The old process is gone, or (zombie) lives on with its memory beside the new one under the same name.
            if (actor.Zombie || !zombie) actor.Dead = true;
            else actor.Zombie = true;
            if (Current[node, Math.Max(actor.Partition, 0)] == actor.Id) Spawn(node, actor.Partition);
        }
        Balance(node);
    }

    private void Watch(Task task)
    {
        if (task.IsFaulted) Faults.Add("BUG " + task.Exception!.InnerException);
        else if (!task.IsCompleted) _watched.Add(task);
    }

    /// <summary>Do it if it can be done now. Null means it was not enabled and nothing happened.</summary>
    public string? Apply(Act act)
    {
        if (_dying.Count != 0) FinishDeaths();
        var outcome = Do(act);
        foreach (var requests in Processes.Values) requests.Expire(Time);     // a caller's own deadline
        if (_dying.Count == 0) return outcome;
        var nodes = string.Join(", ", _dying.Select(a => a.Node));
        FinishDeaths();
        return outcome is null ? null : outcome + $"; the turn killed node {nodes}";
    }

    private string? Do(Act act)
    {
        switch (act.Kind)
        {
            case "take" or "poll" or "load" or "flush" or "beat" or "meet" or "release":
            {
                if (Live(act.A) is not { } actor) return null;
                var (worker, calls) = (actor.Worker, actor.Calls.Count);
                switch (act.Kind)
                {
                    // A set world's take and give-up name the partition; they go through the node's host, one at a time.
                    case "take" when actor.Set && act.B < Config.Partitions && !worker.Holds(act.B) && !actor.Runtime.Activating(act.B): Watch(actor.Runtime.ActivateAsync(act.B)); break;
                    case "take" when !actor.Set && !worker.Owns && !worker.Taking: Watch(actor.Runtime.ActivateAsync(actor.Partition)); break;
                    case "poll" when worker.Owns && !worker.Polling: Watch(worker.PollAsync()); break;
                    case "load" when worker.Owns && !worker.Loading && worker.NeedsLoad: Watch(worker.LoadAsync()); break;
                    case "flush" when worker.Owns && !worker.Flushing && worker.NeedsFlush: Watch(worker.FlushAsync()); break;
                    case "beat" when worker.Owns && !worker.Flushing: Watch(worker.BeatAsync()); break;
                    case "meet" when worker.Owns && !worker.Meeting && worker.NeedsMeet: Watch(worker.MeetAsync()); break;
                    case "release" when actor.Set && act.B < Config.Partitions && actor.Runtime.Owns(act.B): Watch(actor.Runtime.DeactivateAsync(act.B)); break;
                    case "release" when !actor.Set && worker.Owns: Watch(actor.Runtime.DeactivateAsync(actor.Partition)); break;
                    default: return null;
                }
                return actor.Calls.Count > calls ? $"call {actor.Calls.Count - 1}: {actor.Calls[^1].Text}" : "nothing to send";
            }
            case "heartbeat":
            {
                if (Live(act.A) is not { } actor) return null;     // a dead incarnation sends no heartbeat
                var calls = Actors.Sum(a => a.Calls.Count);
                var withheld = actor.NodeHost.Heartbeat?.Withheld ?? 0;
                Watch(actor.Runtime.HeartbeatAsync().AsTask());       // through its runtime and host, as the node's heartbeat loop sends it
                return (actor.NodeHost.Heartbeat?.Withheld ?? 0) > withheld ? "withheld: a Worker that holds partitions has completed no pass within the lease" : $"{Actors.Sum(a => a.Calls.Count) - calls} call sent";
            }
            case "pass":
            {
                if (Live(act.A) is not { Passing: false } actor) return null;
                actor.Passing = true;
                Watch(Adopting(actor, Pass(actor)));
                return "";
            }
            case "balance":
            {
                if (Paused[act.A]) return null;
                var calls = Actors.Sum(a => a.Calls.Count);
                Watch(Runtimes[act.A].BalanceAsync());
                return $"{Actors.Sum(a => a.Calls.Count) - calls} takes sent";
            }
            case "turn":
            {
                if (Live(act.A) is not { } actor || !actor.Worker.Ready.Contains(act.S)) return null;
                actor.Worker.RunTurn(act.S);
                return "";
            }
            case "exec" or "lose" or "answer":
            {
                if (act.A >= Actors.Count || act.B >= Actors[act.A].Calls.Count) return null;
                var (actor, call) = (Actors[act.A], Actors[act.A].Calls[act.B]);
                if (act.Kind == "answer")
                {
                    if (!call.Executed || call.Answered || Live(act.A) is null) return null;
                    call.Answer(act.Flag);
                    return call.Text;
                }
                if (call.Executed || (act.Flag && call.Kind != "commit")) return null;
                if (act.Kind == "exec") return call.Execute(Wire.Describe);     // also for a dead actor: a request already on the wire
                call.Lose(act.Flag);
                return call.Text;
            }
            case "add":
            {
                var message = act.M!.AsOrdinary();
                if (Oracle.Sent.Contains(message.Id) && message.KeepUntil <= Time) return null;    // a client retries only within the window
                if (!Oracle.Accepts(message)) return null;
                var added = Store.AddAsync(message).Result;
                Oracle.Note(message);
                return added ? "added" : "duplicate key";
            }
            case "post":
            {
                var posted = act.M!.AsOrdinary();
                if (Live(act.A) is not { } actor || Oracle.Sequences.ContainsKey(posted.Target.Id) || !actor.Worker.Post(posted, fresh: true)) return null;
                Oracle.Note(posted, posted: true);
                return "";
            }
            case "publish":
                Events.PublishAsync(Store, new EventRow(act.S, "e" + act.B, "e" + act.B, Time + 3_600_000), Config.Partitions).AsTask().Wait();
                Oracle.List(Oracle.Events, act.S).Add("e" + act.B);
                foreach (var start in Oracle.Starts.Where(s => s.Key == act.S)) Count(CatchingUp.Contains(start) ? "start event between the registrar's insert and its read" : "start event after the registrar's read");
                return "";
            case "register":
            {
                // The registrar inserts, and reads later (or never, if it is the flaw): a publish may come in between.
                var start = new SubscriptionRow(act.M!.Kind, "", act.S, OnEvent.Spec(act.S));
                Store.SubscribeAsync(start).AsTask().Wait();
                if (Oracle.Events.GetValueOrDefault(start.Key)?.Count > 0) Count("start event before the registrar's insert");
                if (!Oracle.Starts.Contains(start)) Oracle.Starts.Add(start);
                if (!Config.Flaws.HasFlag(Flaw.StartWithoutRead)) CatchingUp.Add(start);
                return "";
            }
            case "catch-up":
            {
                if (CatchingUp.Find(s => s.Wait == act.S) is not { } start) return null;
                Events.CatchUpAsync(Store, start, Config.Partitions).AsTask().Wait();
                CatchingUp.Remove(start);
                return "";
            }
            case "finish":
            {
                if (Live(act.A) is not { } actor || !actor.Jobs.Remove(act.S, out var work)) return null;
                return work.TrySetResult("done") ? "" : "it was cancelled already";
            }
            case "tick":
                Time += act.A;
                return "";
            case "skew":
                Skew[act.A] += act.B;
                return "";
            case "crash":
                Crash(act.A, act.Flag);
                return "";
            case "pause" or "resume":
                if (Paused[act.A] == (act.Kind == "pause")) return null;
                Paused[act.A] = act.Kind == "pause";
                return "";
            case "project":
            {
                if (Live(act.A) is not { } actor || act.B >= Config.Partitions) return null;
                var calls = actor.Calls.Count;
                Watch(actor.ProjectorOf(act.B).RoundAsync());
                return actor.Calls.Count > calls ? $"call {calls}: {actor.Calls[calls].Text}" : "nothing to send";
            }
            case "sweep":
                return $"{Store.SweepAsync().Result} rows deleted";
            case "request":
            {
                if (Live(act.A) is not { } actor || act.M is not { ReplyTo: { } reply, Start: not null } message || !actor.Worker.Holds(message.Target.Partition)) return null;
                var request = reply[(reply.IndexOf('|') + 1)..];
                var process = actor.Worker.Node;
                var caller = Processes[process].Open(request, Deadline(request));
                var asked = message.AsOrdinary() with { ReplyTo = caller.ReplyAddress(process) };
                var generation = asked.Start?.Creation?.Generation ?? 0;
                var ambient = Http.StarterAmbient(asked.Target, generation, actor.Id);
                if (!AdmitCaller(process, caller, () => actor.Worker.Post(asked, fresh: true, ambient: ambient))) return null;
                Asked.Add((process, caller, asked.Target.Id));
                if (asked.Start?.Model == "http") Oracle.ExpectHttp(asked);
                (_postedHttpStarts ??= new()).Add(asked, new(ambient, actor.Id, actor.Worker.EpochOf(asked.Target.Partition)));
                (_callerCheckpoints ??= [])[caller] = new(asked, Store.WatchDeletion(new(asked.Target.Id, generation)));
                if ((asked.TargetCreation ?? asked.Start?.Creation?.Generation) is { } creation) _requestedCreations[caller] = creation;
                Oracle.Https[asked.Target.Id] = (act.S, asked.Start!.Ephemeral, actor.Id, false);
                return "";
            }
            case "resume-request":
            {
                if (Paused[act.A] || !Oracle.Https.ContainsKey(act.M!.Target.Id)) return null;
                var process = Of(act.A, 0).Worker.Node;
                var request = act.M.ReplyTo!;
                var caller = Processes[process].Open(request, Deadline(request));
                var asked = act.M.AsOrdinary() with { ReplyTo = caller.ReplyAddress(process) };
                if (!AdmitCaller(process, caller, () => Store.AddAsync(asked).Result)) return "duplicate key";
                Asked.Add((process, caller, asked.Target.Id));
                var addressed = asked.TargetCreation ?? asked.Start?.Creation?.Generation;
                (_callerCheckpoints ??= [])[caller] = new(asked, Store.WatchDeletion(new(asked.Target.Id, addressed ?? 0)));
                if (addressed is { } creation) _requestedCreations[caller] = creation;
                return "added";
            }
            case "disconnect":
            {
                if (OpenCaller(act.S) is not { } asked) return null;
                Processes[asked.Process].Disconnect(asked.Request);
                if (!act.Flag) return "";
                var command = new Message("cancel-" + asked.Request.Registration, new InstanceRef(asked.Instance), "cancel", KeepUntil: Time + 3_600_000,
                    TargetCreation: _requestedCreations.TryGetValue(asked.Request, out var generation) ? generation : null);
                var admitted = AddDistinct(command);
                (_httpCancelInputs ??= new()).Add(admitted, asked.Request);
                Oracle.Https[asked.Instance] = Oracle.Https[asked.Instance] with { Cancel = true };
                return "cancel added";
            }
            case "deliver" or "drop":
            {
                if (act.B >= Deliveries.Count) return null;
                var (node, reply) = Deliveries[act.B];
                if (act.Kind == "drop" || !act.Flag) Deliveries.RemoveAt(act.B);
                if (act.Kind == "deliver" && Processes.TryGetValue(node, out var requests) && Running(node)) DeliverTo(requests, reply);
                return $"{reply.Key} for {node}|{reply.Request}";
            }
            default:
                throw new InvalidOperationException(act.Kind);
        }
    }

}

/// <summary>Chooses the next thing to happen from a seed.</summary>
public sealed class Generator(int seed, World world)
{
    private static readonly string[] Bad = ["throw", "spoil", "die", "dierun"];
    private readonly Random _random = new(seed);
    private readonly List<Message> _outside = [];
    private readonly List<(string Target, string Key)> _jobs = [];
    private int _serial;

    /// <summary>Scales lost calls, wrong answers, crashes and pauses. At 1 the random stream is the default one.</summary>
    public static double Faults = 1;

    public Act Next()
    {
        var r = _random;
        var alive = world.Alive.ToList();
        var actor = alive[r.Next(alive.Count)];
        if (Faults > 1 && r.NextDouble() < (Faults - 1) * 2.0 / 108)       // more owners lost
            return r.Next(2) == 0 ? new Act("crash", r.Next(world.Config.Nodes), Flag: r.Next(3) == 0) : new Act(r.Next(2) == 0 ? "pause" : "resume", r.Next(world.Config.Nodes));
        var roll = r.Next(108);
        switch (roll)
        {
            case < 3: return actor.Set ? OnPartition("take", actor, r.Next(world.Config.Partitions)) : new Act("take", actor.Id);
            case < 6: return new Act("balance", r.Next(world.Config.Nodes));
            case < 16: return new Act("poll", actor.Id);
            case < 22: return new Act("load", actor.Id);
            case < 36:
            {
                var ready = alive.SelectMany(a => a.Worker.Ready.Select(id => (a.Id, id))).OrderBy(x => x.Id).ThenBy(x => x.id, StringComparer.Ordinal).ToList();
                if (ready.Count == 0) return new Act("poll", actor.Id);
                var pick = ready[r.Next(ready.Count)];
                return new Act("turn", pick.Id, S: pick.id);
            }
            // Under the node lease the beat is the node's heartbeat, and whole passes feed its pass gate.
            case < 40: return new Act("flush", actor.Id);
            case < 44: return new Act("pass", actor.Id);
            case < 46: return new Act("heartbeat", actor.Id);
            case < 47: return actor.Set ? OnPartition("release", actor, world.Place(actor, r)) : new Act("release", actor.Id);
            case < 48: return new Act("heartbeat", actor.Id);
            case < 52: return new Act("meet", actor.Id);
            case < 82:
            {
                var open = world.Actors.SelectMany(a => a.Calls.Select((c, i) => (a, c, i))).Where(x => !x.c.Answered && !(x.c.Executed && x.a.Dead)).ToList();
                if (open.Count == 0) return new Act("tick", r.Next(50));
                var (a, call, index) = open[r.Next(open.Count)];
                var fault = r.Next(100);
                if (!call.Executed) return fault < 4 * Faults ? new Act("lose", a.Id, index, Flag: call.Kind == "commit" && fault < 2 * Faults) : new Act("exec", a.Id, index);
                return new Act("answer", a.Id, index, Flag: fault < 5 * Faults);
            }
            case < 90: return Outside(r, alive);
            case < 93: return new Act("tick", r.Next((int)(3000 * Faults)));      // long silences expire leases: the main cause of lost owners here
            case < 94 when world.Config.Upgrade: return new Act("crash", r.Next(world.Config.Nodes));   // a rolling deploy restarts nodes more often than crashes do
            case < 94: return new Act("skew", r.Next(world.Config.Nodes), r.Next(-5000, 5000));
            case < 96 when Faults < 1 && r.NextDouble() >= Faults: return new Act("tick", r.Next(50));     // fewer owners lost
            case < 95: return new Act("crash", r.Next(world.Config.Nodes), Flag: r.Next(3) == 0);
            case < 96: return new Act(r.Next(2) == 0 ? "pause" : "resume", r.Next(world.Config.Nodes));
            case < 97:
            {
                var running = alive.SelectMany(a => a.Jobs.Keys.Select(key => (a.Id, key))).OrderBy(x => x.Id).ThenBy(x => x.key, StringComparer.Ordinal).ToList();
                if (running.Count == 0) return new Act("tick", r.Next(50));
                var pick = running[r.Next(running.Count)];
                return new Act("finish", pick.Id, S: pick.key);
            }
            case < 99: return actor.Set ? OnPartition("project", actor, r.Next(world.Config.Partitions)) : new Act("project", actor.Id);
            case < 100: return new Act("sweep");
            case < 103: return Asking(r, alive);
            case < 105: return Control(r);
            default:
            {
                if (world.Deliveries.Count == 0) return new Act("tick", r.Next(50));
                var (index, fault) = (r.Next(world.Deliveries.Count), r.Next(100));
                return fault < 25 ? new Act("drop", B: index) : new Act("deliver", B: index, Flag: fault < 40);
            }
        }
    }

    private Act Outside(Random r, List<Actor> alive)
    {
        if (world.Config.Native && r.Next(100) < 40) return world.NativeAct(r, alive, _serial++);     // native instances (NativeSim.cs)
        var (n, p) = (_serial++, r.Next(world.Config.Partitions));
        long keep = world.Time + (r.Next(3) == 0 ? 5_000 : 3_600_000);
        Message To(string name, string kind, object? payload, StartSpec? start) =>
            new($"x{n}", InstanceRef.In(p, name), kind, payload is null ? null : Json.Write(payload), null, start, null, keep);
        switch (r.Next(100))
        {
            case < 4:
            {
                List<string> keys = r.Next(2) == 0 ? ["q" + r.Next(3)] : ["q0", "q" + r.Next(1, 3)];
                return new Act("add", M: To("cw" + n, Kinds.Start, null, new StartSpec("cwaiter", "w", Json.Write(keys))));
            }
            case < 7:
                return new Act("add", M: Correlation.Published("x" + n, "q" + r.Next(3), world.Config.Partitions, new Publish("e" + n, null, 3_600_000), keep));
            case < 34:
            {
                var forward = r.Next(4) == 0 ? InstanceRef.In(r.Next(world.Config.Partitions), "c" + r.Next(2)).Id : null;
                return new Act("add", M: To("c" + r.Next(2), "add", new Add("t" + n, forward, Hold: r.Next(5) == 0), Counter.Spec));
            }
            case < 44 when _outside.Count > 0:
                return new Act("add", M: _outside[r.Next(_outside.Count)], S: "a retry");
            case < 48: return new Act("add", M: To("ghost" + n, "add", new Add("t" + n), null));
            case < 56: return new Act("add", M: To("par" + n, Kinds.Start, null, new StartSpec("parent", "p", Json.Write(new ParentInput(r.Next(1, 4), r.Next(4) == 0 ? -1 : r.Next(4000), r.Next(2) == 0)), History: (History)r.Next(3))));
            case < 64:
            {
                List<string> keys = r.Next(2) == 0 ? ["k" + r.Next(3)] : ["k0", "k" + r.Next(1, 3)];
                return new Act("add", M: To("w" + n, Kinds.Start, null, new StartSpec("waiter", "w", Json.Write(keys))));
            }
            case < 71: return new Act("publish", B: n, S: r.Next(4) == 0 ? "s" + r.Next(2) : "k" + r.Next(3));
            case < 78: return new Act("add", M: To("s" + n, Kinds.Start, null, Sequence.Spec(r.Next(1, 6), Mode(r)) with { History = (History)r.Next(3) }));
            case < 84:
            {
                var owner = alive[r.Next(alive.Count)];
                return new Act("post", owner.Id, M: new Message($"x{n}", InstanceRef.In(world.Place(owner, r), "v" + n), Kinds.Start, Start: Sequence.Spec(r.Next(1, 6), Mode(r))));
            }
            case < 92:
                return new Act("add", M: To("r" + r.Next(2), "go", "k" + n, Runner.Spec));
            case < 95 when _jobs.Count > 0:
            {
                var (target, key) = _jobs[r.Next(_jobs.Count)];
                return new Act("add", M: new Message($"x{n}", new InstanceRef(target), "cancel", Json.Write(key), KeepUntil: keep));
            }
            default:
                return new Act("add", M: To("f" + r.Next(3), r.Next(3) == 0 ? Bad[r.Next(4)] : "ok", null, Fragile.Spec));
        }
    }

    // HTTP: a request that starts an instance on the receiving node; a waiting instance; a request that resumes one,
    // perhaps from another node; a caller that goes away.
    private Act Asking(Random r, List<Actor> alive)
    {
        var n = _serial++;
        var roll = r.Next(100);
        if (roll < 45)
        {
            var owners = alive.Where(a => a.Worker.Owns).ToList();
            if (owners.Count == 0) return new Act("tick", r.Next(50));
            var owner = owners[r.Next(owners.Count)];
            var mode = Http.Starts[r.Next(Http.Starts.Length)];
            var spec = Http.Spec(mode, ephemeral: mode != Http.Early && r.Next(2) == 0);     // decision 4: a timer or a job may wait in memory
            return new Act("request", owner.Id, S: mode, M: new Message($"x{n}", InstanceRef.In(world.Place(owner, r), "h" + n), Kinds.Start, Start: spec, ReplyTo: "|q" + n));
        }
        if (roll < 60)
            return new Act("add", M: new Message($"x{n}", InstanceRef.In(r.Next(world.Config.Partitions), "hw" + n), Kinds.Start, Start: Http.Spec(Http.Wait), KeepUntil: world.Time + 3_600_000));
        if (roll < 85)
        {
            var waiting = world.Oracle.Https.Where(h => h.Value.Mode == Http.Wait).Select(h => h.Key).Order(StringComparer.Ordinal).ToList();
            if (waiting.Count == 0) return new Act("tick", r.Next(50));
            return new Act("resume-request", r.Next(world.Config.Nodes), M: new Message($"x{n}", new InstanceRef(waiting[r.Next(waiting.Count)]), "resume", KeepUntil: world.Time + 3_600_000, ReplyTo: "q" + n));
        }
        var open = world.Asked.Where(a => !a.Request.Done && world.Running(a.Process) && world.Processes[a.Process].IsOpen(a.Request)).Select(a => a.Request.Registration).ToList();
        return open.Count == 0 ? new Act("tick", r.Next(50)) : new Act("disconnect", S: open[r.Next(open.Count)], Flag: r.Next(2) == 0);
    }

    // The kernel's own commands, from outside: start a tree, terminate a tree node or a runner, suspend or resume anything.
    private Act Control(Random r)
    {
        var roll = r.Next(13);
        if (roll == 12)     // an ended instance is deleted
        {
            var ended = world.Store.Instances.Values.Where(i => i.Status != InstanceStatus.Running && i.Model is "sequence" or "waiter" or "onevent").Select(i => i.Id).Order(StringComparer.Ordinal).ToList();
            if (ended.Count == 0) return new Act("tick", r.Next(50));
            return new Act("add", M: new Message($"x{_serial++}", new InstanceRef(ended[r.Next(ended.Count)]), Kinds.Delete, KeepUntil: world.Time + 3_600_000));
        }
        if (roll == 10)     // a parent is cancelled: it cancels its children, wherever they are
        {
            var parents = world.Oracle.Parents.Keys.Where(id => world.Store.Instances.GetValueOrDefault(id)?.Status == InstanceStatus.Running).Order(StringComparer.Ordinal).ToList();
            if (parents.Count == 0) return new Act("tick", r.Next(50));
            return new Act("add", M: new Message($"x{_serial++}", new InstanceRef(parents[r.Next(parents.Count)]), "cancel", KeepUntil: world.Time + 3_600_000));
        }
        if (roll < 3) return new Act("add", M: new Message($"x{_serial}", InstanceRef.In(r.Next(world.Config.Partitions), "tr" + _serial++), Kinds.Start, Start: Tree.Spec(r.Next(1, 3), r.Next(1, 3)), KeepUntil: world.Time + 3_600_000));
        if (roll == 6)      // a counter moves to another version of its definition
        {
            var counters = world.Store.Instances.Values.Where(i => i.Model == "counter" && i.Status == InstanceStatus.Running).Select(i => i.Id).Order(StringComparer.Ordinal).ToList();
            if (counters.Count == 0) return new Act("tick", r.Next(50));
            return new Act("add", M: new Message($"x{_serial++}", new InstanceRef(counters[r.Next(counters.Count)]), "rebind", Json.Write("c" + r.Next(2, 9)), KeepUntil: world.Time + 3_600_000));
        }
        if (roll < 6)
        {
            var ends = world.Store.Instances.Values.Where(i => i.Status == InstanceStatus.Running && i.Model is "tree" or "runner").Select(i => i.Id).Order(StringComparer.Ordinal).ToList();
            if (ends.Count == 0) return new Act("tick", r.Next(50));
            return new Act("add", M: new Message($"x{_serial++}", new InstanceRef(ends[r.Next(ends.Count)]), Kinds.Terminate, KeepUntil: world.Time + 3_600_000));
        }
        if (roll == 7)      // a definition that starts an instance on every event of a key
        {
            var which = r.Next(3);
            return new Act("register", S: "d" + which, M: new Message("", default, "s" + which % 2));
        }
        if (roll == 8 && world.CatchingUp.Count > 0) return new Act("catch-up", S: world.CatchingUp[r.Next(world.CatchingUp.Count)].Wait);
        // Decision 4: instances held in memory only, never written, get suspends and resumes too; they are written first.
        var rows = world.Store.Instances.Values.Where(i => i.Status == InstanceStatus.Running).Select(i => i.Id)
            .Concat(world.Actors.Where(a => !a.Dead).SelectMany(a => a.Worker.Unwritten)).Distinct().Order(StringComparer.Ordinal).ToList();
        if (rows.Count == 0) return new Act("tick", r.Next(50));
        var target = rows[r.Next(rows.Count)];
        if (!world.Store.Instances.ContainsKey(target)) World.Count("a suspend or resume for an instance held in memory");
        var kind = (world.Store.Instances.GetValueOrDefault(target)?.Suspended ?? false) == (r.Next(4) == 0) ? Kinds.Suspend : Kinds.Resume;
        return new Act("add", M: new Message($"x{_serial++}", new InstanceRef(target), kind, KeepUntil: world.Time + 3_600_000));
    }

    private static string Mode(Random r) => r.Next(3) switch { 0 => Sequence.Ephemeral, 1 => Sequence.Balanced, _ => Sequence.Durable };

    private static Act OnPartition(string kind, Actor actor, int partition) => new(kind, actor.Id, partition, S: $"p{partition}");

    /// <summary>Remember what was really sent, so that later choices (a retry, a cancel) can refer to it.</summary>
    public void Applied(Act act)
    {
        if (act is not { Kind: "add", S: "", M: { } message }) return;
        _outside.Add(message);
        if (message.Kind == "go") _jobs.Add((message.Target.Id, message.Read<string>()));
    }
}
