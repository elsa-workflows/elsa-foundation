using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Kernel.EntityFramework;
using Kernel.Sim;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;
using Npgsql;

/// <summary>
/// Checks of the store on a real engine that need more than one session:
///   Kernel.Ef.Run stress|fence|lockorder|nodelease|locktimeout|watchdog postgres|sqlserver|mysql|sqlite "connection" [key=value ...]
/// Options: fence=checked|batch (default: the engine's)  commit=ef|owned (default: the engine's)  unfenced=1  m5=1 (a definite error beats a fence that missed)  fencecount=0 (the owned fence ignores its matched count)
///          unordered=1 (lockorder: the k fence rows locked in the batch's order, the negative)
///          stage=before-fence|owned-fence|owner-exit (watchdog: where the commit waits; the last two on PostgreSQL) disconnect-check=on|off (owner-exit: client_connection_check_interval)
///          case=heartbeat|mutual|heartbeats mutation=subquery|rr|membership|rr-subquery|share expect=none|deadlock (nodelease: NodeLeaseRun.cs)
///          stalelease=1 (the Worker commits past its local lease deadline: stale owners reach the fence)  seconds=40  messages=5000  partitions=2  nodes=3  patience=180
///          kill=0 (no sessions killed)   rcsi=0 (locking; default on) xactabort=1 (SQL Server)   isolation=rc (MySQL)   wal=0|1 busy=ms timeout=s (SQLite)
///          role=workers name=b signal=path (a second process on the same database)
///          batchsize=n (statements per command, SQL Server and MySQL; default 1000)
/// </summary>
static class EngineRun
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("stress|fence|lockorder|nodelease|locktimeout|watchdog postgres|sqlserver|mysql|sqlite <connection> [key=value ...]");
            return 2;
        }
        var options = args.Skip(3).Select(a => a.Split('=', 2)).ToDictionary(a => a[0], a => a.Length > 1 ? a[1] : "1");
        if (args[0] == "nodelease")
        {
            // An unknown value would run the store as built under another name: refused before anything is opened.
            foreach (var (key, allowed) in new[] { ("case", new[] { "heartbeat", "mutual", "heartbeats" }), ("mutation", ["", "subquery", "rr", "membership", "rr-subquery", "share"]), ("expect", ["none", "deadlock"]) })
                if (options.TryGetValue(key, out var value) && !allowed.Contains(value))
                {
                    Console.Error.WriteLine($"nodelease: unknown {key}={value}; one of {string.Join(", ", allowed.Select(a => a == "" ? "(empty)" : a))}");
                    return 2;
                }
            var mutation = options.GetValueOrDefault("mutation", "");
            if ((mutation == "share" && args[1] != "postgres") || (mutation == "rr-subquery" && args[1] != "mysql"))
            {
                Console.Error.WriteLine("nodelease: share requires PostgreSQL, and rr-subquery requires MySQL");
                return 2;
            }
            if (mutation != "" && options.GetValueOrDefault("expect") == "none")
            {
                Console.Error.WriteLine("nodelease: a negative must deadlock");
                return 2;
            }
        }
        if (args[0] == "locktimeout") options["pool"] = "1";     // one pooled session: LockTimeout.cs
        if (args[0] == "watchdog-worker") return await ProviderWatchdog.RunWorkerAsync(args[1], options);
        if (args[0] == "watchdog" && options.GetValueOrDefault("disposable") != "1")
        {
            Console.Error.WriteLine("Watchdog resets its database. Run it on a disposable database server and pass disposable=1.");
            return 2;
        }
        var target = new Target(args[1], args[2], options, observeConnectionFailures: args[0] == "stress" && args[1] == "mysql");
        return args[0] switch
        {
            "stress" => await Stress(target),
            "fence" => await Fence(target),
            "lockorder" => await LockOrder(target),
            "nodelease" => await NodeLeaseRun.RunAsync(target),
            "locktimeout" => await LockTimeout.RunAsync(target),
            "watchdog" => await ProviderWatchdog.RunAsync(target, args[2], args[3..]),
            _ => 2,
        };
    }

    private static IExecutionModel[] Models() =>
        [new Counter(), new Parent(), new Child(), new Waiter(), new Sequence(), new Correlation(), new CWaiter(2), new Runner((_, _) => new ValueTask<object?>((object?)null)), new Fragile(() => { }), new OnEvent()];

    // ---- several owners of the same partitions, takeovers and killed sessions ---------------------------------------

    private static async Task<int> Stress(Target target)
    {
        int partitions = target.Int("partitions", 2), nodes = target.Int("nodes", 3), seconds = target.Int("seconds", 40), messages = target.Int("messages", 5000);
        var (workersOnly, name, signal) = (target.Get("role", "all") == "workers", target.Get("name", "node"), target.Get("signal", ""));
        var (create, admin) = (target.Workers(), target.Admins());
        if (!workersOnly)
        {
            if (signal != "") { File.Delete(signal + ".calm"); File.Delete(signal + ".stop"); }
            await target.ResetAsync(partitions);
        }
        var ef = target.Store(create);
        var tally = new Tally(ef);
        IKernelStore store = tally;
        Console.WriteLine($"{target.Engine}: {await target.DescribeAsync()}; fence {(target.Has("unfenced") ? "BROKEN ON PURPOSE" : target.FenceInBatch ? "in the batch" : "checked")}; commit {target.CommitWriter}{(target.Has("stalelease") ? "; lease check OFF (stale owners commit)" : "")}; {nodes} nodes, {partitions} partitions{(workersOnly ? "; workers only, as " + name : "")}");

        var (calm, stopped) = (false, false);
        bool Calm() => calm || (signal != "" && File.Exists(signal + ".calm"));
        bool Stopped() => stopped || (signal != "" && File.Exists(signal + ".stop"));
        long turns = 0, kills = 0, stalls = 0;
        // Partitions: since #4532 a child start checks its destination against the worker's partition count, so a parent in
        // partition 1 of a two-partition run faulted at its first turn with the option left at its default of 1.
        var options = new WorkerOptions
        {
            Lease = TimeSpan.FromMilliseconds(target.Int("lease", 150)), Horizon = TimeSpan.FromSeconds(2), PollLimit = 40, MaxBatch = 40, MaxAttempts = 1_000_000, Partitions = partitions,
            OnTurn = (_, _, _) => Interlocked.Increment(ref turns),
            // stalelease=1: the Worker's local lease check is off (Flaw.IgnoreLeaseDeadline, the simulation's mutation), so an owner
            // that stalled past its lease still commits and the fence is what refuses it. With the check on, a stale owner on a
            // fast engine resets before it commits and the fence is never asked; the broken-fence and
            // fence-count stress pins need the fence asked.
            Flaws = target.Has("stalelease") ? Flaw.IgnoreLeaseDeadline : Flaw.None,
        };

        var loops = Enumerable.Range(0, nodes).SelectMany(node => Enumerable.Range(0, partitions).Select(partition => Task.Run(async () =>
        {
            var (random, worker) = (new Random(node * 31 + partition + name.GetHashCode()), new Worker($"{name}{node}.p{partition}", partition, store, new WorkflowInstance(Models()), options));
            var heartbeat = new NodeHeartbeat(worker.Node, store, [worker], options.Lease, options.Lease);
            long nextHeartbeat = 0;
            while (!Stopped())
            {
                if (!worker.Owns && worker.Pending.Count == 0)
                {
                    await new DurableHost([worker]).ActivateAsync(worker.Partition);
                    if (!worker.Owns)
                    {
                        await Task.Delay(20);
                        continue;
                    }
                }
                // A Worker with only pending partitions still needs a pass to judge its next heartbeat.
                await worker.WokenAsync(null);
                await worker.RunAsync();
                if (Environment.TickCount64 >= nextHeartbeat)
                {
                    nextHeartbeat = Environment.TickCount64 + (long)(options.Lease.TotalMilliseconds / 3);
                    await heartbeat.BeatAsync();
                }
                if (!Calm() && random.Next(25) == 0)
                {
                    Interlocked.Increment(ref stalls);
                    await Task.Delay(random.Next(150, 500));
                }
                else await Task.Delay(2);
            }
        }))).ToList();

        if (workersOnly)
        {
            await Task.WhenAll(loops);
            Console.WriteLine($"{name}: {stalls} stalls, {turns} turns run");
            tally.Print();
            return 0;
        }

        var deadlocksBefore = await target.DeadlocksAsync(admin);
        var chaos = Task.Run(async () =>
        {
            var random = new Random(7);
            var reportLoopEntry = target.Engine == "mysql";
            while (!calm)
            {
                if (reportLoopEntry)
                {
                    Console.WriteLine("mysql stress event=disconnect-loop-entered");
                    reportLoopEntry = false;
                }
                await Task.Delay(random.Next(20, 60));
                try
                {
                    if (target.Get("kill", "1") != "1") continue;
                    var firstDisconnect = kills == 0;
                    kills += await target.KillAsync(admin);
                    if (target.Engine == "mysql" && firstDisconnect && kills > 0)
                        Console.WriteLine("mysql stress event=first-worker-disconnect");
                }
                catch (Exception) { }
            }
        });

        var outside = target.Store(admin);
        var keep = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3_600_000;
        var sent = new ConcurrentDictionary<string, List<string>>();
        var (parents, waiters, sequences) = (new List<string>(), new List<string>(), new List<(string Id, int Count)>());
        var (lifecycles, deleted, onEvents) = (new List<string>(), new HashSet<string>(), new List<string>());
        var (addRetries, addFailures) = (0, new ConcurrentDictionary<string, int>());
        var producer = Task.Run(async () =>
        {
            var random = new Random(11);
            async Task Add(Message message)
            {
                for (;;)
                    try { await outside.AddAsync(message with { KeepUntil = keep }); return; }
                    catch (Exception e) { addRetries++; addFailures.AddOrUpdate(Tally.Code(e), 1, (_, n) => n + 1); await Task.Delay(5); }
            }
            async Task Retry(Func<ValueTask> call)
            {
                for (;;)
                    try { await call(); return; }
                    catch (Exception e) { addRetries++; addFailures.AddOrUpdate(Tally.Code(e), 1, (_, c) => c + 1); await Task.Delay(5); }
            }
            for (var n = 0; n < messages; n++)
            {
                var p = random.Next(partitions);
                switch (random.Next(12))
                {
                    case < 6:
                        var to = InstanceRef.In(p, "c" + random.Next(3));
                        var forward = random.Next(4) == 0 ? InstanceRef.In(random.Next(partitions), "c" + random.Next(3)).Id : null;
                        sent.GetOrAdd(to.Id, _ => []).Add("t" + n);
                        await Add(new Message("x" + n, to, "add", Json.Write(new Add("t" + n, forward)), Start: Counter.Spec));
                        break;
                    case 6:
                        parents.Add(InstanceRef.In(p, "par" + n).Id);
                        await Add(new Message("x" + n, InstanceRef.In(p, "par" + n), Kinds.Start, Start: new StartSpec("parent", "p", Json.Write(new ParentInput(random.Next(1, 4), random.Next(300))))));
                        break;
                    case 7:
                        waiters.Add(InstanceRef.In(p, "w" + n).Id);
                        await Add(new Message("x" + n, InstanceRef.In(p, "w" + n), Kinds.Start, Start: new StartSpec("waiter", "w", Json.Write(new List<string> { "k" + n }))));
                        for (;;)
                            try { await Events.PublishAsync(outside, new EventRow("k" + n, "e" + n, "e" + n, keep)); break; }
                            catch (Exception e) { addRetries++; addFailures.AddOrUpdate(Tally.Code(e), 1, (_, c) => c + 1); await Task.Delay(5); }
                        break;
                    case 10:
                        // A tree that waits until it is ended, suspended and resumed or not, terminated, and deleted or not.
                        var life = InstanceRef.In(p, "life" + n);
                        lifecycles.Add(life.Id);
                        await Add(new Message("x" + n, life, Kinds.Start, Start: new StartSpec("parent", "p", Json.Write(new ParentInput(random.Next(1, 4), -1, random.Next(2) == 0)))));
                        if (random.Next(2) == 0)
                        {
                            await Add(new Message("x" + n + ".s", life, Kinds.Suspend));
                            await Add(new Message("x" + n + ".r", life, Kinds.Resume));
                        }
                        await Add(new Message("x" + n + ".t", life, Kinds.Terminate));
                        if (random.Next(2) == 0)
                        {
                            deleted.Add(life.Id);
                            await Add(new Message("x" + n + ".d", life, Kinds.Delete));
                        }
                        break;
                    case 11:
                        // An instance started by an event, the subscription registered before or after the publish.
                        var start = new SubscriptionRow("on" + n, "", "s", OnEvent.Spec("o"));
                        var published = new EventRow("on" + n, "f" + n, "f" + n, keep);
                        string? matchedTarget = null;
                        void Matched(EventRoute _, EventAcceptance receipt) => matchedTarget = receipt.Target.Id;
                        var first = random.Next(2) == 0;
                        if (first) await Retry(() => Events.SubscribeAsync(outside, start, partitions, matched: Matched));
                        await Retry(() => Events.PublishAsync(outside, published, partitions, matched: Matched));
                        if (!first) await Retry(() => Events.SubscribeAsync(outside, start, partitions, matched: Matched));
                        onEvents.Add(matchedTarget ?? throw new InvalidOperationException("Neither side accepted the start match."));
                        break;
                    default:
                        var count = random.Next(1, 6);
                        sequences.Add((InstanceRef.In(p, "s" + n).Id, count));
                        await Add(new Message("x" + n, InstanceRef.In(p, "s" + n), Kinds.Start, Start: Sequence.Spec(count, random.Next(2) == 0 ? Sequence.Balanced : Sequence.Durable)));
                        break;
                }
                await Task.Delay(random.Next(0, 2 * seconds * 1000 / messages));
            }
        });

        var clock = Stopwatch.StartNew();
        await Task.Delay(seconds * 1000);
        await producer;
        calm = true;
        if (signal != "") File.WriteAllText(signal + ".calm", "");
        await chaos;
        Console.WriteLine($"chaos over after {clock.Elapsed.TotalSeconds:F0} s: {kills} sessions killed, {stalls} stalls, {turns} turns so far; letting it settle");
        var patience = DateTime.UtcNow.AddSeconds(target.Int("patience", 180));
        for (var left = 1; left > 0 && DateTime.UtcNow < patience; await Task.Delay(500))
            try
            {
                await using var db = admin();
                left = await db.Messages.CountAsync(m => !m.Done) + await db.Subscriptions.CountAsync(s => s.Actor != "");     // start subscriptions stay
            }
            catch (Exception) { }
        Console.WriteLine($"settled after {clock.Elapsed.TotalSeconds:F0} s");
        stopped = true;
        if (signal != "") File.WriteAllText(signal + ".stop", "");
        await Task.WhenAll(loops);
        if (signal != "") await Task.Delay(1500);   // the other process stops its loops

        var wrong = new List<string>();
        await using var check = admin();
        var rows = await check.Instances.AsNoTracking().ToDictionaryAsync(i => i.Id);
        var journal = await check.Journal.AsNoTracking().Select(j => new { j.Partition, j.Position, j.Actor, j.Revision }).ToListAsync();
        var takeovers = new List<long>();
        foreach (var partition in await check.Partitions.AsNoTracking().OrderBy(p => p.Id).ToListAsync())
        {
            var own = journal.Where(j => j.Partition == partition.Id).ToList();
            takeovers.Add(partition.Epoch - 1);
            Console.WriteLine($"partition {partition.Id}: epoch {partition.Epoch} (so {partition.Epoch - 1} takeovers), position {partition.Position}, {own.Count} journal rows");
            var gaps = deleted.Any(d => new InstanceRef(d).Partition == partition.Id);    // a delete removes its instance's journal rows
            if (own.Count > partition.Position || (own.Count < partition.Position && !gaps) || (own.Count > 0 && own.Max(j => j.Position) != partition.Position)) wrong.Add($"I6 partition {partition.Id}: journal rows {own.Count}, position {partition.Position}");
        }
        foreach (var message in await check.Messages.AsNoTracking().Where(m => !m.Done).Take(5).ToListAsync()) wrong.Add($"END message {message.Id} ({message.Kind} to {message.Target}) left behind");
        if (await check.Subscriptions.AnyAsync(s => s.Actor != "")) wrong.Add("END a subscription is left behind");
        foreach (var group in journal.Where(j => j.Revision > 0).GroupBy(j => j.Actor))
            if (!rows.TryGetValue(group.Key, out var row) || row.Revision != group.Count() || group.Max(j => j.Revision) != row.Revision) wrong.Add($"I2 {group.Key}: row revision {rows.GetValueOrDefault(group.Key)?.Revision}, journal commits {group.Count()}");
        var counters = rows.Values.Where(r => r.Model == "counter").ToDictionary(r => r.Id, r => Json.Read<CounterState>(r.State));
        var expected = sent.ToDictionary(s => s.Key, s => s.Value.ToList());
        foreach (var forward in counters.Values.SelectMany(c => c.Forwarded)) (expected.TryGetValue(forward.Target, out var list) ? list : expected[forward.Target] = []).Add(forward.Token);
        foreach (var (id, tokens) in expected)
        {
            var applied = counters.GetValueOrDefault(id)?.Tokens ?? [];
            if (applied.Count != applied.Distinct().Count()) wrong.Add($"I4 {id} applied a message twice");
            if (!applied.Order().SequenceEqual(tokens.Order())) wrong.Add($"I3/I4 {id}: {applied.Count} applied, {tokens.Count} sent; missing [{string.Join(", ", tokens.Except(applied).Take(5))}], extra [{string.Join(", ", applied.Except(tokens).Take(5))}]");
            var outsideOrder = sent.GetValueOrDefault(id) ?? [];
            if (!applied.Where(outsideOrder.Contains).SequenceEqual(outsideOrder.Where(applied.Contains))) wrong.Add($"I11 {id} applied outside messages out of order");
        }
        foreach (var (sender, state) in counters)
            foreach (var group in state.Forwarded.GroupBy(f => f.Target))
            {
                var (order, applied) = (group.Select(f => f.Token).ToList(), counters.GetValueOrDefault(group.Key)?.Tokens ?? []);
                if (!applied.Where(order.Contains).SequenceEqual(order.Where(applied.Contains))) wrong.Add($"I11 {group.Key} applied the messages of {sender} out of order");
            }
        foreach (var id in parents.Concat(waiters).Concat(sequences.Select(s => s.Id)))
            if (rows.GetValueOrDefault(id)?.Status != InstanceStatus.Finished) wrong.Add($"END {id} ended as {rows.GetValueOrDefault(id)?.Status.ToString() ?? "no row"}");
        foreach (var id in waiters)
            if (rows.TryGetValue(id, out var row) && Json.Read<WaiterState>(row.State).Got.Count != 1) wrong.Add($"I13 {id} was given {Json.Read<WaiterState>(row.State).Got.Count} events");
        foreach (var (id, count) in sequences)
            if (rows.TryGetValue(id, out var row) && !Json.Read<SequenceState>(row.State).Done.SequenceEqual(Enumerable.Range(1, count))) wrong.Add($"I4 {id} did [{string.Join(", ", Json.Read<SequenceState>(row.State).Done)}] of {count}");
        foreach (var row in rows.Values.Where(r => r.Status == InstanceStatus.Faulted).Take(5)) wrong.Add($"I14 {row.Id} was parked: {row.Fault}");
        var kernelRows = rows.Values.ToDictionary(i => i.Id, i => new InstanceRow(i.Id, i.Model, i.Definition, i.Status, i.State, i.Revision, i.Parent));
        wrong.AddRange(RoundThree(kernelRows, lifecycles, deleted, onEvents));
        Console.WriteLine($"round 3: {lifecycles.Count} trees terminated ({deleted.Count} deleted), {onEvents.Count} instances started by an event");

        Console.WriteLine($"{messages} outside messages, {rows.Count} instances, {turns} turns run, {journal.Count} commits of instances, {expected.Sum(e => e.Value.Count)} counter tokens checked");
        Console.WriteLine($"producer: {addRetries} retried inserts {string.Join(", ", addFailures.Select(f => $"{f.Key} x{f.Value}"))}");
        tally.Print();
        if (target.FenceInBatch) Console.WriteLine($"E1: {ef.KeyViolationsAsFence} key violations were the fence (counted in 'commit fenced')");
        Console.WriteLine($"deadlocks: the engine counted {await target.DeadlocksAsync(admin) - deadlocksBefore}, the store saw {tally.Sum(target.DeadlockCode)} (commit {tally.Sum("commit", target.DeadlockCode)}, poll {tally.Sum("poll", target.DeadlockCode)}, other {tally.Sum(target.DeadlockCode) - tally.Sum("commit", target.DeadlockCode) - tally.Sum("poll", target.DeadlockCode)})");
        Console.WriteLine($"SUMMARY | {target.Engine} | {await target.DescribeAsync()} | {(target.Has("unfenced") ? "broken" : target.FenceInBatch ? "batch" : "checked")} | {target.CommitWriter}{(target.Has("stalelease") ? " | lease check off" : "")} | {seconds} s, {messages} | kills {kills} | stalls {stalls} | takeovers {string.Join(", ", takeovers)} | turns {turns} | commits {journal.Count} | deadlocks {tally.Sum(target.DeadlockCode)} | retries {tally.Sum("commit", "Transient")} | resets {tally.Sum("commit", "fenced") + tally.Sum("commit", "Unknown")} (fenced {tally.Sum("commit", "fenced")}, unknown {tally.Sum("commit", "Unknown")}) | definite {tally.Sum("commit", "Definite")} | {(wrong.Count == 0 ? "holds" : wrong.Count + " violations")}");
        Console.WriteLine(wrong.Count == 0 ? "end state: all properties hold" : $"end state: {wrong.Count} violations\n  " + string.Join("\n  ", wrong.Take(20)));
        return wrong.Count == 0 ? 0 : 1;
    }

    /// <summary>Round 3's end state, as the conformance suite's stress test checks it (Workload.RoundThree there).</summary>
    private static IEnumerable<string> RoundThree(IReadOnlyDictionary<string, InstanceRow> rows, IReadOnlyList<string> lifecycles, IReadOnlySet<string> deleted, IReadOnlyList<string> onEvents)
    {
        string Name(string id) => id[(id.IndexOf('/') + 1)..];
        foreach (var id in lifecycles)
        {
            if (deleted.Contains(id)) { if (rows.ContainsKey(id)) yield return $"END {id} was deleted but has a row"; }
            else if (rows.GetValueOrDefault(id)?.Status != InstanceStatus.Cancelled) yield return $"END {id} was terminated but ended as {rows.GetValueOrDefault(id)?.Status.ToString() ?? "no row"}";
            var prefix = Name(id) + "~";
            foreach (var child in rows.Values.Where(r => Name(r.Id).StartsWith(prefix, StringComparison.Ordinal) && r.Status != InstanceStatus.Cancelled))
                yield return $"END {child.Id}, a child of terminated {id}, ended as {child.Status}";
        }
        foreach (var id in onEvents)
            if (rows.GetValueOrDefault(id) is not { Status: InstanceStatus.Finished } row) yield return $"END {id}, started by an event, is {rows.GetValueOrDefault(id)?.Status.ToString() ?? "missing"}";
            else if (Json.Read<OnEventState>(row.State).Got.Count != 1) yield return $"I13 {id} was started with {Json.Read<OnEventState>(row.State).Got.Count} events";
    }

    // ---- the multi-row fence --------------------------------------------------------------------------------

    /// <summary>
    /// The owned fence for k rows at once: eight partitions taken by
    /// one node, fenced 1, 3 and 8 at a time, then 8 again with one row stale: refused whole, no position moved.
    /// </summary>
    private static async Task<int> Fence(Target target)
    {
        const int partitions = 8;
        await target.ResetAsync(partitions);
        var store = target.Store(target.Workers());
        if (!store.OwnedCommit) { Console.WriteLine($"{target.Engine}: no owned commit dialect; the multi-row fence is the owned commit's"); return 2; }
        Console.WriteLine($"{target.Engine}: {await target.DescribeAsync()}; the owned fence over {partitions} partitions");
        var wrong = 0;
        var leases = new Lease[partitions];
        for (var p = 0; p < partitions; p++) leases[p] = (await store.TakeAsync(p, "fence-probe", TimeSpan.FromMinutes(1)))!;
        async Task<string> Positions() => string.Join(" ", await Task.WhenAll(Enumerable.Range(0, partitions).Select(async p => (await store.ProjectedAsync(p)).Written)));
        foreach (var k in new[] { 1, 3, partitions })
        {
            var rows = Enumerable.Range(0, k).Select(p => new FenceRow(p, leases[p].Epoch, leases[p].Position, leases[p].Position + 1)).ToArray();
            var now = await store.FenceAsync(rows);
            if (now is null) wrong++;
            for (var p = 0; p < k; p++) leases[p] = leases[p] with { Position = leases[p].Position + 1 };
            Console.WriteLine($"fence of {k} row(s): {(now is null ? "REFUSED (wrong)" : "landed, database time " + now)}; positions {await Positions()}");
        }
        // One row stale: partition 5 released and taken by another node, so its epoch moved on.
        await store.ReleaseAsync(5, leases[5].Epoch);
        _ = await store.TakeAsync(5, "other-node", TimeSpan.FromMinutes(1));
        var before = await Positions();
        var stale = Enumerable.Range(0, partitions).Select(p => new FenceRow(p, leases[p].Epoch, leases[p].Position, leases[p].Position + 1)).ToArray();
        var refused = await store.FenceAsync(stale) is null;
        var after = await Positions();
        if (!refused || before != after) wrong++;
        Console.WriteLine($"fence of {partitions} rows with row 5 stale: {(refused ? "refused" : "LANDED (wrong)")}; positions before {before}, after {after}{(before == after ? "" : " (MOVED: wrong)")}");
        // The same rows again: a retry from the same picture is refused too (the stale row stays stale), and the other node's commit on 5 lands.
        var again = await store.FenceAsync(stale) is null;
        if (!again) wrong++;
        Console.WriteLine($"the same fence again: {(again ? "refused" : "LANDED (wrong)")}");
        Console.WriteLine(wrong == 0 ? "fence probe: all as expected" : $"fence probe: {wrong} wrong");
        return wrong == 0 ? 0 : 1;
    }

    /// <summary>
    /// The lock-order case: two overlapping range commits at once. One owner holds partitions 1, 2 and 3; commit X lists
    /// its fences 1, 2, 3 and commit Y lists them 3, 2, 1, both at the same picture. An outside transaction holds row 2, X
    /// is sent and waits on it, then Y is sent and waits, then the hold is released. Locked in ascending partition id, Y
    /// queues behind X on row 1: X lands, Y is refused by its stale fence, and the engine counts no deadlock. With
    /// unordered=1 (the UnorderedFenceLocks mutation) Y holds row 3 while X holds 1 and 2: the engine must break a deadlock.
    /// </summary>
    private static async Task<int> LockOrder(Target target)
    {
        await target.ResetAsync(8);
        var (admin, ef) = (target.Admins(), target.Store(target.Workers()));
        var unordered = target.Has("unordered");
        Console.WriteLine($"{target.Engine}: {await target.DescribeAsync()}; fence {(target.FenceInBatch ? "in the batch" : "checked")}; fence rows locked {(unordered ? "IN BATCH ORDER (the negative)" : "in ascending partition id")}");
        var held = (await ef.TakeAsync([1, 2, 3], "lock-probe", TimeSpan.FromMinutes(5))).Taken;
        if (held.Count != 3) { Console.WriteLine("the probe could not take partitions 1, 2 and 3"); return 2; }
        CommitBatch Flush(IEnumerable<PartitionFence> order, string name) =>
            CommitBatch.Owned([.. order], TimeSpan.FromMinutes(5), false,
                [.. order.Select(f => new TurnCommit($"{f.Partition}/{name}", new InstanceRow($"{f.Partition}/{name}", "m", "d", InstanceStatus.Running, "{}", 1, null), null, [], [], [], [], [], "[]"))], [], []);
        var deadlocks = await target.DeadlocksAsync(admin);
        var masked = ef.KeyViolationsAsFence;
        var clock = Stopwatch.StartNew();
        await using var hold = await target.HoldAsync(2);
        async Task<string> Run(CommitBatch batch)
        {
            try { return (await ef.CommitAsync(batch)).Landed ? "landed" : "not landed"; }
            catch (Exception e) { return "failed: " + Tally.Code(e); }
        }
        var x = Task.Run(() => Run(Flush(held, "x")));
        var waited = await target.WaitForWaitersAsync(1);
        var y = Task.Run(() => Run(Flush(held.Reverse(), "y")));
        waited &= await target.WaitForWaitersAsync(2);
        await hold.DisposeAsync();
        var done = await Task.WhenAny(Task.WhenAll(x, y), Task.Delay(TimeSpan.FromSeconds(60))) is Task<string[]>;
        var (ax, ay) = (x.IsCompleted ? x.Result : "HUNG", y.IsCompleted ? y.Result : "HUNG");
        var counted = await target.DeadlocksAsync(admin) - deadlocks;
        var positions = string.Join(" ", await Task.WhenAll(new[] { 1, 2, 3 }.Select(async p => (await ef.ProjectedAsync(p)).Written)));
        var rows = (await ef.LoadAsync(["1/x", "2/x", "3/x", "1/y", "2/y", "3/y"])).Select(r => r.Id).Order();
        Console.WriteLine($"both waiting before the release: {(waited ? "yes" : "NO (timing not forced)")}; X (1, 2, 3): {ax}; Y (3, 2, 1): {ay}; {clock.ElapsedMilliseconds} ms");
        Console.WriteLine($"engine deadlocks counted: {counted}; deadlock or key errors answered as a stale fence (E1): {ef.KeyViolationsAsFence - masked}; positions of 1 2 3: {positions}; rows: {string.Join(" ", rows)}");
        var landed = new[] { ax, ay }.Count(a => a == "landed");
        // PostgreSQL's counter lags behind the deadlock; the store's own answer does not.
        var deadlocked = counted > 0 || ef.KeyViolationsAsFence > masked || new[] { ax, ay }.Any(answer => answer.Contains(target.DeadlockCode));
        var clean = done && waited && counted == 0 && landed == 1 && new[] { ax, ay }.All(a => a is "landed" or "not landed") && ef.KeyViolationsAsFence == masked && positions == "1 1 1";
        Console.WriteLine(unordered
            ? $"lockorder negative: {(deadlocked ? "DEADLOCKED, broken by the engine" : clean ? "serialized, no deadlock" : "other")}"
            : $"lockorder: {(clean ? "both completed, one landed, no deadlock" : "WRONG")}");
        return (unordered ? deadlocked : clean) ? 0 : 1;
    }
}

/// <summary>One engine in one configuration: connections, session settings, how to kill a session, what its errors are called.</summary>
sealed class Target(string engine, string connection, Dictionary<string, string> options, bool observeConnectionFailures = false)
{
    private readonly IInterceptor[] workerDiagnostics = observeConnectionFailures ? [new StressConnectionFailure("worker")] : [];
    private readonly IInterceptor[] adminDiagnostics = observeConnectionFailures ? [new StressConnectionFailure("admin")] : [];

    public string Engine => engine;
    public string Get(string key, string fallback) => options.GetValueOrDefault(key, fallback);
    public int Int(string key, int fallback) => int.Parse(Get(key, fallback.ToString()));
    public bool Has(string key) => Get(key, "0") != "0";
    public bool FenceInBatch => Get("fence", "") switch { "batch" => true, "checked" => false, _ => Dialect()?.FenceInBatchByDefault(Get("commit", "") != "ef") ?? true };

    /// <summary>The engine's code for a deadlock victim (for SQLite: BUSY), as <see cref="Tally.Code"/> writes it.</summary>
    public string DeadlockCode => engine switch { "postgres" => "pg 40P01", "sqlserver" => "mssql 1205", "mysql" => "mysql 1213", _ => "sqlite 5" };

    public string Quote(string sql) => engine == "mysql" ? sql.Replace('"', '`') : sql;

    private string Worker => engine switch
    {
        "postgres" => connection + ";Application Name=kernel-worker;Maximum Pool Size=40",
        "sqlserver" => connection + ";Application Name=kernel-worker;Max Pool Size=" + Get("pool", "40"),
        "mysql" => connection + ";uid=kernel_worker;pwd=kernel;maximumpoolsize=" + Get("pool", "40"),
        _ => connection + (options.TryGetValue("timeout", out var timeout) ? ";Default Timeout=" + timeout : ""),
    };

    private string Admin => engine switch
    {
        "postgres" or "sqlserver" => connection + ";Application Name=kernel-admin",
        "mysql" => connection + ";uid=root;pwd=kernel",
        _ => connection,
    };

    private IInterceptor[] Session => engine switch
    {
        "sqlserver" when Has("xactabort") => [new OnOpen("SET XACT_ABORT ON")],
        "sqlite" when options.TryGetValue("busy", out var busy) => [new OnOpen("PRAGMA busy_timeout = " + busy)],
        _ => [],
    };

    public Func<KernelDb> Workers(params IInterceptor[] interceptors) => Factory(Worker, workerDiagnostics, interceptors);
    public Func<KernelDb> Admins() => Factory(Admin, adminDiagnostics);

    private Func<KernelDb> Factory(string to, IInterceptor[] diagnostics, params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<KernelDb>();
        _ = engine switch
        {
            "postgres" => builder.UseNpgsql(to),
            // Both providers put at most 42 statements in one command, so a flush of 100 instances was five
            // commands. At 1,000, SQL Server's provider still splits at its limit of 2,100 parameters.
            "sqlserver" => builder.UseSqlServer(to, o => o.MaxBatchSize(Int("batchsize", 1000))),
            "mysql" => builder.UseMySQL(to, o => o.MaxBatchSize(Int("batchsize", 1000))),
            "sqlite" => builder.UseSqlite(to),
            _ => throw new ArgumentException(engine),
        };
        var built = builder.AddInterceptors([.. interceptors, .. Session, .. diagnostics]).Options;
        return () => new KernelDb(built);
    }

    public EfStore Store(Func<KernelDb> create) =>
        new(create, postgres: engine != "sqlite", FenceInBatch)
    {
        Unfenced = Has("unfenced"), DefiniteBeatsFence = Has("m5"), FenceIgnoresCount = Get("fencecount", "1") == "0", UnorderedFenceLocks = Has("unordered"),
        NodeReadInUpdate = Get("mutation", "") is "subquery" or "rr-subquery",
        RepeatableReadTake = Get("mutation", "") is "rr" or "rr-subquery",
        LockNodeRead = Get("mutation", "") == "share", MembershipInHeartbeat = Get("mutation", "") == "membership",
        CommitSql = Get("commit", "") switch { "ef" => CommitSql.EntityFramework, "owned" => CommitSql.Owned, _ => null },
        Engine = Dialect(),
    };

    /// <summary>Who writes the commit, for the run's heading.</summary>
    public string CommitWriter => Store(Admins()).OwnedCommit ? "owned SQL" : "EF SaveChanges";

    private Engine? Dialect() => engine switch
    {
        "sqlserver" => new SqlServerEngine { ReadCommittedSnapshot = Get("rcsi", "1") == "1" },
        "mysql" => new MySqlEngine { Isolation = Get("isolation", "") == "rc" ? System.Data.IsolationLevel.ReadCommitted : null },
        _ => null,
    };

    public async Task ResetAsync(int partitions)
    {
        var admin = Admins();
        await using (var db = admin()) await db.Database.EnsureDeletedAsync();
        await Store(admin).CreateAsync(partitions);
        await using var settings = admin();
        switch (engine)
        {
            case "sqlserver":
                break;      // READ_COMMITTED_SNAPSHOT: SqlServerEngine.CreatedAsync
            case "mysql":
                await settings.Database.ExecuteSqlRawAsync("CREATE USER IF NOT EXISTS 'kernel_worker'@'%' IDENTIFIED BY 'kernel'");
                await settings.Database.ExecuteSqlRawAsync("GRANT ALL ON *.* TO 'kernel_worker'@'%'");
                break;
            case "sqlite":
                await settings.Database.ExecuteSqlRawAsync($"PRAGMA journal_mode = {(Get("wal", "1") == "1" ? "WAL" : "DELETE")}");
                break;
        }
    }

    public async Task<string> DescribeAsync()
    {
        await using var db = Admins()();
        return engine switch
        {
            "postgres" => "isolation " + await Text(db, "SHOW transaction_isolation"),
            "sqlserver" => $"READ COMMITTED, {(await Text(db, "SELECT CAST(is_read_committed_snapshot_on AS int) FROM sys.databases WHERE name = DB_NAME()") == "1" ? "READ_COMMITTED_SNAPSHOT ON" : "locking")}{(Has("xactabort") ? ", XACT_ABORT ON" : "")}",
            "mysql" => (Get("isolation", "") == "rc" ? "READ COMMITTED for the kernel's transactions" : "REPEATABLE READ") + $" (server default {await Text(db, "SELECT @@global.transaction_isolation")})",
            _ => $"journal_mode {await Text(db, "PRAGMA journal_mode")}{(options.TryGetValue("busy", out var busy) ? ", busy_timeout " + busy + " ms" : "")}{(options.TryGetValue("timeout", out var timeout) ? ", command timeout " + timeout + " s" : "")}",
        };
    }

    public static async Task<string> Text(KernelDb db, string sql)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await db.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync()) lines.Add(Convert.ToString(reader.GetValue(reader.FieldCount - 1)) ?? "");
        return string.Join("\n", lines);
    }

    /// <summary>Ends one busy worker session, whatever it is doing. SQLite has no sessions to end.</summary>
    public async Task<int> KillAsync(Func<KernelDb> admin)
    {
        await using var db = admin();
        switch (engine)
        {
            case "postgres":
                return await db.Database.SqlQueryRaw<bool>("""SELECT pg_terminate_backend(pid) AS "Value" FROM (SELECT pid FROM pg_stat_activity WHERE application_name = 'kernel-worker' AND state <> 'idle' ORDER BY random() LIMIT 1) busy""").CountAsync();
            case "sqlserver":
                var sessions = await Text(db, "SELECT TOP 1 s.session_id FROM sys.dm_exec_sessions s WHERE s.program_name = 'kernel-worker' AND (s.open_transaction_count > 0 OR s.status = 'running') ORDER BY NEWID()");
                if (sessions == "") return 0;
                await Text(db, "KILL " + int.Parse(sessions));
                return 1;
            case "mysql":
                var threads = await Text(db, "SELECT p.ID FROM information_schema.PROCESSLIST p WHERE p.USER = 'kernel_worker' AND (p.COMMAND <> 'Sleep' OR p.ID IN (SELECT trx_mysql_thread_id FROM information_schema.INNODB_TRX)) ORDER BY RAND() LIMIT 1");
                if (threads == "") return 0;
                await Text(db, "KILL CONNECTION " + long.Parse(threads));
                return 1;
            default:
                return 0;
        }
    }

    /// <summary>Another transaction holds partition row <paramref name="partition"/> until disposed (as the conformance suite's hold).</summary>
    public async Task<IAsyncDisposable> HoldAsync(int partition)
    {
        var db = Admins()();
        var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync(engine switch
        {
            "sqlserver" => $"""SELECT 1 FROM "elsa_engine_partition" WITH (UPDLOCK, ROWLOCK) WHERE "Id" = {partition}""",
            "sqlite" => $"""UPDATE "elsa_engine_partition" SET "Owner" = "Owner" WHERE "Id" = {partition}""",
            _ => Quote($"""SELECT 1 FROM "elsa_engine_partition" WHERE "Id" = {partition} FOR UPDATE"""),
        });
        return new Held(db, transaction);
    }

    private sealed class Held(KernelDb db, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction) : IAsyncDisposable
    {
        private bool _done;
        public async ValueTask DisposeAsync()
        {
            if (_done) return;
            _done = true;
            await transaction.RollbackAsync();
            await db.DisposeAsync();
        }
    }

    /// <summary>Waits until at least <paramref name="count"/> sessions wait for a row lock in this database; false after 10 s.</summary>
    public async Task<bool> WaitForWaitersAsync(int count)
    {
        var sql = engine switch
        {
            "postgres" => "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
            "sqlserver" => "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id <> 0 AND database_id = DB_ID()",
            "mysql" => "SELECT COUNT(DISTINCT w.REQUESTING_THREAD_ID) FROM performance_schema.data_lock_waits w JOIN performance_schema.data_locks l ON l.ENGINE = w.ENGINE AND l.ENGINE_LOCK_ID = w.REQUESTING_ENGINE_LOCK_ID WHERE l.OBJECT_SCHEMA = DATABASE()",
            _ => null,
        };
        if (sql is null) { await Task.Delay(500); return false; }
        await using var db = Admins()();
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(10); await Task.Delay(20))
            if (long.TryParse(await Text(db, sql), out var waiting) && waiting >= count) return true;
        return false;
    }

    /// <summary>The engine's own count of deadlocks so far.</summary>
    public async Task<long> DeadlocksAsync(Func<KernelDb> admin)
    {
        await using var db = admin();
        var text = engine switch
        {
            "postgres" => await Text(db, "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()"),
            "sqlserver" => await Text(db, "SELECT cntr_value FROM sys.dm_os_performance_counters WHERE counter_name = 'Number of Deadlocks/sec' AND instance_name = '_Total'"),
            "mysql" => await Text(db, "SELECT `COUNT` FROM information_schema.INNODB_METRICS WHERE NAME = 'lock_deadlocks'"),
            _ => "0",
        };
        return long.TryParse(text, out var count) ? count : 0;
    }
}

/// <summary>Reports the first failed open for a stress connection role using fixed text.</summary>
sealed class StressConnectionFailure(string role) : DbConnectionInterceptor
{
    private int reported;

    public override void ConnectionFailed(DbConnection connection, ConnectionErrorEventData eventData)
    {
        if (Interlocked.Exchange(ref reported, 1) == 0)
            Console.WriteLine($"mysql stress event=connection-open-failed role={role}");
    }

    public override Task ConnectionFailedAsync(DbConnection connection, ConnectionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        ConnectionFailed(connection, eventData);
        return Task.CompletedTask;
    }
}

/// <summary>Runs one statement on every connection as it opens: a session setting.</summary>
sealed class OnOpen(string sql) : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>Counts what every store call came to: landed, fenced, or failed and with which of the engine's errors.</summary>
sealed class Tally(IKernelStore inner) : IKernelStore
{
    public Func<long>? FoundationClock => inner.FoundationClock;

    public bool SupportsCommitWindow => inner.SupportsCommitWindow;
    public bool CreationIdentityAvailable => inner.CreationIdentityAvailable;
    public bool PhysicalRetirementAvailable => inner.PhysicalRetirementAvailable;
    public bool CommitClockAvailable => inner.CommitClockAvailable;
    public bool OwnedSetsAvailable => inner.OwnedSetsAvailable;
    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, CancellationToken cancellationToken = default) => inner.RetakeAsync(partition, node, epoch, lease, cancellationToken);
    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, bool countDeaths, CancellationToken cancellationToken = default) =>
        Call("retake", () => inner.RetakeAsync(partition, node, epoch, lease, countDeaths, cancellationToken));
    public ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken ct = default) =>
        Call("heartbeat", () => inner.NodeHeartbeatAsync(node, lease, window, ct));

    private readonly ConcurrentDictionary<string, int> _counts = new();
    private readonly ConcurrentDictionary<string, string> _samples = new();
    private readonly ConcurrentDictionary<string, ConcurrentBag<double>> _times = new();

    public static string Code(Exception e)
    {
        var kind = e is StoreException s ? s.Failure + " " : "";
        for (var inner = e; inner is not null; inner = inner.InnerException)
            switch (inner)
            {
                case PostgresException pg: return kind + "pg " + pg.SqlState;
                case SqlException sql: return kind + "mssql " + sql.Number;
                case MySqlException my: return kind + "mysql " + my.Number;
                case SqliteException lite: return kind + "sqlite " + lite.SqliteErrorCode + (lite.SqliteExtendedErrorCode != lite.SqliteErrorCode ? "/" + lite.SqliteExtendedErrorCode : "");
            }
        for (var inner = e; inner is not null; inner = inner.InnerException)
            if (inner.InnerException is null) return kind + inner.GetType().Name;
        return kind;
    }

    private void Count(string key) => _counts.AddOrUpdate(key, 1, (_, n) => n + 1);

    public int Sum(params string[] parts) => _counts.Where(c => parts.All(c.Key.Contains)).Sum(c => c.Value);

    public bool HasCompletedCall(string op) => _times.TryGetValue(op, out var times) && !times.IsEmpty;

    private async ValueTask<T> Call<T>(string op, Func<ValueTask<T>> call)
    {
        var clock = Stopwatch.StartNew();
        try { return await call(); }
        catch (Exception e)
        {
            var key = $"{op} {Code(e)}";
            Count(key);
            _samples.TryAdd(key, (e.InnerException?.InnerException ?? e.InnerException ?? e).Message.Split('\n')[0]);
            throw;
        }
        finally { _times.GetOrAdd(op, _ => []).Add(clock.Elapsed.TotalMilliseconds); }
    }

    public void Print()
    {
        foreach (var (key, count) in _counts.OrderBy(c => c.Key)) Console.WriteLine($"  {key,-44} {count,7}{(_samples.TryGetValue(key, out var sample) ? "   " + (sample.Length > 150 ? sample[..150] : sample) : "")}");
        foreach (var (op, times) in _times.OrderBy(t => t.Key))
        {
            var sorted = times.Order().ToList();
            Console.WriteLine($"  {op,-8} {sorted.Count,7} calls, ms: median {sorted[sorted.Count / 2]:F1}, 99% {sorted[(int)(sorted.Count * 0.99)]:F1}, longest {sorted[^1]:F0}");
        }
    }

    public async ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        var taken = await Call("take", () => inner.TakeAsync(partition, node, lease, cancellationToken));
        Count(taken is null ? "take refused" : "take taken");
        return taken;
    }

    public async ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default)
    {
        // A batch that names one message twice is the worker's doing, not the engine's: say which lists it is in.
        var named = batch.Seen.Select(id => (id, list: "seen"))
            .Concat(batch.Turns.SelectMany(s => s.Consumed.Select(id => (id, list: "consumed")).Concat(s.Done.Select(id => (id, list: "done"))).Concat(s.Sent.Select(m => (id: m.InboxKey, list: "sent")))))
            .GroupBy(x => x.id).Where(g => g.Count() > 1).ToList();
        if (named.Count > 0)
        {
            Count("commit names a message twice");
            _samples.TryAdd("commit names a message twice", string.Join("; ", named.Take(3).Select(g => $"{g.Key} in {string.Join("+", g.Select(x => x.list))}")));
        }
        var committed = await Call("commit", () => inner.CommitAsync(batch, cancellationToken));
        Count(committed.Landed ? "commit landed" : "commit fenced");
        return committed;
    }

    public ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) => Call("poll", () => inner.PollAsync(partition, epoch, horizon, limit, cancellationToken));
    public ValueTask<bool> AddAsync(Message message, CancellationToken cancellationToken = default) => Call("add", () => inner.AddAsync(message, cancellationToken));
    public ValueTask<EventAcceptance> AddEventAsync(EventDelivery delivery, CancellationToken cancellationToken = default) => Call("add", () => inner.AddEventAsync(delivery, cancellationToken));
    public ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default) => Call("load", () => inner.LoadAsync(ids, cancellationToken));
    public bool HasActorAliases => inner.HasActorAliases;
    public ValueTask<IReadOnlyList<ActorLookup>> LoadActorsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default) => Call("load", () => inner.LoadActorsAsync(ids, cancellationToken));
    public async ValueTask PublishAsync(EventRow @event, CancellationToken cancellationToken = default) => await Call("publish", async () => { await inner.PublishAsync(@event, cancellationToken); return 0; });
    public ValueTask<IReadOnlyList<SubscriptionRow>> FindSubscriptionsAsync(string key, CancellationToken cancellationToken = default) => Call("find", () => inner.FindSubscriptionsAsync(key, cancellationToken));
    public ValueTask<IReadOnlyList<EventRow>> FindEventsAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default) => Call("events", () => inner.FindEventsAsync(keys, cancellationToken));
    public ValueTask<IReadOnlyList<EventRoute>> PublishedMatchesAsync(EventRow published, CancellationToken cancellationToken = default) => Call("events", () => inner.PublishedMatchesAsync(published, cancellationToken));
    public ValueTask<IReadOnlyList<EventRoute>> KeptMatchesAsync(IReadOnlyList<SubscriptionRow> waits, CancellationToken cancellationToken = default) => Call("events", () => inner.KeptMatchesAsync(waits, cancellationToken));
    public ValueTask<IReadOnlyList<JournalRow>> ReadJournalAsync(int partition, long after, int take, CancellationToken cancellationToken = default) => inner.ReadJournalAsync(partition, after, take, cancellationToken);
    public ValueTask<IReadOnlyList<JournalRow>> ReadJournalOfAsync(int partition, string instance, long after, CancellationToken cancellationToken = default) => inner.ReadJournalOfAsync(partition, instance, after, cancellationToken);
    public ValueTask<int> SweepAsync(CancellationToken cancellationToken = default) => inner.SweepAsync(cancellationToken);
    public ValueTask<IReadOnlyList<ViewRow>> ReadViewsAsync(IReadOnlyCollection<string> instances, CancellationToken cancellationToken = default) => inner.ReadViewsAsync(instances, cancellationToken);
    public async ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default) => await Call("release", async () => { await inner.ReleaseAsync(partition, epoch, cancellationToken); return 0; });
    public ValueTask<Cluster> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default) => Call("beat", () => inner.HeartbeatAsync(node, window, cancellationToken));
    public async ValueTask SubscribeAsync(SubscriptionRow subscription, CancellationToken cancellationToken = default) => await Call("subscribe", async () => { await inner.SubscribeAsync(subscription, cancellationToken); return 0; });
    public ValueTask<Projection> ProjectedAsync(int partition, CancellationToken cancellationToken = default) => Call("projected", () => inner.ProjectedAsync(partition, cancellationToken));
    public ValueTask<bool> ProjectAsync(int partition, long from, long to, IReadOnlyList<JournalRow> rows, CancellationToken cancellationToken = default) => Call("project", () => inner.ProjectAsync(partition, from, to, rows, cancellationToken));
}
